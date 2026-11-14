using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

internal static class RehearAudienceV4Installer
{
    private const string CatalogPath = "Assets/Settings/AudienceAnimationCatalog.asset";
    private const string ClipRoot = "Assets/06_Animation/Clips";
    private const string Stage = "Assets/__RehearAudienceV4Stage";
    private const string HeadShape = "blendShape.";
    private const string PrefabRoot = "Assets/03_Prefabs/Audience/Presentation";

    private static readonly string[] InterestShapes = {
        "jawOpen", "mouthSmileLeft", "mouthSmileRight", "mouthFunnel",
        "mouthUpperUpLeft", "mouthUpperUpRight", "cheekSquintLeft", "cheekSquintRight",
        "browInnerUp", "browOuterUpLeft", "browOuterUpRight", "browDownLeft", "browDownRight",
        "eyeWideLeft", "eyeWideRight", "eyeSquintLeft", "eyeSquintRight", "mouthPressLeft", "mouthPressRight"
    };
    private static readonly string[] ApprovalShapes = {
        "mouthSmileLeft", "mouthSmileRight", "cheekSquintLeft", "cheekSquintRight", "jawOpen"
    };

    private sealed class Target
    {
        public readonly string Id, Stem;
        public readonly bool Female;
        public bool Recovery => Id.StartsWith("CT_04.", StringComparison.Ordinal);

        public Target(string id, string stem, bool female)
        {
            Id = id;
            Stem = stem + (female ? "_F" : "_M");
            Female = female;
        }
    }

    private sealed class Edit
    {
        public Target Target;
        public AudienceAnimationCatalog.Entry Entry;
        public AnimationClip Current, Revised, Backup;
        public string Destination;
        public bool Created;
    }

    [MenuItem("Rehear/AI/Apply Audience V4")]
    private static void ApplyMenu()
    {
        var folder = EditorUtility.OpenFolderPanel("Select the folder containing the seven ReHear V4 FBXs", "", "");
        if (string.IsNullOrEmpty(folder)) return;
        Apply(folder);
        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            EditorSceneManager.OpenScene("Assets/01_Scene/Scene_02_Presentation.unity");
    }

    private static void Apply(string folder)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Exit Play Mode before applying the clips.");
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>(CatalogPath);
        if (!catalog) throw new InvalidOperationException("Audience animation catalog is missing.");
        var entries = catalog.Entries.ToList();
        var targets = new[] {
            new Target("AL_01.agreement_nod", "AL_01_agreement_nod", false),
            new Target("AL_01.agreement_nod", "AL_01_agreement_nod", true),
            new Target("EM_01.soft_approval_nod", "EM_01_soft_approval_nod", false),
            new Target("CT_04.clarity_recovery_01", "CT_04_clarity_recovery_01", false),
            new Target("CT_04.clarity_recovery_01", "CT_04_clarity_recovery_01", true),
            new Target("CT_04.clarity_recovery_02", "CT_04_clarity_recovery_02", false),
            new Target("CT_04.clarity_recovery_02", "CT_04_clarity_recovery_02", true)
        };
        foreach (var target in targets)
            if (!File.Exists(Path.Combine(folder, target.Stem + ".fbx")))
                throw new FileNotFoundException("Missing staged FBX", target.Stem);
        if (AssetDatabase.IsValidFolder(Stage) || Directory.Exists(Stage))
            throw new InvalidOperationException($"Remove or rename an existing {Stage} before importing.");
        var actors = AssetDatabase.FindAssets("t:Prefab", new[] { PrefabRoot })
            .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<GameObject>)
            .Where(go => go && go.GetComponent<AudienceAnimationPlayer>())
            .ToArray();
        if (actors.Length == 0) throw new InvalidOperationException("No presentation audience prefabs were found.");

        var prepared = new List<Edit>();
        try
        {
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(Stage));
            foreach (var target in targets)
            {
                var entry = entries.Single(item => item.variationId == target.Id);
                var old = target.Female ? entry.femaleClip : entry.maleClip;
                if (!old || old.humanMotion || old.legacy || !entry.oneShot)
                    throw new InvalidOperationException($"{target.Stem}: expected a non-legacy Generic one-shot.");
                var destination = target.Recovery ? AssetDatabase.GetAssetPath(old) :
                    $"{ClipRoot}/Recovery/{target.Stem}_V4.anim";
                if (target.Recovery && !destination.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{target.Stem}: existing recovery clip is not a standalone animation.");
                if (!target.Recovery && AssetDatabase.LoadMainAssetAtPath(destination) != null)
                    throw new InvalidOperationException($"{destination} already exists; the install may already be applied.");
                var staged = ImportStaged(folder, target);
                var revised = BuildClip(old, staged, target, actors);
                revised.name = target.Stem;
                prepared.Add(new Edit {
                    Target = target, Entry = entry, Current = old, Revised = revised,
                    Backup = target.Recovery ? UnityEngine.Object.Instantiate(old) : null,
                    Destination = destination
                });
            }

            // Nothing in the original catalog or clips has changed before all seven pass validation.
            foreach (var edit in prepared)
            {
                if (edit.Target.Recovery)
                {
                    EditorUtility.CopySerialized(edit.Revised, edit.Current);
                    EditorUtility.SetDirty(edit.Current);
                }
                else
                {
                    AssetDatabase.CreateAsset(edit.Revised, edit.Destination);
                    edit.Created = true;
                    if (edit.Target.Female) edit.Entry.femaleClip = edit.Revised;
                    else edit.Entry.maleClip = edit.Revised;
                }
            }
            catalog.EditorSetEntries(entries);
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            Debug.Log("[ReHear V4] Applied and saved seven Generic audience clips. Open Scene_02_Presentation for Framework A.");
        }
        catch
        {
            foreach (var edit in prepared)
            {
                if (edit.Backup)
                {
                    EditorUtility.CopySerialized(edit.Backup, edit.Current);
                    EditorUtility.SetDirty(edit.Current);
                }
                else
                {
                    if (edit.Target.Female) edit.Entry.femaleClip = edit.Current;
                    else edit.Entry.maleClip = edit.Current;
                    if (edit.Created) AssetDatabase.DeleteAsset(edit.Destination);
                }
            }
            if (prepared.Count == targets.Length)
            {
                catalog.EditorSetEntries(entries);
                EditorUtility.SetDirty(catalog);
                AssetDatabase.SaveAssets();
            }
            throw;
        }
        finally
        {
            foreach (var edit in prepared)
            {
                if (edit.Backup) UnityEngine.Object.DestroyImmediate(edit.Backup);
                if (edit.Revised && !AssetDatabase.Contains(edit.Revised)) UnityEngine.Object.DestroyImmediate(edit.Revised);
            }
            AssetDatabase.DeleteAsset(Stage);
        }
    }

    private static AnimationClip ImportStaged(string folder, Target target)
    {
        var filename = target.Stem + ".fbx";
        var path = Stage + "/" + filename;
        File.Copy(Path.Combine(folder, filename), path);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        var importer = AssetImporter.GetAtPath(path) as ModelImporter;
        if (!importer) throw new InvalidOperationException($"Could not import {filename}.");
        importer.animationType = ModelImporterAnimationType.Generic;
        importer.importAnimation = true;
        importer.importBlendShapes = !target.Recovery;
        importer.optimizeGameObjects = false;
        importer.animationCompression = ModelImporterAnimationCompression.Off;
        importer.materialImportMode = ModelImporterMaterialImportMode.None;
        importer.SaveAndReimport();
        var clip = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
            .Single(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
        if (!clip || clip.humanMotion || clip.legacy || clip.length <= 0f)
            throw new InvalidOperationException($"{filename} did not import as a playable Generic clip.");
        return clip;
    }

    private static AnimationClip BuildClip(AnimationClip old, AnimationClip staged, Target target, GameObject[] actors)
    {
        var originals = AnimationUtility.GetCurveBindings(old);
        var edits = AnimationUtility.GetCurveBindings(staged);
        var revision = UnityEngine.Object.Instantiate(old);
        var duration = old.length;
        if (Mathf.Abs(staged.length - duration) > .12f)
            throw new InvalidOperationException($"{target.Stem}: clip length changed ({duration:F3} vs {staged.length:F3}).");
        var transforms = new HashSet<string>(actors.Select(a => a.GetComponentInChildren<Animator>(true))
            .Where(a => a).SelectMany(a => a.GetComponentsInChildren<Transform>(true)
                .Select(t => AnimationUtility.CalculateTransformPath(t, a.transform))));
        foreach (var bone in ChangedBones(target))
        {
            var source = RotationSet(edits, bone);
            var previous = RotationSet(originals, bone);
            var path = previous[0].path;
            if (!transforms.Contains(path))
                throw new InvalidOperationException($"{target.Stem}: missing rig binding {path}.");
            var oldCurves = previous.Select(b => AnimationUtility.GetEditorCurve(old, b)).ToArray();
            var newCurves = source.Select(b => AnimationUtility.GetEditorCurve(staged, b)).ToArray();
            var angle = Quaternion.Angle(ReadQuaternion(oldCurves, 0), ReadQuaternion(newCurves, 0));
            if (angle > 24f)
                throw new InvalidOperationException($"{target.Stem}: {bone} basis check failed ({angle:F1} degrees).");
            for (int i = 0; i < 4; i++)
                AnimationUtility.SetEditorCurve(revision, previous[i], FitDuration(newCurves[i], staged.length, duration));
        }

        if (!target.Recovery)
            ApplyFaceCurves(revision, staged, edits, actors, target, duration);
        var settings = AnimationUtility.GetAnimationClipSettings(revision);
        settings.loopTime = false;
        AnimationUtility.SetAnimationClipSettings(revision, settings);
        revision.EnsureQuaternionContinuity();
        if (Mathf.Abs(revision.length - duration) > .04f || revision.humanMotion || revision.legacy)
            throw new InvalidOperationException($"{target.Stem}: failed the final Generic validation.");
        return revision;
    }

    private static void ApplyFaceCurves(AnimationClip clip, AnimationClip staged, EditorCurveBinding[] bindings,
        GameObject[] actors, Target target, float duration)
    {
        var shapes = target.Id.StartsWith("AL_01.", StringComparison.Ordinal) ? InterestShapes : ApprovalShapes;
        var gender = target.Female ? AudienceGender.Female : AudienceGender.Male;
        var meshes = actors.Where(a => a.GetComponent<AudienceAnimationPlayer>().Gender == gender)
            .Select(a => a.GetComponentInChildren<Animator>(true)).Where(a => a)
            .SelectMany(a => a.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(m => m.sharedMesh && (m.name.Contains("Skin_Head") || m.name.Contains("Beard")))
                .Select(m => (Mesh: m.sharedMesh, Path: AnimationUtility.CalculateTransformPath(m.transform, a.transform))))
            .GroupBy(m => m.Path).Select(g => g.First()).ToArray();
        int count = 0;
        foreach (var shape in shapes)
        {
            var prop = HeadShape + shape;
            var src = bindings.Where(b => b.type == typeof(SkinnedMeshRenderer) &&
                b.path.Contains("Skin_Head") && b.propertyName == prop).ToArray();
            if (src.Length == 0) continue;
            var curve = FitDuration(AnimationUtility.GetEditorCurve(staged, src.Single()), staged.length, duration);
            foreach (var mesh in meshes.Where(m => m.Mesh.GetBlendShapeIndex(shape) >= 0))
            {
                AnimationUtility.SetEditorCurve(clip,
                    EditorCurveBinding.FloatCurve(mesh.Path, typeof(SkinnedMeshRenderer), prop), curve);
                count++;
            }
        }
        if (count < 4)
            throw new InvalidOperationException($"{target.Stem}: required facial curves could not be mapped.");
    }

    private static IEnumerable<string> ChangedBones(Target t)
    {
        if (t.Id.StartsWith("AL_01.", StringComparison.Ordinal))
            return new[] { "spine_02", "spine_03", "spine_04", "head" };
        if (!t.Recovery) return Array.Empty<string>();
        bool first = t.Id.EndsWith("_01", StringComparison.Ordinal);
        var side = first ? "_l" : "_r";
        var bones = new List<string> { "neck_01", "neck_02", "head" };
        bones.AddRange(new[] { "upperarm", "lowerarm", "hand", "thigh", "calf", "foot" }.Select(b => b + side));
        if (!first && !t.Female) bones.AddRange(new[] { "lowerarm_l", "hand_l" });
        return bones;
    }

    private static EditorCurveBinding[] RotationSet(EditorCurveBinding[] bindings, string bone)
    {
        return "xyzw".Select(axis => bindings.Single(b => b.type == typeof(Transform) &&
            b.path.EndsWith("/" + bone, StringComparison.Ordinal) &&
            b.propertyName == "m_LocalRotation." + axis)).ToArray();
    }

    private static Quaternion ReadQuaternion(AnimationCurve[] c, float t) =>
        new Quaternion(c[0].Evaluate(t), c[1].Evaluate(t), c[2].Evaluate(t), c[3].Evaluate(t)).normalized;

    private static AnimationCurve FitDuration(AnimationCurve curve, float sourceLength, float length)
    {
        var ratio = length / sourceLength;
        var keys = curve.keys;
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i].time *= ratio;
            keys[i].inTangent /= ratio;
            keys[i].outTangent /= ratio;
        }
        return new AnimationCurve(keys) { preWrapMode = curve.preWrapMode, postWrapMode = curve.postWrapMode };
    }
}


