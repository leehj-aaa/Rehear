using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Playables;

public sealed partial class RehearAudienceMotionPreview
{
    static void CheckDeskPropVariants()
    {
        const string notebookMaterialFolder = "Assets/G-Star/UltimateNotes/Materials";
        var notebookMaterials = AssetDatabase.FindAssets("t:Material", new[] { notebookMaterialFolder })
            .Select(guid => AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid))).ToArray();
        if (notebookMaterials.Length != AudienceDeskPropsConfig.NotebookModelCount)
            throw new InvalidOperationException("The notebook material bank is incomplete.");
        foreach (var material in notebookMaterials)
        {
            if (!material || !material.shader || !material.shader.isSupported || ShaderUtil.ShaderHasError(material.shader) ||
                !material.GetTexture("Material_Texture2D_0") || !material.GetTexture("Material_Texture2D_1"))
                throw new InvalidOperationException("Notebook shader or texture failed to load: " + material?.name);
        }

        PrepareWritingInstruments();
        var scene = UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
        var report = new System.Collections.Generic.List<string>();
        try
        {
            var room = new GameObject("Desk prop verification");
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(room, scene);
            var seating = room.AddComponent<AudienceSeating>();
            seating.members = new Rehear.Evc.Audience.AudienceAgent[10];
            seating.seats = new AudienceSeat[10];
            seating.laptops = Enumerable.Range(0, 4).Select(i => new GameObject($"Test laptop {i}")).ToArray();
            foreach (var laptop in seating.laptops) laptop.transform.SetParent(room.transform);
            for (int i = 0; i < seating.members.Length; i++)
            {
                var actor = new GameObject($"Desk prop test actor {i}");
                actor.transform.SetParent(room.transform);
                var agent = actor.AddComponent<Rehear.Evc.Audience.AudienceAgent>();
                agent.Configure($"audience_{i + 1:00}", null);
                seating.members[i] = agent;
                foreach (var bone in new[] { "hand_r", "index_03_r", "thumb_03_r" })
                    new GameObject(bone).transform.SetParent(actor.transform, false);

                var seat = new GameObject($"Test seat {i}").AddComponent<AudienceSeat>();
                seat.transform.SetParent(room.transform);
                seat.transform.localPosition = new Vector3(i, 0f, 0f);
                seat.row = "test";
                seat.side = i.ToString();
                seat.laptopAnchor = new GameObject("Desk anchor").transform;
                seat.laptopAnchor.SetParent(seat.transform, false);
                seating.seats[i] = seat;
            }
            seating.Initialize(7);
            var owners = seating.seats.Where(s => s.HasNotebook).ToArray();
            if (owners.Length != 3 || seating.seats.Count(s => s.HasLaptop) != 4 || owners.Any(s => !s.TakesNotes))
                throw new InvalidOperationException("Unexpected laptop, notebook or writer count.");
            var models = new System.Collections.Generic.HashSet<Mesh>();
            var notebookNames = new System.Collections.Generic.HashSet<string>();
            var propType = typeof(AudienceAnimationPlayer).Assembly.GetType("AudienceNoteTakingProps", true);
            var update = propType.GetMethod("Update");
            foreach (var seat in owners)
            {
                var actor = seat.Occupant.transform;
                var props = Activator.CreateInstance(propType, new object[] { actor });
                update.Invoke(props, new object[] { seat, 0f, 0f, 0f });
                var notebook = actor.Find("Audience notebook");
                var book = notebook.Cast<Transform>().Single(child => child.name.StartsWith("Note_", StringComparison.Ordinal));
                var bookFilter = book.GetComponentInChildren<MeshFilter>(true);
                var bookRenderer = book.GetComponentInChildren<MeshRenderer>(true);
                if (!bookFilter || !bookFilter.sharedMesh || !bookRenderer || !bookRenderer.sharedMaterial ||
                    !bookRenderer.sharedMaterial.shader || bookRenderer.sharedMaterial.shader.name == "Hidden/InternalErrorShader")
                    throw new InvalidOperationException("Notebook mesh or material missing: " + book.name);
                var deskInstrument = notebook.Find("Desk pen");
                var handInstrument = notebook.Find("Hand pen");
                var deskMesh = deskInstrument.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                var handMesh = handInstrument.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                if (!notebookNames.Add(book.name) || !deskMesh || !models.Add(deskMesh) || deskMesh != handMesh ||
                    !deskInstrument.gameObject.activeSelf || handInstrument.gameObject.activeSelf)
                    throw new InvalidOperationException("Duplicate notebook or mismatched/unexpected writing instrument.");
                update.Invoke(props, new object[] { seat, .9f, .5f, 0f });
                if (deskInstrument.gameObject.activeSelf || !handInstrument.gameObject.activeSelf)
                    throw new InvalidOperationException("The writing instrument did not transfer to the hand.");
                report.Add($"{seat.Occupant.GetComponent<Rehear.Evc.Audience.AudienceAgent>().AgentId}: {book.name}, {deskMesh.name}");
            }
            var prepareAudio = typeof(AudienceAnimationPlayer).GetMethod("PrepareActionAudio", Flags);
            var sourcePositions = new System.Collections.Generic.HashSet<Vector3>();
            foreach (var seat in seating.seats.Where(s => s.HasLaptop || s.HasNotebook))
            {
                var actor = seat.Occupant.gameObject.AddComponent<AudienceAnimationPlayer>();
                var sound = Resources.Load<AudioClip>(seat.HasLaptop ? "Study/Audio/LaptopTyping" : "Study/Audio/NoteWriting");
                var origin = seat.HasLaptop ? seat.laptopAnchor.position :
                    actor.transform.Find("Audience notebook/Hand pen").position;
                var audio = (AudioSource)prepareAudio.Invoke(actor, new object[] { null, sound, "Desk audio check", origin });
                if (!sound || audio.clip != sound || audio.transform.parent != actor.transform || audio.spatialBlend != 1f ||
                    audio.spread != 0f || audio.transform.position != origin || !sourcePositions.Add(origin))
                    throw new InvalidOperationException("Desk audio did not use an independent 3D origin.");
            }
            report.Insert(0, "PASS separate notebook and instrument models; matching hand/desk props; 4 laptops and 3 handwriting seats.");
            report.Add($"PASS {notebookMaterials.Length} notebook shaders are supported, compile without errors, and retain both textures.");
            report.Add($"PASS {sourcePositions.Count} independent desk sound origins at the laptop or pen tip.");
        }
        finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene); }
        File.WriteAllLines("Temp/RehearDeskPropVariants.txt", report);
    }

    static void CheckNoteTaking(bool showFour = false)
    {
        PreviewNoteTaking(showFour);
        var noteVolume = typeof(AudienceAnimationPlayer).GetField("noteAudioTargetVolume", Flags)
            ?? throw new InvalidOperationException("Writing audio state is unavailable.");
        var writingFrames = bodies.ToDictionary(b => b, _ => 0);
        checkingReview = true;
        try
        {
            for (int frame = 0; frame < 120; frame++)
            {
                elapsed += .02f; EvaluatePreview(.02f);
                foreach (var body in bodies)
                    if ((float)noteVolume.GetValue(body) > 0f) writingFrames[body]++;
            }
            var report = new System.Collections.Generic.List<string>();
            foreach (var body in bodies)
            {
                bool hasNotebook = body.GetComponent<AudienceSeatAssignment>().Seat.HasNotebook;
                int notebooks = body.GetComponentsInChildren<Transform>(true).Count(t => t.name == "Audience notebook" && t.gameObject.activeInHierarchy);
                if (notebooks != (hasNotebook ? 1 : 0)) throw new InvalidOperationException("Duplicate/missing notebook: " + body.name);
                if (hasNotebook && writingFrames[body] == 0) throw new InvalidOperationException("No writing contact/audio: " + body.name);
                body.SetQuestionPaused(true);
                if ((float)noteVolume.GetValue(body) > 0f) throw new InvalidOperationException("Writing sound continued while paused.");
                if (hasNotebook)
                {
                    var assignment = body.GetComponent<AudienceSeatAssignment>();
                    var seat = assignment.Seat;
                    bool pencil = seat.UsesPencil, writes = seat.TakesNotes;
                    if (seat.CanHaveLaptop)
                    {
                        seat.Assign(assignment, true);
                        seat.AssignNotebook(true, pencil, writes);
                        body.ApplyPropPoses();
                        if (seat.HasNotebook || seat.TakesNotes || body.transform.Find("Audience notebook").gameObject.activeSelf)
                            throw new InvalidOperationException("Notebook remained visible with laptop assignment: " + body.name);
                        seat.Assign(assignment, false);
                        seat.AssignNotebook(true, pencil, writes);
                        body.ApplyPropPoses();
                    }
                    else if (seat.HasLaptop)
                        throw new InvalidOperationException("Unexpected laptop in a restricted seat: " + seat.SeatId);
                }
                report.Add($"{body.name}: notebooks={notebooks}, writingFrames={writingFrames[body]}, pause=quiet, laptop exclusion=pass");
            }
            if (Resources.FindObjectsOfTypeAll<GameObject>().Any(g => !EditorUtility.IsPersistent(g) && g.name == "Five Notebooks - Angle Review"))
                throw new InvalidOperationException("Old placement-review notebooks still present.");
            File.WriteAllLines(showFour ? "Temp/RehearRightSideNoteTakingAudit.txt" : "Temp/RehearNoteTakingAudit.txt",
                new[] {"PASS one notebook per assigned listener; writing contact and pause gates; legacy props removed."}.Concat(report));
        }
        finally { checkingReview = false; PreviewNoteTaking(showFour); }
    }

    static void CheckClarityRecovery()
    {
        StartReview();
        reviewAuto = false;
        reviewStarted = true;
        checkingReview = true;
        var catalog = AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        var cueReached = typeof(AudienceAnimationPlayer).GetMethod("RecoveryAudioCueReached", Flags);
        var report = new System.Collections.Generic.List<string>();
        try
        {
            foreach (var body in bodies)
                typeof(AudienceAnimationPlayer).GetMethod("UsePresentationMotionLimits", Flags).Invoke(body, null);
            foreach (string id in new[] { "CT_04.clarity_recovery_01", "CT_04.clarity_recovery_02" })
            {
                foreach (var body in bodies)
                {
                    if (!catalog.TryGetClip(id, body.Gender, out var clip) || clip.humanMotion || clip.isLooping)
                        throw new InvalidOperationException("Missing Generic recovery clip: " + id);
                    float cue = catalog.ComprehensionCueTime(id, body.Gender);
                    if (cue <= 0f || cue >= clip.length ||
                        !(AudioClip)typeof(AudienceAnimationPlayer).GetField("comprehensionClip", Flags).GetValue(body))
                        throw new InvalidOperationException("Missing recovery audio for " + body.name);
                    if (!body.PlayServerVariation(id, clip.length, 1f) || (bool)cueReached.Invoke(body, null))
                        throw new InvalidOperationException("Recovery cue must wait for the animation: " + body.name);
                }
                var onset = bodies.ToDictionary(body => body, _ => -1f);
                float time = 0f;
                while (time < 5.2f)
                {
                    time += .02f; elapsed += .02f; EvaluatePreview(.02f);
                    foreach (var body in bodies)
                        if (onset[body] < 0 && (bool)cueReached.Invoke(body, null)) onset[body] = time;
                }
                foreach (var body in bodies)
                {
                    float cue = catalog.ComprehensionCueTime(id, body.Gender);
                    if (onset[body] < cue - .001f || onset[body] > cue + .06f)
                        throw new InvalidOperationException($"{body.name}: expected cue at {cue:F3}s, got {onset[body]:F3}s");
                    report.Add($"{id} {body.name}: cue={onset[body]:F2}s, voice asset loaded");
                }
            }
            File.WriteAllLines("Temp/RehearCt04Audit.txt", report);
        }
        finally { checkingReview = false; paused = true; }
    }

    static void CheckEm05()
    {
        const string variation = "EM_05.restrained_disagreement";
        StartReview();
        int index = Array.FindIndex(reviewEntries, entry => entry.variationId == variation);
        if (index < 0) throw new InvalidOperationException("EM_05 catalog entry missing.");
        SelectReview(index); reviewAuto = false; checkingReview = true;
        var entry = reviewEntries[index];
        var report = new System.Collections.Generic.List<string>();
        try
        {
            foreach (var clip in new[] {entry.maleClip, entry.femaleClip})
            {
                if (!clip || clip.length <= 0f) throw new InvalidOperationException("EM_05 imported clip missing/empty.");
                string path = AssetDatabase.GetAssetPath(clip);
                if (!path.Contains("EM_05_restrained_disagreement_")) throw new InvalidOperationException("EM_05 uses an old clip: " + path);
                var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (!importer || importer.animationType != ModelImporterAnimationType.Generic)
                    throw new InvalidOperationException("EM_05 rig import is not Generic.");
                report.Add($"{path}: {clip.length:F2}s, {clip.frameRate:F0}fps, {AnimationUtility.GetCurveBindings(clip).Length} curves, Generic");
            }
            for (int frame = 0; frame < 180; frame++) { elapsed += .02f; EvaluatePreview(.02f); }
            var voicesField = typeof(AudienceAnimationPlayer).GetField("voices", Flags);
            foreach (var body in bodies)
            {
                var expected = body.Gender == AudienceGender.Male ? entry.maleClip : entry.femaleClip;
                var bindings = AnimationUtility.GetCurveBindings(expected).Where(b => b.type == typeof(Transform) && b.path.Length > 0).ToArray();
                int bound = bindings.Count(b => body.transform.Find(b.path));
                if (bindings.Length == 0 || bound < bindings.Length * .95f)
                    throw new InvalidOperationException($"EM_05 bone paths do not match {body.name}: {bound}/{bindings.Length}");
                var mixer = (UnityEngine.Animations.AnimationMixerPlayable)typeof(AudienceAnimationPlayer).GetField("mixer", Flags).GetValue(body);
                bool playing = false;
                foreach (var voice in (System.Collections.IEnumerable)voicesField.GetValue(body))
                {
                    var type = voice.GetType();
                    if ((AnimationClip)type.GetField("clip").GetValue(voice) == expected &&
                        mixer.GetInputWeight((int)type.GetField("port").GetValue(voice)) > .5f) playing = true;
                }
                if (!playing) throw new InvalidOperationException("EM_05 not playing on " + body.name);
                foreach (var bone in body.GetComponentsInChildren<Transform>())
                    if (!float.IsFinite(bone.localRotation.x) || !float.IsFinite(bone.localPosition.x))
                        throw new InvalidOperationException("Invalid EM_05 pose: " + body.name + "/" + bone.name);
                report.Add($"{body.name}: replacement clip playing, finite pose, bone curves={bound}/{bindings.Length}");
            }
            File.WriteAllLines("Temp/RehearEm05Audit.txt", new[] {"PASS EM_05 replacement import, catalog and playback on 10 listeners with gaze enabled."}.Concat(report));
        }
        finally { paused = true; checkingReview = false; }
    }

    [MenuItem("Rehear/Audience/Preview Handwritten Notes")]
    static void PreviewNoteTaking() => PreviewNoteTaking(showFour: false);

    [MenuItem("Rehear/Audience/Preview Four Writers")]
    static void PreviewFourWriters() => PreviewNoteTaking(showFour: true);

    static void PreviewNoteTaking(bool showFour)
    {
        PrepareWritingInstruments();
        PrepareBlankNotebooks();
        const string variation = "ACT_09.note_taking";
        StartReview();
        int index = Array.FindIndex(reviewEntries, entry => entry.variationId == variation);
        if (index < 0) throw new InvalidOperationException("The note-taking clip is not registered.");
        SelectReview(index);
        reviewAuto = false;
        var seating = root.GetComponent<AudienceSeating>();
        if (showFour)
        {
            var rows = new[] { "front", "extra_1", "middle", "extra_2" };
            foreach (var seat in seating.seats) seat.AssignNotebook(false, false, false);
            for (int i = 0; i < rows.Length; i++)
            {
                var seat = seating.seats.Single(item => item.row == rows[i] && item.side == "right");
                if (seat.HasLaptop)
                {
                    foreach (var laptop in seating.SpawnedLaptops)
                        if (laptop && (laptop.transform.position - seat.laptopAnchor.position).sqrMagnitude < .04f)
                            laptop.SetActive(false);
                    seat.Assign(seat.Occupant, false);
                }
                seat.AssignNotebook(true, i % 2 == 1, true, i, i);
            }
        }
        var writers = bodies.Where(body => body.GetComponent<AudienceSeatAssignment>()?.Seat?.HasNotebook == true).ToArray();
        if (writers.Length == 0 || showFour && writers.Length != 4)
            throw new InvalidOperationException("The expected note-taking seats are missing.");
        foreach (var body in writers)
        {
            var seat = body.GetComponent<AudienceSeatAssignment>().Seat;
            seat.AssignNotebook(true, seat.UsesPencil, true);
            if (!body.PlayServerVariation(variation, 4f, 1f))
                throw new InvalidOperationException("Note-taking preview rejected: " + body.name);
        }
        var writer = writers.FirstOrDefault(body => body.Gender == AudienceGender.Female) ?? writers[0];
        reviewStarted = true;
        while (elapsed < (showFour ? 1.7f : 1.1f))
        {
            elapsed += .02f;
            EvaluatePreview(.02f);
        }
        paused = true;
        var wrist = writer.GetComponentsInChildren<Transform>().First(bone => bone.name == "hand_r");
        var posedWrist = wrist.localRotation;
        ((UnityEngine.Playables.PlayableGraph)GraphField.GetValue(writer)).Evaluate(0);
        float wristCorrection = Quaternion.Angle(posedWrist, wrist.localRotation);
        writer.ApplyPropPoses();
        var note = writer.transform.Find("Audience notebook");
        if (!note || !note.Find("Hand pen").gameObject.activeSelf)
            throw new InvalidOperationException("Expected the note-taking animation and its handheld pen.");
        var view = SceneView.lastActiveSceneView;
        if (view)
        {
            var focus = note.position + Vector3.up * .05f;
            var sight = note.right * .28f + note.forward * .32f + Vector3.up * .36f;
            if (showFour)
            {
                var selected = writers.Select(body => body.GetComponent<AudienceSeatAssignment>().Seat).ToArray();
                var center = selected.Aggregate(Vector3.zero, (sum, item) => sum + item.transform.position) / selected.Length;
                var opposite = seating.seats.Single(item => item.SeatId == "middle_left").transform.position;
                var front = selected.Single(item => item.row == "front").transform.position;
                var back = selected.Single(item => item.row == "extra_2").transform.position;
                var outward = Vector3.ProjectOnPlane(center - opposite, Vector3.up).normalized;
                focus = center + Vector3.up * .36f;
                sight = -outward + (front - back).normalized * .32f + Vector3.up * .80f;
                Selection.activeObject = null;
                var visibility = SceneVisibilityManager.instance;
                foreach (var roomPart in root.scene.GetRootGameObjects()
                    .Where(item => item.name == "_Environment")
                    .SelectMany(item => item.GetComponentsInChildren<Transform>())
                    .Where(item => item.name.IndexOf("wall", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        item.name.IndexOf("ceiling", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        item.name.StartsWith("Blinds", StringComparison.OrdinalIgnoreCase)))
                {
                    if (visibility.IsHidden(roomPart.gameObject)) continue;
                    hidden.Add(roomPart.gameObject);
                    visibility.Hide(roomPart.gameObject, true);
                }
            }
            view.orthographic = showFour;
            view.LookAtDirect(focus, Quaternion.LookRotation(-sight), showFour ? 1.55f : .28f);
            view.Focus();
            view.Repaint();
        }
        var seats = seating.seats;
        foreach (var body in writers)
        {
            var props = body.transform.Find("Audience notebook");
            if (!props || !props.Find("Hand pen").gameObject.activeSelf)
                throw new InvalidOperationException("Missing handheld instrument: " + body.name);
        }
        File.WriteAllText("Temp/RehearAudienceNoteTaking.txt", $"PASS {writers.Length} notebook owners: {string.Join(", ", writers.Select(body => body.name))}. {variation}, instruments in hand. Paused at {elapsed:F2}s.\n" +
            $"Laptops={seats.Count(s => s.HasLaptop)} Notebooks={seats.Count(s => s.HasNotebook)} Empty={seats.Count(s => !s.HasLaptop && !s.HasNotebook)} WristCorrection={wristCorrection:F2}deg\n" +
            string.Join("\n", seats.Select(s => $"{s.SeatId} {s.Occupant?.name} {(s.HasLaptop ? "laptop" : s.HasNotebook ? s.UsesPencil ? "notebook+pencil" : "notebook+pen" : "empty")}{(s.TakesNotes ? " (writer)" : "")}")));
        foreach (var owner in writers)
        {
            CaptureNoteTaking(owner, owner.transform.Find("Audience notebook"));
            File.Copy("Temp/NoteTaking-close.png", $"Temp/NoteTaking-{owner.name}.png", true);
        }
        CaptureNoteTaking(writer, note);

    }

    static void PrepareWritingInstruments()
    {
        const string output = "Assets/Resources/AudienceProps";
        Directory.CreateDirectory(output);
        foreach (bool pencil in new[] {false, true})
        {
            string name = pencil ? "Pencil" : "Pen";
            string destination = $"{output}/{name}.prefab";
            string paletteName = pencil ? "WritingPencils" : "WritingPens";
            string palettePath = $"{output}/{paletteName}.prefab";
            var paletteAsset = AssetDatabase.LoadAssetAtPath<GameObject>(palettePath);
            bool buildPalette = !paletteAsset || paletteAsset.transform.childCount != AudienceDeskPropsConfig.PensPerType;
            bool buildLegacy = !AssetDatabase.LoadAssetAtPath<GameObject>(destination);
            if (!buildPalette && !buildLegacy) continue;
            var source = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Pack2/School_Supplies_3D_Model_Mega_Pack/Assets/Prefabs/{name}s.prefab");
            var originals = source.GetComponentsInChildren<MeshFilter>();
            var palette = new GameObject(paletteName);
            try
            {
                for (int index = 1; index <= (buildPalette ? AudienceDeskPropsConfig.PensPerType : 1); index++)
                {
                    string modelName = name + index;
                    var original = originals.First(m => m.name == modelName);
                    var holder = CreateWritingInstrument(original, modelName, pencil ? .17f : .145f);
                    holder.transform.SetParent(palette.transform, false);
                    if (index == 1 && buildLegacy) PrefabUtility.SaveAsPrefabAsset(holder, destination);
                }
                if (buildPalette) PrefabUtility.SaveAsPrefabAsset(palette, palettePath);
            }
            finally { UnityEngine.Object.DestroyImmediate(palette); }
        }
    }

    static GameObject CreateWritingInstrument(MeshFilter original, string name, float size)
    {
        var mesh = original.sharedMesh;
        var bounds = mesh.bounds;
        int axis = bounds.size.x > bounds.size.y ? 0 : 1;
        if (bounds.size.z > bounds.size[axis]) axis = 2;
        float length = bounds.size[axis];
        // Detect the sharpened/nib end from the radius of each end's vertices.
        var vertices = mesh.vertices;
        float EndRadius(bool high) => vertices
            .Where(v => high ? v[axis] > bounds.max[axis] - length * .025f : v[axis] < bounds.min[axis] + length * .025f)
            .Select(v => { var delta = v - bounds.center; delta[axis] = 0; return delta.sqrMagnitude; })
            .DefaultIfEmpty(0).Average();
        bool tipAtMax = EndRadius(true) < EndRadius(false);
        Vector3 direction = Vector3.zero;
        direction[axis] = tipAtMax ? -1 : 1;
        var rotation = Quaternion.FromToRotation(direction, Vector3.up);
        var tip = bounds.center;
        tip[axis] = tipAtMax ? bounds.max[axis] : bounds.min[axis];
        float scale = size / length;
        var holder = new GameObject(name);
        var model = new GameObject("School Supplies " + name);
        model.transform.SetParent(holder.transform, false);
        model.transform.localRotation = rotation;
        model.transform.localScale = Vector3.one * scale;
        model.transform.localPosition = -(rotation * tip) * scale;
        model.AddComponent<MeshFilter>().sharedMesh = mesh;
        model.AddComponent<MeshRenderer>().sharedMaterials = original.GetComponent<MeshRenderer>().sharedMaterials;
        return holder;
    }

    static void CaptureNoteTaking(AudienceAnimationPlayer writer, Transform note)
    {
        var go = new GameObject("Note inspection camera") { hideFlags = HideFlags.HideAndDontSave };
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go, writer.gameObject.scene);
        var camera = go.AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color(.15f,.15f,.15f);
        camera.scene = writer.gameObject.scene;
        camera.enabled = false;
        camera.stereoTargetEye = StereoTargetEyeMask.None;
        camera.orthographic = false; camera.fieldOfView = 38; camera.nearClipPlane = .005f;
        var focus = note.position + Vector3.up * .05f;
        camera.transform.position = focus + note.right * .28f + note.forward * .32f + Vector3.up * .36f;
        camera.transform.LookAt(focus);
        var rt = new RenderTexture(1200, 1000, 24);
        var previous = RenderTexture.active;
        camera.targetTexture = rt;
        var hiddenRenderers = hidden.Where(g => g).SelectMany(g => g.GetComponentsInChildren<Renderer>()).Where(r => !r.forceRenderingOff).ToArray();
        foreach (var renderer in hiddenRenderers) renderer.forceRenderingOff = true;
        try {
            camera.Render(); RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0); tex.Apply();
            File.WriteAllBytes("Temp/NoteTaking-close.png", tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        } finally { foreach (var renderer in hiddenRenderers) if (renderer) renderer.forceRenderingOff = false; RenderTexture.active = previous; camera.targetTexture = null; UnityEngine.Object.DestroyImmediate(rt); UnityEngine.Object.DestroyImmediate(go); }
    }
    static bool reviewMode, reviewStarted, reviewReturned, reviewAuto=true;
    static bool focusedReview;
    static readonly System.Collections.Generic.Dictionary<AudienceAnimationPlayer,float> focusedNext=new System.Collections.Generic.Dictionary<AudienceAnimationPlayer,float>();
    static readonly System.Collections.Generic.List<GameObject> focusedSuspended=new System.Collections.Generic.List<GameObject>();
    static AudienceAnimationCatalog.Entry[] reviewEntries;
    static int reviewIndex;
    static float reviewDuration, reviewStartedAt;
    static string reviewStatus;
    static readonly string[] ReviewGroups={"BL_","AL_","EM_","CT_","ACT_","QS_","AP_"};
    static readonly string[] ReviewGroupNames={"기본 듣기","주의·긍정 반응","감정 반응","이해·혼란 반응","개별 행동","질문 손들기","박수"};

    static void StartFocusedPropsReview()
    {
        typeof(RehearQuestionFlowPreview).GetMethod("Stop",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).Invoke(null,null);
        typeof(RehearFeedbackPreview).GetMethod("Stop",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static).Invoke(null,null);
        StopPreview();focusedReview=true;
        try {
            RehearPhotoAudioPreview.Prepare();
            var scene=UnityEngine.SceneManagement.SceneManager.GetSceneByPath("Assets/01_Scene/Scene_02_Presentation.unity");
            if(!scene.isLoaded)scene=UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/01_Scene/Scene_02_Presentation.unity",UnityEditor.SceneManagement.OpenSceneMode.Additive);
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(scene);
            StartReview();
            focusedReview=true;
            for(int i=0;i<UnityEngine.SceneManagement.SceneManager.sceneCount;i++){
                var other=UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if(other!=scene)foreach(var item in other.GetRootGameObjects())if(item.activeSelf){focusedSuspended.Add(item);item.SetActive(false);}
            }
            reviewEntries=new[]{"ACT_06.smallstretch","ACT_02.photoslide"}.Select(id=>reviewEntries.Single(e=>e.variationId==id)).ToArray();
            SelectReview(0);
            var camera=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Camera>(true)).FirstOrDefault(c=>c.CompareTag("MainCamera"));
            var view=SceneView.lastActiveSceneView;
            if(view&&camera){view.orthographic=false;view.LookAtDirect(camera.transform.position+camera.transform.forward*3,camera.transform.rotation,1.5f);}
        }catch{StopPreview();focusedReview=false;throw;}
    }

    static string ReviewTitle(AudienceAnimationCatalog.Entry entry)
    {
        int group=Array.FindIndex(ReviewGroups,p=>entry.variationId.StartsWith(p,StringComparison.Ordinal));
        return AudienceSeatAssignment.IsSideConversation(entry.variationId)?"옆 대화 · L/R 함께 보기":
            (group>=0?ReviewGroupNames[group]:"청중 동작")+" · "+entry.variationId;
    }

    [MenuItem("Rehear/Audience/Review All Animations")]
    static void StartReview()
    {
        focusedReview=false;
        OpenPreview(true);
        var catalog=AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
        reviewEntries=catalog.Entries.Where(e=>e!=null && !string.IsNullOrEmpty(e.variationId) &&
                e.variationId!="ACT_08.side_conversation_r")
            .OrderBy(e=>Array.FindIndex(ReviewGroups,p=>e.variationId.StartsWith(p,StringComparison.Ordinal)))
            .ThenBy(e=>e.variationId,StringComparer.Ordinal).ToArray();
        if(reviewEntries.Length==0)throw new InvalidOperationException("No audience animations registered.");
        reviewMode=true;cursor=trace.frames.Length;reviewAuto=true;
        SelectReview(0);
    }

    static void SelectConversationReview()
    {
        SelectReview(Array.FindIndex(reviewEntries,e=>AudienceSeatAssignment.IsSideConversation(e.variationId)));
        reviewAuto=false;
    }

    static void SelectReview(int index)
    {
        if(!root || reviewEntries==null)return;
        foreach(var body in bodies){body.ReleaseQuestionTurn();body.StopAction();}
        reviewIndex=Mathf.Clamp(index,0,reviewEntries.Length-1);
        elapsed=0;lastTime=EditorApplication.timeSinceStartup;paused=false;
        reviewStarted=false;reviewReturned=false;latest.Clear();
        focusedNext.Clear();
        var entry=reviewEntries[reviewIndex];
        if(entry.variationId==AudienceAnimationPlayer.QuestionGesture)
            foreach(var body in bodies)body.ReserveQuestionTurn();
        reviewDuration=Mathf.Max(6f,entry.maleClip?entry.maleClip.length:0,entry.femaleClip?entry.femaleClip.length:0);
        if(AudienceSeatAssignment.IsSideConversation(entry.variationId)) {
            var catalog=AssetDatabase.LoadAssetAtPath<AudienceAnimationCatalog>("Assets/Settings/AudienceAnimationCatalog.asset");
            foreach(var e in catalog.Entries.Where(e=>AudienceSeatAssignment.IsSideConversation(e.variationId)))
                reviewDuration=Mathf.Max(reviewDuration,e.maleClip?e.maleClip.length:0,e.femaleClip?e.femaleClip.length:0);
        }
        reviewStatus="기본 자세로 전환 중";
        foreach(var gaze in gazes) if(gaze) gaze.ResetManualGaze();
        SceneView.RepaintAll();if(window)window.Repaint();
    }

    static void AdvanceReview()
    {
        if(focusedReview){AdvanceFocusedProps();return;}
        if(!reviewStarted && elapsed>=1f) {
            var entry=reviewEntries[reviewIndex];
            if(entry.variationId==AudienceAnimationPlayer.QuestionGesture && bodies.Any(body=>!body.IsAtBaseline)) {
                if(elapsed>=8f)throw new InvalidOperationException("Audience did not return to baseline for the question gesture.");
                return;
            }
            reviewStarted=true;
            reviewStartedAt=elapsed;
            bool paired=AudienceSeatAssignment.IsSideConversation(entry.variationId);
            bool pairSent=false;int count=0;
            foreach(var body in bodies) {
                var seat=body.GetComponent<AudienceSeatAssignment>();
                if(!seat || !seat.Allows(entry.variationId))continue;
                bool accepted;
                if(entry.variationId==AudienceAnimationPlayer.QuestionGesture) {
                    accepted=body.PlayQuestionGesture();
                }else if(paired && pairSent)accepted=true;
                else accepted=body.PlayServerVariation(entry.variationId,reviewDuration,1f);
                if(!accepted)throw new InvalidOperationException("Review rejected: "+body.name+" / "+entry.variationId);
                if(paired)pairSent=true;
                latest[body.GetComponent<Rehear.Evc.Audience.AudienceAgent>().AgentId]=ReviewTitle(entry);count++;
            }
            if(count==0 || (paired && count!=2))
                throw new InvalidOperationException("Unexpected eligible audience count for "+entry.variationId+": "+count);
            reviewStatus=$"{count}명 재생 중 · 시선·소품 포함";
            File.AppendAllText("Temp/RehearAnimationReview.txt",$"START {reviewIndex+1}/{reviewEntries.Length} {entry.variationId} actors={count} duration={reviewDuration:F2}\n");
        }
        // Allow the laptop turn to complete before judging the end of a full clip.
        float end=reviewStartedAt+reviewDuration+2f;
        if(reviewStarted && !reviewReturned && elapsed>=end) {
            foreach(var body in bodies){body.ReleaseQuestionTurn();body.StopAction();}
            reviewReturned=true;reviewStatus="기본 자세로 복귀 중";
        }
        if(reviewReturned && elapsed>=end+1.5f) {
            reviewStatus="다음 동작으로 이동하거나 다시 재생할 수 있습니다.";
            if(reviewAuto) {
                if(reviewIndex+1<reviewEntries.Length)SelectReview(reviewIndex+1);
                else if(focusedReview)SelectReview(0);
                else {reviewAuto=false;reviewStatus="전체 순서 재생 완료";}
            }
        }
    }

    static void AdvanceFocusedProps()
    {
        var ordered=bodies.OrderBy(b=>b.Gender).ThenBy(b=>b.name,StringComparer.Ordinal).ToArray();
        if(focusedNext.Count==0){
            for(int i=0;i<ordered.Length;i++)focusedNext[ordered[i]]=1f+i*.15f;
            File.AppendAllText("Temp/RehearAnimationReview.txt","SPLIT PREVIEW: 3 SmallStretch + 3 PhotoSlide, both genders in each group.\n");
        }
        for(int i=0;i<ordered.Length;i++){
            var body=ordered[i];if(elapsed<focusedNext[body])continue;
            var entry=reviewEntries[i%2];
            var clip=body.Gender==AudienceGender.Female?entry.femaleClip:entry.maleClip;
            if(!clip||!body.PlayServerVariation(entry.variationId,clip.length,1f))throw new InvalidOperationException("Split review rejected: "+body.name);
            latest[body.GetComponent<Rehear.Evc.Audience.AudienceAgent>().AgentId]=ReviewTitle(entry);
            focusedNext[body]=elapsed+clip.length+2f;
            File.AppendAllText("Temp/RehearAnimationReview.txt",$"SPLIT {body.name} {body.Gender} {entry.variationId} clip={AssetDatabase.GetAssetPath(clip)}\n");
        }
        reviewStarted=true;reviewStatus="SmallStretch 3명 · Photo Slide 3명 동시 재생";
    }

    static void CaptureFocusedPhoto()
    {
        if(!root||!focusedReview)StartFocusedPropsReview();
        RehearPhotoAudioPreview.Suppress=true;
        try {
        SelectReview(0);
        while(elapsed<3f){elapsed+=1f/60;EvaluatePreview(1f/60);}
        CapturePhotoCamera(bodies[0],null,false);
        File.Copy("Temp/PhotoAim-scene.png","Temp/PhotoAim-operating.png",true);
        while(elapsed<5.5f){elapsed+=1f/60;EvaluatePreview(1f/60);}
        CapturePhotoCamera(bodies[0],null,false);
        File.Copy("Temp/PhotoAim-scene.png","Temp/PhotoAim-raised.png",true);
        while(elapsed<8f){elapsed+=1f/60;EvaluatePreview(1f/60);}
        var report=new System.Text.StringBuilder();
        foreach(var body in bodies.Where(b=>b.IsTakingPhoto)){
            var phone=(GameObject)typeof(AudienceAnimationPlayer).GetField("photoPhone",Flags).GetValue(body);
            var screen=body.GetComponent<AudienceGazeController>().SlideTarget;
            float angle=Vector3.Angle(-phone.transform.forward,screen.position-phone.transform.position);
            var flatSlide=Vector3.ProjectOnPlane(screen.position-body.transform.position,Vector3.up);
            var flatForward=Vector3.ProjectOnPlane(body.transform.forward,Vector3.up);
            float facingError=Vector3.Angle(flatForward,flatSlide);
            report.AppendLine($"{body.name}: animation-only grip, seated facing -> {screen.name}, error={facingError:F2}deg, phone lens error={angle:F2}deg, parent={phone.transform.parent.name}");
            var hand=body.GetComponentsInChildren<Transform>().Single(t=>t.name=="hand_r");
            var thigh=body.GetComponentsInChildren<Transform>().Single(t=>t.name=="thigh_r");
            var grip=phone.GetComponent<AudiencePhotoGrip>();
            report.AppendLine($"  free wrist distance from lap={(hand.position-thigh.TransformPoint(grip.wristInThigh)).magnitude:F4}m (authored manipulation restored below shooting height), rest bones={grip.restPose.Length}");
            CapturePhotoCamera(body,phone.transform,true);
        }
        CapturePhotoCamera(bodies[0],null,false);
        File.WriteAllText("Temp/RehearPhotoAim.txt",report.ToString());
        lastTime=EditorApplication.timeSinceStartup;
        } finally { RehearPhotoAudioPreview.Suppress=false; }
    }

    static void FreezeFocusedPhoto()
    {
        if(!root||!focusedReview)StartFocusedPropsReview();
        RehearPhotoAudioPreview.Suppress=true;
        try {
            SelectReview(0);
            // The three PhotoSlide actors have raised their phones at this point.
            // Freeze the custom editor preview (not Play Mode) so the scene camera
            // can still be moved and its Transform can be edited normally.
            while(elapsed<5.5f){elapsed+=1f/60f;EvaluatePreview(1f/60f);}
            reviewAuto=false;
            paused=true;
            reviewStatus="사진 촬영 자세에서 일시정지 · 카메라를 조정한 뒤 계속 재생을 누르세요";
            lastTime=EditorApplication.timeSinceStartup;
            SceneView.RepaintAll();
            if(window)window.Repaint();
        } finally { RehearPhotoAudioPreview.Suppress=false; }
    }

    static void TraceFocusedPhotoTurn()
    {
        if(!root||!focusedReview)StartFocusedPropsReview();
        RehearPhotoAudioPreview.Suppress=true;
        try {
            SelectReview(0);
            var body=bodies.Single(item=>item.name.StartsWith("Aud_W_01_FT2_Business",StringComparison.OrdinalIgnoreCase));
            var pelvis=body.GetComponentsInChildren<Transform>().Single(item=>item.name=="pelvis");
            var spine=body.GetComponentsInChildren<Transform>().Single(item=>item.name=="spine_01");
            var seat=body.GetComponent<AudienceSeatAssignment>().Seat;
            var report=new System.Text.StringBuilder("frame,time,rootYaw,rootStep,pelvisStep,spineStep,rootX,rootY,rootZ,hipX,hipY,hipZ,hipSeatDistance,photo\n");
            float previousYaw=body.transform.eulerAngles.y;
            var previousPelvis=pelvis.rotation;
            var previousSpine=spine.rotation;
            for(int frame=0;frame<360;frame++) {
                const float dt=1f/60f;
                elapsed+=dt;EvaluatePreview(dt);
                float yaw=body.transform.eulerAngles.y;
                float rootStep=Mathf.Abs(Mathf.DeltaAngle(previousYaw,yaw));
                float pelvisStep=Quaternion.Angle(previousPelvis,pelvis.rotation);
                float spineStep=Quaternion.Angle(previousSpine,spine.rotation);
                var rootPosition=body.transform.position;
                var hipPosition=pelvis.position;
                report.AppendLine($"{frame},{elapsed:F3},{yaw:F4},{rootStep:F4},{pelvisStep:F4},{spineStep:F4},"+
                    $"{rootPosition.x:F4},{rootPosition.y:F4},{rootPosition.z:F4},{hipPosition.x:F4},{hipPosition.y:F4},{hipPosition.z:F4},"+
                    $"{Vector3.Distance(hipPosition,seat.transform.position):F4},{body.IsTakingPhoto}");
                previousYaw=yaw;previousPelvis=pelvis.rotation;previousSpine=spine.rotation;
            }
            File.WriteAllText("Temp/RehearPhotoTurnTrace.csv",report.ToString());
            paused=true;lastTime=EditorApplication.timeSinceStartup;SceneView.RepaintAll();
        } finally { RehearPhotoAudioPreview.Suppress=false; }
    }

    static void CapturePhotoCamera(AudienceAnimationPlayer body,Transform phone,bool close)
    {
        var go=new GameObject("Photo inspection camera"){hideFlags=HideFlags.HideAndDontSave};
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,body.gameObject.scene);
        var camera=go.AddComponent<Camera>();
        var view=SceneView.lastActiveSceneView;
        if(view)camera.CopyFrom(view.camera);
        camera.scene=body.gameObject.scene;
        camera.enabled=false;camera.stereoTargetEye=StereoTargetEyeMask.None;camera.cullingMask&=~(1<<LayerMask.NameToLayer("UI"));
        if(close){
            camera.transform.position=phone.position-phone.forward*.48f+phone.right*.15f;
            camera.transform.LookAt(phone.position,Vector3.up);camera.orthographic=false;camera.fieldOfView=42;camera.nearClipPlane=.01f;
        }else {
            var center=Vector3.zero;var forward=Vector3.zero;
            foreach(var actor in bodies){center+=actor.transform.position;forward+=actor.transform.forward;}
            center/=bodies.Length;forward=Vector3.ProjectOnPlane(forward,Vector3.up).normalized;
            camera.transform.position=center+forward*3.3f+Vector3.up*1.55f;
            camera.transform.LookAt(center+Vector3.up*1f);camera.orthographic=false;camera.fieldOfView=65;camera.nearClipPlane=.03f;
        }
        int w=close?900:1600,h=close?900:900;
        var rt=new RenderTexture(w,h,24);var old=RenderTexture.active;camera.targetTexture=rt;
        try{
            camera.Render();RenderTexture.active=rt;
            var tex=new Texture2D(w,h,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,w,h),0,0);tex.Apply();
            File.WriteAllBytes(close?$"Temp/PhotoAim-{body.name}.png":"Temp/PhotoAim-scene.png",tex.EncodeToPNG());
            UnityEngine.Object.DestroyImmediate(tex);
        }finally{RenderTexture.active=old;camera.targetTexture=null;rt.Release();UnityEngine.Object.DestroyImmediate(rt);UnityEngine.Object.DestroyImmediate(go);}
    }

    static void DrawReviewOverlay(SceneView view)
    {
        if(!reviewMode || !root || reviewEntries==null)return;
        Handles.BeginGUI();
        var width=Mathf.Min(600f,view.position.width-32f);
        GUI.Box(new Rect(16,48,width,focusedReview?100:106),GUIContent.none);
        var style=new GUIStyle(EditorStyles.boldLabel){fontSize=18,wordWrap=true};
        GUI.Label(new Rect(26,54,width-20,48),focusedReview?"동시 비교 · 남녀 각각 다른 파일 적용\nSmallStretch 3명 / Photo Slide 3명":$"동작 점검 {reviewIndex+1}/{reviewEntries.Length}\n{ReviewTitle(reviewEntries[reviewIndex])}",style);
        if(focusedReview){
            if(GUI.Button(new Rect(16,120,170,28),"두 동작 함께 다시 보기"))SelectReview(0);
            if(GUI.Button(new Rect(194,120,100,28),"점검 종료")){StopPreview();focusedReview=false;}
        }else{
            GUI.enabled=reviewIndex>0;
            if(GUI.Button(new Rect(16,120,80,28),"이전"))SelectReview(reviewIndex-1);
            GUI.enabled=true;
            if(GUI.Button(new Rect(102,120,96,28),"다시 보기"))SelectReview(reviewIndex);
            if(GUI.Button(new Rect(204,120,96,28),paused?"계속 재생":"일시정지")){paused=!paused;lastTime=EditorApplication.timeSinceStartup;}
            GUI.enabled=reviewIndex<reviewEntries.Length-1;
            if(GUI.Button(new Rect(306,120,80,28),"다음"))SelectReview(reviewIndex+1);
            GUI.enabled=true;
            if(GUI.Button(new Rect(392,120,120,28),reviewAuto?"자동 넘김 켜짐":"자동 넘김 꺼짐"))reviewAuto=!reviewAuto;
        }
        Handles.EndGUI();
    }

    void DrawReview()
    {
        if(!root || reviewEntries==null){reviewMode=false;return;}
        EditorGUILayout.LabelField($"청중 동작 점검 · {reviewIndex+1} / {reviewEntries.Length}",EditorStyles.boldLabel);
        EditorGUILayout.LabelField(ReviewTitle(reviewEntries[reviewIndex]),EditorStyles.wordWrappedLabel);
        EditorGUILayout.LabelField(reviewStatus,EditorStyles.wordWrappedLabel);
        EditorGUILayout.LabelField($"현재 단계 {elapsed:F1}초");
        reviewAuto=EditorGUILayout.Toggle("자동으로 다음 동작",reviewAuto);
        GUILayout.BeginHorizontal();
        GUI.enabled=reviewIndex>0;if(GUILayout.Button("이전"))SelectReview(reviewIndex-1);
        GUI.enabled=true;if(GUILayout.Button("다시 보기"))SelectReview(reviewIndex);
        GUI.enabled=reviewIndex<reviewEntries.Length-1;if(GUILayout.Button("다음"))SelectReview(reviewIndex+1);
        GUI.enabled=true;GUILayout.EndHorizontal();
        if(GUILayout.Button(paused?"계속 재생":"일시정지")){paused=!paused;lastTime=EditorApplication.timeSinceStartup;}
        int selected=EditorGUILayout.Popup("동작 선택",reviewIndex,reviewEntries.Select(ReviewTitle).ToArray());
        if(selected!=reviewIndex)SelectReview(selected);
        if(GUILayout.Button("맨 뒤 두 사람 대화 보기"))SelectConversationReview();
        EditorGUILayout.HelpBox("점검용으로 같은 동작을 함께 재생합니다. 타이핑은 노트북 보유자, 옆 대화는 맨 뒤 두 사람에게만 적용됩니다.",MessageType.Info);
        if(GUILayout.Button("점검 종료"))StopPreview();
    }

    static void CheckReview()
    {
        StartReview();reviewAuto=false;
        File.WriteAllText("Temp/RehearAnimationReview.txt","");
        checkingReview=true;
        try {
            for(int i=0;i<reviewEntries.Length;i++) {
                SelectReview(i);reviewAuto=false;
                for(int frame=0;frame<400 && !reviewStarted;frame++){elapsed+=.02f;EvaluatePreview(.02f);}
                if(!reviewStarted)throw new Exception("Review did not start: "+i);
            }
        }finally{checkingReview=false;}
        File.AppendAllText("Temp/RehearAnimationReview.txt",$"PASS {reviewEntries.Length} steps: every registered animation starts on eligible seats; L/R tested together. Visual review still required.\n");
        SelectReview(0);reviewAuto=false;
    }
}
