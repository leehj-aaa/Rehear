using System;
using System.Collections;
using System.Collections.Generic;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using Rehear.Evc.Transport;
using Rehear.Evc.Update;
using UnityEngine;

namespace Rehear.Evc.Audience
{
    public sealed class AudienceReactionCoordinator : MonoBehaviour, IAudienceCommandSink, IAudienceStateSink
    {
        private const double IndependentActorSpacing = .35;
        [SerializeField] private AudienceAgent[] agents = Array.Empty<AudienceAgent>();
        [SerializeField, Min(1f)] private float dedupeTtlSeconds = 120f;
        [SerializeField, Min(16)] private int maxDedupeEntries = 512;
        [SerializeField, Range(0f, 2f)] private float reactionSpreadSeconds = 0.85f;

        private readonly Dictionary<string, AudienceAgent> agentLookup =
            new Dictionary<string, AudienceAgent>(StringComparer.Ordinal);
        private readonly Dictionary<string, float> recentlyExecuted =
            new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly Dictionary<string, LayerReservation> activeLayers =
            new Dictionary<string, LayerReservation>(StringComparer.Ordinal);
        private IPresentationClock clock;
        private StudyRecorder study;
        private bool serverMode;
        private int responseVersion;
        private double nextIndependentStart;
        private double lastIndependentStart = double.NegativeInfinity;
        private int lastIndependentVersion;
        private string lastIndependentActor;
        private readonly Dictionary<string, int> latestAgentVersion = new Dictionary<string, int>(StringComparer.Ordinal);

        private void Awake()
        {
            RebuildAgentLookup();
        }

        private void OnDisable()
        {
            SetQuestionPhaseActive(false);
            SetQuestionGenerationWaiting(false);
            CancelAll();
        }

        public void SetClock(IPresentationClock presentationClock)
        {
            clock = presentationClock;
        }

        public void SetStudyRecorder(StudyRecorder recorder) => study = recorder;

        public void ConfigureAgents(AudienceAgent[] sceneAgents)
        {
            agents = sceneAgents ?? Array.Empty<AudienceAgent>();
            RebuildAgentLookup();
        }

        public void SetServerMode(bool enabled)
        {
            SetQuestionPhaseActive(false);
            serverMode = enabled;
            for (var index = 0; index < agents.Length; index++)
                if (agents[index]) agents[index].SetServerMode(enabled);
        }

        public void HandleAudienceStates(IReadOnlyList<AudienceUpdateDto> audiences)
        {
            if (!serverMode || audiences == null)
                return;

            for (var index = 0; index < audiences.Count; index++)
            {
                var audience = audiences[index];
                if (audience == null || audience.state == null ||
                    string.IsNullOrWhiteSpace(audience.agent_id) ||
                    !agentLookup.TryGetValue(audience.agent_id, out var agent))
                {
                    continue;
                }

                agent.ApplyAudienceState(audience.state.E, audience.state.C, audience.state.V);
            }
        }

        public void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands)
        {
            HandleCommands(requestId, commands, false);
        }

        public void EnterQuestionPhase()
        {
            // Reject late presentation responses without enabling random reactions.
            serverMode = false;
            CancelAll();
            foreach (var agent in agents)
                if (agent) agent.SetServerMode(true);
            SetQuestionPhaseActive(true);
        }

        private void SetQuestionPhaseActive(bool active)
        {
            foreach (var agent in agents)
                if (agent)
                    foreach (var behaviour in agent.GetComponents<MonoBehaviour>())
                        if (behaviour is IAudienceQuestionPhaseReceiver receiver)
                            receiver.SetQuestionPhaseActive(active);
        }

        public void SetQuestionGenerationWaiting(bool waiting)
        {
            foreach (var agent in agents)
                if (agent)
                    foreach (var behaviour in agent.GetComponents<MonoBehaviour>())
                        if (behaviour is IAudienceQuestionWaitReceiver receiver)
                            receiver.SetQuestionGenerationWaiting(waiting);
        }

        public void HandleIndependentReaction(AudienceReactionResponse response)
        {
            if (response == null) return;
            HandleAudienceStates(response.audiences);
            HandleCommands(response.request_id, response.commands, true);
        }

        private void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands, bool independent)
        {
            if (!serverMode || commands == null || commands.Count == 0)
                return;
            if (clock == null || !clock.IsRunning)
            {
                EvcSafeDiagnostics.CommandDropped(requestId, null, null, "clock_not_running");
                return;
            }

            PurgeDedupeCache();
            var groups = new Dictionary<string, List<UnityCommandDto>>(StringComparer.Ordinal);
            for (var index = 0; index < commands.Count; index++)
            {
                var command = commands[index];
                if (!TryValidate(command, out var reason))
                {
                    RecordCommand(requestId, command, reason);
                    EvcSafeDiagnostics.CommandDropped(requestId, command?.agent_id, command?.layer, reason);
                    continue;
                }

                var sync = string.IsNullOrWhiteSpace(command.sync_group)
                    ? command.action_id + "@" + command.start_time.ToString("R")
                    : command.sync_group;
                var key = (requestId ?? string.Empty) + "|" + command.agent_id + "|" + sync;
                if (recentlyExecuted.ContainsKey(key))
                {
                    RecordCommand(requestId, command, "duplicate_command");
                    continue;
                }

                if (!groups.TryGetValue(key, out var group))
                {
                    group = new List<UnityCommandDto>();
                    groups.Add(key, group);
                }
                group.Add(command);
            }

            if (groups.Count == 0) return;
            int version = ++responseVersion;
            float firstStart = float.MaxValue;
            var responseAgents = new List<string>();
            var conversationAgents = new HashSet<string>(StringComparer.Ordinal);
            foreach (var group in groups.Values)
                foreach (var command in group)
                {
                    firstStart = Mathf.Min(firstStart, command.start_time);
                    latestAgentVersion[command.agent_id] = version;
                    if (!responseAgents.Contains(command.agent_id)) responseAgents.Add(command.agent_id);
                    if ((command.selected_variation_id ?? "").StartsWith("ACT_08", StringComparison.Ordinal))
                        conversationAgents.Add(command.agent_id);
                }
            // Rotate the order per evaluation; one actor's Face/Body/Gaze keep the same offset.
            responseAgents.Sort((a, b) => StableHash((requestId ?? "") + a).CompareTo(StableHash((requestId ?? "") + b)));
            var delays = new Dictionary<string, float>(StringComparer.Ordinal);
            // Server times refer to audio capture time, before STT/LLM latency. A fresh
            // evaluation is still useful on receipt; shift the entire batch, retaining offsets.
            double timeShift = Math.Max(0, clock.ElapsedSeconds - firstStart);
            if (independent)
            {
                double batchStart = firstStart + timeShift;
                foreach (string id in responseAgents)
                {
                    double start = Math.Max(batchStart, nextIndependentStart);
                    delays[id] = (float)(start - batchStart);
                    nextIndependentStart = start + IndependentActorSpacing;
                }
            }
            else
            {
                for (int i = 0; i < responseAgents.Count; i++)
                    delays[responseAgents[i]] = responseAgents.Count < 2 ? 0 : reactionSpreadSeconds * i / (responseAgents.Count - 1);
                float conversationDelay = float.MaxValue;
                foreach (var id in conversationAgents) conversationDelay = Mathf.Min(conversationDelay, delays[id]);
                foreach (var id in conversationAgents) delays[id] = conversationDelay;
            }
            var orderedGroups = new List<KeyValuePair<string, List<UnityCommandDto>>>(groups);
            orderedGroups.Sort((a, b) => IsBodyAction(a.Value[0]).CompareTo(IsBodyAction(b.Value[0])));
            foreach (var pair in orderedGroups)
            {
                recentlyExecuted[pair.Key] = Time.realtimeSinceStartup;
                StartCoroutine(ExecuteGroupAtAbsoluteTime(requestId, pair.Value, version,
                    timeShift + delays[pair.Value[0].agent_id], independent));
            }
        }

        public void CancelPendingCommands()
        {
            StopAllCoroutines();
            activeLayers.Clear();
            latestAgentVersion.Clear();
            nextIndependentStart = 0;
            lastIndependentStart = double.NegativeInfinity;
            lastIndependentActor = null;
        }

        public void CancelAll()
        {
            CancelPendingCommands();
            for (var index = 0; index < agents.Length; index++)
                agents[index]?.StopAll();
        }

        public IReadOnlyList<string> ValidateSceneAgents()
        {
            RebuildAgentLookup();
            var errors = new List<string>();
            for (var index = 0; index < EvcContractRules.RequiredAudienceIds.Length; index++)
            {
                var id = EvcContractRules.RequiredAudienceIds[index];
                if (!agentLookup.ContainsKey(id))
                    errors.Add("Missing audience agent: " + id);
            }
            if (agentLookup.Count < 6 || agentLookup.Count > 10)
                errors.Add("The scene must contain six to ten unique audience agents.");
            for (int index = 1; index <= agentLookup.Count; index++)
                if (!agentLookup.ContainsKey("audience_" + index.ToString("00")))
                    errors.Add("Missing audience agent: audience_" + index.ToString("00"));
            return errors;
        }

        private IEnumerator ExecuteGroupAtAbsoluteTime(string requestId, List<UnityCommandDto> commands,
            int version, double offset, bool independent)
        {
            var earliestStart = float.MaxValue;
            for (var index = 0; index < commands.Count; index++)
                earliestStart = Mathf.Min(earliestStart, commands[index].start_time);

            double scheduledStart = earliestStart + offset;
            string actor = commands[0].agent_id;

            // Wait against presentation time so an app/presentation pause also pauses
            // scheduled audience reactions. Realtime waits would execute while the clock
            // is intentionally frozen.
            while (clock != null &&
                   clock.IsRunning &&
                   (clock.IsPaused || clock.ElapsedSeconds < scheduledStart ||
                    (independent && (lastIndependentActor != actor || lastIndependentVersion != version) &&
                     clock.ElapsedSeconds < lastIndependentStart + IndependentActorSpacing)))
            {
                if (!latestAgentVersion.TryGetValue(commands[0].agent_id, out var latest) || latest != version)
                {
                    foreach (var command in commands) RecordCommand(requestId, command, "superseded");
                    yield break;
                }
                yield return null;
            }
            if (clock == null || !clock.IsRunning)
                yield break;
            if (!latestAgentVersion.TryGetValue(commands[0].agent_id, out var current) || current != version)
            {
                foreach (var command in commands) RecordCommand(requestId, command, "superseded");
                yield break;
            }
            if (independent && (lastIndependentActor != actor || lastIndependentVersion != version))
            {
                lastIndependentActor = actor;
                lastIndependentVersion = version;
                lastIndependentStart = clock.ElapsedSeconds;
            }

            // All commands in this sync group execute in this same frame.
            commands.Sort((left, right) => right.priority.CompareTo(left.priority));
            var touchedLayers = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < commands.Count; index++)
            {
                var command = commands[index];
                var layerKey = command.agent_id + "|" + command.layer;
                // Core and temporary Body actions are separate destinations in the body mixer.
                if (command.layer == "Body") layerKey += IsBodyAction(command) ? "|action" : "|core";
                if (!touchedLayers.Add(layerKey))
                {
                    RecordCommand(requestId, command, "lower_priority_collision");
                    EvcSafeDiagnostics.CommandDropped(requestId, command.agent_id, command.layer, "lower_priority_collision");
                    continue;
                }

                var now = clock.ElapsedSeconds;
                if (activeLayers.TryGetValue(layerKey, out var reservation) &&
                    reservation.Version == version &&
                    reservation.EndTime > now &&
                    reservation.Priority > command.priority)
                {
                    RecordCommand(requestId, command, "active_higher_priority");
                    EvcSafeDiagnostics.CommandDropped(requestId, command.agent_id, command.layer, "active_higher_priority");
                    continue;
                }

                if (study != null) command.study_request_id = requestId;
                if (!agentLookup[command.agent_id].TryExecute(command, out var reason))
                {
                    RecordCommand(requestId, command, reason);
                    Debug.LogWarning(
                        "[EVC 청중 액션 매핑 실패]" +
                        "\nAgent ID: " + command.agent_id +
                        "\nAction ID: " + command.action_id +
                        "\nLayer: " + command.layer +
                        "\nBlend Mode: " + command.blend_mode +
                        "\n원인: " + reason
                    );

                    EvcSafeDiagnostics.CommandDropped(
                        requestId,
                        command.agent_id,
                        command.layer,
                        reason
                    );

                    continue;
                }

                RecordCommand(requestId, command, null);
                activeLayers[layerKey] = new LayerReservation
                {
                    Priority = command.priority,
                    Version = version,
                    EndTime = now + Math.Max(0.01f, command.duration)
                };
            }
        }

        private void RecordCommand(string requestId, UnityCommandDto command, string error)
        {
            study?.RecordCommand(requestId, command, clock?.ElapsedSeconds ?? 0, error);
        }

        private bool TryValidate(UnityCommandDto command, out string reason)
        {
            reason = string.Empty;
            if (command == null || string.IsNullOrWhiteSpace(command.agent_id) ||
                !agentLookup.ContainsKey(command.agent_id))
            {
                reason = "unknown_agent";
                return false;
            }
            if (!EvcContractRules.IsLayer(command.layer))
            {
                reason = "unknown_layer";
                return false;
            }
            if (!EvcContractRules.IsBlendMode(command.blend_mode))
            {
                reason = "unknown_blend_mode";
                return false;
            }
            if (string.IsNullOrWhiteSpace(command.action_id))
            {
                reason = "missing_action";
                return false;
            }
            if (float.IsNaN(command.start_time) || float.IsInfinity(command.start_time) || command.start_time < 0 ||
                float.IsNaN(command.duration) || float.IsNaN(command.intensity) ||
                command.duration <= 0f || command.duration > 60f || command.intensity < 0f || command.intensity > 1f)
            {
                reason = "invalid_timing_or_intensity";
                return false;
            }
            return true;
        }

        private void RebuildAgentLookup()
        {
            agentLookup.Clear();
            if (agents == null || agents.Length == 0)
                agents = FindObjectsByType<AudienceAgent>(FindObjectsSortMode.None);

            for (var index = 0; index < agents.Length; index++)
            {
                var agent = agents[index];
                if (agent == null || string.IsNullOrWhiteSpace(agent.AgentId) || agentLookup.ContainsKey(agent.AgentId))
                    continue;
                agentLookup.Add(agent.AgentId, agent);
            }
        }

        private void PurgeDedupeCache()
        {
            var cutoff = Time.realtimeSinceStartup - Mathf.Max(1f, dedupeTtlSeconds);
            var expired = new List<string>();
            foreach (var pair in recentlyExecuted)
            {
                if (pair.Value < cutoff)
                    expired.Add(pair.Key);
            }
            for (var index = 0; index < expired.Count; index++)
                recentlyExecuted.Remove(expired[index]);

            if (recentlyExecuted.Count <= maxDedupeEntries)
                return;

            recentlyExecuted.Clear();
        }

        private struct LayerReservation
        {
            public int Version;
            public int Priority;
            public double EndTime;
        }

        private static bool IsBodyAction(UnityCommandDto command) =>
            (command.selected_variation_id ?? "").StartsWith("ACT_", StringComparison.Ordinal);

        private static uint StableHash(string value)
        {
            uint hash = 2166136261;
            foreach (char c in value) hash = unchecked((hash ^ c) * 16777619);
            return hash;
        }
    }
}
