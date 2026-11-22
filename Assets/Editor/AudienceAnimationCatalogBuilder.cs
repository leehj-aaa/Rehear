#if UNITY_EDITOR

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class AudienceAnimationCatalogBuilder
{
    private const string ClipsRoot =
        "Assets/06_Animation/Clips";

    private const string MaleFolder =
        ClipsRoot + "/Male";

    private const string FemaleFolder =
        ClipsRoot + "/Female";

    private const string CatalogFolder =
        "Assets/Settings";

    private const string CatalogPath =
        CatalogFolder +
        "/AudienceAnimationCatalog.asset";

    [MenuItem(
        "Rehear/AI/Rebuild Audience Animation Catalog"
    )]
    public static void RebuildCatalog()
    {
        EnsureCatalogFolderExists();

        AudienceAnimationCatalog catalog =
            AssetDatabase.LoadAssetAtPath<
                AudienceAnimationCatalog
            >(CatalogPath);

        if (catalog == null)
        {
            catalog =
                ScriptableObject.CreateInstance<
                    AudienceAnimationCatalog
                >();

            AssetDatabase.CreateAsset(
                catalog,
                CatalogPath
            );
        }

        Dictionary<
            string,
            AudienceAnimationCatalog.Entry
        > entries =
            new Dictionary<
                string,
                AudienceAnimationCatalog.Entry
            >(
                StringComparer.OrdinalIgnoreCase
            );

        AddGenderFolder(
            MaleFolder,
            AudienceGender.Male,
            entries
        );

        AddGenderFolder(
            FemaleFolder,
            AudienceGender.Female,
            entries
        );

        AddSharedActClips(entries);
        AddFaceClips(entries);
        AddStrongReactionFaces(entries);

        foreach (var previous in catalog.Entries)
        {
            if (AudienceAnimationCatalog.IsClarityRecovery(previous.variationId))
                entries[previous.variationId] = previous;
            else if (previous.oneShot && entries.TryGetValue(previous.variationId, out var current))
            {
                current.oneShot = true;
                // Keep installed, retargeted Generic clips when rebuilding the catalog.
                if (previous.maleClip && AssetDatabase.GetAssetPath(previous.maleClip).StartsWith(ClipsRoot + "/Recovery/", StringComparison.Ordinal))
                    current.maleClip = previous.maleClip;
                if (previous.femaleClip && AssetDatabase.GetAssetPath(previous.femaleClip).StartsWith(ClipsRoot + "/Recovery/", StringComparison.Ordinal))
                    current.femaleClip = previous.femaleClip;
            }
        }

        List<AudienceAnimationCatalog.Entry>
            sortedEntries =
                entries.Values
                    .OrderBy(
                        entry =>
                            entry.variationId
                    )
                    .ToList();

        catalog.EditorSetEntries(
            sortedEntries
        );

        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        int maleCount =
            sortedEntries.Count(
                entry =>
                    entry.maleClip != null
            );

        int femaleCount =
            sortedEntries.Count(
                entry =>
                    entry.femaleClip != null
            );

        Debug.Log(
            "[Animation Catalog] 생성 완료" +
            "\n전체 Variation: " +
            sortedEntries.Count +
            "\nMale Clip: " +
            maleCount +
            "\nFemale Clip: " +
            femaleCount +
            "\n경로: " +
            CatalogPath
        );

        Selection.activeObject = catalog;
        EditorGUIUtility.PingObject(catalog);
    }

    private static void AddStrongReactionFaces(Dictionary<string, AudienceAnimationCatalog.Entry> entries)
    {
        foreach (var entry in entries.Values)
        {
            if (!AudienceAnimationCatalog.IsStrongBodyReaction(entry.variationId) &&
                !AudienceAnimationCatalog.IsStrongFaceReaction(entry.variationId)) continue;
            if (entry.maleClip) entry.maleFace = ReadFaceCurves(entry.maleClip, expressionOnly: true);
            if (entry.femaleClip) entry.femaleFace = ReadFaceCurves(entry.femaleClip, expressionOnly: true);
        }
    }

    internal static AudienceAnimationCatalog.FaceCurve[] ReadFaceCurves(AnimationClip clip, bool expressionOnly = false)
    {
        var channels = AnimationUtility.GetCurveBindings(clip)
            .Where(binding => binding.type == typeof(SkinnedMeshRenderer) &&
                binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
            .GroupBy(binding => AudienceAnimationCatalog.BlendShapeKey(binding.propertyName),
                StringComparer.OrdinalIgnoreCase)
            .Select(group => new AudienceAnimationCatalog.FaceCurve
            {
                shape = group.Key,
                weight = group.Select(binding => AnimationUtility.GetEditorCurve(clip, binding))
                    .FirstOrDefault(curve => curve != null && curve.keys.Any(key => key.value != 0f))
            })
            .Where(channel => channel.weight != null).ToArray();
        if (!expressionOnly) return channels;
        // Add only the authored expression change to the actor's live facial pose.
        foreach (var channel in channels)
        {
            var keys = channel.weight.keys;
            float neutral = keys[0].value;
            for (int i = 0; i < keys.Length; i++) keys[i].value -= neutral;
            channel.weight = new AnimationCurve(keys);
        }
        return channels.Where(channel => channel.weight.keys.Any(key => Mathf.Abs(key.value) > .25f)).ToArray();
    }

    private static void AddFaceClips(Dictionary<string, AudienceAnimationCatalog.Entry> entries)
    {
        const string faceFolder = ClipsRoot + "/Face";
        if (!AssetDatabase.IsValidFolder(faceFolder)) return;
        foreach (string guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { faceFolder }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string stem = Path.GetFileNameWithoutExtension(path);
            bool female = stem.EndsWith("_F", StringComparison.OrdinalIgnoreCase);
            if (!female && !stem.EndsWith("_M", StringComparison.OrdinalIgnoreCase)) continue;
            string variation = CreateVariationId(stem);
            if (!AudienceAnimationCatalog.IsFaceReaction(variation)) continue;
            var clip = LoadMainAnimationClip(path);
            if (!clip) continue;
            var curves = AnimationUtility.GetCurveBindings(clip)
                .Where(binding => binding.type == typeof(SkinnedMeshRenderer) &&
                    binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                .GroupBy(binding => AudienceAnimationCatalog.BlendShapeKey(binding.propertyName),
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => new AudienceAnimationCatalog.FaceCurve
                {
                    shape = group.Key,
                    weight = AnimationUtility.GetEditorCurve(clip, group.First())
                })
                .Where(channel => channel.weight != null && channel.weight.length > 0).ToArray();
            if (curves.Length == 0)
            {
                Debug.LogWarning("Audience face clip has no blend shape curves: " + path);
                continue;
            }
            var entry = GetOrCreateEntry(variation, entries);
            if (female) entry.femaleFace = curves;
            else entry.maleFace = curves;
        }
    }

    private static void AddGenderFolder(
        string folder,
        AudienceGender gender,
        Dictionary<
            string,
            AudienceAnimationCatalog.Entry
        > entries)
    {
        string[] guids =
            AssetDatabase.FindAssets(
                "t:Model",
                new[] { folder }
            );

        foreach (string guid in guids)
        {
            string assetPath =
                AssetDatabase.GUIDToAssetPath(
                    guid
                );

            string normalizedPath =
                assetPath.Replace("\\", "/");

            // 백업 폴더의 중복 클립은 제외한다.
            if (
                normalizedPath.Contains(
                    "/_backup_before_edit/",
                    StringComparison.OrdinalIgnoreCase
                ))
            {
                continue;
            }

            // 요청한 성별 폴더 아래의 FBX만 처리한다.
            if (!normalizedPath.EndsWith(
                    ".fbx",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string fileName =
                Path.GetFileNameWithoutExtension(
                    normalizedPath
                );

            string variationId =
                CreateVariationId(
                    fileName
                );
            if (AudienceAnimationCatalog.IsClarityRecovery(variationId)) continue;

            AnimationClip clip =
                LoadMainAnimationClip(
                    normalizedPath
                );

            if (clip == null ||
                string.IsNullOrWhiteSpace(
                    variationId))
            {
                continue;
            }

            AudienceAnimationCatalog.Entry entry =
                GetOrCreateEntry(
                    variationId,
                    entries
                );

            if (gender ==
                AudienceGender.Male)
            {
                entry.maleClip = clip;
            }
            else
            {
                entry.femaleClip = clip;
            }
        }
    }

    private static void AddSharedActClips(
        Dictionary<
            string,
            AudienceAnimationCatalog.Entry
        > entries)
    {
        string[] guids =
            AssetDatabase.FindAssets(
                "t:Model",
                new[] { ClipsRoot }
            );

        foreach (string guid in guids)
        {
            string assetPath =
                AssetDatabase.GUIDToAssetPath(
                    guid
                ).Replace("\\", "/");

            if (!assetPath.EndsWith(
                    ".fbx",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string parentFolder =
                Path.GetDirectoryName(
                    assetPath
                )?.Replace("\\", "/");

            // Male/Female 하위 폴더가 아닌
            // Clips 루트의 ACT 파일만 사용한다.
            if (!string.Equals(
                    parentFolder,
                    ClipsRoot,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string fileName =
                Path.GetFileNameWithoutExtension(
                    assetPath
                );

            if (!fileName.StartsWith(
                    "ACT_",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string variationId =
                CreateVariationId(
                    fileName
                );

            AnimationClip clip =
                LoadMainAnimationClip(
                    assetPath
                );

            if (clip == null ||
                string.IsNullOrWhiteSpace(
                    variationId))
            {
                continue;
            }

            AudienceAnimationCatalog.Entry entry =
                GetOrCreateEntry(
                    variationId,
                    entries
                );

            // Explicit root-folder gender variants override the shared fallback,
            // regardless of AssetDatabase enumeration order.
            if (fileName.EndsWith("_F", StringComparison.OrdinalIgnoreCase))
                entry.femaleClip = clip;
            else if (fileName.EndsWith("_M", StringComparison.OrdinalIgnoreCase))
                entry.maleClip = clip;
            else
            {
                if (entry.maleClip == null) entry.maleClip = clip;
                if (entry.femaleClip == null) entry.femaleClip = clip;
            }
        }
    }

    private static AudienceAnimationCatalog.Entry
        GetOrCreateEntry(
            string variationId,
            Dictionary<
                string,
                AudienceAnimationCatalog.Entry
            > entries)
    {
        if (entries.TryGetValue(
                variationId,
                out AudienceAnimationCatalog.Entry
                    existing))
        {
            return existing;
        }

        AudienceAnimationCatalog.Entry entry =
            new AudienceAnimationCatalog.Entry
            {
                variationId = variationId
            };

        entries.Add(
            variationId,
            entry
        );

        return entry;
    }

    private static AnimationClip LoadMainAnimationClip(
        string assetPath)
    {
        UnityEngine.Object[] assets =
            AssetDatabase.LoadAllAssetsAtPath(
                assetPath
            );

        AnimationClip clip =
            assets
                .OfType<AnimationClip>()
                .FirstOrDefault(
                    candidate =>
                        !candidate.name.StartsWith(
                            "__preview__",
                            StringComparison.OrdinalIgnoreCase
                        )
                );

        if (clip == null)
        {
            Debug.LogWarning(
                "[Animation Catalog] AnimationClip을 " +
                "찾지 못했습니다." +
                "\n" + assetPath
            );
        }

        return clip;
    }

    private static string CreateVariationId(
        string fileName)
    {
        if (string.IsNullOrWhiteSpace(
                fileName))
        {
            return "";
        }

        string normalized =
            fileName
                .Trim()
                .Replace(" ", "_")
                .Replace("-", "_");

        // 성별 접미사 제거
        normalized =
            RemoveEnding(
                normalized,
                "_M"
            );

        normalized =
            RemoveEnding(
                normalized,
                "_F"
            );

        // Keep ACT_08 L/R as distinct local clips. The server's common
        // ACT_08.side_conversation ID is resolved using the occupied seat.

        string[] parts =
            normalized.Split(
                new[] { '_' },
                StringSplitOptions.RemoveEmptyEntries
            );

        if (parts.Length < 3)
            return "";

        string behaviorId =
            (
                parts[0] +
                "_" +
                parts[1]
            ).ToUpperInvariant();

        string variationName =
            string.Join(
                "_",
                parts.Skip(2)
            ).ToLowerInvariant();

        return behaviorId +
               "." +
               variationName;
    }

    private static string RemoveEnding(
        string value,
        string ending)
    {
        if (value.EndsWith(
                ending,
                StringComparison.OrdinalIgnoreCase))
        {
            return value.Substring(
                0,
                value.Length - ending.Length
            );
        }

        return value;
    }

    private static void EnsureCatalogFolderExists()
    {
        if (AssetDatabase.IsValidFolder(
                CatalogFolder))
        {
            return;
        }

        AssetDatabase.CreateFolder(
            "Assets",
            "Settings"
        );
    }
}

#endif
