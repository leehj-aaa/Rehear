using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Audio;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

[InitializeOnLoad]
internal static class RehearQuestStudyProbe
{
    private const string Root = "Temp/QuestStudyProbe/";
    private const string Request = Root + "run-audio.request";
    private const string Report = Root + "unity.txt";
    private const string Active = "Rehear.QuestStudyProbe";
    private const string PhotoModeKey = "Rehear.QuestStudyProbe.Photo";
    private const string Launcher = "Assets/01_Scene/Scene_Study.unity";
    private const BindingFlags InstancePrivate = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly List<XRDisplaySubsystem> Displays = new();
    private static readonly List<float> FrameTimes = new();
    private static readonly List<float> GpuTimes = new();
    private static readonly List<float> CompositorTimes = new();
    private static (Transform Actor, Transform Pelvis, AudienceSeat Seat, AudienceSeatedPose Pose)[] seats;
    private static AudienceAnimationPlayer[] actors;
    private static PresentationController controller;
    private static PresentationFlowController flow;
    private static AsyncOperation preload;
    private static StudyRecorder study;
    private static Task serverReady;
    private static double phaseSince;
    private static double activationRequested;
    private static double firstButton;
    private static int phase;
    private static int lastFrame = -1;
    private static bool preloadReported;
    private static bool approvalSent;
    private static bool confusionSent;
    private static bool risingSent;
    private static bool motionStressSent;
    private static float refreshRate;
    private static float maxPlanar;
    private static float maxVertical;
    private static float maxRoot;
    private static int outliers;
    private static int poses;
    private static double? photoCapturedAt;
    private static bool PhotoMode => SessionState.GetBool(PhotoModeKey, false);

    static RehearQuestStudyProbe() => EditorApplication.update += Tick;

    private static void Tick()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating || AssetDatabase.IsAssetImportWorkerProcess()) return;
        try
        {
            if (File.Exists(Request) && (!SessionState.GetBool(Active, false) || !EditorApplication.isPlayingOrWillChangePlaymode))
            {
                bool photoMode = File.ReadAllText(Request).Trim() == "photo";
                File.Delete(Request);
                SessionState.SetBool(PhotoModeKey, photoMode);
                File.WriteAllText(photoMode ? Root + "photo-unity.txt" : Report, "");
                var live = AudienceExperiment.Study;
                if (live != null && !AudienceExperiment.Aborted && !AudienceExperiment.IsComplete)
                    throw new InvalidOperationException("There is an active study. Nothing was interrupted.");
                if (!EditorApplication.isPlaying && SceneManager.GetActiveScene().isDirty)
                    throw new InvalidOperationException("There are unsaved scene edits.");
                if (EditorApplication.isPlaying && SceneManager.GetActiveScene().path != Launcher)
                    throw new InvalidOperationException("Open the study launcher before starting the test.");
                SessionState.SetBool(Active, true);
                MoveTo(0);
                photoCapturedAt = null;
                serverReady = null;
                lastFrame = -1;
                approvalSent = confusionSent = risingSent = motionStressSent = preloadReported = false;
                maxPlanar = maxVertical = maxRoot = 0;
                poses = outliers = 0;
                FrameTimes.Clear();
                GpuTimes.Clear();
                CompositorTimes.Clear();
                Log(photoMode ? "START photo test ID 000; no microphone capture." :
                    "START test ID 000; no participant recordings; requires tracked Link.");
                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    if (SceneManager.GetActiveScene().path != Launcher) EditorSceneManager.OpenScene(Launcher);
                    EditorSceneManager.playModeStartScene = null;
                    EditorApplication.ExecuteMenuItem("Window/General/Game");
                    EditorApplication.isPlaying = true;
                    return;
                }
            }

            if (!SessionState.GetBool(Active, false) || !EditorApplication.isPlaying || lastFrame == Time.frameCount) return;
            lastFrame = Time.frameCount;
            if (phaseSince == 0) phaseSince = Now;
            if (Now - phaseSince > 105) throw new TimeoutException($"Phase {phase} timed out.");
            var name = SceneManager.GetActiveScene().name;
            switch (phase)
            {
                case 0 when name == "Scene_Study":
                    StartStudy();
                    break;
                case 1 when name == "Scene_00_5_Tutorial":
                    StartTutorialPractice();
                    break;
                case 2:
                    ContinueTutorialWhenPreloaded();
                    break;
                case 3 when name == "Scene_02_Presentation":
                    Log($"FIRST_SCENE_VISIBLE seconds={Now - activationRequested:F3}");
                    MoveTo(4);
                    break;
                case 4:
                    WaitForLinkAndStartRound();
                    break;
                case 5:
                    SampleRound();
                    break;
                case 6 when name == "Scene_Study":
                    Finish();
                    break;
            }
        }
        catch (Exception error)
        {
            Log("FAIL " + error);
            if (SessionState.GetBool(Active, false))
            {
                if (AudienceExperiment.Study?.ParticipantId == "000")
                    AudienceExperiment.AbortStudy("quest_diagnostic_failed");
                SessionState.SetBool(Active, false);
                MoveTo(0);
                if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
            }
        }
    }

    private static void StartStudy()
    {
        if (PhotoMode && EvcEnvironmentConfig.UseLocalRecordingServer &&
            EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync != null)
        {
            serverReady ??= EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync(CancellationToken.None);
            if (!serverReady.IsCompleted) return;
            serverReady.GetAwaiter().GetResult();
        }
        var slides = PhotoMode ? LoadPhotoDeck() :
            Resources.LoadAll<Texture2D>("Study/Rehearsal").OrderBy(slide => slide.name).ToArray();
        if (slides.Length == 0) throw new InvalidOperationException("The bundled test slides are missing.");
        var path = PhotoMode ? Root + "photo-deck/deck.pdf" :
            Path.Combine(Application.streamingAssetsPath, "Study", "ReHear-Test-Slides.pdf");
        var pdf = new BinaryFileDto { bytes = File.ReadAllBytes(path), file_name = Path.GetFileName(path), mime_type = "application/pdf" };
        var scene = AudienceExperiment.BeginStudy("000", new StudyEvent
        {
            task_duration_sec = 180,
            recording_consent = true,
            framework_version = "quest-link-diagnostic",
            mapping_rule_version = "pilot-playback-v7",
            animation_set_version = "pilot-authored-ct-v3"
        }, null, slides, slides, "추천 알고리즘 연습", "추천 알고리즘 연습", pdf, pdf, skipTutorial: PhotoMode);
        study = AudienceExperiment.Study;
        Log($"STUDY_LOG {study.Folder}");
        if (PhotoMode) activationRequested = Now;
        MoveTo(PhotoMode ? 3 : 1);
        AudienceExperiment.LoadStudySceneAsync(scene);
    }

    private static Texture2D[] LoadPhotoDeck()
    {
        return Directory.GetFiles(Root + "photo-deck", "page-*.png").OrderBy(path => path).Select(path =>
        {
            var texture = new Texture2D(2, 2);
            if (!texture.LoadImage(File.ReadAllBytes(path)))
                throw new InvalidDataException($"Could not load slide image {path}.");
            return texture;
        }).ToArray();
    }

    private static void StartTutorialPractice()
    {
        var tutorial = UnityEngine.Object.FindFirstObjectByType<TutorialManager>();
        if (!tutorial) return;
        var practice = (IEnumerator)Method<TutorialManager>("PracticeStudySpeech").Invoke(tutorial, null);
        practice.MoveNext();
        Method<TutorialManager>("StopSpeechInput").Invoke(tutorial, null);
        (practice as IDisposable)?.Dispose();
        var audience = (GameObject)Field<TutorialManager>("practiceAudience").GetValue(tutorial);
        var count = audience ? audience.GetComponentsInChildren<AudienceAnimationPlayer>().Length : 0;
        if (count != 6) throw new InvalidOperationException($"Expected six visible tutorial listeners; found {count}.");
        preload = (AsyncOperation)typeof(AudienceExperiment).GetField("tutorialPresentationLoad", StaticPrivate).GetValue(null);
        if (preload == null) throw new InvalidOperationException("First-round scene preload did not start.");
        Log($"TUTORIAL visible_listeners={count}; preload started");
        MoveTo(2);
    }

    private static void ContinueTutorialWhenPreloaded()
    {
        if (preload.progress < .89f && Now - phaseSince < 45) return;
        if (!preloadReported)
        {
            preloadReported = true;
            Log($"PRELOAD progress={preload.progress:F2} wait_seconds={Now - phaseSince:F3}");
        }
        if (!TryGetTrackedDisplay(out _)) return;
        var tutorial = UnityEngine.Object.FindFirstObjectByType<TutorialManager>();
        var step = Field<TutorialManager>("currentStep");
        step.SetValue(tutorial, Enum.Parse(step.FieldType, "Complete"));
        activationRequested = Now;
        MoveTo(3);
        Method<TutorialManager>("LoadPresentationScene").Invoke(tutorial, null);
    }

    private static void WaitForLinkAndStartRound()
    {
        controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
        flow = UnityEngine.Object.FindFirstObjectByType<PresentationFlowController>();
        if (!controller || !flow || controller.IsConfirmingSession || (!PhotoMode && !TryGetTrackedDisplay(out _))) return;
        var room = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
        if (!room || room.members.Count(member => member && member.gameObject.activeInHierarchy) != 10)
            throw new InvalidOperationException("The presentation does not have ten active listeners.");
        actors = room.members.Select(member => member.GetComponent<AudienceAnimationPlayer>()).ToArray();
        seats = room.members.Select(member =>
        {
            var setup = member.GetComponent<AudienceSeatedPose>();
            var seat = member.GetComponent<AudienceSeatAssignment>()?.Seat;
            var pelvis = member.GetComponentsInChildren<Transform>().FirstOrDefault(bone => bone.name == "pelvis");
            if (!setup || !seat || !pelvis) throw new InvalidOperationException("An actor is missing its seat or pelvis.");
            return (member.transform, pelvis, seat, setup);
        }).ToArray();
        Log($"FIRST_ROUND_READY seconds={Now - activationRequested:F3}; actors={seats.Length}; XR display Hz={refreshRate:F2}");
        firstButton = Now;
        MoveTo(5);
        controller.BeginPresentation();
    }

    private static void SampleRound()
    {
        if (flow.State == PresentationFlowState.Failed) throw new InvalidOperationException("Presentation startup failed.");
        if (flow.State != PresentationFlowState.Running) return;
        var elapsed = flow.Clock.ElapsedSeconds;
        if (firstButton > 0)
        {
            Log($"PRESENTATION_BUTTON_TO_TIMELINE seconds={Now - firstButton:F3}");
            firstButton = 0;
            UnityEngine.Object.FindFirstObjectByType<AudioSegmentCapture>()?.StopCapture();
            typeof(StudyRecorder).GetField("HasPresenterResumed", InstancePrivate).SetValue(study, new Func<int, bool>(_ => false));
            if (PhotoMode)
            {
                var manager = UnityEngine.Object.FindFirstObjectByType<PresentationManager>();
                for (int i = 0; i < 3; i++)
                    if (!manager.TryNextSlide()) throw new InvalidOperationException("Could not advance to the workflow slide.");
                Log($"PHOTO workflow index={flow.CurrentSlideIndex}, image_led={flow.CanStartImageLedPhoto}");
                if (!flow.CanStartImageLedPhoto) throw new InvalidOperationException("The server did not flag the workflow slide.");
            }
        }
        if (PhotoMode)
        {
            SamplePhotoRound(elapsed);
            return;
        }
        if (TryGetTrackedDisplay(out var display))
        {
            FrameTimes.Add(Time.unscaledDeltaTime * 1000);
            if (display.TryGetAppGPUTimeLastFrame(out var gpu) && gpu > 0) GpuTimes.Add(gpu * 1000);
            if (display.TryGetCompositorGPUTimeLastFrame(out var compositor) && compositor > 0) CompositorTimes.Add(compositor * 1000);
        }
        foreach (var entry in seats)
        {
            var offset = entry.Seat.transform.InverseTransformPoint(entry.Pelvis.position);
            var planar = new Vector2(offset.x, offset.z).magnitude;
            var vertical = Mathf.Abs(offset.y);
            var root = Vector3.Distance(entry.Actor.position, entry.Seat.transform.position - entry.Actor.TransformVector(entry.Pose.localHip));
            maxPlanar = Mathf.Max(maxPlanar, planar);
            maxVertical = Mathf.Max(maxVertical, vertical);
            maxRoot = Mathf.Max(maxRoot, root);
            poses++;
            if (planar > .30f || vertical > .24f || root > .16f) outliers++;
        }
        if (!approvalSent && elapsed >= 5)
        {
            approvalSent = true;
            PlayCue("Aud_W_03_", "CT_01.comprehension_nod", BackchannelVocalCue.KeyPointComprehension, "comprehension", 1, elapsed);
        }
        if (!confusionSent && elapsed >= 12)
        {
            confusionSent = true;
            PlayCue("Aud_W_05_", "CT_05.confused_glance", BackchannelVocalCue.Confusion, "confusion", 2, elapsed);
        }
        if (!risingSent && elapsed >= 18)
        {
            risingSent = true;
            PlayCue("Aud_W_02_", "CT_05.head_tilt_recheck", BackchannelVocalCue.Confusion, "rising", 3, elapsed);
        }
        if (!motionStressSent && elapsed >= 22)
        {
            motionStressSent = true;
            string[] motions = { "ACT_05.seatadjust", "RX_06.small_head_shake", "DX_06.look_around", "FX_08.brow_knit_focus" };
            var accepted = actors.Select((actor, index) => actor.PlayServerVariation(motions[index % motions.Length], 3.2f, .8f,
                "quest-probe-motion", vocalCue: BackchannelVocalCue.Silent)).Count(ok => ok);
            Log($"MOVEMENT_TEST accepted={accepted}/{actors.Length}");
        }
        if (elapsed >= 30)
        {
            Log($"POSES count={poses} outliers={outliers} max_planar_m={maxPlanar:F3} max_vertical_m={maxVertical:F3} max_root_m={maxRoot:F3}");
            LogTiming("APP", FrameTimes);
            LogTiming("APP_GPU", GpuTimes);
            LogTiming("COMPOSITOR_GPU", CompositorTimes);
            Log("REQUEST_APPLAUSE via confirmed round finish");
            MoveTo(6);
            Method<PresentationController>("FinishStudyRound").Invoke(controller, new object[] { "quest_diagnostic" });
        }
    }

    private static void SamplePhotoRound(double elapsed)
    {
        var count = typeof(AudienceAnimationPlayer).GetProperty("SlidePhotoCount", InstancePrivate);
        var captured = actors.FirstOrDefault(actor => (int)count.GetValue(actor) > 0);
        if (captured && !photoCapturedAt.HasValue)
        {
            photoCapturedAt = elapsed;
            Log($"PHOTO_CAPTURED slide={flow.CurrentSlideIndex + 1} actor={captured.name} elapsed={elapsed:F3} visible={flow.SlideVisibleSeconds:F3}");
        }
        if (photoCapturedAt is double capturedAt && elapsed - capturedAt >= 2)
        {
            int captureCount = actors.Sum(actor => (int)count.GetValue(actor));
            if (captureCount != 1)
                throw new InvalidOperationException($"Expected one workflow-slide capture, recorded {captureCount}.");
            AudienceExperiment.AbortStudy("photo_diagnostic_complete");
            Finish();
        }
        else if (elapsed > 18)
        {
            throw new TimeoutException("No wall-slide capture occurred within the workflow presentation.");
        }
    }

    private static void PlayCue(string actorPrefix, string motion, BackchannelVocalCue cue, string name, int step, double elapsed)
    {
        var request = "quest-probe-" + name;
        study.Record(new StudyEvent
        {
            event_type = "audio_evaluation", request_id = request, utterance_position = "utterance_boundary",
            time_sec = elapsed, speech_end_sec = elapsed, segment_end_sec = elapsed, step = step,
            capture_end_position = 0,
            speech_metrics = new StudySpeechMetrics { word_count = 5, duration_s = 4f },
            reason = "synthetic_quest_diagnostic"
        });
        var actor = actors.Single(a => a.name.StartsWith(actorPrefix, StringComparison.Ordinal));
        bool accepted = actor.PlayServerVariation(motion, 2.1f, .9f, request, vocalCue: cue);
        Log($"REQUEST_VOCAL {name} actor={actor.name} accepted={accepted} round_seconds={elapsed:F3}");
    }

    private static bool TryGetTrackedDisplay(out XRDisplaySubsystem display)
    {
        SubsystemManager.GetSubsystems(Displays);
        display = Displays.FirstOrDefault(candidate => candidate.running);
        if (display == null) return false;
        display.TryGetDisplayRefreshRate(out refreshRate);
        var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
        return head.isValid && head.TryGetFeatureValue(CommonUsages.isTracked, out var tracked) && tracked;
    }

    private static void LogTiming(string label, List<float> values)
    {
        if (values.Count == 0) { Log($"{label} no samples"); return; }
        var sorted = values.OrderBy(value => value).ToArray();
        var mean = sorted.Average();
        Log($"{label} samples={sorted.Length} mean_ms={mean:F2} p95_ms={sorted[(int)(.95 * (sorted.Length - 1))]:F2} " +
            $"max_ms={sorted[^1]:F2} over_13_89ms={sorted.Count(v => v > 13.89f)} fps={(1000 / mean):F1}");
    }

    private static void Finish()
    {
        Log("COMPLETE returned to study registration; review the per-cue audio output records.");
        AudienceExperiment.Clear();
        SessionState.SetBool(Active, false);
        SessionState.SetBool(PhotoModeKey, false);
        EditorApplication.ExitPlaymode();
    }

    private static FieldInfo Field<T>(string name) => typeof(T).GetField(name, InstancePrivate);
    private static MethodInfo Method<T>(string name) => typeof(T).GetMethod(name, InstancePrivate);
    private static double Now => EditorApplication.timeSinceStartup;
    private static void MoveTo(int value) { phase = value; phaseSince = Now; }
    private static void Log(string line) => File.AppendAllText(PhotoMode ? Root + "photo-unity.txt" : Report, $"{DateTime.UtcNow:O} {line}\n");
}
