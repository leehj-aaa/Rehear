using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Rehear.Evc.Tests
{
    public sealed class AudienceCapacityBenchmark
    {
        private static Type ProductType(string name) => AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType(name)).First(type => type != null);

        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name).SetValue(target, value);

        [UnityTest]
        public IEnumerator ActualRoom_UsesSelectedCapacityAndMeasuresFrames()
        {
            var runtime = ProductType("RuntimeSessionData");
            var clear = runtime.GetMethod("Clear");
            var load = runtime.GetMethod("Load");
            var previousFrameRate = Application.targetFrameRate;
            var previousVsync = QualitySettings.vSyncCount;
            Application.targetFrameRate = -1;
            QualitySettings.vSyncCount = 0;
            try
            {
                foreach (var count in new[] { 4, 5, 6, 7, 8, 9, 10 })
                {
                    clear.Invoke(null, null);
                    var session = Activator.CreateInstance(ProductType("SessionData"));
                    var page1 = Activator.CreateInstance(ProductType("Page1"));
                    Set(page1, "presentation_title", "Synthetic capacity benchmark");
                    Set(page1, "presentation_purpose", "Practice");
                    Set(page1, "environment_type", "세미나실");
                    Set(page1, "duration_minutes", 2d);
                    Set(page1, "duration_seconds", 120);
                    Set(page1, "qa_count", 1);
                    Set(page1, "used_language", "ko");
                    var page2 = Activator.CreateInstance(ProductType("Page2"));
                    Set(page2, "presentation_script_content", "Synthetic benchmark script");
                    var page3 = Activator.CreateInstance(ProductType("Page3"));
                    Set(page3, "audience_scale", count);
                    Set(page3, "audience_interest", "중간");
                    Set(page3, "audience_expertise", "중간");
                    Set(page3, "audience_type", "일반 청중");
                    Set(session, "page_1", page1);
                    Set(session, "page_2", page2);
                    Set(session, "page_3", page3);
                    load.Invoke(null, new[] { (object)"0000", session });

                    yield return SceneManager.LoadSceneAsync("Scene_02_Presentation", LoadSceneMode.Single);
                    for (var warmup = 0; warmup < 30; warmup++) yield return null;
                    var agents = UnityEngine.Object.FindObjectsByType<AudienceAgent>(FindObjectsSortMode.None)
                        .Where(agent => agent.isActiveAndEnabled).ToArray();
                    Assert.That(agents.Length, Is.EqualTo(count));
                    Assert.That(agents.Select(agent => agent.AgentId).Distinct().Count(), Is.EqualTo(count));

                    var seating = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
                    var layout = seating.GetScenePlacements();
                    Assert.That(layout.Length, Is.EqualTo(count));
                    Assert.That(layout.Select(item => item.seat_id).Distinct().Count(), Is.EqualTo(count));
                    Assert.That(layout.Select(item => item.character_name).Distinct().Count(), Is.EqualTo(count));
                    var profiles = layout.Select(item => new AudienceDto
                    {
                        agent_id = item.agent_id,
                        profile = new AudienceSeatingProfile { seat_id = item.seat_id,
                            row = item.row, seat = item.seat, has_laptop = item.has_laptop,
                            conversation_partner_id = item.conversation_partner_id, critical_bias = .5f }
                    }).ToArray();
                    seating.ApplyServerProfiles(profiles, true, true);
                    profiles[0].profile.seat_id = "invalid";
                    Assert.Throws<InvalidOperationException>(() => seating.ApplyServerProfiles(profiles, true, true));
                    Debug.Log($"WU_LAYOUT {count} seats={string.Join(",", layout.Select(item => item.agent_id + "=" + item.seat_id + ":" + item.character_name + ":" + item.conversation_partner_id))}");
                    var screenshotDir = Environment.GetEnvironmentVariable("REHEAR_WU_SCREENSHOTS");
                    if (!string.IsNullOrWhiteSpace(screenshotDir) && (count == 4 || count == 6 || count == 10))
                    {
                        var bindings = UnityEngine.Object.FindFirstObjectByType(ProductType("PresentationAudienceBindings"));
                        var presenter = (Transform)bindings.GetType().GetField("presenterTarget").GetValue(bindings);
                        var center = agents.Aggregate(Vector3.zero, (sum, actor) => sum + actor.transform.position) / count;
                        var aim = center + Vector3.up * 1.15f;
                        var camera = new GameObject("WU audience evidence camera").AddComponent<Camera>();
                        camera.enabled = false;
                        camera.transform.SetPositionAndRotation(presenter.position + Vector3.up * .48f - (aim - presenter.position).normalized * .7f, Quaternion.LookRotation(aim - presenter.position, Vector3.up));
                        camera.fieldOfView = 75;
                        camera.nearClipPlane = .07f;
                        var target = RenderTexture.GetTemporary(1920, 1080, 24);
                        var previousTarget = camera.targetTexture;
                        var previousActive = RenderTexture.active;
                        var previousEye = camera.stereoTargetEye;
                        try
                        {
                            camera.stereoTargetEye = StereoTargetEyeMask.None;
                            camera.targetTexture = target;
                            camera.Render();
                            RenderTexture.active = target;
                            var texture = new Texture2D(1920, 1080, TextureFormat.RGB24, false);
                            texture.ReadPixels(new Rect(0, 0, 1920, 1080), 0, 0);
                            texture.Apply();
                            System.IO.File.WriteAllBytes(System.IO.Path.Combine(screenshotDir, $"unity-audience-{count}.png"), texture.EncodeToPNG());
                            UnityEngine.Object.Destroy(texture);
                        }
                        finally
                        {
                            camera.targetTexture = previousTarget;
                            camera.stereoTargetEye = previousEye;
                            RenderTexture.active = previousActive;
                            RenderTexture.ReleaseTemporary(target);
                            UnityEngine.Object.Destroy(camera.gameObject);
                        }
                    }
                    var frameTimes = new List<float>();
                    for (var frame = 0; frame < 120; frame++)
                    {
                        yield return null;
                        frameTimes.Add(Time.unscaledDeltaTime * 1000f);
                    }
                    frameTimes.Sort();
                    Debug.Log($"WU_CAPACITY {count} frames={frameTimes.Count} median_ms={frameTimes[60]:F3} p95_ms={frameTimes[113]:F3}");
                    // Test the complete product Awake ordering, including runtime-only adapters on extra prefabs.
                    foreach (var actor in agents)
                    {
                        Assert.That(actor.GetComponent(ProductType("LegacyAudienceEvcPlayer")), Is.Not.Null, actor.name);
                        actor.StopAll();
                        var syncGroup = Guid.NewGuid().ToString("N");
                        foreach (var layer in new[] { "Face", "Body" })
                        {
                            var command = new UnityCommandDto
                            {
                                agent_id = actor.AgentId, layer = layer,
                                action_id = layer.ToLowerInvariant() + ".self_contact",
                                selected_variation_id = "ACT_07.self_contact", selected_behavior_id = "ACT_07",
                                duration = 3f, intensity = .8f, blend_mode = "override",
                                sync_group = syncGroup
                            };
                            bool accepted = false;
                            string reason = string.Empty;
                            for (var attempt = 0; attempt < 15 && !accepted; attempt++)
                            {
                                accepted = actor.TryExecute(command, out reason);
                                if (accepted) break;
                                Assert.That(reason, Is.Not.EqualTo("unknown_action"), actor.name);
                                if (!reason.Contains("cooldown") && !reason.Contains("playing") && !reason.Contains("returning") && !reason.Contains("pending")) break;
                                yield return new WaitForSecondsRealtime(.3f);
                            }
                            Debug.Log($"WU_RUNTIME_REACTION {count} {actor.name} {layer} accepted={accepted} reason={reason}");
                            Assert.That(accepted, Is.True, actor.name + " " + layer + ": " + reason);
                        }
                    }

                }
            }
            finally
            {
                clear.Invoke(null, null);
                QualitySettings.vSyncCount = previousVsync;
                Application.targetFrameRate = previousFrameRate;
            }
        }
    }
}
