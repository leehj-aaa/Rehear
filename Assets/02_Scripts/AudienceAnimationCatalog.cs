using System;
using System.Collections.Generic;
using UnityEngine;

public enum AudienceGender
{
    Male,
    Female
}

[CreateAssetMenu(
    fileName = "AudienceAnimationCatalog",
    menuName = "Rehear/AI/Audience Animation Catalog"
)]
public class AudienceAnimationCatalog :
    ScriptableObject
{
    public static bool IsClarityRecovery(string id) =>
        id != null && id.StartsWith("CT_04.clarity_recovery_", StringComparison.Ordinal);

    public const string CoveredYawn = "ACT_12.yawn_01";
    public const string PenEvidenceReview = "RX_25.pen_check_look_up";
    public const string UncoveredYawn = "ACT_12.yawn_02";
    public static bool IsYawn(string id) => id is CoveredYawn or UncoveredYawn;

    public static bool IsOffTask(string id) => id != null && id.StartsWith("DX_", StringComparison.OrdinalIgnoreCase);

    // EM_09: evaluation held in reserve. A listener who followed a key claim and has not judged it yet weighs it
    // (V mid, E and C mid or high), after a key claim, evidence or result.
    public const string ReservedEvaluationPrefix = "EM_09.";
    public const string ReservedEvaluationTrigger = "reserved_evaluation";
    public const string FoldedArmsReview = "EM_09.folded_arms_review";
    public const string CompactFoldedReview = "EM_09.folded_arms_review_compact";
    public static bool IsReservedEvaluation(string id) =>
        id != null && id.StartsWith(ReservedEvaluationPrefix, StringComparison.Ordinal);

    public static bool IsFaceReaction(string id) => IsStrongFaceReaction(id) || id is
        "EM_01.approving_smile" or "EM_05.restrained_disagreement";

    public static bool IsStrongBodyReaction(string id) => id is "RX_19.firm_disagree" or "RX_20.skeptical_really"
        or "RX_21.oh_i_see" or "RX_22.bright_agree" or "RX_23.amused_chuckle" or "RX_24.slow_head_shake"
        or "RX_26.note_doubt" or "RX_27.typing_doubt" or "RX_28.not_sure_wobble"
        or "RX_29.interested_lean_in" or "RX_30.disappointed_sigh";

    public static bool IsStrongFaceReaction(string id) => id is "FX_15.disagree_scowl" or "FX_16.oh_to_smile" or "FX_17.amused_grin"
        or "FX_18.impressed_not_bad" or "FX_19.sidelong_doubt";

    public static string CanonicalVariationId(string id) =>
        string.Equals(id, "ACT_09.notetaking", StringComparison.OrdinalIgnoreCase)
            ? "ACT_09.note_taking" : id;

    public static string BlendShapeKey(string name) => name.Substring(name.LastIndexOf('.') + 1);

    [Serializable]
    public class FaceCurve
    {
        public string shape;
        public AnimationCurve weight;
    }

    [Serializable]
    public class Entry
    {
        public string variationId;
        public AnimationClip maleClip;
        public AnimationClip femaleClip;
        public bool oneShot;
        public float blendInSeconds;
        public float blendOutSeconds;
        public bool startsNeutral;
        public bool upperBodyOnly;
        public Vector2 malePoseHoldRange;
        public Vector2 femalePoseHoldRange;
        public float maleComprehensionCueTime;
        public float femaleComprehensionCueTime;
        public FaceCurve[] maleFace;
        public FaceCurve[] femaleFace;
    }

    [SerializeField]
    private List<Entry> entries =
        new List<Entry>();

    private Dictionary<string, Entry>
        entryMap;

    // Both study rooms share this asset and its clip dependencies. Keep them
    // resident through the lightweight survey/registration scene.
    private static AudienceAnimationCatalog studyCatalog;

    internal static void RetainForStudy(AudienceAnimationCatalog catalog) => studyCatalog = catalog;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ReleaseStudyCatalog() => studyCatalog = null;

    public IReadOnlyList<Entry> Entries =>
        entries;

    private void OnEnable()
    {
        BuildRuntimeMap();
    }

    public bool TryGetClip(
        string variationId,
        AudienceGender gender,
        out AnimationClip clip)
    {
        return TryResolveClip(variationId, gender, out clip, out _);
    }

    public bool TryResolveClip(string variationId, AudienceGender gender,
        out AnimationClip clip, out string canonicalId)
    {
        clip = null;
        canonicalId = null;

        if (string.IsNullOrWhiteSpace(
                variationId))
        {
            return false;
        }

        if (entryMap == null)
            BuildRuntimeMap();

        string key =
            NormalizeKey(variationId);

        if (!entryMap.TryGetValue(
                key,
                out Entry entry))
        {
            return false;
        }

        clip =
            gender == AudienceGender.Male
                ? entry.maleClip
                : entry.femaleClip;

        canonicalId = CanonicalVariationId(entry.variationId);
        return clip != null;
    }

    private void BuildRuntimeMap()
    {
        entryMap =
            new Dictionary<string, Entry>();

        if (entries == null)
            return;

        foreach (Entry entry in entries)
        {
            if (entry == null ||
                string.IsNullOrWhiteSpace(
                    entry.variationId))
            {
                continue;
            }

            string key =
                NormalizeKey(
                    entry.variationId
                );

            entryMap[key] = entry;
        }

        // Both source clips include crossing and uncrossing, with opposite arm placement on each rig.
        AddReviewPose(FoldedArmsReview, "EM_07.closed_posture_negative");
        AddReviewPose(CompactFoldedReview, "AL_03.low_engagement_positive");
    }

    private void AddReviewPose(string variation, string source)
    {
        if (!entryMap.TryGetValue(NormalizeKey(source), out var pose) ||
            pose.malePoseHoldRange.y <= pose.malePoseHoldRange.x ||
            pose.femalePoseHoldRange.y <= pose.femalePoseHoldRange.x) return;

        entryMap[NormalizeKey(variation)] = new Entry
        {
            variationId = variation,
            maleClip = pose.maleClip,
            femaleClip = pose.femaleClip,
            malePoseHoldRange = pose.malePoseHoldRange,
            femalePoseHoldRange = pose.femalePoseHoldRange,
            blendInSeconds = pose.blendInSeconds,
            blendOutSeconds = pose.blendOutSeconds,
            startsNeutral = pose.startsNeutral
        };
    }

    public float ComprehensionCueTime(string variationId, AudienceGender gender)
    {
        if (entryMap == null) BuildRuntimeMap();
        if (!entryMap.TryGetValue(NormalizeKey(variationId), out var entry)) return 0f;
        return gender == AudienceGender.Male ? entry.maleComprehensionCueTime : entry.femaleComprehensionCueTime;
    }

    public bool IsOneShot(string variationId)
    {
        if (entryMap == null) BuildRuntimeMap();
        return entryMap.TryGetValue(NormalizeKey(variationId), out var entry) && entry.oneShot;
    }

    public Vector2 PoseHoldRange(string variationId, AudienceGender gender)
    {
        if (entryMap == null) BuildRuntimeMap();
        if (!entryMap.TryGetValue(NormalizeKey(variationId), out var entry)) return Vector2.zero;
        return gender == AudienceGender.Female ? entry.femalePoseHoldRange : entry.malePoseHoldRange;
    }

    public Entry MotionSettings(string variationId)
    {
        if (entryMap == null) BuildRuntimeMap();
        return entryMap.TryGetValue(NormalizeKey(variationId), out var entry) ? entry : null;
    }

    public FaceCurve[] GetFaceCurves(string variationId, AudienceGender gender)
    {
        if (entryMap == null) BuildRuntimeMap();
        if (!entryMap.TryGetValue(NormalizeKey(variationId), out var entry)) return null;
        return gender == AudienceGender.Female ? entry.femaleFace : entry.maleFace;
    }

    private string NormalizeKey(
        string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return value
            .Trim()
            .ToLowerInvariant()
            .Replace(" ", string.Empty)
            .Replace("-", string.Empty)
            .Replace("_", string.Empty);
    }

#if UNITY_EDITOR
    private void OnValidate() => BuildRuntimeMap();

    public void EditorSetEntries(
        List<Entry> newEntries)
    {
        entries =
            newEntries ??
            new List<Entry>();

        foreach (var entry in entries)
        {
            if (entry?.variationId == PenEvidenceReview)
                entry.startsNeutral = false;
        }
        BuildRuntimeMap();
    }
#endif
}
