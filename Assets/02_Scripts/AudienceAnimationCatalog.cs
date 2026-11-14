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

    public static bool IsFaceReaction(string id) => id is
        "EM_01.approving_smile" or "CT_05.trying_to_understand" or "EM_05.restrained_disagreement";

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
        public FaceCurve[] maleFace;
        public FaceCurve[] femaleFace;
    }

    [SerializeField]
    private List<Entry> entries =
        new List<Entry>();

    private Dictionary<string, Entry>
        entryMap;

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

        canonicalId = entry.variationId;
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
    }

    public bool IsOneShot(string variationId)
    {
        if (entryMap == null) BuildRuntimeMap();
        return entryMap.TryGetValue(NormalizeKey(variationId), out var entry) && entry.oneShot;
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
    public void EditorSetEntries(
        List<Entry> newEntries)
    {
        entries =
            newEntries ??
            new List<Entry>();

        BuildRuntimeMap();
    }
#endif
}
