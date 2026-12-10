using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Playables;

// Exercises the production PCM handler and the ten presentation models without entering Play Mode.
[InitializeOnLoad]
internal static class RehearLiveReplyChecks
{
    private const string Request = "Temp/RehearLiveReplyChecks.request";
    private const string Report = "Temp/RehearLiveReplyChecks.txt";
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static RehearLiveReplyChecks() => EditorApplication.update += Poll;

    public static void RunTurnChecks()
    {
        CheckSpeakerSelection();
        CheckLiveReplyTiming();
        CheckWaitingReplyGaze();
        Debug.Log("PASS speaker selection, reply deadlines, and pre-reply gaze");
    }

    private static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode) return;
        string check = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        try
        {
            if (check == "timing")
            {
                CheckLiveReplyTiming();
                CheckWaitingReplyGaze();
                File.WriteAllText(Report, "PASS reply timing and pre-reply gaze");
                return;
            }

            CheckAudio();
            CheckMouthShapes();
            CheckSpeakerSelection();
            CheckLiveReplyTiming();
            CheckWaitingReplyGaze();
            string gestures = CheckReplyGesturesAndSpatialVoice();
            File.WriteAllText(Report, "PASS split PCM, audible clip samples, fades, and empty/truncated audio rejection. Ten audience mouth meshes verified. Speaker rotation and inactive/busy-seat exclusion verified.\nPASS direct answers retain their deadlines when the presenter continues. Solicited answers expire on slide changes, and unsolicited clarifications still wait for a turn.\n" + gestures);
        }
        catch (Exception error)
        {
            File.WriteAllText(Report, "FAIL " + error);
        }
    }

    private static void CheckWaitingReplyGaze()
    {
        var actor = new GameObject("Waiting listener gaze check");
        try
        {
            Transform Child(string name, Vector3 localPosition, Transform parent)
            {
                var child = new GameObject(name).transform;
                child.SetParent(parent, false);
                child.localPosition = localPosition;
                return child;
            }
            var head = Child("Head", Vector3.zero, actor.transform);
            var forward = Child("Gaze forward", Vector3.zero, head);
            var presenter = Child("Presenter", new Vector3(2, 0, 4), actor.transform);
            var slide = Child("Slide", new Vector3(-2, 0, 4), actor.transform);
            var gaze = actor.AddComponent<AudienceGazeController>();
            var type = typeof(AudienceGazeController);
            type.GetField("headBone", Instance).SetValue(gaze, head);
            type.GetField("gazeForwardReference", Instance).SetValue(gaze, forward);
            type.GetField("randomTargetOffsetRange", Instance).SetValue(gaze, Vector3.zero);
            gaze.ConfigureTargets(presenter, slide);
            type.GetMethod("UsePresentationGazeLimits", Instance).Invoke(gaze, null);
            gaze.ResetManualGaze();
            gaze.ApplyServerGaze("slide_transition_glance", 3.5f, 0f);
            var restore = type.GetMethod("RestoreAuthoredHeadPose", Instance);
            float clock = 0f;
            void Advance(int frames)
            {
                for (int i = 0; i < frames; i++)
                {
                    restore.Invoke(gaze, null);
                    gaze.ApplyGaze(1f / 60f, clock += 1f / 60f);
                }
            }

            Advance(45);
            float beforeReply = Vector3.Angle(head.forward, presenter.position - head.position);
            Require((bool)type.GetMethod("BeginLiveReplyGaze", Instance).Invoke(gaze, null),
                "Configured listener could not begin the waiting look");
            Advance(45);
            float whileWaiting = Vector3.Angle(head.forward, presenter.position - head.position);
            Require(whileWaiting < beforeReply - 5f, "Selected listener did not look toward the presenter while waiting");

            type.GetMethod("EndLiveReplyGaze", Instance).Invoke(gaze, null);
            var beforeRelease = head.rotation;
            Advance(1);
            Require(Quaternion.Angle(beforeRelease, head.rotation) < 1f, "Canceling the waiting look snapped the head pose");
            Advance(85);
            float afterCancel = Vector3.Angle(head.forward, presenter.position - head.position);
            Require(afterCancel > whileWaiting + 5f, "Canceling the waiting look did not return to the active slide gaze");
        }
        finally { UnityEngine.Object.DestroyImmediate(actor); }
    }

    private static void CheckLiveReplyTiming()
    {
        var owner = new GameObject("Live reply turn check");
        var bindingsType = typeof(PresentationAudienceBindings);
        var current = bindingsType.GetField("currentReply", Instance);
        var request = new UnityWebRequest();
        var bindings = owner.AddComponent<PresentationAudienceBindings>();
        try
        {
            var flow = owner.AddComponent<PresentationFlowController>();
            typeof(PresentationFlowController).GetField("liveAudienceReply", Instance).SetValue(flow, true);
            typeof(PresentationFlowController).GetProperty("State", Instance).SetValue(flow, PresentationFlowState.Running);
            bindingsType.GetField("presentationFlow", Instance).SetValue(bindings, flow);
            Require(flow.PresenterResumed(0), "Expected resumed presenter input for the turn check");

            var actor = new GameObject("Aud_M_01_ReplyCheck");
            actor.transform.SetParent(owner.transform);
            var listener = actor.AddComponent<AudienceAgent>();
            var animation = actor.AddComponent<AudienceAnimationPlayer>();
            bindings.seating = owner.AddComponent<AudienceSeating>();
            bindings.seating.members = new[] { listener };
            bindingsType.GetMethod("OnAudienceQuestionDetected", Instance)
                .Invoke(bindings, new object[] { "test-reply", "open_question", -1d, 0, false, null });
            Require(actor.GetComponent<AudienceQuestionSpeaker>(), "Presenter input blocked an accepted question before requesting audio");

            var type = bindingsType.GetNestedType("LiveReply", BindingFlags.NonPublic);
            var cueField = type.GetField("Cue", Instance);
            var deadline = type.GetProperty("Deadline", Instance);
            var fixedReply = Activator.CreateInstance(type, true);
            cueField.SetValue(fixedReply, "reply_yes");
            Require((double)deadline.GetValue(fixedReply) == 2d, "Fixed answer lost its original deadline");
            cueField.SetValue(fixedReply, "open_question");
            Require((double)deadline.GetValue(fixedReply) == 2.8d, "Open answer lost its generation time");
            var fallback = type.GetField("UsedWavFallback", Instance);
            fallback.SetValue(fixedReply, true);
            Require((double)deadline.GetValue(fixedReply) == 4.6d, "WAV recovery lost its reply window");
            fallback.SetValue(fixedReply, false);
            cueField.SetValue(fixedReply, "clarify");
            Require((double)deadline.GetValue(fixedReply) == 3.6d, "Clarification lost its generation time");

            var reply = Activator.CreateInstance(type, true);
            cueField.SetValue(reply, "clarify");
            type.GetField("Animation", Instance).SetValue(reply, animation);
            type.GetField("Request", Instance).SetValue(reply, request);
            type.GetField("SpeechEnd", Instance).SetValue(reply, -1d);
            type.GetField("ReservedTurn", Instance).SetValue(reply, true);
            current.SetValue(bindings, reply);

            var update = bindingsType.GetMethod("UpdateLiveReply", Instance);
            update.Invoke(bindings, null);
            Require(current.GetValue(bindings) == null, "A clarification survived resumed presenter speech");

            var pending = Activator.CreateInstance(type, true);
            cueField.SetValue(pending, "reply_yes");
            type.GetField("Animation", Instance).SetValue(pending, animation);
            type.GetField("Request", Instance).SetValue(pending, new UnityWebRequest());
            type.GetField("SpeechEnd", Instance).SetValue(pending, -1d);
            current.SetValue(bindings, pending);
            update.Invoke(bindings, null);
            Require(current.GetValue(bindings) == pending, "Presenter speech canceled a timely direct acknowledgment");
            bindingsType.GetMethod("EndLiveReply", Instance).Invoke(bindings, new object[] { "test_ack_done" });

            var openAnswer = Activator.CreateInstance(type, true);
            cueField.SetValue(openAnswer, "open_question");
            type.GetField("Animation", Instance).SetValue(openAnswer, animation);
            type.GetField("Request", Instance).SetValue(openAnswer, new UnityWebRequest());
            type.GetField("SpeechEnd", Instance).SetValue(openAnswer, -2.2d);
            current.SetValue(bindings, openAnswer);
            update.Invoke(bindings, null);
            Require(current.GetValue(bindings) == openAnswer, "Presenter speech canceled a timely open answer");
            type.GetField("SpeechEnd", Instance).SetValue(openAnswer, -3d);
            update.Invoke(bindings, null);
            Require(current.GetValue(bindings) == null, "An open answer survived its deadline");

            type.GetField("SlideIndex", Instance).SetValue(fixedReply, flow.CurrentSlideIndex + 1);
            current.SetValue(bindings, fixedReply);
            update.Invoke(bindings, null);
            Require(current.GetValue(bindings) == null, "An answer survived a slide change");

            var noAudio = Activator.CreateInstance(type, true);
            current.SetValue(bindings, noAudio);
            Require(!(bool)bindingsType.GetMethod("BeginBufferedSpeakingTurn", Instance)
                        .Invoke(bindings, new object[] { noAudio, 0d }) && current.GetValue(bindings) == null,
                "The response reserved a hand gesture before audio was available");
        }
        finally
        {
            bindingsType.GetMethod("EndLiveReply", Instance).Invoke(bindings, new object[] { "timing_test_ended" });
            UnityEngine.Object.DestroyImmediate(owner);
        }
    }

    private static string CheckReplyGesturesAndSpatialVoice()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var timings = new System.Collections.Generic.List<string>();
        var type = typeof(AudienceAnimationPlayer);
        try
        {
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/03_Prefabs/Audience/Presentation" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => Path.GetFileName(path).StartsWith("Aud_M_01_") ||
                    Path.GetFileName(path).StartsWith("Aud_W_01_")).ToArray();
            Require(paths.Length == 2, "Expected male and female gesture samples");
            foreach (string path in paths)
            {
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                var speaker = actor.GetComponent<AudienceQuestionSpeaker>();
                if (!speaker) speaker = actor.AddComponent<AudienceQuestionSpeaker>();
                foreach (var animator in actor.GetComponentsInChildren<Animator>(true))
                {
                    animator.enabled = true;
                    animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                }
                try
                {
                    Require((bool)type.GetMethod("CreateAnimationGraph", Instance).Invoke(body, null), "Animation graph missing");
                    var graph = (PlayableGraph)type.GetField("playableGraph", Instance).GetValue(body);
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    graph.Evaluate(0f);
                    Require((bool)type.GetMethod("BeginLiveReplyGesture", Instance).Invoke(body, null), "Gesture did not start");
                    var advance = type.GetMethod("Advance", Instance);
                    var cue = type.GetMethod("UpdateQuestionSpeechCue", Instance);
                    void Frame()
                    {
                        advance.Invoke(body, new object[] { 1f / 60f });
                        graph.Evaluate(1f / 60f);
                        cue.Invoke(body, null);
                    }
                    int raisedAt = 0;
                    for (int i = 1; i <= 50; i++)
                    {
                        Frame();
                        if (!body.IsReadyForQuestionSpeech) continue;
                        raisedAt = i;
                        break;
                    }
                    Require(raisedAt > 0, actor.name + " did not raise its hand");
                    var hands = (Transform[])type.GetField("questionHands", Instance).GetValue(body);
                    var startingHeights = (float[])type.GetField("questionHandStart", Instance).GetValue(body);
                    float HandLift() => hands.Select((hand, i) => hand ?
                        Vector3.Dot(hand.position - actor.transform.position, actor.transform.up) - startingHeights[i] : 0f).Max();
                    for (int i = 0; i < 45; i++) Frame();
                    Require(HandLift() > .14f, actor.name + " did not hold the raised cue");
                    type.GetMethod("ContinueLiveReplyGesture", Instance).Invoke(body, null);
                    for (int i = 0; i < 120; i++) Frame();
                    type.GetMethod("ReleaseLiveReplyTurn", Instance).Invoke(body, null);
                    for (int i = 0; i < 20; i++) Frame();
                    Require(!body.IsQuestionTurn && body.IsAtBaseline, actor.name + " did not release the turn");
                    typeof(AudienceQuestionSpeaker).GetMethod("PrepareLiveReply", Instance).Invoke(speaker, null);
                    var voice = speaker.Voice;
                    Require(voice.transform.parent.name == "head" && voice.spatialBlend == 1f &&
                        voice.spread == 0f && voice.dopplerLevel == 0f && voice.minDistance == 2.5f &&
                        voice.maxDistance == 14f, actor.name + " spatial voice settings");
                    if (timings.Count == 0) CheckOpeningConfusion(body);
                    timings.Add($"{actor.name}: hand raised after {raisedAt / 60f:F2}s, held and released; head-mounted 3D voice.");
                }
                finally { UnityEngine.Object.DestroyImmediate(actor); }
            }
        }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
        return string.Join("\n", timings) + "\nPASS opening confusion withheld until eight seconds of evaluated speech.";
    }

    private static void CheckOpeningConfusion(AudienceAnimationPlayer body)
    {
        var study = new StudyRecorder("000", new StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            var clock = new PresentationClock();
            var type = typeof(AudienceAnimationPlayer);
            body.ConfigureStudy(study, clock, "audience_01");
            type.GetMethod("UsePresentationMotionLimits", Instance).Invoke(body, null);
            var suppress = type.GetMethod("PresentationSuppression", Instance);
            string Reason() => (string)suppress.Invoke(body, new object[] { "CT_05.confused_glance", false, false, false, false });
            void Evaluated(float duration, float silence, int words) => study.Record(new StudyEvent
            {
                event_type = "audio_evaluation",
                speech_metrics = new StudySpeechMetrics { duration_s = duration, pause_total_s = silence, word_count = words }
            });
            study.StartRound(1, "A", "opening regression");
            Evaluated(15f, 0, 0);
            Evaluated(2.5f, .25f, 6);
            Require(Reason() == "opening_speech_evidence", "intro or silence triggered confusion; reason=" + Reason());
            for (int i = 0; i < 3; i++) Evaluated(2.5f, .25f, 6);
            Require(Reason() == null, "confusion unavailable with enough evaluated speech");
            foreach (string objection in new[] { "EM_05.skeptical_monitoring", "EM_05.restrained_disagreement" })
            {
                Require((string)suppress.Invoke(body, new object[] { objection, false, false, false, false }) == "opening_listening_window",
                    "generic negative opening guard was lifted");
                Require((string)suppress.Invoke(body, new object[] { objection, false, true, false, false }) == null,
                    "grounded contradiction blocked by the generic negative guard");
            }
            study.StartRound(2, "B", "opening regression");
            Require(!study.HasOpeningSpeechEvidence && Reason() == null, "control replay affected by opening guard");
        }
        finally
        {
            body.ConfigureStudy(null, null, null);
            study.Dispose();
            File.Delete(Path.Combine(study.Folder, "events.jsonl"));
            Directory.Delete(study.Folder);
        }
    }

    private static void CheckSpeakerSelection()
    {
        var method = typeof(PresentationAudienceBindings).GetMethod("SelectLiveReplySpeaker",
            BindingFlags.NonPublic | BindingFlags.Static);
        var members = new AudienceAgent[3];
        try
        {
            for (int i = 0; i < members.Length; i++)
            {
                var actor = new GameObject($"Aud_M_0{i + 1}_Check");
                actor.AddComponent<AudienceAnimationPlayer>();
                members[i] = actor.AddComponent<AudienceAgent>();
                members[i].Configure($"audience_{i + 1}", null);
            }
            int Select(int first) => ((ValueTuple<int, string, AudienceAnimationPlayer>)method.Invoke(null,
                new object[] { members, first })).Item1;

            Require(Select(0) == 0 && Select(1) == 1 && Select(2) == 2,
                "Available audience members did not rotate across seats");
            members[2].gameObject.SetActive(false);
            Require(Select(2) == 0, "Rotation did not skip the inactive member and wrap around");
            var busy = members[1].GetComponent<AudienceAnimationPlayer>();
            var questionTurn = typeof(AudienceAnimationPlayer).GetField("questionTurn", Instance);
            questionTurn.SetValue(busy, true);
            Require(Select(1) == 0, "Audience member in another turn was selected");
        }
        finally
        {
            foreach (var member in members)
                if (member) UnityEngine.Object.DestroyImmediate(member.gameObject);
        }
    }

    private static void CheckAudio()
    {
        var type = typeof(PresentationAudienceBindings).GetNestedType("ReplyPcm", BindingFlags.NonPublic);
        using var handler = (DownloadHandlerScript)Activator.CreateInstance(type, true);
        var receive = type.GetMethod("ReceiveData", Instance);
        var makeClip = type.GetMethod("CreateClip", Instance);
        (AudioClip clip, string reason) CreateClip() =>
            ((AudioClip, string))makeClip.Invoke(handler, null);
        Require(CreateClip().reason == "empty_audio", "Empty response was accepted");
        // Constant nonzero PCM makes sudden discontinuities easy to detect.
        var pcm = new byte[12000];
        for (int i = 1; i < pcm.Length; i += 2) pcm[i] = 32;
        receive.Invoke(handler, new object[] { new byte[] { pcm[0] }, 1 });
        Require(CreateClip().reason == "incomplete_audio", "Partial sample was accepted");
        receive.Invoke(handler, new object[] { pcm.Skip(1).ToArray(), pcm.Length - 1 });
        var (clip, _) = CreateClip();
        Require(clip && clip.samples == 6000 && clip.channels == 1 && clip.frequency == 32000,
            "PCM clip format or split sample");
        try
        {
            var samples = new float[clip.samples];
            Require(clip.GetData(samples, 0), "Clip samples unavailable");
            Require(samples[0] == 0 && samples[1000] == .25f && samples[^1] == 0 &&
                samples[^2] < .002f, "Audible sample or fade");
        }
        finally { UnityEngine.Object.DestroyImmediate(clip); }

        using var quietHandler = (DownloadHandlerScript)Activator.CreateInstance(type, true);
        for (int i = 1; i < pcm.Length; i += 2) pcm[i] = 4;
        receive.Invoke(quietHandler, new object[] { pcm, pcm.Length });
        var (quietClip, _) = ((AudioClip, string))makeClip.Invoke(quietHandler, null);
        try
        {
            var samples = new float[6000];
            Require(quietClip && quietClip.GetData(samples, 0) && Mathf.Approximately(samples[1000], .09375f),
                "Quiet speech was not boosted within the gain limit");
        }
        finally { UnityEngine.Object.DestroyImmediate(quietClip); }
    }

    private static void CheckMouthShapes()
    {
        var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/03_Prefabs/Audience/Presentation" })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(path => Path.GetFileName(path).StartsWith("Aud_", StringComparison.Ordinal)).ToArray();
        Require(paths.Length == 10, "Expected ten presentation audience prefabs");
        foreach (string path in paths)
        {
            var actor = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var shapes = actor.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(mesh => mesh.sharedMesh)
                .SelectMany(mesh => Enumerable.Range(0, mesh.sharedMesh.blendShapeCount)
                    .Select(mesh.sharedMesh.GetBlendShapeName)).ToArray();
            foreach (string needed in new[] { "jawopen", "mouthfunnel", "mouthpucker", "mouthclose" })
                Require(shapes.Any(shape => shape.EndsWith(needed, StringComparison.OrdinalIgnoreCase)),
                    actor.name + " missing " + needed);
        }
    }

    private static void Require(bool passed, string message)
    {
        if (!passed) throw new InvalidOperationException(message);
    }
}
