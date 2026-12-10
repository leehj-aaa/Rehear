using System;
using System.Collections;
using System.Collections.Generic;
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

[InitializeOnLoad]
internal static class RehearDisengagementChecks
{
    private const string Request = "Temp/RehearDisengagementChecks.request";
    private const string Report = "Temp/RehearDisengagementChecks.txt";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    static RehearDisengagementChecks() => EditorApplication.update += Poll;

    private static void Poll()
    {
        if (!File.Exists(Request) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
            EditorApplication.isPlayingOrWillChangePlaymode) return;
        File.Delete(Request);
        try { CheckPlayback(); }
        catch (Exception error) { File.WriteAllText(Report, "FAIL " + error); }
    }

    private static void CheckPlayback()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var graphs = new List<PlayableGraph>();
        using var study = new StudyRecorder("000", new StudyEvent { task_duration_sec = 180 }, null);
        try
        {
            double now = 0;
            var clock = new PresentationClock(() => now);
            clock.Start();
            study.StartRound(1, "A", "disengagement playback check");
            var host = new GameObject("Disengagement playback check");
            SceneManager.MoveGameObjectToScene(host, scene);
            var coordinator = host.AddComponent<AudienceReactionCoordinator>();
            coordinator.SetClock(clock);
            coordinator.SetStudyRecorder(study);
            var bodyType = typeof(AudienceAnimationPlayer);
            var coordinatorType = typeof(AudienceReactionCoordinator);
            var play = coordinatorType.GetMethod("ExecuteGroupAtAbsoluteTime", Private);
            var versions = (Dictionary<string, int>)coordinatorType.GetField("latestAgentVersion", Private).GetValue(coordinator);
            var agents = new List<AudienceAgent>();
            foreach (string model in new[] { "M_01", "M_03", "M_05", "W_01" })
            {
                string path = Directory.GetFiles("Assets/03_Prefabs/Audience/Presentation", $"Aud_{model}_*.prefab").Single();
                var actor = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path.Replace('\\', '/')), scene);
                var body = actor.GetComponent<AudienceAnimationPlayer>();
                body.enabled = true;
                var adapter = actor.GetComponent<LegacyAudienceEvcPlayer>() ?? actor.AddComponent<LegacyAudienceEvcPlayer>();
                var agent = actor.GetComponent<AudienceAgent>() ?? actor.AddComponent<AudienceAgent>();
                adapter.Configure(body);
                agent.Configure(model, null);
                agents.Add(agent);
                versions[model] = 1;
                body.ConfigureStudy(study, clock, model);
                if (!(bool)bodyType.GetMethod("CreateAnimationGraph", Private).Invoke(body, null))
                    throw new InvalidOperationException("Could not create the animation graph for " + model);
                graphs.Add((PlayableGraph)bodyType.GetField("playableGraph", Private).GetValue(body));
            }
            coordinator.ConfigureAgents(agents.ToArray());

            void Play(string request, string actor, string clip, float duration, bool sustainedQuiet = false,
                Func<bool> isCurrent = null, bool immediateSpeechPoint = false)
            {
                var command = new UnityCommandDto { agent_id = actor, start_time = 0f, layer = "Body",
                    action_id = "body." + clip.Split('.')[1], selected_variation_id = clip, selected_behavior_id = clip.Split('.')[0],
                    blend_mode = "override", priority = 50, duration = duration, intensity = .85f, sustainedQuiet = sustainedQuiet };
                var dispatch = (IEnumerator)play.Invoke(coordinator, new object[] { request, new List<UnityCommandDto> { command },
                    1, now, true, false, false, immediateSpeechPoint, false, false, isCurrent, false });
                if (dispatch.MoveNext()) throw new InvalidOperationException("Unexpected queue delay for " + request);
            }

            now = 41; Play("review-1", "W_01", "EM_09.still_scrutiny", 5f);
            now = 43; Play("protected-actor", "W_01", "DX_03.hair_touch", 5.8f);
            now = 44; Play("hair", "M_05", "DX_03.hair_touch", 5.8f);
            now = 138; Play("review-2", "W_01", "EM_09.folded_arms_review", 5f);
            now = 141; Play("watch", "M_03", "DX_01.watch_check", 5.6f);
            now = 149; Play("review-3", "W_01", "EM_09.finger_to_lips", 5f);
            now = 151; Play("glance", "M_01", "DX_06.look_around", 7.2f);
            now = 163;
            coordinatorType.GetMethod("ProtectListenerBackgroundGesture", Private).Invoke(coordinator, new object[] { "W_01", 167.0 });
            Play("slow-delivery", "W_01", "ACT_05.seatadjust", 3f, immediateSpeechPoint: true);
            now = 169; Play("pause", "M_05", "EM_07.closed_posture_negative", 5f, sustainedQuiet: true);
            now = 171; Play("resumed", "M_03", "EM_07.closed_posture_negative", 5f, sustainedQuiet: true, isCurrent: () => false);

            study.Dispose();
            var pathToLog = Path.Combine(study.Folder, "events.jsonl");
            var events = File.ReadLines(pathToLog).Select(JsonUtility.FromJson<StudyEvent>).ToArray();
            var started = events.Where(entry => entry.event_type == "motion_onset").Select(entry => entry.request_id).ToHashSet();
            if (!new[] { "review-1", "review-2", "review-3", "hair", "watch", "glance", "slow-delivery", "pause" }.All(started.Contains) ||
                started.Contains("protected-actor") || started.Contains("resumed") ||
                !events.Any(entry => entry.request_id == "protected-actor" && entry.technical_error_code == "evaluation_motion_protected"))
                throw new InvalidOperationException("Unexpected motions. See " + pathToLog);
            File.WriteAllText(Report, "PASS: three disengagement clips started on three different actors while another actor reviewed. Same-actor protection held. A slow-delivery reaction did not block itself. The sustained-pause posture started, and a pending pause reaction was discarded after speech resumed.\n" + pathToLog);
        }
        finally
        {
            foreach (var graph in graphs) if (graph.IsValid()) graph.Destroy();
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }
}
