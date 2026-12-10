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
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

[InitializeOnLoad]
internal static class RehearAudienceGazeChecks
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Request = "Temp/RehearAudienceGazeChecks.request";
    const string Report = "Temp/AudienceGazeChecks.txt";
    static RehearAudienceGazeChecks() { EditorApplication.update += Poll; }
    static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
        string mode = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        if (mode == "prompt-gaze")
        {
            CheckPromptGaze();
            CheckContextEyeContact();
            CheckEyeAimAndBlink();
            CheckEyelidRecoveryAndListeningPosture();
            return;
        }
        if (mode == "recording-gaze")
        {
            CheckRecordingGaze();
            return;
        }
        if (mode == "reaction-gaze")
        {
            CheckReactionGaze();
            return;
        }
        if (mode == "folded-review")
        {
            CheckFoldedReview();
            return;
        }
        if (mode == "study-cadence")
        {
            CheckStudyCadence();
            return;
        }
        if (mode == "shared-laugh")
        {
            CheckSharedLaughStarts();
            return;
        }
        RunChecks(mode == "quick", mode == "wall-slide");
    }

    static void CheckReactionGaze()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var report = new System.Collections.Generic.List<string> { DateTime.Now.ToString("O") };
        var playerType = typeof(AudienceAnimationPlayer);
        var gazeType = typeof(AudienceGazeController);
        var restore = gazeType.GetMethod("RestoreAuthoredHeadPose", Private);
        var advance = playerType.GetMethod("Advance", Private);
        try
        {
            foreach (string prefix in new[] { "Aud_M_01_", "Aud_W_01_" })
            foreach (string variation in new[] { "RX_11.approving_nod", "RX_12.slide_to_speaker_nod",
                         "CT_05.trying_to_understand", "CT_02.understood_but_reserved", "AL_01.agreement_nod" })
            {
                string path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", prefix + "*.prefab").Single();
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                var gaze = actor.GetComponent<AudienceGazeController>();
                gaze.enabled = true;
                gazeType.GetMethod("UsePresentationGazeLimits", Private).Invoke(gaze, null);
                Require((bool)playerType.GetMethod("CreateAnimationGraph", Private).Invoke(body, null), "Reaction graph unavailable");
                var graph = (PlayableGraph)playerType.GetField("playableGraph", Private).GetValue(body);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                try
                {
                    graph.Evaluate(0f);
                    var face = (Transform)gazeType.GetField("gazeForwardReference", Private).GetValue(gaze);
                    Vector3 forward = Vector3.ProjectOnPlane(face.forward, Vector3.up).normalized;
                    Transform Target(string name, float azimuth)
                    {
                        var obj = new GameObject(name);
                        SceneManager.MoveGameObjectToScene(obj, scene);
                        obj.transform.position = face.position + Quaternion.AngleAxis(azimuth, Vector3.up) * forward * 3f;
                        return obj.transform;
                    }
                    var speaker = Target("Speaker", 28f);
                    var wall = Target("Wall slide", -30f);
                    gaze.ConfigureTargets(speaker, wall);
                    gaze.ResetManualGaze();
                    Require(gaze.ApplyServerGaze("off_target", 6f, 0f), "Unrelated gaze setup failed");
                    Require(body.PlayServerVariation(variation, 5.4f, 1f), actor.name + " cannot play " + variation);
                    float Error(Transform target) => Vector3.Angle(face.forward, target.position - face.position);
                    bool readsSlideFirst = variation == "RX_12.slide_to_speaker_nod";
                    const float dt = 1f / 60f;
                    float firstError = 0f, speakerError = 0f;
                    int end = readsSlideFirst ? 230 : 60;
                    for (int frame = 1; frame <= end; frame++)
                    {
                        restore.Invoke(gaze, null);
                        advance.Invoke(body, new object[] { dt });
                        graph.Evaluate(dt);
                        gaze.ApplyGaze(dt, frame * dt);
                        if (frame == 60) firstError = Error(readsSlideFirst ? wall : speaker);
                        if (frame == end) speakerError = Error(speaker);
                    }
                    string measured = $"{actor.name} {variation}: first {firstError:F1}°, speaker {speakerError:F1}°";
                    Require(firstError < 20f && speakerError < 20f, measured);
                    report.Add("PASS " + measured);
                    Object.DestroyImmediate(speaker.gameObject);
                    Object.DestroyImmediate(wall.gameObject);
                }
                finally
                {
                    graph.Destroy();
                    Object.DestroyImmediate(actor);
                }
            }
        }
        catch (Exception error) { report.Add("FAIL " + error); }
        finally
        {
            EditorSceneManager.ClosePreviewScene(scene);
            File.WriteAllLines("Temp/RehearReactionGazeChecks.txt", report);
        }
    }

    static void CheckRecordingGaze()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var report = new System.Text.StringBuilder(DateTime.Now.ToString("O") + "\n");
        using var study = new Rehear.Evc.Presentation.StudyRecorder("000",
            new Rehear.Evc.Presentation.StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            study.StartRound(1, "A", "recording gaze test");
            var path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", "Aud_M_01_*.prefab").Single();
            foreach (bool typing in new[] { true, false })
            {
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                var gaze = actor.GetComponent<AudienceGazeController>();
                var seatObject = new GameObject("Recording test seat");
                SceneManager.MoveGameObjectToScene(seatObject, scene);
                seatObject.transform.SetPositionAndRotation(actor.transform.position, actor.transform.rotation);
                var seat = seatObject.AddComponent<AudienceSeat>();
                var keyboard = new GameObject("Recording anchor").transform;
                keyboard.SetParent(seatObject.transform, false);
                keyboard.localPosition = new Vector3(0, .73f, .55f);
                seat.laptopAnchor = keyboard;
                var assignment = actor.GetComponent<AudienceSeatAssignment>() ?? actor.AddComponent<AudienceSeatAssignment>();
                seat.Assign(assignment, typing);
                seat.AssignNotebook(!typing, false, !typing);
                assignment.Assign(seat);
                var slide = new GameObject("Recording test slides").transform;
                slide.SetParent(seatObject.transform, false);
                slide.localPosition = new Vector3(2f, 1.65f, 4f);
                gaze.enabled = true;
                gaze.ConfigureTargets(null, slide);
                var gazeType = typeof(AudienceGazeController);
                gazeType.GetMethod("UsePresentationGazeLimits", Private).Invoke(gaze, null);
                var head = (Transform)gazeType.GetField("gazeForwardReference", Private).GetValue(gaze);
                Require(head, "recording gaze reference missing");
                var restore = gazeType.GetMethod("RestoreAuthoredHeadPose", Private);
                var adapter = actor.GetComponent<LegacyAudienceEvcPlayer>() ?? actor.AddComponent<LegacyAudienceEvcPlayer>();
                adapter.Configure(body);
                double now = 0;
                var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
                clock.Start();
                body.ConfigureStudy(study, clock, "audience_01");
                var type = typeof(AudienceAnimationPlayer);
                Require((bool)type.GetMethod("CreateAnimationGraph", Private).Invoke(body, null), "recording graph missing");
                var graph = (PlayableGraph)type.GetField("playableGraph", Private).GetValue(body);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                const float dt = 1f / 60f;
                string variation = typing ? "ACT_01.laptoptyping" : "ACT_09.note_taking";
                try
                {
                    Require(body.PlayServerVariation(variation, 14f, 1f), "recording command rejected: " + variation);
                    var advance = type.GetMethod("Advance", Private);
                    var view = type.GetProperty("RecordingSlideWeight", Private);
                    var pause = type.GetField(typing ? "pausedTypingVoice" : "pausedNoteVoice", Private);
                    int starts = 0, resumes = 0;
                    float previousWeight = 0f, peakWeight = 0f, largestWeightStep = 0f, biggestHeadStep = 0f;
                    float beforeLook = 0f, largestApproach = 0f;
                    var previousHead = head.forward;
                    UnityEngine.Animations.AnimationClipPlayable heldClip = default;
                    for (int frame = 0; frame < 940; frame++)
                    {
                        now += dt;
                        restore.Invoke(gaze, null);
                        advance.Invoke(body, new object[] { dt });
                        graph.Evaluate(dt);
                        body.ApplyPropPoses();
                        gaze.ApplyGaze(dt, (float)now);
                        float weight = (float)view.GetValue(body);
                        float angleToSlide = Vector3.Angle(head.forward, slide.position - head.position);
                        if (frame is 210 or 575)
                        {
                            beforeLook = angleToSlide;
                            Require(adapter.TryPlayIntegratedCommand(new UnityCommandDto
                            {
                                layer = "GazeHead", action_id = AudienceReactionCoordinator.RecordingSlideCompareAction,
                                duration = 1.5f, intensity = 1f
                            }, out string reason), $"{variation} could not compare with slide at {now:F2}s: {reason}");
                        }
                        if (frame < 210) Require(weight == 0f, variation + " looked up before any slide reference");
                        if (weight > 0f && previousWeight == 0f)
                        {
                            starts++;
                            var voice = pause.GetValue(body);
                            heldClip = (UnityEngine.Animations.AnimationClipPlayable)voice.GetType().GetField("playable").GetValue(voice);
                        }
                        if (weight > 0f)
                        {
                            Require(heldClip.GetSpeed() == 0, variation + " hands moved during slide look");
                            largestApproach = Mathf.Max(largestApproach, beforeLook - angleToSlide);
                            biggestHeadStep = Mathf.Max(biggestHeadStep, Vector3.Angle(previousHead, head.forward));
                        }
                        if (heldClip.IsValid() && pause.GetValue(body) == null)
                        {
                            Require(weight == 0f && heldClip.GetSpeed() > 0, variation + " did not resume after looking back down");
                            resumes++;
                            heldClip = default;
                        }
                        peakWeight = Mathf.Max(peakWeight, weight);
                        largestWeightStep = Mathf.Max(largestWeightStep, Mathf.Abs(weight - previousWeight));
                        previousWeight = weight;
                        previousHead = head.forward;
                    }
                    Require(starts == 2 && resumes == 2 && peakWeight > .95f && largestWeightStep < .14f && largestApproach > 8f && biggestHeadStep < 4f,
                        $"{variation} comparison motion invalid (looks={starts}, resumed={resumes}, weight={peakWeight:F2}, weight step={largestWeightStep:F3}, approach={largestApproach:F1}, head step={biggestHeadStep:F2})");
                    report.AppendLine($"PASS {variation}: {starts} triggered slide looks and {resumes} recording resumes, {largestApproach:F1}° closer to slide, head step under {biggestHeadStep:F2}° at 60 Hz");
                }
                finally
                {
                    if (graph.IsValid()) graph.Destroy();
                    Object.DestroyImmediate(actor);
                    Object.DestroyImmediate(seatObject);
                }
            }
        }
        catch (Exception error) { report.AppendLine("FAIL " + error); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
        File.WriteAllText("Temp/RehearRecordingGazeChecks.txt", report.ToString());
    }

    static void CheckPromptGaze()
    {
        var report = new System.Text.StringBuilder(DateTime.Now.ToString("O") + "\n");
        try
        {
            foreach (string condition in new[] { "A", "B" })
            {
                string sceneName = condition == "A" ? "Scene_02_Presentation" : "Scene_02_Presentation_Random";
                var scene = EditorSceneManager.OpenPreviewScene("Assets/01_Scene/" + sceneName + ".unity");
                try
                {
                    var components = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MonoBehaviour>(true)).ToArray();
                    var bindings = components.OfType<PresentationAudienceBindings>().Single();
                    var flow = components.OfType<Rehear.Evc.Presentation.PresentationFlowController>().Single();
                    var manager = components.OfType<PresentationManager>().Single(component => component.deskScreen);
                    var desk = manager.deskScreen;
                    var wall = manager.slideScreen;
                    Require(wall && wall != desk, condition + " wall slide not found");
                    var head = components.OfType<Unity.XR.CoreUtils.XROrigin>().Single().Camera;
                    Require(head, condition + " XR head camera not found");
                    var toggle = components.OfType<PodiumScriptToggle>().First(component => component.label);
                    var font = toggle.label.font;
                    var script = toggle.scriptPanel.transform as RectTransform;
                    var counter = desk.GetComponentInParent<MeshCollider>();
                    Require(script && counter, condition + " script panel or counter collider not found");
                    var deskRect = desk.rectTransform;
                    float deskWidth = deskRect.TransformVector(Vector3.right * deskRect.rect.width).magnitude;
                    float deskHeight = deskRect.TransformVector(Vector3.up * deskRect.rect.height).magnitude;
                    Require(Mathf.Abs(deskWidth / deskHeight - 16f / 9f) < .01f,
                        condition + " front slide does not have a 16:9 physical aspect ratio");
                    using var study = new Rehear.Evc.Presentation.StudyRecorder("000",
                        new Rehear.Evc.Presentation.StudyEvent { task_duration_sec = 180 }, null);
                    study.StartRound(1, condition, "prompt cue check");
                    double now = 0;
                    var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
                    clock.Start();
                    var flowType = flow.GetType();
                    flowType.GetField("clock", Private).SetValue(flow, clock);
                    flowType.GetField("study", Private).SetValue(flow, study);
                    flowType.GetField("<State>k__BackingField", Private).SetValue(flow,
                        Rehear.Evc.Presentation.PresentationFlowState.Running);
                    flowType.GetField("useRandomAudienceReactions", Private).SetValue(flow, condition == "B");
                    var type = bindings.GetType();
                    type.GetField("presentationFlow", Private).SetValue(bindings, flow);
                    type.GetField("deskSlideSurface", Private).SetValue(bindings, desk.rectTransform);
                    type.GetField("headCamera", Private).SetValue(bindings, head.transform);
                    type.GetField("podiumScriptSurface", Private).SetValue(bindings, script);
                    type.GetField("podiumCollider", Private).SetValue(bindings, counter);
                    type.GetField("promptGazeFont", Private).SetValue(bindings, font ?? TMPro.TMP_Settings.defaultFontAsset);
                    type.GetField("promptGazeStyle", Private).SetValue(bindings, toggle);
                    var caption = type.GetField("promptGazeCaption", Private);
                    var observe = type.GetMethod("UpdatePromptGazeReminder", Private);
                    var targetType = type.GetNestedType("GazePromptTarget", BindingFlags.NonPublic);
                    void Observe(double at, bool tracked, string target, bool audience = false)
                    {
                        now = at;
                        observe.Invoke(bindings, new[] { (object)tracked, Enum.Parse(targetType, target), audience });
                    }
                    var detector = type.GetMethod("GetPodiumGazeTarget", Private);
                    string Detect(Ray ray) => detector.Invoke(bindings, new object[] { ray, 20f }).ToString();
                    Ray AtPanel(RectTransform panel)
                    {
                        var center = panel.TransformPoint(panel.rect.center);
                        return new Ray(center - panel.forward * .15f, panel.forward);
                    }
                    toggle.scriptPanel.SetActive(false);
                    Require(Detect(AtPanel(desk.rectTransform)) == "DeskSlide", condition + " desk ray did not register");
                    toggle.scriptPanel.SetActive(true);
                    Require(Detect(AtPanel(script)) == "Script", condition + " visible test script ray did not register");
                    toggle.scriptPanel.SetActive(false);
                    var bounds = counter.bounds;
                    var counterHits = Enumerable.Range(1, 7).SelectMany(x => Enumerable.Range(1, 7).Select(z =>
                        Detect(new Ray(new Vector3(Mathf.Lerp(bounds.min.x, bounds.max.x, x / 8f),
                            bounds.max.y + .5f, Mathf.Lerp(bounds.min.z, bounds.max.z, z / 8f)), Vector3.down))));
                    Require(counterHits.Contains("Counter"), condition + " bare counter ray did not register");

                    for (int i = 0; i <= 170; i++) Observe(i / 10.0, true, "None");
                    Require(caption.GetValue(bindings) == null, condition + " looking away wrongly showed the reminder");
                    for (int i = 171; i <= 270; i++) Observe(i / 10.0, true, "DeskSlide");
                    Require(caption.GetValue(bindings) == null, condition + " reminder appeared before 10 s");
                    Observe(27.1, true, "DeskSlide");
                    var banner = caption.GetValue(bindings) as GameObject;
                    Require(banner && banner.activeSelf, condition + " reminder was not shown at 10 s");
                    var label = banner.GetComponentInChildren<TMPro.TMP_Text>();
                    var hud = (RectTransform)banner.transform.parent;
                    var hudCamera = hud.GetComponent<Canvas>().worldCamera;
                    Require(hud.parent == head.transform && hud.localPosition.x == 0 && hud.localPosition.z < .65f &&
                        ((RectTransform)banner.transform).anchoredPosition == Vector2.zero &&
                        hudCamera && (hudCamera == head || hudCamera.transform.parent == head.transform),
                        condition + " HUD was not in the headset view");
                    var arrowLabel = banner.transform.Find("Reminder arrow").GetComponent<TMPro.TMP_Text>();
                    var notePlate = banner.GetComponent<UnityEngine.UI.Image>();
                    Require(label.font == font && label.fontSharedMaterial == toggle.label.fontSharedMaterial &&
                        label.fontStyle == toggle.label.fontStyle && label.fontWeight == toggle.label.fontWeight,
                        condition + " reminder typography differs from the podium controls");
                    Require(notePlate.material != toggle.background.material && notePlate.material.shader == toggle.background.material.shader &&
                        notePlate.color == (Color)new Color32(53, 56, 65, 250) && notePlate.material.GetFloat("_Radius") > 0,
                        condition + " reminder panel differs from the podium controls");
                    Require(label.font && arrowLabel.text == "←" && label.text == "청중도 바라보면서 발표해 주세요" && !label.raycastTarget,
                        condition + " desk reminder text is incorrect");
                    for (int i = 272; i <= 600; i++) Observe(i / 10.0, true, "DeskSlide");
                    Require(banner.activeSelf, condition + " reminder timed out while reading the desk slide");
                    Observe(60.1, true, "WallSlide");
                    Require(banner.activeSelf && arrowLabel.text == "↩",
                        condition + " reminder did not follow the view when switching screens");
                    Observe(60.2, true, "None");
                    Require(!banner.activeSelf, condition + " turning away without hitting an audience seat did not dismiss it");
                    for (int i = 603; i <= 702; i++) Observe(i / 10.0, true, "DeskSlide");
                    Require(!banner.activeSelf, condition + " the dismissed reminder immediately reappeared");
                    Observe(70.3, true, "DeskSlide");
                    Require(banner.activeSelf, condition + " a new full desk dwell did not rearm the reminder");
                    Observe(70.4, true, "None", true);
                    Require(!banner.activeSelf, condition + " first audience sample did not dismiss the reminder");
                    for (int i = 705; i <= 780; i++) Observe(i / 10.0, false, "WallSlide");
                    Require(!banner.activeSelf, condition + " reminder appeared without tracking");
                    for (int i = 781; i <= 810; i++) Observe(i / 10.0, true, "WallSlide");
                    Require(!banner.activeSelf, condition + " wall reminder appeared before three seconds");
                    flowType.GetField("lastSlideChangeTime", Private).SetValue(flow, 80.9d);
                    Observe(81.2, true, "WallSlide");
                    Require(banner.activeSelf && arrowLabel.text == "↩" &&
                        label.text == "앞 슬라이드를 보면서\n청중도 바라봐 주세요",
                        condition + " wall-only gaze did not show the front slide direction after three seconds");
                    Observe(81.3, true, "None", true);
                    Require(!banner.activeSelf, condition + " wall reminder did not hide on the audience look");
                    var rearward = type.GetMethod("IsRearwardHeading", BindingFlags.Static | BindingFlags.NonPublic);
                    bool IsRear(Vector3 heading) => (bool)rearward.Invoke(null, new object[] { heading, Vector3.forward });
                    Require(IsRear(Vector3.back) && !IsRear(Vector3.forward) && !IsRear(Vector3.right) && !IsRear(Vector3.down),
                        condition + " rearward detection confused front, side or down with looking behind");
                    for (int i = 814; i <= 823; i++) Observe(i / 10.0, true, "RearRoom");
                    Require(!banner.activeSelf, condition + " repeat reminder fired on a quick glance");
                    Observe(82.5, true, "RearRoom");
                    Require(banner.activeSelf && arrowLabel.text == "↩" && label.text == "고개를 돌려 앞을 봐 주세요" &&
                        notePlate.material.GetFloat("_BorderWidth") == 6f,
                        condition + " repeated rear gaze did not show the stronger directional cue");
                    Observe(82.6, true, "DeskSlide");
                    Require(!banner.activeSelf, condition + " facing the front slide did not hide the stronger cue");
                    for (int i = 1120; i <= 1169; i++) Observe(i / 10.0, true, "RearRoom");
                    Require(banner.activeSelf && label.text == "앞 슬라이드를 보면서\n청중도 바라봐 주세요",
                        condition + " first rearward look did not start with the ordinary reminder");
                    Observe(117.0, true, "RearRoom");
                    Require(banner.activeSelf && label.text == "고개를 돌려 앞을 봐 주세요",
                        condition + " prolonged rearward look did not escalate");
                    Observe(117.1, true, "None", true);
                    Require(!banner.activeSelf, condition + " renewed audience look did not dismiss the escalated cue");
                    for (int i = 1450; i <= 1571; i++) Observe(i / 10.0, true, "Script");
                    Require(banner.activeSelf && arrowLabel.text == "↖",
                        condition + " script-only gaze did not show the podium cue");
                    Observe(157.2, true, "None");
                    Require(!banner.activeSelf, condition + " script reminder did not hide when turning away");
                    for (int i = 2050; i <= 2171; i++) Observe(i / 10.0, true, "Counter");
                    Require(banner.activeSelf, condition + " counter-only gaze did not show the podium cue");
                    Observe(217.2, false, "None");
                    Require(!banner.activeSelf, condition + " losing tracking did not hide the cue");
                    study.Dispose();
                    var events = File.ReadAllText(Path.Combine(study.Folder, "events.jsonl"));
                    Require(events.Contains("presenter_gaze_prompt_shown") &&
                        events.Contains("presenter_gaze_prompt_dismissed") && events.Contains("audience_seen") &&
                        events.Contains("looked_away") &&
                        events.Contains("desk_slide") && events.Contains("wall_slide") &&
                        events.Contains("podium_script") && events.Contains("podium_counter") &&
                        events.Contains("presenter_gaze_prompt_escalated") && events.Contains("rear_room"),
                        condition + " reminder events missing");
                    report.AppendLine($"PASS {condition}: desk and rear-screen detection, 10 s desk, repeated and prolonged rearward gaze, directional headset HUD and front-facing dismissal");
                }
                finally { EditorSceneManager.ClosePreviewScene(scene); }
            }
        }
        catch (Exception error) { report.AppendLine("FAIL " + error); }
        File.WriteAllText("Temp/RehearPromptGazeChecks.txt", report.ToString());
    }

    static void CheckStudyCadence()
    {
        const string cadenceReport = "Temp/RehearStudyCadenceChecks.txt";
        var scene = EditorSceneManager.NewPreviewScene();
        var graph = default(PlayableGraph);
        using var study = new Rehear.Evc.Presentation.StudyRecorder("000",
            new Rehear.Evc.Presentation.StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            File.WriteAllText(cadenceReport, DateTime.Now.ToString("O") + " Study cadence\n");
            double now = 0;
            var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
            clock.Start();
            study.StartRound(1, "A", "study cadence test");
            var host = new GameObject("Study cadence check");
            SceneManager.MoveGameObjectToScene(host, scene);
            var coordinator = host.AddComponent<AudienceReactionCoordinator>();
            coordinator.SetClock(clock);
            coordinator.SetStudyRecorder(study);
            coordinator.SetServerMode(true);

            var path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", "Aud_M_01_*.prefab").Single();
            var actor = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
            var body = actor.GetComponent<AudienceAnimationPlayer>();
            var bodyType = typeof(AudienceAnimationPlayer);
            body.ConfigureStudy(study, clock, "audience_01");
            Require((bool)bodyType.GetMethod("CreateAnimationGraph", Private).Invoke(body, null),
                "Listening actor graph unavailable");
            graph = (PlayableGraph)bodyType.GetField("playableGraph", Private).GetValue(body);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);

            var coordinatorType = typeof(AudienceReactionCoordinator);
            var fill = coordinatorType.GetMethod("TryFillStudyListeningGap", Private);
            var due = coordinatorType.GetProperty("StudyListeningMotionDue", Private);
            now = 6.49;
            Require(!(bool)due.GetValue(coordinator), "Listening filler became due before 6.5 seconds");
            now = 6.5;
            Func<string, bool> play = requestId => (bool)bodyType.GetMethod("TryPlayStudyListeningMotion", Private)
                .Invoke(body, new object[] { requestId });
            fill.Invoke(coordinator, new object[] { play });
            var onset = typeof(Rehear.Evc.Presentation.StudyRecorder)
                .GetProperty("LastVisibleMotionSeconds", Private);
            Require((double)onset.GetValue(study) == 6.5, "Listening motion did not start at 6.5 seconds");
            Require(!(bool)due.GetValue(coordinator), "Listening filler could repeat immediately");
            File.AppendAllText(cadenceReport, "PASS idle room starts one real listening motion at 6.50 seconds\n");

            var earliest = coordinatorType.GetMethod("EarliestStudyMotionStart", Private);
            double next = (double)earliest.Invoke(coordinator, new object[] { "audience_02", 1 });
            Require(next == 7.5, "Ordinary motion did not wait one second after the visible listening motion");
            File.AppendAllText(cadenceReport, "PASS a second ordinary motion waits until 7.50 seconds\n");

            var advance = bodyType.GetMethod("Advance", Private);
            for (int beat = 2; beat <= 7; beat++)
            {
                const float step = 1f / 30f;
                double previous = (beat - 1) * 6.5;
                for (int frame = 1; frame <= 180; frame++)
                {
                    now = previous + frame / 30.0;
                    advance.Invoke(body, new object[] { step });
                    graph.Evaluate(step);
                }
                now = beat * 6.5;
                fill.Invoke(coordinator, new object[] { play });
                Require((double)onset.GetValue(study) == now, $"Idle room missed the motion at {now:F2}s");
                File.AppendAllText(cadenceReport, $"PASS next quiet listening motion at {now:F2} seconds\n");
            }

            var flow = host.AddComponent<Rehear.Evc.Presentation.PresentationFlowController>();
            var flowType = flow.GetType();
            flowType.GetField("clock", Private).SetValue(flow, clock);
            flowType.GetField("<State>k__BackingField", Private).SetValue(flow,
                Rehear.Evc.Presentation.PresentationFlowState.Running);
            var signals = new int[1];
            flowType.GetField("liveHesitationSignal", Private).SetValue(flow, signals);
            now = 138.6;
            signals[0] = 1;
            Require(!flow.TryGetLiveHesitation(out _), "Brief fragment fired a live response");
            now = 144.2;
            Require(flow.TryGetLiveHesitation(out var episode) && episode == 138.6,
                "Live stream did not open the hesitation window before the phrase resumed");
            now = 146.0;
            Require(flow.TryGetLiveHesitation(out _), "Live hesitation ended before a follow-up slide look");
            now = 148;
            signals[0] = 2;
            Require(!flow.TryGetLiveHesitation(out _), "Resumed speech left the follow-up reaction active");
            File.AppendAllText(cadenceReport, "PASS P016-like signals open the live reaction at 144.2s, allow slide look at 146.0s, and clear on resumed speech at 148s\n");

            var audioType = typeof(Rehear.Evc.Audio.AudioSegmentCapture);
            var windowType = audioType.GetNestedType("FragmentedSpeechWindow", BindingFlags.NonPublic);
            var window = Activator.CreateInstance(windowType);
            var observe = windowType.GetMethod("Observe", Private);
            var episodeAt = windowType.GetMethod("EpisodeAt", Private);
            double EpisodeAt(double time) => (double)episodeAt.Invoke(window, new object[] { time });
            for (int frame = 0; frame <= 110; frame++)
            {
                double time = frame / 10.0;
                bool voiced = frame is <= 5 or >= 26 and <= 30 or >= 50 and <= 55 or >= 90;
                observe.Invoke(window, new object[] { voiced, time });
                if (frame == 20)
                    Require(!double.IsFinite(EpisodeAt(time)), "One short phrase triggered the microphone fallback");
                if (frame is 59 or 78)
                    Require(EpisodeAt(time) == 0, "Repeated short phrases did not sustain the microphone fallback");
                if (frame == 107)
                    Require(!double.IsFinite(EpisodeAt(time)), "Continuous speech did not cancel the microphone fallback");
            }
            File.AppendAllText(cadenceReport, "PASS microphone-only fallback detects repeated short bursts, ignores a single pause, and clears on continuous speech\n");

            var presenter = new GameObject("Hesitation presenter").transform;
            var slide = new GameObject("Hesitation slide").transform;
            SceneManager.MoveGameObjectToScene(presenter.gameObject, scene);
            SceneManager.MoveGameObjectToScene(slide.gameObject, scene);
            var gaze = actor.GetComponent<AudienceGazeController>();
            if (!gaze) gaze = AudienceGazeController.AttachUnconfiguredActor(actor, presenter, slide);
            Require(gaze, "Hesitation gaze rig unavailable");
            gaze.enabled = true;
            graph.Evaluate(0);
            var face = (Transform)typeof(AudienceGazeController).GetField("gazeForwardReference", Private).GetValue(gaze);
            Require(face, "Hesitation gaze forward reference unavailable");
            presenter.position = face.position + face.forward * 3f;
            slide.position = face.position + Quaternion.AngleAxis(-25f, Vector3.up) * face.forward * 3f;
            gaze.ConfigureTargets(presenter, slide);
            gaze.ResetManualGaze();
            gaze.ApplyAudienceState(.5f, .5f);
            var route = actor.GetComponent<LegacyAudienceEvcPlayer>() ?? actor.AddComponent<LegacyAudienceEvcPlayer>();
            route.Configure(body);
            const string tilt = "AL_02.slight_head_tilt_check";
            Require(route.TryPlayIntegratedCommand(new UnityCommandDto
            {
                layer = "Body", action_id = "body.slight_head_tilt_check", selected_variation_id = tilt,
                duration = 1.4f, intensity = .58f, backchannel_vocal = BackchannelVocalCue.Silent,
            }, out var reason), "Hesitation tilt route rejected: " + reason);
            Require(route.TryPlayIntegratedCommand(new UnityCommandDto
            {
                layer = "GazeHead", action_id = "gaze_head.presenter_eye_contact", duration = 1.5f,
            }, out reason), "Hesitation presenter gaze route rejected: " + reason);
            float start = Time.unscaledTime;
            Require(gaze.ApplyServerGaze("gaze_head.attentive_slide_check", 1.4f, start + 1.8f),
                "Hesitation slide gaze route rejected after the presenter look");
            Require(gaze.ApplyServerGaze("gaze_head.presenter_eye_contact", 1.25f, start + 3.38f) &&
                gaze.ApplyServerGaze("gaze_head.attentive_slide_check", 1.4f, start + 4.81f) &&
                gaze.ApplyServerGaze("gaze_head.presenter_eye_contact", 1.25f, start + 6.39f),
                "Hesitation gaze could not alternate twice on the same actor");
            File.AppendAllText(cadenceReport, "PASS real Unity actor accepts quiet tilt and two presenter/slide gaze cycles\n");
        }
        catch (Exception exception)
        {
            File.AppendAllText(cadenceReport, "FAIL: " + exception + "\n");
        }
        finally
        {
            if (graph.IsValid()) graph.Destroy();
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    public static void RunShortStudyBatch()
    {
        RunChecks(true);
        if (File.ReadAllText(Report).Contains("FAIL:")) throw new Exception("See " + Report);
    }

    static void RunChecks(bool quick, bool wallOnly = false)
    {
        if (quick) AudienceAnimationCatalogBuilder.RebuildCatalog(false);
        File.WriteAllText(Report, DateTime.Now.ToString("O") + " Actual presentation prefabs and animation graphs; state-dependent gaze checks.\n");
        var scene = EditorSceneManager.NewPreviewScene();
        var randomState = UnityEngine.Random.state;
        try
        {
            if (!quick) CheckPresentationTargets();
            CheckContextEyeContact();
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/03_Prefabs/Audience/Presentation" })
                .Select(AssetDatabase.GUIDToAssetPath).Where(path => Path.GetFileName(path).StartsWith("Aud_", StringComparison.Ordinal))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray();
            Require(paths.Length == 10, "Expected ten presentation audience prefabs");
            if (quick || wallOnly) paths = paths.Where(path => Path.GetFileName(path).StartsWith("Aud_M_01") ||
                Path.GetFileName(path).StartsWith("Aud_W_01")).ToArray();
            foreach (string path in paths)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                foreach (var animator in actor.GetComponentsInChildren<Animator>()) { animator.enabled = true; animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
                if (!(bool)typeof(AudienceAnimationPlayer).GetMethod("CreateAnimationGraph", Private).Invoke(body, null)) throw new Exception(name + ": no animation graph");
                var graph = (PlayableGraph)typeof(AudienceAnimationPlayer).GetField("playableGraph", Private).GetValue(body);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                try
                {
                    graph.Evaluate(0);
                    var presenter = new GameObject("Presenter check").transform;
                    var slide = new GameObject("Slide check").transform;
                    SceneManager.MoveGameObjectToScene(presenter.gameObject, scene);
                    SceneManager.MoveGameObjectToScene(slide.gameObject, scene);
                    var gaze = actor.GetComponent<AudienceGazeController>();
                    if (!gaze) gaze = AudienceGazeController.AttachUnconfiguredActor(actor, presenter, slide);
                    Require(gaze, name + ": no gaze controller or usable head bone");
                    gaze.enabled = true;
                    gaze.enabled = true; // PresentationAudienceBindings enables this prefab component at runtime.
                    var head = (Transform)typeof(AudienceGazeController).GetField("headBone", Private).GetValue(gaze);
                    var forward = (Transform)typeof(AudienceGazeController).GetField("gazeForwardReference", Private).GetValue(gaze);
                    // Anatomical eye bones independently validate the authored face direction.
                    Transform eyes = null;
                    foreach (var t in actor.GetComponentsInChildren<Transform>()) if (t.name == "eyes") eyes = t;
                    Vector3 face = eyes ? Vector3.ProjectOnPlane(eyes.forward, actor.transform.up).normalized : actor.transform.forward;
                    if (face.sqrMagnitude < .5f) face = actor.transform.forward;
                    float axisError = Vector3.Angle(Vector3.ProjectOnPlane(forward.forward, actor.transform.up), face);
                    Require(axisError < 15f, name + " face axis " + axisError);
                    File.AppendAllText(Report, $"PASS {name} face axis error={axisError:F1}\n");
                    presenter.position = head.position + Quaternion.AngleAxis(20f, actor.transform.up) * face * 3f;
                    slide.position = head.position + Quaternion.AngleAxis(-25f, actor.transform.up) * face * 3f;
                    gaze.ConfigureTargets(presenter, slide);
                    gaze.ResetManualGaze();
                    if (wallOnly)
                    {
                        CheckWallSlideLook(gaze, graph, forward, presenter, slide, name);
                        CheckPointingLook(gaze, graph, forward, presenter, slide, name);
                        continue;
                    }
                    if (quick)
                    {
                        typeof(AudienceGazeController).GetMethod("UsePresentationGazeLimits", Private).Invoke(gaze, null);
                        gaze.ApplyAudienceState(1f, 1f);
                        gaze.ApplyServerGaze("presenter", 10f, 0f);
                        Require(body.PlayServerVariation("CT_01.comprehension_nod", 4f, 1f), name + " nod rejected");
                        var advance = typeof(AudienceAnimationPlayer).GetMethod("Advance", Private);
                        float blendSeconds = (float)typeof(AudienceAnimationPlayer).GetField("transitionDuration", Private).GetValue(body);
                        const float step = .1f;
                        int blendFrames = Mathf.CeilToInt(blendSeconds / step);
                        float low = 90f, high = -90f, peakWeight = 0f;
                        // Slow XR frames previously advanced the clip faster than its blend.
                        for (int frame = 0; frame < 20; frame++)
                        {
                            advance.Invoke(body, new object[] { step });
                            graph.Evaluate(step);
                            gaze.ApplyGaze(step, frame * step);
                            float pitch = Mathf.Asin(Mathf.Clamp(forward.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
                            low = Mathf.Min(low, pitch); high = Mathf.Max(high, pitch);
                            peakWeight = Mathf.Max(peakWeight, body.HeadNodWeight);
                            if (frame + 1 == blendFrames)
                                Require(body.HeadNodWeight > .95f, name + " nod weight did not reach its target on the clip clock");
                        }
                        Require(peakWeight > .95f && high - low > 3f, name + " nod flattened after gaze");
                        File.AppendAllText(Report, $"PASS {name} slow-frame nod: head pitch range={high-low:F2} deg, peak blend={peakWeight:F2}\n");
                        CheckShortStudyNod(body, gaze, graph, forward, name);
                        CheckSlideComprehensionReturn(body, gaze, graph, forward, presenter, slide, name);
                        CheckContentSlideGlance(gaze, graph, forward, presenter, slide, name);
                        CheckTypingSlideLook(body, gaze, graph, actor, slide, name);
                        CheckAuthoredPoseTransitions(body, graph, actor, name);
                        Object.DestroyImmediate(presenter.gameObject); Object.DestroyImmediate(slide.gameObject);
                        continue;
                    }
                    Check(gaze, graph, forward, presenter, name, "presenter", 1, 1);
                    Check(gaze, graph, forward, presenter, name, "presenter", 1, -.6f);
                    Check(gaze, graph, forward, slide, name, "slide", 1, 1);
                    CheckAuthoredGaze(gaze, graph, head, name);
                    CheckDisengagedGaze(gaze, graph, head, name);
                    gaze.ResetManualGaze();
                    ((Rehear.Evc.Audience.IAudienceQuestionWaitReceiver)gaze).SetQuestionGenerationWaiting(true);
                    Check(gaze, graph, forward, presenter, name, "off_target", .2f, .2f);
                    Check(gaze, graph, forward, presenter, name, "slide", .2f, .2f);
                    gaze.SetQuestionGenerationWaiting(false);
                    // Nodding remains visible while the gaze controller keeps the
                    // audience generally oriented toward the presenter.
                    gaze.ApplyAudienceState(1f, 1f);
                    gaze.ApplyServerGaze("presenter", 10f, 0f);
                    Require(body.PlayServerVariation("CT_01.comprehension_nod", 4f, 1f), name + " nod command rejected");
                    var advanceBody = typeof(AudienceAnimationPlayer).GetMethod("Advance", Private);
                    float maxNodWeight = 0f, nodTargetError = 0f, nodGazeWeight = 0f;
                    for (int frame = 0; frame < 120; frame++)
                    {
                        advanceBody.Invoke(body, new object[] { 1f / 60f });
                        graph.Evaluate(1f / 60f);
                        gaze.ApplyGaze(1f / 60f, frame / 60f);
                        maxNodWeight = Mathf.Max(maxNodWeight, body.HeadNodWeight);
                        if (body.HeadNodWeight <= .9f) continue;
                        nodGazeWeight = gaze.CurrentGazeWeight;
                        nodTargetError = Vector3.Angle(forward.forward, presenter.position - forward.position);
                    }
                    Require(maxNodWeight > .9f, name + " nod did not reach full weight");
                    Require(nodGazeWeight > .45f && nodGazeWeight < .65f,
                        name + " nod gaze blend " + nodGazeWeight);
                    Require(nodTargetError < 20f, name + " looked away while nodding: " + nodTargetError);
                    File.AppendAllText(Report, $"PASS {name} presenter+nodding weight={gaze.CurrentGazeWeight:F2} targetError={nodTargetError:F1}\n");
                    body.StopAction();
                    // Exercise the study ending through the real flow and coordinator.
                    var coordinatorObject = new GameObject("Q&A coordinator check");
                    SceneManager.MoveGameObjectToScene(coordinatorObject, scene);
                    var coordinator = coordinatorObject.AddComponent<Rehear.Evc.Audience.AudienceReactionCoordinator>();
                    var agent = actor.GetComponent<AudienceAgent>();
                    if (!agent) agent = actor.AddComponent<AudienceAgent>();
                    agent.Configure("audience_01", agent.ActionRegistry);
                    coordinator.ConfigureAgents(new[] { agent });
                    coordinator.SetServerMode(true);
                    SubmitState(coordinator, agent, -.75f, .25f);
                    var flow = coordinatorObject.AddComponent<Rehear.Evc.Presentation.PresentationFlowController>();
                    typeof(Rehear.Evc.Presentation.PresentationFlowController).GetField("audienceCoordinator", Private)
                        .SetValue(flow, coordinator);
                    flow.FinishStudyAudience();
                    Require(flow.StudyAudienceFinished, name + " study audience was not closed");
                    coordinator.SetQuestionGenerationWaiting(false);
                    Check(gaze, graph, forward, presenter, name, "off_target", -.75f, .2f);
                    Check(gaze, graph, forward, presenter, name, "slide", -.75f, .2f);
                    coordinator.SetServerMode(false);
                    Require(!(bool)typeof(AudienceGazeController).GetField("questionPhaseActive", Private).GetValue(gaze), name + " question phase still active");
                    coordinator.EnterQuestionPhase();
                    // Runtime-only MonoBehaviours do not receive OnDisable in
                    // an edit-mode preview, so exercise that callback explicitly.
                    typeof(Rehear.Evc.Audience.AudienceReactionCoordinator).GetMethod("OnDisable", Private).Invoke(coordinator, null);
                    Require(!(bool)typeof(AudienceGazeController).GetField("questionPhaseActive", Private).GetValue(gaze), name + " question phase still active after disable");
                    coordinator.SetServerMode(true);
                    SubmitState(coordinator, agent, -.75f, .25f);
                    Require(Mathf.Approximately((float)typeof(AudienceGazeController).GetField("targetEngagement", Private).GetValue(gaze), -.75f),
                        name + " did not receive its evaluation through the coordinator");
                    if (path == paths[0]) CheckEngagement(gaze, graph, coordinator, agent);
                    CheckEyelids(body, graph, advanceBody, head, forward, name);
                    CheckPresentationPacing(body, advanceBody, name);
                    CheckOpeningResponse(body, advanceBody, name);
                    CheckScreenYaw(gaze, graph, head, forward, slide, name);
                    CheckReturnToPresenter(gaze, presenter, slide, name);
                    CheckFinalHeadSpeed(gaze, graph, head, name);
                    if (name == "Aud_M_05_MG2_Business")
                        CheckBusinessHeadBasis(body, forward, name);
                    if (name == "Aud_W_05_FH2_Business")
                    {
                        Require(Vector3.Angle(forward.localRotation * Vector3.forward, Vector3.down) < .1f,
                            name + " is using the detached eye control as its head axis");
                        CheckHeadRollPlayback(body, gaze, graph, advanceBody, head, forward, presenter,
                            name, "CT_01.stable_comprehension");
                    }
                    if (name == "Aud_W_01_FT2_Business")
                        CheckHeadRollPlayback(body, gaze, graph, advanceBody, head, forward, presenter,
                            name, "CT_05.head_tilt_recheck");
                    if (name.StartsWith("Aud_M_01", StringComparison.Ordinal) || name.StartsWith("Aud_W_01", StringComparison.Ordinal))
                        MeasureAuthoredHead(body, forward, name);
                    Object.DestroyImmediate(coordinatorObject);
                    Object.DestroyImmediate(presenter.gameObject); Object.DestroyImmediate(slide.gameObject);
                }
                finally { if (graph.IsValid()) graph.Destroy(); Object.DestroyImmediate(actor); }
            }
            File.AppendAllText(Report, wallOnly ? "PASS: wall gaze, pointer follow and release checked on two audience rigs.\n" :
                quick ? "PASS: male/female nod visibility and slow-frame blending checked.\n" :
                "PASS: all ten rigs receive E/C and track their targets; Q&A focus, nod blending and engagement-dependent dwell checked.\n");
        }
        catch (Exception error) { File.AppendAllText(Report, "FAIL: " + error + "\n"); }
        finally { EditorSceneManager.ClosePreviewScene(scene); UnityEngine.Random.state = randomState; }
    }

    static void CheckContextEyeContact()
    {
        var bindings = typeof(PresentationAudienceBindings);
        var faceHit = bindings.GetMethod("FaceHitDistance", BindingFlags.Static | BindingFlags.NonPublic);
        var ray = new Ray(Vector3.zero, Vector3.forward);
        float Hit(float x, float z) => (float)faceHit.Invoke(null, new object[] { ray, new Vector3(x, 0, z) });
        Require(float.IsFinite(Hit(.42f, 4f)) && float.IsPositiveInfinity(Hit(.52f, 4f)) &&
            float.IsPositiveInfinity(Hit(0f, -1f)), "head-ray face tolerance is incorrect");
        var nearbyHit = bindings.GetMethod("MutualGazeHeadHitDistance", BindingFlags.Static | BindingFlags.NonPublic);
        float NearbyHit(float x, float y, float z) =>
            (float)nearbyHit.Invoke(null, new object[] { ray, new Vector3(x, y, z) });
        Require(float.IsFinite(NearbyHit(.58f, .20f, 4f)) &&
            float.IsPositiveInfinity(NearbyHit(1.15f, 0f, 4f)) &&
            float.IsPositiveInfinity(NearbyHit(0f, 0f, -4f)),
            "the new tolerance did not accept a nearby face or rejected the front/back boundary");
        var gateType = bindings.GetNestedType("EyeContactGate", BindingFlags.NonPublic);
        var gate = Activator.CreateInstance(gateType, new object[] { .4, 1.8 });
        var observe = gateType.GetMethod("Observe");
        bool Look(int actor, bool eligible, double time) =>
            (bool)observe.Invoke(gate, new object[] { actor, eligible, time });
        Require(!Look(1, true, 0) && !Look(1, true, .39) && Look(1, true, .41) &&
            !Look(1, true, 1.0) && !Look(2, false, 7.0) && !Look(2, true, 7.2) && Look(2, true, 7.41),
            "eye-contact acknowledgement did not respect dwell and context");
        var fixture = new GameObject("Eye-contact selection");
        try
        {
            var gaze = fixture.AddComponent<AudienceGazeController>();
            var gazeType = typeof(AudienceGazeController);
            gazeType.GetField("headBone", Private).SetValue(gaze, fixture.transform);
            gazeType.GetField("gazeForwardReference", Private).SetValue(gaze, fixture.transform);
            var choose = gazeType.GetMethod("ChooseEyeContactStyle", Private);
            var create = bindings.GetMethod("CreateEyeContactCommands", BindingFlags.Static | BindingFlags.NonPublic);
            gaze.ApplyAudienceState(.25f, .25f, .30f);
            var cases = new[] { (.85f, "Gaze"), (.10f, "Nod"), (.10f, "Gaze"), (.35f, "Smile") };
            foreach (var (sample, expected) in cases)
            {
                var style = choose.Invoke(gaze, new object[] { false, sample });
                Require(style.ToString() == expected, "Unexpected eye-contact style for sample " + sample);
                var commands = (UnityCommandDto[])create.Invoke(null, new object[] { "audience_01", 3f, style });
                Require(commands.All(command => command.agent_id == "audience_01" &&
                    command.backchannel_vocal == BackchannelVocalCue.Silent),
                    "Eye contact did not stay with the observed listener");
                if (expected == "Nod") Require(commands.Any(command => command.layer == "Body"), "Nod command missing");
                if (expected == "Smile") Require(commands.Any(command => command.action_id == "face.eye_contact_smile"), "Smile command missing");
            }
            gaze.ApplyAudienceState(.25f, .25f, -.35f);
            Require(choose.Invoke(gaze, new object[] { false, .1f }).ToString() == "None", "Baseline cold listener reciprocated");
            var analytical = choose.Invoke(gaze, new object[] { true, .1f });
            Require(analytical.ToString() == "EvaluativeGaze", "Engaged skeptical listener broke eye contact");
            var measured = (UnityCommandDto[])create.Invoke(null, new object[] { "audience_01", 3f, analytical });
            Require(measured.Length == 2 && measured.Any(command => command.action_id == "face.withheld_approval") &&
                measured.Any(command => command.layer == "GazeHead" && command.duration >= 2f),
                "Evaluative look did not hold gaze with a restrained face");
            gaze.ApplyCriticalBias(.65f);
            gaze.ApplyAudienceState(.25f, .25f, .06f);
            Require(choose.Invoke(gaze, new object[] { true, .1f }).ToString() == "Gaze", "Immediate repeat did not become a steady gaze");
            Require(choose.Invoke(gaze, new object[] { true, .1f }).ToString() == "EvaluativeGaze", "Analytical listener smiled before being convinced");
            gaze.ApplyAudienceState(.25f, .25f, .36f);
            Require(choose.Invoke(gaze, new object[] { true, .30f }).ToString() == "Smile", "Convincing content could not receive warmth");
            gaze.ApplyCriticalBias(.2f);
            gaze.ApplyAudienceState(.25f, .25f, .04f);
            var neutralGlance = choose.Invoke(gaze, new object[] { true, .64f });
            var neutralCommands = (UnityCommandDto[])create.Invoke(null, new object[] { "audience_01", 3f, neutralGlance });
            Require(neutralGlance.ToString() == "GazeThenAway" && neutralCommands.Length == 1 &&
                neutralCommands[0].action_id == "gaze_head.presenter_mutual_gaze_then_away", "Neutral glance replayed a facial expression");
            gaze.ApplyCriticalBias(.7f);
            gaze.ApplyAudienceState(.35f, .25f, -.16f);
            var evaluativeGlance = choose.Invoke(gaze, new object[] { true, .55f });
            var evaluativeCommands = (UnityCommandDto[])create.Invoke(null, new object[] { "audience_01", 3f, evaluativeGlance });
            Require(evaluativeGlance.ToString() == "EvaluativeGazeThenAway" &&
                evaluativeCommands.Any(command => command.action_id == "face.withheld_approval") &&
                evaluativeCommands.Any(command => command.action_id == "gaze_head.presenter_mutual_gaze_then_away"),
                "Evaluative glance lost the appraisal face or the look away");
        }
        finally { Object.DestroyImmediate(fixture); }
        CheckContingentMutualGazeDispatch();
        File.AppendAllText(Report, "PASS head-ray tolerance, eye-contact dwell, gaze, nod, smile and reserved profiles\n");
    }

    static void CheckContingentMutualGazeDispatch()
    {
        var host = new GameObject("Live mutual gaze check");
        using var study = new StudyRecorder("000", new StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            var coordinator = host.AddComponent<AudienceReactionCoordinator>();
            var flow = host.AddComponent<PresentationFlowController>();
            var seating = host.AddComponent<AudienceSeating>();
            var bindings = host.AddComponent<PresentationAudienceBindings>();
            var actorObject = new GameObject("Listener");
            actorObject.transform.SetParent(host.transform);
            var body = actorObject.AddComponent<AudienceAnimationPlayer>();
            var gaze = actorObject.AddComponent<AudienceGazeController>();
            actorObject.AddComponent<LegacyAudienceEvcPlayer>().Configure(body);
            var actor = actorObject.AddComponent<AudienceAgent>();
            actor.Configure("audience_01", actor.ActionRegistry);
            seating.members = new[] { actor };
            var gazeType = typeof(AudienceGazeController);
            gazeType.GetField("headBone", Private).SetValue(gaze, actor.transform);
            gazeType.GetField("gazeForwardReference", Private).SetValue(gaze, actor.transform);
            gaze.ConfigureTargets(host.transform, null);
            gaze.ApplyAudienceState(0f, .25f, -.4f);
            double now = 0;
            var clock = new PresentationClock(() => now);
            clock.Start();
            study.StartRound(1, "A", "live mutual gaze");
            var flowType = typeof(PresentationFlowController);
            flowType.GetField("clock", Private).SetValue(flow, clock);
            flowType.GetField("study", Private).SetValue(flow, study);
            flowType.GetField("audienceCoordinator", Private).SetValue(flow, coordinator);
            flowType.GetProperty(nameof(PresentationFlowController.State)).SetValue(flow, PresentationFlowState.Running);
            var random = flowType.GetField("useRandomAudienceReactions", Private);
            var type = typeof(PresentationAudienceBindings);
            type.GetField("presentationFlow", Private).SetValue(bindings, flow);
            bindings.seating = seating;
            type.GetField("cachedGazes", Private).SetValue(bindings, new[] { gaze });
            coordinator.ConfigureAgents(seating.members);
            coordinator.SetClock(clock);
            coordinator.SetStudyRecorder(study);
            coordinator.SetServerMode(true);
            var acknowledge = type.GetMethod("AcknowledgePresenterLook", Private);
            var until = gazeType.GetField("mutualGazeUntil", Private);
            void Look(double time)
            {
                now = time;
                acknowledge.Invoke(bindings, new object[] { 0, clock.ElapsedSeconds });
            }
            random.SetValue(flow, true);
            Look(1.0); Look(1.1); Look(1.21);
            Require((float)until.GetValue(gaze) == 0f, "fixed replay responded to a live look");
            random.SetValue(flow, false);
            Look(2.0); Look(2.1);
            Require((float)until.GetValue(gaze) == 0f, "a quick head pass triggered mutual gaze");
            Look(2.21);
            float heldUntil = (float)until.GetValue(gaze);
            Require(heldUntil > 0f && float.IsFinite((float)gazeType.GetField("mutualGazeAwayAt", Private).GetValue(gaze)),
                "a reserved listener did not briefly return the gaze through the live coordinator");
            Look(3.0); Look(3.3);
            Require((float)until.GetValue(gaze) == heldUntil, "sustained gaze sent repeated acknowledgements");
            File.AppendAllText(Report, "PASS live mutual gaze dispatch, brief look away, no repetition, and fixed replay isolation\n");
        }
        finally { Object.DestroyImmediate(host); }
    }

    static void CheckEyeAimAndBlink()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        try
        {
            var gazeType = typeof(AudienceGazeController);
            var useLimits = gazeType.GetMethod("UsePresentationGazeLimits", Private);
            var aim = gazeType.GetMethod("ApplyEyeContactPose", Private);
            var restore = gazeType.GetMethod("RestoreAuthoredEyePose", Private);
            var presenter = new GameObject("Presenter eye target").transform;
            SceneManager.MoveGameObjectToScene(presenter.gameObject, scene);
            foreach (var path in Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", "Aud_*.prefab"))
            {
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var gaze = actor.GetComponent<AudienceGazeController>() ??
                    AudienceGazeController.AttachUnconfiguredActor(actor, presenter, null);
                useLimits.Invoke(gaze, null);
                Require(gaze.HasEyeContactRig, actor.name + " lacks both deforming eyes");
                var eye = (Transform)gazeType.GetField("leftEye", Private).GetValue(gaze);
                var reference = (Transform)gazeType.GetField("gazeForwardReference", Private).GetValue(gaze);
                presenter.position = eye.position + 3f * reference.forward + reference.right;
                var authored = eye.localRotation;
                aim.Invoke(gaze, new object[] { presenter, 1f / 60f });
                var firstStep = Quaternion.Angle(authored, eye.localRotation);
                Require(firstStep > 1f && firstStep < 5f, actor.name + " eye tracking jumped or stayed fixed");
                for (int frame = 0; frame < 10; frame++)
                {
                    restore.Invoke(gaze, null);
                    aim.Invoke(gaze, new object[] { presenter, 1f / 60f });
                }
                var angle = Quaternion.Angle(authored, eye.localRotation);
                Require(angle >= 12f && angle <= 14.1f, actor.name + " gaze offset did not converge within its limit");
                restore.Invoke(gaze, null);
                Require(Quaternion.Angle(authored, eye.localRotation) < .1f, actor.name + " eye pose did not restore");
                Object.DestroyImmediate(actor);
            }

            var blink = typeof(AudienceAnimationPlayer).GetMethod("NaturalBlinkClosure", BindingFlags.Static | BindingFlags.NonPublic);
            float Closure(float age) => (float)blink.Invoke(null, new object[] { age, .080f, .130f, .027f });
            Require(Closure(0f) == 0f && Mathf.Abs(Closure(.04f) - .5f) < .001f &&
                Closure(.08f) == 1f && Closure(.10f) == 1f && Mathf.Abs(Closure(.172f) - .5f) < .001f &&
                Closure(.24f) == 0f, "blink did not close quickly, hold briefly and reopen more slowly");
            File.AppendAllText(Report, "PASS all ten deforming eye rigs: smooth convergence, angle limit, authored pose restore; asymmetric blink envelope\n");
        }
        catch (Exception error) { File.AppendAllText(Report, "FAIL " + error + "\n"); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    static void CheckEyelidRecoveryAndListeningPosture()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        using var study = new StudyRecorder("000", new StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            var type = typeof(AudienceAnimationPlayer);
            var clock = new PresentationClock();
            clock.Start();
            study.StartRound(1, "A", "eyelid and listening posture check");
            foreach (string actorId in new[] { "M_01", "W_01" })
            {
                string path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", $"Aud_{actorId}_*.prefab").Single();
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                Require((bool)type.GetMethod("CreateAnimationGraph", Private).Invoke(body, null), "test pose graph missing");
                var graph = (PlayableGraph)type.GetField("playableGraph", Private).GetValue(body);
                try
                {
                    body.ConfigureStudy(study, clock, "audience_02");
                    (SkinnedMeshRenderer mesh, int index) FindShape(string key)
                    {
                        foreach (var renderer in actor.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                            for (int i = 0; renderer.sharedMesh && i < renderer.sharedMesh.blendShapeCount; i++)
                                if (AudienceAnimationCatalog.BlendShapeKey(renderer.sharedMesh.GetBlendShapeName(i)) == key)
                                    return (renderer, i);
                        throw new InvalidOperationException(actorId + " missing " + key);
                    }
                    var (lid, lidIndex) = FindShape("eyeBlinkLeft");
                    var (smile, smileIndex) = FindShape("mouthSmileLeft");
                    var (brow, browIndex) = FindShape("browDownLeft");
                    var advance = type.GetMethod("Advance", Private);
                    type.GetMethod("CacheEyelidShapes", Private).Invoke(body, null);
                    var close = type.GetMethod("ApplyLidClosure", Private);
                    lid.SetBlendShapeWeight(lidIndex, 12f);
                    close.Invoke(body, new object[] { 95f });
                    Require(lid.GetBlendShapeWeight(lidIndex) >= 94f, actorId + " blink did not reach the lids");
                    advance.Invoke(body, new object[] { 1f / 60f });
                    Require(lid.GetBlendShapeWeight(lidIndex) == 12f, actorId + " blink weight stuck on the next frame");
                    lid.SetBlendShapeWeight(lidIndex, 52f);
                    close.Invoke(body, new object[] { 18f });
                    Require(lid.GetBlendShapeWeight(lidIndex) == 52f, actorId + " lowered-lid layer overwrote authored closure");

                    smile.SetBlendShapeWeight(smileIndex, 42f);
                    brow.SetBlendShapeWeight(browIndex, 0f);
                    type.GetField("listeningPostureBlend", Private).SetValue(body, 1f);
                    type.GetMethod("ApplyListeningPostureFace", Private).Invoke(body, null);
                    Require(smile.GetBlendShapeWeight(smileIndex) < 3f && brow.GetBlendShapeWeight(browIndex) > 20f,
                        actorId + " focused listening still looked like a smile");
                    advance.Invoke(body, new object[] { 1f / 60f });
                    Require(smile.GetBlendShapeWeight(smileIndex) == 42f && brow.GetBlendShapeWeight(browIndex) == 0f,
                        actorId + " listening posture was not restored before the next animation update");
                }
                finally { if (graph.IsValid()) graph.Destroy(); }
            }
            File.AppendAllText(Report, "PASS trained face meshes: blink release, authored eyelid fallback and focused listening smile/brow layers\n");
        }
        catch (Exception error) { File.AppendAllText(Report, "FAIL " + error + "\n"); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    static void CheckSharedLaughStarts()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var graphs = new System.Collections.Generic.List<PlayableGraph>();
        using var study = new Rehear.Evc.Presentation.StudyRecorder("000",
            new Rehear.Evc.Presentation.StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            study.StartRound(1, "A", "shared laugh timing check");
            var host = new GameObject("Laugh scheduling check");
            SceneManager.MoveGameObjectToScene(host, scene);
            var coordinator = host.AddComponent<AudienceReactionCoordinator>();
            double now = 12;
            var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
            now = 0;
            clock.Start();
            now = 12;
            coordinator.SetClock(clock);
            coordinator.SetStudyRecorder(study);
            var bodyType = typeof(AudienceAnimationPlayer);
            var coordinatorType = typeof(AudienceReactionCoordinator);
            var play = coordinatorType.GetMethod("ExecuteGroupAtAbsoluteTime", Private);
            var latest = (System.Collections.Generic.Dictionary<string, int>)coordinatorType
                .GetField("latestAgentVersion", Private).GetValue(coordinator);
            var agents = new System.Collections.Generic.List<AudienceAgent>();
            var commands = new System.Collections.Generic.List<UnityCommandDto>();
            foreach (string profile in new[] { "M_01", "W_01" })
            {
                var path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", $"Aud_{profile}_*.prefab").Single();
                var go = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var body = go.GetComponent<AudienceAnimationPlayer>();
                body.enabled = true;
                var adapter = go.GetComponent<LegacyAudienceEvcPlayer>() ?? go.AddComponent<LegacyAudienceEvcPlayer>();
                var agent = go.GetComponent<AudienceAgent>() ?? go.AddComponent<AudienceAgent>();
                adapter.Configure(body);
                string id = "audience_0" + (agents.Count + 1);
                agent.Configure(id, null);
                agents.Add(agent);
                latest[id] = 1;
                body.ConfigureStudy(study, clock, id);
                bodyType.GetMethod("UsePresentationMotionLimits", Private).Invoke(body, null);
                Require((bool)bodyType.GetMethod("CreateAnimationGraph", Private).Invoke(body, null), "laugh graph missing");
                graphs.Add((PlayableGraph)bodyType.GetField("playableGraph", Private).GetValue(body));
                string variation = (string)bodyType.GetMethod("PickLaughVariation", Private).Invoke(body, null);
                Require(!string.IsNullOrEmpty(variation), "authored laugh missing");
                commands.Add(new UnityCommandDto { agent_id = id, start_time = 12, layer = "Body",
                    action_id = "body.laugh", selected_variation_id = variation, blend_mode = "override",
                    duration = 5f, intensity = .9f, backchannel_vocal = BackchannelVocalCue.Laugh });
            }
            coordinator.ConfigureAgents(agents.ToArray());
            void PlayAt(int index, double offset)
            {
                var group = new System.Collections.Generic.List<UnityCommandDto> { commands[index] };
                var dispatch = (System.Collections.IEnumerator)play.Invoke(coordinator, new object[] {
                    "laugh-" + index, group, 1, offset, false, false, false, false, false, false, null, true
                });
                Require(!dispatch.MoveNext(), "shared laugh was delayed by ordinary motion spacing");
            }
            PlayAt(0, 0);
            now = 12.85;
            PlayAt(1, .85);
            study.Dispose();
            var log = File.ReadAllText(Path.Combine(study.Folder, "events.jsonl"));
            Require(log.Split('\n').Count(line => line.Contains("\"event_type\":\"motion_onset\"")) == 2,
                "two authored laughs did not start");
            File.WriteAllText("Temp/RehearSharedLaugh.txt", "PASS: authored Unity laugh starts at 12.00 s and 12.85 s.");
        }
        catch (Exception error) { File.WriteAllText("Temp/RehearSharedLaugh.txt", "FAIL " + error); }
        finally
        {
            foreach (var graph in graphs) if (graph.IsValid()) graph.Destroy();
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    static void CheckShortStudyNod(AudienceAnimationPlayer body, AudienceGazeController gaze,
        PlayableGraph graph, Transform forward, string actor)
    {
        var type = typeof(AudienceAnimationPlayer);
        var advance = type.GetMethod("Advance", Private);
        var target = type.GetField("target", Private);
        var studyClock = type.GetField("studyClock", Private);
        var restoreGaze = typeof(AudienceGazeController).GetMethod("RestoreAuthoredHeadPose", Private);
        type.GetMethod("UsePresentationMotionLimits", Private).Invoke(body, null);
        var clock = new Rehear.Evc.Presentation.PresentationClock();
        clock.Start();
        studyClock.SetValue(body, clock);
        foreach (float step in new[] { 1f / 60f, .1f })
        {
            body.StopAction();
            gaze.ResetManualGaze();
            gaze.ApplyServerGaze("presenter", 10f, 0f);
            type.GetField("headNodCooldown", Private).SetValue(body, 0f);
            Require(body.PlayServerVariation("BL_01.neutral_listening", 2f, 1f), actor + " core rejected");
            float Pitch() => Mathf.Asin(Mathf.Clamp(forward.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            void Frame(float clock)
            {
                restoreGaze.Invoke(gaze, null);
                advance.Invoke(body, new object[] { step });
                graph.Evaluate(step);
                gaze.ApplyGaze(step, clock);
            }
            for (int frame = 1; frame <= Mathf.CeilToInt(3f / step); frame++) Frame(frame * step);
            float initial = Pitch(), peak = 0f, first = -1f, settled = -1f, peakBody = 0f;
            var core = type.GetField("core", Private).GetValue(body);
            Require(body.PlayServerVariation("CT_01.comprehension_nod", 1.2f, 1f), actor + " study nod rejected");
            var nod = target.GetValue(body);
            Require((float)nod.GetType().GetField("shortNodDuration").GetValue(nod) > 0f, actor + " short clip duration not set");
            int node = (int)nod.GetType().GetField("port").GetValue(nod);
            var mixer = (UnityEngine.Animations.AnimationMixerPlayable)type.GetField("mixer", Private).GetValue(body);
            for (int frame = 1; frame <= Mathf.CeilToInt(1.9f / step); frame++)
            {
                float age = frame * step;
                Frame(3f + age);
                float change = Mathf.Abs(Pitch() - initial);
                peak = Mathf.Max(peak, change);
                float weight = mixer.GetInput(node).IsValid() ? mixer.GetInputWeight(node) : 0f;
                peakBody = Mathf.Max(peakBody, weight);
                if (first < 0f && change >= 2f) first = age;
                if (settled < 0f && age >= 1f && ReferenceEquals(target.GetValue(body), core) &&
                    weight < .001f) settled = age;
            }
            string measured = $"visible={first:F2}s, peak={peak:F1}deg, body={peakBody:F2}, settled={settled:F2}s";
            Require(first > 0f && first <= .6f && peak >= 4f, actor + " short nod timing: " + measured);
            Require(peakBody > .95f, actor + " authored body blend was reduced: " + measured);
            Require(settled >= 1f && settled <= 1.65f + step,
                actor + " nod did not return to its listening pose: " + measured);
            File.AppendAllText(Report, $"PASS {actor} study nod {1f/step:F0} Hz: {measured}\n");
        }
        studyClock.SetValue(body, null);
    }

    static void CheckTypingSlideLook(AudienceAnimationPlayer body, AudienceGazeController gaze, PlayableGraph graph,
        GameObject actor, Transform slide, string name)
    {
        body.StopAction();
        var assignment = actor.GetComponent<AudienceSeatAssignment>();
        if (!assignment) assignment = actor.AddComponent<AudienceSeatAssignment>();
        var seatObject = new GameObject("Typing look regression seat");
        SceneManager.MoveGameObjectToScene(seatObject, actor.scene);
        var previous = assignment.Seat;
        try
        {
            seatObject.transform.SetPositionAndRotation(actor.transform.position, actor.transform.rotation);
            var seat = seatObject.AddComponent<AudienceSeat>();
            var keyboard = new GameObject("Keyboard anchor").transform;
            keyboard.SetParent(seatObject.transform, false);
            keyboard.localPosition = new Vector3(0, .73f, .55f);
            seat.laptopAnchor = keyboard;
            seat.Assign(assignment, true);
            assignment.Assign(seat);
            gaze.ResetManualGaze();
            Require(body.PlayServerVariation("ACT_01.laptoptyping", 6f, 1f), name + " typing rejected");
            var advance = typeof(AudienceAnimationPlayer).GetMethod("Advance", Private);
            var restore = typeof(AudienceGazeController).GetMethod("RestoreAuthoredHeadPose", Private);
            var forward = (Transform)typeof(AudienceGazeController).GetField("gazeForwardReference", Private).GetValue(gaze);
            var lookUp = typeof(AudienceGazeController).GetMethod("TryLookUpFromTyping", Private);
            const float step = 1f / 60f;
            float clock = 0;
            void Frame()
            {
                restore.Invoke(gaze, null);
                advance.Invoke(body, new object[] { step });
                graph.Evaluate(step);
                body.ApplyPropPoses();
                gaze.ApplyGaze(step, clock += step);
            }
            for (int i = 0; i < 150; i++) Frame();
            var targetField = typeof(AudienceAnimationPlayer).GetField("target", Private);
            object typing = targetField.GetValue(body);
            Require(typing != null, name + " typing never entered");
            float before = Vector3.Angle(forward.forward, slide.position - forward.position);
            Require((bool)lookUp.Invoke(gaze, new object[] { 1.8f }), name + " could not glance up from typing");
            Require(!(bool)lookUp.Invoke(gaze, new object[] { 1.8f }), name + " restarted the same look");
            var look = targetField.GetValue(body);
            var lookClip = (AnimationClip)look.GetType().GetField("clip").GetValue(look);
            Require(AssetDatabase.GetAssetPath(lookClip).Contains("ClaudeReview/ACT_01_TypingPauseLook"),
                name + " did not use the authored typing transition");
            for (int i = 0; i < 145; i++) Frame();
            Require((float)typeof(AudienceAnimationPlayer).GetField("typingAudioGain", Private).GetValue(body) < .01f,
                name + " typing sound continued while hands rested");
            var finger = actor.GetComponentsInChildren<Transform>().First(t => t.name == "index_02_r");
            var restingFinger = finger.localRotation;
            for (int i = 0; i < 12; i++) Frame();
            Require(Quaternion.Angle(restingFinger, finger.localRotation) < 1f,
                name + " fingers kept typing in the look hold");
            float afterLook = Vector3.Angle(forward.forward, slide.position - forward.position);
            Require(afterLook < before - 4,
                name + $" did not look toward the slide: before={before:F1}, after={afterLook:F1}");
            for (int i = 0; i < 270; i++) Frame();
            var resumed = targetField.GetValue(body);
            Require(resumed != null && (string)resumed.GetType().GetField("variation").GetValue(resumed) == "ACT_01.laptoptyping",
                name + " did not restore the original typing action");
            var playable = (UnityEngine.Animations.AnimationClipPlayable)resumed.GetType().GetField("playable").GetValue(resumed);
            double resumedTime = playable.GetTime();
            Frame();
            Require(playable.GetTime() > resumedTime && playable.GetSpeed() == 1,
                name + " did not resume typing after returning to the keyboard");
            Require((bool)lookUp.Invoke(gaze, new object[] { 2.1f }), name + " second typing look rejected");
            body.StopAction();
            for (int i = 0; i < 420; i++) Frame();
            Require(targetField.GetValue(body) == null, name + " typing resumed after cancellation");
            Require(!(bool)typeof(AudienceAnimationPlayer).GetProperty("IsLookingUpFromTyping", Private).GetValue(body),
                name + " kept the typing look after interruption");
            File.AppendAllText(Report, $"PASS {name} authored typing pause: resting fingers and muted typing, slide error {before:F1}->{afterLook:F1} degrees, return and resume at 1x, cancellation\n");
        }
        finally
        {
            assignment.Assign(previous);
            Object.DestroyImmediate(seatObject);
        }
    }

    static void CheckAuthoredPoseTransitions(AudienceAnimationPlayer body, PlayableGraph graph, GameObject actor, string name)
    {
        var type = typeof(AudienceAnimationPlayer);
        var targetField = type.GetField("target", Private);
        var advance = type.GetMethod("Advance", Private);
        var play = type.GetMethod("PlayClip", Private);
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        const float dt = 1f / 60f;
        void Step(float seconds)
        {
            for (int i = 0; i < Mathf.CeilToInt(seconds / dt); i++)
            {
                advance.Invoke(body, new object[] { dt });
                graph.Evaluate(dt);
            }
        }
        object Read(object voice, string field) => voice.GetType().GetField(field).GetValue(voice);
        void Start(string id)
        {
            Require(catalog.TryGetClip(id, body.Gender, out var clip), name + " missing " + id);
            play.Invoke(body, new object[] { id, clip, 60f, 1f, null, .22f, false, false, false });
        }
        var ids = new[] { "CT_05.trying_to_understand", "CT_05.confused_glance", "CT_05.head_tilt_recheck",
            "EM_07.closed_posture_negative", "AL_03.low_engagement_positive" };
        foreach (string id in ids)
        {
            body.StopAction(); Step(4f);
            Start(id);
            var voice = targetField.GetValue(body);
            Require(voice != null && AssetDatabase.GetAssetPath((AnimationClip)Read(voice, "clip")).Contains("ClaudeReview/"),
                name + " catalog still uses the old pose: " + id);
            Step(1.9f);
            var hold = (Vector2)Read(voice, "poseHoldRange");
            Step(hold.y - hold.x + .4f);
            var playable = (UnityEngine.Animations.AnimationClipPlayable)Read(voice, "playable");
            Require(playable.GetTime() >= hold.x && playable.GetTime() < hold.y && playable.GetSpeed() == 1,
                name + " pose did not loop only the hold interval: " + id);
            Start("BL_01.neutral_listening");
            Require(ReferenceEquals(voice, targetField.GetValue(body)) && (bool)Read(voice, "poseExiting"),
                name + " skipped the authored unfold/lean-back exit: " + id);
            var queued = type.GetField("deferredPoseTarget", Private).GetValue(body);
            Require(queued != null && ((UnityEngine.Animations.AnimationClipPlayable)Read(queued, "playable")).GetSpeed() == 0,
                name + " next pose was not paused while waiting");
            double queuedTime = ((UnityEngine.Animations.AnimationClipPlayable)Read(queued, "playable")).GetTime();
            Step(.25f);
            Require(Math.Abs(((UnityEngine.Animations.AnimationClipPlayable)Read(queued, "playable")).GetTime() - queuedTime) < .001,
                name + " next pose advanced invisibly while waiting");
            Step(2.2f);
            Require(ReferenceEquals(queued, targetField.GetValue(body)) &&
                !(bool)type.GetField("awaitingPoseExit", Private).GetValue(body), name + " exit never completed: " + id);
            body.StopAction(); Step(4f);
            Start(id); Step(.5f);
            body.StopAction();
            voice = targetField.GetValue(body);
            Require(voice != null && ((UnityEngine.Animations.AnimationClipPlayable)Read(voice, "playable")).GetSpeed() < 0,
                name + " interrupted entry did not return along its authored path");
            Step(1.2f);
            Require(targetField.GetValue(body) == null, name + " interrupted entry got stuck: " + id);
            File.AppendAllText(Report, $"PASS {name} {id}: entry, hold-only loop, authored exit, queued neutral handoff, interrupted entry\n");
        }
        foreach (string id in new[] { "ACT_01.laptoptyping", "ACT_09.note_taking" })
        {
            Require(catalog.TryGetClip(id, body.Gender, out var clip) && clip.isLooping &&
                !AssetDatabase.GetAssetPath(clip).Contains("ClaudeReview/"), name + " existing writing loop replaced: " + id);
        }
        File.AppendAllText(Report, $"PASS {name} original typing and note-taking loops preserved\n");
    }

    static void CheckFoldedReview()
    {
        string report = "Temp/RehearFoldedReview.txt";
        var scene = EditorSceneManager.NewPreviewScene();
        var type = typeof(AudienceAnimationPlayer);
        try
        {
            var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
            foreach (string actorId in new[] { "M_01", "W_01" })
            {
                string path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", $"Aud_{actorId}_*.prefab").Single();
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(
                    AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                body.enabled = true;
                Require((bool)type.GetMethod("CreateAnimationGraph", Private).Invoke(body, null), actorId + " no graph");
                var graph = (PlayableGraph)type.GetField("playableGraph", Private).GetValue(body);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                try
                {
                    const string review = AudienceAnimationCatalog.FoldedArmsReview;
                    const float duration = 7.2f, step = 1f / 60f;
                    Require(catalog.TryResolveClip(review, body.Gender, out var clip, out var canonical) && canonical == review &&
                        AssetDatabase.GetAssetPath(clip).Contains("EM_07_ClosedPosture_EntryExit"), actorId + " review clip missing");
                    var advance = type.GetMethod("Advance", Private);
                    var target = type.GetField("target", Private);
                    var core = type.GetField("core", Private);
                    void Frame(float seconds)
                    {
                        for (int i = 0; i < Mathf.CeilToInt(seconds / step); i++)
                        {
                            advance.Invoke(body, new object[] { step });
                            graph.Evaluate(step);
                        }
                    }
                    Require(body.PlayServerVariation("BL_01.neutral_listening", 6f, 1f), actorId + " rest pose rejected");
                    Frame(3f);
                    var listening = core.GetValue(body);
                    Require(listening != null && body.PlayServerVariation(review, duration, 1f,
                        vocalCue: BackchannelVocalCue.Silent), actorId + " body command rejected");
                    var current = target.GetValue(body);
                    Require(current != null && !ReferenceEquals(current, listening) && ReferenceEquals(listening, core.GetValue(body)),
                        actorId + " review replaced the core pose");
                    Frame(2f);
                    var playable = (UnityEngine.Animations.AnimationClipPlayable)current.GetType().GetField("playable").GetValue(current);
                    Require(playable.GetTime() > catalog.PoseHoldRange(review, body.Gender).x,
                        actorId + " cross entry did not reach the held pose");
                    Frame(duration - 2f + .05f);
                    Require((bool)current.GetType().GetField("poseExiting").GetValue(current), actorId + " missing uncrossing");
                    Frame(2.4f);
                    Require(ReferenceEquals(listening, target.GetValue(body)), actorId + " review failed to return");
                }
                finally { if (graph.IsValid()) graph.Destroy(); }
            }
            File.WriteAllText(report, "PASS both Unity rigs use the authored entry, timed hold and uncrossing.");
        }
        catch (Exception error) { File.WriteAllText(report, "FAIL " + error); }
        finally { EditorSceneManager.ClosePreviewScene(scene); }
    }

    static void CheckContentSlideGlance(AudienceGazeController gaze, PlayableGraph graph,
        Transform forward, Transform presenter, Transform slide, string actor)
    {
        const float step = 1f / 60f;
        gaze.ResetManualGaze();
        gaze.ApplyAudienceState(1f, 1f);
        float SlideError() => Vector3.Angle(forward.forward, slide.position - forward.position);
        bool Apply(string action, float clock, float duration) => gaze.ApplyServerGaze(action, duration, clock);
        void Simulate(float from, int frames)
        {
            for (int frame = 1; frame <= frames; frame++)
            {
                graph.Evaluate(step);
                gaze.ApplyGaze(step, from + frame * step);
            }
        }
        Require(Apply("gaze_head.presenter_eye_contact", 10f, 2f), actor + " presenter gaze rejected");
        Simulate(10f, 150);
        float before = SlideError();
        Require(Apply("gaze_head.attentive_slide_check", 13f, 1.6f), actor + " slide content cue rejected");
        Simulate(13f, 90);
        float during = SlideError();
        Simulate(14.5f, 150);
        float after = Vector3.Angle(forward.forward, presenter.position - forward.position);
        Require(before - during > 10f && after < 20f, $"{actor} slide glance {before:F1}/{during:F1}/{after:F1} deg");
        File.AppendAllText(Report, $"PASS {actor} content slide glance {before:F1}->{during:F1} deg, presenter return {after:F1} deg\n");
    }

    static void CheckSlideComprehensionReturn(AudienceAnimationPlayer body, AudienceGazeController gaze,
        PlayableGraph graph, Transform forward, Transform presenter, Transform slide, string actor)
    {
        const float step = 1f / 60f;
        double now = 0;
        var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
        clock.Start();
        body.ConfigureStudy(null, clock, "test");
        var advance = typeof(AudienceAnimationPlayer).GetMethod("Advance", Private);
        var prepare = typeof(AudienceGazeController).GetMethod("PrepareSlideComprehension", Private);
        var returnToPresenter = typeof(AudienceGazeController).GetMethod("ReturnToPresenterForComprehension", Private);
        var nodPitch = typeof(AudienceAnimationPlayer).GetProperty("UnderstandingNodPitch", Private);
        var shortNod = typeof(AudienceAnimationPlayer).GetProperty("HasShortComprehensionNod", Private);
        typeof(AudienceAnimationPlayer).GetField("headNodCooldown", Private).SetValue(body, 0f);
        gaze.ResetManualGaze();
        body.StopAction();
        gaze.ApplyAudienceState(1f, 1f);
        void Frame()
        {
            now += step;
            advance.Invoke(body, new object[] { step });
            graph.Evaluate(step);
            gaze.ApplyGaze(step, (float)now);
        }
        float Error(Transform target) => Vector3.Angle(forward.forward, target.position - forward.position);
        Require(gaze.ApplyServerGaze("gaze_head.presenter_eye_contact", 2f, 0f), actor + " initial presenter gaze rejected");
        for (int i = 0; i < 120; i++) Frame();
        float before = Error(slide);
        bool Prepare() => (bool)prepare.Invoke(gaze, new object[] { .7f, (float)now });
        Require(Prepare(), actor + " slide preparation rejected");
        for (int i = 0; i < 42; i++) Frame();
        float during = Error(slide);
        Require(body.PlayServerVariation("CT_01.comprehension_nod", 1.2f, 1f), actor + " authored nod rejected");
        returnToPresenter.Invoke(gaze, new object[] { true, (float)now });
        Require(!Prepare(), actor + " return was interrupted by a slide cue");
        float weight = 0f, lowPitch = 90f, highPitch = -90f;
        for (int i = 0; i < 96; i++)
        {
            Frame();
            weight = Mathf.Max(weight, body.HeadNodWeight);
            Require((float)nodPitch.GetValue(body) == 0f, actor + " authored nod had a procedural pitch overlay");
            float pitch = Mathf.Asin(Mathf.Clamp(forward.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            lowPitch = Mathf.Min(lowPitch, pitch);
            highPitch = Mathf.Max(highPitch, pitch);
        }
        float after = Error(presenter);
        Require(before - during > 7f && after < 24f && weight > .95f && highPitch - lowPitch > 2f &&
            !(bool)shortNod.GetValue(body),
            $"{actor} authored slide return: {before:F1}/{during:F1}/{after:F1} deg, nod {highPitch-lowPitch:F1} deg");
        body.ConfigureStudy(null, null, null);
        File.AppendAllText(Report, $"PASS {actor} authored slide return: {before:F1}->{during:F1} deg, presenter {after:F1} deg, nod {highPitch-lowPitch:F1} deg\n");
    }

    static void CheckPresentationTargets()
    {
        foreach (var name in new[] { "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            var scene = EditorSceneManager.OpenPreviewScene($"Assets/01_Scene/{name}.unity");
            try
            {
                var roots = scene.GetRootGameObjects();
                var bindings = roots.SelectMany(root => root.GetComponentsInChildren<PresentationAudienceBindings>(true)).Single();
                var manager = roots.SelectMany(root => root.GetComponentsInChildren<PresentationManager>(true)).Single();
                Require(bindings.presenterTarget && bindings.presenterTarget.CompareTag("MainCamera") &&
                    bindings.presenterTarget.GetComponent<Camera>(), name + " presenter target is not the XR Main Camera");
                Require(bindings.slideTarget && bindings.slideTarget.name == "Slide" &&
                    bindings.slideTarget.Find("SlideScreen") is RectTransform screen &&
                    manager.slideScreen && screen == manager.slideScreen.rectTransform &&
                    manager.deskScreen && screen != manager.deskScreen.rectTransform,
                    name + " gaze target is not the wall screen");
                File.AppendAllText(Report, $"PASS {name} XR Main Camera and wall Slide/SlideScreen targets\n");
                CheckFixedDeskSlide(manager, name);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }
    }

    static void CheckFixedDeskSlide(PresentationManager manager, string name)
    {
        var desk = manager.deskScreen.rectTransform;
        var prompter = (RectTransform)desk.parent.Find("Panel_Script_New");
        var housing = desk.Find("DisplayHousing");
        var size = desk.rect.size;
        var prompterSize = prompter.rect.size;
        var housingScale = housing.localScale;
        float WorldWidth(RectTransform rect) => rect.TransformVector(Vector3.right * rect.rect.width).magnitude;
        Require(Mathf.Abs(WorldWidth(desk) - WorldWidth(prompter)) < .001f,
            name + " desk slide and prompter widths differ");
        var fit = typeof(PresentationManager).GetMethod("FitDeskSlide", Private);
        var pointer = typeof(PresentationManager).Assembly.GetType("SlideLaserPointer", throwOnError: true);
        var map = pointer.GetMethod("TryMapFocus", BindingFlags.Static | BindingFlags.NonPublic);
        foreach (var dimensions in new[] { new Vector2Int(16, 9), new Vector2Int(6, 16) })
        {
            var slide = new Texture2D(dimensions.x, dimensions.y);
            try
            {
                fit.Invoke(manager, new object[] { slide });
                Require(desk.rect.size == size && housing.localScale == housingScale && prompter.rect.size == prompterSize,
                    name + " frame or prompter changes with slide aspect");
                Rect uv = manager.deskScreen.uvRect;
                Vector2 expected = new(.17f, .81f);
                Vector2 deskPoint = Rect.PointToNormalized(uv, expected);
                var arguments = new object[] { uv, new Rect(0, 0, 1, 1), deskPoint, Vector2.zero };
                Require((bool)map.Invoke(null, arguments) && Vector2.Distance(expected, (Vector2)arguments[3]) < .0001f,
                    name + " a letterboxed slide maps the laser to the wrong wall point");
                if (dimensions.x < dimensions.y)
                    Require(uv.width > 1f && !(bool)map.Invoke(null, new object[] { uv, new Rect(0, 0, 1, 1), Vector2.zero, Vector2.zero }),
                        name + " the laser should not point outside the portrait slide");
            }
            finally { Object.DestroyImmediate(slide); }
        }
        File.AppendAllText(Report, $"PASS {name} landscape/portrait keep the same desk and prompter widths and map laser coordinates\n");
    }

    static void CheckWallSlideLook(AudienceGazeController gaze, PlayableGraph graph, Transform forward,
        Transform presenter, Transform slide, string name)
    {
        var type = typeof(AudienceGazeController);
        type.GetMethod("UsePresentationGazeLimits", Private).Invoke(gaze, null);
        var restore = type.GetMethod("RestoreAuthoredHeadPose", Private);
        gaze.ApplyAudienceState(.8f, .75f);
        slide.position += Vector3.up * .8f;

        const string Look = "gaze_head.attentive_slide_check";
        float Error(Transform target) => Vector3.Angle(forward.forward, target.position - forward.position);
        void Frames(int first, int end)
        {
            for (int i = first; i < end; i++)
            {
                restore.Invoke(gaze, null);
                graph.Evaluate(1f / 60f);
                gaze.ApplyGaze(1f / 60f, i / 60f);
            }
        }

        Require(gaze.ApplyServerGaze("gaze_head.presenter_eye_contact", 1.5f, 0f), name + " initial eye contact rejected");
        Frames(0, 120);
        Require(gaze.ApplyServerGaze("gaze_head.presenter_eye_contact", .5f, 2f) &&
            !gaze.ApplyServerGaze(Look, 4.2f, 2.1f), name + " wall glance interrupted eye contact");
        Frames(120, 156);
        float before = Error(slide);
        Require(gaze.ApplyServerGaze(Look, 4.2f, 2.6f), name + " wall glance rejected");
        Frames(156, 294);
        float during = Error(slide);
        Frames(294, 390);
        float late = Error(slide);
        Frames(390, 532);
        float returned = Error(presenter);
        Require(before - during > 14f && during < 17f && late < 17f && returned < 16f,
            $"{name} wall glance or return missed: {before:F1}/{during:F1}/{late:F1}/{returned:F1} deg");
        File.AppendAllText(Report, $"PASS {name} wall look {before:F1}->{during:F1} deg, held {late:F1}, presenter return {returned:F1}\n");
    }

    static void CheckPointingLook(AudienceGazeController gaze, PlayableGraph graph, Transform forward,
        Transform presenter, Transform slide, string name)
    {
        var type = typeof(AudienceGazeController);
        var laserType = type.Assembly.GetType("SlideLaserPointer", throwOnError: true);
        var laser = slide.gameObject.AddComponent(laserType);
        var screen = new GameObject("SlideScreen", typeof(RectTransform)).GetComponent<RectTransform>();
        screen.SetParent(slide, false);
        screen.sizeDelta = new Vector2(1.8f, .9f);
        slide.rotation = Quaternion.LookRotation(slide.position - forward.position, Vector3.up);
        gaze.ConfigureTargets(presenter, slide);
        gaze.ResetManualGaze();
        type.GetMethod("ConfigureSlideLaser", Private).Invoke(gaze, new object[] { laser });
        laserType.GetProperty("AllowAim", Private).SetValue(laser, (Func<bool>)(() => true));
        var actor = gaze.GetComponentInParent<AudienceAgent>();
        var legacy = actor.GetComponent<LegacyAudienceEvcPlayer>() ?? actor.gameObject.AddComponent<LegacyAudienceEvcPlayer>();
        legacy.Configure(actor.GetComponent<AudienceAnimationPlayer>());
        actor.Configure("audience_01", actor.ActionRegistry);
        var flowObject = new GameObject("Pointer flow check");
        SceneManager.MoveGameObjectToScene(flowObject, slide.gameObject.scene);
        var coordinator = flowObject.AddComponent<AudienceReactionCoordinator>();
        var flow = flowObject.AddComponent<PresentationFlowController>();
        bool randomAudience = name.StartsWith("Aud_W_", StringComparison.Ordinal);
        typeof(PresentationFlowController).GetField("useRandomAudienceReactions", Private).SetValue(flow, randomAudience);
        typeof(PresentationFlowController).GetField("audienceCoordinator", Private).SetValue(flow, coordinator);
        typeof(PresentationFlowController).GetProperty(nameof(PresentationFlowController.State)).SetValue(flow, PresentationFlowState.Running);
        coordinator.ConfigureAgents(new[] { actor });
        coordinator.SetClock(flow.Clock);
        coordinator.SetServerMode(true);
        ((PresentationClock)flow.Clock).Start();
        var hasHit = laserType.GetProperty("HasHit", Private);
        var restore = type.GetMethod("RestoreAuthoredHeadPose", Private);
        Vector2 left = new(.12f, .5f), right = new(.88f, .5f);
        Vector3 Position(Vector2 focus) => screen.TransformPoint((focus - Vector2.one * .5f) * screen.rect.size);
        void Aim(Vector2 focus)
        {
            hasHit.SetValue(laser, true);
            laserType.GetField("wallFocus", Private).SetValue(laser, focus);
            laserType.GetField("wallPoint", Private).SetValue(laser, Position(focus));
        }

        float start = Time.unscaledTime;
        void Frames(int first, int end)
        {
            for (int i = first; i < end; i++)
            {
                restore.Invoke(gaze, null);
                graph.Evaluate(1f / 60f);
                gaze.ApplyGaze(1f / 60f, start + i / 60f);
            }
        }

        var command = new UnityCommandDto
        {
            agent_id = actor.AgentId, layer = "GazeHead", action_id = AudienceReactionCoordinator.SlideLaserAction,
            selected_variation_id = AudienceReactionCoordinator.SlideLaserAction, blend_mode = "override",
            duration = 4f, intensity = 1f, has_slide_focus = true, slide_focus_x = left.x, slide_focus_y = left.y
        };
        Require(!flow.SubmitSlideLaserLook(command),
            name + " accepted a pointer command before the laser hit the slide");
        Aim(left);
        Require(flow.SubmitSlideLaserLook(command),
            name + " live pointer rejected");
        Frames(0, 285);
        float leftError = Vector3.Angle(forward.forward, Position(left) - forward.position);
        Aim(right);
        Frames(285, 385);
        float rightError = Vector3.Angle(forward.forward, Position(right) - forward.position);
        float oldError = Vector3.Angle(forward.forward, Position(left) - forward.position);
        hasHit.SetValue(laser, false);
        Frames(385, 535);
        float released = Vector3.Angle(forward.forward, presenter.position - forward.position);
        Require(leftError < 15f && rightError < 15f && oldError - rightError > 10f,
            $"{name} pointer target missed after a sustained aim: left {leftError:F1}, right {rightError:F1}, old point {oldError:F1} deg");
        Require(released < 18f, $"{name} did not return to the presenter after release: {released:F1} deg");
        File.AppendAllText(Report, $"PASS {name} {(randomAudience ? "non-linked" : "linked")} flow followed held pointer left to right ({leftError:F1}/{rightError:F1} deg), then returned to presenter ({released:F1} deg)\n");
        Object.DestroyImmediate(flowObject);
    }
    static void Check(AudienceGazeController gaze, PlayableGraph graph, Transform forward, Transform target, string name, string action, float engagement, float clarity)
    {
        gaze.ApplyAudienceState(engagement, clarity);
        gaze.ApplyGaze(0f, float.MaxValue);
        Require(gaze.ApplyServerGaze(action, 10, 0), name + " cue rejected: " + action);
        int frames = action == "off_target" ? 50 : 78;
        for (int frame = 0; frame < frames; frame++)
        {
            graph.Evaluate(1f / 60f);
            gaze.ApplyGaze(1f / 60f, frame / 60f);
        }
        float error = Vector3.Angle(forward.forward, target.position - forward.position);
        Require(gaze.CurrentGazeWeight > .9f && error < (action == "off_target" ? 24f : 15f), name + " " + action + " tracking error " + error);
        File.AppendAllText(Report, $"PASS {name} {action} E={engagement:F1} C={clarity:F1} weight={gaze.CurrentGazeWeight:F2} targetError={error:F1}\n");
    }

    static void SubmitState(AudienceReactionCoordinator coordinator, AudienceAgent agent, float engagement, float clarity)
    {
        coordinator.HandleAudienceStates(new[] { new AudienceUpdateDto
            { agent_id = agent.AgentId, state = new EvcStateDto { E = engagement, C = clarity } } });
    }

    static void CheckAuthoredGaze(AudienceGazeController gaze, PlayableGraph graph, Transform head, string name)
    {
        Require(gaze.ApplyServerGaze("gaze_head.off_target_gaze", 2f, 0f), name + " authored cue rejected");
        for (int frame = 0; frame < 45; frame++)
        {
            graph.Evaluate(1f / 60f);
            var authored = head.rotation;
            gaze.ApplyGaze(1f / 60f, frame / 60f);
            if (frame == 44)
                Require(gaze.CurrentGazeWeight == 0f && Quaternion.Angle(authored, head.rotation) < .1f,
                    name + " authored pose was redirected to a room target");
        }
        File.AppendAllText(Report, $"PASS {name} off-target cue preserves authored head motion\n");
    }

    static void CheckDisengagedGaze(AudienceGazeController gaze, PlayableGraph graph, Transform head, string name)
    {
        gaze.ApplyAudienceState(-.6f, .5f);
        string[] cues = { "gaze_head.slide_speaker_tracking", "gaze_head.positive_monitoring", "presenter" };
        for (int frame = 0; frame < 240; frame++)
        {
            float clock = frame / 60f;
            if (frame % 20 == 0) Require(gaze.ApplyServerGaze(cues[frame / 20 % cues.Length], 2f, clock), name + " cue was not handled");
            graph.Evaluate(1f / 60f);
            var authored = head.rotation;
            gaze.ApplyGaze(1f / 60f, clock);
            if (frame >= 20)
                Require(gaze.CurrentGazeWeight == 0f && Quaternion.Angle(authored, head.rotation) < .1f,
                    name + " a repeated gaze cue pulled the disengaged head away from the clip");
        }
        File.AppendAllText(Report, $"PASS {name} disengaged head stays authored during repeated screen and presenter cues\n");
    }

    static void CheckPresentationPacing(AudienceAnimationPlayer body, MethodInfo advance, string name)
    {
        typeof(AudienceAnimationPlayer).GetMethod("UsePresentationMotionLimits", Private).Invoke(body, null);
        Require(body.PlayServerVariation("BL_01.neutral_listening", 2, 1), name + " first pose rejected");
        Require(!body.PlayServerVariation("BL_03.quiet_stable_posture", 2, 1), name + " pose changed too soon");
        Require(body.PlayServerVariation("AL_02.slight_head_tilt_check", 2, 1), name + " first tilt rejected");
        Require(!body.PlayServerVariation("EM_02.curious_head_tilt", 2, 1), name + " repeated head tilt accepted");
        advance.Invoke(body, new object[] { 10.1f });
        Require(body.PlayServerVariation("BL_03.quiet_stable_posture", 2, 1), name + " next pose still blocked");
        advance.Invoke(body, new object[] { 20f });
        Require(body.PlayServerVariation("EM_02.curious_head_tilt", 2, 1), name + " later tilt still blocked");
        File.AppendAllText(Report, $"PASS {name} presentation core-pose hold and shared tilt cooldown\n");
    }

    static void CheckOpeningResponse(AudienceAnimationPlayer body, MethodInfo advance, string name)
    {
        body.StopAction();
        advance.Invoke(body, new object[] { 30f });
        double now = 0d;
        var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
        clock.Start();
        body.ConfigureStudy(null, clock, "test");
        const string posture = "EM_05.skeptical_monitoring";
        body.ApplyAudienceState(.2f, .1f, -.40f);
        body.ApplyAudienceState(.2f, .1f, -.80f);
        now = 15d;
        Require(!body.PlayServerVariation(posture, 2, 1), name + " strong response was allowed in the opening");
        now = 31d;
        body.ApplyAudienceState(.2f, .1f, .1f);
        body.ApplyAudienceState(.2f, .1f, -.40f);
        Require(!body.PlayServerVariation(posture, 2, 1), name + " single negative sample changed posture");
        body.ApplyAudienceState(.2f, .1f, -.40f);
        Require(body.PlayServerVariation(posture, 2, 1), name + " sustained evaluation did not allow the reaction");
        body.StopAction();
        advance.Invoke(body, new object[] { 30f });
        const string closedPosture = "EM_07.closed_posture_negative";
        now = 19d;
        body.ApplyAudienceState(.1f, .2f, 0f);
        body.ApplyAudienceState(-.30f, .2f, -.10f);
        now = 21d;
        Require(!body.PlayServerVariation(closedPosture, 3.5f, 1), name + " one disengagement sample folded arms");
        now = 19d;
        body.ApplyAudienceState(-.34f, .2f, -.15f);
        Require(!body.PlayServerVariation(closedPosture, 3.5f, 1), name + " closed posture was allowed before 20 seconds");
        now = 21d;
        Require(body.PlayServerVariation(closedPosture, 3.5f, 1),
            name + " sustained low engagement/valence did not allow the server-selected posture");
        body.StopAction();
        body.ConfigureStudy(null, null, null);
        File.AppendAllText(Report, $"PASS {name} opening and sustained negative-response gates\n");
    }

    static void CheckScreenYaw(AudienceGazeController gaze, PlayableGraph graph, Transform head, Transform forward,
        Transform slide, string name)
    {
        typeof(AudienceGazeController).GetMethod("UsePresentationGazeLimits", Private).Invoke(gaze, null);
        gaze.ResetManualGaze();
        graph.Evaluate(0f);
        var origin = forward.position;
        var heading = Vector3.ProjectOnPlane(forward.forward, Vector3.up).normalized;
        slide.position = origin + Quaternion.AngleAxis(-32f, Vector3.up) * heading * 3f - Vector3.up * 1.8f;
        Require(gaze.ApplyServerGaze("slide", 2f, 0f), name + " low screen test cue rejected");
        float mostYaw = 0f;
        var previousCorrection = Quaternion.identity;
        var authored = head.rotation;
        for (int frame = 0; frame < 110; frame++)
        {
            head.rotation = authored;
            float yBefore = forward.forward.y;
            var before = head.rotation;
            gaze.ApplyGaze(1f / 60f, frame / 60f);
            Require(Mathf.Abs(forward.forward.y - yBefore) < .005f, name + " screen glance pitched the head down");
            var correction = head.rotation * Quaternion.Inverse(before);
            Require(Quaternion.Angle(previousCorrection, correction) < 2f, name + " screen correction jumped between frames");
            previousCorrection = correction;
            mostYaw = Mathf.Max(mostYaw, Quaternion.Angle(before, head.rotation));
        }
        Require(mostYaw > 12f, name + " screen did not receive a visible lateral look");
        File.AppendAllText(Report, $"PASS {name} wall screen cue: yaw without pitch, bounded per-frame rotation\n");
    }

    static void CheckReturnToPresenter(AudienceGazeController gaze, Transform presenter, Transform slide, string name)
    {
        var type = typeof(AudienceGazeController);
        var setState = type.GetMethod("SetState", Private);
        var stateType = setState.GetParameters()[0].ParameterType;
        var select = type.GetMethod("SelectNextRuleState", Private);
        var target = type.GetField("currentTarget", Private);
        foreach (string state in new[] { "Slide", "Authored" })
        {
            setState.Invoke(gaze, new[] { Enum.Parse(stateType, state), state == "Slide" ? slide : null });
            select.Invoke(gaze, null);
            Require((Transform)target.GetValue(gaze) == presenter, name + " chained a second off-presenter glance");
        }
        File.AppendAllText(Report, $"PASS {name} returns to presenter after each glance\n");
    }

    static void CheckFinalHeadSpeed(AudienceGazeController gaze, PlayableGraph graph, Transform head, string name)
    {
        const float dt = 1f / 60f;
        gaze.ResetManualGaze();
        gaze.ApplyAudienceState(-.6f, .5f);
        graph.Evaluate(0f);
        var neutral = head.rotation;
        gaze.ApplyGaze(dt, 0f);
        var previous = head.rotation;
        var nextPose = Quaternion.AngleAxis(52f, Vector3.up) * neutral;
        for (int frame = 1; frame <= 180; frame++)
        {
            head.rotation = nextPose;
            gaze.ApplyGaze(dt, frame * dt);
            Require(Quaternion.Angle(previous, head.rotation) <= .65f,
                name + " authored head turn exceeded the displayed speed limit");
            previous = head.rotation;
        }
        Require(gaze.CurrentGazeWeight == 0f && Quaternion.Angle(nextPose, head.rotation) < .3f,
            name + " smoothing did not settle on the authored pose");
        File.AppendAllText(Report, $"PASS {name} final head rotation is speed-limited and settles on authored pose\n");
    }

    static void CheckHeadRollPlayback(AudienceAnimationPlayer body, AudienceGazeController gaze,
        PlayableGraph graph, MethodInfo advance, Transform head, Transform forward, Transform presenter,
        string name, string variation)
    {
        var restore = typeof(AudienceGazeController).GetMethod("RestoreAuthoredHeadPose", Private);
        const float dt = 1f / 60f;
        float Roll()
        {
            var upright = Vector3.ProjectOnPlane(body.transform.up, forward.forward);
            return Vector3.SignedAngle(upright, forward.up, forward.forward);
        }

        body.StopAction();
        advance.Invoke(body, new object[] { 30f });
        gaze.ResetManualGaze();
        gaze.ApplyAudienceState(-.8f, 0f);
        graph.Evaluate(0f);
        var authored = head.localRotation;
        gaze.ApplyGaze(dt, 0f);
        head.rotation = Quaternion.AngleAxis(55f - Roll(), forward.forward) * head.rotation;
        Require(Mathf.Abs(Roll()) > 50f, name + " severe side tilt was not reproduced");
        restore.Invoke(gaze, null);
        Require(Quaternion.Angle(head.localRotation, authored) < .1f,
            name + " previous displayed head pose leaked into a frame without an animation write");

        Require(body.PlayServerVariation(variation, 60f, 1f),
            name + " the clip in the capture could not be played");
        float mostRoll = 0f;
        for (int frame = 0; frame < 1800; frame++)
        {
            if (frame == 300) gaze.ApplyAudienceState(.45f, .1f);
            if (frame == 1500) gaze.SetQuestionPhaseActive(true);
            if (frame % 300 == 150) gaze.ApplyServerGaze("slide", 2f, frame * dt);
            advance.Invoke(body, new object[] { dt });
            restore.Invoke(gaze, null);
            if (frame % 4 != 0) graph.Evaluate(dt);
            body.ApplyPropPoses();
            gaze.ApplyGaze(dt, frame * dt);
            mostRoll = Mathf.Max(mostRoll, Mathf.Abs(Roll()));
        }
        Require(mostRoll < 14f, name + " side tilt returned during the recorded clip: " + mostRoll);
        float targetError = Vector3.Angle(forward.forward, presenter.position - forward.position);
        Require(targetError < 8f, name + " face did not settle on the presenter after the glance");
        File.AppendAllText(Report, $"PASS {name} {variation}; frames without head writes recovered, maximum displayed roll {mostRoll:F1} degrees, presenter error {targetError:F1} degrees\n");
    }

    static void CheckBusinessHeadBasis(AudienceAnimationPlayer body, Transform forward, string name)
    {
        Require(Vector3.Angle(forward.localRotation * Vector3.forward, Vector3.down) < .1f,
            name + " is using the detached eye control as its head axis");
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        var animator = body.GetComponentInChildren<Animator>();
        foreach (string variation in new[] { "BL_03.quiet_stable_posture", "BL_01.neutral_listening" })
        {
            Require(catalog.TryGetClip(variation, body.Gender, out var clip), name + " missing " + variation);
            for (int i = 0; i < 60; i++)
            {
                clip.SampleAnimation(animator.gameObject, clip.length * i / 60f);
                var local = body.transform.InverseTransformDirection(forward.forward);
                float yaw = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
                float pitch = Mathf.Asin(Mathf.Clamp(local.y, -1f, 1f)) * Mathf.Rad2Deg;
                Require(yaw < 12f || pitch < 12f, name + " neutral pose repeatedly looks up-right");
            }
        }
        File.AppendAllText(Report, $"PASS {name} calibrated head-local forward; two neutral clips sampled end to end\n");
    }

    static void MeasureAuthoredHead(AudienceAnimationPlayer body, Transform forward, string name)
    {
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        var animator = body.GetComponentInChildren<Animator>();
        string[] variations = { "BL_03.quiet_stable_posture", "BL_01.neutral_listening", "AL_03.low_engagement_positive",
            "CT_05.trying_to_understand", "EM_07.closed_posture_negative", "CT_08.gaze_withdrawal_confusion" };
        foreach (var variation in variations)
        {
            if (!catalog.TryGetClip(variation, body.Gender, out var clip)) continue;
            int leftDown = 0;
            for (int i = 0; i < 60; i++)
            {
                clip.SampleAnimation(animator.gameObject, clip.length * i / 60f);
                var direction = forward.forward;
                float yaw = Vector3.SignedAngle(body.transform.forward, Vector3.ProjectOnPlane(direction, body.transform.up), body.transform.up);
                if (yaw < -12f && Vector3.Dot(direction, body.transform.up) < -.17f) leftDown++;
            }
            File.AppendAllText(Report, $"RAW {name} {variation}: left/down samples={leftDown}/60\n");
        }
    }

    static void CheckEngagement(AudienceGazeController gaze, PlayableGraph graph, AudienceReactionCoordinator coordinator, AudienceAgent agent)
    {
        var currentState = typeof(AudienceGazeController).GetField("currentState", Private);
        Vector3 Measure(float engagement, float clarity)
        {
            UnityEngine.Random.InitState(63017);
            gaze.ResetManualGaze();
            SubmitState(coordinator, agent, engagement, clarity);
            var counts = Vector3.zero;
            for (int frame = 0; frame < 2415; frame++)
            {
                graph.Evaluate(.2f);
                gaze.ApplyGaze(.2f, frame * .2f);
                if (frame >= 15) counts[Convert.ToInt32(currentState.GetValue(gaze))]++;
            }
            var shares = counts / 2400f;
            File.AppendAllText(Report, $"DWELL E={engagement:F1} C={clarity:F1}: presenter={shares.x:P0}, slide={shares.y:P0}, authored={shares.z:P0}\n");
            return shares;
        }
        var low = Measure(-1f, 1f);
        var high = Measure(1f, 1f);
        var confused = Measure(1f, -1f);
        Require(high.x > low.x + .25f && low.z > high.z + .25f && confused.y > high.y + .06f && confused.x > .45f,
            "Engagement or slide-check dwell did not separate as expected");
    }

    static void CheckEyelids(AudienceAnimationPlayer body, PlayableGraph graph, MethodInfo advance, Transform head, Transform forward, string name)
    {
        var channels = body.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh)
            .SelectMany(r => Enumerable.Range(0, r.sharedMesh.blendShapeCount)
                .Select(i => (renderer: r, index: i, shape: r.sharedMesh.GetBlendShapeName(i))))
            .Where(s => s.shape.EndsWith("eyeBlinkLeft", StringComparison.OrdinalIgnoreCase) ||
                        s.shape.EndsWith("eyeBlinkRight", StringComparison.OrdinalIgnoreCase)).ToArray();
        Require(channels.Length >= 2, name + " has no left/right eyelid shapes");
        Require(body.PlayServerVariation("ACT_04.drowsynod", 6, 1), name + " drowsy nod rejected");
        void Step()
        {
            for (int frame = 0; frame < 150; frame++)
            {
                advance.Invoke(body, new object[] { 1f / 60f });
                graph.Evaluate(1f / 60f);
                body.ApplyPropPoses();
            }
        }
        Step();
        Require(channels.All(s => s.renderer.GetBlendShapeWeight(s.index) >= 45f), name + " eyelids stayed open during drowsy nod");
        body.StopAction();Step();
        Require(channels.All(s => s.renderer.GetBlendShapeWeight(s.index) < 45f), name + " eyelids stayed closed after drowsy nod");
        File.AppendAllText(Report, $"PASS {name} drowsy eyelids: half closed, then restored\n");

        void SetHeadPitch(float degrees)
        {
            advance.Invoke(body, new object[] { 0f });
            graph.Evaluate(0f);
            var up = body.transform.up;
            var horizontal = Vector3.ProjectOnPlane(forward.forward, up).normalized;
            float pitch = degrees * Mathf.Deg2Rad;
            var direction = horizontal * Mathf.Cos(pitch) - up * Mathf.Sin(pitch);
            head.rotation = Quaternion.FromToRotation(forward.forward, direction) * head.rotation;
            body.ApplyPropPoses();
        }

        SetHeadPitch(35f);
        Require(channels.All(s => Mathf.Abs(s.renderer.GetBlendShapeWeight(s.index) - 18f) < 1f),
            name + " downward look did not narrow both eyes slightly");
        SetHeadPitch(0f);
        Require(channels.All(s => s.renderer.GetBlendShapeWeight(s.index) < 5f),
            name + " eyelids did not reopen when the head lifted");
        File.AppendAllText(Report, $"PASS {name} downward eyelids: slight closure, then restored\n");
    }
    static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
