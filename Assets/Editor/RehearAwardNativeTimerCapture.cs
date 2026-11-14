using System;
using System.IO;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Rehear.Evc.Data;
using Rehear.Evc.Contracts;
using UnityEngine.SceneManagement;
using Rehear.Evc.Presentation;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR;

[InitializeOnLoad]
internal static class RehearAwardNativeTimerCapture
{
    const string Work = "D:/2026_PSA/PSARef/tmp/rehear-video-20261105/";
    const string Request = Work + "unity-native-timer.request";
    const string Active = "RehearAwardNativeTimerCapture.Active";
    const string PreviousScene = "RehearAwardNativeTimerCapture.PreviousScene";
    static double nextPoll;
    static int remaining;
    static int frame;
    static int previousFrame;
    static string folder;
    static Transform eyeOffset;
    static Quaternion originalRotation;
    static Vector3 originalPosition;
    static Vector3 originalEyePosition;
    static Vector3 lastEyePosition;
    static Quaternion lastEyeRotation;
    static RectTransform wallScreen;
    static Vector3 eyeRight;
    static AudienceAnimationPlayer questioner;
    static AudienceAnimationPlayer[] seated;
    static bool choreograph;
    static EditorWindow captureView;
    static double beginAt;
    static object sizeGroup;
    static int selectedBefore;
    static int customSize = -1;
    static double feedbackAt;
    static bool holdFeedbackView;
    static GameObject[] hiddenAudience;
    static bool questionGesture;
    static bool questionCue;
    static int questionRaisedFrame;
    static int questionAudioFrame;
    static int timerFrame;
    static PresentationController presenter;
    static FieldInfo timerFinishedField;
    static QuestionAnswerManager qa;
    static AudienceQuestionSpeaker questionSpeaker;
    static MethodInfo applyVisemes;
    static float[][] questionVisemes;
    static readonly float[] silentVisemes = new float[15];
    static RehearAwardNativeTimerCapture()
    {
        Lightmapping.bakeCompleted += () =>
        {
            if (!SessionState.GetBool("Rehear.FilmBake", false)) return;
            SessionState.SetBool("Rehear.FilmBake", false);
            EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
            AuditLighting();
            Status("Native baked lighting rebuilt and saved.");
        };
        EditorApplication.update += Poll;
        EditorApplication.playModeStateChanged += state =>
        {
            if (state != PlayModeStateChange.EnteredEditMode || !SessionState.GetBool(Active, false)) return;
            RestoreGameView();
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(PreviousScene, ""));
            SessionState.SetBool(Active, false);
            Status("Returned to the staged edit scene.");
        };
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Seed()
    {
        if (!SessionState.GetBool(Active, false)) return;
        var details = new SessionData
        {
            status = "ready",
            page_1 = new Page1 { presentation_title = "Do Recommendation Algorithms Broaden Our Choices?",
                presentation_purpose = "Research & Sharing", environment_type = "세미나실", duration_minutes = 10,
                qa_count = 1, used_language = "en", ui_language = "en" },
            page_2 = new Page2 { presentation_script_content = File.ReadAllText(Work + "recommendation-script.txt") },
            page_3 = new Page3 { audience_scale = 6, audience_type = "Student Audience",
                audience_expertise = "중간", audience_interest = "중간" }
        };
        RuntimeSessionData.Load("1234", details);
        var presentation = new PresentationDataDto
        {
            pin = "1234", presentation_title = details.page_1.presentation_title,
            page_1 = new PresentationPage1Dto { duration_minutes = 10, environment_type = "세미나실", qa_count = 1 },
            page_2 = new PresentationPage2Dto { presentation_script_content = details.page_2.presentation_script_content,
                slide_image = new SlideImageDto() },
            page_3 = new PresentationPage3Dto { audience_scale = 6, audience_expertise = "중간", audience_interest = "중간" },
            is_demo_fallback = true
        };
        PresentationSessionContext.Current.BeginPresentation(presentation);
    }

    static void Poll()
    {
        if (beginAt > 0 && EditorApplication.timeSinceStartup >= beginAt)
        {
            beginAt = 0;
            try { StartRehearsal(); }
            catch (Exception error) { Status(error.ToString()); }
        }
        if (feedbackAt > 0 && EditorApplication.timeSinceStartup >= feedbackAt &&
            SceneManager.GetActiveScene().name == "Scene_03_Feedback" && Camera.main)
        {
            feedbackAt = 0;
            ConfigureFeedback();
            BeginCapture("unity-native-timer-summary", 150, false);
        }
        if (remaining > 0 && EditorApplication.isPlaying && Time.frameCount != previousFrame)
        {
            previousFrame = Time.frameCount;
            if (holdFeedbackView && Camera.main && Camera.main.transform.parent)
            {
                var eye = Camera.main.transform;
                eye.parent.rotation = lastEyeRotation * Quaternion.Inverse(eye.localRotation);
                eye.parent.position += lastEyePosition - eye.position;
            }
            if (choreograph) PlayApplication(frame);
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, $"frame-{frame++:D4}.png"));
            if (--remaining == 0)
            {
                Time.captureFramerate = 0;
                if (eyeOffset) eyeOffset.rotation = originalRotation;
                Status($"Captured {frame} Game View frames. {Tracking()}");
            }
        }

        if (EditorApplication.timeSinceStartup < nextPoll) return;
        nextPoll = EditorApplication.timeSinceStartup + .25;
        if (!File.Exists(Request)) return;
        string command = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        try
        {
            if (command == "play" && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorApplication.ExecuteMenuItem("Meta/Meta XR Simulator/Activate");
                SessionState.SetString(PreviousScene, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                SessionState.SetBool(Active, true);
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>("Assets/01_Scene/Scene_02_Presentation.unity");
                Status("Entering the actual presentation scene.");
                EditorApplication.EnterPlaymode();
            }
            else if (command == "tracking") Status(Tracking());
            else if (command == "feedback-adjust" && EditorApplication.isPlaying)
            {
                lastEyePosition = Camera.main.transform.position;
                lastEyeRotation = Camera.main.transform.rotation;
                ConfigureFeedback();
                BeginCapture("unity-native-timer-summary", 150, false);
            }
            else if (command == "baked") ApplyBakedLighting();
            else if (command == "audit") AuditLighting();
            else if (command == "audit-source" && !EditorApplication.isPlaying)
            {
                EditorSceneManager.OpenScene("Assets/01_Scene/Scene_02_Presentation.unity");
                ApplyBakedLighting();
            }
            else if (command == "bake-source" && !EditorApplication.isPlaying)
            {
                foreach (var light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (light.type == LightType.Directional || light.lightmapBakeType != LightmapBakeType.Baked) light.enabled = false;
                EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
                SessionState.SetBool("Rehear.FilmBake", true);
                if (!Lightmapping.BakeAsync()) throw new InvalidOperationException("Lighting bake could not start.");
                Status("Baking the native scene, directional lighting disabled.");
            }
            else if (command == "hands" && EditorApplication.isPlaying) HideLeftController();
            else if (command == "rehearse" && EditorApplication.isPlaying)
            {
                SetGameView();
                beginAt = EditorApplication.timeSinceStartup + 1.25;
            }
            else if (command == "feedback" && EditorApplication.isPlaying)
            {
                if (lastEyePosition == Vector3.zero && Camera.main)
                {
                    lastEyePosition = Camera.main.transform.position;
                    lastEyeRotation = Camera.main.transform.rotation * Quaternion.Euler(11f, -1.8f, 0f);
                }
                RuntimeReportData.Set(new ReportFeedback
                {
                    score = new ReportScore { overall_score = 82 },
                    score_card = new ReportScoreCard
                    {
                        scores = new ReportScoreCardValues { engagement = 80, clarity = 55, credibility = 75 }
                    }
                });
                SceneManager.LoadSceneAsync("Scene_03_Feedback");
                feedbackAt = EditorApplication.timeSinceStartup + 2;
            }
            else if (command == "confirm" && EditorApplication.isPlaying)
                UnityEngine.Object.FindFirstObjectByType<PresentationSessionReady>()?.Confirm();
            else if (command == "stop" && EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
            else if (command.StartsWith("record ") && EditorApplication.isPlaying)
            {
                folder = Work + command.Substring(7);
                Directory.CreateDirectory(folder);
                Time.captureFramerate = 30;
                remaining = 150;
                choreograph = false;
                frame = 0;
                previousFrame = -1;
                Status("Recording. " + Tracking());
            }
        }
        catch (Exception error) { Status(error.ToString()); }
    }

    static void HideLeftController()
    {
        var leftDevices = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(node => node.name == "Left Controller" || node.name == "Left Controller Visual");
        foreach (var device in leftDevices)
            foreach (var renderer in device.GetComponentsInChildren<Renderer>(true)) renderer.forceRenderingOff = true;
    }

    static void ConfigureFeedback()
    {
        ApplyBakedLighting();
        RehearUiLocalization.SetLanguage("en");
        var view = Camera.main.transform;
        if (lastEyePosition != Vector3.zero && view.parent)
        {
            view.parent.rotation = lastEyeRotation * Quaternion.Inverse(view.localRotation);
            view.parent.position += lastEyePosition - view.position;
        }
        holdFeedbackView = true;
        var manager = UnityEngine.Object.FindFirstObjectByType<Scene03Manager>();
        var score = (TMPro.TMP_Text)typeof(Scene03Manager).GetField("scoreText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager);
        var canvas = score.transform;
        while (canvas.parent && canvas.name != "Canvas") canvas = canvas.parent;
        canvas.gameObject.SetActive(true);
        manager.BackToResults();
        foreach (var other in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (other.transform != canvas && !other.transform.IsChildOf(canvas)) other.gameObject.SetActive(false);
        foreach (var source in UnityEngine.Object.FindObjectsByType<LeTai.Asset.TranslucentImage.TranslucentImageSource>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            source.enabled = true;
            source.SkipCulling = true;
            source.MaxUpdateRate = float.PositiveInfinity;
        }
        canvas.SetPositionAndRotation(view.position + view.forward * 1.65f - view.up * .05f - view.right * .18f,
            Quaternion.LookRotation(view.forward, Vector3.up));
        var resultPanel = score.transform.parent as RectTransform;
        if (resultPanel)
        {
            Canvas.ForceUpdateCanvases();
            var center = resultPanel.TransformPoint(resultPanel.rect.center);
            var viewport = Camera.main.WorldToViewportPoint(center);
            canvas.position += Camera.main.ViewportToWorldPoint(new Vector3(.40f, .53f, viewport.z)) - center;
        }
        foreach (var text in UnityEngine.Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsSortMode.None))
        {
            text.text = RehearUiLocalization.TranslateToEnglish(text.text);
            text.enableAutoSizing = true;
            text.fontSizeMin = text.fontSize * .65f;
        }
        XRPointerVisibility.SetVisible(false);
        HideLeftController();
    }

    static void StartRehearsal()
    {
        ApplyBakedLighting();
        if (!XRSettings.isDeviceActive || !Camera.main)
            throw new InvalidOperationException("The active simulator camera is required.");
        hiddenAudience = UnityEngine.Object.FindObjectsByType<AudienceAnimationPlayer>(FindObjectsSortMode.None)
            .Select(actor => actor.gameObject).ToArray();
        foreach (var actor in hiddenAudience) actor.SetActive(false);
        HideLeftController();
        BeginCapture("unity-native-final-timer", 800, true);
    }

    static void AuditLighting()
    {
        var maps = LightmapSettings.lightmaps;
        var renderers = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsSortMode.None);
        var report = $"Scene={SceneManager.GetActiveScene().path}\nPlay={EditorApplication.isPlaying}\n" +
            $"Lightmaps={maps.Length}; probes={LightmapSettings.lightProbes?.count}\n" +
            $"Mapped renderers={renderers.Count(r => r.lightmapIndex >= 0 && r.lightmapIndex < maps.Length)}\n";
        foreach (var map in maps) report += $"Map={AssetDatabase.GetAssetPath(map.lightmapColor)}\n";
        foreach (var light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            report += $"Light={light.name}; type={light.type}; bake={light.lightmapBakeType}; enabled={light.enabled}; active={light.gameObject.activeInHierarchy}; intensity={light.intensity}\n";
        foreach (var volume in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(FindObjectsSortMode.None))
            report += $"Volume={volume.name}; enabled={volume.enabled}; weight={volume.weight}; profile={AssetDatabase.GetAssetPath(volume.sharedProfile)}\n";
        foreach (var seating in UnityEngine.Object.FindObjectsByType<AudienceSeating>(FindObjectsSortMode.None))
        {
            foreach (Transform child in seating.transform)
                if (seating.laptopPrefabs.Any(p => p && p.name == child.name))
                    report += $"Laptop={child.name}; active={child.gameObject.activeInHierarchy}; managed={seating.SpawnedLaptops.Contains(child.gameObject)}; position={child.position}\n";
            if (EditorApplication.isPlaying && seating.transform.Cast<Transform>().Any(child =>
                child.gameObject.activeInHierarchy && seating.laptopPrefabs.Any(p => p && p.name == child.name)
                && !seating.SpawnedLaptops.Contains(child.gameObject)))
                throw new InvalidOperationException("Unmanaged duplicate laptop is still visible.");
        }
        File.WriteAllText(Work + "native-lighting-audit.txt", report);
    }

    static void ApplyBakedLighting()
    {
        foreach (var light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (light.type == LightType.Directional || light.lightmapBakeType != LightmapBakeType.Baked)
                light.enabled = false;
        AuditLighting();
        if (LightmapSettings.lightmaps.Length == 0)
            throw new InvalidOperationException("Baked lightmaps are missing. Capture stopped.");
    }

    static void BeginCapture(string name, int frames, bool presentation)
    {
        folder = Work + name;
        Directory.CreateDirectory(folder);
        Time.captureFramerate = 30;
        remaining = frames;
        frame = 0;
        previousFrame = -1;
        choreograph = presentation;
        Status($"Recording {name}. {Tracking()}");
    }

    static void PlayApplication(int index)
    {
        if (index == 60)
        {
            UnityEngine.Object.FindFirstObjectByType<PresentationSessionReady>()?.Confirm();
            foreach (var actor in hiddenAudience) actor.SetActive(true);
        }
        if (index == 132) PreparePresentation();
        if (index >= 60 && index < 132)
        {
            var intro = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
            if (intro && intro.timerText)
            {
                intro.timerText.text = "Ready to present";
                intro.timerText.textWrappingMode = TMPro.TextWrappingModes.Normal;
            }
        }
        if (index >= 132) Rehearse(index - 132);
    }

    static void PreparePresentation()
    {
        var view = Camera.main;
        if (!XRSettings.isDeviceActive || !view || !view.transform.parent)
            throw new InvalidOperationException("A running HMD camera is required.");
        var ready = UnityEngine.Object.FindFirstObjectByType<PresentationSessionReady>();
        if (ready && ready.IsOpen) ready.Confirm();
        var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
        var flow = typeof(PresentationController).GetField("flowController", BindingFlags.Instance | BindingFlags.NonPublic);
        // Exercise the product's built-in local-only presentation path without submitting a recording session.
        flow.SetValue(controller, null);
        controller.BeginPresentation();
        presenter = controller;
        var controllerFlags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(PresentationController).GetField("timeRemaining", controllerFlags).SetValue(presenter, 13.53f);
        typeof(PresentationController).GetField("warningStartSeconds", controllerFlags).SetValue(presenter, 0f);
        qa = UnityEngine.Object.FindFirstObjectByType<QuestionAnswerManager>();
        typeof(PresentationController).GetField("warningAnnounced", controllerFlags).SetValue(presenter, true);
        timerFinishedField = typeof(PresentationController).GetField("isTimerFinished", controllerFlags);
        XRPointerVisibility.SetVisible(false);
        HideLeftController();
        eyeOffset = view.transform.parent;
        originalRotation = eyeOffset.rotation;
        originalPosition = eyeOffset.position;
        originalEyePosition = view.transform.position;
        var slides = UnityEngine.Object.FindFirstObjectByType<PresentationManager>();
        wallScreen = slides && slides.slideScreen ? slides.slideScreen.rectTransform : null;
        if (wallScreen && wallScreen.parent && wallScreen.parent.name == "Slide")
        {
            // Resize the complete mounted display, keeping image and frame together.
            // Shrinking only the RawImage left a small slide inside a huge white screen.
            var center = wallScreen.TransformPoint(wallScreen.rect.center);
            var display = wallScreen.parent;
            // The baked display is statically batched; give its original mesh a
            // movable renderer so the frame and native slide resize together.
            var bakedFrame = display.GetComponent<MeshRenderer>();
            var displayPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/03_Prefabs/SharedRoom/Slide.prefab");
            if (bakedFrame && displayPrefab)
            {
                var frameObject = new GameObject("Native display frame");
                frameObject.transform.SetParent(display, false);
                frameObject.AddComponent<MeshFilter>().sharedMesh = displayPrefab.GetComponent<MeshFilter>().sharedMesh;
                var renderer = frameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = bakedFrame.sharedMaterials;
                renderer.lightmapIndex = bakedFrame.lightmapIndex;
                renderer.lightmapScaleOffset = bakedFrame.lightmapScaleOffset;
                bakedFrame.enabled = false;
            }
            display.localScale *= .5f;
            display.position += center - wallScreen.TransformPoint(wallScreen.rect.center);
        }
        eyeRight = view.transform.right;
        seated = UnityEngine.Object.FindObjectsByType<AudienceAnimationPlayer>(FindObjectsSortMode.None)
            .OrderBy(actor => view.WorldToViewportPoint(actor.transform.position).x).ToArray();
        questioner = seated.Where(actor => actor.name.Contains("Aud_W"))
            .OrderBy(actor => Vector3.Distance(actor.transform.position, view.transform.position)).FirstOrDefault();
        if (!questioner && seated.Length > 0) questioner = seated[seated.Length - 1];
        if (!questioner) throw new InvalidOperationException("No audience questioner is present.");
        questionSpeaker = questioner.GetComponent<AudienceQuestionSpeaker>();
        if (!questionSpeaker) questionSpeaker = questioner.gameObject.AddComponent<AudienceQuestionSpeaker>();
        var speakerFlags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(AudienceQuestionSpeaker).GetMethod("Initialize", speakerFlags).Invoke(questionSpeaker, null);
        applyVisemes = typeof(AudienceQuestionSpeaker).GetMethod("ApplyVisemes", speakerFlags);
        var mouth = (System.Collections.ICollection)typeof(AudienceQuestionSpeaker).GetField("shapes", speakerFlags).GetValue(questionSpeaker);
        if (mouth.Count == 0) throw new InvalidOperationException("The questioner's mouth blendshapes are missing.");
        questionVisemes = File.ReadLines(Work + "question-visemes.csv").Select(line =>
            line.Split(',').Select(value => float.Parse(value, CultureInfo.InvariantCulture)).ToArray()).ToArray();
        File.WriteAllText(Work + "final-native-question-mouth.txt", $"{questioner.name}: {mouth.Count} shapes; {questionVisemes.Length} frames");
        questionGesture = questionCue = false;
        questionRaisedFrame = questionAudioFrame = timerFrame = -1;
    }

    static EditorWindow FindGameView()
    {
        var type = typeof(Editor).Assembly.GetType("UnityEditor.GameView");
        return Resources.FindObjectsOfTypeAll<EditorWindow>().FirstOrDefault(window => window.GetType() == type);
    }

    static void SetGameView()
    {
        captureView = FindGameView();
        if (!captureView) return;
        SessionState.SetBool("RehearVideoMaximizedBefore", captureView.maximized);
        SessionState.SetBool("RehearVideoUsedGameView", true);
        captureView.maximized = true;
        SelectCaptureSize();
        captureView.Repaint();
    }

    static void RestoreGameView()
    {
        if (!SessionState.GetBool("RehearVideoUsedGameView", false)) return;
        var gameView = FindGameView();
        if (gameView)
        {
            gameView.GetType().GetMethod("SizeSelectionCallback")?.Invoke(gameView, new object[] { selectedBefore, null });
            if (customSize >= 0) sizeGroup?.GetType().GetMethod("RemoveCustomSize")?.Invoke(sizeGroup, new object[] { customSize });
            gameView.maximized = SessionState.GetBool("RehearVideoMaximizedBefore", false);
        }
        SessionState.SetBool("RehearVideoUsedGameView", false);
    }

    static void SelectCaptureSize()
    {
        var assembly = typeof(Editor).Assembly;
        var sizes = assembly.GetType("UnityEditor.GameViewSizes");
        var singleton = typeof(ScriptableSingleton<>).MakeGenericType(sizes);
        var manager = singleton.GetProperty("instance", BindingFlags.Public | BindingFlags.Static).GetValue(null);
        sizeGroup = sizes.GetProperty("currentGroup").GetValue(manager);
        var group = sizeGroup.GetType();
        var itemType = assembly.GetType("UnityEditor.GameViewSize");
        int count = (int)group.GetMethod("GetTotalCount").Invoke(sizeGroup, null);
        int selected = -1;
        for (int i = 0; i < count; i++)
        {
            var item = group.GetMethod("GetGameViewSize").Invoke(sizeGroup, new object[] { i });
            if ((int)itemType.GetProperty("width").GetValue(item) == 1920 &&
                (int)itemType.GetProperty("height").GetValue(item) == 1080)
            {
                selected = i;
                break;
            }
        }
        customSize = -1;
        if (selected < 0)
        {
            var type = assembly.GetType("UnityEditor.GameViewSizeType");
            var args = new object[] { Enum.Parse(type, "FixedResolution"), 1920, 1080, "Rehear capture" };
            var item = Activator.CreateInstance(itemType, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                null, args, null);
            group.GetMethod("AddCustomSize").Invoke(sizeGroup, new[] { item });
            selected = customSize = count;
        }
        selectedBefore = (int)captureView.GetType().GetProperty("selectedSizeIndex").GetValue(captureView);
        captureView.GetType().GetMethod("SizeSelectionCallback").Invoke(captureView, new object[] { selected, null });
        captureView.Repaint();
    }

    static void Rehearse(int index)
    {
        if (timerFrame < 0 && (bool)timerFinishedField.GetValue(presenter))
        {
            timerFrame = index;
            File.WriteAllText(Work + "final-native-timer-cue-frame.txt", index.ToString());
        }

        if (index == 458 && qa)
        {
            typeof(QuestionAnswerManager).GetProperty("IsQAPhaseActive").SetValue(qa, true);
            typeof(PresentationController).GetMethod("UpdateTimerDisplay", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(presenter, null);
            XRPointerVisibility.SetVisible(false);
        }
        if (index >= 405) XRPointerVisibility.SetVisible(false);
        if (index == 248) UnityEngine.Object.FindFirstObjectByType<PresentationManager>()?.NextSlide();
        if (seated.Length < 5) return;
        if (index == 141) seated[1].PlayServerVariation("AL_01.agreement_nod", 2.8f, .64f);
        if (index == 174) seated[4].PlayServerVariation("CT_06.confused_skeptical", 2.4f, .63f);
        if (index == 222)
        {
            var typist = seated.FirstOrDefault(actor => actor != questioner &&
                actor.GetComponent<AudienceSeatAssignment>()?.Allows("ACT_01.laptoptyping") == true);
            if (typist) typist.PlayServerVariation("ACT_01.laptoptyping", 3.7f, .7f);
        }
        if (index == 320) seated[3].PlayServerVariation("ACT_06.smallstretch", 2.6f, .62f);
        if (!questioner) return;
        if (index == 378) questioner.ReserveQuestionTurn();
        if (index >= 425 && !questionGesture && questioner.IsAtBaseline)
        {
            questionGesture = questioner.PlayQuestionGesture();
            if (questionGesture)
            {
                questionRaisedFrame = index;
                File.WriteAllText(Work + "final-native-question-gesture.txt", $"{questioner.name}: {index}");
            }
        }
        if (questionGesture && !questionCue && index >= 487)
        {
            questionCue = true;
            questionAudioFrame = index;
            File.WriteAllText(Work + "final-native-question-cue-frame.txt", index.ToString());
        }
        if (eyeOffset && Camera.main)
        {
            var camera = Camera.main.transform;
            // Distinct purposeful looks with unequal holds, rather than a periodic camera sway.
            float down = 11f;
            float yaw = -3f;
            if (index >= 170 && index < 255)
            {
                float glance = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(170, 198, index))
                    * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(228, 255, index)));
                down += 5f * glance;
                yaw += 8f * glance;
            }
            float attentive = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(270, 312, index));
            yaw -= 2.5f * attentive;
            if (index >= 585 && index < 625)
            {
                float acknowledge = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(585, 602, index))
                    * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(604, 625, index)));
                down += 2.8f * acknowledge;
            }
            eyeOffset.rotation = originalRotation * Quaternion.Euler(down, yaw, 0);
            eyeOffset.position += originalEyePosition - camera.position;
            if (wallScreen && index >= 47 && index < 153)
            {
                float turn = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(47, 84, index))
                    * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(111, 153, index)));
                var screenCenter = wallScreen.TransformPoint(wallScreen.rect.center);
                var wallAim = Quaternion.LookRotation(screenCenter - camera.position, Vector3.up)
                    * Quaternion.Inverse(camera.localRotation);
                eyeOffset.rotation = Quaternion.Slerp(eyeOffset.rotation, wallAim, turn);
            }
            eyeOffset.position += originalEyePosition - camera.position;
            var animator = questioner.GetComponentInChildren<Animator>();
            var head = animator && animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
            if (index >= 450)
            {
                float look = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(450, 495, index))
                    * (1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(610, 663, index)));
                var focus = head ? head.position : questioner.transform.position + Vector3.up * 1.17f;
                var target = Quaternion.LookRotation(focus - camera.position, Vector3.up)
                    * Quaternion.Inverse(camera.localRotation);
                eyeOffset.rotation = Quaternion.Slerp(eyeOffset.rotation, target, look * .72f);
            }
        }
        if (questionCue)
        {
            // Apply the same audio's mouth pose at the frame being recorded.
            int sample = index - questionAudioFrame;
            var mouth = sample < questionVisemes.Length ? questionVisemes[sample] : silentVisemes;
            applyVisemes.Invoke(questionSpeaker, new object[] { mouth, 1f / 30 });
        }
        // Turn around the user's eyes, not around an offset XR rig origin.
        if (eyeOffset) eyeOffset.position += originalEyePosition - Camera.main.transform.position;
        lastEyePosition = Camera.main.transform.position;
        lastEyeRotation = Camera.main.transform.rotation;
    }

    static string Tracking()
    {
        var hmd = InputDevices.GetDeviceAtXRNode(XRNode.Head);
        var right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        var left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
        return $"XR active={XRSettings.isDeviceActive}, HMD={hmd.name}/{hmd.isValid}, right={right.name}/{right.isValid}, left={left.name}/{left.isValid}, camera={Camera.main?.name}";
    }

    static void Status(string text) => File.WriteAllText(Work + "unity-native-timer-status.txt", text);
}
