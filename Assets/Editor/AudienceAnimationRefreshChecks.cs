#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

[InitializeOnLoad]
internal static class AudienceAnimationRefreshChecks
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static AudienceAnimationRefreshChecks() => EditorApplication.update += Tick;

    private static void Tick()
    {
        const string request = "Temp/RehearAnimationRefreshChecks.request";
        if (EditorApplication.isCompiling || EditorApplication.isUpdating || !File.Exists(request)) return;
        bool reimport = File.ReadAllText(request).StartsWith("reimport", StringComparison.Ordinal);
        File.Delete(request);
        Run();
        if (reimport)
            AssetDatabase.ImportAsset("Assets/06_Animation/Clips/Male/CT_01_comprehension_nod_M.fbx",
                ImportAssetOptions.ForceUpdate);
    }

    private static object Get(object value, string name) => value.GetType().GetField(name, Fields).GetValue(value);
    private static void Set(object value, string name, object field) => value.GetType().GetField(name, Fields).SetValue(value, field);
    private static object Call(object value, string name, params object[] args) =>
        value.GetType().GetMethod(name, Fields).Invoke(value, args);
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

    [MenuItem("Rehear/AI/Check Animation Live Refresh")]
    public static void Run()
    {
        var report = new List<string>();
        GameObject actor = null;
        AudienceAnimationCatalog catalog = null;
        AnimationClip oldClip = null, newClip = null;
        try
        {
            Require(AudienceAnimationAutoRefresh.IsSource("Assets/06_Animation/Clips/Male/AL_01_agreement_nod_M.fbx"), "Source ignored");
            Require(!AudienceAnimationAutoRefresh.IsSource("Assets/06_Animation/Clips/Recovery/CT_04_clarity_recovery_01_M.anim"), "Generated clip causes import loop");
            Require(!AudienceAnimationAutoRefresh.IsSource("Assets/06_Animation/Clips/Male/_backup_before_edit/AL_01_agreement_nod_M.fbx"), "Backup treated as live source");
            report.Add("PASS source filtering, derived-asset loop exclusion, backup exclusion");

            oldClip = new AnimationClip { name = "Before refresh" };
            newClip = new AnimationClip { name = "After refresh" };
            oldClip.SetCurve("root", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0, 0, 2, .1f));
            newClip.SetCurve("root", typeof(Transform), "localPosition.x", AnimationCurve.Linear(0, 0, 3, .2f));
            catalog = ScriptableObject.CreateInstance<AudienceAnimationCatalog>();
            const string action = "CT_01.comprehension_nod";
            catalog.EditorSetEntries(new List<AudienceAnimationCatalog.Entry>
            {
                new() { variationId = "BL_03.quiet_stable_posture", maleClip = oldClip },
                new() { variationId = action, maleClip = oldClip, oneShot = true }
            });
            actor = new GameObject("Animation refresh isolated check") { hideFlags = HideFlags.HideAndDontSave };
            actor.SetActive(false);
            var bone = new GameObject("root"); bone.transform.SetParent(actor.transform, false);
            actor.AddComponent<Animator>();
            var player = actor.AddComponent<AudienceAnimationPlayer>();
            Set(player, "catalog", catalog);
            Set(player, "randomizeIdleStartTime", false);
            Set(player, "printAnimationLog", false);
            actor.SetActive(true);
            Require((bool)Call(player, "CreateAnimationGraph"), "Could not create test playable graph");
            Call(player, "PlayClip", action, oldClip, 2f, .7f, null, null);
            var voice = Get(player, "target");
            var before = (AnimationClipPlayable)Get(voice, "playable");
            var mixer = (AnimationMixerPlayable)Get(player, "mixer");
            int port = (int)Get(voice, "port");
            before.SetTime(.75d);
            before.SetSpeed(.8d);
            mixer.SetInputWeight(port, .42f);
            Set(voice, "reactionAudioConsidered", true);
            catalog.EditorSetEntries(new List<AudienceAnimationCatalog.Entry>
            {
                new() { variationId = "BL_03.quiet_stable_posture", maleClip = newClip },
                new() { variationId = action, maleClip = newClip, oneShot = true, maleComprehensionCueTime = .9f }
            });
            player.EditorReloadCatalog(catalog);
            var after = (AnimationClipPlayable)Get(voice, "playable");
            Require(!before.IsValid(), "Old playable retained");
            Require(after.GetAnimationClip() == newClip, "Active voice did not switch clips");
            Require(Math.Abs(after.GetTime() - .75d) < .0001d && Math.Abs(after.GetSpeed() - .8d) < .0001d, "Playback time/speed reset");
            Require(Mathf.Abs(mixer.GetInputWeight(port) - .42f) < .0001f, "Blend weight reset");
            Require((bool)Get(voice, "reactionAudioConsidered"), "Audio may replay after refresh");
            Require(Mathf.Abs((float)Get(player, "remaining") - 2.25f) < .0001f, "One-shot deadline not updated");
            Require(((AnimationClipPlayable)mixer.GetInput(0)).GetAnimationClip() == newClip, "Idle input still stale");
            Require(catalog.TryGetClip(action, AudienceGender.Male, out var resolved) && resolved == newClip, "Runtime lookup still stale");
            report.Add("PASS live clip + idle replacement, old playable disposal, elapsed time/speed/blend preservation, audio not retriggered, new one-shot duration, runtime lookup");
        }
        catch (Exception exception)
        {
            report.Add("FAIL " + exception);
            Debug.LogException(exception);
        }
        finally
        {
            if (actor) UnityEngine.Object.DestroyImmediate(actor);
            if (catalog) UnityEngine.Object.DestroyImmediate(catalog);
            if (oldClip) UnityEngine.Object.DestroyImmediate(oldClip);
            if (newClip) UnityEngine.Object.DestroyImmediate(newClip);
            Directory.CreateDirectory("Temp");
            File.WriteAllLines("Temp/RehearAnimationRefreshChecks.txt", report);
        }
    }
}
#endif
