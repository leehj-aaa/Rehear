using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Every audience clip is exported with one character's face meshes (FT2 or MY2), and Unity binds blend-shape
/// curves by renderer name. On import, copy each animated face curve to the matching renderer of every listener
/// that can play the clip, so all five women / all five men share the clip's expression as well as its body motion.
/// </summary>
internal sealed class RehearCt05ClipImporter : AssetPostprocessor
{
    private static readonly string[] MaleRigs = { "MY2", "MU2", "ME2", "MG2" };
    private static readonly string[] FemaleRigs = { "FT2", "FK2", "FF2", "FM2", "FH2" };
    private static readonly string[] AllRigs = { "MY2", "MU2", "ME2", "MG2", "FT2", "FK2", "FF2", "FM2", "FH2" };
    private static readonly string[] Beards = { "S_MU2_Beard", "B4MG2_Beard" };

    private void OnPostprocessAnimation(GameObject root, AnimationClip clip)
    {
        if (!assetPath.StartsWith("Assets/06_Animation/Clips/", StringComparison.Ordinal) ||
            !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) return;
        var file = Path.GetFileNameWithoutExtension(assetPath);
        // _F / _M clips are played by one gender; unsuffixed clips (ACT_01, ACT_03...) are played by both.
        string[] targets = file.EndsWith("_F", StringComparison.Ordinal) || assetPath.Contains("/Female/") ? FemaleRigs
            : file.EndsWith("_M", StringComparison.Ordinal) || assetPath.Contains("/Male/") ? MaleRigs : AllRigs;

        StripSharedFaceBones(clip);

        var existing = new HashSet<string>();
        var bindings = AnimationUtility.GetCurveBindings(clip);
        foreach (var binding in bindings)
            if (binding.type == typeof(SkinnedMeshRenderer)) existing.Add(binding.path + "|" + binding.propertyName);

        var paths = new List<EditorCurveBinding>();
        var curves = new List<AnimationCurve>();
        foreach (var binding in bindings)
        {
            if (binding.type != typeof(SkinnedMeshRenderer) ||
                !binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;

            // Blender appends ".001" to duplicate object names; the renderer path is a single name.
            var sourceName = binding.path;
            int suffix = sourceName.LastIndexOf('.');
            if (suffix >= 0) sourceName = sourceName.Substring(0, suffix);
            string sourceRig = Array.Find(AllRigs, rig => sourceName.StartsWith(rig + "_", StringComparison.Ordinal));
            if (sourceRig == null) continue;
            var part = sourceName.Substring(sourceRig.Length);
            if (part == "_Skin_Head_Heels_up") part = "_Skin_Head";
            if (part.StartsWith("_Skin_Arm", StringComparison.Ordinal) ||
                part.StartsWith("_Skin_Leg", StringComparison.Ordinal)) continue;

            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null || IsZero(curve)) continue;   // a shape that never moves needs no copies
            foreach (var rig in targets)
            {
                string renderer = part == "_Skin_Head" && (rig is "FT2" or "FM2")
                    ? rig + "_Skin_Head_Heels_up" : rig + part;
                Add(renderer, binding, curve, existing, paths, curves);
            }
            // Facial hair carries the same mouth and cheek shapes as the head.
            if (part == "_Skin_Head" && targets != FemaleRigs)
                foreach (string beard in Beards) Add(beard, binding, curve, existing, paths, curves);
        }
        if (paths.Count != 0) AnimationUtility.SetEditorCurves(clip, paths.ToArray(), curves.ToArray());
    }

    private static void Add(string renderer, EditorCurveBinding source, AnimationCurve curve, HashSet<string> existing,
        List<EditorCurveBinding> paths, List<AnimationCurve> curves)
    {
        if (!existing.Add(renderer + "|" + source.propertyName)) return;
        paths.Add(EditorCurveBinding.FloatCurve(renderer, source.type, source.propertyName));
        curves.Add(curve);
    }

    /// <summary>
    /// The body bones are the same on every listener, but the bones under the head sit where each face needs them
    /// (chin, jaw, cheeks and lips differ by up to 1.5 cm). A clip is exported from one character's rig with a key on
    /// every bone, so it would pull every other face onto that character's bone placement: a pointed chin, puffed
    /// cheeks, dented mouth corners. No clip moves these bones (expressions are blend shapes), so drop their curves
    /// and let each listener keep their own face. A head bone that really moves in a clip keeps its curves.
    /// </summary>
    internal static int StripSharedFaceBones(AnimationClip clip)
    {
        var byPath = new Dictionary<string, List<EditorCurveBinding>>();
        foreach (var binding in AnimationUtility.GetCurveBindings(clip))
        {
            if (binding.type != typeof(Transform) || binding.path.IndexOf("/head/", StringComparison.Ordinal) < 0) continue;
            if (!byPath.TryGetValue(binding.path, out var list)) byPath[binding.path] = list = new List<EditorCurveBinding>();
            list.Add(binding);
        }
        var remove = new List<EditorCurveBinding>();
        foreach (var bone in byPath.Values)
        {
            bool still = true;
            foreach (var binding in bone)
            {
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                if (curve == null || IsConstant(curve)) continue;
                still = false;
                break;
            }
            if (still) remove.AddRange(bone);
        }
        if (remove.Count != 0) AnimationUtility.SetEditorCurves(clip, remove.ToArray(), new AnimationCurve[remove.Count]);
        return remove.Count;
    }

    private static bool IsConstant(AnimationCurve curve)
    {
        var keys = curve.keys;
        for (int i = 1; i < keys.Length; i++)
            if (Mathf.Abs(keys[i].value - keys[0].value) > .002f) return false;   // export noise is about 0.0001
        return true;
    }

    private static bool IsZero(AnimationCurve curve)
    {
        foreach (var key in curve.keys)
            if (Mathf.Abs(key.value) > .0001f) return false;
        return true;
    }
}
