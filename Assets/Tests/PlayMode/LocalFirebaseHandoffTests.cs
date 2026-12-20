using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Rehear.Evc.Audience;
using Rehear.Evc.Data;
using Rehear.Evc.Contracts;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Rehear.Evc.Tests
{
    public sealed class LocalFirebaseHandoffTests
    {
        [Serializable]
        private sealed class Case
        {
            public int count;
            public int questions;
            public string pin;
            public int pages;
        }

        [Serializable]
        private sealed class Cases { public Case[] items; }

        private static Type ProductType(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(name)).First(type => type != null);

        private static IEnumerator WaitFor(Func<bool> condition, string description, float timeout = 30f)
        {
            var deadline = Time.realtimeSinceStartup + timeout;
            while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(condition(), Is.True, description);
        }

        private static IEnumerator Play(AudienceAgent actor, string layer, string actionId, string variation, string group)
        {
            var command = new UnityCommandDto { agent_id = actor.AgentId, layer = layer, action_id = actionId,
                selected_behavior_id = variation.Split('.')[0], selected_variation_id = variation,
                sync_group = group, duration = 4f, intensity = .7f, blend_mode = "override" };
            var reason = "";
            for (var attempt = 0; attempt < 15; ++attempt)
            {
                if (actor.TryExecute(command, out reason))
                {
                    Debug.Log($"WU_LOCAL_ACTION {actor.AgentId} {actionId} accepted=true");
                    yield break;
                }
                if (!(reason.Contains("cooldown") || reason.Contains("playing") || reason.Contains("pending") || reason.Contains("returning"))) break;
                yield return new WaitForSecondsRealtime(.3f);
            }
            Assert.Fail($"{actor.AgentId}: {actionId}: {reason}");
        }

        private static void CaptureRoom(AudienceAgent[] agents, string name)
        {
            var folder = Environment.GetEnvironmentVariable("REHEAR_FIREBASE_SCREENSHOTS");
            if (string.IsNullOrEmpty(folder)) return;
            var center = agents.Aggregate(Vector3.zero, (sum, agent) => sum + agent.transform.position) / agents.Length + Vector3.up * 1.15f;
            var forward = agents.Aggregate(Vector3.zero, (sum, agent) => sum + agent.transform.forward);
            forward.y = 0f;
            if (forward.sqrMagnitude < .01f) forward = Vector3.forward;
            var camera = new GameObject("Local Firebase evidence camera").AddComponent<Camera>();
            camera.enabled = false;
            var position = center + forward.normalized * 2.1f + Vector3.up * .25f;
            camera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(center - position));
            camera.fieldOfView = 65;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            var target = RenderTexture.GetTemporary(1920, 1080, 24);
            var previous = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                var image = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
                image.Apply();
                File.WriteAllBytes(Path.Combine(folder, name), image.EncodeToPNG());
                UnityEngine.Object.Destroy(image);
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.Destroy(camera.gameObject);
            }
        }

        [UnityTest]
        [Timeout(600000)]
        public IEnumerator WebPreparedPinsLoadRealFirebaseSlidesAndSelectedAudience()
        {
            var fixture = Environment.GetEnvironmentVariable("REHEAR_FIREBASE_HANDOFF_RESULTS");
            if (string.IsNullOrWhiteSpace(fixture) || Environment.GetEnvironmentVariable("REHEAR_FIREBASE_EMULATOR") != "1")
                Assert.Ignore("Requires the local demo Firebase Emulator and browser-prepared PINs.");
            var cases = JsonUtility.FromJson<Cases>("{\"items\":" + File.ReadAllText(fixture) + "}").items;
            Assert.That(cases.Length, Is.EqualTo(7));
            if (Environment.GetEnvironmentVariable("REHEAR_FIREBASE_REPRESENTATIVE_ONLY") == "1") cases = new[] { cases.Last() };
            var runtime = ProductType("RuntimeSessionData");
            var pinType = ProductType("PinInputManager");
            var slideType = ProductType("PresentationManager");
            var clear = runtime.GetMethod("Clear");
            try
            {
                yield return SceneManager.LoadSceneAsync("Scene_01_Intro", LoadSceneMode.Single);
                var input = UnityEngine.Object.FindFirstObjectByType(pinType);
                Assert.That(input, Is.Not.Null);
                var ready = pinType.GetField("firebaseReady", BindingFlags.Instance | BindingFlags.NonPublic);
                yield return WaitFor(() => (bool)ready.GetValue(input), "Firebase initialization");
                var showPin = pinType.GetMethod("ShowPinInputPanel", BindingFlags.Instance | BindingFlags.NonPublic);
                var loader = new RemoteSlideLoader();
                foreach (var item in cases)
                {
                    clear.Invoke(null, null);
                    showPin.Invoke(input, null);
                    for (var index = 0; index < 4; index++) pinType.GetMethod("ResetInput").Invoke(input, null);
                    foreach (var digit in item.pin) pinType.GetMethod("AddNumber").Invoke(input, new object[] { digit.ToString() });
                    Assert.That(pinType.GetMethod("GetFullPin").Invoke(input, null), Is.EqualTo(item.pin));
                    pinType.GetMethod("OnSubmitButtonClicked").Invoke(input, null);
                    yield return WaitFor(() => (string)runtime.GetProperty("Pin").GetValue(null) == item.pin, "PIN load");
                    Assert.That(runtime.GetProperty("AudienceScale").GetValue(null), Is.EqualTo(item.count));
                    Assert.That(runtime.GetProperty("QaCount").GetValue(null), Is.EqualTo(item.questions));
                    var urls = (string[])runtime.GetProperty("SlideImageUrls").GetValue(null);
                    Assert.That(urls.Length, Is.EqualTo(item.pages));
                    foreach (var url in urls)
                    {
                        var download = loader.LoadAsync(url, 20, CancellationToken.None);
                        yield return WaitFor(() => download.IsCompleted, "Firebase slide download", 45f);
                        Assert.That(download.IsFaulted, Is.False, download.Exception?.ToString());
                        Assert.That(download.Result.width, Is.GreaterThan(0));
                    }
                    Debug.Log($"WU_FIREBASE_PIN count={item.count} questions={item.questions} pages={item.pages} allImages=true");
                }
                // The last PIN has 10 listeners; the capacity regression exercises every population.
                var final = cases.Last();
                yield return SceneManager.LoadSceneAsync("Scene_02_Presentation", LoadSceneMode.Single);
                    var manager = UnityEngine.Object.FindFirstObjectByType(slideType);
                    Assert.That(manager, Is.Not.Null);
                    var slidesReady = slideType.GetProperty("RuntimeSlidesReady");
                    yield return WaitFor(() => (bool)slidesReady.GetValue(manager), "Firebase slide image downloads", 45f);
                    var slides = (Texture2D[])slideType.GetField("slides").GetValue(manager);
                    Assert.That(slides.Length, Is.EqualTo(final.pages));
                    Assert.That(slides.All(texture => texture && texture.width > 0 && texture.height > 0), Is.True);
                    var currentIndex = slideType.GetProperty("CurrentSlideIndex");
                    Assert.That(currentIndex.GetValue(manager), Is.EqualTo(0));
                    for (var index = 1; index < final.pages; index++)
                    {
                        Assert.That(slideType.GetMethod("TryNextSlide").Invoke(manager, null), Is.True);
                        Assert.That(currentIndex.GetValue(manager), Is.EqualTo(index));
                        yield return null;
                    }
                    Assert.That(slideType.GetMethod("TryNextSlide").Invoke(manager, null), Is.False);
                    Assert.That(slideType.GetMethod("TryPrevSlide").Invoke(manager, null), Is.True);
                    Assert.That(currentIndex.GetValue(manager), Is.EqualTo(final.pages - 2));
                    var agents = UnityEngine.Object.FindObjectsByType<AudienceAgent>(FindObjectsSortMode.None)
                        .Where(agent => agent.isActiveAndEnabled).ToArray();
                    Assert.That(agents.Length, Is.EqualTo(final.count));
                    Assert.That(agents.Select(agent => agent.AgentId).Distinct().Count(), Is.EqualTo(final.count));
                    Debug.Log($"WU_FIREBASE_LOCAL count={final.count} questions={final.questions} pages={final.pages} allImages=true pageBoundaries=true uniqueAgents={agents.Length}");

                    var seating = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
                    var layout = seating.GetScenePlacements();
                    var first = layout.First(item => item.row == "rear" && !string.IsNullOrEmpty(item.conversation_partner_id));
                    var second = layout.Single(item => item.agent_id == first.conversation_partner_id);
                    Assert.That(second.conversation_partner_id, Is.EqualTo(first.agent_id));
                    string group = Guid.NewGuid().ToString("N");
                    foreach (var id in new[] { first.agent_id, second.agent_id })
                    {
                        var actor = agents.Single(agent => agent.AgentId == id);
                        actor.StopAll();
                        foreach (var layer in new[] { "Face", "Body", "GazeHead" })
                        {
                            string prefix = layer == "GazeHead" ? "gaze_head" : layer.ToLowerInvariant();
                            yield return Play(actor, layer, prefix + ".side_conversation", "ACT_08.side_conversation", group);
                        }
                    }
                    yield return new WaitForSecondsRealtime(1.2f);
                    CaptureRoom(agents.Where(agent => agent.AgentId == first.agent_id || agent.AgentId == second.agent_id).ToArray(), "unity-paired-conversation.png");
                    var laptop = layout.First(item => item.has_laptop && item.agent_id != first.agent_id && item.agent_id != second.agent_id);
                    var typing = agents.Single(agent => agent.AgentId == laptop.agent_id);
                    typing.StopAll();
                    group = Guid.NewGuid().ToString("N");
                    yield return Play(typing, "Body", "body.laptop_typing", "ACT_01.laptop_typing", group);
                    yield return Play(typing, "GazeHead", "gaze_head.laptop_typing", "ACT_01.laptop_typing", group);
                    yield return new WaitForSecondsRealtime(1.2f);
                    CaptureRoom(new[] { typing }, "unity-laptop-typing.png");

                    var profile = ProductType("AudienceVoiceProfile").GetMethod("GetTypecastSpeakerCode");
                    var female = agents.Single(agent => (string)profile.Invoke(null, new object[] { agent.name }) == "W05");
                    string audioPath = Path.Combine(Environment.GetEnvironmentVariable("REHEAR_FIREBASE_SCREENSHOTS"), "W05-question.wav");
                    using (var request = UnityEngine.Networking.UnityWebRequestMultimedia.GetAudioClip(new Uri(audioPath).AbsoluteUri, AudioType.WAV))
                    {
                        yield return request.SendWebRequest();
                        Assert.That(request.result, Is.EqualTo(UnityEngine.Networking.UnityWebRequest.Result.Success));
                        var clip = UnityEngine.Networking.DownloadHandlerAudioClip.GetContent(request);
                        var speakerType = ProductType("AudienceQuestionSpeaker");
                        var speaker = female.GetComponent(speakerType) ?? female.gameObject.AddComponent(speakerType);
                        Assert.That(speakerType.GetMethod("Play").Invoke(speaker, new object[] { clip }), Is.True);
                        yield return WaitFor(() => (bool)speakerType.GetProperty("IsSpeaking").GetValue(speaker), "W05 question playback", 3f);
                        yield return new WaitForSecondsRealtime(.55f);
                        CaptureRoom(new[] { female }, "unity-w05-question.png");
                        Debug.Log($"WU_LOCAL_VOICE actor={female.AgentId} code=W05 speech=true duration={clip.length:F2}");
                        speakerType.GetMethod("StopSpeech").Invoke(speaker, null);
                    }

                    if (Environment.GetEnvironmentVariable("REHEAR_FIREBASE_REPRESENTATIVE_ONLY") == "1")
                    {
                        var urls = (string[])runtime.GetProperty("SlideImageUrls").GetValue(null);
                        var original = urls[1];
                        urls[1] = "http://127.0.0.1:19199/v0/b/demo-rehear-local.appspot.com/o/missing-slide.jpg?alt=media";
                        yield return SceneManager.LoadSceneAsync("Scene_02_Presentation", LoadSceneMode.Single);
                        manager = UnityEngine.Object.FindFirstObjectByType(slideType);
                        var errorProperty = slideType.GetProperty("RuntimeSlidesError");
                        yield return WaitFor(() => !string.IsNullOrWhiteSpace((string)errorProperty.GetValue(manager)), "missing image rejection", 45f);
                        Assert.That(slidesReady.GetValue(manager), Is.False);
                        urls[1] = original;
                        slideType.GetMethod("RetryRuntimeSlides").Invoke(manager, null);
                        yield return WaitFor(() => (bool)slidesReady.GetValue(manager), "slide retry", 45f);
                        Assert.That(errorProperty.GetValue(manager), Is.Null);
                        Assert.That(((Texture2D[])slideType.GetField("slides").GetValue(manager)).Length, Is.EqualTo(final.pages));
                        Debug.Log("WU_LOCAL_SLIDE_RECOVERY missingImageRejected=true retryRestoredAllPages=true");
                    }
            }
            finally { clear.Invoke(null, null); }
        }
    }
}
