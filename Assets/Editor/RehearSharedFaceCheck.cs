using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Checks, for every catalog clip and every listener prefab that can play it, that the clip's face (blend-shape)
/// curves are bound to that listener's own head renderer. Clip FBXs that fail are re-imported once through
/// <see cref="RehearCt05ClipImporter"/> and checked again.
/// Run from the menu, or drop Temp/RehearSharedFaceCheck.request; the report is Temp/RehearSharedFaceCheck.txt.
/// </summary>
[InitializeOnLoad]
internal static class RehearSharedFaceCheck
{
    private const string Request = "Temp/RehearSharedFaceCheck.request";
    private const string Report = "Temp/RehearSharedFaceCheck.txt";
    private const string Prefabs = "Assets/03_Prefabs/Audience/Presentation";
    private const string Catalog = "Assets/Settings/AudienceAnimationCatalog.asset";

    static RehearSharedFaceCheck() => EditorApplication.update += Tick;

    private static void Tick()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(Request)) return;
        File.Delete(Request);
        Run();
    }

    [MenuItem("Rehear/AI/Check Shared Face Bindings")]
    private static void Run()
    {
        var lines = Evaluate(out var failingClips, out string summary);
        int reimported = 0;
        var stale = failingClips.Where(path => path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)).Distinct().ToArray();
        if (stale.Length > 0)
        {
            AssetDatabase.StartAssetEditing();
            try { foreach (string path in stale) AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate); }
            finally { AssetDatabase.StopAssetEditing(); }
            reimported = stale.Length;
            lines = Evaluate(out _, out summary);
        }
        lines.Insert(0, $"{DateTime.Now:O} {summary} reimportedClips={reimported}");
        File.WriteAllLines(Report, lines);
        Debug.Log("[Shared face check] " + lines[0]);
    }

    private static List<string> Evaluate(out List<string> failingClips, out string summary)
    {
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>(Catalog);
        var actors = AssetDatabase.FindAssets("t:Prefab", new[] { Prefabs })
            .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<GameObject>)
            .Where(go => go && go.GetComponent<AudienceAnimationPlayer>()).ToArray();
        var facePaths = new Dictionary<AnimationClip, HashSet<string>>();
        var lines = new List<string>();
        failingClips = new List<string>();
        int checkedPairs = 0, clipsWithoutFace = 0;
        foreach (var actor in actors)
        {
            var player = actor.GetComponent<AudienceAnimationPlayer>();
            var animator = actor.GetComponentInChildren<Animator>(true);
            var head = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .FirstOrDefault(m => m.sharedMesh && m.sharedMesh.blendShapeCount > 0 && m.name.Contains("Skin_Head"));
            if (!head) { lines.Add($"FAIL {actor.name}: no head renderer with blend shapes"); continue; }
            string path = AnimationUtility.CalculateTransformPath(head.transform, animator.transform);
            foreach (var entry in catalog.Entries)
            {
                var clip = player.Gender == AudienceGender.Male ? entry.maleClip : entry.femaleClip;
                if (!clip) { lines.Add($"FAIL {actor.name}: {entry.variationId} has no clip for this gender"); continue; }
                if (!facePaths.TryGetValue(clip, out var paths))
                {
                    paths = new HashSet<string>(AnimationUtility.GetCurveBindings(clip)
                        .Where(b => b.type == typeof(SkinnedMeshRenderer) && b.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                        .Select(b => b.path));
                    facePaths[clip] = paths;
                    if (paths.Count == 0) clipsWithoutFace++;
                }
                if (paths.Count == 0) continue;
                checkedPairs++;
                if (paths.Contains(path)) continue;
                string asset = AssetDatabase.GetAssetPath(clip);
                failingClips.Add(asset);
                lines.Add($"FAIL {actor.name}: {entry.variationId} ({asset}) has no face curves on '{path}'");
            }
        }
        summary = $"actors={actors.Length} entries={catalog.Entries.Count} checked={checkedPairs} failures={lines.Count} clipsWithoutFaceCurves={clipsWithoutFace}";
        return lines;
    }
}
