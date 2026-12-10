using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

/// <summary>
/// End-to-end audit of the audience animation used by the experiment. For every listener prefab and every listener
/// placed in the experiment scenes it plays each catalog clip through a playable graph and reads the result back:
///  - FACE: every blend shape the clip animates must arrive, with the authored value, on that listener's own meshes.
///  - BODY: every animated bone path must exist on that listener.
///  - LOOP: looping clips must end on the pose they start with.
///  - BLEND: the real AudienceAnimationPlayer mixer is stepped at 60 fps through clip changes; per-frame bone speed,
///    speed changes and single-frame jumps are measured while blending and while a clip plays on its own.
/// Run from the menu or drop Temp/RehearExperimentAudit.request (optional content: face | blend | all | quick;
/// quick replays only the yield and laugh situations on the presentation scene and takes about 20 s).
/// Temp/RehearExperimentAuditFocus.request with a catalog id prefix (ACT_11) checks only those entries, in seconds.
/// Nothing is saved: prefabs are opened as isolated contents and scene listeners are audited on hidden copies.
/// </summary>
[InitializeOnLoad]
internal static class RehearExperimentAnimationAudit
{
    private const string Request = "Temp/RehearExperimentAudit.request";
    // Content: a catalog id prefix such as ACT_11. Checks only those entries on every listener (a few seconds).
    private const string FocusRequest = "Temp/RehearExperimentAuditFocus.request";
    private const string Report = "Temp/RehearExperimentAudit.txt";
    private const string FaceTsv = "Temp/RehearExperimentAudit-face.tsv";
    private const string BlendTsv = "Temp/RehearExperimentAudit-blend.tsv";
    private const string PairTsv = "Temp/RehearExperimentAudit-pairs.tsv";
    private const string LoopTsv = "Temp/RehearExperimentAudit-loops.tsv";
    private const string FlipTsv = "Temp/RehearExperimentAudit-flips.tsv";
    private const string CrossTsv = "Temp/RehearExperimentAudit-crossfades.tsv";
    private const string CatalogPath = "Assets/Settings/AudienceAnimationCatalog.asset";
    private const string PrefabFolder = "Assets/03_Prefabs/Audience/Presentation";
    private const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
    private const float Fps = 60f;
    private static readonly string[] ScenePaths =
    {
        "Assets/01_Scene/Scene_02_Presentation.unity",
        "Assets/01_Scene/Scene_02_Presentation_Random.unity",
        "Assets/01_Scene/Scene_03_Feedback.unity"
    };
    private static readonly string[] Rigs = { "MY2", "MU2", "ME2", "MG2", "FT2", "FK2", "FF2", "FM2", "FH2" };
    private static readonly string[] TrackedBones =
    {
        "pelvis", "spine_01", "spine_02", "spine_03", "neck_01", "head",
        "clavicle_l", "upperarm_l", "lowerarm_l", "hand_l", "clavicle_r", "upperarm_r", "lowerarm_r", "hand_r",
        "thigh_l", "calf_l", "foot_l", "thigh_r", "calf_r", "foot_r"
    };
    private static readonly string[] ScriptFaceKeys =
    {
        "eyeBlinkLeft", "eyeBlinkRight", "mouthSmileLeft", "mouthSmileRight", "cheekSquintLeft", "cheekSquintRight",
        "mouthPressLeft", "mouthPressRight", "browOuterUpRight", "jawOpen", "eyeSquintLeft", "eyeSquintRight",
        "mouthUpperUpLeft", "mouthUpperUpRight", "browInnerUp"
    };
    private static readonly Type Player = typeof(AudienceAnimationPlayer);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static RehearExperimentAnimationAudit() => EditorApplication.update += Tick;

    private static void Tick()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        string request = File.Exists(FocusRequest) ? FocusRequest : File.Exists(Request) ? Request : null;
        if (request == null) return;
        string mode = File.ReadAllText(request).Trim().ToLowerInvariant();
        File.Delete(request);
        if (request == FocusRequest) mode = "face:" + mode;
        try { Run(mode.Length == 0 ? "all" : mode); }
        catch (Exception exception)
        {
            File.WriteAllText(Report, "FAIL " + exception);
            Debug.LogException(exception);
        }
    }

    [MenuItem("Rehear/AI/Audit Experiment Animation (face, body, blending)")]
    private static void RunFromMenu() => Run("all");

    // ───────────────────────────── data ─────────────────────────────

    private sealed class FaceRenderer
    {
        public SkinnedMeshRenderer renderer;
        public string path, part;
        public bool body;
        public string[] shapes;
        public float[] baseline;
    }

    private sealed class Actor
    {
        public string label, origin;
        public GameObject root;
        public AudienceAnimationPlayer player;
        public Animator animator;
        public FaceRenderer[] faces;
        public HashSet<string> paths;
        public Transform[] bones;
    }

    private sealed class ClipFace
    {
        public readonly Dictionary<string, AnimationCurve> reference = new Dictionary<string, AnimationCurve>();
        public readonly HashSet<string> bodyKeys = new HashSet<string>();
        public string[] transformPaths;
        public float[] sampleTimes = Array.Empty<float>();
        public float headPeak;
        public int inconsistentCopies, unknownRenderers;
    }

    private sealed class Pose
    {
        public Quaternion[] rotation;
        public Vector3[] position;
    }

    private sealed class Context
    {
        public AudienceAnimationCatalog catalog;
        public bool quick, legsOnly, onePerGender;
        // "face:ACT_11" audits only the catalog entries whose id starts with ACT_11 (seconds instead of minutes).
        public string filter;
        public bool Focused(string variationId) =>
            filter == null || variationId.StartsWith(filter, StringComparison.OrdinalIgnoreCase);
        public readonly HashSet<AudienceGender> blendDone = new HashSet<AudienceGender>();
        public readonly Dictionary<AnimationClip, ClipFace> faces = new Dictionary<AnimationClip, ClipFace>();
        public readonly List<string> summary = new List<string>(), details = new List<string>();
        public readonly List<string> faceRows = new List<string>(), blendRows = new List<string>(),
            pairRows = new List<string>(), loopRows = new List<string>(), flipRows = new List<string>(), crossRows = new List<string>();
        public readonly HashSet<AudienceGender> poseDone = new HashSet<AudienceGender>(), laughDone = new HashSet<AudienceGender>();
        public int actors, clipSamples, valuesChecked, drivenChecked, drivenMatched, faceMismatch, bodyShapeMismatch,
            missingBonePairs, coverageGaps, scriptKeyGaps, bodyPairs, staleValues;
    }

    private sealed class Sampler : IDisposable
    {
        private PlayableGraph graph;
        private readonly AnimationPlayableOutput output;
        private AnimationClipPlayable current;
        private AnimationMixerPlayable pair;
        public Sampler(Animator animator)
        {
            graph = PlayableGraph.Create("RehearExperimentAudit");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            output = AnimationPlayableOutput.Create(graph, "audit", animator);
            graph.Play();
        }
        public void SetClip(AnimationClip clip)
        {
            if (pair.IsValid()) { graph.DestroySubgraph(pair); pair = default; }
            if (current.IsValid()) current.Destroy();
            current = AnimationClipPlayable.Create(graph, clip);
            current.SetApplyFootIK(false);
            current.SetApplyPlayableIK(false);
            output.SetSourcePlayable(current);
        }
        public void Sample(float time)
        {
            current.SetTime(time);
            current.SetTime(time);
            graph.Evaluate(0f);
        }
        public void SetPair(AnimationClip a, float timeA, AnimationClip b, float timeB)
        {
            if (current.IsValid()) current.Destroy();
            if (pair.IsValid()) graph.DestroySubgraph(pair);
            pair = AnimationMixerPlayable.Create(graph, 2);
            for (int i = 0; i < 2; i++)
            {
                var playable = AnimationClipPlayable.Create(graph, i == 0 ? a : b);
                playable.SetApplyFootIK(false);
                playable.SetApplyPlayableIK(false);
                playable.SetTime(i == 0 ? timeA : timeB);
                playable.SetTime(i == 0 ? timeA : timeB);
                playable.SetSpeed(0);
                graph.Connect(playable, 0, pair, i);
            }
            output.SetSourcePlayable(pair);
        }
        public void SampleMix(float weight)
        {
            pair.SetInputWeight(0, 1f - weight);
            pair.SetInputWeight(1, weight);
            graph.Evaluate(0f);
        }
        public void Dispose() { if (graph.IsValid()) graph.Destroy(); }
    }

    // ───────────────────────────── entry point ─────────────────────────────

    private static void Run(string mode)
    {
        Directory.CreateDirectory("Temp");
        if (EditorApplication.isPlayingOrWillChangePlaymode)
        {
            File.WriteAllText(Report, "SKIPPED: the editor is in play mode");
            return;
        }
        string filter = null;
        int colon = mode.IndexOf(':');
        if (colon >= 0) { filter = mode.Substring(colon + 1).Trim(); mode = "face"; }
        bool legsOnly = mode == "legs", upper = mode == "upper";
        bool quick = mode == "quick" || legsOnly;
        bool face = mode != "blend" && !quick && !upper, blend = mode != "face";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var ctx = new Context { catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>(CatalogPath), quick = quick, legsOnly = legsOnly, onePerGender = upper, filter = filter };
        ctx.faceRows.Add("actor\tclip\tvariation\tsamples\tdrivenValues\tfaceMismatch\tbodyShapeMismatch\tstaleValues\texample");
        ctx.blendRows.Add("actor\tphase\tvariation\tprevious\toneShot\tcore\tlooping\tclipSeconds\tblendSeconds\t" +
            "speedBlend\tspeedBlendBone\tspeedSteady\tspeedSteadyBone\tkinkBlend\tkinkBlendBone\tkinkBlendTime\t" +
            "kinkSteady\tkinkSteadyBone\tpopBlend\tpopBlendBone\tpopBlendTime\tpopSteady\tpopSteadyBone\t" +
            "handBlend\thandSteady\tfaceExpected\tfaceActual\tjawAuthored\tjawPlayed\tsmileAuthored\tsmilePlayed\tshinGapStart\tshinGapMin\tshinGapEnd\tnodPitch\tfaceStep\tfaceStepShape\tfacePop\tfacePopShape\tfacePopTime\thandThighStart\thandThighMin\thandThighEnd");
        ctx.pairRows.Add("gender\tfrom\tto\tmaxAngle\tbone\ttorso\tarms\tlegs\thandDistance");
        ctx.loopRows.Add("gender\tvariation\tseconds\tlooping\toneShot\tseamAngle\tseamBone\tseamDistance\tlastFrameStep");

        ctx.flipRows.Add("gender\tclipA\ttimeA\tclipB\ttimeB\tbone\tlocalAngle");
        ctx.crossRows.Add("gender\tfrom\tto\tshinGapStart\tshinGapMin\tshinGapEnd\tlargestStep\tlargestStepBone\tevenStep");

        int prefabCount = 0, sceneCount = 0;
        foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabFolder }))
        {
            if (quick || upper) break;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!asset || !asset.GetComponentInChildren<AudienceAnimationPlayer>(true)) continue;
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var actor = MakeActor(root, "prefab:" + root.name, path);
                prefabCount++;
                if (face) FaceAudit(ctx, actor);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }
        for (int index = 0; index < ScenePaths.Length; index++)
        {
            if ((quick || upper) && index > 0) break;
            string scenePath = ScenePaths[index];
            if (!File.Exists(scenePath)) { ctx.summary.Add("SCENE missing: " + scenePath); continue; }
            var scene = SceneManager.GetSceneByPath(scenePath);
            bool opened = false;
            if (!scene.IsValid() || !scene.isLoaded)
            {
                scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                opened = true;
            }
            try
            {
                string sceneName = Path.GetFileNameWithoutExtension(scenePath);
                var players = scene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<AudienceAnimationPlayer>(true)).ToArray();
                ctx.summary.Add($"SCENE {sceneName}: listeners={players.Length} ({(opened ? "opened for the audit and closed again" : "already open")})");
                foreach (var source in players)
                {
                    string origin = PrefabUtility.IsPartOfPrefabInstance(source)
                        ? "prefab instance of " + PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(source)
                        : "scene object (not linked to a prefab)";
                    var clone = Object.Instantiate(source.gameObject);
                    clone.name = source.name;
                    clone.hideFlags = HideFlags.HideAndDontSave;
                    clone.SetActive(true);
                    try
                    {
                        var seat = clone.GetComponent<AudienceSeatAssignment>();
                        if (seat) try { Object.DestroyImmediate(seat); } catch (Exception) { }
                        var actor = MakeActor(clone, sceneName + ":" + source.name, origin);
                        sceneCount++;
                        if (face) FaceAudit(ctx, actor);
                        if (blend && index == 0 && (!ctx.onePerGender || ctx.blendDone.Add(actor.player.Gender))) BlendSim(ctx, actor);
                    }
                    finally { Object.DestroyImmediate(clone); }
                }
            }
            finally { if (opened) EditorSceneManager.CloseScene(scene, true); }
        }

        var lines = new List<string>
        {
            $"{DateTime.Now:O} mode={mode}{(filter != null ? ":" + filter : "")} seconds={watch.Elapsed.TotalSeconds:F1} prefabActors={prefabCount} sceneActors={sceneCount} catalogEntries={ctx.catalog.Entries.Count}",
            $"FACE actorClipSamples={ctx.clipSamples} valuesChecked={ctx.valuesChecked} drivenValues={ctx.drivenChecked} drivenMatched={ctx.drivenMatched} faceMismatch={ctx.faceMismatch} staleValues={ctx.staleValues} bodyShapeMismatch={ctx.bodyShapeMismatch} coverageGaps={ctx.coverageGaps} scriptKeyGaps={ctx.scriptKeyGaps}",
            $"BODY actorClipPairs={ctx.bodyPairs} pairsWithMissingBones={ctx.missingBonePairs}",
            $"CLIPS withFaceMotion={ctx.faces.Values.Count(f => f.reference.Count > 0)} withoutFaceMotion={ctx.faces.Values.Count(f => f.reference.Count == 0)} inconsistentCopies={ctx.faces.Values.Sum(f => f.inconsistentCopies)} unknownRenderers={ctx.faces.Values.Sum(f => f.unknownRenderers)}"
        };
        lines.Add("CLIPS without face motion: " + string.Join(", ", ctx.faces.Where(p => p.Value.reference.Count == 0)
            .Select(p => AssetDatabase.GetAssetPath(p.Key)).Distinct().OrderBy(p => p)));
        lines.AddRange(ctx.summary);
        lines.Add("---- details ----");
        lines.AddRange(ctx.details.Take(600));
        if (ctx.details.Count > 600) lines.Add($"... {ctx.details.Count - 600} more detail lines omitted");
        File.WriteAllLines(FaceTsv, ctx.faceRows);
        File.WriteAllLines(BlendTsv, ctx.blendRows);
        File.WriteAllLines(PairTsv, ctx.pairRows);
        File.WriteAllLines(LoopTsv, ctx.loopRows);
        File.WriteAllLines(FlipTsv, ctx.flipRows);
        File.WriteAllLines(CrossTsv, ctx.crossRows);
        File.WriteAllLines(Report, lines);
        Debug.Log("[Experiment animation audit] " + lines[0] + " | " + lines[1]);
    }

    // ───────────────────────────── actors ─────────────────────────────

    private static string LeafName(string path)
    {
        int slash = path.LastIndexOf('/');
        string name = slash >= 0 ? path.Substring(slash + 1) : path;
        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1 && name.Skip(dot + 1).All(char.IsDigit)) name = name.Substring(0, dot);
        return name;
    }

    /// <summary>"FT2_Skin_Head_Heels_up" -> "Skin_Head"; beards follow the head; null for non-character renderers.</summary>
    private static string PartOf(string rendererPath, out bool body)
    {
        body = false;
        string name = LeafName(rendererPath);
        if (name.EndsWith("_Beard", StringComparison.Ordinal)) return "Skin_Head";
        string rig = Array.Find(Rigs, r => name.StartsWith(r + "_", StringComparison.Ordinal));
        if (rig == null) return null;
        string part = name.Substring(rig.Length + 1);
        if (part == "Skin_Head_Heels_up") part = "Skin_Head";
        body = part.StartsWith("Skin_Arm", StringComparison.Ordinal) || part.StartsWith("Skin_Leg", StringComparison.Ordinal) ||
               part.StartsWith("Skin_Body", StringComparison.Ordinal);
        return part;
    }

    private static Actor MakeActor(GameObject root, string label, string origin)
    {
        var player = root.GetComponentInChildren<AudienceAnimationPlayer>(true);
        var animator = Player.GetField("targetAnimator", F).GetValue(player) as Animator;
        if (!animator) animator = root.GetComponentInChildren<Animator>(true);
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        var actor = new Actor { label = label, origin = origin, root = root, player = player, animator = animator };
        actor.faces = animator.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .Where(r => r.sharedMesh && r.sharedMesh.blendShapeCount > 0)
            .Select(r =>
            {
                var mesh = r.sharedMesh;
                string path = AnimationUtility.CalculateTransformPath(r.transform, animator.transform);
                return new FaceRenderer
                {
                    renderer = r, path = path, part = PartOf(path, out bool body), body = body,
                    shapes = Enumerable.Range(0, mesh.blendShapeCount).Select(mesh.GetBlendShapeName).ToArray(),
                    baseline = Enumerable.Range(0, mesh.blendShapeCount).Select(r.GetBlendShapeWeight).ToArray()
                };
            }).ToArray();
        var all = animator.GetComponentsInChildren<Transform>(true);
        actor.paths = new HashSet<string>(all.Select(t => AnimationUtility.CalculateTransformPath(t, animator.transform)),
            StringComparer.Ordinal);
        actor.bones = TrackedBones.Select(name => Array.Find(all, t => t.name == name)).ToArray();
        return actor;
    }

    private static void ResetFace(Actor actor)
    {
        foreach (var face in actor.faces)
            for (int i = 0; i < face.baseline.Length; i++) face.renderer.SetBlendShapeWeight(i, face.baseline[i]);
    }

    private static Pose Capture(Actor actor, Transform frame)
    {
        var pose = new Pose { rotation = new Quaternion[actor.bones.Length], position = new Vector3[actor.bones.Length] };
        var inverse = Quaternion.Inverse(frame.rotation);
        for (int i = 0; i < actor.bones.Length; i++)
        {
            var bone = actor.bones[i];
            if (!bone) { pose.rotation[i] = Quaternion.identity; continue; }
            pose.rotation[i] = inverse * bone.rotation;
            pose.position[i] = frame.InverseTransformPoint(bone.position);
        }
        return pose;
    }

    // ───────────────────────────── clips ─────────────────────────────

    private static float Peak(AnimationCurve curve)
    {
        float peak = 0f;
        foreach (var key in curve.keys) peak = Mathf.Max(peak, Mathf.Abs(key.value));
        return peak;
    }

    private static ClipFace FaceOf(Context ctx, AnimationClip clip)
    {
        if (ctx.faces.TryGetValue(clip, out var face)) return face;
        face = new ClipFace();
        var bindings = AnimationUtility.GetCurveBindings(clip);
        face.transformPaths = bindings.Where(b => b.type == typeof(Transform) && b.path.Length > 0)
            .Select(b => b.path).Distinct().ToArray();
        foreach (var binding in bindings)
        {
            if (binding.type != typeof(SkinnedMeshRenderer) ||
                !binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal)) continue;
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null || Peak(curve) <= .5f) continue;
            string part = PartOf(binding.path, out bool body);
            if (part == null) { face.unknownRenderers++; continue; }
            string key = part + "|" + binding.propertyName.Substring(11);
            if (body) face.bodyKeys.Add(key);
            if (!face.reference.TryGetValue(key, out var existing)) { face.reference[key] = curve; continue; }
            for (int i = 0; i <= 4; i++)
            {
                float time = clip.length * i / 4f;
                if (Mathf.Abs(existing.Evaluate(time) - curve.Evaluate(time)) <= .5f) continue;
                face.inconsistentCopies++;
                break;
            }
        }
        var head = face.reference.Where(pair => pair.Key.StartsWith("Skin_Head|", StringComparison.Ordinal))
            .Select(pair => pair.Value).ToArray();
        if (face.reference.Count > 0)
        {
            float best = -1f, bestTime = 0f;
            var active = head.Length > 0 ? head : face.reference.Values.ToArray();
            for (float time = 0f; time < clip.length; time += 1f / 30f)
            {
                float sum = 0f;
                foreach (var curve in active) sum += Mathf.Abs(curve.Evaluate(time));
                if (sum > best) { best = sum; bestTime = time; }
            }
            foreach (var curve in head) face.headPeak = Mathf.Max(face.headPeak, Peak(curve));
            float last = Mathf.Max(0f, clip.length - .002f);
            face.sampleTimes = new[] { bestTime, clip.length * .25f, clip.length * .6f }
                .Select(time => Mathf.Min(time, last)).Distinct().ToArray();
        }
        ctx.faces[clip] = face;
        return face;
    }

    // ───────────────────────────── face / body / loop audit ─────────────────────────────

    private static void FaceAudit(Context ctx, Actor actor)
    {
        ctx.actors++;
        var gender = actor.player.Gender;
        var head = actor.faces.FirstOrDefault(f => f.part == "Skin_Head" && !f.path.EndsWith("_Beard", StringComparison.Ordinal));
        ctx.summary.Add($"ACTOR {actor.label} [{gender}] {actor.origin}: head={(head != null ? head.path : "NONE")} mesh={(head != null ? AssetDatabase.GetAssetPath(head.renderer.sharedMesh) : "-")} shapes={(head != null ? head.shapes.Length : 0)} blendShapeRenderers={actor.faces.Length} unclassified=[{string.Join(",", actor.faces.Where(f => f.part == null).Select(f => f.path))}] blendDuration={Player.GetField("blendDuration", F).GetValue(actor.player)} idle={Player.GetField("defaultIdleVariation", F).GetValue(actor.player)} idleOverride={(Player.GetField("idleClipOverride", F).GetValue(actor.player) as AnimationClip ? "yes" : "no")} bonesFound={actor.bones.Count(b => b)}/{actor.bones.Length}");

        var saved = actor.faces.Where(f => f.part != null && !f.body)
            .SelectMany(f => f.shapes.Select((shape, i) => (shape, value: f.baseline[i], f.path)))
            .Where(item => Mathf.Abs(item.value) > .5f).ToArray();
        if (saved.Length > 0)
            ctx.details.Add($"SAVED-FACE {actor.label}: {saved.Length} non-zero blend shape weights are stored on this listener ({saved.Select(item => item.path).Distinct().Count()} meshes), e.g. " +
                string.Join(", ", saved.GroupBy(item => item.shape).Select(g => g.First()).OrderByDescending(item => Mathf.Abs(item.value)).Take(10).Select(item => $"{item.shape}={item.value:F0}")));

        // Shapes the runtime scripts drive directly (blink, smile, face reactions, catalog face curves).
        var available = new HashSet<string>(actor.faces.Where(f => f.part != null && !f.body)
            .SelectMany(f => f.shapes).Select(AudienceAnimationCatalog.BlendShapeKey), StringComparer.OrdinalIgnoreCase);
        var scripted = new HashSet<string>(ScriptFaceKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in ctx.catalog.Entries)
            foreach (var curve in ctx.catalog.GetFaceCurves(entry.variationId, gender) ?? Array.Empty<AudienceAnimationCatalog.FaceCurve>())
                if (!string.IsNullOrEmpty(curve.shape)) scripted.Add(curve.shape);
        var missingKeys = scripted.Where(key => !available.Contains(key)).OrderBy(key => key).ToArray();
        if (missingKeys.Length > 0)
        {
            ctx.scriptKeyGaps += missingKeys.Length;
            ctx.details.Add($"SCRIPT-FACE {actor.label}: no blend shape for [{string.Join(",", missingKeys)}]");
        }

        var coverage = new HashSet<string>();
        var missingBones = new HashSet<string>();
        bool poses = ctx.poseDone.Add(gender);
        var starts = new Dictionary<string, Pose>();
        var mids = new Dictionary<string, Pose>();
        var locals = new Dictionary<string, Quaternion[][]>();
        var clipOf = new Dictionary<string, AnimationClip>();
        using (var sampler = new Sampler(actor.animator))
        {
            foreach (var entry in ctx.catalog.Entries)
            {
                var clip = gender == AudienceGender.Male ? entry.maleClip : entry.femaleClip;
                if (!clip) { ctx.details.Add($"NO-CLIP {actor.label}: {entry.variationId}"); continue; }
                bool focused = ctx.Focused(entry.variationId);
                if (!focused && !poses) continue;
                sampler.SetClip(clip);
                if (focused)
                {
                    var face = FaceOf(ctx, clip);

                    ctx.bodyPairs++;
                    int missing = 0;
                    foreach (string path in face.transformPaths)
                    {
                        if (actor.paths.Contains(path) || PartOf(path, out _) != null) continue;
                        missing++;
                        missingBones.Add(LeafName(path));
                    }
                    if (missing > 0) ctx.missingBonePairs++;

                    foreach (string key in face.reference.Keys)
                    {
                        if (face.bodyKeys.Contains(key)) continue;
                        int bar = key.IndexOf('|');
                        string part = key.Substring(0, bar), shape = key.Substring(bar + 1);
                        if (!actor.faces.Any(f => f.part == part && Array.IndexOf(f.shapes, shape) >= 0)) coverage.Add(key);
                    }

                    int driven = 0, faceMismatch = 0, bodyMismatch = 0, stale = 0;
                    string example = "";
                    var perRenderer = new Dictionary<string, int>();
                    foreach (float time in face.sampleTimes)
                    {
                        ResetFace(actor);
                        sampler.Sample(time);
                        ctx.clipSamples++;
                        foreach (var renderer in actor.faces)
                        {
                            if (renderer.part == null) continue;
                            for (int i = 0; i < renderer.shapes.Length; i++)
                            {
                                bool animated = face.reference.TryGetValue(renderer.part + "|" + renderer.shapes[i], out var curve);
                                float actual = renderer.renderer.GetBlendShapeWeight(i);
                                ctx.valuesChecked++;
                                if (!animated)
                                {
                                    // Nothing drives this shape in this clip: it should rest at the mesh default.
                                    if (!renderer.body && Mathf.Abs(actual) > 1f) { stale++; ctx.staleValues++; }
                                    continue;
                                }
                                // Blinks move tens of units per frame: accept the curve's range within one frame either side.
                                float a = Mathf.Clamp(curve.Evaluate(time - 1f / 30f), 0f, 100f), b = Mathf.Clamp(curve.Evaluate(time), 0f, 100f),
                                    c = Mathf.Clamp(curve.Evaluate(time + 1f / 30f), 0f, 100f);
                                float low = Mathf.Min(a, Mathf.Min(b, c)) - 1f, high = Mathf.Max(a, Mathf.Max(b, c)) + 1f;
                                bool isDriven = Mathf.Abs(b) > 1f;
                                if (isDriven) { driven++; ctx.drivenChecked++; }
                                if (actual >= low && actual <= high)
                                {
                                    if (isDriven) ctx.drivenMatched++;
                                    continue;
                                }
                                if (renderer.body) { bodyMismatch++; ctx.bodyShapeMismatch++; }
                                else
                                {
                                    faceMismatch++; ctx.faceMismatch++;
                                    perRenderer[renderer.path] = perRenderer.TryGetValue(renderer.path, out int n) ? n + 1 : 1;
                                }
                                if (example.Length == 0 || (!renderer.body && example.StartsWith("body", StringComparison.Ordinal)))
                                    example = $"{(renderer.body ? "body" : "face")} {renderer.path}.{renderer.shapes[i]} t={time:F2} expected={b:F1} actual={actual:F1}";
                            }
                        }
                    }
                    if (faceMismatch > 0)
                        ctx.details.Add($"FACE-FAIL {actor.label}: {entry.variationId} ({AssetDatabase.GetAssetPath(clip)}) mismatches={faceMismatch} [{string.Join(", ", perRenderer.Select(pair => pair.Key + ":" + pair.Value))}]; {example}");
                    ctx.faceRows.Add($"{actor.label}\t{AssetDatabase.GetAssetPath(clip)}\t{entry.variationId}\t{face.sampleTimes.Length}\t{driven}\t{faceMismatch}\t{bodyMismatch}\t{stale}\t{example}");
                }

                if (!poses) continue;
                float end = Mathf.Max(0f, clip.length - .002f);
                sampler.Sample(0f); var start = Capture(actor, actor.animator.transform);
                sampler.Sample(end); var final = Capture(actor, actor.animator.transform);
                sampler.Sample(Mathf.Max(0f, end - 1f / 30f)); var previous = Capture(actor, actor.animator.transform);
                sampler.Sample(clip.length * .5f); var middle = Capture(actor, actor.animator.transform);
                starts[entry.variationId] = start; mids[entry.variationId] = middle;
                clipOf[entry.variationId] = clip;
                var moments = new Quaternion[5][];
                for (int k = 0; k < 5; k++)
                {
                    sampler.Sample(Mathf.Min(end, clip.length * k / 4f));
                    moments[k] = actor.bones.Select(bone => bone ? bone.localRotation : Quaternion.identity).ToArray();
                }
                locals[entry.variationId] = moments;
                float seam = 0f, seamDistance = 0f, step = 0f; string seamBone = "";
                for (int i = 0; i < actor.bones.Length; i++)
                {
                    float angle = Quaternion.Angle(start.rotation[i], final.rotation[i]);
                    if (angle > seam) { seam = angle; seamBone = TrackedBones[i]; }
                    seamDistance = Mathf.Max(seamDistance, Vector3.Distance(start.position[i], final.position[i]));
                    step = Mathf.Max(step, Quaternion.Angle(previous.rotation[i], final.rotation[i]));
                }
                ctx.loopRows.Add(string.Format(Inv, "{0}\t{1}\t{2:F3}\t{3}\t{4}\t{5:F2}\t{6}\t{7:F4}\t{8:F2}",
                    gender, entry.variationId, clip.length, clip.isLooping ? 1 : 0, entry.oneShot ? 1 : 0,
                    seam, seamBone, seamDistance, step));
            }
        }
        if (poses)
        {
            // A cross-fade between two poses whose joint rotations are almost opposite has no shortest way round:
            // the joint spins within a frame or two when the weights cross. List every such pair of clips.
            var ids = locals.Keys.ToArray();
            foreach (string a in ids)
                foreach (string b in ids)
                {
                    if (string.CompareOrdinal(a, b) >= 0 || (!ctx.Focused(a) && !ctx.Focused(b))) continue;
                    for (int i = 0; i < TrackedBones.Length; i++)
                    {
                        float worst = 0f; int worstA = 0, worstB = 0;
                        for (int ka = 0; ka < 5; ka++)
                            for (int kb = 0; kb < 5; kb++)
                            {
                                float angle = Quaternion.Angle(locals[a][ka][i], locals[b][kb][i]);
                                if (angle > worst) { worst = angle; worstA = ka; worstB = kb; }
                            }
                        if (worst >= 140f)
                            ctx.flipRows.Add(string.Format(Inv, "{0}\t{1}\t{2:F2}\t{3}\t{4:F2}\t{5}\t{6:F1}",
                                gender, a, worstA / 4f, b, worstB / 4f, TrackedBones[i], worst));
                    }
                }

            // Cross-fade every pair of listening poses in ten steps: do the shins pass through each other, and does
            // any joint take one step much larger than an even share of its way?
            var listening = ctx.catalog.Entries.Where(e => ctx.filter == null && !e.oneShot && clipOf.ContainsKey(e.variationId) &&
                !e.variationId.StartsWith("ACT_", StringComparison.Ordinal) && !e.variationId.StartsWith("AP_", StringComparison.Ordinal) &&
                !e.variationId.StartsWith("QS_", StringComparison.Ordinal)).Select(e => e.variationId).ToArray();
            int calfL = Array.IndexOf(TrackedBones, "calf_l"), footL = Array.IndexOf(TrackedBones, "foot_l"),
                calfR = Array.IndexOf(TrackedBones, "calf_r"), footR = Array.IndexOf(TrackedBones, "foot_r");
            using (var mixerSampler = new Sampler(actor.animator))
                for (int x = 0; x < listening.Length; x++)
                    for (int y = x + 1; y < listening.Length; y++)
                    {
                        var clipA = clipOf[listening[x]]; var clipB = clipOf[listening[y]];
                        mixerSampler.SetPair(clipA, clipA.length * .5f, clipB, 0f);
                        Pose before = null; float gapStart = 0f, gapMin = float.MaxValue, gapEnd = 0f, largest = 0f, even = 0f; string largestBone = "";
                        var total = new float[TrackedBones.Length]; var biggest = new float[TrackedBones.Length];
                        for (int step = 0; step <= 10; step++)
                        {
                            mixerSampler.SampleMix(step / 10f);
                            var pose = Capture(actor, actor.animator.transform);
                            float gap = SegmentDistance(pose.position[calfL], pose.position[footL], pose.position[calfR], pose.position[footR]);
                            if (step == 0) gapStart = gap;
                            gapEnd = gap; gapMin = Mathf.Min(gapMin, gap);
                            if (before != null)
                                for (int i = 0; i < TrackedBones.Length; i++)
                                {
                                    float angle = Quaternion.Angle(before.rotation[i], pose.rotation[i]);
                                    total[i] += angle; biggest[i] = Mathf.Max(biggest[i], angle);
                                }
                            before = pose;
                        }
                        for (int i = 0; i < TrackedBones.Length; i++)
                            if (biggest[i] > largest) { largest = biggest[i]; largestBone = TrackedBones[i]; even = total[i] / 10f; }
                        ctx.crossRows.Add(string.Format(Inv, "{0}\t{1}\t{2}\t{3:F3}\t{4:F3}\t{5:F3}\t{6:F1}\t{7}\t{8:F1}",
                            gender, listening[x], listening[y], gapStart, gapMin, gapEnd, largest, largestBone, even));
                    }
        }
        ResetFace(actor);
        if (coverage.Count > 0)
        {
            ctx.coverageGaps += coverage.Count;
            ctx.details.Add($"COVERAGE {actor.label}: animated shapes this listener has no mesh/shape for ({coverage.Count}): {string.Join(", ", coverage.OrderBy(k => k).Take(40))}");
        }
        if (missingBones.Count > 0)
            ctx.details.Add($"BODY {actor.label}: animated bones missing on this listener ({missingBones.Count}): {string.Join(", ", missingBones.OrderBy(k => k).Take(30))}");
        if (!poses) return;

        // How far apart are two listening poses when the evaluated state changes from one to the other?
        var cores = ctx.catalog.Entries.Where(e => ctx.filter == null && !e.oneShot && starts.ContainsKey(e.variationId) &&
            !e.variationId.StartsWith("ACT_", StringComparison.Ordinal) && !e.variationId.StartsWith("AP_", StringComparison.Ordinal) &&
            !e.variationId.StartsWith("QS_", StringComparison.Ordinal)).Select(e => e.variationId).ToArray();
        foreach (string from in cores)
            foreach (string to in cores)
            {
                if (from == to) continue;
                float max = 0f, torso = 0f, arms = 0f, legs = 0f, hands = 0f; string bone = "";
                for (int i = 0; i < TrackedBones.Length; i++)
                {
                    float angle = Mathf.Max(Quaternion.Angle(mids[from].rotation[i], starts[to].rotation[i]),
                        Quaternion.Angle(starts[from].rotation[i], starts[to].rotation[i]));
                    if (angle > max) { max = angle; bone = TrackedBones[i]; }
                    if (i < 6) torso = Mathf.Max(torso, angle);
                    else if (i < 14) arms = Mathf.Max(arms, angle);
                    else legs = Mathf.Max(legs, angle);
                    if (TrackedBones[i].StartsWith("hand_", StringComparison.Ordinal))
                        hands = Mathf.Max(hands, Vector3.Distance(mids[from].position[i], starts[to].position[i]));
                }
                ctx.pairRows.Add(string.Format(Inv, "{0}\t{1}\t{2}\t{3:F1}\t{4}\t{5:F1}\t{6:F1}\t{7:F1}\t{8:F3}",
                    gender, from, to, max, bone, torso, arms, legs, hands));
            }
    }

    // ───────────────────────────── blending through the real player ─────────────────────────────

    private sealed class Window
    {
        public float speedBlend, speedSteady, kinkBlend, kinkSteady, popBlend, popSteady, handBlend, handSteady;
        public float kinkBlendTime, popBlendTime, face, time, jaw, smile, shinStart = -1f, shinMin = float.MaxValue, shinEnd, nod;
        public string speedBlendBone = "", speedSteadyBone = "", kinkBlendBone = "", kinkSteadyBone = "", popBlendBone = "", popSteadyBone = "";
        // Face: largest change of a (non-blink) blend shape in one frame, and the largest jump confined to one frame.
        public float faceStep, facePop, facePopTime;
        public string faceStepShape = "", facePopShape = "";
        // Upper body: distance from a hand to the centre line of a thigh (a dip means the hand sinks into the leg).
        public float handThighStart = -1f, handThighMin = float.MaxValue, handThighEnd;
    }

    private static void BlendSim(Context ctx, Actor actor)
    {
        var player = actor.player;
        var gender = player.Gender;
        Player.GetField("printAnimationLog", F).SetValue(player, false);
        Player.GetField("presentationMotionLimits", F).SetValue(player, true);
        if (!(bool)Player.GetMethod("CreateAnimationGraph", F).Invoke(player, null))
        {
            ctx.summary.Add($"BLEND {actor.label}: animation graph unavailable");
            return;
        }
        var graph = (PlayableGraph)Player.GetField("playableGraph", F).GetValue(player);
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        graph.Evaluate(0f);
        var advance = Player.GetMethod("Advance", F);
        var playClip = Player.GetMethod("PlayClip", F);
        var transitioning = Player.GetField("transitioning", F);
        var blendSeconds = Player.GetField("transitionDuration", F);
        var late = new[] { "RestoreNativeFacePose", "ApplyEyelids", "ApplyPositiveSmile", "ApplyFaceReaction", "ApplySeatAdjustPose" }
            .Select(name => Player.GetMethod(name, F)).Where(method => method != null).ToArray();
        float dt = 1f / Fps;
        var dtArgs = new object[] { dt };
        int count = actor.bones.Length;
        var step1 = new float[count]; var step2 = new float[count];
        Pose previous = null; int history = 0; bool previousBlending = false;
        var heads = actor.faces.Where(f => f.part == "Skin_Head").ToArray();
        var mainHead = heads.FirstOrDefault(f => !f.path.EndsWith("_Beard", StringComparison.Ordinal));
        int jawIndex = mainHead != null ? Array.IndexOf(mainHead.shapes, "jawOpen") : -1;
        int smileIndex = mainHead != null ? Array.IndexOf(mainHead.shapes, "mouthSmileLeft") : -1;
        int calfL = Array.IndexOf(TrackedBones, "calf_l"), footL = Array.IndexOf(TrackedBones, "foot_l"),
            calfR = Array.IndexOf(TrackedBones, "calf_r"), footR = Array.IndexOf(TrackedBones, "foot_r"),
            thighL = Array.IndexOf(TrackedBones, "thigh_l"), thighR = Array.IndexOf(TrackedBones, "thigh_r");
        string lateError = null;
        var nodPitch = Player.GetProperty("UnderstandingNodPitch", F);
        int shapeCount = mainHead != null ? mainHead.shapes.Length : 0;
        var faceBefore = new float[shapeCount]; var faceStep1 = new float[shapeCount]; var faceStep2 = new float[shapeCount];
        var blinkShape = mainHead != null
            ? mainHead.shapes.Select(shape => shape.IndexOf("eyeBlink", StringComparison.OrdinalIgnoreCase) >= 0).ToArray() : new bool[0];
        int faceHistory = 0;
        int handL = Array.IndexOf(TrackedBones, "hand_l"), handR = Array.IndexOf(TrackedBones, "hand_r");

        void Frame(Window window)
        {
            advance.Invoke(player, dtArgs);
            graph.Evaluate(dt);
            if (lateError == null)
                try { foreach (var method in late) method.Invoke(player, null); }
                catch (Exception exception) { lateError = (exception.InnerException ?? exception).Message; }
            bool blending = (bool)transitioning.GetValue(player);
            var pose = Capture(actor, actor.root.transform);
            window.time += dt;
            if (previous != null)
                for (int i = 0; i < count; i++)
                {
                    float step = Quaternion.Angle(previous.rotation[i], pose.rotation[i]);
                    float speed = step * Fps;
                    float kink = history >= 2 ? Mathf.Abs(step - step1[i]) * Fps : 0f;   // deg/s gained or lost in one frame
                    float pop = history >= 3 ? step1[i] - Mathf.Max(step2[i], step) : 0f;   // deg, a jump confined to one frame
                    bool extremity = i == 5 || TrackedBones[i].StartsWith("hand_", StringComparison.Ordinal) ||
                        TrackedBones[i].StartsWith("foot_", StringComparison.Ordinal);
                    float travel = extremity ? Vector3.Distance(previous.position[i], pose.position[i]) * Fps : 0f;
                    if (blending)
                    {
                        if (speed > window.speedBlend) { window.speedBlend = speed; window.speedBlendBone = TrackedBones[i]; }
                        if (kink > window.kinkBlend) { window.kinkBlend = kink; window.kinkBlendBone = TrackedBones[i]; window.kinkBlendTime = window.time; }
                        window.handBlend = Mathf.Max(window.handBlend, travel);
                    }
                    else
                    {
                        if (speed > window.speedSteady) { window.speedSteady = speed; window.speedSteadyBone = TrackedBones[i]; }
                        if (kink > window.kinkSteady) { window.kinkSteady = kink; window.kinkSteadyBone = TrackedBones[i]; }
                        window.handSteady = Mathf.Max(window.handSteady, travel);
                    }
                    if (previousBlending)
                    {
                        if (pop > window.popBlend) { window.popBlend = pop; window.popBlendBone = TrackedBones[i]; window.popBlendTime = window.time - dt; }
                    }
                    else if (pop > window.popSteady) { window.popSteady = pop; window.popSteadyBone = TrackedBones[i]; }
                    step2[i] = step1[i]; step1[i] = step;
                }
            foreach (var head in heads)
                for (int i = 0; i < head.shapes.Length; i++)
                    window.face = Mathf.Max(window.face, Mathf.Abs(head.renderer.GetBlendShapeWeight(i) - head.baseline[i]));
            if (jawIndex >= 0) window.jaw = Mathf.Max(window.jaw, mainHead.renderer.GetBlendShapeWeight(jawIndex));
            if (smileIndex >= 0) window.smile = Mathf.Max(window.smile, mainHead.renderer.GetBlendShapeWeight(smileIndex));
            // Smallest distance between the centre lines of the two legs (shin-shin and shin-other thigh):
            // a dip towards zero means the legs pass through each other.
            float shins = Mathf.Min(SegmentDistance(pose.position[calfL], pose.position[footL], pose.position[calfR], pose.position[footR]),
                Mathf.Min(SegmentDistance(pose.position[calfL], pose.position[footL], pose.position[thighR], pose.position[calfR]),
                    SegmentDistance(pose.position[thighL], pose.position[calfL], pose.position[calfR], pose.position[footR])));
            if (window.shinStart < 0f) window.shinStart = shins;
            if (blending) window.shinMin = Mathf.Min(window.shinMin, shins);
            window.shinEnd = shins;
            if (nodPitch != null) window.nod = Mathf.Max(window.nod, (float)nodPitch.GetValue(player));
            for (int i = 0; i < shapeCount; i++)
            {
                float weight = mainHead.renderer.GetBlendShapeWeight(i);
                float change = faceHistory >= 1 ? Mathf.Abs(weight - faceBefore[i]) : 0f;
                if (!blinkShape[i])
                {
                    if (change > window.faceStep) { window.faceStep = change; window.faceStepShape = mainHead.shapes[i]; }
                    float jump = faceHistory >= 3 ? faceStep1[i] - Mathf.Max(faceStep2[i], change) : 0f;
                    if (jump > window.facePop) { window.facePop = jump; window.facePopShape = mainHead.shapes[i]; window.facePopTime = window.time - dt; }
                }
                faceStep2[i] = faceStep1[i]; faceStep1[i] = change; faceBefore[i] = weight;
            }
            faceHistory++;
            float handThigh = float.MaxValue;
            foreach (int hand in new[] { handL, handR })
            {
                handThigh = Mathf.Min(handThigh, SegmentDistance(pose.position[hand], pose.position[hand], pose.position[thighL], pose.position[calfL]));
                handThigh = Mathf.Min(handThigh, SegmentDistance(pose.position[hand], pose.position[hand], pose.position[thighR], pose.position[calfR]));
            }
            if (window.handThighStart < 0f) window.handThighStart = handThigh;
            if (blending) window.handThighMin = Mathf.Min(window.handThighMin, handThigh);
            window.handThighEnd = handThigh;
            previous = pose; history++; previousBlending = blending;
        }

        string Row(string phase, string variation, string before, int oneShot, int core, int looping, float clipSeconds,
            float blendTime, Window w, float faceExpected, float jawAuthored, float smileAuthored)
        {
            string N(float value, string format) => value.ToString(format, Inv);
            return string.Join("\t", actor.label, phase, variation, before, oneShot.ToString(), core.ToString(), looping.ToString(),
                N(clipSeconds, "F2"), N(blendTime, "F2"), N(w.speedBlend, "F1"), w.speedBlendBone, N(w.speedSteady, "F1"), w.speedSteadyBone,
                N(w.kinkBlend, "F1"), w.kinkBlendBone, N(w.kinkBlendTime, "F2"), N(w.kinkSteady, "F1"), w.kinkSteadyBone,
                N(w.popBlend, "F2"), w.popBlendBone, N(w.popBlendTime, "F2"), N(w.popSteady, "F2"), w.popSteadyBone,
                N(w.handBlend, "F2"), N(w.handSteady, "F2"), N(faceExpected, "F1"), N(w.face, "F1"),
                N(jawAuthored, "F1"), N(w.jaw, "F1"), N(smileAuthored, "F1"), N(w.smile, "F1"),
                N(w.shinStart, "F3"), N(w.shinMin == float.MaxValue ? w.shinStart : w.shinMin, "F3"), N(w.shinEnd, "F3"), N(w.nod, "F1"),
                N(w.faceStep, "F1"), w.faceStepShape, N(w.facePop, "F1"), w.facePopShape, N(w.facePopTime, "F2"),
                N(w.handThighStart, "F3"), N(w.handThighMin == float.MaxValue ? w.handThighStart : w.handThighMin, "F3"), N(w.handThighEnd, "F3"));
        }

        string last = "idle";
        // Runs the listener for a while after something was started by the caller, and records the row.
        void Record(string phase, string variation, float simulate)
        {
            var window = new Window();
            int frames = Mathf.CeilToInt(simulate * Fps);
            for (int i = 0; i < frames; i++) Frame(window);
            ctx.blendRows.Add(Row(phase, variation, last, 0, 0, 0, 0f, 0f, window, 0f, 0f, 0f));
            last = variation;
        }

        void Play(string phase, AudienceAnimationCatalog.Entry entry, float simulate, float requested, object transition)
        {
            var clip = gender == AudienceGender.Male ? entry.maleClip : entry.femaleClip;
            if (!clip) return;
            bool act = entry.variationId.StartsWith("ACT_", StringComparison.Ordinal);
            bool core = !entry.oneShot && !act && entry.variationId != AudienceAnimationPlayer.QuestionGesture;
            playClip.Invoke(player, new object[] { entry.variationId, clip, requested, 1f, null, transition, false, false, false });
            float blendTime = (float)blendSeconds.GetValue(player);
            var authored = FaceOf(ctx, clip).reference;
            float jawAuthored = authored.TryGetValue("Skin_Head|jawOpen", out var jawCurve) ? Peak(jawCurve) : 0f;
            float smileAuthored = authored.TryGetValue("Skin_Head|mouthSmileLeft", out var smileCurve) ? Peak(smileCurve) : 0f;
            var window = new Window();
            int frames = Mathf.CeilToInt(simulate * Fps);
            for (int i = 0; i < frames; i++) Frame(window);
            ctx.blendRows.Add(Row(phase, entry.variationId, last, entry.oneShot ? 1 : 0, core ? 1 : 0, clip.isLooping ? 1 : 0, clip.length,
                blendTime, window, FaceOf(ctx, clip).headPeak, jawAuthored, smileAuthored));
            last = entry.variationId;
        }

        try
        {
            var warm = new Window();
            for (int i = 0; i < 30; i++) Frame(warm);
            var entries = ctx.catalog.Entries;
            bool IsApplause(AudienceAnimationCatalog.Entry e) => e.variationId.StartsWith("AP_", StringComparison.Ordinal);
            bool IsCore(AudienceAnimationCatalog.Entry e) => !e.oneShot && !IsApplause(e) &&
                !e.variationId.StartsWith("ACT_", StringComparison.Ordinal) && e.variationId != AudienceAnimationPlayer.QuestionGesture;
            var cores = entries.Where(IsCore).ToArray();
            var actions = entries.Where(e => !IsCore(e) && !IsApplause(e)).ToArray();
            var rest = cores.FirstOrDefault(e => e.variationId == "BL_03.quiet_stable_posture") ?? cores.FirstOrDefault();
            float GestureSeconds(AudienceAnimationCatalog.Entry e) => e.oneShot ? ClipLength(e, gender) + 1.3f : 2.5f + 2.3f;

            if (!ctx.quick)
            {
            // 1. the evaluated listening pose changes from one variation to the next
            foreach (var entry in cores) Play("core-to-core", entry, 3.2f, 4f, null);
            // 2. a gesture starts from the listening pose and returns to it
            if (rest != null) Play("settle", rest, 3.2f, 4f, null);
            foreach (var entry in actions) Play("gesture", entry, GestureSeconds(entry), 2.5f, null);
            // 3. a gesture is interrupted by the next one after 0.8 s
            for (int i = 0; i + 1 < actions.Length; i++)
            {
                Play("interrupted", actions[i], .8f, 2.5f, null);
                Play("interrupting", actions[i + 1], GestureSeconds(actions[i + 1]), 2.5f, null);
            }
            // 4. closing applause, as PlayClosingApplause starts it
            foreach (var entry in entries.Where(IsApplause))
            {
                if (rest != null) Play("settle", rest, 2.4f, 4f, null);
                Play("applause", entry, 3f, float.PositiveInfinity, .24f);
            }
            }
            if (!ctx.legsOnly)
            {
            // 5. the comprehension nod arrives while different listening poses are held
            var nod = entries.FirstOrDefault(e => e.variationId == "CT_01.comprehension_nod");
            if (nod != null)
                foreach (var entry in cores.Where((e, i) => i % 4 == 0))
                {
                    Play("settle", entry, 3.2f, 4f, null);
                    Play("nod-on-core", nod, 3.5f, 2.5f, null);
                }
            // 6. a background gesture is told to give way to an evaluation motion (AudienceReactionCoordinator)
            var giveWay = Player.GetMethod("YieldBackgroundGesture", F);
            foreach (string id in new[] { "ACT_05.seatadjust", "ACT_06.smallstretch", "ACT_07.self_contact" })
            {
                var gesture = entries.FirstOrDefault(e => e.variationId == id);
                if (gesture == null || rest == null || giveWay == null) continue;
                foreach (float after in new[] { 1.2f, 2.4f })
                {
                    Play("settle", rest, 3.2f, 4f, null);
                    Play("gesture-start", gesture, after, 6f, null);
                    giveWay.Invoke(player, null);
                    var window = new Window();
                    for (int i = 0; i < 90; i++) Frame(window);
                    ctx.blendRows.Add(Row("yield", id + "@" + after.ToString("F1", Inv), id, 0, 0, 0, after,
                        (float)blendSeconds.GetValue(player), window, 0f, 0f, 0f));
                    last = id + " (yielded)";
                }
            }
            // 7. a laugh is interrupted at different moments by a new listening pose
            var listening = cores.FirstOrDefault(e => e.variationId == "CT_01.stable_comprehension") ?? cores.LastOrDefault();
            foreach (var laugh in entries.Where(e => e.variationId.StartsWith("ACT_10.laugh", StringComparison.Ordinal)))
                foreach (float after in new[] { .6f, 1.2f, 2f })
                {
                    if (rest == null || listening == null) break;
                    Play("settle", rest, 3.2f, 4f, null);
                    Play("laugh-start@" + after.ToString("F1", Inv), laugh, after, 2.5f, null);
                    // Ask through the public entry point (without the presentation pacing rules, which would
                    // refuse a new listening pose this soon for unrelated reasons).
                    Player.GetField("presentationMotionLimits", F).SetValue(player, false);
                    bool accepted = player.PlayServerVariation(listening.variationId, 4f, 1f);
                    Player.GetField("presentationMotionLimits", F).SetValue(player, true);
                    if (accepted) Play("laugh-interrupted@" + after.ToString("F1", Inv), listening, 3.2f, 4f, null);
                    else Play("laugh-kept@" + after.ToString("F1", Inv), laugh, ClipLength(laugh, gender) - after + 1.3f, 2.5f, null);
                }
            // 8. each laugh starting from every listening pose (one listener per gender)
            if (ctx.laughDone.Add(gender))
                foreach (var entry in cores)
                    foreach (var laugh in entries.Where(e => e.variationId.StartsWith("ACT_10.laugh", StringComparison.Ordinal)))
                    {
                        Play("settle", entry, 3.2f, 4f, null);
                        Play("laugh-on-core", laugh, ClipLength(laugh, gender) + 1.3f, 2.5f, null);
                    }
            }
            // 9. into and out of the crossed-leg poses
            foreach (string id in new[] { "EM_05.cold_monitoring", "EM_07.closed_posture_negative", "EM_07.disengaged_negative",
                         "AL_03.low_engagement_positive", "AL_03.passive_acceptance" })
            {
                var crossed = entries.FirstOrDefault(e => e.variationId == id);
                if (crossed == null || rest == null) continue;
                Play("settle", rest, 3.2f, 4f, null);
                Play("legs-in", crossed, 3.2f, 4f, null);
                Play("legs-out", rest, 3.2f, 4f, null);
            }
            // 10. scripted face reactions: alone, replaced by another, replaced by the body clip, stopped
            if (rest != null)
            {
                bool React(string id, bool faceOnly)
                {
                    Player.GetField("presentationMotionLimits", F).SetValue(player, false);
                    bool accepted = player.PlayServerVariation(id, 1.6f, 1f, null, false, faceOnly);
                    Player.GetField("presentationMotionLimits", F).SetValue(player, true);
                    return accepted;
                }
                const string Smile = "EM_01.approving_smile", Disagree = "EM_05.restrained_disagreement";
                Play("settle", rest, 3.2f, 4f, null);
                Record(React(Smile, true) ? "face-smile" : "face-smile(refused)", Smile, 2.4f);
                Record(React(Disagree, true) ? "face-disagree" : "face-disagree(refused)", Disagree, 2.4f);
                React(Smile, true); Record("face-start", Smile, .6f);
                Record(React(Disagree, true) ? "face-cut-by-face" : "face-cut-by-face(refused)", Disagree, 2.4f);
                Play("settle", rest, 2.4f, 4f, null);
                React(Smile, true); Record("face-start", Smile, .6f);
                Record(React(Smile, false) ? "face-cut-by-body" : "face-cut-by-body(refused)", Smile, 3.2f);
                Play("settle", rest, 3.2f, 4f, null);
                React(Smile, true); Record("face-start", Smile, .6f);
                player.StopAction(); Record("face-cut-by-stop", Smile, 2.4f);
                Play("settle", rest, 3.2f, 4f, null);
            }
            player.StopAction();
            var release = new Window();
            for (int i = 0; i < 240; i++) Frame(release);
            var idleClip = Player.GetField("idleClipOverride", F).GetValue(player) as AnimationClip;
            if (!idleClip) ctx.catalog.TryGetClip((string)Player.GetField("defaultIdleVariation", F).GetValue(player), gender, out idleClip);
            var mixer = (AnimationMixerPlayable)Player.GetField("mixer", F).GetValue(player);
            float idleTime = idleClip ? Mathf.Repeat((float)mixer.GetInput(0).GetTime(), idleClip.length) : 0f;
            var idleFace = idleClip ? FaceOf(ctx, idleClip).reference : new Dictionary<string, AnimationCurve>();
            int compared = 0, leftover = 0;
            var examples = new List<string>();
            foreach (var face in actor.faces.Where(f => f.part != null && !f.body))
                for (int i = 0; i < face.shapes.Length; i++)
                {
                    float actual = face.renderer.GetBlendShapeWeight(i), low = 0f, high = 0f;
                    if (idleFace.TryGetValue(face.part + "|" + face.shapes[i], out var curve))
                    {
                        float a = curve.Evaluate(idleTime - 1f / 30f), b = curve.Evaluate(idleTime), c = curve.Evaluate(idleTime + 1f / 30f);
                        low = Mathf.Clamp(Mathf.Min(a, Mathf.Min(b, c)), 0f, 100f); high = Mathf.Clamp(Mathf.Max(a, Mathf.Max(b, c)), 0f, 100f);
                    }
                    compared++;
                    if (actual >= low - 1.5f && actual <= high + 1.5f) continue;
                    leftover++;
                    if (examples.Count < 6) examples.Add($"{face.path}.{face.shapes[i]}={actual:F0} (idle authors {low:F0}..{high:F0})");
                }
            ctx.summary.Add(string.Format(Inv, "BLEND {0}: simulated at {1} fps; back in idle (t={2:F2}s) {3} face shapes compared with the idle clip, {4} differ{5}{6}",
                actor.label, Fps, idleTime, compared, leftover, examples.Count > 0 ? ": " + string.Join(", ", examples) : "",
                lateError != null ? "; late-update steps stopped: " + lateError : ""));
        }
        finally
        {
            Player.GetMethod("DestroyAnimationGraph", F).Invoke(player, null);
            ResetFace(actor);
        }
    }

    /// <summary>Shortest distance between two line segments.</summary>
    private static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        if (a < 1e-8f || e < 1e-8f) return Vector3.Distance(p1, p2);
        float c = Vector3.Dot(d1, r), b = Vector3.Dot(d1, d2), denominator = a * e - b * b;
        float s = denominator > 1e-8f ? Mathf.Clamp01((b * f - c * e) / denominator) : 0f;
        float t = (b * s + f) / e;
        if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
        else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
        return Vector3.Distance(p1 + d1 * s, p2 + d2 * t);
    }

    private static float ClipLength(AudienceAnimationCatalog.Entry entry, AudienceGender gender)
    {
        var clip = gender == AudienceGender.Male ? entry.maleClip : entry.femaleClip;
        return clip ? clip.length : 0f;
    }
}
