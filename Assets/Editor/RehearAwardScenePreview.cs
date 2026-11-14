using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

[InitializeOnLoad]
internal static class RehearAwardScenePreview
{
    const string ScenePath = "Assets/01_Scene/Scene_02_Presentation.unity";
    const string RequestPath = "Temp/RehearAwardScenePreview.request";
    const string ReportPath = "Temp/RehearAwardScenePreview.txt";
    const float FieldOfView = 65f;
    static readonly List<Action> Restore = new();
    static GameObject stage;
    static Camera sourceCamera;
    static Vector3 eye;
    static Quaternion viewRotation;

    static RehearAwardScenePreview()
    {
        EditorApplication.update += Poll;
        AssemblyReloadEvents.beforeAssemblyReload += Clear;
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.ExitingEditMode) Clear();
        };
    }

    static void Poll()
    {
        if (AssetDatabase.IsAssetImportWorkerProcess() || EditorApplication.isCompiling ||
            EditorApplication.isUpdating || !File.Exists(RequestPath)) return;
        try
        {
            string request = File.ReadAllText(RequestPath).Trim();
            File.Delete(RequestPath);
            if (request == "stage") Show();
            else if (request == "capture") Capture();
        }
        catch (Exception exception)
        {
            File.WriteAllText(ReportPath, exception.ToString());
            Debug.LogException(exception);
        }
    }

    [MenuItem("Rehear/iF Award/Stage first-page Scene view")]
    static void Show()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath || EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Open Scene_02_Presentation in Edit mode.");

        Clear();
        try
        {
            var controller = Find<PresentationController>(scene).Single();
            var presentation = Find<PresentationManager>(scene).Single();
            var bindings = Find<PresentationAudienceBindings>(scene).Single();
            sourceCamera = bindings.presenterTarget.GetComponent<Camera>();
            var slide = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/PDF/1.png");
            if (!sourceCamera || !slide || !controller.scriptPanel)
                throw new InvalidOperationException("The presenter camera, slide or notes are missing.");

            var members = bindings.seating.members.Where(actor => actor).Distinct().ToArray();
            if (members.Length != 10)
                throw new InvalidOperationException($"Expected ten audience actors, found {members.Length}.");
            foreach (var actor in members) SetActive(actor.gameObject, true);

            foreach (var renderer in sourceCamera.transform.root.GetComponentsInChildren<Renderer>(true))
            {
                bool wasHidden = renderer.forceRenderingOff;
                Restore.Add(() => { if (renderer) renderer.forceRenderingOff = wasHidden; });
                renderer.forceRenderingOff = true;
            }

            SetActive(controller.sessionReady.gameObject, false);
            SetActive(controller.pausePanel, false);
            SetActive(controller.startPresentationButton.gameObject, false);
            SetActive(controller.endPresentationButton.gameObject, true);
            SetActive(controller.scriptPanel, true);
            if (controller.qaManager && controller.qaManager.questionText)
                SetActive(controller.qaManager.questionText.gameObject, false);
            foreach (var panel in Find<Transform>(scene).Where(item => item.name == "Panel_QA" || item.name == "Connection error UI"))
                SetActive(panel.gameObject, false);
            foreach (var screen in new[] { presentation.deskScreen, presentation.slideScreen })
            {
                Texture previousTexture = screen.texture;
                bool wasEnabled = screen.enabled;
                Restore.Add(() => { if (screen) { screen.texture = previousTexture; screen.enabled = wasEnabled; } });
                SetActive(screen.gameObject, true);
                screen.enabled = true;
                screen.texture = slide;
            }
            foreach (var note in controller.scriptPanel.GetComponentsInChildren<TMP_Text>(true))
            {
                int page = note.pageToDisplay;
                Restore.Add(() => { if (note) note.pageToDisplay = page; });
                note.pageToDisplay = 1;
                note.ForceMeshUpdate(true, true);
            }
            foreach (var label in Find<TMP_Text>(scene))
            {
                if (label.transform.IsChildOf(controller.scriptPanel.transform) ||
                    label == controller.sessionReady.presentationTitle ||
                    (controller.qaManager && label == controller.qaManager.questionText)) continue;
                SetText(label, RehearUiLocalization.TranslateToEnglish(label.text));
            }
            var scriptToggle = Find<PodiumScriptToggle>(scene).FirstOrDefault();
            if (scriptToggle && scriptToggle.label) SetText(scriptToggle.label, "Hide script");
            FitEndButton(controller.endPresentationButton);
            SetActive(controller.timerText.gameObject, true);
            EnlargeTimer(controller.timerText);
            RehearUiLocalization.RefreshGeometry();

            var seating = SeatAudience(bindings.seating.seats, members);
            var folded = seating["front_right"];
            var typist = seating["front_left"];
            var keyboard = bindings.seating.seats.Single(seat => seat.SeatId == "front_left").laptopAnchor;
            stage = new GameObject("iF Award 쨌 Page 1 Scene Preview") { tag = "EditorOnly", hideFlags = HideFlags.DontSave };
            SceneManager.MoveGameObjectToScene(stage, scene);
            PlaceTypingLaptop(scene, bindings.seating, keyboard);
            ApplyAudiencePose(folded.transform, "EM_07.closed_posture_negative", .64f);
            ApplyAudiencePose(typist.transform, "ACT_01.laptoptyping", .56f, keyboard);
            ApplyAudiencePose(seating["middle_left"].transform, "AL_01.agreement_nod", .42f);
            ApplyAudiencePose(seating["middle_right"].transform, "EM_02.curious_head_tilt", .62f);
            ApplyAudiencePose(seating["extra_1_left"].transform, "AL_01.active_following", .50f);
            ApplyAudiencePose(seating["extra_1_right"].transform, "BL_02.neutral_gaze_shift", .68f);
            ApplyAudiencePose(seating["extra_2_left"].transform, "CT_02.limited_nod_reserved", .38f);
            ApplyAudiencePose(seating["extra_2_right"].transform, "CT_01.stable_comprehension", .57f);
            ApplyAudiencePose(seating["rear_left"].transform, "EM_01.soft_approval_nod", .46f);
            ApplyAudiencePose(seating["rear_right"].transform, "BL_03.quiet_stable_posture", .31f);

            Vector3 crowdCenter = members.Select(actor => actor.transform.position + Vector3.up * 1.2f)
                .Aggregate(Vector3.zero, (sum, point) => sum + point) / members.Length;
            Vector3 forward = Vector3.ProjectOnPlane(crowdCenter - sourceCamera.transform.position, Vector3.up).normalized;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            eye = sourceCamera.transform.position - forward * .23f - right * .25f + Vector3.up * .17f;
            Vector3 target = crowdCenter + right * .16f - Vector3.up * .16f;
            viewRotation = Quaternion.LookRotation(target - eye);
            Vector3 typingGaze = Vector3.Lerp(keyboard.position, eye, .34f);
            typingGaze.y = keyboard.position.y + .34f;
            int gazes = members.Select((actor, index) => SetAudienceGaze(actor.transform,
                actor == typist ? typingGaze : eye + right * ((index % 3 - 1) * .24f),
                actor == typist ? 1f : .62f + (index % 3) * .13f)).Count(applied => applied);

            PoseLeftGesture(AddHand("Left", .30f, .17f, 1.02f));
            AddControllerGrip(AddHand("Right", .60f, .15f, 1.03f));

            var view = SceneView.lastActiveSceneView ?? EditorWindow.GetWindow<SceneView>();
            view.orthographic = false;
            view.sceneLighting = true;
            view.sceneViewState.fxEnabled = true;
            view.sceneViewState.showImageEffects = true;
            view.drawGizmos = false;
            view.cameraSettings.fieldOfView = FieldOfView;
            float distance = Vector3.Distance(eye, target);
            view.LookAtDirect(target, viewRotation, distance * Mathf.Sin(FieldOfView * Mathf.Deg2Rad / 2));
            Selection.activeObject = null;
            view.Focus();
            view.Repaint();
            SceneView.RepaintAll();
            var koreanLabels = Find<TMP_Text>(scene)
                .Where(label => label.gameObject.activeInHierarchy &&
                    System.Text.RegularExpressions.Regex.IsMatch(label.text ?? "", @"[\uAC00-\uD7A3]"))
                .Select(label => label.name + ": " + label.text.Trim());
            var endLabel = controller.endPresentationButton.GetComponentInChildren<TMP_Text>(true);
            File.WriteAllText(ReportPath, "Visible Korean labels: " + string.Join(" | ", koreanLabels) + "\n");
            File.AppendAllText(ReportPath, $"End button: {endLabel.text}; overflow: {endLabel.isTextOverflowing}; timer size: {controller.timerText.fontSize}.\n");
            File.AppendAllText(ReportPath, $"Staged {gazes}/{members.Length} seated audience poses with gaze targets, front-left typing, front-right folded arms, English slides and script, left open-hand gesture, right controller grip, Scene view effects. Eye {eye}, target {target}.");
        }
        catch
        {
            Clear();
            throw;
        }
    }

    static IEnumerable<T> Find<T>(Scene scene) where T : Component =>
        scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true));

    static void SetActive(GameObject target, bool visible)
    {
        if (!target || target.activeSelf == visible) return;
        bool old = target.activeSelf;
        Restore.Add(() => { if (target) target.SetActive(old); });
        target.SetActive(visible);
    }

    static void SetText(TMP_Text label, string text)
    {
        if (!label || label.text == text) return;
        string previous = label.text;
        Restore.Add(() => { if (label) label.text = previous; });
        label.text = text;
        label.ForceMeshUpdate(true, true);
    }

    static Dictionary<string, Rehear.Evc.Audience.AudienceAgent> SeatAudience(
        AudienceSeat[] seats, Rehear.Evc.Audience.AudienceAgent[] members)
    {
        var available = members.ToList();
        var seating = new Dictionary<string, Rehear.Evc.Audience.AudienceAgent>();
        var seatIds = new[]
        {
            "front_left", "front_right", "middle_left", "middle_right",
            "extra_1_left", "extra_1_right", "extra_2_left", "extra_2_right",
            "rear_left", "rear_right"
        };
        foreach (string seatId in seatIds)
        {
            var seat = seats.Single(candidate => candidate.SeatId == seatId).transform;
            var member = available.OrderBy(gaze => FloorDistance(gaze.transform.position, seat.position)).First();
            available.Remove(member);
            seating.Add(seatId, member);
            var actor = member.transform;
            Vector3 originalPosition = actor.localPosition;
            Quaternion originalRotation = actor.localRotation;
            Restore.Add(() => { if (actor) actor.SetLocalPositionAndRotation(originalPosition, originalRotation); });
            if (member.TryGetComponent<AudienceSeatedPose>(out var pose))
            {
                Quaternion rotation = seat.rotation * pose.facingCorrection;
                Vector3 hipOffset = rotation * Vector3.Scale(pose.localHip, actor.lossyScale);
                actor.SetPositionAndRotation(seat.position - hipOffset, rotation);
            }
            else
            {
                Transform oldSeat = seats.OrderBy(candidate => FloorDistance(actor.position, candidate.transform.position)).First().transform;
                Quaternion change = seat.rotation * Quaternion.Inverse(oldSeat.rotation);
                actor.SetPositionAndRotation(seat.position + change * (actor.position - oldSeat.position), change * actor.rotation);
            }
        }
        return seating;
    }

    static float FloorDistance(Vector3 a, Vector3 b) =>
        (new Vector2(a.x, a.z) - new Vector2(b.x, b.z)).sqrMagnitude;
    static bool SetAudienceGaze(Transform actor, Vector3 target, float weight)
    {
        var gaze = actor.GetComponent<AudienceGazeController>();
        Transform head = null;
        Transform reference = null;
        if (gaze)
        {
            var settings = new SerializedObject(gaze);
            head = settings.FindProperty("headBone").objectReferenceValue as Transform;
            reference = settings.FindProperty("gazeForwardReference").objectReferenceValue as Transform;
        }
        if (!head)
        {
            var animator = actor.GetComponentInChildren<Animator>();
            if (animator && animator.isHuman) head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (!head)
                head = actor.GetComponentsInChildren<Transform>()
                    .FirstOrDefault(bone => bone.name == "head" || bone.name == "DEF-head");
        }
        if (!head) return false;
        Quaternion previousRotation = head.localRotation;
        Restore.Add(() => { if (head) head.localRotation = previousRotation; });
        var direction = (target - head.position).normalized;
        var forward = reference ? reference.forward : actor.forward;
        head.rotation = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(forward, direction), weight) * head.rotation;
        foreach (var skin in actor.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            bool oldUpdate = skin.updateWhenOffscreen;
            bool oldRecalculate = skin.forceMatrixRecalculationPerRender;
            Restore.Add(() =>
            {
                if (!skin) return;
                skin.updateWhenOffscreen = oldUpdate;
                skin.forceMatrixRecalculationPerRender = oldRecalculate;
            });
            skin.updateWhenOffscreen = true;
            skin.forceMatrixRecalculationPerRender = true;
        }
        return true;
    }

    static void PlaceTypingLaptop(Scene scene, AudienceSeating seating, Transform keyboard)
    {
        var laptopGroup = scene.GetRootGameObjects().FirstOrDefault(root => root.name == "Audience Laptops");
        var laptop = laptopGroup ? laptopGroup.transform.Cast<Transform>()
            .Where(item => item.gameObject.activeInHierarchy)
            .OrderBy(item => FloorDistance(item.position, keyboard.position)).FirstOrDefault() : null;
        if (laptop && FloorDistance(laptop.position, keyboard.position) < .45f * .45f)
        {
            Vector3 position = laptop.localPosition;
            Quaternion rotation = laptop.localRotation;
            Restore.Add(() => { if (laptop) laptop.SetLocalPositionAndRotation(position, rotation); });
        }
        else
        {
            var prefab = seating.laptopPrefabs.FirstOrDefault(asset => asset);
            if (!prefab) throw new InvalidOperationException("The audience laptop asset is missing.");
            laptop = Object.Instantiate(prefab, stage.transform).transform;
        }
        laptop.SetPositionAndRotation(keyboard.position, keyboard.rotation);
    }

    static void ApplyAudiencePose(Transform actor, string variation, float phase, Transform keyboard = null)
    {
        var transforms = actor.GetComponentsInChildren<Transform>(true);
        var original = transforms.Select(t => (t, t.localPosition, t.localRotation, t.localScale)).ToArray();
        Restore.Add(() =>
        {
            foreach (var (node, position, rotation, scale) in original)
                if (node) { node.SetLocalPositionAndRotation(position, rotation); node.localScale = scale; }
        });
        var player = actor.GetComponent<AudienceAnimationPlayer>();
        if (!player || !player.SampleEditorPose(variation, phase, keyboard))
            throw new InvalidOperationException($"Cannot sample {variation} on {actor.name}.");
    }

    static void PoseLeftGesture(Transform hand)
    {
        var bones = hand.GetComponentsInChildren<Transform>(true);
        Transform Bone(string name) => bones.Single(bone => bone.name == "L_" + name);
        var wrist = Bone("Wrist");
        var fingers = Bone("MiddleTip").position - wrist.position;
        var palm = Vector3.Cross(Bone("IndexProximal").position - wrist.position,
            Bone("RingProximal").position - wrist.position);
        var rest = Quaternion.LookRotation(fingers, palm);
        var gesture = viewRotation * Quaternion.LookRotation(
            new Vector3(.43f, .42f, .80f), new Vector3(.12f, .88f, -.44f));
        hand.rotation = gesture * Quaternion.Inverse(rest) * hand.rotation;
        foreach (string finger in new[] { "Index", "Middle", "Ring", "Little" })
            BendFinger(bones, "L_", finger, gesture * Vector3.up, 8f, 12f, 5f);
    }

    static Transform AddHand(string side, float viewportX, float viewportY, float depth)
    {
        const string folder = "Assets/Samples/XR Interaction Toolkit/3.4.1/Hands Interaction Demo/Prefabs/";
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(folder + side + "HandQuestVisual.prefab");
        if (!asset) throw new InvalidOperationException(side + " hand visual is missing.");
        var hand = Object.Instantiate(asset, stage.transform);
        hand.name = side + " presenter hand";
        foreach (var behaviour in hand.GetComponentsInChildren<Behaviour>(true)) behaviour.enabled = false;
        foreach (var renderer in hand.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            renderer.gameObject.SetActive(true);
            renderer.enabled = true;
            renderer.updateWhenOffscreen = true;
            renderer.forceMatrixRecalculationPerRender = true;
        }
        hand.transform.rotation = viewRotation * Quaternion.Euler(25, side == "Left" ? 15 : -15, side == "Left" ? -15 : 15);
        float extent = depth * Mathf.Tan(FieldOfView * Mathf.Deg2Rad / 2);
        Vector3 offset = new Vector3((viewportX - .5f) * 2 * extent * (16f / 9f), (viewportY - .5f) * 2 * extent, depth);
        hand.transform.position = eye + viewRotation * offset;
        return hand.transform;
    }

    static void AddControllerGrip(Transform hand)
    {
        const string controllerGuid = "deed68a7fd2e9234899298cf80fae7ad";
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(controllerGuid));
        if (!asset) throw new InvalidOperationException("The Quest Touch Plus model is missing.");
        var joints = hand.GetComponentsInChildren<Transform>(true);
        Transform Bone(string name) => joints.Single(joint => joint.name == "R_" + name);
        var wrist = Bone("Wrist");
        var palm = Bone("Palm");
        Vector3 fingerDirection = Bone("MiddleProximal").position - wrist.position;
        Vector3 palmDirection = Vector3.Cross(fingerDirection,
            Bone("IndexProximal").position - Bone("RingProximal").position);
        var rest = Quaternion.LookRotation(fingerDirection, palmDirection);
        var grip = viewRotation * Quaternion.LookRotation(
            new Vector3(-.93f, .06f, .36f), new Vector3(.12f, -.02f, .99f));
        hand.rotation = grip * Quaternion.Inverse(rest) * hand.rotation;

        var model = Object.Instantiate(asset, stage.transform);
        model.name = "Quest Touch Plus · right hand";
        model.transform.rotation = viewRotation * Quaternion.Euler(12, -11, -11);
        var parts = model.GetComponentsInChildren<Renderer>(true)
            .Where(part => !part.name.Contains("batteryIndicator")).ToArray();
        foreach (var part in model.GetComponentsInChildren<Renderer>(true))
            if (part.name.Contains("batteryIndicator")) part.gameObject.SetActive(false);
        Bounds bounds = parts[0].bounds;
        foreach (var part in parts.Skip(1)) bounds.Encapsulate(part.bounds);
        float size = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
        float scale = .15f / size;
        model.transform.localScale *= scale;
        Vector3 center = model.transform.position + (bounds.center - model.transform.position) * scale;
        model.transform.position += hand.position + viewRotation * new Vector3(0f, .040f, .012f) - center;

        var body = model.GetComponentsInChildren<SkinnedMeshRenderer>()
            .First(part => part.name.Contains("MeshX"));
        var mesh = new Mesh();
        Vector3 handle;
        try
        {
            body.BakeMesh(mesh);
            var points = mesh.vertices.Select(body.transform.TransformPoint).ToArray();
            Vector3 up = viewRotation * Vector3.up;
            float low = points.Min(point => Vector3.Dot(up, point));
            float high = points.Max(point => Vector3.Dot(up, point));
            var handlePoints = points.Where(point =>
            {
                float height = Mathf.InverseLerp(low, high, Vector3.Dot(up, point));
                return height >= .15f && height <= .30f;
            }).ToArray();
            handle = handlePoints.Length == 0 ? body.bounds.center :
                handlePoints.Aggregate(Vector3.zero, (sum, point) => sum + point) / handlePoints.Length;
        }
        finally { Object.DestroyImmediate(mesh); }

        hand.position += handle + viewRotation * new Vector3(.012f, -.013f, -.019f) - palm.position;
        foreach (string finger in new[] { "Middle", "Ring", "Little" })
            BendFinger(joints, "R_", finger, grip * Vector3.up, 46f, 58f, 23f);
        BendFinger(joints, "R_", "Index", grip * Vector3.up, 21f, 42f, 18f);
        var thumb = Bone("ThumbProximal");
        var thumbTip = Bone("ThumbTip");
        var thumbTarget = handle + viewRotation * new Vector3(-.008f, .067f, .010f);
        thumb.rotation = Quaternion.RotateTowards(thumb.rotation,
            Quaternion.FromToRotation(thumbTip.position - thumb.position, thumbTarget - thumb.position) * thumb.rotation,
            27f);
    }

    static void BendFinger(Transform[] bones, string side, string finger, Vector3 palmDirection,
        float proximal, float intermediate, float distal)
    {
        Transform Joint(string segment) => bones.FirstOrDefault(bone => bone.name == side + finger + segment);
        var joints = new[] { Joint("Proximal"), Joint("Intermediate"), Joint("Distal"), Joint("Tip") };
        float[] angles = { proximal, intermediate, distal };
        for (int i = 0; i < angles.Length; i++)
        {
            if (!joints[i] || !joints[i + 1]) continue;
            var axis = Vector3.Cross(joints[i + 1].position - joints[i].position, palmDirection);
            if (axis.sqrMagnitude > .000001f)
                joints[i].rotation = Quaternion.AngleAxis(angles[i], axis.normalized) * joints[i].rotation;
        }
    }

    static void EnlargeTimer(TMP_Text timer)
    {
        const float scale = 1.38f;
        float oldSize = timer.fontSize, oldMin = timer.fontSizeMin, oldMax = timer.fontSizeMax;
        Restore.Add(() =>
        {
            if (!timer) return;
            timer.fontSize = oldSize;
            timer.fontSizeMin = oldMin;
            timer.fontSizeMax = oldMax;
        });
        timer.fontSizeMin = oldMin * scale;
        timer.fontSizeMax = oldMax * scale;
        timer.fontSize = oldSize * scale;
        SetText(timer, "12:42");
    }

    static void FitEndButton(Button button)
    {
        var rect = (RectTransform)button.transform;
        var label = button.GetComponentInChildren<TMP_Text>(true);
        var textRect = label.rectTransform;
        Vector2 originalButtonSize = rect.sizeDelta;
        Vector2 originalMin = textRect.anchorMin, originalMax = textRect.anchorMax;
        Vector2 originalOffsetMin = textRect.offsetMin, originalOffsetMax = textRect.offsetMax;
        bool originalAutoSizing = label.enableAutoSizing;
        float originalMinSize = label.fontSizeMin, originalMaxSize = label.fontSizeMax, originalFontSize = label.fontSize;
        var originalWrapping = label.textWrappingMode;
        var originalOverflow = label.overflowMode;
        var originalAlignment = label.alignment;
        Restore.Add(() =>
        {
            if (!button || !label) return;
            rect.sizeDelta = originalButtonSize;
            textRect.anchorMin = originalMin;
            textRect.anchorMax = originalMax;
            textRect.offsetMin = originalOffsetMin;
            textRect.offsetMax = originalOffsetMax;
            label.enableAutoSizing = originalAutoSizing;
            label.fontSizeMin = originalMinSize;
            label.fontSizeMax = originalMaxSize;
            label.fontSize = originalFontSize;
            label.textWrappingMode = originalWrapping;
            label.overflowMode = originalOverflow;
            label.alignment = originalAlignment;
        });
        rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rect.rect.width * 1.43f);
        var parent = (RectTransform)textRect.parent;
        Vector2 inset = Vector2.Scale(parent.rect.size, new Vector2(.16f, .11f));
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = inset;
        textRect.offsetMax = -inset;
        label.alignment = TextAlignmentOptions.Center;
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.enableAutoSizing = true;
        label.fontSizeMin = originalFontSize * .55f;
        label.fontSizeMax = originalFontSize;
        label.overflowMode = TextOverflowModes.Ellipsis;
        SetText(label, "End presentation");
    }

    [MenuItem("Rehear/iF Award/Clear first-page preview")]
    static void Clear()
    {
        for (int i = Restore.Count - 1; i >= 0; i--) Restore[i]();
        Restore.Clear();
        if (stage) Object.DestroyImmediate(stage);
        stage = null;
        SceneView.RepaintAll();
    }

    static void Capture()
    {
        if (!stage || !sourceCamera) throw new InvalidOperationException("Stage the Scene view first.");
        var data = sourceCamera.GetUniversalAdditionalCameraData();
        var overlay = data.cameraStack.FirstOrDefault(camera => camera);
        Vector3 oldPosition = sourceCamera.transform.position;
        Quaternion oldRotation = sourceCamera.transform.rotation;
        Vector3 overlayPosition = overlay ? overlay.transform.position : default;
        Quaternion overlayRotation = overlay ? overlay.transform.rotation : default;
        var projection = sourceCamera.projectionMatrix;
        var overlayProjection = overlay ? overlay.projectionMatrix : default;
        bool xr = data.allowXRRendering;
        bool post = data.renderPostProcessing;
        var oldTarget = RenderTexture.active;
        var target = RenderTexture.GetTemporary(1600, 900, 24);
        var image = new Texture2D(1600, 900, TextureFormat.RGB24, false);
        try
        {
            sourceCamera.transform.SetPositionAndRotation(eye, viewRotation);
            sourceCamera.ResetWorldToCameraMatrix();
            sourceCamera.projectionMatrix = Matrix4x4.Perspective(FieldOfView, 16f / 9f, .02f, sourceCamera.farClipPlane);
            if (overlay)
            {
                overlay.transform.SetPositionAndRotation(eye, viewRotation);
                overlay.projectionMatrix = sourceCamera.projectionMatrix;
            }
            data.allowXRRendering = false;
            data.renderPostProcessing = true;
            var request = new RenderPipeline.StandardRequest { destination = target };
            RenderPipeline.SubmitRenderRequest(sourceCamera, request);
            RenderPipeline.SubmitRenderRequest(sourceCamera, request);
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, 1600, 900), 0, 0);
            image.Apply();
            File.WriteAllBytes("Temp/RehearAwardScenePreview.png", image.EncodeToPNG());
        }
        finally
        {
            sourceCamera.transform.SetPositionAndRotation(oldPosition, oldRotation);
            sourceCamera.ResetWorldToCameraMatrix();
            sourceCamera.projectionMatrix = projection;
            if (overlay)
            {
                overlay.transform.SetPositionAndRotation(overlayPosition, overlayRotation);
                overlay.projectionMatrix = overlayProjection;
            }
            data.allowXRRendering = xr;
            data.renderPostProcessing = post;
            RenderTexture.active = oldTarget;
            RenderTexture.ReleaseTemporary(target);
            Object.DestroyImmediate(image);
        }
    }
}




