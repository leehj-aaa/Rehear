using System;
using System.IO;
using System.Linq;
using System.Text;
using CurvedUI;
using CurvedUI.Core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[InitializeOnLoad]
internal static class RehearCurvedUIAudit
{
    public static void VerifyPresenterDistance()
    {
        var report = new StringBuilder();
        foreach (var name in new[] { "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            var scene = EditorSceneManager.OpenPreviewScene("Assets/01_Scene/" + name + ".unity");
            try
            {
                var roots = scene.GetRootGameObjects();
                var origin = roots.SelectMany(r => r.GetComponentsInChildren<Unity.XR.CoreUtils.XROrigin>(true)).Single();
                var manager = roots.SelectMany(r => r.GetComponentsInChildren<PresentationManager>(true)).Single();
                var toggle = roots.SelectMany(r => r.GetComponentsInChildren<PodiumScriptToggle>(true)).Single();
                var prompter = (RectTransform)toggle.scriptPanel.transform;
                var podium = prompter.GetComponentInParent<MeshCollider>();
                var body = origin.GetComponent<CharacterController>();
                Canvas.ForceUpdateCanvases();
                var spawn = origin.transform.position;
                var before = new Vector3(33.765f, spawn.y, -15.170f);
                var center = prompter.TransformPoint(prompter.rect.center);
                float oldDistance = Vector3.ProjectOnPlane(center - before, Vector3.up).magnitude;
                float newDistance = Vector3.ProjectOnPlane(center - spawn, Vector3.up).magnitude;
                if (Mathf.Abs(oldDistance - newDistance - .18f) > .01f)
                    throw new InvalidOperationException($"Unexpected prompter distance: {oldDistance:F3}m -> {newDistance:F3}m.");
                if (!body || Mathf.Abs(body.radius - .08f) > .001f || Mathf.Abs(body.skinWidth - .02f) > .001f ||
                    Mathf.Abs(body.height - 1.45f) > .001f || Mathf.Abs(origin.CameraYOffset - 1.45f) > .001f)
                    throw new InvalidOperationException("Presenter capsule or camera height does not match the authored scene.");
                var capsuleCenter = origin.transform.TransformPoint(body.center);
                float bodyGap = Vector3.ProjectOnPlane(capsuleCenter - podium.bounds.ClosestPoint(capsuleCenter), Vector3.up).magnitude - body.radius;
                if (bodyGap <= 0f)
                    throw new InvalidOperationException("The presenter capsule overlaps the podium footprint.");

                // A preview scene has no tracked HMD pose. Use the scene's calibrated eye height.
                var eye = spawn + Vector3.up * origin.CameraYOffset;
                var eyes = new[] { eye - Vector3.up * .10f, eye, eye + Vector3.up * .10f };
                var podiumMesh = podium.GetComponent<MeshFilter>().sharedMesh;
                foreach (var surface in new[] { prompter, manager.deskScreen.rectTransform })
                {
                    if (Vector3.Dot(surface.position - eye, origin.Camera.transform.forward) <= 0f)
                        throw new InvalidOperationException($"{surface.name} is behind the player.");
                    // The visual mesh includes the recessed face that the convex collider bridges.
                    RehearCounterReadingAngleSetup.ValidateVisibility(podium.gameObject, podiumMesh,
                        surface, eyes, surface == prompter ? .10f : 0f);
                }
                report.AppendLine($"{name}: prompter {oldDistance:F3}m -> {newDistance:F3}m; capsule diameter {body.radius * 2:F3}m; podium clearance {bodyGap:F3}m; clear prompter and slide sightlines at three eye heights.");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
        File.WriteAllText("Temp/RehearPresenterDistance.txt", report.AppendLine("PASS").ToString());
    }

    static RehearCurvedUIAudit() { EditorApplication.update += Poll; }
    static void Poll()
    {
        const string request = "Temp/RehearCurvedUIAudit.request";
        if (!File.Exists(request) || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        var command = File.ReadAllText(request).Trim();
        File.Delete(request);
        try
        {
            var report = new StringBuilder();
            if (command == "presenter-distance")
            {
                VerifyPresenterDistance();
                return;
            }
            if (command == "trigger")
            {
                CheckTriggerTargets(report);
                File.WriteAllText("Temp/RehearCurvedUIAudit.txt", report.ToString());
                return;
            }
            if (command == "tutorial-triggers")
            {
                CheckTutorialTriggers(report);
                File.WriteAllText("Temp/RehearTutorialTriggerAudit.txt", report.ToString());
                return;
            }
            if (command == "slide-laser")
            {
                CheckSlideLaser(report);
                File.WriteAllText("Temp/RehearSlideLaserAudit.txt", report.ToString());
                return;
            }
            if (command == "signage" || command == "signage-size-220")
            {
                var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
                if (command == "signage-size-220")
                {
                    var settings = new SerializedObject(controller);
                    settings.FindProperty("startPromptFontSize").floatValue = 220f;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                }
                var method = typeof(PresentationController).GetMethod("UpdateTimerDisplay", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                var temporary = new GameObject("Signage validation");
                temporary.SetActive(false);
                try
                {
                    var test = temporary.AddComponent<PresentationController>();
                    var labelObject = new GameObject("Label", typeof(RectTransform));
                    labelObject.transform.SetParent(temporary.transform);
                    test.timerText = labelObject.AddComponent<TMPro.TextMeshProUGUI>();
                    test.qaManager = temporary.AddComponent<QuestionAnswerManager>();
                    method.Invoke(test, null);
                    if (test.timerText.text != "발표 시작하기") throw new Exception("Waiting label failed");
                    typeof(PresentationController).GetField("hasStarted", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(test, true);
                    method.Invoke(test, null);
                    if (test.timerText.text != "01:00") throw new Exception("Timer label failed: " + test.timerText.text);
                    typeof(QuestionAnswerManager).GetProperty("IsQAPhaseActive").GetSetMethod(true).Invoke(test.qaManager, new object[] { true });
                    method.Invoke(test, null);
                    if (test.timerText.text != "Q&A") throw new Exception("QA label failed");
                }
                finally { UnityEngine.Object.DestroyImmediate(temporary); }
                method.Invoke(controller, null);
                controller.timerText.ForceMeshUpdate();
                if (controller.timerText.isTextOverflowing) throw new Exception("Wall label overflows its rectangle.");
                report.AppendLine($"Wall label size={controller.timerText.fontSize}, max={controller.timerText.fontSizeMax}, lines={controller.timerText.textInfo.lineCount}");
                EditorUtility.SetDirty(controller);
                EditorUtility.SetDirty(controller.timerText);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(controller.gameObject.scene);
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(controller.gameObject.scene);
                report.AppendLine("PASS: waiting / running / Q&A labels; current waiting label saved.");
            }
            foreach (var b in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                if (b && (b.GetType().Name.Contains("ControllerInputActionManager") || b.GetType().Name == "OVRCameraRig"))
                    report.AppendLine($"Rig {b.name}: {b.GetType().AssemblyQualifiedName}");
            if (command == "fix")
            {
                if (EditorApplication.isPlaying) throw new Exception("Edit mode required.");
                typeof(RehearCurvedUISetup).GetMethod("ConfigureEventSystem", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null);
                var input = UnityEngine.Object.FindFirstObjectByType<CurvedUIInputModule>();
                var serializedInput = new SerializedObject(input);
                serializedInput.FindProperty("mainEventCamera").objectReferenceValue = Camera.main;
                serializedInput.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(input);
                var xr = new SerializedObject(input).FindProperty("unityXRControlMethod");
                foreach (var name in new[] { "rightController", "leftController", "rightClickActionReference", "leftClickActionReference" })
                    if (!xr.FindPropertyRelative(name).objectReferenceValue) throw new Exception("Missing " + name);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(input.gameObject.scene);
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(input.gameObject.scene);
                report.AppendLine("PASS: Unity XR controllers, UI Press actions and event camera assigned; scene saved.");
            }
            report.AppendLine("Selection: " + Selection.activeGameObject);
            foreach (var e in UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                report.AppendLine($"EventSystem {e.name}: {e.GetType()} active={e.isActiveAndEnabled}");
            foreach (var m in UnityEngine.Object.FindObjectsByType<CurvedUIInputModule>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                report.AppendLine($"Input {m.name}: active={m.isActiveAndEnabled} camera={m.EventCamera} mask={m.RaycastLayerMask.value} settings={EditorJsonUtility.ToJson(m)}");
            foreach (var c in UnityEngine.Object.FindObjectsByType<CurvedUISettings>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!c.gameObject.scene.IsValid()) continue;
                var canvas = c.GetComponent<Canvas>();
                report.AppendLine($"Canvas {c.name} active={c.isActiveAndEnabled} layer={c.gameObject.layer} angle={c.Angle} interact={c.Interactable} camera={canvas.worldCamera} parentCanvas={c.transform.parent?.GetComponentInParent<Canvas>()}");
                foreach (var s in c.GetComponentsInChildren<UnityEngine.UI.Selectable>(true))
                {
                    var p = c.transform.InverseTransformPoint(s.transform.position);
                    if (Mathf.Abs(p.z) > .001f || !((RectTransform)c.transform).rect.Contains(p))
                        report.AppendLine($"  INVALID selectable {s.name}: {p}");
                }
            }
            File.WriteAllText("Temp/RehearCurvedUIAudit.txt", report.ToString());
        }
        catch (Exception e) { File.WriteAllText("Temp/RehearCurvedUIAudit.txt", e.ToString()); }
    }

    static void CheckTutorialTriggers(StringBuilder report)
    {
        const System.Reflection.BindingFlags privateInstance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var instance = typeof(CurvedUIInputModule).GetField("_instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        var oldModule = instance.GetValue(null);
        var scene = EditorSceneManager.OpenPreviewScene("Assets/01_Scene/Scene_00_5_Tutorial.unity");
        var target = new RenderTexture(320, 320, 16) { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            T[] All<T>() where T : Component => scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<T>(true)).ToArray();
            var module = All<CurvedUIInputModule>().Single();
            var system = module.GetComponent<EventSystem>();
            instance.SetValue(null, module);
            var settings = new SerializedObject(module).FindProperty("unityXRControlMethod");
            if (CurvedUIInputModule.ActiveControlMethod != ControlMethod.UNITY_XR ||
                !settings.FindPropertyRelative("rightController").objectReferenceValue ||
                !settings.FindPropertyRelative("rightClickActionReference").objectReferenceValue)
                throw new InvalidOperationException("Tutorial right-trigger input is not configured.");
            var view = All<TutorialFigmaView>().Single();
            var controller = All<PresentationController>().Single();
            var guide = All<TutorialControlGuideView>().Single();
            var script = All<PodiumScriptToggle>().Single();
            var probe = new GameObject("Tutorial controller ray") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(probe, scene);
            module.PointerTransformOverride = probe.transform;
            var camera = All<Camera>().First(c => c.CompareTag("MainCamera"));
            camera.targetTexture = target;
            camera.cullingMask = module.RaycastLayerMask;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            var raycasters = new System.Collections.Generic.HashSet<CurvedUIRaycaster>();
            var hits = new System.Collections.Generic.List<RaycastResult>();
            var data = new PointerEventData(system);
            var resolve = typeof(CurvedUIInputModule).GetMethod("ResolveRaycast", privateInstance);
            int passed = 0, failed = 0;
            bool checkedLine = false;

            void Check(Button button)
            {
                if (!button) return;
                var canvas = button.GetComponentInParent<CurvedUISettings>();
                if (!button.isActiveAndEnabled || !button.IsInteractable() || !canvas ||
                    !button.targetGraphic || !button.targetGraphic.raycastTarget)
                {
                    report.AppendLine("FAIL setup " + button.name); failed++; return;
                }
                var raycaster = canvas.GetComponent<CurvedUIRaycaster>();
                if (!raycaster) raycaster = canvas.gameObject.AddComponent<CurvedUIRaycaster>();
                if (raycasters.Add(raycaster))
                {
                    canvas.GetComponent<Canvas>().worldCamera = camera;
                    typeof(CurvedUISettings).GetMethod("Awake", privateInstance).Invoke(canvas, null);
                    typeof(CurvedUIRaycaster).GetMethod("Awake", privateInstance).Invoke(raycaster, null);
                    typeof(CurvedUIRaycaster).GetMethod("Start", privateInstance).Invoke(raycaster, null);
                }
                Canvas.ForceUpdateCanvases();
                camera.Render();
                Physics.SyncTransforms();
                var rect = button.targetGraphic.rectTransform;
                var bounds = rect.rect;
                var padding = button.targetGraphic.raycastPadding;
                var samples = new[] { bounds.center,
                    new Vector2(bounds.xMin + bounds.width * .15f, bounds.center.y),
                    new Vector2(bounds.xMax - bounds.width * .15f, bounds.center.y),
                    new Vector2(bounds.center.x, bounds.yMax - padding.w * .25f),
                    new Vector2(bounds.center.x, bounds.yMin + padding.y * .25f) };
                int count = 0;
                foreach (var sample in samples)
                {
                    var flat = rect.TransformPoint(sample);
                    var point = Mathf.Abs(canvas.Angle) <= 1 ? flat :
                        canvas.CanvasToCurvedCanvas(canvas.transform.InverseTransformPoint(flat));
                    probe.transform.SetPositionAndRotation(camera.transform.position + camera.transform.right * .18f - Vector3.up * .23f,
                        Quaternion.identity);
                    probe.transform.rotation = Quaternion.LookRotation(point - probe.transform.position);
                    hits.Clear();
                    raycaster.Raycast(data, hits);
                    var result = (RaycastResult)resolve.Invoke(module, new object[] { hits });
                    var first = result.gameObject;
                    if (first && first.GetComponentInParent<Button>() == button)
                    {
                        count++;
                        if (!checkedLine)
                        {
                            CheckTutorialRayVisual(report, module, data, probe.transform, result,
                                ((Component)settings.FindPropertyRelative("rightController").objectReferenceValue).transform);
                            checkedLine = true;
                        }
                    }
                    else report.AppendLine($"  miss {button.name} at {sample}, hit={first?.name ?? "none"}");
                }
                if (count == samples.Length && button.onClick.GetPersistentEventCount() > 0 &&
                    button.onClick.GetPersistentTarget(0)) passed++;
                else failed++;
                report.AppendLine($"{button.name}: {count}/{samples.Length} aims, action={button.onClick.GetPersistentMethodName(0)}");
            }

            controller.pausePanel.SetActive(false);
            guide.Hide();
            for (int step = 0; step < view.steps.Length; step++)
            {
                view.Show(step);
                Check(view.primaryButtons[step]);
                Check(view.secondaryButtons[step]);
            }
            view.Show(7);
            foreach (var button in view.steps[7].GetComponentsInChildren<Button>().Where(b => b.name == "Stop" || b.name == "Restart"))
                Check(button);
            view.Show(-1);
            var toggle = script.label.GetComponentInParent<Button>(true);
            toggle.gameObject.SetActive(true);
            Check(toggle);
            report.AppendLine($"Tutorial XR buttons: {passed} passed, {failed} failed. The demonstration advances automatically.");
        }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
            UnityEngine.Object.DestroyImmediate(target);
            instance.SetValue(null, oldModule);
        }
    }

    static void CheckTutorialRayVisual(StringBuilder report, CurvedUIInputModule module, PointerEventData data,
        Transform stabilizedOrigin, RaycastResult hit, Transform controller)
    {
        const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var interactor = controller.GetComponentInChildren<UnityEngine.XR.Interaction.Toolkit.Interactors.NearFarInteractor>(true);
        var visual = interactor.gameObject.GetComponent<RehearUIReticle>();
        if (!visual) visual = interactor.gameObject.AddComponent<RehearUIReticle>();
        var curveVisual = interactor.GetComponentInChildren<UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals.CurveVisualController>(true);
        for (var t = curveVisual.transform; t; t = t.parent)
            t.gameObject.SetActive(true);
        // Mirror XRI's stabilized anchor, which is outside the hand's interaction group.
        stabilizedOrigin.SetParent(controller.root, true);
        var type = typeof(RehearUIReticle);
        var lineField = type.GetField("uiLine", instance);
        var method = type.GetMethod("UpdateCurvedUIRay", instance);
        var stored = typeof(CurvedUIInputModule).GetField("_storedData", instance);
        var sampleRay = typeof(CurvedUIInputModule).GetProperty(nameof(CurvedUIInputModule.CurrentPointerRay));
        var previous = stored.GetValue(module);
        try
        {
            type.GetMethod("Awake", instance).Invoke(visual, null);
            type.GetField("showAimGuide", instance).SetValue(visual, true);
            stored.SetValue(module, new PointerInputModule.MouseButtonEventData { buttonData = data });
            data.pointerCurrentRaycast = hit;
            var ray = module.GetEventRay();
            sampleRay.SetValue(module, ray);
            var args = new object[] { module, stabilizedOrigin, null, null };
            if (!(bool)method.Invoke(visual, args)) throw new Exception("Stabilized XR ray failed to show its UI hit.");
            var line = (LineRenderer)lineField.GetValue(visual);
            if (!line || !line.enabled || Vector3.Distance(line.GetPosition(0), ray.origin) > .0001f ||
                Vector3.Distance(line.GetPosition(1), hit.worldPosition) > .0001f)
                throw new Exception("Tutorial line endpoints did not match the input ray and button hit.");

            data.pointerCurrentRaycast = default;
            var miss = new Ray(ray.origin + Vector3.up * 1000f, Vector3.up);
            sampleRay.SetValue(module, miss);
            if ((bool)method.Invoke(visual, args) || !line.enabled ||
                Vector3.Distance(line.GetPosition(1), miss.GetPoint(curveVisual.maxVisualCurveDistance)) > .0001f)
                throw new Exception("Tutorial aim guide dropped or shortened on an unobstructed miss.");
            report.AppendLine($"PASS: rig-level stabilized origin, exact button endpoint, and {curveVisual.maxVisualCurveDistance:g} m guide on a clear miss.");
        }
        finally
        {
            data.pointerCurrentRaycast = default;
            stored.SetValue(module, previous);
            var line = (LineRenderer)lineField.GetValue(visual);
            if (line) UnityEngine.Object.DestroyImmediate(line.gameObject);
            var material = (Material)type.GetField("pointerMaterial", instance).GetValue(visual);
            if (material) UnityEngine.Object.DestroyImmediate(material);
        }
    }

    static void CheckSlideLaser(StringBuilder report)
    {
        const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        foreach (var sceneName in new[] { "Scene_00_5_Tutorial", "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            var scene = EditorSceneManager.OpenPreviewScene($"Assets/01_Scene/{sceneName}.unity");
            try
            {
                var manager = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PresentationManager>(true)).Single();
                var desk = manager.deskScreen;
                var wall = manager.slideScreen;
                desk.texture = wall.texture = Texture2D.whiteTexture;
                Canvas.ForceUpdateCanvases();
                var laser = (Component)typeof(PresentationManager).GetMethod("GetSlideLaser", instance).Invoke(manager, null);
                var type = laser.GetType();
                var update = type.GetMethod("UpdateAim", instance);
                var deskRect = desk.rectTransform;
                var wallRect = wall.rectTransform;
                var origin = deskRect.TransformPoint(deskRect.rect.center) - deskRect.forward;
                var camera = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>(true))
                    .Single(candidate => candidate.CompareTag("MainCamera"));
                Transform deskDot = null, wallDot = null;
                try
                {
                    foreach (var focus in new[] { new Vector2(.17f, .24f), new Vector2(.53f, .50f), new Vector2(.79f, .81f) })
                    {
                        var expectedDesk = deskRect.TransformPoint(Rect.NormalizedToPoint(deskRect.rect, focus));
                        var expectedWall = wallRect.TransformPoint(Rect.NormalizedToPoint(wallRect.rect, focus));
                        update.Invoke(laser, new object[] { new Ray(origin, expectedDesk - origin), default(RaycastResult) });
                        deskDot = deskRect.Find("Slide Laser Dot");
                        wallDot = wallRect.Find("Slide Laser Dot");
                        if (!deskDot || !wallDot || !deskDot.gameObject.activeSelf || !wallDot.gameObject.activeSelf ||
                            Vector3.Distance(deskDot.position, expectedDesk) > .001f ||
                            Vector3.Distance(wallDot.position, expectedWall) > .001f)
                            throw new InvalidOperationException($"{sceneName}: laser positions diverged at {focus}.");
                    }
                    update.Invoke(laser, new object[] { new Ray(origin, -deskRect.forward), default(RaycastResult) });
                    if (deskDot.gameObject.activeSelf || wallDot.gameObject.activeSelf)
                        throw new InvalidOperationException($"{sceneName}: laser dots stayed visible after a miss.");
                    var hand = camera.transform.position + camera.transform.right * .18f - Vector3.up * .24f;
                    var rear = wallRect.TransformPoint(wallRect.rect.center);
                    update.Invoke(laser, new object[] { new Ray(hand, rear - hand), default(RaycastResult) });
                    if (deskDot.gameObject.activeSelf || wallDot.gameObject.activeSelf)
                        throw new InvalidOperationException($"{sceneName}: aiming at the wall activated the laser.");
                    var heldAim = type.GetMethod("UpdateHeldAim", instance);
                    var centerRay = new Ray(origin, deskRect.TransformPoint(deskRect.rect.center) - origin);
                    foreach (var buttons in new[] { (true, false), (false, true), (true, true), (false, false) })
                    {
                        heldAim.Invoke(laser, new object[] { buttons.Item1, buttons.Item2, centerRay, default(RaycastResult) });
                        if (deskDot.gameObject.activeSelf != (buttons.Item1 || buttons.Item2) ||
                            wallDot.gameObject.activeSelf != deskDot.gameObject.activeSelf)
                            throw new InvalidOperationException($"{sceneName}: laser dots did not follow the held buttons.");
                    }
                    if (sceneName == "Scene_00_5_Tutorial")
                    {
                        var tutorial = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<TutorialManager>(true)).Single();
                        var tutorialType = typeof(TutorialManager);
                        tutorialType.GetField("slideLaser", instance).SetValue(tutorial, laser);
                        tutorialType.GetField("practiceAudioSource", instance).SetValue(tutorial, null);
                        var frontClip = (AudioClip)tutorialType.GetField("laserPracticeTts", instance).GetValue(tutorial);
                        var rearClip = (AudioClip)tutorialType.GetField("rearLaserConfirmationTts", instance).GetValue(tutorial);
                        if (!frontClip || !rearClip || frontClip == rearClip || frontClip.length < 4f || rearClip.length < 4f)
                            throw new InvalidOperationException("Tutorial is missing the two laser narration clips.");
                        tutorialType.GetField("tutorialTtsAudioSource", instance).SetValue(tutorial, null);
                        var stepField = tutorialType.GetField("currentStep", instance);
                        string Step() => stepField.GetValue(tutorial).ToString();
                        type.GetProperty("AllowAim", instance).SetValue(laser,
                            (Func<bool>)(() => Step() is "LaserPractice" or "ConfirmRearLaser"));
                        var completeSlide = tutorialType.GetMethod("ProcessSlideCompletion", instance);
                        var pending = tutorialType.GetField("slideCompletionPending", instance);
                        stepField.SetValue(tutorial, Enum.Parse(stepField.FieldType, "SlidePractice"));
                        pending.SetValue(tutorial, true);
                        completeSlide.Invoke(tutorial, new object[] { 1f });
                        if (Step() != "RearSlidePractice") throw new InvalidOperationException("Rear joystick practice must precede laser practice.");
                        pending.SetValue(tutorial, true);
                        completeSlide.Invoke(tutorial, new object[] { 1f });
                        if (Step() != "LaserPractice") throw new InvalidOperationException("Laser practice must follow both joystick steps.");
                        var guide = (TutorialControlGuideView)tutorialType.GetField("controlGuide", instance).GetValue(tutorial);
                        CheckLaserGuideText(guide.description);
                        var controller = (Quest3TutorialControllerVisual)tutorialType.GetField("controllerVisual", instance).GetValue(tutorial);
                        var controllerType = typeof(Quest3TutorialControllerVisual);
                        var surface = (SkinnedMeshRenderer)controllerType.GetField("bodySurface", instance).GetValue(controller);
                        var blue = (Material)controllerType.GetField("runtimeHighlight", instance).GetValue(controller);
                        if (!surface || surface.sharedMesh.GetIndexCount(4) == 0 || surface.sharedMaterials[4] != blue ||
                            surface.sharedMaterials.Take(4).Any(material => material == blue))
                            throw new InvalidOperationException("Laser practice did not highlight the native B button.");
                        report.AppendLine($"PASS laser cue uses only the native B button ({surface.sharedMesh.GetIndexCount(4) / 3} triangles).");

                        void AimAt(float x)
                        {
                            var deskPoint = deskRect.TransformPoint(Rect.NormalizedToPoint(deskRect.rect, new Vector2(x, .5f)));
                            update.Invoke(laser, new object[] { new Ray(origin, deskPoint - origin), default(RaycastResult) });
                        }
                        AimAt(.36f);
                        tutorialType.GetMethod("UpdateLaserPractice", instance).Invoke(tutorial, new object[] { .8f });
                        CheckLaserGuideText(guide.description);
                        if (Step() != "ConfirmRearLaser" || !guide.gameObject.activeInHierarchy ||
                            !guide.description.text.Contains("손목") || !wallDot.gameObject.activeSelf)
                            throw new InvalidOperationException("The tutorial did not prompt for live laser movement while viewing the rear screen.");

                        void CheckRear() => tutorialType.GetMethod("UpdateRearLaserConfirmation", instance).Invoke(tutorial, null);
                        camera.transform.rotation = Quaternion.LookRotation(camera.transform.position - rear);
                        AimAt(.62f);
                        CheckRear();
                        if (Step() != "ConfirmRearLaser") throw new InvalidOperationException("Movement outside the rear view advanced the tutorial.");
                        camera.transform.rotation = Quaternion.LookRotation(rear - camera.transform.position);
                        AimAt(.36f);
                        var spot = wallDot.position;
                        CheckRear();
                        CheckRear();
                        if (Step() != "ConfirmRearLaser") throw new InvalidOperationException("A still dot advanced the tutorial.");
                        AimAt(.40f);
                        CheckRear();
                        CheckRear();
                        if (Step() != "ConfirmRearLaser") throw new InvalidOperationException("A small aiming wobble advanced the tutorial.");
                        update.Invoke(laser, new object[] { new Ray(hand, rear - hand), default(RaycastResult) });
                        CheckRear();
                        if (wallDot.gameObject.activeSelf || Step() != "ConfirmRearLaser")
                            throw new InvalidOperationException("Direct wall aim counted as a live laser hit.");
                        AimAt(.36f);
                        CheckRear();
                        AimAt(.64f);
                        CheckRear();
                        CheckRear();
                        if (Vector3.Distance(wallDot.position, spot) < .01f || Step() != "PausePractice")
                            throw new InvalidOperationException("Moving the live rear dot did not advance to grip practice.");
                        report.AppendLine($"PASS both joystick steps precede laser practice; narration {frontClip.length:F1}s/{rearClip.length:F1}s; real rear-dot movement unlocks grip.");
                    }
                    report.AppendLine($"PASS {sceneName}: both dots match three slide positions and stay off when aimed at the rear wall.");

                    if (sceneName != "Scene_00_5_Tutorial")
                    {
                        var largeSlide = new Texture2D(2049, 128, TextureFormat.RGBA32, false);
                        try
                        {
                            typeof(PresentationManager).GetMethod("ShowPracticeSlide", instance).Invoke(manager, new object[] { largeSlide });
                            if (!(wall.texture is RenderTexture reduced) || reduced.width != 2048 || desk.texture != largeSlide)
                                throw new InvalidOperationException($"{sceneName}: the test slide did not use the reduced rear copy.");

                            var uv = desk.uvRect;
                            if (uv.height <= 1f) throw new InvalidOperationException("Wide slide was stretched on the desk.");
                            var margin = deskRect.TransformPoint(Rect.NormalizedToPoint(deskRect.rect, new Vector2(.5f, .03f)));
                            update.Invoke(laser, new object[] { new Ray(origin, margin - origin), default(RaycastResult) });
                            if (deskDot.gameObject.activeSelf || wallDot.gameObject.activeSelf)
                                throw new InvalidOperationException("Laser appeared in the desk slide margin.");
                            var center = deskRect.TransformPoint(deskRect.rect.center);
                            var aim = new Ray(origin, center - origin);
                            update.Invoke(laser, new object[] { aim, default(RaycastResult) });
                            if (!deskDot.gameObject.activeSelf || !wallDot.gameObject.activeSelf ||
                                Vector3.Distance(wallDot.position, wallRect.TransformPoint(wallRect.rect.center)) > .001f)
                                throw new InvalidOperationException($"{sceneName}: reduced rear slide hid or displaced the laser.");

                            wall.texture = Texture2D.blackTexture;
                            update.Invoke(laser, new object[] { aim, default(RaycastResult) });
                            if (deskDot.gameObject.activeSelf || wallDot.gameObject.activeSelf)
                                throw new InvalidOperationException($"{sceneName}: unrelated slide textures activated the laser.");
                            report.AppendLine($"PASS {sceneName}: reduced rear copy matches the large desk slide; unrelated textures hide the dots.");
                        }
                        finally { UnityEngine.Object.DestroyImmediate(largeSlide); }
                    }
                }
                finally
                {
                    if (deskDot) UnityEngine.Object.DestroyImmediate(deskDot.gameObject);
                    if (wallDot) UnityEngine.Object.DestroyImmediate(wallDot.gameObject);
                    var dotTexture = (Texture2D)type.GetField("dotTexture", instance).GetValue(laser);
                    if (dotTexture) UnityEngine.Object.DestroyImmediate(dotTexture);
                }
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }

    static void CheckLaserGuideText(TMPro.TMP_Text description)
    {
        if (!description.text.Contains("B 버튼"))
            throw new InvalidOperationException("Tutorial laser instructions do not name the B button.");
        var textSize = description.GetPreferredValues(description.text);
        var textArea = description.rectTransform.rect.size;
        if (textSize.x > textArea.x || textSize.y > textArea.y)
            throw new InvalidOperationException($"Tutorial laser instructions exceed their text area: {textSize} / {textArea}.");
    }

    static void CheckTriggerTargets(StringBuilder report)
    {
        const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var system = EventSystem.current;
        var module = CurvedUIInputModule.Instance;
        var controller = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
        var button = controller.endPresentationButton;
        var canvas = button.GetComponent<Canvas>();
        var raycaster = button.GetComponent<CurvedUIRaycaster>();
        var rect = (RectTransform)button.transform;
        var oldPointer = module.PointerTransformOverride;
        var oldActive = button.gameObject.activeSelf;
        var probe = new GameObject("Trigger ray test") { hideFlags = HideFlags.HideAndDontSave };
        var results = new System.Collections.Generic.List<RaycastResult>();
        var eventData = new PointerEventData(system);
        try
        {
            module.PointerTransformOverride = probe.transform;
            button.gameObject.SetActive(true);
            typeof(CurvedUIRaycaster).GetMethod("Awake", instance).Invoke(raycaster, null);
            Canvas.ForceUpdateCanvases();
            if (rect.rect.width < 249f || rect.rect.height < 95f)
                throw new Exception("Saved finish button is too small: " + rect.rect.size);
            var slide = UnityEngine.Object.FindFirstObjectByType<PresentationManager>().deskScreen.rectTransform;
            var slideCorners = new Vector3[4];
            var buttonCorners = new Vector3[4];
            slide.GetWorldCorners(slideCorners);
            rect.GetWorldCorners(buttonCorners);
            var expected = slideCorners[1] + slide.up * .031f;
            if (Vector3.Distance(expected, buttonCorners[0]) > .0005f)
                throw new Exception("Saved finish button is misaligned: " + (buttonCorners[0] - expected).ToString("F5"));
            if (button.GetComponentInChildren<TMPro.TMP_Text>().text != "발표 종료하기")
                throw new Exception("Saved finish button label is not Korean.");
            report.AppendLine("PASS: finish button left-aligned with desk slide, 31 mm gap, Korean label.");
            CurvedUIRaycaster.WidenButtonHitArea(button);
            var camera = canvas.worldCamera ? canvas.worldCamera : Camera.main;
            probe.transform.position = camera.transform.position - Vector3.up * .2f;
            float oneCentimeter = .01f / Mathf.Abs(rect.lossyScale.y);
            void CheckAim(Vector2 local, bool expected)
            {
                var world = rect.TransformPoint(local);
                probe.transform.rotation = Quaternion.LookRotation(world - probe.transform.position);
                results.Clear();
                raycaster.Raycast(eventData, results);
                if (results.Any(r => r.gameObject == button.targetGraphic.gameObject) != expected)
                    throw new Exception($"Finish ray at {local} did not match expected hit={expected}.");
            }
            CheckAim(rect.rect.center, true);
            CheckAim(new Vector2(rect.rect.center.x, rect.rect.yMax + oneCentimeter), true);
            CheckAim(new Vector2(rect.rect.center.x, rect.rect.yMin - oneCentimeter), true);
            CheckAim(new Vector2(rect.rect.center.x, rect.rect.yMax + 3 * oneCentimeter), false);
            report.AppendLine("PASS: finish button 250 x 96, center and 10 mm outside top/bottom hit, 30 mm outside misses.");
        }
        finally
        {
            module.PointerTransformOverride = oldPointer;
            button.gameObject.SetActive(oldActive);
            UnityEngine.Object.DestroyImmediate(probe);
        }
    }
}
