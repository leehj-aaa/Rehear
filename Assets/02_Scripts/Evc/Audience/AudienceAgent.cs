using System;
using System.Collections.Generic;
using Rehear.Evc.Contracts;
using UnityEngine;

namespace Rehear.Evc.Audience
{
    public interface IActionPlayer
    {
        string Layer { get; }
        bool CanPlay(AudienceActionDefinition action, string blendMode);
        void Play(AudienceActionDefinition action, UnityCommandDto command);
        void StopAndRestoreBaseline();
    }

    public interface IRawCommandPlayer
    {
        string Layer { get; }

        bool TryPlayCommand(
            UnityCommandDto command,
            out string reason
        );

        void StopCommand();
    }

    public interface IIntegratedCommandPlayer : IRawCommandPlayer
    {
        bool TryPlayIntegratedCommand(UnityCommandDto command, out string reason);
    }

    public interface IAudienceStateReceiver
    {
        void ApplyAudienceState(float engagement, float clarity, float valence = 0f);
    }

    public interface IAudienceQuestionWaitReceiver
    {
        void SetQuestionGenerationWaiting(bool waiting);
    }

    public interface IAudienceQuestionPhaseReceiver
    {
        void SetQuestionPhaseActive(bool active);
    }

    public sealed class AudienceAgent : MonoBehaviour
    {
        [SerializeField] private string agentId;
        [SerializeField] private AudienceActionRegistry actionRegistry;
        [SerializeField] private MonoBehaviour[] actionPlayerBehaviours = Array.Empty<MonoBehaviour>();


        private readonly List<IRawCommandPlayer>
            rawCommandPlayers =
                new List<IRawCommandPlayer>();
        
        private readonly Dictionary<string, List<IActionPlayer>> players =
            new Dictionary<string, List<IActionPlayer>>(StringComparer.Ordinal);

        public string AgentId => agentId;
        public AudienceActionRegistry ActionRegistry => actionRegistry;

        private void Awake()
        {
            RebuildPlayers();
        }

        public void Configure(string id, AudienceActionRegistry registry)
        {
            agentId = id;
            actionRegistry = registry;
            RebuildPlayers();
        }

        public bool TryExecute(UnityCommandDto command, out string reason)
        {
            reason = string.Empty;
            if (command == null || command.agent_id != agentId)
            {
                reason = "agent_mismatch";
                return false;
            }

            if (!EvcContractRules.IsLayer(command.layer))
            {
                reason = "unknown_layer";
                return false;
            }

            var seating = GetComponent<AudienceSeatAssignment>();
            if (seating && (!seating.Allows(command.action_id) || !seating.Allows(command.selected_variation_id)))
            {
                reason = "seat_action_not_available";
                return false;
            }

            if (!EvcContractRules.IsBlendMode(command.blend_mode))
            {
                reason = "unknown_blend_mode";
                return false;
            }

            string rawFailure = null;
            for (int index = 0;
                index < rawCommandPlayers.Count;
                index++)
            {
                IRawCommandPlayer rawPlayer =
                    rawCommandPlayers[index];

                if (rawPlayer == null ||
                    rawPlayer.Layer != command.layer)
                {
                    continue;
                }

                if (rawPlayer.TryPlayCommand(
                        command,
                        out reason))
                {
                    return true;
                }
                rawFailure = reason;
            }

            if (actionRegistry != null && actionRegistry.TryGet(command.action_id, out var action))
            {
                if (action.layer != command.layer)
                {
                    reason = "action_layer_mismatch";
                    return false;
                }
                if (players.TryGetValue(command.layer, out var layerPlayers))
                    foreach (var player in layerPlayers)
                    {
                        if (!player.CanPlay(action, command.blend_mode)) continue;
                        player.Play(action, command);
                        return true;
                    }
                rawFailure ??= command.blend_mode == "additive" ? "additive_not_supported" : "player_unavailable";
            }

            foreach (var raw in rawCommandPlayers)
            {
                if (raw.Layer == command.layer || !(raw is IIntegratedCommandPlayer integrated)) continue;
                if (integrated.TryPlayIntegratedCommand(command, out reason)) return true;
                rawFailure ??= reason;
            }
            reason = rawFailure ?? "unknown_action";
            return false;
        }

        public void StopAll()
        {
            foreach (var layerPlayers in players.Values)
            {
                for (var index = 0; index < layerPlayers.Count; index++)
                    layerPlayers[index].StopAndRestoreBaseline();
            }

            for (int index = 0;
                index < rawCommandPlayers.Count;
                index++)
            {
                rawCommandPlayers[index]
                    ?.StopCommand();
            }
        }

        public void SetServerMode(bool enabled)
        {
            var behaviours = GetComponents<MonoBehaviour>();
            for (var index = 0; index < behaviours.Length; index++)
            {
                var behaviour = behaviours[index];
                if (behaviour != null && behaviour.GetType().Name == "RandomAudienceAnimator")
                    behaviour.enabled = !enabled;
            }
        }

        public void ApplyAudienceState(float engagement, float clarity, float valence = 0f)
        {
            var behaviours = GetComponents<MonoBehaviour>();
            for (var index = 0; index < behaviours.Length; index++)
            {
                if (behaviours[index] is IAudienceStateReceiver receiver)
                    receiver.ApplyAudienceState(engagement, clarity, valence);
            }
        }

        private void RebuildPlayers()
        {
            players.Clear();
            rawCommandPlayers.Clear();

            var local = GetComponents<MonoBehaviour>();
            var configured = actionPlayerBehaviours != null && actionPlayerBehaviours.Length > 0
                ? actionPlayerBehaviours : local;
            foreach (var behaviour in configured)
            {
                if (behaviour is IRawCommandPlayer rawPlayer)
                    rawCommandPlayers.Add(rawPlayer);
                if (!(behaviour is IActionPlayer player) || string.IsNullOrWhiteSpace(player.Layer))
                    continue;
                if (!players.TryGetValue(player.Layer, out var layerPlayers))
                {
                    layerPlayers = new List<IActionPlayer>();
                    players.Add(player.Layer, layerPlayers);
                }
                layerPlayers.Add(player);
            }
            foreach (var behaviour in local)
                if (behaviour is IIntegratedCommandPlayer integrated && !rawCommandPlayers.Contains(integrated))
                    rawCommandPlayers.Add(integrated);
        }
    }
}
