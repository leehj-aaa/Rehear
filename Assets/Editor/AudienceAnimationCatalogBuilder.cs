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
        RebuildCatalog(true);
    }

    internal static void RebuildCatalog(bool interactive)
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

        EnsureTypingLoop();
        AddSharedActClips(entries);
        AddFaceClips(entries);
        AddStrongReactionFaces(entries);
        AddReviewedTransitions(entries);
        foreach (var entry in entries.Values) SetMotionBlending(entry);

        foreach (var previous in catalog.Entries)
        {
            if (AudienceAnimationCatalog.IsClarityRecovery(previous.variationId))
                entries[previous.variationId] = previous;
            else if (entries.TryGetValue(AudienceAnimationCatalog.CanonicalVariationId(previous.variationId), out var current))
            {
                current.oneShot = previous.oneShot || PlaysOnce(current.variationId);
                current.maleComprehensionCueTime = previous.maleComprehensionCueTime;
                current.femaleComprehensionCueTime = previous.femaleComprehensionCueTime;
                // The gender FBX is authoritative. Only CT_04 needs the dedicated
                // retargeted copy above; old V4 overrides must not hide new exports.
                // Preserve separately authored faces, but never revive stale approval
                // curves when the replacement approval FBX has no facial animation.
                if (current.variationId != "EM_01.approving_smile")
                {
                    current.maleFace ??= previous.maleFace;
                    current.femaleFace ??= previous.femaleFace;
                }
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
        AssetDatabase.SaveAssetIfDirty(catalog);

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

        if (interactive)
        {
            Selection.activeObject = catalog;
            EditorGUIUtility.PingObject(catalog);
        }
    }

    private static void EnsureTypingLoop()
    {
        if (AssetImporter.GetAtPath(ClipsRoot + "/ACT_01_LaptopTyping.fbx") is not ModelImporter importer) return;
        var clips = importer.clipAnimations;
        if (clips.Length == 0) clips = importer.defaultClipAnimations;
        if (clips.Length != 1 || clips[0].loopTime) return;
        clips[0].loopTime = true;
        importer.clipAnimations = clips;
        importer.SaveAndReimport();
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
            var curves = ReadFaceCurves(clip);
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

    // Clips that hold folded or crossed arms from their first frame, rebuilt with an authored entry from and exit to the
    // listening pose (ClaudeReview/*_EntryExit, built by _Blender/claude_review_build_all.sh). femaleEnd / maleEnd are
    // the last frame of the held body, counted from 0 (the build reports count from 1).
    // hold: posture loops keep the body looping between entry and exit until the next posture arrives; reactions that
    // play once only swap to the wrapped clip, which starts and ends in the listening pose.
    private static readonly (string id, string file, float femaleEnd, float maleEnd, bool hold)[] ReviewedEntryExit =
    {
        ("CT_05.trying_to_understand", "CT_05_TryingToUnderstand_EntryExit", 400f, 407f, true),
        ("CT_05.confused_glance", "CT_05_ConfusedGlance_EntryExit", 400f, 407f, true),
        ("CT_05.head_tilt_recheck", "CT_05_HeadTiltRecheck_EntryExit", 400f, 407f, true),
        ("EM_07.closed_posture_negative", "EM_07_ClosedPosture_EntryExit", 640f, 648f, true),
        ("AL_03.low_engagement_positive", "AL_03_LowEngagement_EntryExit", 292f, 407f, true),
        // 2026-11-22 transition audit (_Blender/Review/TRANSITIONS/transition_audit.csv)
        ("CT_06.confused_skeptical", "CT_06_ConfusedSkeptical_EntryExit", 400f, 407f, true),
        ("CT_07.lost_understanding", "CT_07_LostUnderstanding_EntryExit", 400f, 406f, true),
        ("CT_07.low_response_flat", "CT_07_LowResponseFlat_EntryExit", 400f, 406f, true),
        ("CT_08.collapsed_posture_confusion", "CT_08_CollapsedPosture_EntryExit", 638f, 644f, true),
        ("CT_08.strong_confusion_disengagement", "CT_08_StrongConfusion_EntryExit", 638f, 644f, true),
        ("EM_07.disengaged_negative", "EM_07_DisengagedNegative_EntryExit", 640f, 648f, true),
        ("AL_03.passive_acceptance", "AL_03_PassiveAcceptance_EntryExit", 292f, 407f, true),
        ("CT_06.furrowed_head_tilt", "CT_06_FurrowedHeadTilt_EntryExit", 0f, 0f, false),
        ("CT_06.skeptical_slide_check", "CT_06_SkepticalSlideCheck_EntryExit", 0f, 0f, false),
        ("CT_07.off_target_gaze", "CT_07_OffTargetGaze_EntryExit", 0f, 0f, false),
        ("CT_08.gaze_withdrawal_confusion", "CT_08_GazeWithdrawalConfusion_EntryExit", 0f, 0f, false),
        ("EM_05.restrained_disagreement", "EM_05_RestrainedDisagreement_EntryExit", 0f, 0f, false),
        ("EM_05.skeptical_monitoring", "EM_05_SkepticalMonitoring_EntryExit", 0f, 0f, false),
        ("EM_07.gaze_withdrawal_negative", "EM_07_GazeWithdrawalNegative_EntryExit", 0f, 0f, false),
    };

    private static bool HasReviewedEntryExit(string id) =>
        Array.Exists(ReviewedEntryExit, pose => string.Equals(pose.id, id, StringComparison.OrdinalIgnoreCase));

    private static void AddReviewedTransitions(Dictionary<string, AudienceAnimationCatalog.Entry> entries)
    {
        const string folder = ClipsRoot + "/ClaudeReview/";
        foreach (var (id, file, femaleEnd, maleEnd, hold) in ReviewedEntryExit)
        {
            if (!entries.TryGetValue(id, out var entry)) continue;
            var male = LoadMainAnimationClip(folder + file + "_M.fbx");
            var female = LoadMainAnimationClip(folder + file + "_F.fbx");
            if (!male || !female) continue;
            entry.maleClip = male;
            entry.femaleClip = female;
            if (!hold || maleEnd <= 48f || femaleEnd <= 42f) continue;
            entry.malePoseHoldRange = new Vector2(48f / 30f, maleEnd / 30f);
            entry.femalePoseHoldRange = new Vector2(42f / 30f, femaleEnd / 30f);
        }
        var typing = GetOrCreateEntry("ACT_01.typing_slide_look", entries);
        typing.maleClip = LoadMainAnimationClip(folder + "ACT_01_TypingPauseLook_M.fbx");
        typing.femaleClip = LoadMainAnimationClip(folder + "ACT_01_TypingPauseLook_F.fbx");
        typing.oneShot = true;
        var note = GetOrCreateEntry("ACT_09.note_taking_long", entries);
        note.maleClip = LoadMainAnimationClip(folder + "ACT_09_NoteTakingLoop_M.fbx");
        note.femaleClip = LoadMainAnimationClip(folder + "ACT_09_NoteTakingLoop_F.fbx");
        note.malePoseHoldRange = new Vector2(45f / 30f, 345f / 30f);
        note.femalePoseHoldRange = new Vector2(39f / 30f, 300f / 30f);
    }

    internal static void SetMotionBlending(AudienceAnimationCatalog.Entry entry)
    {
        string id = entry.variationId;
        bool review = AudienceAnimationCatalog.IsReservedEvaluation(id);
        bool offTask = AudienceAnimationCatalog.IsOffTask(id);
        bool reaction = id.StartsWith("RX_", StringComparison.OrdinalIgnoreCase);
        // Wrapped clips start and end in the listening pose, whether they hold in between or play once.
        bool authoredEntry = HasReviewedEntryExit(id) && entry.maleClip && entry.femaleClip &&
            AssetDatabase.GetAssetPath(entry.maleClip).Contains("/ClaudeReview/") &&
            AssetDatabase.GetAssetPath(entry.femaleClip).Contains("/ClaudeReview/");
        if (review || offTask || reaction || authoredEntry)
        {
            // Clips authored on the writing or typing loop start from that loop, not from the listening pose.
            entry.startsNeutral = id is not ("RX_01.pen_pause_look" or "RX_02.typing_compare" or
                "RX_07.underline" or "RX_08.pen_rest_lean_back" or "RX_13.note_nod" or "RX_14.typing_nod"
                or "RX_26.note_doubt" or "RX_27.typing_doubt");
            entry.blendInSeconds = reaction ? .27f : authoredEntry ? .38f : .32f;
            entry.blendOutSeconds = reaction ? .34f : .40f;
        }
        if (offTask || reaction || id.StartsWith("FX_", StringComparison.Ordinal)) entry.oneShot = true;
        bool fullBodyReaction = id is "RX_24.slow_head_shake" or "RX_26.note_doubt" or "RX_27.typing_doubt"
            or "RX_28.not_sure_wobble" or "RX_29.interested_lean_in" or "RX_30.disappointed_sigh";
        entry.upperBodyOnly = (offTask && id != "DX_04.cheek_slump") || (reaction && !fullBodyReaction);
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
                if (variationId == "EM_01.approving_smile" || variationId.StartsWith("FX_", StringComparison.Ordinal))
                    entry.maleFace = ReadFaceCurves(clip, variationId.StartsWith("FX_", StringComparison.Ordinal));
            }
            else
            {
                entry.femaleClip = clip;
                if (variationId == "EM_01.approving_smile" || variationId.StartsWith("FX_", StringComparison.Ordinal))
                    entry.femaleFace = ReadFaceCurves(clip, variationId.StartsWith("FX_", StringComparison.Ordinal));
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

    // Reactions authored to leave and return to their base pose play once: yawns, off-task motions (DX_),
    // reserved evaluation (EM_09) and evaluative reactions (RX_).
    private static bool PlaysOnce(string variationId) =>
        AudienceAnimationCatalog.IsYawn(variationId) ||
        AudienceAnimationCatalog.IsOffTask(variationId) ||
        AudienceAnimationCatalog.IsReservedEvaluation(variationId) ||
        variationId.StartsWith("RX_", StringComparison.OrdinalIgnoreCase);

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
                variationId = variationId,
                oneShot = PlaysOnce(variationId)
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

        return AudienceAnimationCatalog.CanonicalVariationId(behaviorId + "." + variationName);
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
