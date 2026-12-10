using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

internal static class RehearClarityRecoveryClips
{
    private const string Clips = "Assets/06_Animation/Clips";
    private const string Output = Clips + "/Recovery";
    private const string Prefabs = "Assets/03_Prefabs/Audience/Presentation";
    private const string Catalog = "Assets/Settings/AudienceAnimationCatalog.asset";
    private const string ShapePrefix = "blendShape.";

    [MenuItem("Rehear/AI/Import Clarity Recovery Clips")]
    public static void Import()
    {
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>(Catalog);
        if (!catalog) throw new InvalidOperationException("Audience animation catalog is missing.");
        if (!AssetDatabase.IsValidFolder(Output))
            AssetDatabase.CreateFolder(Clips, "Recovery");

        var actors = AssetDatabase.FindAssets("t:Prefab", new[] { Prefabs })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Select(AssetDatabase.LoadAssetAtPath<GameObject>)
            .Where(go => go && go.GetComponent<AudienceAnimationPlayer>())
            .ToArray();
        var entries = catalog.Entries.Where(e => !AudienceAnimationCatalog.IsClarityRecovery(e.variationId)).ToList();
        var report = new List<string>();
        for (int number = 1; number <= 2; number++)
        {
            string stem = $"CT_04_clarity_recovery_{number:D2}";
            var male = ImportVariant(stem, AudienceGender.Male, actors, out float maleCue);
            var female = ImportVariant(stem, AudienceGender.Female, actors, out float femaleCue);
            report.Add($"{stem}: M={maleCue:F3}s, F={femaleCue:F3}s (jaw opening)");
            entries.Add(new AudienceAnimationCatalog.Entry
            {
                variationId = $"CT_04.clarity_recovery_{number:D2}",
                oneShot = true,
                maleClip = male,
                femaleClip = female,
                maleComprehensionCueTime = maleCue,
                femaleComprehensionCueTime = femaleCue
            });
        }
        catalog.EditorSetEntries(entries.OrderBy(e => e.variationId, StringComparer.Ordinal).ToList());
        EditorUtility.SetDirty(catalog);
        foreach (var entry in entries.Where(e => AudienceAnimationCatalog.IsClarityRecovery(e.variationId)))
        {
            AssetDatabase.SaveAssetIfDirty(entry.maleClip);
            AssetDatabase.SaveAssetIfDirty(entry.femaleClip);
        }
        AssetDatabase.SaveAssetIfDirty(catalog);
        File.WriteAllLines("Temp/RehearCt04Import.txt", report);
    }

    private static AnimationClip ImportVariant(string stem, AudienceGender gender, GameObject[] actors, out float cueTime)
    {
        string name = stem + (gender == AudienceGender.Male ? "_M" : "_F");
        string source = $"{Clips}/{gender}/{name}.fbx";
        var fbxClip = AssetDatabase.LoadAllAssetsAtPath(source).OfType<AnimationClip>()
            .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
        var sourceBindings = AnimationUtility.GetCurveBindings(fbxClip);
        // Blender's armature node replaces the common skeleton root on FBX import.
        string sourceRoot = sourceBindings.First(b => b.type == typeof(Transform) &&
            b.path.EndsWith("/pelvis", StringComparison.Ordinal)).path.Split('/')[0];
        var targetMeshes = actors.Where(a => a.GetComponent<AudienceAnimationPlayer>().Gender == gender)
            .SelectMany(actor =>
            {
                var animator = actor.GetComponentInChildren<Animator>(true);
                return animator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(mesh => mesh.sharedMesh && FacePart(mesh.name) != null)
                    .Select(mesh => (Mesh: mesh, Path: AnimationUtility.CalculateTransformPath(mesh.transform, animator.transform)));
            }).ToArray();
        var curves = new Dictionary<EditorCurveBinding, AnimationCurve>();
        foreach (var binding in sourceBindings)
        {
            var curve = AnimationUtility.GetEditorCurve(fbxClip, binding);
            if (binding.type == typeof(Transform) &&
                (binding.path == sourceRoot || binding.path.StartsWith(sourceRoot + "/", StringComparison.Ordinal)) &&
                binding.path.IndexOf("/head/", StringComparison.Ordinal) < 0)
            {
                // The Generic body hierarchy is shared, but each face has different local bind offsets.
                var outputBinding = binding;
                outputBinding.path = "root" + binding.path.Substring(sourceRoot.Length);
                var keys = curve.keys;
                curves[outputBinding] = keys.Length > 2 && keys.All(key => Mathf.Abs(key.value - keys[0].value) < .00005f)
                    ? AnimationCurve.Constant(0, fbxClip.length, keys[0].value) : curve;
            }
            else if (binding.type == typeof(SkinnedMeshRenderer) &&
                binding.propertyName.StartsWith(ShapePrefix, StringComparison.Ordinal) &&
                curve.keys.Any(key => Mathf.Abs(key.value) > .005f))
            {
                string part = FacePart(Path.GetFileName(binding.path));
                if (part == null) continue;
                string shape = binding.propertyName.Substring(ShapePrefix.Length);
                foreach (var mesh in targetMeshes)
                {
                    string meshPart = FacePart(mesh.Mesh.name);
                    if ((meshPart == part || (part == "Skin_Head" && meshPart == "Beard")) &&
                        mesh.Mesh.sharedMesh.GetBlendShapeIndex(shape) >= 0)
                        curves[EditorCurveBinding.FloatCurve(mesh.Path, binding.type, binding.propertyName)] = curve;
                }
            }
        }

        var jaw = curves.FirstOrDefault(pair => pair.Key.path.Contains("Skin_Head") &&
            AudienceAnimationCatalog.BlendShapeKey(pair.Key.propertyName) == "jawOpen").Value;
        if (jaw == null || jaw.keys.Max(key => key.value) < 5f)
            throw new InvalidOperationException($"{name}: no imported jaw opening to match the audio.");
        float threshold = jaw.keys.Max(key => key.value) * .25f;
        // These short voice clips have about 40–60 ms of leading breath/silence.
        cueTime = Mathf.Max(.1f, jaw.keys.First(key => key.value >= threshold).time - .04f);

        string output = $"{Output}/{name}.anim";
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(output);
        if (clip) clip.ClearCurves();
        else
        {
            clip = new AnimationClip { name = name };
            AssetDatabase.CreateAsset(clip, output);
        }
        clip.frameRate = fbxClip.frameRate;
        clip.wrapMode = WrapMode.ClampForever;
        AnimationUtility.SetEditorCurves(clip, curves.Keys.ToArray(), curves.Values.ToArray());
        var settings = AnimationUtility.GetAnimationClipSettings(clip);
        settings.loopTime = false;
        AnimationUtility.SetAnimationClipSettings(clip, settings);
        clip.EnsureQuaternionContinuity();
        EditorUtility.SetDirty(clip);
        return clip;
    }

    private static string FacePart(string name)
    {
        foreach (string part in new[] { "Skin_Head", "Eyelash", "Lower_Teeth", "Upper_Teeth", "Tongue", "EYE_L", "EYE_R", "Beard" })
            if (name.IndexOf("_" + part, StringComparison.OrdinalIgnoreCase) >= 0)
                return part;
        return null;
    }
}
