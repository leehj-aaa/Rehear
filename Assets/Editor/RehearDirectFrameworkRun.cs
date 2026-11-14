using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Rehear.Evc.Presentation;
using Rehear.Evc.Config;
using Rehear.Evc.Audio;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
internal static class RehearDirectFrameworkRun
{
    const string Request = "Temp/RehearDirectFramework.request";
    const string Report = "Temp/RehearDirectFramework.txt";
    const string Armed = "RehearDirectFramework.Armed";
    const string PreviousStart = "RehearDirectFramework.PreviousStart";
    const string StartedAt = "RehearDirectFramework.StartedAt";
    const string BootstrapPath = "Assets/Editor/RehearDirectFrameworkBootstrap.unity";
    const string Framework = "Scene_02_Presentation";
    static UnityEngine.ThreadPriority? previousLoadingPriority;

    static RehearDirectFrameworkRun()
    {
        EditorApplication.update += Poll;
        EditorApplication.playModeStateChanged += PlayModeChanged;
    }

    [MenuItem("Rehear/Tests/Run Framework 000")]
    static void RunFrameworkTest()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return;
        File.WriteAllText(Request, "run");
    }

    static void Poll()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(Request)) return;
        File.Delete(Request);
        if (Enumerable.Range(0, SceneManager.sceneCount).Any(i => SceneManager.GetSceneAt(i).isDirty))
        {
            File.WriteAllText(Report, "BLOCKED: unsaved scene changes.");
            return;
        }
        SessionState.SetFloat(StartedAt, (float)EditorApplication.timeSinceStartup);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        EditorSceneManager.SaveScene(scene, BootstrapPath);
        EditorSceneManager.CloseScene(scene, true);
        var previous = EditorSceneManager.playModeStartScene;
        SessionState.SetString(PreviousStart, previous ? AssetDatabase.GetAssetPath(previous) : "");
        EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(BootstrapPath);
        SessionState.SetBool(Armed, true);
        File.WriteAllText(Report, "Starting Editor Play mode.");
        EditorApplication.isPlaying = true;
    }

    static void PlayModeChanged(PlayModeStateChange state)
    {
        if (!SessionState.GetBool(Armed, false)) return;
        if (state == PlayModeStateChange.EnteredPlayMode) EditorApplication.delayCall += LoadFramework;
        if (state != PlayModeStateChange.EnteredEditMode) return;
        RestoreLoadingPriority();
        SessionState.EraseBool(Armed);
        EditorApplication.delayCall += () =>
        {
            var previous = SessionState.GetString(PreviousStart, "");
            EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(previous) ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(previous);
            SessionState.EraseString(PreviousStart);
            EvcEnvironmentConfig.LocalRecordingBaseUrl = "http://127.0.0.1:8093";
            if (EvcEnvironmentConfig.UseLocalRecordingServer)
                AzureSpeechConfig.EditorLoopbackBaseUrl = EvcEnvironmentConfig.LocalRecordingBaseUrl + "/odi/xreal_rehear/evc";
            AssetDatabase.DeleteAsset(BootstrapPath);
        };
    }

    static void LoadFramework()
    {
        try
        {
            if (!EvcEnvironmentConfig.UseLocalRecordingServer)
                throw new InvalidOperationException("The Editor local AI server is not selected.");
            AzureSpeechConfig.EditorLoopbackBaseUrl = EvcEnvironmentConfig.LocalRecordingBaseUrl + "/odi/xreal_rehear/evc";
            var deck = Resources.LoadAll<Texture2D>("Study/TestDeck").OrderBy(slide => slide.name, StringComparer.Ordinal).ToArray();
            if (deck.Length == 0) throw new InvalidOperationException("Missing 000 test deck.");
            var scene = AudienceExperiment.BeginStudy(StudyRecorder.TestParticipantId, new StudyEvent
            {
                task_duration_sec = 180, framework_version = "pilot", mapping_rule_version = "pilot-playback-v3",
                animation_set_version = "pilot", location = "editor", device_model = "editor", recording_consent = true
            }, null, deck, deck, "test_recommendation_1", "test_recommendation_2");
            var study = AudienceExperiment.Study;
            if (study.WriteError != null) throw new InvalidOperationException(study.WriteError);
            if (scene != Framework || study.Condition != "A") throw new InvalidOperationException("Expected framework condition A.");
            var click = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/08_Audio/UI_Click.mp3");
            typeof(GlobalButtonSound).GetMethod("EnsureInitialized", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { click });
            File.WriteAllText(Report, "Loading framework presentation.");
            SceneManager.sceneLoaded += OnSceneLoaded;
            previousLoadingPriority = Application.backgroundLoadingPriority;
            Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.High;
            SceneManager.LoadSceneAsync(scene).completed += _ => RestoreLoadingPriority();
        }
        catch (Exception error)
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            RestoreLoadingPriority();
            File.WriteAllText(Report, error.ToString());
            Debug.LogException(error);
        }
    }

    static void RestoreLoadingPriority()
    {
        if (!previousLoadingPriority.HasValue) return;
        Application.backgroundLoadingPriority = previousLoadingPriority.Value;
        previousLoadingPriority = null;
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name != Framework) return;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        var seating = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
        EditorApplication.ExecuteMenuItem("Window/General/Game");
        EditorApplication.delayCall += () =>
        {
            bool skippedColorPass = SkipUnsupportedEditorColorPass();
            var actor = seating.members.FirstOrDefault(member => member.name == "Aud_M_05_MG2_Business");
            var gaze = actor ? actor.GetComponent<AudienceGazeController>() : null;
            var forward = gaze ? typeof(AudienceGazeController).GetField("gazeForwardReference",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(gaze) as Transform : null;
            bool calibrated = forward && Vector3.Angle(forward.localRotation * Vector3.forward, Vector3.down) < .1f;
            var layout = UnityEngine.Object.FindFirstObjectByType<ConferenceSeatLayout>();
            var bindings = UnityEngine.Object.FindFirstObjectByType<PresentationAudienceBindings>();
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var original = (Vector3[])typeof(ConferenceSeatLayout).GetField("originalChairs", fields).GetValue(layout);
            var across = Vector3.Cross(Vector3.up, layout.Table.right).normalized;
            if (Vector3.Dot(across, bindings.presenterTarget.right) < 0f) across = -across;
            var spread = ConferenceSeatLayout.SideOrder(10, false).Select(index =>
            {
                int originalIndex = index < ConferenceSeatLayout.MinimumSeats ? index : 5;
                return Mathf.RoundToInt(Vector3.Dot(layout.Chairs[index].position - original[originalIndex], across) * 100f);
            });
            double loadSeconds = EditorApplication.timeSinceStartup - SessionState.GetFloat(StartedAt, 0);
            var uiCamera = Camera.main.GetComponent<TutorialBlurCameraSync>()?.uiCamera;
            bool preservesDepth = uiCamera && !UnityEngine.Rendering.Universal.CameraExtensions.GetUniversalAdditionalCameraData(uiCamera).clearDepth;
            File.WriteAllText(Report, $"READY {scene.name}; 000; condition={AudienceExperiment.Study.Condition}; slides={AudienceExperiment.StudySlides.Length}; audience={seating?.members.Length}; rightChairSpreadCm={string.Join("/", spread)}; MG2HeadBasis={calibrated}; skippedColorPass={skippedColorPass}; server={EvcEnvironmentConfig.LocalRecordingBaseUrl}; preservesUIDepth={preservesDepth}; loadSeconds={loadSeconds:F1}");
        };
    }

    static bool SkipUnsupportedEditorColorPass()
    {
        var settings = UnityEngine.Rendering.GraphicsSettings
            .GetRenderPipelineSettings<UnityEngine.Rendering.Universal.RenderGraphSettings>();
        if (settings == null || !settings.enableRenderCompatibilityMode) return false;

        const string passName = "Unity.XR.CompositionLayers.Emulation.EmulationColorScaleBiasPass";
        var pass = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType(passName))
            .FirstOrDefault(type => type != null);
        var execute = pass?.GetMethod("Execute", BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public);
        if (execute == null || execute.GetBaseDefinition().DeclaringType != pass) return false;
        var unregister = pass.GetMethod("UnregisterScriptableRendererPass", BindingFlags.Static | BindingFlags.NonPublic);
        if (unregister == null) return false;
        // The active compatibility loop cannot execute this Render Graph pass.
        unregister.Invoke(null, null);
        return true;
    }
}
