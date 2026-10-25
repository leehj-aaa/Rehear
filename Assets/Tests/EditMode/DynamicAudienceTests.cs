using System;
using System.Linq;
using NUnit.Framework;
using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Rehear.Evc.Tests
{
    public sealed class DynamicAudienceTests
    {
        [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(5)]
        [TestCase(6)] [TestCase(7)] [TestCase(8)] [TestCase(9)] [TestCase(10)]
        public void Count_ActivatesSeatsInOrderAndMapsArbitraryServerIds(int count)
        {
            var root = new GameObject("DynamicAudienceTest");
            root.SetActive(false);
            try
            {
                var layout = CreateLayout(root);
                layout.Initialize(123);
                layout.SetAudienceCount(count);
                var profiles = Enumerable.Range(0, count).Select(i => new AudienceDto {
                    agent_id = "server-agent-" + (100 - i),
                    profile = new AudienceSeatingProfile { row = "unrelated", seat = "legacy", has_laptop = true }
                }).ToArray();
                layout.ApplyServerProfiles(profiles);
                Assert.That(layout.members.Length, Is.EqualTo(count));
                for (int i = 0; i < 10; i++)
                {
                    Assert.That(layout.seats[i].chairRoot.activeSelf, Is.EqualTo(i < count));
                    Assert.That(layout.AllMembers[i].gameObject.activeSelf, Is.EqualTo(i < count));
                    Assert.That(layout.seats[i].HasLaptop, Is.False);
                    if (i < count)
                    {
                        Assert.That(layout.seats[i].Occupant.GetComponent<AudienceAgent>().AgentId, Is.EqualTo(profiles[i].AgentId));
                        Assert.That(layout.members[i].name, Is.EqualTo("Visual" + (i % 6)));
                    }
                    else Assert.That(layout.seats[i].Occupant, Is.Null);
                }
                var coordinator = root.AddComponent<AudienceReactionCoordinator>();
                coordinator.ConfigureAgents(layout.members);
                Assert.That(coordinator.ValidateSceneAgents(), Is.Empty);
                layout.SetAudienceCount(1);
                Assert.That(layout.seats.Skip(1).All(s => s.Occupant == null && !s.chairRoot.activeSelf), Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(0)] [TestCase(11)]
        public void Contract_RejectsOutOfRangeCounts(int count)
        {
            Assert.That(EvcContractRules.ValidateAudienceSet(Enumerable.Range(0, count)
                .Select(i => new AudienceDto { agent_id = "id-" + i }).ToArray()), Is.Not.Empty);
        }

        [Test]
        public void DuplicateOrMissingIds_AreRejectedWithoutChangingLayout()
        {
            var root = new GameObject("InvalidAudienceTest"); root.SetActive(false);
            try
            {
                var layout = CreateLayout(root); layout.Initialize(1);
                var before = layout.members.Select(a => a.AgentId).ToArray();
                Assert.Throws<InvalidOperationException>(() => layout.ApplyServerProfiles(new[] {
                    new AudienceDto { agent_id = "duplicate" }, new AudienceDto { agent_id = "duplicate" }
                }));
                Assert.That(layout.members.Select(a => a.AgentId), Is.EqualTo(before));
                Assert.That(EvcContractRules.ValidateAudienceSet(new[] { new AudienceDto() }), Is.Not.Empty);
                Assert.That(EvcContractRules.ValidateAudienceSet(null), Is.Not.Empty);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(1)] [TestCase(7)] [TestCase(10)]
        public void Feedback_RestoresCountAndIdsWithRepeatedVisualNames(int count)
        {
            var sourceRoot = new GameObject("Source"); sourceRoot.SetActive(false);
            var feedbackRoot = new GameObject("Feedback"); feedbackRoot.SetActive(false);
            try
            {
                var source = CreateLayout(sourceRoot); source.Initialize(1);
                var profiles = Enumerable.Range(0, count).Select(i => new AudienceDto { agent_id = "participant-" + i }).ToArray();
                source.ApplyServerProfiles(profiles);
                var type = Type.GetType("FeedbackAudienceApplause, Assembly-CSharp", true);
                type.GetMethod("Capture").Invoke(null, new object[] { source });
                var feedback = CreateLayout(feedbackRoot);
                var applause = feedbackRoot.AddComponent(type);
                type.GetField("seating", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(applause, feedback);
                type.GetMethod("InitializeAudience").Invoke(applause, null);
                Assert.That(feedback.members.Select(a => a.AgentId), Is.EqualTo(profiles.Select(a => a.AgentId)));
                Assert.That(feedback.members.Select(a => a.name), Is.EqualTo(source.members.Select(a => a.name)));
                Assert.That(feedback.seats.Count(s => s.Occupant), Is.EqualTo(count));
            }
            finally { Object.DestroyImmediate(sourceRoot); Object.DestroyImmediate(feedbackRoot); }
        }

        [Test]
        public void WallSeats_RejectLaptopEvenWhenServerRequestsIt()
        {
            var root = new GameObject("LaptopTest"); root.SetActive(false);
            try
            {
                var layout = CreateLayout(root);
                var laptop = new GameObject("Laptop"); laptop.transform.SetParent(root.transform);
                layout.laptopPrefabs = new[] { laptop };
                foreach (var seat in layout.seats) seat.laptopAnchor = seat.transform;
                layout.Initialize(1);
                layout.ApplyServerProfiles(Enumerable.Range(0, 10).Select(i => new AudienceDto {
                    agent_id = "id-" + i, profile = new AudienceSeatingProfile { has_laptop = true }
                }).ToArray());
                Assert.That(layout.seats.Take(6).All(s => s.HasLaptop), Is.True);
                Assert.That(layout.seats.Skip(6).All(s => !s.HasLaptop && !s.Occupant.Allows("ACT_01.laptoptyping")), Is.True);
                Assert.That(layout.SpawnedLaptops.Count(l => l.activeSelf), Is.EqualTo(6));
                layout.SetAudienceCount(1);
                Assert.That(layout.SpawnedLaptops.All(l => !l.activeSelf), Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void AuthoredScenes_PreserveTenParticipantsAndLaptopFlagsInFeedback()
        {
            var presentation = UnityEditor.SceneManagement.EditorSceneManager.OpenPreviewScene("Assets/01_Scene/Scene_02_Presentation.unity");
            var feedback = UnityEditor.SceneManagement.EditorSceneManager.OpenPreviewScene("Assets/01_Scene/Scene_03_Feedback.unity");
            try
            {
                var source = presentation.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudienceSeating>(true)).Single();
                var target = feedback.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudienceSeating>(true)).Single();
                source.Initialize(1);
                source.ApplyServerProfiles(Enumerable.Range(0, 10).Select(i => new AudienceDto {
                    agent_id = "live-" + i, profile = new AudienceSeatingProfile { has_laptop = true }
                }).ToArray());
                var type = Type.GetType("FeedbackAudienceApplause, Assembly-CSharp", true);
                type.GetMethod("Capture").Invoke(null, new object[] { source });
                var owner = feedback.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren(type, true)).Single();
                type.GetMethod("InitializeAudience").Invoke(owner, null);
                Assert.That(target.members.Select(a => a.AgentId), Is.EqualTo(source.members.Select(a => a.AgentId)));
                Assert.That(target.members.Select(a => a.name), Is.EqualTo(source.members.Select(a => a.name)));
                Assert.That(target.seats.Select(s => s.HasLaptop), Is.EqualTo(source.seats.Select(s => s.HasLaptop)));
                Assert.That(target.seats.All(s => s.Occupant && s.chairRoot.activeSelf), Is.True);
                Assert.That(target.seats.Select(s => s.chairRoot).Distinct().Count(), Is.EqualTo(10));
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(presentation);
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(feedback);
            }
        }

        [Test]
        public void ConferenceRoom_UsesSixEightTenChairsAndTenDistinctModels()
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenPreviewScene("Assets/01_Scene/Scene_02_Presentation.unity");
            try
            {
                var type = Type.GetType("ConferenceSeatLayout, Assembly-CSharp", true);
                var room = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren(type, true)).Single();
                type.GetMethod("Awake", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(room, null);
                var seating = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AudienceSeating>(true)).Single();
                seating.Initialize(43);
                float[] lengths = new float[11];
                foreach (int count in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 })
                {
                    seating.SetAudienceCount(count);
                    int capacity = count <= 6 ? 6 : count <= 8 ? 8 : 10;
                    var chairs = (Transform[])type.GetProperty("Chairs").GetValue(room);
                    Assert.That(chairs.Count(c => c.gameObject.activeSelf), Is.EqualTo(capacity));
                    Assert.That(seating.members.Length, Is.EqualTo(count));
                    Assert.That(seating.members.Select(a => a.name).Distinct().Count(), Is.EqualTo(count));
                    Assert.That(seating.seats.Count(s => s.Occupant), Is.EqualTo(count));
                    Assert.That(seating.seats.Take(count).All(s => s.gameObject.activeSelf && s.Occupant), Is.True);
                    lengths[count] = (float)type.GetProperty("TableLength").GetValue(room);
                    var table = (Transform)type.GetProperty("Table").GetValue(room);
                    var position = table.position;
                    seating.SetAudienceCount(count);
                    Assert.That(Vector3.Distance(table.position, position), Is.LessThan(.0001f));
                }
                Assert.That(lengths[1], Is.EqualTo(lengths[6]).Within(.001f));
                Assert.That(lengths[7], Is.EqualTo(lengths[8]).Within(.001f));
                Assert.That(lengths[9], Is.EqualTo(lengths[10]).Within(.001f));
                Assert.That(lengths[8], Is.GreaterThanOrEqualTo(lengths[6]));
                Assert.That(lengths[10], Is.GreaterThan(lengths[8]));
                seating.ApplyServerProfiles(Enumerable.Range(0, 7).Select(i => new AudienceDto { agent_id = "bora-" + i }).ToArray());
                Assert.That((int)type.GetProperty("ChairCapacity").GetValue(room), Is.EqualTo(8));
                Assert.That(seating.members.Select(a => a.AgentId), Is.EqualTo(Enumerable.Range(0, 7).Select(i => "bora-" + i)));
            }
            finally { UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene); }
        }

        private static AudienceSeating CreateLayout(GameObject root)
        {
            var layout = root.AddComponent<AudienceSeating>();
            layout.initialLaptopCount = 0;
            layout.seats = Enumerable.Range(0, 10).Select(i => {
                var go = new GameObject("Seat" + i); go.transform.SetParent(root.transform);
                var seat = go.AddComponent<AudienceSeat>(); seat.row = i < 6 ? "main" : "wall"; seat.side = i.ToString();
                seat.chairRoot = new GameObject("Chair" + i); seat.chairRoot.transform.SetParent(root.transform);
                seat.supportsLaptop = i < 6;
                return seat;
            }).ToArray();
            layout.audiencePrefabs = Enumerable.Range(0, 6).Select(i => {
                var go = new GameObject("Visual" + i); go.transform.SetParent(root.transform);
                go.AddComponent<AudienceAgent>(); return go;
            }).ToArray();
            return layout;
        }
    }
}
