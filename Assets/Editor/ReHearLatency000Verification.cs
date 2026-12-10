using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Rehear.Evc.Audio;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using Rehear.Evc.Update;
using UnityEditor;
using UnityEditor.SceneManagement;
using Unity.Profiling;
using Unity.Profiling.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

[InitializeOnLoad]
internal static class ReHearLatency000Verification
{
    const string Request = "Temp/ReHearSixFrameProbe.request";
    const string Status = "Temp/ReHearSixFrameProbe.txt";
    const string Key = "ReHearLatency000.Stage";
    const string CompareKey = "ReHearLatency000.CompareWithSix";
    const string LinkKey = "ReHearLatency000.RequireTrackedLink";
    const string OptimizeKey = "ReHearLatency000.CompareOptimizations";
    const string RenderKey = "ReHearLatency000.CompareRenderLoad";
    const string ControlKey = "ReHearLatency000.CheckOfflineControl";
    const string Launcher = "Assets/01_Scene/Scene_Study.unity";
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly List<float> frameTimes = new();
    static readonly List<float> sixActorFrameTimes = new();
    static int nextAudio, lastFrame;
    static bool sixActorProbe;
    static bool offlineControlChecked;
    static bool CompareWithSix => SessionState.GetBool(CompareKey, false);
    static bool RequireTrackedLink => SessionState.GetBool(LinkKey, false);
    static bool CompareOptimizations => SessionState.GetBool(OptimizeKey, false);
    static bool CompareRenderLoad => SessionState.GetBool(RenderKey, false);
    static bool CheckOfflineControl => SessionState.GetBool(ControlKey, false);
    static string previousUrl, logFolder;
    static double stageSince;
    static double trackedSince = -1;
    static bool waitingForTrackingReported;
    static readonly List<XRDisplaySubsystem> displays = new();
    static XRDisplaySubsystem trackedDisplay;
    static InputDevice trackedHead;
    static readonly List<float> xrGpuTimes = new();
    static readonly List<float> compositorGpuTimes = new();
    static readonly List<FrameMarker> frameMarkers = new();
    static int optimizationPhase;
    static Animator[] profiledAnimators;
    static AnimatorCullingMode[] previousCulling;
    static UniversalRenderPipelineAsset profiledPipeline;
    static bool previousDynamicBatching;
    static (int msaa, float scale)? previousRenderQuality;
    static int? previousMirrorMode;
    static EditorApplication.CallbackFunction[] pausedEditorCallbacks;
    static readonly string[] timedMarkers =
    {
        "Main Thread", "Render Thread", "PlayerLoop", "EditorLoop",
        "Gfx.WaitForPresentOnGfxThread", "Gfx.WaitForGfxCommandsFromMainThread",
        "WaitForTargetFPS", "XR.WaitForFrame", "XR.WaitForGPU",
        "RenderPipelineManager.DoRenderLoop_Internal", "Camera.Render",
        "Update.ScriptRunBehaviourUpdate", "PreLateUpdate.ScriptRunBehaviourLateUpdate",
        "PreLateUpdate.DirectorUpdateAnimationBegin", "PreLateUpdate.DirectorUpdateAnimationEnd",
        "WaitForJobGroupID", "Animator.Update", "GC.Collect", "Rehear.AudienceBody", "Rehear.AudienceGaze", "Rehear.StudyWrite",
        "EarlyUpdate.XRUpdate", "PostLateUpdate.XRPostLateUpdate", "PostLateUpdate.FinishFrameRendering",
        "PostLateUpdate.PresentAfterDraw", "FixedUpdate", "Update", "PreLateUpdate", "PostLateUpdate"
    };

    sealed class FrameMarker : IDisposable
    {
        public readonly string Name;
        public readonly List<float> Samples = new();
        private ProfilerRecorder recorder;

        public FrameMarker(ProfilerRecorderDescription description)
        {
            Name = description.Name;
            recorder = ProfilerRecorder.StartNew(description.Category, Name, 1);
        }

        public void Sample()
        {
            if (recorder.Valid && recorder.Count > 0)
                Samples.Add(recorder.LastValue * .000001f);
        }

        public void Dispose() => recorder.Dispose();
    }
    static int Stage
    {
        get => SessionState.GetInt(Key, 0);
        set
        {
            SessionState.SetInt(Key, value);
            stageSince = EditorApplication.timeSinceStartup;
        }
    }

    static ReHearLatency000Verification()
    {
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.EnteredPlayMode && Stage == 1)
                stageSince = EditorApplication.timeSinceStartup;
            if (state == PlayModeStateChange.EnteredEditMode && Stage > 0)
            {
                if (Stage != 6) Append("STOPPED before completion");
                ReleaseMarkers();
                Stage = 0;
            }
        };
    }

    static void Append(string text) => File.AppendAllText(Status, text + Environment.NewLine);

    static void Tick()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating || AssetDatabase.IsAssetImportWorkerProcess()) return;
        try
        {
            if (Stage == 0 && File.Exists(Request) && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                string mode = File.ReadAllText(Request).Trim();
                SessionState.SetBool(CompareKey, mode == "compare-six");
                SessionState.SetBool(LinkKey, mode is "link" or "link-opt" or "link-render");
                SessionState.SetBool(OptimizeKey, mode is "link-opt" or "pc-opt" or "link-render");
                SessionState.SetBool(RenderKey, mode == "link-render");
                SessionState.SetBool(ControlKey, mode == "offline-control");
                File.Delete(Request);
                if (Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                {
                    File.WriteAllText(Status, "BLOCKED: unsaved scenes.");
                    return;
                }
                File.WriteAllText(Status, "Starting controlled 000 with the real local Azure/Qwen server.");
                nextAudio = lastFrame = 0;
                sixActorProbe = false;
                offlineControlChecked = false;
                trackedSince = -1;
                waitingForTrackingReported = false;
                optimizationPhase = 0;
                trackedDisplay = null;
                trackedHead = default;
                profiledAnimators = null;
                profiledPipeline = null;
                ClearFrameSamples();
                sixActorFrameTimes.Clear();
                EditorSceneManager.OpenScene(Launcher, OpenSceneMode.Single);
                EditorSceneManager.playModeStartScene = null;
                var gameView = Resources.FindObjectsOfTypeAll<EditorWindow>()
                    .FirstOrDefault(window => window.GetType().Name == "GameView");
                if (gameView == null) throw new InvalidOperationException("Game View unavailable");
                gameView.maximized = true;
                Append("Game view maximized for the render comparison");
                Stage = 1;
                EditorApplication.isPlaying = true;
                return;
            }
            if (!EditorApplication.isPlaying || Stage == 0 || Stage == 6) return;
            var scene = SceneManager.GetActiveScene().name;
            if (Stage == 1 && scene == "Scene_Study")
            {
                var launcher = UnityEngine.Object.FindFirstObjectByType<StudyLauncher>();
                if (!launcher || EditorApplication.timeSinceStartup - stageSince < 1.5) return;
                previousUrl = EvcEnvironmentConfig.LocalRecordingBaseUrl;
                if (CompareWithSix) EvcEnvironmentConfig.LocalRecordingBaseUrl = "http://127.0.0.1:18093";
                typeof(StudyLauncher).GetField("participant", Private).SetValue(launcher, "000");
                typeof(StudyLauncher).GetField("consent", Private).SetValue(launcher, true);
                var speechLanguages = (UnityEngine.UIElements.DropdownField[])typeof(StudyLauncher)
                    .GetField("speechLanguages", Private).GetValue(launcher);
                foreach (var dropdown in speechLanguages) dropdown.index = 1;
                typeof(StudyLauncher).GetMethod("RefreshRegistration", Private).Invoke(launcher, null);
                Stage = 2;
                typeof(StudyLauncher).GetMethod("StartStudy", Private).Invoke(launcher, null);
            }
            else if (Stage == 2)
            {
                if (AudienceExperiment.Study == null)
                {
                    var launcher = UnityEngine.Object.FindFirstObjectByType<StudyLauncher>();
                    var error = launcher ? (string)typeof(StudyLauncher).GetField("error", Private).GetValue(launcher) : null;
                    if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException("000 did not start: " + error);
                    return;
                }
                logFolder = AudienceExperiment.Study.Folder;
                Append("Log: " + logFolder);
                if (AudienceExperiment.AwaitingTutorial || AudienceExperiment.Study.Condition != "A")
                    throw new InvalidOperationException("Expected the 000 launch to skip the tutorial and start in A.");
                Stage = 3;
            }
            else if (Stage == 3 && scene == "Scene_02_Presentation" && EditorApplication.timeSinceStartup - stageSince > 3)
            {
                var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
                if (!controller || controller.IsConfirmingSession) return;
                var gameView = Resources.FindObjectsOfTypeAll<EditorWindow>()
                    .FirstOrDefault(window => window.GetType().Name == "GameView");
                if (gameView != null)
                {
                    gameView.maximized = true;
                    Append("Game view during presentation maximized=" + gameView.maximized);
                }
                Stage = 4;
                controller.BeginPresentation();
            }
            else if (Stage == 4)
            {
                var flow = UnityEngine.Object.FindFirstObjectByType<PresentationFlowController>();
                if (!flow) return;
                if (flow.State == PresentationFlowState.Failed) throw new InvalidOperationException("A failed to start");
                if (flow.State != PresentationFlowState.Running) return;
                if (nextAudio == 0 && lastFrame == 0)
                {
                    UnityEngine.Object.FindFirstObjectByType<AudioSegmentCapture>()?.StopCapture();
                    Append("Condition A running on " + EvcEnvironmentConfig.LocalRecordingBaseUrl);
                }
                double elapsed = flow.Clock.ElapsedSeconds;
                if (RequireTrackedLink || CompareOptimizations)
                {
                    MeasureTrackedLink(flow, elapsed);
                    return;
                }
                if (CompareWithSix && elapsed >= 30 && !sixActorProbe)
                {
                    var seating = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
                    if (!seating || seating.members.Length != 10)
                        throw new InvalidOperationException("Expected ten actors before the render probe");
                    foreach (var agent in seating.members)
                        if (agent.AgentId is "audience_07" or "audience_08" or "audience_09" or "audience_10")
                            agent.gameObject.SetActive(false);
                    sixActorProbe = true;
                    Append("Render probe: four extra actors disabled at " + elapsed.ToString("F2"));
                }
                if (Time.frameCount != lastFrame)
                {
                    lastFrame = Time.frameCount;
                    if (elapsed >= 12 && elapsed < 29) frameTimes.Add(Time.unscaledDeltaTime * 1000f);
                    if (elapsed >= 34 && elapsed < 51) sixActorFrameTimes.Add(Time.unscaledDeltaTime * 1000f);
                }
                if (nextAudio == 0 && elapsed >= 8)
                {
                    SendReferenceAudio(flow, elapsed);
                }
                if (CheckOfflineControl && elapsed >= 21)
                {
                    Summarize("A, 10 actors", frameTimes);
                    Stage = 5;
                    FinishProbeRound();
                    return;
                }
                if (elapsed < (CompareWithSix ? 52 : 29)) return;
                Summarize("10 actors", frameTimes);
                Summarize("6 actors", sixActorFrameTimes);
                Finish("PASS 000 A frame timing verification complete.");
            }
            else if (Stage == 5 && AudienceExperiment.AwaitingSurvey && scene == "Scene_Study")
            {
                Stage = 7;
                AudienceExperiment.LoadStudySceneAsync(AudienceExperiment.EnterStudyRound());
            }
            else if (Stage == 7 && scene == "Scene_02_Presentation_Random")
            {
                var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
                if (!controller || controller.IsConfirmingSession) return;
                ClearFrameSamples();
                Stage = 8;
                controller.BeginPresentation();
            }
            else if (Stage == 8)
            {
                var flow = UnityEngine.Object.FindFirstObjectByType<PresentationFlowController>();
                if (!flow) return;
                if (flow.State == PresentationFlowState.Failed) throw new InvalidOperationException("B failed to start");
                if (flow.State != PresentationFlowState.Running) return;
                if (!offlineControlChecked)
                {
                    foreach (var field in new[] { "apiClient", "sessionService", "updateService", "questionService", "reportService" })
                        if (typeof(PresentationFlowController).GetField(field, Private).GetValue(flow) != null)
                            throw new InvalidOperationException("B initialized " + field);
                    offlineControlChecked = true;
                }
                if (Time.frameCount != lastFrame && flow.Clock.ElapsedSeconds >= 5)
                {
                    lastFrame = Time.frameCount;
                    frameTimes.Add(Time.unscaledDeltaTime * 1000f);
                }
                if (flow.Clock.ElapsedSeconds < 21) return;
                Summarize("B, 10 actors", frameTimes);
                Append("PASS B ran without API clients; finishing through the study flow.");
                Stage = 6;
                FinishProbeRound();
            }
            if (Stage != 6 && EditorApplication.timeSinceStartup - stageSince > (Stage == 4 ? 240 : 110))
                throw new TimeoutException("Timed out at stage " + Stage);
        }
        catch (Exception ex)
        {
            Append(ex.ToString());
            if (Stage > 0)
            {
                ReleaseMarkers();
                EvcEnvironmentConfig.LocalRecordingBaseUrl = previousUrl ?? "http://127.0.0.1:8093";
                Stage = 6;
                EditorApplication.isPlaying = false;
            }
        }
    }

    private static void MeasureTrackedLink(PresentationFlowController flow, double elapsed)
    {
        if (Time.frameCount == lastFrame) return;
        lastFrame = Time.frameCount;
        if (elapsed > (CompareOptimizations ? 150 : 100))
        {
            Finish("BLOCKED: no uninterrupted 72 Hz headset tracking window.");
            return;
        }

        if (trackedDisplay == null || !trackedDisplay.running)
        {
            SubsystemManager.GetSubsystems(displays);
            trackedDisplay = displays.FirstOrDefault(candidate => candidate.running);
        }
        if (!trackedHead.isValid) trackedHead = InputDevices.GetDeviceAtXRNode(XRNode.Head);
        float refresh = 0f;
        if (RequireTrackedLink && (trackedDisplay == null || !trackedDisplay.TryGetDisplayRefreshRate(out refresh) ||
            Mathf.Abs(refresh - 72f) > .5f || !trackedHead.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked))
        {
            if (!waitingForTrackingReported)
            {
                Append("Waiting for tracked 72 Hz headset");
                waitingForTrackingReported = true;
            }
            if (trackedSince >= 0d)
            {
                RestoreOptimizationSettings();
                optimizationPhase = 0;
                ClearFrameSamples();
            }
            trackedSince = -1;
            return;
        }

        if (trackedSince < 0)
        {
            var seating = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
            if (!seating || seating.members.Count(member => member && member.gameObject.activeInHierarchy) != 10)
                throw new InvalidOperationException("Expected all ten listeners to be active.");
            trackedSince = elapsed;
            Append(RequireTrackedLink ? $"Confirmed {refresh:F1} Hz and head tracking with 10 listeners at {elapsed:F2}s" :
                $"Editor comparison with 10 listeners at {elapsed:F2}s; headset tracking optional");
            Append($"Measured chair backrests: {seating.seats.Count(seat => seat && seat.HasBackrest)}/10");
            Append($"Eye rigs: {seating.members.Count(member => member.TryGetComponent<AudienceGazeController>(out var gaze) && gaze.HasEyeContactRig)}/10");
            if (trackedDisplay != null)
                Append($"XR passes={trackedDisplay.GetRenderPassCount()}, mode={XRSettings.stereoRenderingMode}, eye pixels={XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight}");
            if (CompareOptimizations && !RequireTrackedLink)
            {
                profiledAnimators = seating.members.SelectMany(member => member.GetComponentsInChildren<Animator>()).ToArray();
                previousCulling = profiledAnimators.Select(animator => animator.cullingMode).ToArray();
                profiledPipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (profiledPipeline) previousDynamicBatching = profiledPipeline.supportsDynamicBatching;
            }
            if (CompareRenderLoad)
            {
                profiledPipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                if (!profiledPipeline) throw new InvalidOperationException("URP asset unavailable for render comparison");
                previousDynamicBatching = profiledPipeline.supportsDynamicBatching;
                Append($"Baseline render quality: MSAA {profiledPipeline.msaaSampleCount}x, scale {profiledPipeline.renderScale:F2}");
            }
            if (frameMarkers.Count == 0)
            {
                var handles = new List<ProfilerRecorderHandle>();
                ProfilerRecorderHandle.GetAvailable(handles);
                foreach (var handle in handles)
                {
                    var description = ProfilerRecorderHandle.GetDescription(handle);
                    if (description.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds &&
                        (timedMarkers.Contains(description.Name) ||
                            description.Name.Contains("OpenXR", StringComparison.OrdinalIgnoreCase) ||
                            description.Name.Contains("xrWaitFrame", StringComparison.OrdinalIgnoreCase) ||
                            description.Name.StartsWith("XR.", StringComparison.Ordinal) ||
                            description.Name.Contains("MirrorView", StringComparison.OrdinalIgnoreCase) ||
                            description.Name.StartsWith("UniversalRenderPipeline.RenderSingleCameraInternal", StringComparison.Ordinal)) &&
                        !frameMarkers.Any(marker => marker.Name == description.Name))
                        frameMarkers.Add(new FrameMarker(description));
                }
            }
        }

        double trackedFor = elapsed - trackedSince;
        if (nextAudio == 0 && trackedFor >= 3 || nextAudio == 1 && trackedFor >= 11 || nextAudio == 2 && trackedFor >= 19)
            SendReferenceAudio(flow, elapsed);
        if (CompareOptimizations && trackedFor >= 13 + optimizationPhase * 11)
        {
            string label = CompareRenderLoad ? optimizationPhase switch
            {
                0 => "baseline",
                1 => "2x MSAA at original resolution",
                _ => "2x MSAA and 85% render scale"
            } : RequireTrackedLink ? optimizationPhase switch
            {
                0 => "baseline",
                1 => "editor request polling paused",
                2 => "desktop mirror disabled",
                _ => "baseline repeated"
            } : optimizationPhase switch
            {
                0 => "baseline",
                1 => "skip offscreen animator transform writes",
                _ => "disable CPU dynamic draw batching"
            };
            ReportFrameSamples(label);
            ClearFrameSamples();
            optimizationPhase++;
            RestoreOptimizationSettings();
            if (CompareRenderLoad)
            {
                if (optimizationPhase == 3) Finish("PASS 000 render-load comparison complete.");
                else
                {
                    previousRenderQuality = (profiledPipeline.msaaSampleCount, profiledPipeline.renderScale);
                    profiledPipeline.msaaSampleCount = 2;
                    if (optimizationPhase == 2) profiledPipeline.renderScale *= .85f;
                    Append($"Test render quality: MSAA {profiledPipeline.msaaSampleCount}x, scale {profiledPipeline.renderScale:F2}");
                }
            }
            else if (RequireTrackedLink)
            {
                if (optimizationPhase == 1) PauseEditorRequestPolling();
                if (optimizationPhase == 2)
                {
                    previousMirrorMode = XRSRPSettings.mirrorViewMode;
                    XRSRPSettings.mirrorViewMode = XRMirrorViewBlitMode.None;
                    Append($"Desktop mirror setting changed from {previousMirrorMode} to {XRSRPSettings.mirrorViewMode}");
                }
                if (optimizationPhase == 4) Finish("PASS 000 optimization comparison complete.");
            }
            else if (optimizationPhase == 1)
                foreach (var animator in profiledAnimators)
                    animator.cullingMode = AnimatorCullingMode.CullUpdateTransforms;
            else
            {
                if (optimizationPhase == 2 && profiledPipeline) profiledPipeline.supportsDynamicBatching = false;
                if (optimizationPhase == 3) Finish("PASS 000 optimization comparison complete.");
            }
            return;
        }

        if (trackedFor >= (optimizationPhase == 0 ? (CompareOptimizations ? 4 : 6) : 4 + optimizationPhase * 11))
        {
            frameTimes.Add(Time.unscaledDeltaTime * 1000f);
            foreach (var marker in frameMarkers) marker.Sample();
            if (trackedDisplay != null && trackedDisplay.TryGetAppGPUTimeLastFrame(out float appGpu) && appGpu > 0)
                xrGpuTimes.Add(appGpu * 1000f);
            if (trackedDisplay != null && trackedDisplay.TryGetCompositorGPUTimeLastFrame(out float compositorGpu) && compositorGpu > 0 && compositorGpu < .20f)
                compositorGpuTimes.Add(compositorGpu * 1000f);
        }

        if (CompareOptimizations || trackedFor < 27) return;
        ReportFrameSamples("10 actors, tracked 72 Hz");
        Finish("PASS 000 tracked headset frame timing verification complete.");
    }

    private static void ReportFrameSamples(string label)
    {
        Append("-- " + label + " --");
        Summarize("Frame interval", frameTimes);
        Summarize("XR app GPU", xrGpuTimes);
        Summarize("XR compositor GPU", compositorGpuTimes);
        foreach (var marker in frameMarkers) Summarize(marker.Name, marker.Samples);
    }

    private static void ClearFrameSamples()
    {
        frameTimes.Clear();
        xrGpuTimes.Clear();
        compositorGpuTimes.Clear();
        foreach (var marker in frameMarkers) marker.Samples.Clear();
    }

    private static void RestoreOptimizationSettings()
    {
        if (pausedEditorCallbacks != null)
        {
            foreach (var callback in pausedEditorCallbacks) EditorApplication.update += callback;
            pausedEditorCallbacks = null;
        }
        if (previousMirrorMode.HasValue)
        {
            XRSRPSettings.mirrorViewMode = previousMirrorMode.Value;
            previousMirrorMode = null;
        }
        if (previousRenderQuality is { } quality && profiledPipeline)
        {
            profiledPipeline.msaaSampleCount = quality.msaa;
            profiledPipeline.renderScale = quality.scale;
            previousRenderQuality = null;
        }
        if (profiledAnimators != null)
            for (int index = 0; index < profiledAnimators.Length; index++)
                if (profiledAnimators[index]) profiledAnimators[index].cullingMode = previousCulling[index];
        if (profiledPipeline) profiledPipeline.supportsDynamicBatching = previousDynamicBatching;
    }

    private static void PauseEditorRequestPolling()
    {
        var diagnostics = typeof(ReHearLatency000Verification);
        pausedEditorCallbacks = EditorApplication.update.GetInvocationList()
            .OfType<EditorApplication.CallbackFunction>()
            .Where(callback => callback.Method.DeclaringType?.Assembly == diagnostics.Assembly &&
                callback.Method.DeclaringType != diagnostics && callback.Method.IsStatic &&
                callback.Method.Name is "Poll" or "Tick" or "CheckRequest" or "Pending").ToArray();
        foreach (var callback in pausedEditorCallbacks) EditorApplication.update -= callback;
        Append($"Paused {pausedEditorCallbacks.Length} editor-side request callbacks");
    }

    private static void SendReferenceAudio(PresentationFlowController flow, double elapsed)
    {
        var update = (EvcUpdateService)typeof(PresentationFlowController).GetField("updateService", Private).GetValue(flow);
        var path = $"output/study-180-verification/study-180-speech-{nextAudio:00}.wav";
        _ = update.EnqueueAsync(new AudioSegmentPayload
        {
            Audio = new BinaryFileDto { bytes = File.ReadAllBytes(path), file_name = Path.GetFileName(path), mime_type = "audio/wav" },
            ClientTimeSeconds = elapsed, SlideIndex = 0, StudySlideIndex = 0,
            UtterancePosition = "during_speech", Language = "ko-KR"
        }, CancellationToken.None);
        nextAudio++;
        Append($"Sent reference segment {nextAudio} at {elapsed:F2}");
    }

    private static void FinishProbeRound()
    {
        var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
        typeof(PresentationController).GetMethod("FinishStudyRound", Private).Invoke(controller, new object[] { "ended_early" });
    }

    private static void ReleaseMarkers()
    {
        RestoreOptimizationSettings();
        foreach (var marker in frameMarkers) marker.Dispose();
        frameMarkers.Clear();
    }

    private static void Finish(string result)
    {
        ReleaseMarkers();
        AudienceExperiment.AbortStudy("timing_verification_complete");
        EvcEnvironmentConfig.LocalRecordingBaseUrl = previousUrl ?? "http://127.0.0.1:8093";
        Append(result);
        Stage = 6;
        EditorApplication.isPlaying = false;
    }

    static void Summarize(string name, List<float> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        if (ordered.Length > 0)
            Append($"{name} frame ms: n={ordered.Length}, p50={ordered[ordered.Length/2]:F2}, p95={ordered[(int)(ordered.Length*.95)]:F2}, p99={ordered[(int)(ordered.Length*.99)]:F2}, over 13.89ms={ordered.Count(v => v>13.89f)}, over 50ms={ordered.Count(v => v>50)}");
    }
}
