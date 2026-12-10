using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[InitializeOnLoad]
internal static class RehearSlideFeedbackChecks
{
    const string Request = "Temp/RehearSlideFeedbackChecks.request";
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    static RehearSlideFeedbackChecks() { EditorApplication.update += Poll; }
    static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
        File.Delete(Request);
        try { Run(); CheckTestScript(); string ink = CheckPresenterInk(); File.WriteAllText("Temp/RehearSlideFeedbackChecks.txt", "PASS\nfirstLeftAndLastRight=hiddenAndNoCount\ninterior=bothVisibleAndPressedFeedback\nreturnFromBoundary=arrowRestored\nvalidLeftRight=oneSlideOneCount\nmissingEmptySingleNullSlides=hiddenAndNoCount\nhiddenDisplay=noCount\nthirdInput=delayedTransition\nrepeatedHeldInput=completionGuard\nvoidUnityEventAPI=preserved\nwrongClip=assigned\npresenter=4096x2304; rear=2048x1152\nrearUpdatesOnNavigationAndPreservesColor\npreloaded rear textures selected by both slides\nbundled test script visible in both presentation scenes\n" + ink); }
        catch (Exception ex) { File.WriteAllText("Temp/RehearSlideFeedbackChecks.txt", "FAIL\n" + ex); }
    }
    static void Set(object o, string field, object value) => o.GetType().GetField(field, Private).SetValue(o, value);
    static object Get(object o, string field) => o.GetType().GetField(field, Private).GetValue(o);
    static object Call(object o, string method, params object[] args) => o.GetType().GetMethod(method, Private).Invoke(o, args);
    static void Check(bool ok, string label) { if (!ok) throw new Exception(label); }
    static void Run()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var root = new GameObject("SlideFeedbackChecks", typeof(RectTransform), typeof(Canvas));
        SceneManager.MoveGameObjectToScene(root, scene);
        var textures = new[] { new Texture2D(2, 2), new Texture2D(2, 2), new Texture2D(2, 2), new Texture2D(2, 2) };
        try
        {
            var displayObject = new GameObject("Screen", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            displayObject.transform.SetParent(root.transform, false);
            var presentation = root.AddComponent<PresentationManager>();
            presentation.slides = textures;
            presentation.deskScreen = displayObject.GetComponent<RawImage>();
            presentation.slideScreen = presentation.deskScreen;
            var leftObject = new GameObject("Left", typeof(RectTransform), typeof(CanvasRenderer), typeof(TutorialDirectionArrow));
            var rightObject = new GameObject("Right", typeof(RectTransform), typeof(CanvasRenderer), typeof(TutorialDirectionArrow));
            leftObject.transform.SetParent(root.transform, false);
            rightObject.transform.SetParent(root.transform, false);
            var left = leftObject.GetComponent<TutorialDirectionArrow>();
            var right = rightObject.GetComponent<TutorialDirectionArrow>();
            Set(presentation, "previousSlideHint", left);
            Set(presentation, "nextSlideHint", right);
            var manager = root.AddComponent<TutorialManager>();
            manager.enabled = false;
            Set(manager, "presentationManager", presentation);
            Set(manager, "requiredPracticeCount", 100);
            var stepType = manager.GetType().GetField("currentStep", Private).FieldType;
            Set(manager, "currentStep", Enum.Parse(stepType, "SlidePractice"));
            int events = 0;
            presentation.SlideChanged += _ => events++;
            presentation.RefreshSlideDirectionHints();
            Check(!leftObject.activeSelf && rightObject.activeSelf, "First slide hides left only");
            Check(presentation.IsAtSlideBoundary(false), "First left boundary eligible");
            Check(!(bool)Call(manager, "HandleSlidePracticeInput", -1f), "First left blocked");
            Check((int)Get(manager, "practiceCount") == 0 && !leftObject.activeSelf && events == 0, "Blocked left stays hidden and not counted");
            for (int i = 1; i <= 3; i++)
            {
                Check((bool)Call(manager, "HandleSlidePracticeInput", 1f), "Right accepted");
                Check(presentation.CurrentSlideIndex == i && (int)Get(manager, "practiceCount") == i && presentation.deskScreen.texture == textures[i], "Actual right change counted");
                if (i < 3) Check(leftObject.activeSelf && rightObject.activeSelf && (bool)Get(right, "pressed"), "Interior arrows visible with pressed feedback");
            }
            Check(leftObject.activeSelf && !rightObject.activeSelf && events == 3 && presentation.IsAtSlideBoundary(true), "Last slide hides right only");
            Check(!(bool)Call(manager, "HandleSlidePracticeInput", 1f) && (int)Get(manager, "practiceCount") == 3 && events == 3, "Last right no count/event");
            Check((bool)Call(manager, "HandleSlidePracticeInput", -1f) && presentation.CurrentSlideIndex == 2, "Valid left");
            Check(leftObject.activeSelf && rightObject.activeSelf && (bool)Get(left, "pressed"), "Returning from last restores right");
            displayObject.SetActive(false);
            Check(!(bool)Call(manager, "HandleSlidePracticeInput", -1f), "Hidden screen no count");
            displayObject.SetActive(true);
            presentation.slides = null;
            Check(!presentation.TryNextSlide() && !presentation.TryPrevSlide() && !presentation.IsAtSlideBoundary(false), "Missing deck");
            Check(!leftObject.activeSelf && !rightObject.activeSelf, "Missing deck hides both");
            presentation.slides = Array.Empty<Texture2D>();
            Check(!presentation.TryNextSlide() && !presentation.TryPrevSlide(), "Empty deck");
            presentation.slides = new[] { textures[0] };
            Set(presentation, "currentIndex", 0);
            presentation.RefreshSlideDirectionHints();
            Check(!leftObject.activeSelf && !rightObject.activeSelf, "Single slide hides both");
            presentation.slides = new Texture2D[] { textures[0], null };
            Set(presentation, "currentIndex", 0);
            Check(!(bool)Call(manager, "HandleSlidePracticeInput", 1f) && (int)Get(manager, "practiceCount") == 4, "Missing target no count");
            Check(!leftObject.activeSelf && !rightObject.activeSelf, "Missing target hides unavailable arrow");
            presentation.slides = textures;
            Set(manager, "practiceCount", 0);
            Set(manager, "requiredPracticeCount", 3);
            for (int i = 0; i < 3; i++) Call(manager, "HandleSlidePracticeInput", 1f);
            Check((bool)Get(manager, "slideCompletionPending") && Get(manager, "currentStep").ToString() == "SlidePractice", "Final press stays visible");
            Check(!(bool)Call(manager, "HandleSlidePracticeInput", -1f), "Completion blocks extra input");
            Call(manager, "ProcessSlideCompletion", (float)Get(manager, "slideCompletionAt") + .01f);
            Check(Get(manager, "currentStep").ToString() == "RearSlidePractice" && (int)Get(manager, "practiceCount") == 0, "Advance after feedback");
            presentation.PrevSlide();
            presentation.NextSlide();
            Check(presentation.CurrentSlideIndex == 3, "Legacy API remains callable");
            Check(AssetDatabase.LoadAssetAtPath<AudioClip>(RehearBoundarySoundSetup.SoundPath), "Custom wrong clip exists");
            CheckArrowClicks(presentation, manager, left, right, stepType);
            CheckScreenResolution(presentation, textures[0]);
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
            foreach (var texture in textures) UnityEngine.Object.DestroyImmediate(texture);
        }
    }

    static void CheckArrowClicks(PresentationManager presentation, TutorialManager tutorial,
        TutorialDirectionArrow left, TutorialDirectionArrow right, Type stepType)
    {
        Set(presentation, "currentIndex", 0);
        presentation.RefreshSlideDirectionHints();
        Call(presentation, "ConfigureSlideArrowInput");
        Set(presentation, "tutorial", tutorial);
        Set(tutorial, "currentStep", Enum.Parse(stepType, "SlidePractice"));
        Set(tutorial, "demonstrating", false);
        Set(tutorial, "practiceCount", 0);
        tutorial.enabled = true;
        Check(left.raycastTarget && right.raycastTarget && right.GetComponent<Button>().targetGraphic == right,
            "Visible arrow is a trigger target");

        var pointer = new PointerEventData(null) { button = PointerEventData.InputButton.Left };
        ExecuteEvents.Execute(right.gameObject, pointer, ExecuteEvents.pointerClickHandler);
        Check(presentation.CurrentSlideIndex == 1 && (int)Get(tutorial, "practiceCount") == 1,
            "Right trigger advances one slide and counts toward practice");
        ExecuteEvents.Execute(left.gameObject, pointer, ExecuteEvents.pointerClickHandler);
        Check(presentation.CurrentSlideIndex == 0 && (int)Get(tutorial, "practiceCount") == 2,
            "Left trigger returns one slide and counts toward practice");

        Set(presentation, "tutorial", null);
        ExecuteEvents.Execute(right.gameObject, pointer, ExecuteEvents.pointerClickHandler);
        Check(presentation.CurrentSlideIndex == 1 && (int)Get(tutorial, "practiceCount") == 2,
            "Presentation trigger changes the slide outside tutorial practice");
    }

    static void CheckScreenResolution(PresentationManager presentation, Texture2D small)
    {
        var rearObject = new GameObject("Rear screen", typeof(RectTransform), typeof(RawImage));
        rearObject.transform.SetParent(presentation.transform, false);
        presentation.slideScreen = rearObject.GetComponent<RawImage>();
        var landscape = new Texture2D(4096, 2304, TextureFormat.RGBA32, false);
        var portrait = new Texture2D(600, 2400, TextureFormat.RGBA32, false);
        var readback = new Texture2D(1, 1, TextureFormat.RGBA32, false);
        var previousTarget = RenderTexture.active;
        try
        {
            var swatch = new Color32[16 * 16];
            var sample = new Color32(18, 80, 160, 255);
            Array.Fill(swatch, sample);
            landscape.SetPixels32(landscape.width / 2 - 8, landscape.height / 2 - 8, 16, 16, swatch);
            landscape.Apply(false, true);
            Array.Fill(swatch, new Color32(0, 0, 0, 255));
            portrait.SetPixels32(portrait.width / 2 - 8, portrait.height / 2 - 8, 16, 16, swatch);
            portrait.Apply(false, true);
            presentation.slides = new[] { landscape, portrait, small };
            Set(presentation, "currentIndex", 0);
            Call(presentation, "UpdateDisplay");
            var rear = presentation.slideScreen.texture as RenderTexture;
            Check(presentation.deskScreen.texture == landscape, "Presenter uses the unscaled source");
            Check(rear && rear.width == 2048 && rear.height == 1152, "Rear display uses its previous landscape resolution");
            Color32 ReadCenter()
            {
                RenderTexture.active = rear;
                readback.ReadPixels(new Rect(rear.width / 2, rear.height / 2, 1, 1), 0, 0);
                return readback.GetPixel(0, 0);
            }
            var actual = ReadCenter();
            Check(Mathf.Abs(actual.r - sample.r) <= 2 && Mathf.Abs(actual.g - sample.g) <= 2 &&
                Mathf.Abs(actual.b - sample.b) <= 2, $"Rear downsampling changes source color: {actual}");
            RenderTexture.active = previousTarget;
            Check(presentation.TryNextSlide() && presentation.deskScreen.texture == portrait &&
                presentation.slideScreen.texture == rear && rear.width == 512 && rear.height == 2048,
                "Rear updates the same texture for a portrait slide");
            actual = ReadCenter();
            Check(actual.r == 0 && actual.g == 0 && actual.b == 0, "Portrait black is preserved");
            RenderTexture.active = previousTarget;
            Check(presentation.TryNextSlide() && presentation.deskScreen.texture == small &&
                presentation.slideScreen.texture == small, "Small slides remain at source resolution on both screens");
            var prepare = (System.Collections.IEnumerator)typeof(PresentationManager)
                .GetMethod("PreloadStudySlides", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { presentation.slides, presentation.slides });
            try
            {
                Check(prepare.MoveNext() && !prepare.MoveNext(), "Only the first unique page is prepared before entry");
                Set(presentation, "currentIndex", 0);
                Call(presentation, "UpdateDisplay");
                var preparedLandscape = presentation.slideScreen.texture as RenderTexture;
                Check(preparedLandscape && preparedLandscape != rear && preparedLandscape.width == 2048,
                    "Presentation uses the already prepared landscape texture");
                Check(presentation.TryNextSlide() && presentation.slideScreen.texture == rear && rear.width == 512,
                    "Later pages use the reusable rear texture when shown");
            }
            finally
            {
                (prepare as IDisposable)?.Dispose();
                typeof(PresentationManager).GetMethod("ReleaseStudySlides", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, null);
            }
        }
        finally
        {
            RenderTexture.active = previousTarget;
            Call(presentation, "OnDestroy");
            UnityEngine.Object.DestroyImmediate(landscape);
            UnityEngine.Object.DestroyImmediate(portrait);
            UnityEngine.Object.DestroyImmediate(readback);
        }
    }

    static void CheckTestScript()
    {
        foreach (string name in new[] { "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            var scene = EditorSceneManager.OpenPreviewScene($"Assets/01_Scene/{name}.unity");
            try
            {
                PresentationController controller = null;
                foreach (var root in scene.GetRootGameObjects())
                    if (controller = root.GetComponentInChildren<PresentationController>(true)) break;
                Check(controller && controller.scriptPanel, $"{name}: missing podium script panel");
                controller.scriptPanel.SetActive(false);
                Check((bool)Call(controller, "OpenBundledTestScript", 4), $"{name}: built-in Korean test script did not open");
                var scroller = (ScriptScroller)Get(controller, "testScriptScroller");
                var first = scroller.ScriptText.text;
                Call(scroller, "ShowTestSlide", 3);
                Check(scroller.ScriptText.isActiveAndEnabled && scroller.ScriptText.textInfo.characterCount > 10 &&
                    first != scroller.ScriptText.text, $"{name}: test script does not follow the slide");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }

    static string CheckPresenterInk()
    {
        const int width = 512, height = 256, supersampling = 4;
        var scene = EditorSceneManager.NewPreviewScene();
        var screenObject = new GameObject("Ink check canvas", typeof(RectTransform), typeof(Canvas));
        var cameraObject = new GameObject("Ink check camera", typeof(Camera));
        SceneManager.MoveGameObjectToScene(screenObject, scene);
        SceneManager.MoveGameObjectToScene(cameraObject, scene);
        var publishedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Settings/TutorialUI/Presenter Slide Contrast.mat");
        var baselineMaterial = new Material(publishedMaterial);
        baselineMaterial.SetFloat("_InkStrength", 0f);
        var source = new Texture2D(width * supersampling, height * supersampling, TextureFormat.RGBA32, true);
        var image = new Texture2D(width, height, TextureFormat.RGB24, false);
        var target = new RenderTexture(width, height, 24);
        var previousTarget = RenderTexture.active;
        try
        {
            const byte stroke = 28;
            var pixels = new Color32[source.width * source.height];
            for (int y = 0; y < source.height; y++)
            for (int x = 0; x < source.width; x++)
                pixels[y * source.width + x] = x < 128
                    ? new Color32(0, 0, 0, 255)
                    : x >= 1856 ? new Color32(46, 120, 219, 255)
                    : x >= 256 && x < 768 && x % 32 is 1 or 2 ? new Color32(stroke, stroke, stroke, 255)
                    : new Color32(255, 255, 255, 255);
            source.SetPixels32(pixels);
            source.filterMode = FilterMode.Trilinear;
            source.Apply(true, true);
            var camera = cameraObject.GetComponent<Camera>();
            camera.scene = scene;
            camera.transform.position = new Vector3(0, 0, -2);
            camera.orthographic = true;
            camera.orthographicSize = height * .5f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.magenta;
            camera.targetTexture = target;
            var canvas = screenObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            ((RectTransform)canvas.transform).sizeDelta = new Vector2(width, height);
            var slideObject = new GameObject("Thin strokes", typeof(RectTransform), typeof(RawImage));
            var slide = slideObject.GetComponent<RawImage>();
            slide.transform.SetParent(canvas.transform, false);
            slide.rectTransform.sizeDelta = new Vector2(width, height);
            slide.texture = source;
            Color32[] Render(Material style)
            {
                slide.material = style;
                Canvas.ForceUpdateCanvases();
                RenderTexture.active = previousTarget;
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                return image.GetPixels32();
            }
            var before = Render(baselineMaterial);
            var after = Render(publishedMaterial);
            int row = height / 2 * width;
            float StrokeLevel(Color32[] result)
            {
                int total = 0;
                for (int x = 64; x < 192; x += 8) total += result[row + x].r;
                return total / 16f;
            }
            float oldLevel = StrokeLevel(before), newLevel = StrokeLevel(after);
            Check(oldLevel - newLevel >= 18f, $"Thin lettering did not gain enough contrast: {oldLevel:F0} -> {newLevel:F0}.");
            Check(after[row + 16].r <= 2 && after[row + 310].r >= 253, "Ink filter must preserve solid black and white.");
            Check(before[row + 490].Equals(after[row + 490]), "Ink filter must preserve a flat saturated color.");
            return $"Presenter thin strokes, GPU-rendered 8-bit gray: {oldLevel:F1} -> {newLevel:F1}; black, white and blue swatches preserved.\n";
        }
        finally
        {
            RenderTexture.active = previousTarget;
            cameraObject.GetComponent<Camera>().targetTexture = null;
            EditorSceneManager.ClosePreviewScene(scene);
            UnityEngine.Object.DestroyImmediate(target);
            UnityEngine.Object.DestroyImmediate(image);
            UnityEngine.Object.DestroyImmediate(source);
            UnityEngine.Object.DestroyImmediate(baselineMaterial);
        }
    }
}
