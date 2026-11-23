#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEngine;

// Import callbacks only enqueue work. Saving the catalog/derived clips happens
// after import has finished, and those generated assets cannot enqueue a loop.
[InitializeOnLoad]
internal sealed class AudienceAnimationAutoRefresh : AssetPostprocessor
{
    private const string Root = "Assets/06_Animation/Clips/";
    private const string CatalogPath = "Assets/Settings/AudienceAnimationCatalog.asset";
    private const string PendingKey = "Rehear.AnimationRefresh.Pending.v1";
    private const string InitialKey = "Rehear.AnimationRefresh.Initial.v1";
    private const string Request = "Temp/RehearAnimationRefresh.request";
    internal const string Report = "Temp/RehearAnimationRefresh.txt";
    private static double readyAt;

    static AudienceAnimationAutoRefresh()
    {
        EditorApplication.update += Tick;
        if (!SessionState.GetBool(InitialKey, false))
        {
            SessionState.SetBool(InitialKey, true);
            if (NeedsStartupRefresh()) Enqueue(new[] { "all" });
        }
    }

    private static bool NeedsStartupRefresh()
    {
        if (!File.Exists(CatalogPath)) return true;
        var catalogTime = File.GetLastWriteTimeUtc(CatalogPath);
        if (File.GetLastWriteTimeUtc("Assets/Editor/AudienceAnimationCatalogBuilder.cs") > catalogTime ||
            File.GetLastWriteTimeUtc("Assets/Editor/RehearClarityRecoveryClips.cs") > catalogTime)
            return true;
        // Changes imported by a running editor are still handled by OnPostprocessAllAssets.
        // Keep startup from synchronously rebuilding a catalog that is already current.
        foreach (string path in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
        {
            string source = path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) ? path[..^5] : path;
            if (IsSource(source) && File.GetLastWriteTimeUtc(path) > catalogTime) return true;
        }
        return false;
    }

    internal static bool IsSource(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) ||
            path.IndexOf("/_backup", StringComparison.OrdinalIgnoreCase) >= 0) return false;
        string relative = path.Substring(Root.Length);
        bool fbx = path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
        if (fbx && relative.StartsWith("ClaudeReview/", StringComparison.OrdinalIgnoreCase)) return true;
        return (fbx && (relative.StartsWith("Male/", StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith("Female/", StringComparison.OrdinalIgnoreCase) ||
                        relative.IndexOf('/') < 0 && relative.StartsWith("ACT_", StringComparison.OrdinalIgnoreCase))) ||
               (relative.StartsWith("Face/", StringComparison.OrdinalIgnoreCase) &&
                (fbx || path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)));
    }

    private static void OnPostprocessAllAssets(string[] imported, string[] deleted,
        string[] moved, string[] movedFrom)
    {
        if (AssetDatabase.IsAssetImportWorkerProcess()) return;
        var sources = imported.Concat(deleted).Concat(moved).Concat(movedFrom).Where(IsSource).ToArray();
        if (sources.Length > 0) Enqueue(sources);
    }

    internal static void Enqueue(IEnumerable<string> paths)
    {
        var pending = SessionState.GetString(PendingKey, "").Split('\n')
            .Where(p => p.Length > 0).Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase);
        SessionState.SetString(PendingKey, string.Join("\n", pending));
        readyAt = EditorApplication.timeSinceStartup + .5d;
    }

    private static void Tick()
    {
        if (AssetDatabase.IsAssetImportWorkerProcess() || EditorApplication.isCompiling ||
            EditorApplication.isUpdating || BuildPipeline.isBuildingPlayer ||
            (EditorApplication.isPlaying && AudienceExperiment.Study != null)) return;
        if (File.Exists(Request))
        {
            var requestedSources = File.ReadAllLines(Request).Where(IsSource).ToArray();
            File.Delete(Request);
            Enqueue(requestedSources.Length == 0 ? new[] { "all" } : requestedSources);
        }
        string pending = SessionState.GetString(PendingKey, "");
        if (pending.Length == 0 || EditorApplication.timeSinceStartup < readyAt) return;
        SessionState.EraseString(PendingKey);
        try { Synchronize(pending.Split('\n')); }
        catch (Exception exception)
        {
            Directory.CreateDirectory("Temp");
            File.WriteAllText(Report, "FAIL " + exception);
            Debug.LogException(exception);
        }
    }

    internal static void Synchronize(string[] sources)
    {
        // The configured import ranges are the source of truth for authored clips.
        AudienceAnimationCatalogBuilder.RebuildCatalog(false);
        if (sources.Contains("all") || sources.Any(p =>
            Path.GetFileName(p).StartsWith("CT_04_clarity_recovery_", StringComparison.OrdinalIgnoreCase)))
            RehearClarityRecoveryClips.Import();
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>(CatalogPath);
        int live = 0;
        foreach (var player in UnityEngine.Object.FindObjectsByType<AudienceAnimationPlayer>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (!player.gameObject.scene.IsValid()) continue;
            player.EditorReloadCatalog(catalog);
            live++;
        }
        var lines = new List<string>
        {
            $"{DateTime.Now:O} synchronized sources={sources.Length}, entries={catalog.Entries.Count}, scene players={live}",
            "Changed sources: " + string.Join(", ", sources)
        };
        foreach (var entry in catalog.Entries)
        {
            foreach (AudienceGender gender in Enum.GetValues(typeof(AudienceGender)))
            {
                var clip = gender == AudienceGender.Male ? entry.maleClip : entry.femaleClip;
                string path = AssetDatabase.GetAssetPath(clip);
                int faces = catalog.GetFaceCurves(entry.variationId, gender)?.Length ?? 0;
                lines.Add($"{(clip ? "OK" : "MISSING")} {entry.variationId} {gender}: {path}; seconds={(clip ? clip.length : 0):F3}; face channels={faces}");
            }
        }
        VerifyRecentSources(catalog, lines);
        Directory.CreateDirectory("Temp");
        File.WriteAllLines(Report, lines);
        Debug.Log("[Animation Auto Refresh] " + lines[0]);
        SceneView.RepaintAll();
    }

    private static void VerifyRecentSources(AudienceAnimationCatalog catalog, List<string> lines)
    {
        var actors = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/03_Prefabs/Audience/Presentation" })
            .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<GameObject>)
            .Where(go => go && go.GetComponent<AudienceAnimationPlayer>()).ToArray();
        int checkedSources = 0, checkedBindings = 0, failures = 0;
        foreach (var entry in catalog.Entries.Where(e => e.variationId.StartsWith("AL_01.") ||
                     e.variationId.StartsWith("CT_01.") || e.variationId.StartsWith("EM_01.")))
        foreach (AudienceGender gender in Enum.GetValues(typeof(AudienceGender)))
        {
            checkedSources++;
            string source = Root + gender + "/" + entry.variationId.Replace('.', '_') +
                (gender == AudienceGender.Male ? "_M.fbx" : "_F.fbx");
            var expected = AssetDatabase.LoadAllAssetsAtPath(source).OfType<AnimationClip>()
                .FirstOrDefault(c => !c.name.StartsWith("__preview__", StringComparison.Ordinal));
            catalog.TryGetClip(entry.variationId, gender, out var actual);
            if (!expected || expected != actual)
            {
                lines.Add("FAIL source reference: " + source);
                failures++;
                continue;
            }
            if (entry.variationId == "EM_01.approving_smile")
            {
                var sourceFace = AudienceAnimationCatalogBuilder.ReadFaceCurves(expected);
                var copiedFace = catalog.GetFaceCurves(entry.variationId, gender);
                bool same = copiedFace != null && sourceFace.Length == copiedFace.Length && sourceFace.All(c =>
                    copiedFace.Any(copy => copy.shape == c.shape && copy.weight.keys.SequenceEqual(c.weight.keys)));
                if (!same) { lines.Add("FAIL copied face curves: " + source); failures++; }
            }
            var importer = AssetImporter.GetAtPath(source) as ModelImporter;
            var authored = importer?.defaultClipAnimations;
            var configured = importer?.clipAnimations;
            if (authored?.Length == 1 && configured?.Length == 1 &&
                (Mathf.Abs(authored[0].firstFrame - configured[0].firstFrame) > 1.1f ||
                 Mathf.Abs(authored[0].lastFrame - configured[0].lastFrame) > 1.1f))
                lines.Add($"REVIEW frame range {source}: source={authored[0].firstFrame}-{authored[0].lastFrame}; import={configured[0].firstFrame}-{configured[0].lastFrame}");
            var bodyPaths = AnimationUtility.GetCurveBindings(actual)
                .Where(b => b.type == typeof(Transform) && b.path.Length > 0 &&
                    b.path.IndexOf("/head/", StringComparison.Ordinal) < 0)
                .Select(b => b.path).Distinct().ToArray();
            foreach (var actor in actors.Where(a => a.GetComponent<AudienceAnimationPlayer>().Gender == gender))
            {
                var animator = actor.GetComponentInChildren<Animator>(true);
                var missing = bodyPaths.Where(p => !animator.transform.Find(p)).ToArray();
                checkedBindings++;
                if (missing.Length == 0 && bodyPaths.Length > 0) continue;
                failures++;
                lines.Add($"FAIL body binding {entry.variationId} {actor.name}: missing={missing.Length}/{bodyPaths.Length}; {string.Join(",", missing.Take(3))}");
            }
        }
        lines.Insert(0, $"VERIFY sources={checkedSources}, actor/clip bindings={checkedBindings}, failures={failures}");
        if (failures > 0) Debug.LogError("[Animation Auto Refresh] " + lines[0] + "; see " + Report);
    }
}
#endif
