using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Rehear.Evc.Contracts;
using Rehear.Evc.Data;
using Rehear.Evc.Presentation;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR;
using LeTai.Asset.TranslucentImage;

[InitializeOnLoad]
internal static class RehearAwardNativeDetailCapture
{
    const string Work = "D:/2026_PSA/PSARef/tmp/rehear-video-20261105/";
    const string Active = "RehearAwardNativeDetailCapture.Active";
    const string LanguageKey = "Rehear.UiLanguage";
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;
    static double nextPoll;
    static int previousFrame = -1, frame, count;
    static string shot;
    static Scene00_to_Scene01 opening;
    static PinInputManager pin;
    static TutorialManager tutorial;
    static AudienceAnimationPlayer[] actors;
    static EditorWindow game;
    static bool gameWasMaximized;
    static double tutorialFallbackAt;
    static Transform eye, controller;
    static Quaternion eyeRest;
    static Vector3 eyeOrigin;
    static object sizeGroup;
    static int selectedBefore;
    static int customSize = -1;
    static AudienceAnimationPlayer typist;
    const string DemoPin = "5837";
    static bool TutorialOnly => SessionState.GetBool(Active + ".tutorialOnly", false);
    static bool CaptureBoth => SessionState.GetBool(Active + ".captureBoth", false);
    static bool ScreenOnly => SessionState.GetBool(Active + ".screenOnly", false) || CaptureBoth;

    static RehearAwardNativeDetailCapture()
    {
        EditorApplication.update += Tick;
        EditorApplication.playModeStateChanged += state =>
        {
            if (!SessionState.GetBool(Active, false)) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                game = Resources.FindObjectsOfTypeAll<EditorWindow>().FirstOrDefault(w => w.GetType().Name == "GameView");
                if (game)
                {
                    gameWasMaximized = game.maximized;
                    game.maximized = true;
                    SelectCaptureSize();
                }
                SceneManager.sceneLoaded += OnSceneLoaded;
                OnSceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
            }
            if (state != PlayModeStateChange.EnteredEditMode) return;
            Time.captureFramerate = 0;
            Canvas.willRenderCanvases -= TranslateTutorial;
            if (game)
            {
                game.GetType().GetMethod("SizeSelectionCallback")?.Invoke(game, new object[] { selectedBefore, null });
                if (customSize >= 0) sizeGroup?.GetType().GetMethod("RemoveCustomSize")?.Invoke(sizeGroup, new object[] { customSize });
                game.maximized = gameWasMaximized;
            }
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Active + ".scene", ""));
            if (SessionState.GetBool(Active + ".hasLanguage", false))
                PlayerPrefs.SetString(LanguageKey, SessionState.GetString(Active + ".language", "en"));
            else PlayerPrefs.DeleteKey(LanguageKey);
            PlayerPrefs.Save();
            SessionState.SetBool(Active, false);
            Status("Returned to the edit scene.");
        };
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name == "Scene_00")
        {
            opening = UnityEngine.Object.FindFirstObjectByType<Scene00_to_Scene01>();
            pin = UnityEngine.Object.FindFirstObjectByType<PinInputManager>(FindObjectsInactive.Include);
            EditorApplication.delayCall += () => Begin("unity-native-detail-onboarding", 127);
        }
        else if (scene.name == "Scene_00_5_Tutorial")
        {
            tutorial = UnityEngine.Object.FindFirstObjectByType<TutorialManager>();
            // The capture keeps the original baked room lighting.
            foreach (var light in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.type == LightType.Directional) light.enabled = false;
            EditorApplication.delayCall += () => Begin("unity-native-final-tutorial-v2", 173);
        }
        else if (scene.name == "Scene_02_Presentation")
        {
            EditorApplication.delayCall += () =>
            {
                var ready = UnityEngine.Object.FindFirstObjectByType<PresentationSessionReady>();
                if (ready && ready.IsOpen) ready.Confirm();
                var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
                if (controller)
                {
                    typeof(PresentationController).GetField("flowController", Fields)?.SetValue(controller, null);
                    controller.BeginPresentation();
                    typeof(PresentationController).GetField("timeRemaining", Fields)?.SetValue(controller, 11.9f);
                    typeof(PresentationController).GetField("warningStartSeconds", Fields)?.SetValue(controller, 0f);
                }
                EditorApplication.delayCall += () => Begin(ScreenOnly ? "unity-native-fixed-screen" : "unity-native-detail-reactions", ScreenOnly ? 105 : 263);
            };
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void SeedTutorial()
    {
        if (!SessionState.GetBool(Active, false) || !(TutorialOnly || ScreenOnly)) return;
        var session = DemoSession();
        RuntimeSessionData.Load("1234", session);
        PresentationSessionContext.Current.BeginPresentation(new PresentationDataDto
        {
            pin = "1234", presentation_title = session.page_1.presentation_title, is_demo_fallback = true,
            page_1 = new PresentationPage1Dto { duration_minutes = 10, environment_type = "세미나실", qa_count = 1 },
            page_2 = new PresentationPage2Dto { presentation_script_content = session.page_2.presentation_script_content, slide_image = new SlideImageDto() },
            page_3 = new PresentationPage3Dto { audience_scale = 6, audience_expertise = "중간", audience_interest = "중간" }
        });
    }

    static void Begin(string name, int frames)
    {
        if (!EditorApplication.isPlaying) return;
        RehearUiLocalization.SetLanguage("en");
        shot = name;
        eye = null;
        controller = null;
        if (shot == "unity-native-final-tutorial-v2")
        {
            Canvas.willRenderCanvases -= TranslateTutorial;
            Canvas.willRenderCanvases += TranslateTutorial;
        }
        if (shot == "unity-native-final-tutorial-v2" || shot == "unity-native-detail-onboarding")
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>("Packages/com.meta.xr.sdk.core/Meshes/MetaQuestTouchPlus/MetaQuestTouchPlus_Right.fbx");
            if (model)
            {
                controller = UnityEngine.Object.Instantiate(model).transform;
                foreach (var renderer in controller.GetComponentsInChildren<Renderer>(true))
                {
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    if (renderer.name.Contains("batteryIndicator")) renderer.gameObject.SetActive(false);
                }
            }
        }
        Directory.CreateDirectory(Path.Combine(Work, shot));
        frame = 0;
        previousFrame = -1;
        count = frames;
        Time.captureFramerate = 30;
        Status($"Recording {name}. XR={XRSettings.isDeviceActive}");
    }

    static void RestorePracticeGlass(Image original)
    {
        if (!original || original is TranslucentImage) return;
        var template = UnityEngine.Object.FindObjectsByType<TranslucentImage>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .FirstOrDefault(p => p.source && p.material);
        var blurSource = template ? template.source : UnityEngine.Object.FindFirstObjectByType<TranslucentImageSource>(FindObjectsInactive.Include);
        var glassMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Settings/TutorialUI/ControllerGuidance/Controller Demonstration Glass.mat");
        if (!blurSource || !glassMaterial) throw new InvalidOperationException("Native tutorial blur source or material is missing.");
        blurSource.enabled = true;
        blurSource.SkipCulling = true;
        blurSource.MaxUpdateRate = float.PositiveInfinity;
        var rect = original.rectTransform;
        var go = new GameObject("Capture practice frosted glass", typeof(RectTransform), typeof(CanvasRenderer));
        go.layer = original.gameObject.layer;
        var target = go.GetComponent<RectTransform>();
        target.SetParent(rect.parent, false);
        target.anchorMin = rect.anchorMin; target.anchorMax = rect.anchorMax; target.pivot = rect.pivot;
        target.sizeDelta = rect.sizeDelta; target.anchoredPosition3D = rect.anchoredPosition3D;
        target.localRotation = rect.localRotation; target.localScale = rect.localScale;
        target.SetSiblingIndex(rect.GetSiblingIndex());
        var glass = go.AddComponent<TranslucentImage>();
        if (template) { glass.sprite = template.sprite; glass.type = template.type; }
        glass.material = new Material(glassMaterial); glass.source = blurSource;
        glass.material.SetVector("_PanelSize", new Vector4(rect.rect.width, rect.rect.height, 0, 0));
        glass.foregroundOpacity = .24f; glass.color = Color.white;
        glass.raycastTarget = false;
        glass.material.SetFloat("_GlassTint", .24f);
        original.enabled = false;
        var sync = glass.source.GetComponent<TutorialBlurCameraSync>();
        if (sync) sync.RegisterPanels(go);
        var brand = new GameObject("Rehear original logo", typeof(RectTransform), typeof(CanvasRenderer));
        brand.layer = go.layer;
        var logo = brand.AddComponent<RawImage>();
        logo.texture = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Textures/UI/FigmaOpening/logo.png");
        if (!logo.texture) throw new InvalidOperationException("Original Rehear logo is missing.");
        logo.color = new Color(.035f,.055f,.12f,1); logo.raycastTarget = false;
        logo.rectTransform.SetParent(rect, false);
        logo.rectTransform.anchorMin = logo.rectTransform.anchorMax = new Vector2(0,1);
        logo.rectTransform.pivot = new Vector2(0,1);
        logo.rectTransform.anchoredPosition = new Vector2(45,-28);
        float logoWidth = original.name == "Controller guide glass" ? 200f : 140f;
        logo.rectTransform.sizeDelta = new Vector2(logoWidth,logoWidth*logo.texture.height/logo.texture.width);
    }

    static void Tick()
    {
        try
        {
            if (EditorApplication.isPlaying && count > 0 && Time.frameCount != previousFrame && Camera.main)
            {
                previousFrame = Time.frameCount;
                Cue();
                ScreenCapture.CaptureScreenshot(Path.Combine(Work, shot, $"frame-{frame++:D4}.png"));
                if (--count == 0)
                {
                    Time.captureFramerate = 0;
                    Status($"Captured {shot}: {frame} frames. XR={XRSettings.isDeviceActive}");
                    if (eye) eye.localRotation = eyeRest;
                    if (shot == "unity-native-detail-onboarding")
                    {
                        LoadDemoTutorial();
                        tutorialFallbackAt = EditorApplication.timeSinceStartup + 3;
                    }
                    if (shot == "unity-native-final-tutorial-v2" && (CaptureBoth || !TutorialOnly)) SceneManager.LoadSceneAsync("Scene_02_Presentation");
                    
                }
            }

            if (EditorApplication.timeSinceStartup < nextPoll) return;
            nextPoll = EditorApplication.timeSinceStartup + .25;
            if (EditorApplication.isPlaying && tutorialFallbackAt > 0 && nextPoll >= tutorialFallbackAt)
            {
                tutorialFallbackAt = 0;
                if (SceneManager.GetActiveScene().name == "Scene_00")
                    SceneManager.LoadSceneAsync("Scene_00_5_Tutorial");
            }
            string request = Path.Combine(Work, "unity-native-detail-next.request");
            if (!File.Exists(request)) return;
            string command = File.ReadAllText(request).Trim();
            File.Delete(request);
            if (command == "stop" && EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
            if ((command != "play" && command != "tutorial" && command != "screen" && command != "both") || EditorApplication.isPlayingOrWillChangePlaymode) return;
            SessionState.SetString(Active + ".scene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            SessionState.SetBool(Active + ".hasLanguage", PlayerPrefs.HasKey(LanguageKey));
            SessionState.SetString(Active + ".language", PlayerPrefs.GetString(LanguageKey, "en"));
            SessionState.SetBool(Active, true);
            SessionState.SetBool(Active + ".tutorialOnly", command is "tutorial" or "both");
            SessionState.SetBool(Active + ".screenOnly", command is "screen" or "both");
            SessionState.SetBool(Active + ".captureBoth", command == "both");
            EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(TutorialOnly ? "Assets/01_Scene/Scene_00_5_Tutorial.unity" : ScreenOnly ? "Assets/01_Scene/Scene_02_Presentation.unity" : "Assets/01_Scene/Scene_00.unity");
            Status(TutorialOnly ? "Entering Unity for the English tutorial." : "Entering Unity onboarding.");
            EditorApplication.EnterPlaymode();
        }
        catch (Exception error)
        {
            count = 0;
            Time.captureFramerate = 0;
            Status(error.ToString());
        }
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
        selectedBefore = (int)game.GetType().GetProperty("selectedSizeIndex").GetValue(game);
        game.GetType().GetMethod("SizeSelectionCallback").Invoke(game, new object[] { selected, null });
        game.Repaint();
    }

    static void Cue()
    {
        AnimateView();
        if (shot == "unity-native-fixed-screen")
        {
            if (frame > 12 && eye)
            {
                var presentation = UnityEngine.Object.FindFirstObjectByType<PresentationManager>();
                if (presentation && presentation.slideScreen)
                {
                    var camera = Camera.main.transform;
                    eye.localRotation = eyeRest;
                    var screen = presentation.slideScreen.rectTransform;
                    var center = screen.TransformPoint(screen.rect.center);
                    var direction = (center - camera.position).normalized;
                    eye.position = eyeOrigin - direction * (.90f * Mathf.SmoothStep(0, 1, Mathf.InverseLerp(22, 60, frame)));
                    var aim = center - camera.position;
                    float motion = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(13, 78, frame));
                    var target = Quaternion.LookRotation(aim, Vector3.up);
                    var eyeLocal = Quaternion.Inverse(eye.parent ? eye.parent.rotation : Quaternion.identity) * target * Quaternion.Inverse(camera.localRotation);
                    eye.localRotation = Quaternion.Slerp(eyeRest, eyeLocal, motion);
                    if (frame == 62) File.AppendAllText(Work + "unity-native-detail-screen.log", $"{presentation.slideScreen.name}: distance {aim.magnitude:F2}\n");
                }
            }
            return;
        }
        if (shot == "unity-native-detail-onboarding" && frame == 63)
            ((Button)typeof(Scene00_to_Scene01).GetField("startButton", Fields)?.GetValue(opening))?.Select();
        if (shot == "unity-native-detail-onboarding" && frame == 73)
        {
            opening.ClickGameStart();
            var button = (Button)typeof(Scene00_to_Scene01).GetField("startButton", Fields)?.GetValue(opening);
            File.AppendAllText(Work + "unity-extra-trace.log", $"Start at {frame}: button active={button.gameObject.activeInHierarchy}, interactable={button.IsInteractable()}, PIN active={pin.gameObject.activeInHierarchy}\n");
            XRPointerVisibility.SetVisible(false);
        }
        if (shot == "unity-native-detail-onboarding" && frame is 86 or 94 or 102 or 110)
            pin.AddNumber(DemoPin[(frame - 86) / 8].ToString());

        if (shot == "unity-extra-tutorial" && frame is 75 or 123)
            tutorial.OnPrimaryButtonPressed();
        if (shot == "unity-native-final-tutorial-v2")
        {
            if (frame is 102 or 117) tutorial.OnPrimaryButtonPressed();
            if (frame == 8) XRPointerVisibility.SetVisible(false);
            if (frame is 12 or 105 or 126)
                foreach (var panel in UnityEngine.Object.FindObjectsByType<TranslucentImage>(FindObjectsSortMode.None))
                    if (panel.source)
                    {
                        panel.foregroundOpacity = .24f;
                        panel.source.SkipCulling = true;
                        panel.source.MaxUpdateRate = float.PositiveInfinity;
                    }
            if (frame == 8)
            {
                var guideGlass = UnityEngine.Object.FindObjectsByType<Image>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                    .FirstOrDefault(image => image.name == "Controller guide glass");
                if (guideGlass) RestorePracticeGlass(guideGlass);
                var demo = UnityEngine.Object.FindFirstObjectByType<TutorialControlGuideView>(FindObjectsInactive.Include);
                var card = demo ? demo.transform.Find("Practice glass")?.GetComponent<Image>() : null;
                if (card && card.sprite)
                {
                    RestorePracticeGlass(card);
                    // Preserve the logo and rounded corners already present in the original Unity sprite.
                    var original = card.sprite;
                    card.sprite = Sprite.Create(original.texture, original.rect, new Vector2(.5f, .5f),
                        100f, 0, SpriteMeshType.FullRect, new Vector4(180, 50, 55, 78));
                    card.type = Image.Type.Sliced;
                }
                foreach (var image in UnityEngine.Object.FindObjectsByType<Image>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (IsBrand(image, image.sprite))
                        image.preserveAspect = true;

                foreach (var image in UnityEngine.Object.FindObjectsByType<RawImage>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (!image.texture || !IsBrand(image, image.texture)) continue;
                    var rect = image.rectTransform;
                    var scale = rect.lossyScale;
                    float aspect = image.texture.width / (float)image.texture.height;
                    float height = rect.rect.width * Mathf.Abs(scale.x / scale.y) / aspect;
                    rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
                }
            }
        }

        if (shot != "unity-native-detail-reactions" && shot != "unity-native-detail-detail") return;
        if (frame == 15)
        {
            XRPointerVisibility.SetVisible(false);
            var room = UnityEngine.Object.FindObjectsByType<AudienceAnimationPlayer>(FindObjectsSortMode.None)
                .Where(a => a.isActiveAndEnabled && Camera.main.WorldToViewportPoint(a.transform.position).z > 0)
                .OrderBy(a => Vector3.Distance(a.transform.position, Camera.main.transform.position)).ToArray();
            actors = room.Take(6).ToArray();
            if (actors.Length == 0) throw new InvalidOperationException("No visible presentation audience.");
            typist = room.FirstOrDefault(actor => actor.GetComponent<AudienceSeatAssignment>()?.Allows("ACT_01.laptoptyping") == true);
            if (shot == "unity-native-detail-detail")
                File.AppendAllText(Work + "unity-native-detail-detail.log", $"Visible {room.Length}, typist {typist?.name}\n");
        }
        if (shot == "unity-native-detail-detail")
        {
            if (frame == 144 && typist) typist.PlayServerVariation("ACT_01.laptoptyping", 4.9f, .90f);
            if (frame == 167)
            {
                var rear = UnityEngine.Object.FindObjectsByType<AudienceAnimationPlayer>(FindObjectsSortMode.None)
                    .FirstOrDefault(actor => actor.GetComponent<AudienceSeatAssignment>()?.Allows("ACT_08.side_conversation_l") == true);
                bool applied = rear && rear.PlayServerVariation("ACT_08.side_conversation_l", 3.4f, .76f);
                File.AppendAllText(Work + "unity-native-detail-detail.log", $"Rear conversation {rear?.name} {applied}\n");
            }
        }
        for (int i = 0; i < (actors?.Length ?? 0); i++)
        {
            if (frame == 19 + i * 9) React(actors[i], i, true);
            if (frame == 137 + i * 12) React(actors[i], i, false);
        }
    }

    static void AnimateView()
    {
        var camera = Camera.main.transform;
        if (!eye && frame >= 8)
        {
            eye = camera.parent;
            if (eye) { eyeRest = eye.localRotation; eyeOrigin = eye.position; }
            XRPointerVisibility.SetVisible(false);
        }
        if (!eye) return;
        float t = frame / 30f;
        float pitch = 0f;
        float yaw = 0f;
        if (shot == "unity-native-detail-onboarding") yaw += frame < 74 ? 9 : 0;
        if (shot == "unity-native-final-tutorial-v2")
        {
            var horizontalForward = Vector3.ProjectOnPlane(camera.forward, Vector3.up).normalized;
            eye.position = eyeOrigin + Vector3.down * .27f - horizontalForward * .35f;
            pitch += 2.2f;
            yaw += 4.4f;
        }
        if (shot == "unity-native-detail-reactions" || shot == "unity-native-detail-detail") yaw -= 2.8f;
        eye.localRotation = eyeRest * Quaternion.Euler(pitch, yaw, 0);
        if (!controller) return;
        float raise = shot == "unity-native-detail-onboarding"
            ? Mathf.SmoothStep(0, 1, Mathf.InverseLerp(35, 65, frame)) * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(77, 96, frame)))
            : Mathf.SmoothStep(0, 1, Mathf.InverseLerp(88, 112, frame)) * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(136, 160, frame)));
        controller.SetPositionAndRotation(camera.TransformPoint(new Vector3(.225f, -.36f + .15f * raise, .37f)),
            camera.rotation * Quaternion.Euler(-18 + 17 * raise, 12, -23));
    }

    static bool IsBrand(Graphic graphic, UnityEngine.Object artwork)
    {
        var name = (graphic.name + " " + (artwork ? artwork.name : string.Empty)).ToLowerInvariant();
        return name.Contains("logo") || name.Contains("wordmark");
    }

    static void TranslateTutorial()
    {
        if (!EditorApplication.isPlaying || shot != "unity-native-final-tutorial-v2") return;
        foreach (var label in UnityEngine.Object.FindObjectsByType<TMP_Text>(FindObjectsSortMode.None))
        {
            var value = label.text?.Trim() ?? string.Empty;
            if (value is "Ready to present" or "Get ready" or "Prepare presentation" or "발표 준비")
            {
                if (label.text != "Ready to present")
                {
                    label.text = "Ready to present";
                    label.fontSizeMax = label.fontSize * .82f;
                }
                label.enableAutoSizing = true;
                continue;
            }
            string translated = value switch
            {
                var t when t.StartsWith("시작 전, 오른손") => "Get familiar with the right controller.",
                var t when t.StartsWith("화면의 버튼을 가리키고") => "Point at a button and\npress the trigger.",
                var t when t.StartsWith("조이스틱을 좌우로 기울여") => "Tilt the thumbstick left\nor right to change slides.",
                var t when t.StartsWith("조이스틱을 위아래로 기울여") => "Tilt the thumbstick up\nor down to scroll notes.",
                var t when t.StartsWith("그립을 움켜쥐면") => "Squeeze the grip to\npause your session.",
                var t when t.StartsWith("오른손 컨트롤러로 간단한") => "Practice a few actions with the right controller.",
                "직접 해보기" => "Try it",
                "동작을 확인해 주세요" => "Watch the demo",
                "트리거를 눌러 보세요" => "Press the trigger",
                "트리거를 눌러보세요" => "Press the trigger",
                "버튼과 조이스틱을 놓아 주세요" => "Release the controls",
                "Paused" => "Pause",
                "Turn script pages" => "Scroll notes",
                "Prepare presentation" => "Get ready",
                _ => null,
            };
            if (translated != null)
            {
                label.text = translated;
                if (translated == "Get ready") label.fontSize *= .67f;
            }
        }
    }

    static void React(AudienceAnimationPlayer actor, int index, bool engaged)
    {
        var attentive = new[] { "AL_01.agreement_nod", "BL_01.neutral_listening", "AL_02.slight_head_tilt_check", "ACT_05.seatadjust", "AL_01.stable_attention", "EM_01.soft_approval_nod" };
        var mixed = new[] { "AL_01.stable_attention", "BL_01.neutral_listening", "CT_07.off_target_gaze", "AL_01.agreement_nod", "AL_02.attentive_slide_check", "ACT_03.devicechecking" };
        if (shot == "unity-native-detail-detail") mixed = new[] { "AL_01.stable_attention", "AL_02.attentive_slide_check", "CT_06.confused_skeptical", "ACT_06.smallstretch", "AL_01.agreement_nod", "ACT_03.devicechecking" };
        var variant = actor == typist && (!engaged || index > 1) ? "ACT_01.laptoptyping" : (engaged ? attentive : mixed)[index];
        var gaze = actor.GetComponent<AudienceGazeController>();
        bool looksAway = actor == typist || (!engaged && (index == 2 || index == 5));
        if (gaze) gaze.ApplyAudienceState(looksAway ? .45f : .96f, looksAway ? .53f : .91f);
        var applied = actor.PlayServerVariation(variant, 4.8f, .85f);
        File.AppendAllText(Path.Combine(Work, shot + ".log"), $"{frame} {actor.name} {variant} {applied}\n");
    }

    static SessionData DemoSession() => new SessionData
        {
            status = "ready",
            page_1 = new Page1 { presentation_title = "Do Recommendation Algorithms Broaden Our Choices?",
                presentation_purpose = "Research & Sharing", environment_type = "세미나실", duration_minutes = 10,
                qa_count = 1, used_language = "en", ui_language = "en" },
            page_2 = new Page2 { presentation_script_content = File.ReadAllText(Work + "recommendation-script.txt") },
            page_3 = new Page3 { audience_scale = 6, audience_type = "Student Audience",
                audience_expertise = "중간", audience_interest = "중간" }
        };

    static void LoadDemoTutorial()
    {
        var session = DemoSession();
        RuntimeSessionData.Load(DemoPin, session);
        typeof(PinInputManager).GetMethod("LoadEvcPresentationContext", Fields)?.Invoke(pin, new object[] { DemoPin, session, true });
        typeof(PinInputManager).GetField("continueToTutorial", Fields)?.SetValue(pin, true);
        if (pin.isActiveAndEnabled)
            typeof(PinInputManager).GetMethod("ApplySessionInformation", Fields)?.Invoke(pin, new object[] { session });
        else
            SceneManager.LoadSceneAsync("Scene_00_5_Tutorial");
    }

    static void Status(string message) => File.WriteAllText(Work + "unity-native-detail-status.txt", message);
}
