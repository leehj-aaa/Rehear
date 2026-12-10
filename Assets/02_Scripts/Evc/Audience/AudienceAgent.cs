using Rehear.Evc.Contracts;
using System.Collections.Generic;
using System;
using UnityEngine;

namespace Rehear.Evc.Audience
{
	public sealed class AudienceAgent : MonoBehaviour
	{
		[SerializeField]
		private string agentId;

		[SerializeField]
		private AudienceActionRegistry actionRegistry;

		[SerializeField]
		private MonoBehaviour[] actionPlayerBehaviours = Array.Empty<MonoBehaviour>();

		private readonly List<IRawCommandPlayer> rawCommandPlayers = new List<IRawCommandPlayer>();

		private readonly Dictionary<string, List<IActionPlayer>> players = new Dictionary<string, List<IActionPlayer>>(StringComparer.Ordinal);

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
			AudienceSeatAssignment component = GetComponent<AudienceSeatAssignment>();
			if ((bool)component && (!component.Allows(command.action_id) || !component.Allows(command.selected_variation_id)))
			{
				reason = "seat_action_not_available";
				return false;
			}
			if (!EvcContractRules.IsBlendMode(command.blend_mode))
			{
				reason = "unknown_blend_mode";
				return false;
			}
			string text = null;
			for (int i = 0; i < rawCommandPlayers.Count; i++)
			{
				IRawCommandPlayer rawCommandPlayer = rawCommandPlayers[i];
				if (rawCommandPlayer != null && !(rawCommandPlayer.Layer != command.layer))
				{
					if (rawCommandPlayer.TryPlayCommand(command, out reason))
					{
						return true;
					}
					text = reason;
				}
			}
			if (actionRegistry != null && actionRegistry.TryGet(command.action_id, out var definition))
			{
				if (definition.layer != command.layer)
				{
					reason = "action_layer_mismatch";
					return false;
				}
				if (players.TryGetValue(command.layer, out var value))
				{
					foreach (IActionPlayer item in value)
					{
						if (!item.CanPlay(definition, command.blend_mode))
						{
							continue;
						}
						item.Play(definition, command);
						return true;
					}
				}
				if (text == null)
				{
					text = ((command.blend_mode == "additive") ? "additive_not_supported" : "player_unavailable");
				}
			}
			foreach (IRawCommandPlayer rawCommandPlayer2 in rawCommandPlayers)
			{
				if (!(rawCommandPlayer2.Layer == command.layer) && rawCommandPlayer2 is IIntegratedCommandPlayer integratedCommandPlayer)
				{
					if (integratedCommandPlayer.TryPlayIntegratedCommand(command, out reason))
					{
						return true;
					}
					if (text == null)
					{
						text = reason;
					}
				}
			}
			reason = text ?? "unknown_action";
			return false;
		}

		public void StopAll()
		{
			foreach (List<IActionPlayer> value in players.Values)
			{
				for (int i = 0; i < value.Count; i++)
				{
					value[i].StopAndRestoreBaseline();
				}
			}
			for (int j = 0; j < rawCommandPlayers.Count; j++)
			{
				rawCommandPlayers[j]?.StopCommand();
			}
		}

		public void YieldBackgroundGesture()
		{
			foreach (IRawCommandPlayer rawCommandPlayer in rawCommandPlayers)
			{
				if (rawCommandPlayer is IAudienceBackgroundGesturePlayer audienceBackgroundGesturePlayer)
				{
					audienceBackgroundGesturePlayer.YieldBackgroundGesture();
				}
			}
		}

		public void SetServerMode(bool enabled)
		{
			MonoBehaviour[] components = GetComponents<MonoBehaviour>();
			foreach (MonoBehaviour monoBehaviour in components)
			{
				if (monoBehaviour != null && monoBehaviour.GetType().Name == "RandomAudienceAnimator")
				{
					monoBehaviour.enabled = !enabled;
				}
			}
		}

		public void ApplyAudienceState(float engagement, float clarity, float valence = 0f)
		{
			MonoBehaviour[] components = GetComponents<MonoBehaviour>();
			for (int i = 0; i < components.Length; i++)
			{
				if (components[i] is IAudienceStateReceiver audienceStateReceiver)
				{
					audienceStateReceiver.ApplyAudienceState(engagement, clarity, valence);
				}
			}
		}

		private void RebuildPlayers()
		{
			players.Clear();
			rawCommandPlayers.Clear();
			MonoBehaviour[] components = GetComponents<MonoBehaviour>();
			MonoBehaviour[] array = ((actionPlayerBehaviours != null && actionPlayerBehaviours.Length != 0) ? actionPlayerBehaviours : components);
			MonoBehaviour[] array2 = array;
			foreach (MonoBehaviour monoBehaviour in array2)
			{
				if (monoBehaviour is IRawCommandPlayer item)
				{
					rawCommandPlayers.Add(item);
				}
				if (monoBehaviour is IActionPlayer actionPlayer && !string.IsNullOrWhiteSpace(actionPlayer.Layer))
				{
					if (!players.TryGetValue(actionPlayer.Layer, out var value))
					{
						value = new List<IActionPlayer>();
						players.Add(actionPlayer.Layer, value);
					}
					value.Add(actionPlayer);
				}
			}
			MonoBehaviour[] array3 = components;
			foreach (MonoBehaviour monoBehaviour2 in array3)
			{
				if (monoBehaviour2 is IIntegratedCommandPlayer item2 && !rawCommandPlayers.Contains(item2))
				{
					rawCommandPlayers.Add(item2);
				}
			}
		}
	}
}
