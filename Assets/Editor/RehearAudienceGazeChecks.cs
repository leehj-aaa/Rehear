using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

[InitializeOnLoad]
internal static class RehearAudienceGazeChecks
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Request = "Temp/RehearAudienceGazeChecks.request";
    const string Report = "Temp/AudienceGazeChecks.txt";
    static RehearAudienceGazeChecks() { EditorApplication.update += Poll; }
    static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
        File.Delete(Request);
        File.WriteAllText(Report, "Actual presentation prefabs and animation graphs; state-dependent gaze checks.\n");
        var scene = EditorSceneManager.NewPreviewScene();
        var randomState = UnityEngine.Random.state;
        try
        {
            CheckPresentationTargets();
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/03_Prefabs/Audience/Presentation" })
                .Select(AssetDatabase.GUIDToAssetPath).Where(path => Path.GetFileName(path).StartsWith("Aud_", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            Require(paths.Length == 10, "Expected ten presentation audience prefabs");
            foreach (string path in paths)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                foreach (var animator in actor.GetComponentsInChildren<Animator>()) { animator.enabled = true; animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
                if (!(bool)typeof(AudienceAnimationPlayer).GetMethod("CreateAnimationGraph", Private).Invoke(body, null)) throw new Exception(name + ": no animation graph");
                var graph = (PlayableGraph)typeof(AudienceAnimationPlayer).GetField("playableGraph", Private).GetValue(body);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                try
                {
                    graph.Evaluate(0);
                    var presenter = new GameObject("Presenter check").transform;
                    var slide = new GameObject("Slide check").transform;
                    SceneManager.MoveGameObjectToScene(presenter.gameObject, scene);
                    SceneManager.MoveGameObjectToScene(slide.gameObject, scene);
                    var gaze = actor.GetComponent<AudienceGazeController>();
                    if (!gaze) gaze = AudienceGazeController.AttachUnconfiguredActor(actor, presenter, slide);
                    Require(gaze, name + ": no gaze controller or usable head bone");
                    var head = (Transform)typeof(AudienceGazeController).GetField("headBone", Private).GetValue(gaze);
                    var forward = (Transform)typeof(AudienceGazeController).GetField("gazeForwardReference", Private).GetValue(gaze);
                    // Anatomical eye bones independently validate the authored face direction.
                    Transform eyes = null;
                    foreach (var t in actor.GetComponentsInChildren<Transform>()) if (t.name == "eyes") eyes = t;
                    Vector3 face = eyes ? Vector3.ProjectOnPlane(eyes.forward, actor.transform.up).normalized : actor.transform.forward;
                    if (face.sqrMagnitude < .5f) face = actor.transform.forward;
                    float axisError = Vector3.Angle(Vector3.ProjectOnPlane(forward.forward, actor.transform.up), face);
                    Require(axisError < 15f, name + " face axis " + axisError);
                    File.AppendAllText(Report, $"PASS {name} face axis error={axisError:F1}\n");
                    presenter.position = head.position + Quaternion.AngleAxis(20f, actor.transform.up) * face * 3f;
                    slide.position = head.position + Quaternion.AngleAxis(-25f, actor.transform.up) * face * 3f;
                    gaze.ConfigureTargets(presenter, slide);
                    gaze.ResetManualGaze();
                    Check(gaze, graph, forward, presenter, name, "presenter", 1, 1);
                    Check(gaze, graph, forward, presenter, name, "presenter", 1, -.6f);
                    Check(gaze, graph, forward, slide, name, "slide", 1, 1);
                    CheckAuthoredGaze(gaze, graph, head, name);
                    CheckDisengagedGaze(gaze, graph, head, name);
                    gaze.ResetManualGaze();
                    ((Rehear.Evc.Audience.IAudienceQuestionWaitReceiver)gaze).SetQuestionGenerationWaiting(true);
                    Check(gaze, graph, forward, presenter, name, "off_target", .2f, .2f);
                    Check(gaze, graph, forward, presenter, name, "slide", .2f, .2f);
                    gaze.SetQuestionGenerationWaiting(false);
                    // Nodding remains visible while the gaze controller keeps the
                    // audience generally oriented toward the presenter.
                    gaze.ApplyAudienceState(1f, 1f);
                    gaze.ApplyServerGaze("presenter", 10f, 0f);
                    Require(body.PlayServerVariation("CT_01.comprehension_nod", 4f, 1f), name + " nod command rejected");
                    var advanceBody = typeof(AudienceAnimationPlayer).GetMethod("Advance", Private);
                    float maxNodWeight = 0f, nodTargetError = 0f, nodGazeWeight = 0f;
                    for (int frame = 0; frame < 120; frame++)
                    {
                        advanceBody.Invoke(body, new object[] { 1f / 60f });
                        graph.Evaluate(1f / 60f);
                        gaze.ApplyGaze(1f / 60f, frame / 60f);
                        maxNodWeight = Mathf.Max(maxNodWeight, body.HeadNodWeight);
                        if (body.HeadNodWeight <= .9f) continue;
                        nodGazeWeight = gaze.CurrentGazeWeight;
                        nodTargetError = Vector3.Angle(forward.forward, presenter.position - forward.position);
                    }
                    Require(maxNodWeight > .9f, name + " nod did not reach full weight");
                    Require(nodGazeWeight > .45f && nodGazeWeight < .65f,
                        name + " nod gaze blend " + nodGazeWeight);
                    Require(nodTargetError < 20f, name + " looked away while nodding: " + nodTargetError);
                    File.AppendAllText(Report, $"PASS {name} presenter+nodding weight={gaze.CurrentGazeWeight:F2} targetError={nodTargetError:F1}\n");
                    body.StopAction();
                    // Exercise the study ending through the real flow and coordinator.
                    var coordinatorObject = new GameObject("Q&A coordinator check");
                    SceneManager.MoveGameObjectToScene(coordinatorObject, scene);
                    var coordinator = coordinatorObject.AddComponent<Rehear.Evc.Audience.AudienceReactionCoordinator>();
                    var agent = actor.GetComponent<AudienceAgent>();
                    if (!agent) agent = actor.AddComponent<AudienceAgent>();
                    agent.Configure("audience_01", agent.ActionRegistry);
                    coordinator.ConfigureAgents(new[] { agent });
                    coordinator.SetServerMode(true);
                    SubmitState(coordinator, agent, -.75f, .25f);
                    var flow = coordinatorObject.AddComponent<Rehear.Evc.Presentation.PresentationFlowController>();
                    typeof(Rehear.Evc.Presentation.PresentationFlowController).GetField("audienceCoordinator", Private)
                        .SetValue(flow, coordinator);
                    flow.FinishStudyAudience();
                    Require(flow.StudyAudienceFinished, name + " study audience was not closed");
                    coordinator.SetQuestionGenerationWaiting(false);
                    Check(gaze, graph, forward, presenter, name, "off_target", -.75f, .2f);
                    Check(gaze, graph, forward, presenter, name, "slide", -.75f, .2f);
                    coordinator.SetServerMode(false);
                    Require(!(bool)typeof(AudienceGazeController).GetField("questionPhaseActive", Private).GetValue(gaze), name + " question phase still active");
                    coordinator.EnterQuestionPhase();
                    // Runtime-only MonoBehaviours do not receive OnDisable in
                    // an edit-mode preview, so exercise that callback explicitly.
                    typeof(Rehear.Evc.Audience.AudienceReactionCoordinator).GetMethod("OnDisable", Private).Invoke(coordinator, null);
                    Require(!(bool)typeof(AudienceGazeController).GetField("questionPhaseActive", Private).GetValue(gaze), name + " question phase still active after disable");
                    coordinator.SetServerMode(true);
                    SubmitState(coordinator, agent, -.75f, .25f);
                    Require(Mathf.Approximately((float)typeof(AudienceGazeController).GetField("targetEngagement", Private).GetValue(gaze), -.75f),
                        name + " did not receive its evaluation through the coordinator");
                    if (path == paths[0]) CheckEngagement(gaze, graph, coordinator, agent);
                    CheckEyelids(body, graph, advanceBody, head, forward, name);
                    CheckPresentationPacing(body, advanceBody, name);
                    CheckOpeningResponse(body, advanceBody, name);
                    CheckScreenYaw(gaze, graph, head, forward, slide, name);
                    CheckReturnToPresenter(gaze, presenter, slide, name);
                    CheckFinalHeadSpeed(gaze, graph, head, name);
                    if (name == "Aud_M_05_MG2_Business")
                        CheckBusinessHeadBasis(body, forward, name);
                    if (name == "Aud_W_05_FH2_Business")
                    {
                        Require(Vector3.Angle(forward.localRotation * Vector3.forward, Vector3.down) < .1f,
                            name + " is using the detached eye control as its head axis");
                        CheckHeadRollPlayback(body, gaze, graph, advanceBody, head, forward, presenter,
                            name, "CT_01.stable_comprehension");
                    }
                    if (name == "Aud_W_01_FT2_Business")
                        CheckHeadRollPlayback(body, gaze, graph, advanceBody, head, forward, presenter,
                            name, "CT_05.head_tilt_recheck");
                    if (name.StartsWith("Aud_M_01", StringComparison.Ordinal) || name.StartsWith("Aud_W_01", StringComparison.Ordinal))
                        MeasureAuthoredHead(body, forward, name);
                    Object.DestroyImmediate(coordinatorObject);
                    Object.DestroyImmediate(presenter.gameObject); Object.DestroyImmediate(slide.gameObject);
                }
                finally { if (graph.IsValid()) graph.Destroy(); Object.DestroyImmediate(actor); }
            }
            File.AppendAllText(Report, "PASS: all ten rigs receive E/C and track their targets; Q&A focus, nod blending and engagement-dependent dwell checked.\n");
        }
        catch (Exception error) { File.AppendAllText(Report, "FAIL: " + error + "\n"); }
        finally { EditorSceneManager.ClosePreviewScene(scene); UnityEngine.Random.state = randomState; }
    }

    static void CheckPresentationTargets()
    {
        foreach (var name in new[] { "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            var scene = EditorSceneManager.OpenPreviewScene($"Assets/01_Scene/{name}.unity");
            try
            {
                var roots = scene.GetRootGameObjects();
                var bindings = roots.SelectMany(root => root.GetComponentsInChildren<PresentationAudienceBindings>(true)).Single();
                var manager = roots.SelectMany(root => root.GetComponentsInChildren<PresentationManager>(true)).Single();
                Require(bindings.presenterTarget && bindings.presenterTarget.CompareTag("MainCamera") &&
                    bindings.presenterTarget.GetComponent<Camera>(), name + " presenter target is not the XR Main Camera");
                Require(bindings.slideTarget && bindings.slideTarget.name == "Slide" &&
                    bindings.slideTarget.Find("SlideScreen") is RectTransform screen &&
                    manager.deskScreen && screen != manager.deskScreen.rectTransform,
                    name + " gaze target is not the wall screen");
                File.AppendAllText(Report, $"PASS {name} XR Main Camera and wall Slide/SlideScreen targets\n");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }
    static void Check(AudienceGazeController gaze, PlayableGraph graph, Transform forward, Transform target, string name, string action, float engagement, float clarity)
    {
        gaze.ApplyAudienceState(engagement, clarity);
        gaze.ApplyGaze(0f, float.MaxValue);
        Require(gaze.ApplyServerGaze(action, 10, 0), name + " cue rejected: " + action);
        int frames = action == "off_target" ? 50 : 78;
        for (int frame = 0; frame < frames; frame++)
        {
            graph.Evaluate(1f / 60f);
            gaze.ApplyGaze(1f / 60f, frame / 60f);
        }
        float error = Vector3.Angle(forward.forward, target.position - forward.position);
        Require(gaze.CurrentGazeWeight > .9f && error < (action == "off_target" ? 24f : 15f), name + " " + action + " tracking error " + error);
        File.AppendAllText(Report, $"PASS {name} {action} E={engagement:F1} C={clarity:F1} weight={gaze.CurrentGazeWeight:F2} targetError={error:F1}\n");
    }

    static void SubmitState(AudienceReactionCoordinator coordinator, AudienceAgent agent, float engagement, float clarity)
    {
        coordinator.HandleAudienceStates(new[] { new AudienceUpdateDto
            { agent_id = agent.AgentId, state = new EvcStateDto { E = engagement, C = clarity } } });
    }

    static void CheckAuthoredGaze(AudienceGazeController gaze, PlayableGraph graph, Transform head, string name)
    {
        Require(gaze.ApplyServerGaze("gaze_head.off_target_gaze", 2f, 0f), name + " authored cue rejected");
        for (int frame = 0; frame < 45; frame++)
        {
            graph.Evaluate(1f / 60f);
            var authored = head.rotation;
            gaze.ApplyGaze(1f / 60f, frame / 60f);
            if (frame == 44)
                Require(gaze.CurrentGazeWeight == 0f && Quaternion.Angle(authored, head.rotation) < .1f,
                    name + " authored pose was redirected to a room target");
        }
        File.AppendAllText(Report, $"PASS {name} off-target cue preserves authored head motion\n");
    }

    static void CheckDisengagedGaze(AudienceGazeController gaze, PlayableGraph graph, Transform head, string name)
    {
        gaze.ApplyAudienceState(-.6f, .5f);
        string[] cues = { "gaze_head.slide_speaker_tracking", "gaze_head.positive_monitoring", "presenter" };
        for (int frame = 0; frame < 240; frame++)
        {
            float clock = frame / 60f;
            if (frame % 20 == 0) Require(gaze.ApplyServerGaze(cues[frame / 20 % cues.Length], 2f, clock), name + " cue was not handled");
            graph.Evaluate(1f / 60f);
            var authored = head.rotation;
            gaze.ApplyGaze(1f / 60f, clock);
            if (frame >= 20)
                Require(gaze.CurrentGazeWeight == 0f && Quaternion.Angle(authored, head.rotation) < .1f,
                    name + " a repeated gaze cue pulled the disengaged head away from the clip");
        }
        File.AppendAllText(Report, $"PASS {name} disengaged head stays authored during repeated screen and presenter cues\n");
    }

    static void CheckPresentationPacing(AudienceAnimationPlayer body, MethodInfo advance, string name)
    {
        typeof(AudienceAnimationPlayer).GetMethod("UsePresentationMotionLimits", Private).Invoke(body, null);
        Require(body.PlayServerVariation("BL_01.neutral_listening", 2, 1), name + " first pose rejected");
        Require(!body.PlayServerVariation("BL_03.quiet_stable_posture", 2, 1), name + " pose changed too soon");
        Require(body.PlayServerVariation("AL_02.slight_head_tilt_check", 2, 1), name + " first tilt rejected");
        Require(!body.PlayServerVariation("EM_02.curious_head_tilt", 2, 1), name + " repeated head tilt accepted");
        advance.Invoke(body, new object[] { 10.1f });
        Require(body.PlayServerVariation("BL_03.quiet_stable_posture", 2, 1), name + " next pose still blocked");
        advance.Invoke(body, new object[] { 20f });
        Require(body.PlayServerVariation("EM_02.curious_head_tilt", 2, 1), name + " later tilt still blocked");
        File.AppendAllText(Report, $"PASS {name} presentation core-pose hold and shared tilt cooldown\n");
    }

    static void CheckOpeningResponse(AudienceAnimationPlayer body, MethodInfo advance, string name)
    {
        body.StopAction();
        advance.Invoke(body, new object[] { 30f });
        double now = 0d;
        var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
        clock.Start();
        body.ConfigureStudy(null, clock, "test");
        const string posture = "EM_05.skeptical_monitoring";
        body.ApplyAudienceState(.2f, .1f, -.40f);
        body.ApplyAudienceState(.2f, .1f, -.80f);
        now = 15d;
        Require(!body.PlayServerVariation(posture, 2, 1), name + " strong response was allowed in the opening");
        now = 31d;
        body.ApplyAudienceState(.2f, .1f, .1f);
        body.ApplyAudienceState(.2f, .1f, -.40f);
        Require(!body.PlayServerVariation(posture, 2, 1), name + " single negative sample changed posture");
        body.ApplyAudienceState(.2f, .1f, -.40f);
        Require(body.PlayServerVariation(posture, 2, 1), name + " sustained evaluation did not allow the reaction");
        body.StopAction();
        advance.Invoke(body, new object[] { 30f });
        const string closedPosture = "EM_07.closed_posture_negative";
        now = 19d;
        body.ApplyAudienceState(.1f, .2f, 0f);
        body.ApplyAudienceState(-.30f, .2f, -.10f);
        now = 21d;
        Require(!body.PlayServerVariation(closedPosture, 3.5f, 1), name + " one disengagement sample folded arms");
        now = 19d;
        body.ApplyAudienceState(-.34f, .2f, -.15f);
        Require(!body.PlayServerVariation(closedPosture, 3.5f, 1), name + " closed posture was allowed before 20 seconds");
        now = 21d;
        Require(body.PlayServerVariation(closedPosture, 3.5f, 1),
            name + " sustained low engagement/valence did not allow the server-selected posture");
        body.StopAction();
        body.ConfigureStudy(null, null, null);
        File.AppendAllText(Report, $"PASS {name} opening and sustained negative-response gates\n");
    }

    static void CheckScreenYaw(AudienceGazeController gaze, PlayableGraph graph, Transform head, Transform forward,
        Transform slide, string name)
    {
        typeof(AudienceGazeController).GetMethod("UsePresentationGazeLimits", Private).Invoke(gaze, null);
        gaze.ResetManualGaze();
        graph.Evaluate(0f);
        var origin = forward.position;
        var heading = Vector3.ProjectOnPlane(forward.forward, Vector3.up).normalized;
        slide.position = origin + Quaternion.AngleAxis(-32f, Vector3.up) * heading * 3f - Vector3.up * 1.8f;
        Require(gaze.ApplyServerGaze("slide", 2f, 0f), name + " low screen test cue rejected");
        float mostYaw = 0f;
        var previousCorrection = Quaternion.identity;
        var authored = head.rotation;
        for (int frame = 0; frame < 110; frame++)
        {
            head.rotation = authored;
            float yBefore = forward.forward.y;
            var before = head.rotation;
            gaze.ApplyGaze(1f / 60f, frame / 60f);
            Require(Mathf.Abs(forward.forward.y - yBefore) < .005f, name + " screen glance pitched the head down");
            var correction = head.rotation * Quaternion.Inverse(before);
            Require(Quaternion.Angle(previousCorrection, correction) < 2f, name + " screen correction jumped between frames");
            previousCorrection = correction;
            mostYaw = Mathf.Max(mostYaw, Quaternion.Angle(before, head.rotation));
        }
        Require(mostYaw > 12f, name + " screen did not receive a visible lateral look");
        File.AppendAllText(Report, $"PASS {name} wall screen cue: yaw without pitch, bounded per-frame rotation\n");
    }

    static void CheckReturnToPresenter(AudienceGazeController gaze, Transform presenter, Transform slide, string name)
    {
        var type = typeof(AudienceGazeController);
        var setState = type.GetMethod("SetState", Private);
        var stateType = setState.GetParameters()[0].ParameterType;
        var select = type.GetMethod("SelectNextRuleState", Private);
        var target = type.GetField("currentTarget", Private);
        foreach (string state in new[] { "Slide", "Authored" })
        {
            setState.Invoke(gaze, new[] { Enum.Parse(stateType, state), state == "Slide" ? slide : null });
            select.Invoke(gaze, null);
            Require((Transform)target.GetValue(gaze) == presenter, name + " chained a second off-presenter glance");
        }
        File.AppendAllText(Report, $"PASS {name} returns to presenter after each glance\n");
    }

    static void CheckFinalHeadSpeed(AudienceGazeController gaze, PlayableGraph graph, Transform head, string name)
    {
        const float dt = 1f / 60f;
        gaze.ResetManualGaze();
        gaze.ApplyAudienceState(-.6f, .5f);
        graph.Evaluate(0f);
        var neutral = head.rotation;
        gaze.ApplyGaze(dt, 0f);
        var previous = head.rotation;
        var nextPose = Quaternion.AngleAxis(52f, Vector3.up) * neutral;
        for (int frame = 1; frame <= 180; frame++)
        {
            head.rotation = nextPose;
            gaze.ApplyGaze(dt, frame * dt);
            Require(Quaternion.Angle(previous, head.rotation) <= .65f,
                name + " authored head turn exceeded the displayed speed limit");
            previous = head.rotation;
        }
        Require(gaze.CurrentGazeWeight == 0f && Quaternion.Angle(nextPose, head.rotation) < .3f,
            name + " smoothing did not settle on the authored pose");
        File.AppendAllText(Report, $"PASS {name} final head rotation is speed-limited and settles on authored pose\n");
    }

    static void CheckHeadRollPlayback(AudienceAnimationPlayer body, AudienceGazeController gaze,
        PlayableGraph graph, MethodInfo advance, Transform head, Transform forward, Transform presenter,
        string name, string variation)
    {
        var restore = typeof(AudienceGazeController).GetMethod("RestoreAuthoredHeadPose", Private);
        const float dt = 1f / 60f;
        float Roll()
        {
            var upright = Vector3.ProjectOnPlane(body.transform.up, forward.forward);
            return Vector3.SignedAngle(upright, forward.up, forward.forward);
        }

        body.StopAction();
        advance.Invoke(body, new object[] { 30f });
        gaze.ResetManualGaze();
        gaze.ApplyAudienceState(-.8f, 0f);
        graph.Evaluate(0f);
        var authored = head.localRotation;
        gaze.ApplyGaze(dt, 0f);
        head.rotation = Quaternion.AngleAxis(55f - Roll(), forward.forward) * head.rotation;
        Require(Mathf.Abs(Roll()) > 50f, name + " severe side tilt was not reproduced");
        restore.Invoke(gaze, null);
        Require(Quaternion.Angle(head.localRotation, authored) < .1f,
            name + " previous displayed head pose leaked into a frame without an animation write");

        Require(body.PlayServerVariation(variation, 60f, 1f),
            name + " the clip in the capture could not be played");
        float mostRoll = 0f;
        for (int frame = 0; frame < 1800; frame++)
        {
            if (frame == 300) gaze.ApplyAudienceState(.45f, .1f);
            if (frame == 1500) gaze.SetQuestionPhaseActive(true);
            if (frame % 300 == 150) gaze.ApplyServerGaze("slide", 2f, frame * dt);
            advance.Invoke(body, new object[] { dt });
            restore.Invoke(gaze, null);
            if (frame % 4 != 0) graph.Evaluate(dt);
            body.ApplyPropPoses();
            gaze.ApplyGaze(dt, frame * dt);
            mostRoll = Mathf.Max(mostRoll, Mathf.Abs(Roll()));
        }
        Require(mostRoll < 14f, name + " side tilt returned during the recorded clip: " + mostRoll);
        float targetError = Vector3.Angle(forward.forward, presenter.position - forward.position);
        Require(targetError < 8f, name + " face did not settle on the presenter after the glance");
        File.AppendAllText(Report, $"PASS {name} {variation}; frames without head writes recovered, maximum displayed roll {mostRoll:F1} degrees, presenter error {targetError:F1} degrees\n");
    }

    static void CheckBusinessHeadBasis(AudienceAnimationPlayer body, Transform forward, string name)
    {
        Require(Vector3.Angle(forward.localRotation * Vector3.forward, Vector3.down) < .1f,
            name + " is using the detached eye control as its head axis");
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        var animator = body.GetComponentInChildren<Animator>();
        foreach (string variation in new[] { "BL_03.quiet_stable_posture", "BL_01.neutral_listening" })
        {
            Require(catalog.TryGetClip(variation, body.Gender, out var clip), name + " missing " + variation);
            for (int i = 0; i < 60; i++)
            {
                clip.SampleAnimation(animator.gameObject, clip.length * i / 60f);
                var local = body.transform.InverseTransformDirection(forward.forward);
                float yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                float pitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
                Require(yaw < 12f || pitch < 12f, name + " neutral pose repeatedly looks up-right");
            }
        }
        File.AppendAllText(Report, $"PASS {name} calibrated head-local forward; two neutral clips sampled end to end\n");
    }

    static void MeasureAuthoredHead(AudienceAnimationPlayer body, Transform forward, string name)
    {
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        var animator = body.GetComponentInChildren<Animator>();
        string[] variations = { "BL_03.quiet_stable_posture", "BL_01.neutral_listening", "AL_03.low_engagement_positive",
            "CT_05.trying_to_understand", "EM_07.closed_posture_negative", "CT_08.gaze_withdrawal_confusion" };
        foreach (var variation in variations)
        {
            if (!catalog.TryGetClip(variation, body.Gender, out var clip)) continue;
            int leftDown = 0;
            for (int i = 0; i < 60; i++)
            {
                clip.SampleAnimation(animator.gameObject, clip.length * i / 60f);
                var direction = forward.forward;
                float yaw = Vector3.SignedAngle(body.transform.forward, Vector3.ProjectOnPlane(direction, body.transform.up), body.transform.up);
                if (yaw < -12f && Vector3.Dot(direction, body.transform.up) < -.17f) leftDown++;
            }
            File.AppendAllText(Report, $"RAW {name} {variation}: left/down samples={leftDown}/60\n");
        }
    }

    static void CheckEngagement(AudienceGazeController gaze, PlayableGraph graph, AudienceReactionCoordinator coordinator, AudienceAgent agent)
    {
        var currentState = typeof(AudienceGazeController).GetField("currentState", Private);
        Vector3 Measure(float engagement, float clarity)
        {
            UnityEngine.Random.InitState(63017);
            gaze.ResetManualGaze();
            SubmitState(coordinator, agent, engagement, clarity);
            var counts = Vector3.zero;
            for (int frame = 0; frame < 2415; frame++)
            {
                graph.Evaluate(.2f);
                gaze.ApplyGaze(.2f, frame * .2f);
                if (frame >= 15) counts[Convert.ToInt32(currentState.GetValue(gaze))]++;
            }
            var shares = counts / 2400f;
            File.AppendAllText(Report, $"DWELL E={engagement:F1} C={clarity:F1}: presenter={shares.x:P0}, slide={shares.y:P0}, authored={shares.z:P0}\n");
            return shares;
        }
        var low = Measure(-1f, 1f);
        var high = Measure(1f, 1f);
        var confused = Measure(1f, -1f);
        Require(high.x > low.x + .25f && low.z > high.z + .25f && confused.y > high.y + .06f && confused.x > .45f,
            "Engagement or slide-check dwell did not separate as expected");
    }

    static void CheckEyelids(AudienceAnimationPlayer body, PlayableGraph graph, MethodInfo advance, Transform head, Transform forward, string name)
    {
        var channels = body.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh)
            .SelectMany(r => Enumerable.Range(0, r.sharedMesh.blendShapeCount)
                .Select(i => (renderer: r, index: i, shape: r.sharedMesh.GetBlendShapeName(i))))
            .Where(s => s.shape.EndsWith("eyeBlinkLeft", StringComparison.OrdinalIgnoreCase) ||
                        s.shape.EndsWith("eyeBlinkRight", StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(channels.Length >= 2, name + " has no left/right eyelid shapes");
        Require(body.PlayServerVariation("ACT_04.drowsynod", 6, 1), name + " drowsy nod rejected");
        void Step()
        {
            for (int frame = 0; frame < 150; frame++)
            {
                advance.Invoke(body, new object[] { 1f / 60f });
                graph.Evaluate(1f / 60f);
                body.ApplyPropPoses();
            }
        }
        Step();
        Require(channels.All(s => s.renderer.GetBlendShapeWeight(s.index) >= 45f), name + " eyelids stayed open during drowsy nod");
        body.StopAction();Step();
        Require(channels.All(s => s.renderer.GetBlendShapeWeight(s.index) < 45f), name + " eyelids stayed closed after drowsy nod");
        File.AppendAllText(Report, $"PASS {name} drowsy eyelids: half closed, then restored\n");

        void SetHeadPitch(float degrees)
        {
            advance.Invoke(body, new object[] { 0f });
            graph.Evaluate(0f);
            var up = body.transform.up;
            var horizontal = Vector3.ProjectOnPlane(forward.forward, up).normalized;
            float pitch = degrees * Mathf.Deg2Rad;
            var direction = horizontal * Mathf.Cos(pitch) - up * Mathf.Sin(pitch);
            head.rotation = Quaternion.FromToRotation(forward.forward, direction) * head.rotation;
            body.ApplyPropPoses();
        }

        SetHeadPitch(35f);
        Require(channels.All(s => Mathf.Abs(s.renderer.GetBlendShapeWeight(s.index) - 18f) < 1f),
            name + " downward look did not narrow both eyes slightly");
        SetHeadPitch(0f);
        Require(channels.All(s => s.renderer.GetBlendShapeWeight(s.index) < 5f),
            name + " eyelids did not reopen when the head lifted");
        File.AppendAllText(Report, $"PASS {name} downward eyelids: slight closure, then restored\n");
    }
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
