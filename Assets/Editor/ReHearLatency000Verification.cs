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
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
internal static class ReHearLatency000Verification
{
    const string Request = "Temp/ReHearSixFrameProbe.request";
    const string Status = "Temp/ReHearSixFrameProbe.txt";
    const string Key = "ReHearLatency000.Stage";
    const string Launcher = "Assets/01_Scene/Scene_Study.unity";
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static readonly List<float> frameTimes = new();
    static readonly List<float> sixActorFrameTimes = new();
    static int nextAudio, lastFrame;
    static bool sixActorProbe;
    static string previousUrl, logFolder;
    static double stageSince;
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
                File.Delete(Request);
                if (Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
                {
                    File.WriteAllText(Status, "BLOCKED: unsaved scenes.");
                    return;
                }
                File.WriteAllText(Status, "Starting controlled 000 with the real local Azure/Qwen server.");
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
                EvcEnvironmentConfig.LocalRecordingBaseUrl = "http://127.0.0.1:18093";
                typeof(StudyLauncher).GetField("participant", Private).SetValue(launcher, "000");
                typeof(StudyLauncher).GetField("consent", Private).SetValue(launcher, true);
                typeof(StudyLauncher).GetField("taskDurationSeconds", Private).SetValue(launcher, 50);
                typeof(StudyLauncher).GetField("mappingRuleVersion", Private).SetValue(launcher, "render-ten-versus-six-check");
                typeof(StudyLauncher).GetMethod("RefreshRegistration", Private).Invoke(launcher, null);
                typeof(StudyLauncher).GetMethod("StartStudy", Private).Invoke(launcher, null);
                logFolder = AudienceExperiment.Study?.Folder ?? throw new InvalidOperationException(
                    "000 did not start: " + typeof(StudyLauncher).GetField("error", Private).GetValue(launcher));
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
                    .First(window => window.GetType().Name == "GameView");
                gameView.maximized = true;
                Append("Game view during presentation maximized=" + gameView.maximized);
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
                if (elapsed >= 30 && !sixActorProbe)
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
                if (elapsed < 55) return;
                var end = UnityEngine.Object.FindFirstObjectByType<PresentationController>().endPresentationButton;
                if (!end || !end.interactable) throw new InvalidOperationException("Finish button unavailable");
                Stage = 5;
                end.onClick.Invoke();
                Append($"Finish button at {elapsed:F2}");
            }
            else if (Stage == 5 && scene == "Scene_Study")
            {
                if (!File.Exists(Path.Combine(logFolder, "control-trace.json"))) throw new IOException("A did not save its trace");
                Summarize("10 actors", frameTimes);
                Summarize("6 actors", sixActorFrameTimes);
                AudienceExperiment.AbortStudy("timing_verification_complete");
                EvcEnvironmentConfig.LocalRecordingBaseUrl = previousUrl ?? "http://127.0.0.1:8093";
                Append("PASS 000 A complete. Test audio replay and real network; isolated calibration trace.");
                Stage = 6;
                EditorApplication.isPlaying = false;
            }
            if (Stage >= 1 && Stage <= 5 && EditorApplication.timeSinceStartup - stageSince > (Stage == 4 ? 240 : 110))
                throw new TimeoutException("Timed out at stage " + Stage);
        }
        catch (Exception ex)
        {
            Append(ex.ToString());
            if (Stage > 0)
            {
                EvcEnvironmentConfig.LocalRecordingBaseUrl = previousUrl ?? "http://127.0.0.1:8093";
                Stage = 6;
                EditorApplication.isPlaying = false;
            }
        }
    }

    static void Summarize(string name, List<float> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        if (ordered.Length > 0)
            Append($"{name} frame ms: n={ordered.Length}, p50={ordered[ordered.Length/2]:F2}, p95={ordered[(int)(ordered.Length*.95)]:F2}, p99={ordered[(int)(ordered.Length*.99)]:F2}, frames over 50ms={ordered.Count(v => v>50)}");
    }
}
