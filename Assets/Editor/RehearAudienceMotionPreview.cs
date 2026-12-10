using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

/// <summary>Editor-only replay of real scheduler output with synthetic evidence.</summary>
[InitializeOnLoad]
public sealed partial class RehearAudienceMotionPreview : EditorWindow
{
    [Serializable] public sealed class Trace { public float duration; public int seed; public AudienceDto[] audiences; public Frame[] frames; }
    [Serializable] public sealed class Frame { public float time; public AudienceReactionResponse response; }
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    const string Request = "Temp/RehearAudienceMotion.request";
    const string TracePath = "Temp/AudienceReactionPreview.json";
    static readonly MethodInfo CreateGraph = typeof(AudienceAnimationPlayer).GetMethod("CreateAnimationGraph", Flags);
    static readonly MethodInfo Advance = typeof(AudienceAnimationPlayer).GetMethod("Advance", Flags);
    static readonly FieldInfo GraphField = typeof(AudienceAnimationPlayer).GetField("playableGraph", Flags);
    static GameObject root;
    static AudienceAgent[] actors;
    static AudienceAnimationPlayer[] bodies;
    static Trace trace;
    static readonly Dictionary<string,string> latest = new Dictionary<string,string>();
    static readonly List<GameObject> hidden = new List<GameObject>();
    static GameObject temporarilyHiddenSessionReady;
    static double lastTime;
    static float elapsed;
    static int cursor;
    static bool paused;
    static bool checkingReview;
    static AudioClip playingActionAudio;
    static readonly Dictionary<(AudienceAnimationPlayer,string),AudioClip> previewActionAudio = new();
    static bool typingDemo;
    static bool conversationDemo, conversationStarted;
    static bool playerHeadDemo;
    static GameObject virtualPlayerHead;
    static Material virtualPlayerHeadMaterial;
    static Vector3 virtualPlayerHeadCenter;
    static Vector3 virtualPlayerHeadMoveAxis;
    static float LoopDuration => playerHeadDemo?3600f:conversationDemo?14f:typingDemo?20f:trace.duration;
    static readonly Dictionary<AudienceAnimationPlayer,float> typingAt = new Dictionary<AudienceAnimationPlayer,float>();
    static double diagnosticAt;
    static AudienceGazeController[] gazes;
    static RehearAudienceMotionPreview window;

    static RehearAudienceMotionPreview()
    {
        EditorApplication.update += Tick;
        SceneView.duringSceneGui += DrawReviewOverlay;
        AssemblyReloadEvents.beforeAssemblyReload += StopPreview;
        AudienceAnimationPlayer.PreviewActionAudio += OnActionAudio;
        EditorApplication.playModeStateChanged += s => { if(s == PlayModeStateChange.ExitingEditMode) StopPreview(); };
        EditorSceneManager.sceneClosing += (scene, removing) => StopPreview();
    }

    [MenuItem("Rehear/Audience/Preview Independent Reactions")]
    static void Open() => OpenPreview(false);

    static void OpenPreview(bool catalogReview)
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode before previewing.");
        if(!catalogReview && !File.Exists(TracePath)) throw new FileNotFoundException("Generate the trace with Server/Integration/generate_audience_preview.py first.");
        StopPreview();
        var scene = EditorSceneManager.GetActiveScene();
        if(scene.path != "Assets/01_Scene/Scene_02_Presentation.unity")
        {
            if(scene.isDirty) throw new InvalidOperationException("Save your current scene before opening the preview.");
            scene = EditorSceneManager.OpenScene("Assets/01_Scene/Scene_02_Presentation.unity");
        }
        // Remove the temporary five-book placement review before assigned props are spawned.
        foreach (var item in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (!item || EditorUtility.IsPersistent(item)) continue;
            bool reviewRoot = item.name == "Five Notebooks - Angle Review";
            bool reviewBook = item.name.StartsWith("Note_00", StringComparison.Ordinal) && item.name.Contains(" - ");
            if (reviewRoot || reviewBook) Object.DestroyImmediate(item);
        }
        var sessionReady = scene.GetRootGameObjects()
            .SelectMany(gameObject => gameObject.GetComponentsInChildren<PresentationSessionReady>(true))
            .FirstOrDefault();
        if(sessionReady && sessionReady.gameObject.activeSelf)
        {
            temporarilyHiddenSessionReady = sessionReady.gameObject;
            temporarilyHiddenSessionReady.SetActive(false);
        }
        trace = catalogReview ? new Trace { frames=Array.Empty<Frame>() } :
            JsonUtility.FromJson<Trace>(File.ReadAllText(TracePath));
        typeof(RehearSessionReadySetup).GetMethod("ShowAudiencePreview", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null,null);
        root = scene.GetRootGameObjects().Single(g=>g.name=="Audience Preview (Editor Only)");
        var sourceSeating=scene.GetRootGameObjects().Where(g=>g!=root)
            .SelectMany(g=>g.GetComponentsInChildren<AudienceSeating>(true)).Single();
        if(!catalogReview) root.GetComponent<AudienceSeating>().ApplyServerProfiles(trace.audiences);
        if(!SceneVisibilityManager.instance.IsHidden(sourceSeating.gameObject))
        {
            hidden.Add(sourceSeating.gameObject);
            SceneVisibilityManager.instance.Hide(sourceSeating.gameObject,true);
        }
        actors = root.GetComponentsInChildren<AudienceAgent>();
        bodies = root.GetComponentsInChildren<AudienceAnimationPlayer>();
        foreach(var actor in actors) { actor.Configure(actor.AgentId,actor.ActionRegistry); actor.SetServerMode(true); }
        foreach(var body in bodies)
        {
            body.enabled=true;
            var seat=body.GetComponent<AudienceSeatAssignment>();
            if(seat) seat.enabled=true;
            // Manual edit-mode graphs change bone transforms without the usual
            // runtime skinning update. Keep the rendered mesh in sync with them.
            foreach(var renderer in body.GetComponentsInChildren<SkinnedMeshRenderer>())
            { renderer.updateWhenOffscreen=true; renderer.forceMatrixRecalculationPerRender=true; }
            foreach(var animator in body.GetComponentsInChildren<Animator>())
            { animator.enabled=true; animator.cullingMode=AnimatorCullingMode.AlwaysAnimate; }
            typeof(AudienceAnimationPlayer).GetField("printAnimationLog",Flags).SetValue(body,false);
        }
        foreach(var canvas in scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Canvas>(true)))
            if(!SceneVisibilityManager.instance.IsHidden(canvas.gameObject))
            { hidden.Add(canvas.gameObject); SceneVisibilityManager.instance.Hide(canvas.gameObject,true); }
        var bindings=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<PresentationAudienceBindings>(true)).FirstOrDefault();
        gazes=bodies.Select(b=>{
            var gaze=b.GetComponent<AudienceGazeController>();
            return gaze || !bindings ? gaze : AudienceGazeController.AttachUnconfiguredActor(b.gameObject,
                bindings.presenterTarget,bindings.slideTarget);
        }).ToArray();
        foreach(var gaze in gazes) if(gaze && bindings)
            gaze.ConfigureTargets(bindings.presenterTarget,bindings.slideTarget);
        Restart();
        if(!focusedReview) {
            window = GetWindow<RehearAudienceMotionPreview>(true,"청중 움직임 미리보기",false);
            window.minSize = new Vector2(360,270);
            window.Show();
        }
        // Reopening after a script reload must preserve the user's Scene view
        // framing, focus and panel layout.
        File.WriteAllText("Temp/RehearAudienceMotion.txt", catalogReview
            ? $"RUNNING: catalog review with {actors.Length} seated actors. No recording/network.\n"
            : $"RUNNING: {actors.Length} actors; {trace.frames.Length} evaluations; {trace.duration}s loop. Synthetic evidence, production scheduler and body mixer. No recording/network.\n");
    }

    static void Restart()
    {
        if(!root) return;
        reviewMode=false;typingDemo=false; conversationDemo=false;conversationStarted=false;playerHeadDemo=false; typingAt.Clear();
        elapsed=0; cursor=0; paused=false; latest.Clear(); lastTime=EditorApplication.timeSinceStartup;
        foreach(var gaze in gazes) if(gaze) gaze.ResetManualGaze();
        foreach(var body in bodies)
        {
            if(!(bool)CreateGraph.Invoke(body,null)) throw new Exception("Animation graph unavailable: "+body.name);
            var graph=(PlayableGraph)GraphField.GetValue(body);
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            graph.Evaluate(0);
        }
    }

    static void StartTypingPreview()
    {
        if(!root) StartReview();
        if(reviewMode)
        {
            SelectReview(Array.FindIndex(reviewEntries,e=>e.variationId=="ACT_01.laptoptyping"));
            reviewAuto=false;
            return;
        }
        Restart(); typingDemo=true; cursor=trace.frames.Length;
        int index=0;
        foreach(var body in bodies) {
            var seat=body.GetComponent<AudienceSeatAssignment>();
            if(seat && seat.Seat && seat.Seat.HasLaptop) typingAt[body]=.5f+index++*3f;
        }
    }

    static void StartConversationPreview()
    {
        if(!root)StartReview();
        if(reviewMode){SelectConversationReview();return;}
        Restart();conversationDemo=true;cursor=trace.frames.Length;
    }

    static void StartPlayerHeadPreview()
    {
        if(!root) Open();
        Restart();
        playerHeadDemo=true;
        cursor=trace.frames.Length;
        if(virtualPlayerHead) Object.DestroyImmediate(virtualPlayerHead);
        if(virtualPlayerHeadMaterial) Object.DestroyImmediate(virtualPlayerHeadMaterial);
        var scene=EditorSceneManager.GetActiveScene();
        var bindings=scene.GetRootGameObjects()
            .SelectMany(gameObject=>gameObject.GetComponentsInChildren<PresentationAudienceBindings>(true))
            .FirstOrDefault();
        if(!bindings || !bindings.presenterTarget) throw new InvalidOperationException("Presenter target is unavailable.");
        virtualPlayerHead=GameObject.CreatePrimitive(PrimitiveType.Sphere);
        virtualPlayerHead.name="Virtual Player Head (Editor Only)";
        virtualPlayerHead.tag="EditorOnly";
        virtualPlayerHead.hideFlags=HideFlags.DontSave;
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(virtualPlayerHead,scene);
        virtualPlayerHeadCenter=bindings.presenterTarget.position+
            bindings.presenterTarget.forward*1.15f-bindings.presenterTarget.right*.85f;
        virtualPlayerHeadMoveAxis=bindings.presenterTarget.right;
        virtualPlayerHead.transform.position=virtualPlayerHeadCenter;
        virtualPlayerHead.transform.localScale=Vector3.one*.22f;
        var collider=virtualPlayerHead.GetComponent<Collider>();
        if(collider) Object.DestroyImmediate(collider);
        virtualPlayerHeadMaterial=new Material(Shader.Find("Universal Render Pipeline/Lit")) { hideFlags=HideFlags.DontSave };
        virtualPlayerHeadMaterial.color=new Color(.08f,.85f,1f,1f);
        virtualPlayerHead.GetComponent<Renderer>().sharedMaterial=virtualPlayerHeadMaterial;
        foreach(var gaze in gazes) if(gaze)
        {
            gaze.ConfigureTargets(virtualPlayerHead.transform,bindings.slideTarget);
            gaze.ApplyAudienceState(1f,1f);
            gaze.SetWaitingForPresentation(true);
        }
        SceneView.RepaintAll();
        File.WriteAllText("Temp/RehearAudienceMotion.txt","RUNNING: virtual player head gaze demo; 6 actors target the cyan head. Editor-only, not saved.\n");
    }

    [MenuItem("Rehear/Audience/Stop Reaction Preview")]
    static void StopPreview()
    {
        previewActionAudio.Clear();
        UpdatePreviewActionAudio();
        if(root) {
            if(Selection.activeTransform && Selection.activeTransform.IsChildOf(root.transform)) Selection.activeObject=null;
            Object.DestroyImmediate(root);
        }
        root=null; actors=null; bodies=null;reviewMode=false;focusedReview=false;
        playerHeadDemo=false;
        if(virtualPlayerHead) Object.DestroyImmediate(virtualPlayerHead);
        virtualPlayerHead=null;
        if(virtualPlayerHeadMaterial) Object.DestroyImmediate(virtualPlayerHeadMaterial);
        virtualPlayerHeadMaterial=null;
        if(temporarilyHiddenSessionReady) temporarilyHiddenSessionReady.SetActive(true);
        temporarilyHiddenSessionReady=null;
        foreach(var item in focusedSuspended)if(item)item.SetActive(true);
        focusedSuspended.Clear();
        foreach(var item in hidden) if(item) SceneVisibilityManager.instance.Show(item,true);
        hidden.Clear(); latest.Clear();
        SceneView.RepaintAll();
    }

    [MenuItem("Rehear/Diagnostics/Release Unused Editor Memory")]
    static void ReleaseUnusedEditorMemory()
    {
        StopPreview();
        // Keep the scene, undo history and assets referenced by managed objects.
        // Console messages also remain in Editor.log on disk.
        typeof(EditorApplication).Assembly.GetType("UnityEditor.LogEntries")?
            .GetMethod("Clear", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
        EditorUtility.UnloadUnusedAssetsImmediate(true);
        GC.Collect();
        File.WriteAllText("Temp/RehearMemoryCleanup.txt", $"Completed {DateTime.Now:O}; managed heap={GC.GetTotalMemory(false) / 1048576} MB");
    }

    static void OnActionAudio(AudienceAnimationPlayer owner, string clipPath, AudioClip clip)
    {
        if (checkingReview || !root) return;
        if (clip) previewActionAudio[(owner,clipPath)] = clip;
        else previewActionAudio.Remove((owner,clipPath));
    }

    static void UpdatePreviewActionAudio()
    {
        var clip = root && !paused ? previewActionAudio.Values.FirstOrDefault() : null;
        if (clip == playingActionAudio) return;
        var audioUtil = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        if (playingActionAudio)
            audioUtil?.GetMethod("StopAllPreviewClips",flags)?.Invoke(null,null);
        if (clip)
            audioUtil?.GetMethod("PlayPreviewClip",flags,null,new[]{typeof(AudioClip),typeof(int),typeof(bool)},null)
                ?.Invoke(null,new object[]{clip,0,true});
        playingActionAudio = clip;
    }

    static void Tick()
    {
        if(EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        if(File.Exists(Request))
        {
            try {
                var command=File.ReadAllText(Request).Trim(); File.Delete(Request);
                if(command=="stop") StopPreview();
                else if(command=="cleanup") ReleaseUnusedEditorMemory();
                else if(command=="typing") StartTypingPreview();
                else if(command=="conversation") StartConversationPreview();
                else if(command=="player-head") StartPlayerHeadPreview();
                else if(command=="review") StartReview();
                else if(command=="note-taking") PreviewNoteTaking();
                else if(command=="props-audit") { CheckEm05(); CheckNoteTaking(); }
                else if(command=="notes-audit") CheckNoteTaking();
                else if(command=="right-side-notes-audit") CheckNoteTaking(true);
                else if(command=="desk-props-audit" && !EditorApplication.isPlayingOrWillChangePlaymode) CheckDeskPropVariants();
                else if(command=="ct04-import") RehearClarityRecoveryClips.Import();
                else if(command=="ct04-audit") CheckClarityRecovery();
                else if(command=="notebooks") PreviewNotebookPlacement();
                else if(command=="study-room") ApplyStudyRoomLayout();
                else if(command=="review-props") StartFocusedPropsReview();
                else if(command=="photo-capture") CaptureFocusedPhoto();
                else if(command=="photo-turn-trace") TraceFocusedPhotoTurn();
                else if(command=="photo-freeze") FreezeFocusedPhoto();
                else if(command=="review-check") CheckReview();
                else if(command=="drowsy" || command=="device") {
                    StartReview();
                    var id=command=="drowsy"?"ACT_04.drowsynod":"ACT_03.devicechecking";
                    SelectReview(Array.FindIndex(reviewEntries,e=>e.variationId==id));
                    reviewAuto=false;
                }
                else if(command=="review-seatadjust") {
                    StartReview();
                    SelectReview(System.Array.FindIndex(reviewEntries,e=>e.variationId=="ACT_05.seatadjust"));
                    reviewAuto=false;
                    for(int frame=0;frame<150;frame++){elapsed+=.02f;EvaluatePreview(.02f);}
                    paused=true;
                }
                else if(command=="restart") Restart();
                else if(command=="resume") { paused=false;lastTime=EditorApplication.timeSinceStartup; }
                else if(command.StartsWith("typing-seek:")) {
                    StartTypingPreview();
                    float destination=Mathf.Clamp(float.Parse(command.Substring(12),System.Globalization.CultureInfo.InvariantCulture),0,19f);
                    while(elapsed<destination) {float step=Mathf.Min(.02f,destination-elapsed);elapsed+=step;EvaluatePreview(step);}
                    paused=true;SceneView.RepaintAll();if(window)window.Repaint();
                }
                else if(command.StartsWith("seek:")) {
                    if(!root) Open();
                    Restart(); float destination=Mathf.Clamp(float.Parse(command.Substring(5),System.Globalization.CultureInfo.InvariantCulture),0,trace.duration);
                    while(elapsed<destination) {float step=Mathf.Min(.02f,destination-elapsed);elapsed+=step;EvaluatePreview(step);}
                    paused=true;SceneView.RepaintAll();if(window)window.Repaint();
                } else Open();
            }
            catch(IOException) { return; } // Request writer may still hold the file.
            catch(Exception e) { StopPreview(); File.WriteAllText("Temp/RehearAudienceMotion.txt",e.ToString()); Debug.LogException(e); }
        }
        if(!root || EditorApplication.isPlayingOrWillChangePlaymode) return;
        double now=EditorApplication.timeSinceStartup;
        float dt=Mathf.Min(.25f,(float)(now-lastTime)); lastTime=now;
        UpdatePreviewActionAudio();
        if(paused) return;
        try
        {
            elapsed+=dt;
            if(playerHeadDemo && virtualPlayerHead)
                virtualPlayerHead.transform.position=virtualPlayerHeadCenter+
                    virtualPlayerHeadMoveAxis*Mathf.Sin(elapsed*.8f)*.55f;
            EvaluatePreview(dt);
            if(!reviewMode && elapsed>=LoopDuration) {if(conversationDemo)StartConversationPreview();else if(typingDemo)StartTypingPreview();else Restart();}
            if(now-diagnosticAt>=1)
            {
                File.WriteAllText("Temp/RehearAudienceMotion-live.txt",$"elapsed={elapsed:F2} dt={dt:F3} paused={paused} skinMatrices=refreshed gaze=active audio={(playingActionAudio ? playingActionAudio.name : "silent")} sources={previewActionAudio.Count}");
                diagnosticAt=now;
            }
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll(); if(window) window.Repaint();
        }
        catch(Exception e) { StopPreview(); File.WriteAllText("Temp/RehearAudienceMotion.txt",e.ToString()); Debug.LogException(e); }
    }

    static void EvaluatePreview(float dt)
    {
            if(reviewMode)AdvanceReview();
            if(conversationDemo && !conversationStarted && elapsed>=1f) {
                conversationStarted=true;
                var rear=bodies.Where(b=>b.GetComponent<AudienceSeatAssignment>().Seat.row=="rear").ToArray();
                if(rear.Length!=2 || !rear[0].PlayServerVariation("ACT_08.side_conversation",8f,1f))throw new Exception("Rear conversation pair unavailable.");
                foreach(var body in rear) {
                    body.GetComponent<AudienceSeatAssignment>().TryGetConversationVariation(out var variation);
                    latest[body.GetComponent<AudienceAgent>().AgentId]=variation.EndsWith("_r")?"오른쪽 상대와 대화":"왼쪽 상대와 대화";
                }
            }
            if(typingDemo) foreach(var body in typingAt.Keys.ToArray())
                if(elapsed>=typingAt[body]) {
                    bool accepted=body.PlayServerVariation("ACT_01.laptop_typing",7f,1f);
                    latest[body.GetComponent<AudienceAgent>().AgentId]=accepted?"노트북으로 돌아서 타이핑":"타이핑 거절됨";
                    typingAt[body]=float.PositiveInfinity;
                }
            while(cursor<trace.frames.Length && trace.frames[cursor].time<=elapsed)
            {
                var frame=trace.frames[cursor++];
                foreach(var update in frame.response.audiences ?? Array.Empty<AudienceUpdateDto>()) {
                    if(update.state!=null) actors.Single(a=>a.AgentId==update.agent_id).ApplyAudienceState(update.state.E,update.state.C,update.state.V);
                }
                foreach(var command in frame.response.commands)
                {
                    var actor=actors.Single(a=>a.AgentId==command.agent_id);
                    if(command.layer=="GazeHead") {
                        var gaze=actor.GetComponent<AudienceGazeController>();
                        if(gaze)gaze.ApplyServerGaze(command.action_id,command.duration,elapsed);
                    }
                    if(command.layer!="Body") continue;
                    var body=actor.GetComponent<AudienceAnimationPlayer>();
                    bool accepted=body.PlayServerVariation(command.selected_variation_id,command.duration,command.intensity);
                    latest[actor.AgentId]=$"{frame.time:0.0}s · {command.selected_variation_id}"+(accepted?"":" (거절됨)");
                    File.AppendAllText("Temp/RehearAudienceMotion-events.txt",$"{frame.time:F2} {actor.name} {command.selected_variation_id} accepted={accepted}\n");
                }
            }
            foreach(var body in bodies)
            {
                Advance.Invoke(body,new object[]{dt});
                ((PlayableGraph)GraphField.GetValue(body)).Evaluate(dt);
                body.ApplyPropPoses();
            }
            foreach(var gaze in gazes) if(gaze) gaze.ApplyGaze(dt,elapsed);
    }

    void OnGUI()
    {
        if(reviewMode) {DrawReview();return;}
        EditorGUILayout.LabelField(playerHeadDemo?"가상 플레이어 머리 응시":conversationDemo?"맨 뒤 두 사람 · 옆 대화 → 듣는 자세 복귀":typingDemo?"타이핑 · 방향 전환 → 입력 → 복귀":"청중별 반응 · 2분 반복",EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("예시 평가 데이터로 실제 서버 선택 로직과 청중 동작을 재생합니다. 실제 발표·음성 연결 테스트는 아닙니다.",MessageType.Info);
        EditorGUILayout.LabelField($"{elapsed:0.0} / {(conversationDemo?14:typingDemo?20:120)}초");
        GUILayout.BeginHorizontal();
        if(GUILayout.Button(paused?"계속 보기":"일시정지")) paused=!paused;
        if(GUILayout.Button("처음부터")) Restart();
        if(GUILayout.Button("미리보기 종료")) StopPreview();
        GUILayout.EndHorizontal();
        if(GUILayout.Button(typingDemo?"전체 반응 보기":"타이핑 보기")) {if(typingDemo)Restart();else StartTypingPreview();}
        if(GUILayout.Button(conversationDemo?"전체 반응 보기":"맨 뒤 두 사람 대화 보기")) {if(conversationDemo)Restart();else StartConversationPreview();}
        if(GUILayout.Button("모든 애니메이션 순서대로 점검"))StartReview();
        if(actors!=null) foreach(var actor in actors.OrderBy(a=>a.AgentId))
            EditorGUILayout.LabelField(actor.name,latest.TryGetValue(actor.AgentId,out var label)?label:"기본 자세");
    }
    void OnDisable() { StopPreview(); }
}
