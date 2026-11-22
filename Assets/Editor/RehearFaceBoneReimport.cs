#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Reimports every audience clip so <see cref="RehearCt05ClipImporter.StripSharedFaceBones"/> takes the shared rig's
/// face-bone curves out of them, strips the generated .anim clips the same way, and reports what is left.
/// Run from the menu, or drop Temp/RehearFaceBoneReimport.request ("check" in the file only reports).
/// The report is Temp/RehearFaceBoneReimport.txt. Waits while the editor is playing.
/// </summary>
[InitializeOnLoad]
internal static class RehearFaceBoneReimport
{
    private const string Request = "Temp/RehearFaceBoneReimport.request";
    private const string Report = "Temp/RehearFaceBoneReimport.txt";
    private const string Root = "Assets/06_Animation/Clips";

    static RehearFaceBoneReimport() => EditorApplication.update += Tick;

    private static void Tick()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(Request)) return;
        bool checkOnly = File.ReadAllText(Request).Trim().StartsWith("check", StringComparison.OrdinalIgnoreCase);
        File.Delete(Request);
        Run(checkOnly);
    }

    [MenuItem("Rehear/AI/Reimport Clips Without Shared Face Bones")]
    private static void RunFromMenu() => Run(false);

    private static void Run(bool checkOnly)
    {
        var started = DateTime.Now;
        string[] models = AssetDatabase.FindAssets("t:Model", new[] { Root }).Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
        string[] generated = AssetDatabase.FindAssets("t:AnimationClip", new[] { Root }).Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => p.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
        int strippedGenerated = 0;
        if (!checkOnly)
        {
            AssetDatabase.StartAssetEditing();
            try { foreach (string path in models) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); }
            finally { AssetDatabase.StopAssetEditing(); }
            foreach (string path in generated)
            {
                var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (clip == null || RehearCt05ClipImporter.StripSharedFaceBones(clip) == 0) continue;
                EditorUtility.SetDirty(clip);
                strippedGenerated++;
            }
            AssetDatabase.SaveAssets();
        }

        var lines = new List<string>();
        int clips = 0, withFaceBones = 0;
        foreach (string path in models.Concat(generated))
        {
            foreach (var clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>())
            {
                if (clip.name.StartsWith("__preview__", StringComparison.Ordinal)) continue;
                clips++;
                var bindings = AnimationUtility.GetCurveBindings(clip);
                var faceBones = bindings.Where(b => b.type == typeof(Transform) &&
                    b.path.IndexOf("/head/", StringComparison.Ordinal) >= 0).Select(b => b.path).Distinct().ToArray();
                int bodyBones = bindings.Where(b => b.type == typeof(Transform) &&
                    b.path.IndexOf("/head/", StringComparison.Ordinal) < 0).Select(b => b.path).Distinct().Count();
                if (faceBones.Length == 0 && bodyBones > 0) continue;
                withFaceBones++;
                lines.Add($"LEFT {path} [{clip.name}] faceBones={faceBones.Length} bodyBones={bodyBones} " +
                          string.Join(",", faceBones.Take(3).Select(p => p.Substring(p.LastIndexOf('/') + 1))));
            }
        }
        lines.Insert(0, $"{DateTime.Now:O} mode={(checkOnly ? "check" : "reimport")} models={models.Length} generated={generated.Length} " +
                        $"strippedGenerated={strippedGenerated} clips={clips} clipsWithFaceBoneCurves={withFaceBones} " +
                        $"seconds={(DateTime.Now - started).TotalSeconds:F0}");
        File.WriteAllLines(Report, lines);
        Debug.Log("[Face bone reimport] " + lines[0]);
    }
}
#endif
