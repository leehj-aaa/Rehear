using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Animations;
using Object=UnityEngine.Object;

[InitializeOnLoad]
internal static class RehearConversationChecks
{
    const BindingFlags Flags=BindingFlags.Instance|BindingFlags.NonPublic;
    static RehearConversationChecks()=>EditorApplication.update+=Poll;
    static void Poll()
    {
        const string request="Temp/RehearConversationChecks.request";
        if(EditorApplication.isCompiling || EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode || !File.Exists(request))return;
        try
        {
            string check = File.ReadAllText(request).Trim();
            File.Delete(request);
            if (check == "forward-layout") CheckForwardLayout();
            else Run();
        }
        catch(Exception e){File.WriteAllText("Temp/RehearConversationChecks.txt",e.ToString());}
    }

    static void CheckForwardLayout()
    {
        var report = new StringBuilder();
        foreach (string name in new[] { "Scene_02_Presentation", "Scene_02_Presentation_Random" })
        {
            var scene = EditorSceneManager.OpenPreviewScene($"Assets/01_Scene/{name}.unity");
            var baked = new Mesh();
            try
            {
                var roots = scene.GetRootGameObjects();
                var layout = roots.SelectMany(g => g.GetComponentsInChildren<ConferenceSeatLayout>(true)).Single();
                var seating = roots.SelectMany(g => g.GetComponentsInChildren<AudienceSeating>(true)).Single();
                layout.SetSeatCount(10);
                seating.ConfigureLayout(layout.ActiveSeats, layout.AudiencePrefabPool);
                seating.Initialize(1234);
                var desk = layout.Table.GetComponent<Renderer>().bounds;
                var podium = roots.SelectMany(g => g.GetComponentsInChildren<Renderer>(true)).First(r => r.name == "Counter");
                float FloorGap(Bounds other)
                {
                    var bounds = podium.bounds;
                    float x = Mathf.Max(bounds.min.x - other.max.x, other.min.x - bounds.max.x);
                    float z = Mathf.Max(bounds.min.z - other.max.z, other.min.z - bounds.max.z);
                    return x > 0f && z > 0f ? new Vector2(x, z).magnitude : Mathf.Max(x, z);
                }
                float podiumGap = Mathf.Min(FloorGap(desk),
                    layout.Chairs.SelectMany(c => c.GetComponentsInChildren<Renderer>()).Min(r => FloorGap(r.bounds)));
                if (podiumGap < 0f || Mathf.Abs(layout.TableLength - 3.94f) > .01f)
                    throw new InvalidOperationException($"{name}: table {layout.TableLength:F2}m, podium clearance {podiumGap:F2}m.");

                var rear = seating.seats.Where(s => s.row == "rear")
                    .Select(s => s.Occupant.GetComponent<AudienceAnimationPlayer>()).ToArray();
                if (rear.Length != 2) throw new InvalidOperationException($"{name}: expected two rear listeners.");
                var graphs = rear.Select(body =>
                {
                    body.enabled = true;
                    typeof(AudienceAnimationPlayer).GetMethod("CreateAnimationGraph", Flags).Invoke(body, null);
                    var graph = (PlayableGraph)typeof(AudienceAnimationPlayer).GetField("playableGraph", Flags).GetValue(body);
                    graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    return graph;
                }).ToArray();
                var skins = rear.SelectMany(body => body.GetComponentsInChildren<SkinnedMeshRenderer>()).ToArray();
                var vertices = new System.Collections.Generic.List<Vector3>();
                float minimumGap = float.PositiveInfinity;
                void Sample()
                {
                    foreach (var skin in skins)
                    {
                        skin.BakeMesh(baked);
                        baked.GetVertices(vertices);
                        foreach (var vertex in vertices)
                        {
                            var point = skin.transform.TransformPoint(vertex);
                            if (point.z >= desk.min.z && point.z <= desk.max.z &&
                                point.y >= desk.max.y - .06f && point.y <= desk.max.y + .01f)
                                minimumGap = Mathf.Min(minimumGap, desk.min.x - point.x);
                        }
                    }
                }
                var advance = typeof(AudienceAnimationPlayer).GetMethod("Advance", Flags);
                foreach (var graph in graphs) graph.Evaluate(.01f);
                Sample();
                if (!rear[0].PlayServerVariation("ACT_08.side_conversation_l", 4f, 1f))
                    throw new InvalidOperationException($"{name}: rear-pair animation rejected.");
                for (int frame = 0; frame < 40; frame++)
                {
                    for (int i = 0; i < rear.Length; i++)
                    {
                        advance.Invoke(rear[i], new object[] { .1f });
                        graphs[i].Evaluate(.1f);
                    }
                    Sample();
                }
                if (!float.IsFinite(minimumGap) || minimumGap < 0f)
                    throw new InvalidOperationException($"{name}: rear-pair tabletop clearance {minimumGap:F3}m.");
                report.AppendLine($"PASS {name}: table={layout.TableLength:F2}m, podium gap={podiumGap:F3}m, rear-pair tabletop gap={minimumGap:F3}m in 41 sampled poses.");
            }
            finally
            {
                Object.DestroyImmediate(baked);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
        File.WriteAllText("Temp/RehearConversationChecks.txt", report.ToString());
    }
    static void Run()
    {
        var source=EditorSceneManager.GetActiveScene().GetRootGameObjects().Where(g=>g.name!="Audience Preview (Editor Only)")
            .SelectMany(g=>g.GetComponentsInChildren<AudienceSeating>(true)).Single();
        var scene=EditorSceneManager.NewPreviewScene();GameObject root=null;
        var report=new StringBuilder();
        void Require(bool value,string message){if(!value)throw new Exception(message);}
        try {
            root=Object.Instantiate(source.gameObject);
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,scene);
            var layout=root.GetComponent<AudienceSeating>();layout.Initialize(1234);
            var bodies=root.GetComponentsInChildren<AudienceAnimationPlayer>();
            var graphs=bodies.Select(b=>{
                b.enabled=true;typeof(AudienceAnimationPlayer).GetMethod("CreateAnimationGraph",Flags).Invoke(b,null);
                var graph=(PlayableGraph)typeof(AudienceAnimationPlayer).GetField("playableGraph",Flags).GetValue(b);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);return graph;
            }).ToArray();
            void Step(int frames) {for(int f=0;f<frames;f++)for(int i=0;i<bodies.Length;i++) {
                typeof(AudienceAnimationPlayer).GetMethod("Advance",Flags).Invoke(bodies[i],new object[]{.02f});
                graphs[i].Evaluate(.02f);bodies[i].ApplyPropPoses();
            }}
            double ClipTime(AudienceAnimationPlayer b) {
                var target=typeof(AudienceAnimationPlayer).GetField("target",Flags).GetValue(b);
                return ((AnimationClipPlayable)target.GetType().GetField("playable").GetValue(target)).GetTime();
            }
            var pair=layout.seats.Where(s=>s.row=="rear").Select(s=>s.Occupant.GetComponent<AudienceAnimationPlayer>()).ToArray();
            foreach(var b in bodies.Except(pair))Require(!b.PlayServerVariation("ACT_08.side_conversation_r",4,1),"Front/middle audience accepted conversation.");
            foreach(var b in pair) {
                Require(b.GetComponent<AudienceSeatAssignment>().TryGetConversationVariation(out var id),"Missing rear partner.");
                report.AppendLine(b.name+" -> "+id);
            }
            var sides=pair.Select(b=>{b.GetComponent<AudienceSeatAssignment>().TryGetConversationVariation(out var id);return id;}).ToArray();
            Require(sides.Distinct().Count()==2,"Both people received the same direction.");
            Require(pair[0].PlayServerVariation("ACT_08.side_conversation_l",4,1),"Pair rejected.");
            Step(60);
            Require(pair.All(b=>b.ConversationWeight>.99f),"One person did not join.");
            Capture(pair);
            var before=ClipTime(pair[0]);
            Require(pair[1].PlayServerVariation("ACT_08.side_conversation_r",4,1),"Second command rejected.");
            Require(Math.Abs(ClipTime(pair[0])-before)<.0001,"Duplicate pair command rewound animation.");
            Require(bodies.Except(pair).All(b=>b.ConversationWeight==0),"Unrelated audience joined.");
            pair[0].PlayServerVariation("BL_03.quiet_stable_posture",4,1);Step(45);
            Require(pair.All(b=>b.ConversationWeight<.001f),"Partner remained talking after interruption.");
            pair[1].ReserveQuestionTurn();
            Require(!pair[0].PlayServerVariation("ACT_08.side_conversation",4,1),"Conversation interrupted a Q&A turn.");
            pair[1].ReleaseQuestionTurn();
            Require(pair[0].PlayServerVariation("ACT_08.side_conversation",2,1),"Pair failed to resume.");Step(150);
            Require(pair.All(b=>b.ConversationWeight<.001f),"Pair did not finish together.");
            report.AppendLine("PASS rear-only; opposite L/R; one command starts both; duplicate does not rewind; interruption ends both; Q&A protected; automatic return.");
            File.WriteAllText("Temp/RehearConversationChecks.txt",report.ToString());
        }finally {if(root)Object.DestroyImmediate(root);EditorSceneManager.ClosePreviewScene(scene);}
    }
    static void Capture(AudienceAnimationPlayer[] pair)
    {
        foreach(var b in pair)foreach(var skin in b.GetComponentsInChildren<SkinnedMeshRenderer>()) {
            skin.updateWhenOffscreen=true;skin.forceMatrixRecalculationPerRender=true;
        }
        var heads=pair.Select(b=>b.GetComponentsInChildren<Transform>().Single(t=>t.name=="head")).ToArray();
        var center=(heads[0].position+heads[1].position)*.5f-Vector3.up*.12f;
        var forward=pair[0].GetComponent<AudienceSeatAssignment>().Seat.transform.forward;
        var go=new GameObject("Conversation inspection camera");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,pair[0].gameObject.scene);
        var camera=go.AddComponent<Camera>();camera.scene=go.scene;
        camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=Color.gray;
        camera.transform.position=center+forward*1.5f+Vector3.up*.15f;
        camera.transform.LookAt(center);camera.nearClipPlane=.01f;
        camera.orthographic=true;camera.orthographicSize=.55f;
        var light=go.AddComponent<Light>();light.type=LightType.Directional;light.intensity=2;
        var rt=new RenderTexture(1200,800,24);var old=RenderTexture.active;
        try {
            camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;
            var tex=new Texture2D(1200,800,TextureFormat.RGB24,false);
            tex.ReadPixels(new Rect(0,0,1200,800),0,0);tex.Apply();
            File.WriteAllBytes("Temp/RehearConversationPair.png",tex.EncodeToPNG());Object.DestroyImmediate(tex);
        }finally {RenderTexture.active=old;camera.targetTexture=null;rt.Release();Object.DestroyImmediate(rt);Object.DestroyImmediate(go);}
    }
}
