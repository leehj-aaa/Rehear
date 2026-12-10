using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Explicit, isolated checks; never run during a participant's Play Mode session.
[InitializeOnLoad]
internal static class RehearSpatialAudioChecks
{
    const string Request = "Temp/RehearSpatialAudioChecks.request";
    const string Report = "Temp/RehearSpatialAudioChecks.txt";
    const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
    static RehearSpatialAudioChecks() => EditorApplication.update += Poll;
    static void Require(bool value, string message) { if (!value) throw new Exception(message); }
    static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode) return;
        string check = File.ReadAllText(Request).Trim();
        File.Delete(Request);
        var report = new StringBuilder(DateTime.Now.ToString("O") + "\n");
        var scene = EditorSceneManager.NewPreviewScene();
        var preview = AudienceAnimationPlayer.PreviewPhotoShutter;
        var random = UnityEngine.Random.state;
        try
        {
            if (check == "quiet-check")
            {
                CheckQuietFaceAndSound(scene, report);
                return;
            }
            if (check == "skeptical-hum")
            {
                CheckSkepticalHum(scene, report);
                return;
            }
            if (check == "hand-motion")
            {
                CheckHandMotionAudio(scene, report);
                return;
            }
            if (check == "voice-balance")
            {
                CheckVoiceBalance(scene, report);
                return;
            }
            if (check == "comprehension")
            {
                CheckComprehensionVoices(scene, report);
                return;
            }
            if (check == "linked-vocal")
            {
                CheckLinkedVocalPolicy(report);
                return;
            }
            if (check == "reserved-thinking")
            {
                CheckReservedThinkingWindow(scene, report);
                return;
            }
            if (check == "closing-applause")
            {
                CheckClosingApplause(scene, report);
                return;
            }
            if (check == "note-writing")
            {
                CheckNoteWriting(scene, report);
                return;
            }
            if (check == "seated-rustle")
            {
                CheckSeatedRustle(scene, report);
                return;
            }
            bool photoOnly = check == "photo-shutter";
            if (!photoOnly)
            {
            foreach (string path in new[] { "SideConversation", "LaptopTyping", "NoteWriting", "BoredSighMale",
                "BoredSighFemale", "SeatResettleCloth", "SeatShiftCloth", "DrowsyBreath",
                "QuietDiscomfortMale", "QuietDiscomfortFemale", "Yawn_Male", "Yawn_Female" })
                CheckClip(Resources.Load<AudioClip>("Study/Audio/" + path), path, report);
            foreach (string scenePath in Directory.GetFiles("Assets/01_Scene", "*.unity"))
                foreach (string component in Regex.Split(File.ReadAllText(scenePath), @"(?m)^--- !u!"))
                {
                if (Regex.IsMatch(component, @"(?m)^  m_Enabled: 0\s*$")) continue;
                foreach (Match match in Regex.Matches(component,
                    @"(?m)^\s+(closingApplause|applauseLoop|timeWarningClip|timeUpClip|clickSound|stickInputSound|gripInputSound|stepSuccessSound|triggerPromptSound|triggerInputSound|scriptBoundarySound|slideBoundarySound): \{fileID: [^\r\n]+"))
                {
                    string guid = Regex.Match(match.Value, @"guid: ([0-9a-f]{32})").Groups[1].Value;
                    CheckClip(AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(guid)),
                        Path.GetFileNameWithoutExtension(scenePath) + " " + match.Groups[1].Value, report);
                }
                }
            }
            foreach (string path in Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", "Aud_*.prefab"))
            {
                string file = Path.GetFileName(path);
                if (photoOnly && !file.StartsWith("Aud_M_03_") && !file.StartsWith("Aud_W_01_")) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/'));
                var body = prefab.GetComponent<AudienceAnimationPlayer>();
                string id = prefab.name.Substring(4, 1) + prefab.name.Substring(6, 2);
                if (!photoOnly)
                {
                    CheckClip(Resources.Load<AudioClip>($"Study/Audio/Comprehension/{id}_comprehension"), id + " comprehension", report);
                    CheckClip(Resources.Load<AudioClip>($"Study/Audio/Confusion/{id}_confusion"), id + " confusion", report);
                    string laugh = id.EndsWith("5") ? id.Substring(0, 2) + "1" : id;
                    CheckClip(Resources.Load<AudioClip>($"Study/Audio/Laughter/{laugh}_laugh"), id + " laughter", report);
                }
                CheckClip((AudioClip)typeof(AudienceAnimationPlayer).GetField("photoShutter", F).GetValue(body), id + " shutter", report);
                if (id != "M03" && id != "W01") continue;
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                body = actor.GetComponent<AudienceAnimationPlayer>();
                try
                {
                    foreach (var animator in actor.GetComponentsInChildren<Animator>())
                    { animator.enabled = true; animator.cullingMode = AnimatorCullingMode.AlwaysAnimate; }
                    Require((bool)typeof(AudienceAnimationPlayer).GetMethod("CreateAnimationGraph", F).Invoke(body, null), "graph missing");
                    var graph = (PlayableGraph)typeof(AudienceAnimationPlayer).GetField("playableGraph", F).GetValue(body);
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    var catalog = (AudienceAnimationCatalog)typeof(AudienceAnimationPlayer).GetField("catalog", F).GetValue(body);
                    Require(catalog.TryGetClip("ACT_02.photoslide", body.Gender, out var clip), "photo clip missing");
                    int shutters = 0; float firedAt = -1f, gain = 0f, elapsed = 0f;
                    AudienceAnimationPlayer.PreviewPhotoShutter = (owner, sound, volume) =>
                    { shutters++; firedAt = elapsed; gain = volume; };
                    typeof(AudienceAnimationPlayer).GetMethod("PlayClip", F).Invoke(body,
                        new object[] { "ACT_02.photoslide", clip, 3f, 1f, null, null, false, false, false });
                    var advance = typeof(AudienceAnimationPlayer).GetMethod("Advance", F);
                    var shutter = typeof(AudienceAnimationPlayer).GetMethod("UpdatePhotoShutter", F);
                    for (int frame = 0; frame < 600 && elapsed < clip.length + 2f; frame++)
                    {
                        elapsed += .05f;
                        advance.Invoke(body, new object[] { .05f });
                        graph.Evaluate(.05f);
                        shutter.Invoke(body, null);
                        if (frame == 60 && shutters == 0)
                            Require((string)typeof(AudienceAnimationPlayer).GetMethod("PresentationSuppressionForCommand", F)
                                .Invoke(body, new object[] { "BL_01.neutral_listening", false, false, false }) == "photo_capture_pending",
                                id + " next pose could cancel shutter");
                    }
                    report.AppendLine($"PHOTO {id}: requested=3s clip={clip.length:F2}s shutters={shutters} at={firedAt:F2}s gain={gain:F3}");
                    Require(shutters == 1, id + " expected exactly one shutter");
                    Require(Mathf.Approximately(gain, .014f), id + " shutter gain outside expected range");
                    typeof(AudienceAnimationPlayer).GetMethod("PlayClip", F).Invoke(body,
                        new object[] { "ACT_02.photoslide", clip, 4f, 1f, null, null, false, false, false });
                    typeof(AudienceAnimationPlayer).GetMethod("CancelUncapturedSlidePhoto", F).Invoke(body, null);
                    for (int frame = 0; frame < 140; frame++)
                    {
                        advance.Invoke(body, new object[] { .05f });
                        graph.Evaluate(.05f);
                        shutter.Invoke(body, null);
                    }
                    Require(shutters == 1, id + " replayed the shutter after the slide changed");
                    var emitter = (AudioSource)typeof(AudienceAnimationPlayer).GetMethod("GetOrCreateAudienceEmitter", F)
                        .Invoke(body, new object[] { null, "Spatial Audio Check" });
                    Require(emitter.spatialBlend == 1f && !emitter.playOnAwake && emitter.dopplerLevel == 0f, "audience emitter not spatial");
                    report.AppendLine("PASS shared audience emitter: spatialBlend=1, Doppler=0");
                }
                finally { Object.DestroyImmediate(actor); }
            }
            report.AppendLine("PASS audio assets, shutter timing, shared spatial emitter. Headset audibility not measured.");
        }
        catch (Exception error) { report.AppendLine("FAIL " + error); }
        finally
        {
            AudienceAnimationPlayer.PreviewPhotoShutter = preview;
            UnityEngine.Random.state = random;
            EditorSceneManager.ClosePreviewScene(scene);
            File.WriteAllText(Report, report.ToString());
        }
    }
    static void CheckQuietFaceAndSound(Scene scene, StringBuilder report)
    {
        var type = typeof(AudienceAnimationPlayer);
        foreach (string actor in new[] { "M_01", "W_01" })
        {
            var path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", $"Aud_{actor}_*.prefab").Single();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(
                AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
            var body = instance.GetComponent<AudienceAnimationPlayer>();
            body.enabled = true;
            type.GetMethod("UsePresentationMotionLimits", F).Invoke(body, null);
            Require((bool)type.GetMethod("CreateAnimationGraph", F).Invoke(body, null), "quiet-check graph missing");
            var graph = (PlayableGraph)type.GetField("playableGraph", F).GetValue(body);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            try
            {
                Require(body.PlayServerVariation("AL_02.slight_head_tilt_check", 1.4f, 1f,
                    sustainedQuiet: true, vocalCue: Rehear.Evc.Contracts.BackchannelVocalCue.QuietCheck), "tilt rejected");
                var advance = type.GetMethod("Advance", F);
                var applyFace = type.GetMethod("ApplyFaceReaction", F);
                var audio = type.GetMethod("UpdatePlannedReactionAudio", F);
                var vocal = type.GetField("vocalAudio", F);
                var target = type.GetField("target", F);
                var shapes = (Array)type.GetField("reactionShapes", F).GetValue(body);
                Require(shapes != null && shapes.Length > 0, "brow or mouth controls missing");
                var offset = shapes.GetType().GetElementType().GetField("offset");
                float expression = 0, soundAt = -1;
                AudioSource source = null;
                for (int frame = 1; frame <= 90; frame++)
                {
                    const float dt = 1f / 60f;
                    advance.Invoke(body, new object[] { dt });
                    graph.Evaluate(dt);
                    applyFace.Invoke(body, null);
                    expression = Mathf.Max(expression, shapes.Cast<object>()
                        .Max(shape => Mathf.Abs((float)offset.GetValue(shape))));
                    if (target.GetValue(body) != null) audio.Invoke(body, null);
                    source = vocal.GetValue(body) as AudioSource;
                    if (soundAt < 0 && source && source.clip) soundAt = frame * dt;
                }
                Require(expression > 4 && source && source.clip.name.StartsWith("QuietDiscomfort") &&
                    soundAt is > .05f and < 1.1f, "quiet tilt lacked a visible expression or timely sound");
                report.AppendLine($"PASS {actor}: face offset {expression:F1}, {source.clip.name} starts at {soundAt:F2}s");
            }
            finally { if (graph.IsValid()) graph.Destroy(); Object.DestroyImmediate(instance); }
        }
    }

    static void CheckSkepticalHum(Scene scene, StringBuilder report)
    {
        var player = typeof(AudienceAnimationPlayer);
        foreach (string path in Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", "Aud_*.prefab"))
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/'));
            var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            var body = actor.GetComponent<AudienceAnimationPlayer>();
            player.GetMethod("UsePresentationMotionLimits", F).Invoke(body, null);
            var clip = (AudioClip)player.GetField("skepticalHumClip", F).GetValue(body);
            var thought = (AudioClip)player.GetField("slideCheckHmClip", F).GetValue(body);
            bool female = body.Gender == AudienceGender.Female;
            string expected = female ? "doubt_hum_female" : "02_doubt_hum";
            CheckClip(clip, actor.name + " " + expected, report);
            Require(clip.name == expected && clip != thought && clip.channels == 1 && clip.length is > .25f and < 1f,
                "The skeptical reaction must use its own short, matched sound");
            player.GetMethod("PlaySkepticalHum", F).Invoke(body, new object[] { "EM_05.cold_monitoring", null });
            var emitter = (AudioSource)player.GetField("vocalAudio", F).GetValue(body);
            Require(emitter && emitter.clip && emitter.clip.name == expected &&
                Mathf.Approximately(emitter.volume, .075f) && emitter.spatialBlend == 1f,
                "The critical reaction did not send the correct clip to its quiet 3D voice source");
            player.GetMethod("StopVocalReaction", F).Invoke(body, null);
            var assent = (AudioClip)player.GetField("approvalClip", F).GetValue(body);
            string expectedAssent = female ? "assent_hum_female" : "01_assent_hum";
            CheckClip(assent, actor.name + " " + expectedAssent, report);
            Require(assent.name == expectedAssent && assent.channels == 1 && assent != clip, "Wrong assent recording");
            player.GetMethod("PlayApprovalHum", F).Invoke(body, new object[] { "RX_21.oh_i_see", null });
            Require(emitter.clip == assent && Mathf.Approximately(emitter.volume, .047f) && emitter.spatialBlend == 1f,
                "Assent did not reach the listener's spatial voice source");
            player.GetMethod("StopVocalReaction", F).Invoke(body, null);
            Object.DestroyImmediate(actor);
        }
    }

    static void CheckHandMotionAudio(Scene scene, StringBuilder report)
    {
        CheckClip(Resources.Load<AudioClip>("Study/Audio/NotePageTurn"), "new page-turn clip", report);
        CheckNoteWriting(scene, report);
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        var actor = new GameObject("Hand motion audio timings");
        SceneManager.MoveGameObjectToScene(actor, scene);
        var body = actor.AddComponent<AudienceAnimationPlayer>();
        var type = typeof(AudienceAnimationPlayer);
        var pause = type.GetMethod("IsAuthoredTypingPause", F);
        var lift = type.GetMethod("AuthoredPenLift", F);
        var voice = Activator.CreateInstance(type.GetNestedType("Voice", BindingFlags.NonPublic), true);
        foreach (AudienceGender gender in Enum.GetValues(typeof(AudienceGender)))
        {
            type.GetField("gender", F).SetValue(body, gender);
            bool female = gender == AudienceGender.Female;
            int stop = female ? 27 : 29, resume = female ? 137 : 149;
            bool RestingAt(int frame) => (bool)pause.Invoke(body, new object[] { (frame - 1) / 30d });
            Require(!RestingAt(stop - 1) && RestingAt(stop) && RestingAt(resume - 1) && !RestingAt(resume),
                "Keyboard sound pause doesn't match the authored frames");
            Require(catalog.TryGetClip("ACT_01.typing_slide_look", gender, out var typing) &&
                typing.length > (resume - 1) / 30f, "Authored typing clip missing");

            const string closed = "EM_07.closed_posture_negative";
            var fold = catalog.PoseHoldRange(closed, gender);
            Require(catalog.TryGetClip(closed, gender, out var posture) &&
                Mathf.Abs(fold.x - (female ? 42f : 48f) / 30f) < .001f &&
                Mathf.Abs(fold.y - (female ? 640f : 648f) / 30f) < .001f &&
                posture.length > fold.y + .24f, "Fold and release markers missing");

            const string note = "ACT_09.note_taking_long";
            var range = catalog.PoseHoldRange(note, gender);
            Require(catalog.TryGetClip(note, gender, out var writing) && writing.length > range.y + 1f &&
                Mathf.Abs(range.y - range.x - (female ? 8.7f : 10f)) < .001f, "Long writing loop or authored exit missing");
            voice.GetType().GetField("poseHoldRange").SetValue(voice, range);
            float LiftAt(float loopTime) => (float)lift.Invoke(body, new object[] { voice, range.x + loopTime });
            Require(LiftAt(.4f) < .0015f && LiftAt(female ? .70f : .83f) > .0015f &&
                LiftAt(female ? 2.65f : 3.50f) > .009f,
                "Writing sound gates do not align with word lifts and line returns");
            report.AppendLine($"PASS {gender}: keyboard frames {stop}/{resume}, folded-arm entry/exit, pen lifts");
        }
    }

    static void CheckVoiceBalance(Scene scene, StringBuilder report)
    {
        var actor = new GameObject("Audience voice balance check");
        SceneManager.MoveGameObjectToScene(actor, scene);
        var body = actor.AddComponent<AudienceAnimationPlayer>();
        var type = typeof(AudienceAnimationPlayer);
        float Level(string name) => (float)type.GetField(name, BindingFlags.Static | BindingFlags.NonPublic).GetRawConstantValue();
        foreach (var variation in new[] { AudienceAnimationCatalog.CoveredYawn, AudienceAnimationCatalog.UncoveredYawn })
        {
            var clip = Resources.Load<AudioClip>("Study/Audio/Yawn_Male");
            CheckClip(clip, variation, report);
            float volume = Level(variation == AudienceAnimationCatalog.CoveredYawn ? "CoveredYawnVolume" : "OpenYawnVolume");
            Require((bool)type.GetMethod("PlayVocalReaction", F).Invoke(body,
                new object[] { clip, volume, variation, null, true, true }), "Yawn failed to load");
            var source = (AudioSource)type.GetField("vocalAudio", F).GetValue(body);
            Require(source.spatialBlend == 1f && source.minDistance <= 1.25f && source.maxDistance <= 12f &&
                source.volume <= .30f, "Yawn lost its quiet, distance-attenuated head source");
        }
        var voice = Activator.CreateInstance(type.GetNestedType("Voice", BindingFlags.NonPublic), true);
        voice.GetType().GetField("variation").SetValue(voice, "ACT_05.seat_adjustment");
        type.GetField("target", F).SetValue(body, voice);
        var cloth = Resources.Load<AudioClip>("Study/Audio/SeatShiftCloth");
        CheckClip(cloth, "posture cloth", report);
        type.GetMethod("PlayGestureAudio", F).Invoke(body,
            new object[] { cloth, Level("SeatAdjustAudioVolume"), new Vector3(0f, .65f, 4f) });
        var gesture = (AudioSource)type.GetField("gestureAudio", F).GetValue(body);
        Require(gesture && gesture.spatialBlend == 1f && gesture.minDistance == 1.25f && gesture.maxDistance == 12f &&
            Level("SeatAdjustAudioVolume") > .025f && Level("SmallStretchAudioVolume") > .015f,
            "Posture cloth lost the increased level or spatial position");
        report.AppendLine("PASS both yawn emitters and posture-cloth assets, levels and distance settings. Headset audibility not measured.");
    }

    static void CheckClosingApplause(Scene scene, StringBuilder report)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>("Assets/08_Audio/applause_loop.wav");
        CheckClip(clip, "closing applause waveform", report);
        string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(clip));
        foreach (string sceneName in new[] { "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            string yaml = File.ReadAllText($"Assets/01_Scene/{sceneName}.unity");
            Require(Regex.IsMatch(yaml, @"closingApplause: \{fileID: 8300000, guid: " + guid + @"[, ]"),
                sceneName + " missing closing applause");
            report.AppendLine("PASS " + sceneName + " closing applause reference");
        }

        var probe = new GameObject("Closing applause verification");
        SceneManager.MoveGameObjectToScene(probe, scene);
        var binding = probe.AddComponent<PresentationAudienceBindings>();
        var type = typeof(PresentationAudienceBindings);
        type.GetField("closingApplause", F).SetValue(binding, clip);
        var source = (AudioSource)type.GetMethod("CreateClosingApplauseSource", F)
            .Invoke(binding, new object[] { new Vector3(0f, 1.1f, 5f) });
        float gain = (float)type.GetField("ClosingApplauseVolume", BindingFlags.Static | BindingFlags.NonPublic)
            .GetRawConstantValue();
        Require(source.clip == clip && source.spatialBlend == 1f && source.minDistance == 3f &&
                source.maxDistance == 15f && !source.playOnAwake && !source.loop && gain == .09f,
            "closing applause should retain its original level and distance settings");
        report.AppendLine($"PASS closing applause source: gain={gain:F2}, spatial blend={source.spatialBlend:F2}");
        CheckClip(Resources.Load<AudioClip>("Study/Audio/NoteWriting"), "existing note-writing clip", report);
    }

    static void CheckComprehensionVoices(Scene scene, StringBuilder report)
    {
        var maleOh = Resources.Load<AudioClip>("Study/Audio/Comprehension/OhUnderstanding");
        var femaleOh = Resources.Load<AudioClip>("Study/Audio/Comprehension/OhUnderstandingFemale");
        foreach (string id in new[] { "M01", "M02", "M03", "M04", "M05", "W01", "W02", "W03", "W04", "W05" })
        {
            bool oh = id is "M02" or "M03" or "M05" or "W03";
            string path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation",
                $"Aud_{id[0]}_{id.Substring(1)}_*.prefab").Single();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/'));
            var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            var body = actor.GetComponent<AudienceAnimationPlayer>();
            var player = typeof(AudienceAnimationPlayer);
            player.GetMethod("UsePresentationMotionLimits", F).Invoke(body, null);
            var clip = (AudioClip)player.GetField("comprehensionClip", F).GetValue(body);
            CheckClip(clip, id + " comprehension", report);
            var expectedOh = id[0] == 'W' ? femaleOh : maleOh;
            bool usesOh = oh && expectedOh;
            Require(usesOh ? clip == expectedOh : clip.name == id + "_comprehension", id + " wrong audio route");
            var confusion = (AudioClip)player.GetField("confusionClip", F).GetValue(body);
            CheckClip(confusion, id + " confusion", report);
            if (id == "W05")
                CheckClip((AudioClip)player.GetField("slideCheckHmClip", F).GetValue(body), id + " recheck", report);
            var curve = (float[])player.GetField("comprehensionMouthEnvelope", F).GetValue(body);
            if ((oh && !usesOh) || id == "W04")
            {
                Require(curve == null, id + " should keep its native mouth pose for the actor-specific recording");
                report.AppendLine($"PASS {id}: {clip.name} ({clip.length:F3}s), actor-specific recording");
                Object.DestroyImmediate(actor);
                continue;
            }
            Require(curve != null && curve.Max() > .9f, id + " missing mouth animation");
            int sample = Mathf.RoundToInt((Array.IndexOf(curve, curve.Max()) - .5f) * clip.frequency / 100f);
            var shapes = actor.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(renderer => renderer.sharedMesh)
                .SelectMany(renderer => Enumerable.Range(0, renderer.sharedMesh.blendShapeCount)
                    .Select(index => (renderer, index, key: AudienceAnimationCatalog.BlendShapeKey(
                        renderer.sharedMesh.GetBlendShapeName(index)).ToLowerInvariant(),
                        weight: renderer.GetBlendShapeWeight(index))))
                .Where(shape => shape.key == "jawopen" || shape.key == "mouthfunnel" || shape.key == "mouthpucker")
                .ToArray();
            player.GetMethod("ApplyComprehensionMouth", F).Invoke(body, new object[] { sample, clip.frequency });
            Require(shapes.Any(shape => shape.key == "jawopen" &&
                shape.renderer.GetBlendShapeWeight(shape.index) > shape.weight + 10f), id + " jaw did not open");
            if (usesOh)
                Require(shapes.Any(shape => (shape.key == "mouthfunnel" || shape.key == "mouthpucker") &&
                    shape.renderer.GetBlendShapeWeight(shape.index) > shape.weight + 10f), id + " lips did not round");
            player.GetMethod("StopVocalReaction", F).Invoke(body, null);
            Require(shapes.All(shape => Mathf.Approximately(shape.renderer.GetBlendShapeWeight(shape.index),
                shape.weight)), id + " previous mouth pose was not restored");
            if (id is "M01" or "W02") CheckNodAudio(body, clip, report, id == "W02");
            report.AppendLine($"PASS {id}: {clip.name} ({clip.length:F3}s), jaw, {(usesOh ? "rounded lips, " : "")}pose restored");
            Object.DestroyImmediate(actor);
        }
    }

    static void CheckLinkedVocalPolicy(StringBuilder report)
    {
        using var study = new Rehear.Evc.Presentation.StudyRecorder("000",
            new Rehear.Evc.Presentation.StudyEvent { task_duration_sec = 180 }, null);
        study.StartRound(1, "A", "linked voice safety check");
        var type = study.GetType();
        var resumed = type.GetField("HasPresenterResumed", F);
        var pause = type.GetField("HasLiveComprehensionPause", F);
        bool micPause = false;
        bool micResumed = false;
        resumed.SetValue(study, new Func<int, bool>(_ => micResumed));
        pause.SetValue(study, new Func<bool>(() => micPause));
        void Speech(int step, int words, string position, int end, double time)
        {
            study.Record(new Rehear.Evc.Presentation.StudyEvent
            {
                event_type = "audio_evaluation", step = step, request_id = "speech-" + step,
                time_sec = time, segment_end_sec = time, speech_end_sec = time,
                utterance_position = position, capture_end_position = end,
                speech_metrics = new Rehear.Evc.Contracts.StudySpeechMetrics { word_count = words }
            });
        }
        string Gate(double now) => study.ComprehensionVocalBlock("speech-1", now);
        Speech(1, 4, "during_speech", 400, 20);
        Require(Gate(21) == "speech_boundary_unconfirmed", "Voice cut into an unbroken phrase.");
        micPause = true;
        Require(Gate(21) == null, "A recent local pause did not release the voice.");
        micResumed = true;
        Require(Gate(21.1) == "presenter_resumed_or_mic_unavailable", "Voice followed resumed speech.");
        micResumed = false;
        micPause = false;
        Speech(1, 0, "utterance_boundary", 480, 21.2);
        Require(Gate(21.45) == null && Gate(21.51) == "speech_backchannel_expired",
            "Wordless boundary did not release the voice or extended its deadline.");
        Speech(2, 3, "during_speech", 520, 21.47);
        Require(Gate(21.49) == "appraisal_context_changed", "Superseded understanding was voiced.");
        report.AppendLine("PASS linked comprehension: local pause, wordless boundary, expiry, resumed and newer speech");

        var cases = new[]
        {
            ("speech_point_approval", "RX_12.slide_to_speaker_nod", Rehear.Evc.Contracts.BackchannelVocalCue.Approval),
            ("support_followup_acknowledged", "RX_11.approving_nod", Rehear.Evc.Contracts.BackchannelVocalCue.Approval),
            ("critical_content", "RX_20.skeptical_really", Rehear.Evc.Contracts.BackchannelVocalCue.SkepticalHum),
            ("support_followup_acknowledged", "RX_21.oh_i_see", Rehear.Evc.Contracts.BackchannelVocalCue.Approval),
            ("support_followup_doubted", "RX_24.slow_head_shake", Rehear.Evc.Contracts.BackchannelVocalCue.SkepticalHum),
            ("semantic_confusion", "RX_15.puzzled_tilt", Rehear.Evc.Contracts.BackchannelVocalCue.Confusion),
            ("listening_continuer", "RX_12.slide_to_speaker_nod", Rehear.Evc.Contracts.BackchannelVocalCue.Silent)
        };
        foreach (var (trigger, variation, expected) in cases)
        {
            var command = new Rehear.Evc.Contracts.UnityCommandDto
            {
                layer = "Body", selected_variation_id = variation, priority = 70
            };
            var response = new Rehear.Evc.Contracts.AudienceReactionResponse
            {
                commands = new[] { command },
                study_decision = new Rehear.Evc.Contracts.ReactionStudyDecision { intended_trigger = trigger }
            };
            Rehear.Evc.Audience.AudienceReactionCoordinator.PlanBackchannel(response);
            Require(command.backchannel_vocal == expected, $"Wrong voice for {trigger}: {command.backchannel_vocal}");
        }
        report.AppendLine("PASS linked positive, negative and neutral voice selection");
    }

    static void CheckNodAudio(AudienceAnimationPlayer body, AudioClip clip, StringBuilder report, bool following)
    {
        var player = typeof(AudienceAnimationPlayer);
        Require((bool)player.GetMethod("CreateAnimationGraph", F).Invoke(body, null), "Missing key-point graph");
        var graph = (PlayableGraph)player.GetField("playableGraph", F).GetValue(body);
        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        try
        {
            player.GetField("studyClock", F).SetValue(body, new Rehear.Evc.Presentation.PresentationClock());
            var cue = following ? Rehear.Evc.Contracts.BackchannelVocalCue.FollowingComprehension :
                Rehear.Evc.Contracts.BackchannelVocalCue.KeyPointComprehension;
            Require(body.PlayServerVariation("CT_01.comprehension_nod", 1.45f, 1f,
                vocalCue: cue), "Comprehension nod rejected");
            var advance = player.GetMethod("Advance", F);
            var updateAudio = player.GetMethod("UpdatePlannedReactionAudio", F);
            var sourceField = player.GetField("vocalAudio", F);
            for (int frame = 1; frame <= 24; frame++)
            {
                const float step = 1f / 60f;
                advance.Invoke(body, new object[] { step });
                graph.Evaluate(step);
                updateAudio.Invoke(body, null);
                if (sourceField.GetValue(body) is not AudioSource source || !source.clip) continue;
                float cueTime = frame * step;
                Require(cueTime > .08f && cueTime < .35f && source.clip.samples == clip.samples,
                    $"Key-point sound missed the early nod ({cueTime:F3}s)");
                Require(Mathf.Approximately(source.spatialBlend, .86f) && Mathf.Approximately(source.minDistance, 5f),
                    "Comprehension voice used the wrong distance settings.");
                float expectedGain = following ? .0578f : .0221f;
                Require(Mathf.Approximately(source.volume, expectedGain), "Unexpected comprehension voice gain.");
                report.AppendLine($"PASS {body.name}: {cue} audio at {cueTime:F3}s, gain={source.volume:F4}");
                return;
            }
            throw new Exception("Key-point nod did not arm comprehension audio.");
        }
        finally { if (graph.IsValid()) graph.Destroy(); }
    }

    static void CheckReservedThinkingWindow(Scene scene, StringBuilder report)
    {
        var player = typeof(AudienceAnimationPlayer);
        var scenarios = new[]
        {
            (variation: "EM_09.chin_stroke", delay: 2.15, shouldPlay: true),
            (variation: "EM_09.lean_back_weigh", delay: 2.15, shouldPlay: true),
            (variation: "EM_09.lean_back_weigh", delay: 3.65, shouldPlay: false),
            (variation: "CT_05.trying_to_understand", delay: 1.65, shouldPlay: true),
            (variation: "CT_05.trying_to_understand", delay: 2.15, shouldPlay: false)
        };
        foreach (string pattern in new[] { "Aud_M_03_*.prefab", "Aud_W_05_*.prefab" })
        foreach (var scenario in scenarios)
        {
            string path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", pattern).Single().Replace('\\', '/');
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var actor = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            var body = actor.GetComponent<AudienceAnimationPlayer>();
            var study = new Rehear.Evc.Presentation.StudyRecorder("000",
                new Rehear.Evc.Presentation.StudyEvent { task_duration_sec = 180 }, null);
            string requestId = Guid.NewGuid().ToString("D");
            bool reserved = AudienceAnimationCatalog.IsReservedEvaluation(scenario.variation);
            string expectedClip = pattern.StartsWith("Aud_M")
                ? (reserved ? "EM09_ThinkingHum_Male" : "ACT11_Natural_Hm")
                : (reserved ? "EM09_ThinkingHum_Female" : "W05_thinking");
            PlayableGraph graph = default;
            try
            {
                double now = 0;
                var clock = new Rehear.Evc.Presentation.PresentationClock(() => now);
                clock.Start();
                now = 40;
                study.StartRound(1, "A", "reserved thinking audio timing");
                study.Record(new Rehear.Evc.Presentation.StudyEvent
                {
                    event_type = "audio_evaluation", request_id = requestId, step = 1,
                    time_sec = now, segment_end_sec = now, speech_end_sec = now - scenario.delay,
                    speech_metrics = new Rehear.Evc.Contracts.StudySpeechMetrics { word_count = 7 }
                });
                player.GetMethod("UsePresentationMotionLimits", F).Invoke(body, null);
                player.GetField("study", F).SetValue(body, study);
                player.GetField("studyClock", F).SetValue(body, clock);
                Require((bool)player.GetMethod("CreateAnimationGraph", F).Invoke(body, null), "Missing thinking graph");
                graph = (PlayableGraph)player.GetField("playableGraph", F).GetValue(body);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                Require(body.PlayServerVariation(scenario.variation, 4f, 1f, requestId,
                    vocalCue: Rehear.Evc.Contracts.BackchannelVocalCue.ThinkingHum), "Thinking variation rejected");
                var advance = player.GetMethod("Advance", F);
                var updateAudio = player.GetMethod("UpdatePlannedReactionAudio", F);
                var sourceField = player.GetField("vocalAudio", F);
                const float step = 1f / 60f;
                for (int frame = 1; frame <= 120; frame++)
                {
                    advance.Invoke(body, new object[] { step });
                    graph.Evaluate(step);
                    updateAudio.Invoke(body, null);
                    if (sourceField.GetValue(body) is not AudioSource source || !source.clip) continue;
                    Require(frame * step >= 1.49f && source.clip.name == expectedClip &&
                        Mathf.Approximately(source.volume, .12f), "Wrong thinking clip, cue time, or volume");
                    CheckClip(source.clip, prefab.name + " " + expectedClip, report);
                    break;
                }
            }
            finally
            {
                if (graph.IsValid()) graph.Destroy();
                Object.DestroyImmediate(actor);
                study.Dispose();
            }
            var events = File.ReadAllLines(Path.Combine(study.Folder, "events.jsonl"))
                .Select(JsonUtility.FromJson<Rehear.Evc.Presentation.StudyEvent>)
                .Where(entry => entry.request_id == requestId).ToArray();
            bool played = events.Any(entry => entry.event_type == "audio_onset" && entry.source == expectedClip);
            bool expired = events.Any(entry => entry.event_type == "audio_suppressed" &&
                entry.reason == "speech_backchannel_expired");
            Require(played == scenario.shouldPlay && expired != scenario.shouldPlay,
                $"Unexpected audio result for {prefab.name} {scenario.variation} at {scenario.delay:F2}s");
            report.AppendLine($"PASS {prefab.name} {scenario.variation} at {scenario.delay:F2}s: {(played ? expectedClip : "expired")}");
        }
    }

    static void CheckClip(AudioClip clip, string label, StringBuilder report)
    {
        Require(clip && clip.samples > 0, label + " missing/empty");
        clip.LoadAudioData();
        var samples = new float[clip.samples * clip.channels];
        Require(clip.GetData(samples, 0) && samples.Any(value => Mathf.Abs(value) > .00001f), label + " silent/unreadable");
        report.AppendLine("PASS " + label);
    }

    static void CheckSeatedRustle(Scene scene, StringBuilder report)
    {
        var owner = new GameObject("Seated ambient audio check");
        SceneManager.MoveGameObjectToScene(owner, scene);
        var bindings = owner.AddComponent<PresentationAudienceBindings>();
        var flow = owner.AddComponent<Rehear.Evc.Presentation.PresentationFlowController>();
        var type = typeof(PresentationAudienceBindings);
        type.GetField("presentationFlow", F).SetValue(bindings, flow);
        type.GetField("seatedRustleRandom", F).SetValue(bindings, new System.Random(7));
        var shortCloth = Resources.Load<AudioClip>("Study/Audio/SeatShiftCloth");
        var softCloth = Resources.Load<AudioClip>("Study/Audio/SeatResettleCloth");
        CheckClip(shortCloth, "short fabric recording", report);
        CheckClip(softCloth, "soft fabric recording", report);
        type.GetField("seatShiftCloth", F).SetValue(bindings, shortCloth);
        type.GetField("seatResettleCloth", F).SetValue(bindings, softCloth);
        var players = (System.Collections.Generic.List<AudienceAnimationPlayer>)type.GetField("presentationPlayers", F).GetValue(bindings);
        for (int i = 0; i < 2; i++)
        {
            var seat = new GameObject("Test listener " + i);
            SceneManager.MoveGameObjectToScene(seat, scene);
            seat.transform.SetParent(owner.transform, false);
            seat.transform.localPosition = new Vector3(i * 2f, 0f, 1.4f);
            players.Add(seat.AddComponent<AudienceAnimationPlayer>());
        }

        var update = type.GetMethod("UpdateSeatedRustle", F);
        var sourceField = type.GetField("seatedRustleSource", F);
        var next = type.GetField("nextSeatedRustle", F);
        update.Invoke(bindings, null);
        Require(!(sourceField.GetValue(bindings) is AudioSource), "Cloth started before the presentation");

        typeof(Rehear.Evc.Presentation.PresentationFlowController).GetProperty("State")
            .SetValue(flow, Rehear.Evc.Presentation.PresentationFlowState.Running);
        update.Invoke(bindings, null);
        var source = (AudioSource)sourceField.GetValue(bindings);
        Require(source && source.clip && source.spatialBlend == 1f && !source.loop && source.volume <= .016f,
            "Expected a quiet, spatialized fabric one-shot");
        Require((double)next.GetValue(bindings) >= 10d && (double)next.GetValue(bindings) <= 17d,
            "Seated cloth was not spaced out");
        float firstPosition = source.transform.position.x;
        next.SetValue(bindings, 0d);
        update.Invoke(bindings, null);
        Require(source == (AudioSource)sourceField.GetValue(bindings) && source.transform.position.x != firstPosition,
            "The same 3D source should move to a different seat at the next opportunity");
        report.AppendLine("PASS seated fabric timing, quiet output, shared source and distinct seat positions");
    }

    static void CheckNoteWriting(Scene scene, StringBuilder report)
    {
        const string path = "Assets/Resources/Study/Audio/NoteWriting.wav";
        var clip = Resources.Load<AudioClip>("Study/Audio/NoteWriting");
        CheckClip(clip, "replacement note-writing clip", report);
        var importer = (AudioImporter)AssetImporter.GetAtPath(path);
        Require(importer.defaultSampleSettings.compressionFormat == AudioCompressionFormat.PCM &&
            clip.channels == 1, "Note writing should use a mono PCM import");

        var type = typeof(AudienceAnimationPlayer);
        var prepare = type.GetMethod("PrepareActionAudio", F);
        var fade = type.GetMethod("UpdateNoteAudioFade", F);
        var sources = (System.Collections.Generic.HashSet<AudienceAnimationPlayer>)type
            .GetField("playingNoteAudio", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var actors = new AudienceAnimationPlayer[2];
        var audio = new AudioSource[actors.Length];
        try
        {
            for (int i = 0; i < actors.Length; i++)
            {
                var seat = new GameObject("Note writing check " + i);
                SceneManager.MoveGameObjectToScene(seat, scene);
                actors[i] = seat.AddComponent<AudienceAnimationPlayer>();
                var position = new Vector3(i * 2f, .7f, 2f);
                audio[i] = (AudioSource)prepare.Invoke(actors[i], new object[] { null, clip, "Test pen", position });
                Require(audio[i].spatialBlend == 1f && audio[i].transform.position == position,
                    "An active pen sound lost its own spatial position");
                type.GetField("noteAudio", F).SetValue(actors[i], audio[i]);
                type.GetField("noteAudioStarted", F).SetValue(actors[i], true);
                type.GetField("noteAudioTargetVolume", F).SetValue(actors[i], .08f);
                sources.Add(actors[i]);
            }
            for (int i = 0; i < actors.Length; i++)
            {
                fade.Invoke(actors[i], new object[] { .07f });
                Require(audio[i].volume > .02f && audio[i].volume < .057f,
                    "Concurrent pen sources did not fade in at reduced volume");
            }
            float previous = audio[0].volume;
            type.GetField("noteAudioTargetVolume", F).SetValue(actors[0], 0f);
            fade.Invoke(actors[0], new object[] { .08f });
            Require(audio[0].volume > 0f && audio[0].volume < previous && sources.Contains(actors[0]),
                "A pen sound stopped before its fade-out");
            fade.Invoke(actors[0], new object[] { .4f });
            Require(audio[0].volume == 0f && !sources.Contains(actors[0]) && sources.Contains(actors[1]),
                "Fading one pen sound interrupted another seat");
            report.AppendLine("PASS two concurrent spatial pen emitters, reduced levels, independent fades");
        }
        finally
        {
            foreach (var actor in actors)
                if (actor) Object.DestroyImmediate(actor.gameObject);
        }
    }
}
