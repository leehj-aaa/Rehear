using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using Rehear.Evc.Transport;
using Rehear.Evc.Update;
using System.Collections.Generic;
using System.Collections;
using System;
using UnityEngine;

namespace Rehear.Evc.Audience
{
	public sealed class AudienceReactionCoordinator : MonoBehaviour, IAudienceCommandSink, IAudienceStateSink
	{
		private struct LayerReservation
		{
			public int Version;

			public int Priority;

			public double EndTime;
		}

		private const double IndependentActorSpacing = 0.35;

		public const double StudyMotionSpacing = 1.0;

		private const double StudyListeningGap = 9.0;

		internal const string StudyPacingVersion = "study-motion-pacing-v8";

		private const double KeyPointMotionMaxDelay = 2.4;

		private const double OrdinaryNodMaxDelay = 1.8;

		private const double RecordingMotionMaxDelay = 3.2;

		private const double BackgroundGestureGap = 1.0;

		[SerializeField]
		private AudienceAgent[] agents = Array.Empty<AudienceAgent>();

		[SerializeField]
		[Min(1f)]
		private float dedupeTtlSeconds = 120f;

		[SerializeField]
		[Min(16f)]
		private int maxDedupeEntries = 512;

		[SerializeField]
		[Range(0f, 2f)]
		private float reactionSpreadSeconds = 0.85f;

		private readonly Dictionary<string, AudienceAgent> agentLookup = new Dictionary<string, AudienceAgent>(StringComparer.Ordinal);

		private readonly Dictionary<string, AudienceSeatingProfile> audiencePresets = new(StringComparer.Ordinal);

		private readonly Dictionary<string, float> recentlyExecuted = new Dictionary<string, float>(StringComparer.Ordinal);

		private readonly Dictionary<string, LayerReservation> activeLayers = new Dictionary<string, LayerReservation>(StringComparer.Ordinal);

		private IPresentationClock clock;

		private StudyRecorder study;

		private bool serverMode;

		private int responseVersion;

		private double nextIndependentStart;

		private double evaluationMotionUntil;
		private double roomBackgroundMotionUntil;
		private readonly Dictionary<string, double> listenerBackgroundMotionUntil = new(StringComparer.Ordinal);

		private bool audienceSpeechTurnActive;

		private readonly Dictionary<string, double> speechPointUntil = new Dictionary<string, double>(StringComparer.Ordinal);

		private readonly Dictionary<string, double> recordingPointUntil = new Dictionary<string, double>(StringComparer.Ordinal);

		private double lastIndependentStart = double.NegativeInfinity;

		private int lastIndependentVersion;

		private string lastIndependentActor;

		private double lastStudyMotionStart = double.NegativeInfinity;

		private string lastStudyMotionActor;

		private int lastStudyMotionVersion;

		private double nextListeningMotionAttempt;

		private readonly Dictionary<string, int> latestAgentVersion = new Dictionary<string, int>(StringComparer.Ordinal);

		public const string TypingSlideLookAction = "gaze_head.typing_slide_check";

		public const string RecordingSlideCompareAction = "gaze_head.recording_slide_compare";

		public const string RecordingCheckAction = "body.recording_check";

		public const string SlideLaserAction = "slide_laser_glance";

		internal const string ReservedEvaluationTrigger = "reserved_evaluation";

		private const string ReservedEvaluationPrefix = "EM_09.";

		internal bool StudyListeningMotionDue => study != null && serverMode && clock != null && clock.IsRunning && !clock.IsPaused && !audienceSpeechTurnActive && clock.ElapsedSeconds >= evaluationMotionUntil && clock.ElapsedSeconds >= nextListeningMotionAttempt && clock.ElapsedSeconds - Math.Max(0.0, Math.Max(lastStudyMotionStart, study.LastVisibleMotionSeconds)) >= 9.0;

		private void Awake()
		{
			RebuildAgentLookup();
		}

		private void OnDisable()
		{
			SetQuestionPhaseActive(active: false);
			SetQuestionGenerationWaiting(waiting: false);
			CancelAll();
		}

		public void SetClock(IPresentationClock presentationClock)
		{
			clock = presentationClock;
		}

		public void SetStudyRecorder(StudyRecorder recorder)
		{
			study = recorder;
		}

		public void ConfigureAgents(AudienceAgent[] sceneAgents)
		{
			agents = sceneAgents ?? Array.Empty<AudienceAgent>();
			RebuildAgentLookup();
		}

		public void SetServerMode(bool enabled)
		{
			SetQuestionPhaseActive(active: false);
			serverMode = enabled;
			if (!enabled)
				audiencePresets.Clear();
			for (int i = 0; i < agents.Length; i++)
			{
				if ((bool)agents[i])
				{
					agents[i].SetServerMode(enabled);
				}
			}
		}

		internal void SetAudiencePresets(IReadOnlyList<AudienceDto> audiences)
		{
			audiencePresets.Clear();
			if (audiences == null)
				return;
			foreach (AudienceDto audience in audiences)
			{
				if (audience?.profile != null && !string.IsNullOrWhiteSpace(audience.AgentId))
					audiencePresets[audience.AgentId] = audience.profile;
			}
		}

		// The profile still arrives in the original normalized wire format.
		internal static float PresetResponseDelay(float legacyResponsiveness) =>
			legacyResponsiveness >= .40f && legacyResponsiveness <= .75f
				? .30f * (.75f - legacyResponsiveness) : 0f;

		internal static float PresetExpressionIntensity(float intensity, float expressivity) =>
			expressivity >= .30f && expressivity <= .70f ? intensity * (.65f + .50f * expressivity) : intensity;

		private static bool UsesAudiencePreset(UnityCommandDto command) =>
			!string.IsNullOrEmpty(command.selected_behavior_id) &&
			!command.selected_behavior_id.StartsWith("BL_", StringComparison.Ordinal);

		public void HandleAudienceStates(IReadOnlyList<AudienceUpdateDto> audiences)
		{
			if (!serverMode || audiences == null)
			{
				return;
			}
			for (int i = 0; i < audiences.Count; i++)
			{
				AudienceUpdateDto audienceUpdateDto = audiences[i];
				if (audienceUpdateDto != null && audienceUpdateDto.state != null && !string.IsNullOrWhiteSpace(audienceUpdateDto.agent_id) && agentLookup.TryGetValue(audienceUpdateDto.agent_id, out var value))
				{
					value.ApplyAudienceState(audienceUpdateDto.state.E, audienceUpdateDto.state.C, audienceUpdateDto.state.V);
				}
			}
		}

		public void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands)
		{
			HandleCommands(requestId, commands, independent: false);
		}

		internal void HandleLocalCommands(string requestId, IReadOnlyList<UnityCommandDto> commands, Func<bool> isCurrent, bool immediateLocalResponse = false)
		{
			HandleCommands(requestId, commands, independent: false, sustainedQuiet: false, speechPoint: false, sustainedSilence: false, recordingPoint: false, logicalContradiction: false, keyPoint: false, immediateSpeechPoint: false, isCurrent, immediateLocalResponse, applyPresets: false);
		}

		internal bool HandleLocalSlideLaser(string requestId, UnityCommandDto command)
		{
			if (!serverMode || clock == null || !clock.IsRunning || clock.IsPaused || audienceSpeechTurnActive)
			{
				return false;
			}
			return ExecuteImmediateLocalCommand(requestId, command);
		}

		internal bool CanTakeLiveHesitation(UnityCommandDto body)
		{
			if (!serverMode || clock == null || !clock.IsRunning || clock.IsPaused || audienceSpeechTurnActive)
			{
				return false;
			}
			double now = clock.ElapsedSeconds;
			return speechPointUntil.GetValueOrDefault(body.agent_id) <= now &&
				(!activeLayers.TryGetValue(body.agent_id + "|Body|core", out var active) ||
					active.EndTime <= now || active.Priority <= body.priority);
		}

		internal bool TryPlayLocalHesitation(string requestId, IReadOnlyList<UnityCommandDto> commands)
		{
			var body = commands[0];
			if (!ExecuteImmediateLocalCommand(requestId, body))
			{
				return false;
			}
			lastStudyMotionStart = clock.ElapsedSeconds;
			lastStudyMotionActor = body.agent_id;
			latestAgentVersion.TryGetValue(body.agent_id, out lastStudyMotionVersion);
			ExecuteImmediateLocalCommand(requestId, commands[1]);
			return true;
		}

		internal void HandleLocalMutualGaze(string requestId, IReadOnlyList<UnityCommandDto> commands)
		{
			if (!serverMode || clock == null || !clock.IsRunning || clock.IsPaused || audienceSpeechTurnActive || commands.Count == 0 || commands[0].layer != "GazeHead" || !ExecuteImmediateLocalCommand(requestId, commands[0]))
			{
				return;
			}
			for (int i = 1; i < commands.Count; i++)
			{
				UnityCommandDto unityCommandDto = commands[i];
				double elapsedSeconds = clock.ElapsedSeconds;
				if (speechPointUntil.TryGetValue(unityCommandDto.agent_id, out var value) && elapsedSeconds < value)
				{
					RecordCommand(requestId, unityCommandDto, "speech_point_motion_protected");
				}
				else if (ExecuteImmediateLocalCommand(requestId, unityCommandDto) && IsVisibleMotion(unityCommandDto))
				{
					lastStudyMotionStart = elapsedSeconds;
					lastStudyMotionActor = unityCommandDto.agent_id;
					latestAgentVersion.TryGetValue(unityCommandDto.agent_id, out lastStudyMotionVersion);
				}
			}
		}

		private bool ExecuteImmediateLocalCommand(string requestId, UnityCommandDto command)
		{
			if (!TryValidate(command, out var reason))
			{
				RecordCommand(requestId, command, reason);
				return false;
			}
			if (study != null)
			{
				command.study_request_id = requestId;
			}
			bool flag = agentLookup[command.agent_id].TryExecute(command, out reason);
			RecordCommand(requestId, command, flag ? null : reason);
			return flag;
		}

		internal void TryFillStudyListeningGap(Func<string, bool> play)
		{
			if (StudyListeningMotionDue)
			{
				double elapsedSeconds = clock.ElapsedSeconds;
				nextListeningMotionAttempt = elapsedSeconds + 0.5;
				if (play("ambient-listening-" + Guid.NewGuid().ToString("N")))
				{
					lastStudyMotionStart = elapsedSeconds;
					lastStudyMotionActor = null;
				}
			}
		}

		public void EnterQuestionPhase()
		{
			serverMode = false;
			CancelAll();
			AudienceAgent[] array = agents;
			foreach (AudienceAgent audienceAgent in array)
			{
				if ((bool)audienceAgent)
				{
					audienceAgent.SetServerMode(enabled: true);
				}
			}
			SetQuestionPhaseActive(active: true);
		}

		private void SetQuestionPhaseActive(bool active)
		{
			AudienceAgent[] array = agents;
			foreach (AudienceAgent audienceAgent in array)
			{
				if (!audienceAgent)
				{
					continue;
				}
				MonoBehaviour[] components = audienceAgent.GetComponents<MonoBehaviour>();
				foreach (MonoBehaviour monoBehaviour in components)
				{
					if (monoBehaviour is IAudienceQuestionPhaseReceiver audienceQuestionPhaseReceiver)
					{
						audienceQuestionPhaseReceiver.SetQuestionPhaseActive(active);
					}
				}
			}
		}

		public void SetQuestionGenerationWaiting(bool waiting)
		{
			AudienceAgent[] array = agents;
			foreach (AudienceAgent audienceAgent in array)
			{
				if (!audienceAgent)
				{
					continue;
				}
				MonoBehaviour[] components = audienceAgent.GetComponents<MonoBehaviour>();
				foreach (MonoBehaviour monoBehaviour in components)
				{
					if (monoBehaviour is IAudienceQuestionWaitReceiver audienceQuestionWaitReceiver)
					{
						audienceQuestionWaitReceiver.SetQuestionGenerationWaiting(waiting);
					}
				}
			}
		}

		public void HandleIndependentReaction(AudienceReactionResponse response, Func<bool> isCurrent = null)
		{
			if (response == null)
			{
				return;
			}
			HandleAudienceStates(response.audiences);
			string text = response.study_decision?.intended_trigger;
			bool flag = IsRecordingPoint(text);
			bool flag2 = text == "logical_contradiction";
			bool flag3 = (response.study_decision?.input_feature_code == "critical_content" && response.study_decision.selected_valence == "critical") || (response.study_decision?.input_feature_code == "validation_gap" && response.study_decision.selected_valence == "mild_negative");
			bool flag4 = text == "speech_point_key_understood" || text == "speech_point_key_follow";
			bool flag5 = text == "understanding_check_slide" || text == "understanding_check_explanation";
			bool flag6 = response.commands != null && Array.Exists(response.commands, IsContextualFace);
			// policy v113 (2026-11-22 09:30): pace and loudness cues, now including slow speech, count as speech points
			bool deliveryCue = text == "sustained_fast_speech" || text == "sustained_slow_speech" || text == "sustained_low_voice" || text == "voice_level_drop" || text == "voice_level_rise";
			string text2 = response.study_decision?.input_feature_code;
			int num;
			switch (text2)
			{
			default:
				num = ((!(text2 == "scored_approval")) ? 1 : 0);
				break;
			case "proposal_review":
			case "evidence_review":
			case "slide_evidence_review":
			case "mild_doubt":
				num = 0;
				break;
			}
			bool flag7 = num == 0;
			int num2;
			if (!(flag3 | flag7 | flag5 | flag6))
			{
				switch (text)
				{
				default:
					num2 = ((text == "recording_checks_presenter") ? 1 : 0);
					break;
				case "speech_point_understood":
				case "speech_point_key_understood":
				case "reserved_evaluation":
				case "sustained_fast_speech":
				case "sustained_low_voice":
				case "voice_level_drop":
				case "voice_level_rise":
				case "recording_compares_slide":
				case "support_followup_acknowledged":
				case "support_followup_doubted":
				case "support_followup_withheld":
					num2 = 1;
					break;
				}
			}
			else
			{
				num2 = 1;
			}
			bool flag8 = (byte)num2 != 0 || deliveryCue;
			bool immediateContent = study?.Condition == "A" && IsImmediateContentBackchannel(text);
			bool alignVerdict = text is "speech_point_approval" or "critical_content" or
				"support_followup_acknowledged" or "support_followup_doubted" or "semantic_confusion" or "logical_contradiction";
			string request_id = response.request_id;
			UnityCommandDto[] commands = response.commands;
			int sustainedQuiet;
			switch (text)
			{
			default:
				sustainedQuiet = ((text == "sustained_delivery_disengagement") ? 1 : 0);
				break;
			case "sustained_quiet_check":
			case "sustained_quiet_disengagement":
			case "sustained_hesitation":
			case "sustained_delivery_strain":
				sustainedQuiet = 1;
				break;
			}
			int speechPoint;
			if (!(flag | flag2 | flag4 | flag5 | flag6))
			{
				switch (text)
				{
				default:
					speechPoint = ((text == "reserved_evaluation") ? 1 : 0);
					break;
				case "speech_point_understood":
				case "speech_point_approval":
				case "critical_content":
				case "support_followup_acknowledged":
				case "support_followup_doubted":
				case "sustained_fast_speech":
					speechPoint = 1;
					break;
				}
			}
			else
			{
				speechPoint = 1;
			}
			HandleCommands(request_id, commands, independent: true, (byte)sustainedQuiet != 0, (byte)speechPoint != 0 || deliveryCue || immediateContent, text == "sustained_quiet_check" || text == "sustained_quiet_disengagement" || text == "sustained_quiet_rear_conversation", flag, flag2, flag4, flag8 || immediateContent || text == "sustained_quiet_check" || text == "sustained_quiet_rear_conversation", isCurrent, immediateLocalResponse: false, flag3, alignVerdict);
		}

		internal static bool IsImmediateContentBackchannel(string trigger) =>
			trigger is "speech_point_approval" or "speech_point_understood" or "speech_point_key_understood" or
				"speech_point_key_follow" or "working_through_explanation" or "understanding_check_explanation" or
				"semantic_confusion" or "critical_content" or "logical_contradiction" or
				"speech_context_expression" or "considering_key_point" or "reserved_evaluation" or
				"support_followup_acknowledged" or "support_followup_doubted";

		internal static bool IsRecordingPoint(string trigger)
		{
			int result;
			switch (trigger)
			{
			default:
				result = ((trigger == "critical_recording") ? 1 : 0);
				break;
			case "definition":
			case "key_claim":
			case "key_evidence":
			case "result":
			case "summary":
			case "list_structure":
			case "method_detail":
			case "followed_explanation":
				result = 1;
				break;
			}
			return (byte)result != 0;
		}

		public static void PlanBackchannel(AudienceReactionResponse response, bool quietOpening = false)
		{
			if (response != null)
			{
				PlanBackchannel(response.commands, response.audiences, response.study_decision?.intended_trigger, quietOpening);
			}
		}

		internal static void PlanBackchannel(UnityCommandDto[] commands, AudienceUpdateDto[] audience, string trigger, bool quietOpening = false)
		{
			if (commands == null)
			{
				return;
			}
			foreach (UnityCommandDto command in commands)
			{
				if (command != null && command.backchannel_vocal == BackchannelVocalCue.Legacy)
				{
					AudienceUpdateDto listener = Array.Find(audience ?? Array.Empty<AudienceUpdateDto>(), (AudienceUpdateDto candidate) => candidate?.agent_id == command.agent_id);
					BackchannelVocalCue backchannelVocalCue = SelectVocalCue(command, trigger, listener);
					if (quietOpening && (backchannelVocalCue == BackchannelVocalCue.Comprehension || backchannelVocalCue == BackchannelVocalCue.KeyPointComprehension || backchannelVocalCue == BackchannelVocalCue.FollowingComprehension || backchannelVocalCue == BackchannelVocalCue.Realization))
					{
						backchannelVocalCue = BackchannelVocalCue.Silent;
					}
					command.backchannel_vocal = backchannelVocalCue;
				}
			}
		}

		private static BackchannelVocalCue SelectVocalCue(UnityCommandDto command, string trigger, AudienceUpdateDto listener)
		{
			string selected_variation_id = command.selected_variation_id;
			if (trigger == "deliberate_humor")
			{
				string action_id = command.action_id;
				if (action_id == "body.laugh" || action_id == "face.humor_smile")
				{
					return BackchannelVocalCue.Laugh;
				}
			}
			if (trigger == "sustained_boredom_yawn" && selected_variation_id != null && selected_variation_id.StartsWith("ACT_12.", StringComparison.Ordinal))
			{
				return BackchannelVocalCue.Yawn;
			}
			if (trigger == "sustained_boredom_drowsy" && (selected_variation_id == "ACT_04.drowsy_nod" || selected_variation_id == "ACT_04.drowsynod"))
			{
				return BackchannelVocalCue.DrowsyBreath;
			}
			if (trigger == "sustained_hesitation" && command.layer == "Body" && (selected_variation_id == "AL_02.slight_head_tilt_check" || selected_variation_id == "CT_05.head_tilt_recheck"))
			{
				return BackchannelVocalCue.QuietCheck;
			}
			if (trigger == "sustained_hesitation" && command.layer == "Body" && selected_variation_id == "RX_10.encouraging_wait")
			{
				return BackchannelVocalCue.EncouragingWait;
			}
			if ((trigger is "speech_point_approval" or "support_followup_acknowledged") && command.layer == "Body")
			{
				if (selected_variation_id == null || !selected_variation_id.StartsWith("EM_01.", StringComparison.Ordinal))
				{
					switch (selected_variation_id)
					{
					case "RX_11.approving_nod":
						if (command.priority >= 60)
						{
							break;
						}
						goto IL_01c0;
					case "AL_01.agreement_nod":
					case "RX_12.slide_to_speaker_nod":
					case "RX_21.oh_i_see":
					case "RX_22.bright_agree":
						break;
					default:
						goto IL_01c0;
					}
				}
				return BackchannelVocalCue.Approval;
			}
			goto IL_01c0;
			IL_0377:
			return BackchannelVocalCue.SkepticalHum;
			IL_01c0:
			if (trigger == "support_followup_doubted" && command.layer == "Body" && selected_variation_id == "RX_06.small_head_shake")
			{
				return BackchannelVocalCue.SkepticalHum;
			}
			if ((trigger is "critical_content" or "logical_contradiction" or "support_followup_doubted") &&
				command.layer == "Body" && (selected_variation_id is "RX_17.lean_back_doubt" or "RX_19.firm_disagree" or "RX_20.skeptical_really"
					or "RX_24.slow_head_shake" or "RX_26.note_doubt" or "RX_27.typing_doubt"))
			{
				return BackchannelVocalCue.SkepticalHum;
			}
			if (command.layer == "Face" && command.action_id == "face.soft_realization")
			{
				return BackchannelVocalCue.Realization;
			}
			if (command.layer == "Body" && selected_variation_id == "AL_02.slight_head_tilt_check")
			{
				switch (trigger)
				{
				default:
					if (!(trigger == "voice_level_drop"))
					{
						break;
					}
					goto case "sustained_quiet_check";
				case "sustained_quiet_check":
				case "sustained_delivery_strain":
				case "sustained_low_voice":
					return BackchannelVocalCue.QuietCheck;
				}
			}
			EvcStateDto evcStateDto = listener?.state;
			if ((trigger == "critical_content" && (evcStateDto == null || evcStateDto.C >= -0.24f)) ||
				(evcStateDto != null && evcStateDto.E >= -0.05f && evcStateDto.C >= -0.12f &&
				 (trigger == "logical_contradiction" || (trigger == "reserved_evaluation" && selected_variation_id == "RX_06.small_head_shake"))))
			{
				if (command.layer == "Body")
				{
					switch (selected_variation_id)
					{
					case "EM_05.cold_monitoring":
					case "EM_05.restrained_disagreement":
					case "EM_05.skeptical_monitoring":
					case "RX_06.small_head_shake":
						goto IL_0377;
					}
				}
				if (command.layer == "Face" && command.action_id == "face.cold_monitoring")
				{
					goto IL_0377;
				}
			}
			if (command.layer == "Body" &&
				((trigger == "understanding_check_explanation" && selected_variation_id == "CT_05.head_tilt_recheck") ||
				 (trigger == "semantic_confusion" && (selected_variation_id is "CT_05.head_tilt_recheck" or "CT_05.confused_glance" or "RX_15.puzzled_tilt"))))
			{
				return BackchannelVocalCue.Confusion;
			}
			if (evcStateDto == null)
			{
				return BackchannelVocalCue.Silent;
			}
			bool flag = evcStateDto.E >= -0.05f;
			if ((trigger is "speech_point_key_understood" or "speech_point_key_follow") && command.layer == "Body" &&
				selected_variation_id == "CT_01.comprehension_nod" && evcStateDto.E >= -0.2f && evcStateDto.C >= -0.25f)
			{
				return BackchannelVocalCue.KeyPointComprehension;
			}
			if (trigger == "followed_explanation" && command.layer == "Body" &&
				(selected_variation_id is "ACT_09.note_taking" or "ACT_01.laptoptyping") &&
				evcStateDto.E >= -0.2f && evcStateDto.C >= -0.1f)
			{
				return BackchannelVocalCue.FollowingComprehension;
			}
			if (trigger == "speech_point_understood" && command.layer == "Body" &&
				(selected_variation_id is "CT_01.comprehension_nod" or "CT_01.stable_comprehension") &&
				evcStateDto.E >= -0.2f && evcStateDto.C >= -0.1f)
			{
				return BackchannelVocalCue.FollowingComprehension;
			}
			bool flag2 = listener.previous_state != null && evcStateDto.C > listener.previous_state.C;
			if (trigger == "silence_or_pause" && evcStateDto.E <= -0.34f && selected_variation_id != null && selected_variation_id.StartsWith("ACT_12.", StringComparison.Ordinal))
			{
				return BackchannelVocalCue.Yawn;
			}
			if ((flag & flag2) && (selected_variation_id == "CT_04.clarity_recovery_01" || selected_variation_id == "CT_04.clarity_recovery_02"))
			{
				return BackchannelVocalCue.Comprehension;
			}
			if (trigger == "slide_hard_to_read" && selected_variation_id == "ACT_11.confused_01")
			{
				return BackchannelVocalCue.Silent;
			}
			if ((trigger == "slide_hard_to_follow" || trigger == "slide_topic_mismatch") && selected_variation_id == "ACT_11.confused_02")
			{
				return BackchannelVocalCue.RecheckHum;
			}
			if ((trigger == "considering_key_point" || trigger == "working_through_explanation") && selected_variation_id == "CT_05.trying_to_understand")
			{
				return BackchannelVocalCue.Confusion;
			}
			if (trigger == "working_through_explanation" && command.layer == "Body" &&
				selected_variation_id == "EM_02.curious_head_tilt" && evcStateDto.E >= 0.1f && evcStateDto.C <= 0.1f)
			{
				return BackchannelVocalCue.Confusion;
			}
			if (trigger == "reserved_evaluation" && command.layer == "Body" && evcStateDto.E >= 0.1f)
			{
				switch (selected_variation_id)
				{
				default:
					if (!(selected_variation_id == "EM_09.hmm_tilt"))
					{
						break;
					}
					goto case "EM_09.chin_stroke";
				case "EM_09.chin_stroke":
				case "EM_09.lean_back_weigh":
				case "EM_09.still_scrutiny":
				case "EM_09.evaluating_cheek":
					return BackchannelVocalCue.ThinkingHum;
				}
			}
			if (trigger == "recording_checks_presenter" && selected_variation_id == "RX_08.pen_rest_lean_back" && command.layer == "Body")
			{
				return BackchannelVocalCue.ThinkingHum;
			}
			if (trigger == "sustained_fast_speech" && command.layer == "Body" && evcStateDto.E >= 0.15f && evcStateDto.C <= 0.15f && (selected_variation_id == "AL_02.slight_head_tilt_check" || selected_variation_id == "CT_05.head_tilt_recheck"))
			{
				return BackchannelVocalCue.QuietCheck;
			}
			if (trigger == "sustained_slow_speech" && command.layer == "Body" && selected_variation_id == "EM_07.disengaged_negative")
			{
				return BackchannelVocalCue.BoredSigh;
			}
			if (flag && evcStateDto.C <= -0.1f && (selected_variation_id == "CT_05.confused_glance" || selected_variation_id == "CT_05.head_tilt_recheck"))
			{
				return BackchannelVocalCue.Confusion;
			}
			if ((trigger == "sustained_quiet_disengagement" || trigger == "sustained_delivery_disengagement") && evcStateDto.E <= -0.24f)
			{
				switch (selected_variation_id)
				{
				default:
					if (!(selected_variation_id == "CT_07.low_response_flat"))
					{
						break;
					}
					goto case "EM_07.closed_posture_negative";
				case "EM_07.closed_posture_negative":
				case "EM_07.disengaged_negative":
				case "EM_07.gaze_withdrawal_negative":
					return BackchannelVocalCue.BoredSigh;
				}
			}
			return BackchannelVocalCue.Silent;
		}

		public void SetAudienceSpeechTurn(bool active)
		{
			UpdateAudienceSpeechTurn(active);
			ProtectBackgroundGestures(0.65, active);
		}

		private void UpdateAudienceSpeechTurn(bool active)
		{
			if (audienceSpeechTurnActive == active)
			{
				return;
			}
			audienceSpeechTurnActive = active;
			AudienceAgent[] array = agents;
			foreach (AudienceAgent audienceAgent in array)
			{
				if (!audienceAgent)
				{
					continue;
				}
				MonoBehaviour[] components = audienceAgent.GetComponents<MonoBehaviour>();
				foreach (MonoBehaviour monoBehaviour in components)
				{
					if (monoBehaviour is IAudienceSpeechTurnReceiver audienceSpeechTurnReceiver)
					{
						audienceSpeechTurnReceiver.SetAudienceSpeechTurn(active);
					}
				}
			}
		}

		public void ProtectBackgroundGestures(double duration, bool interruptRecording = false)
		{
			if (clock == null || !clock.IsRunning)
			{
				return;
			}
			double elapsedSeconds = clock.ElapsedSeconds;
			roomBackgroundMotionUntil = Math.Max(roomBackgroundMotionUntil, elapsedSeconds + duration);
			evaluationMotionUntil = Math.Max(evaluationMotionUntil, roomBackgroundMotionUntil);
			if (interruptRecording)
			{
				recordingPointUntil.Clear();
			}
			AudienceAgent[] array = agents;
			foreach (AudienceAgent audienceAgent in array)
			{
				YieldUnprotectedBackgroundGesture(audienceAgent, elapsedSeconds);
			}
		}

		private void ProtectListenerBackgroundGesture(string actor, double until)
		{
			double current = listenerBackgroundMotionUntil.GetValueOrDefault(actor);
			listenerBackgroundMotionUntil[actor] = Math.Max(current, until);
			evaluationMotionUntil = Math.Max(evaluationMotionUntil, until);
			YieldUnprotectedBackgroundGesture(agentLookup[actor], clock.ElapsedSeconds);
		}

		private void YieldUnprotectedBackgroundGesture(AudienceAgent agent, double now)
		{
			if (agent && (string.IsNullOrEmpty(agent.AgentId) || now >= recordingPointUntil.GetValueOrDefault(agent.AgentId)))
				agent.YieldBackgroundGesture();
		}

		private void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands, bool independent, bool sustainedQuiet = false, bool speechPoint = false, bool sustainedSilence = false, bool recordingPoint = false, bool logicalContradiction = false, bool keyPoint = false, bool immediateSpeechPoint = false, Func<bool> isCurrent = null, bool immediateLocalResponse = false, bool groundedCriticalAppraisal = false, bool alignVerdict = false, bool applyPresets = true)
		{
			if (!serverMode || commands == null || commands.Count == 0)
			{
				return;
			}
			if (clock == null || !clock.IsRunning)
			{
				EvcSafeDiagnostics.CommandDropped(requestId, null, null, "clock_not_running");
				return;
			}
			// Filter before reserving a listener so a delayed poll cannot evict a current reaction.
			string verdictBlock = alignVerdict ? study?.VerdictPlaybackBlock(requestId, clock.ElapsedSeconds) : null;
			if (verdictBlock != null && verdictBlock != StudyRecorder.VerdictEvidencePending)
			{
				foreach (UnityCommandDto command in commands)
					if (command != null) RecordCommand(requestId, command, verdictBlock);
				return;
			}
			PurgeDedupeCache();
			Dictionary<string, List<UnityCommandDto>> dictionary = new Dictionary<string, List<UnityCommandDto>>(StringComparer.Ordinal);
			for (int i = 0; i < commands.Count; i++)
			{
				UnityCommandDto unityCommandDto = commands[i];
				if (!TryValidate(unityCommandDto, out var reason))
				{
					RecordCommand(requestId, unityCommandDto, reason);
					EvcSafeDiagnostics.CommandDropped(requestId, unityCommandDto?.agent_id, unityCommandDto?.layer, reason);
					continue;
				}
				if (independent && IsSecondaryAppraisal(unityCommandDto))
				{
					string blocked = study?.VerdictPlaybackBlock(requestId,
						Math.Max(clock.ElapsedSeconds, unityCommandDto.start_time), StudyRecorder.SecondaryAppraisalMaxDelaySeconds);
					if (blocked != null && blocked != StudyRecorder.VerdictEvidencePending)
					{
						RecordCommand(requestId, unityCommandDto, blocked);
						continue;
					}
				}
				if (!speechPoint)
				{
					switch (unityCommandDto.action_id)
					{
					default:
					{
						if (speechPointUntil.TryGetValue(unityCommandDto.agent_id, out var value) && clock.ElapsedSeconds < value)
						{
							RecordCommand(requestId, unityCommandDto, "speech_point_motion_protected");
							continue;
						}
						break;
					}
					case "gaze_head.typing_slide_check":
					case "gaze_head.recording_slide_compare":
					case "body.recording_check":
						break;
					}
				}
				unityCommandDto.sustainedQuiet = sustainedQuiet;
				unityCommandDto.sustainedSilence = sustainedSilence;
				unityCommandDto.logicalContradiction = logicalContradiction;
				unityCommandDto.groundedCriticalAppraisal = groundedCriticalAppraisal && unityCommandDto.selected_behavior_id == "EM_05";
				string text = (string.IsNullOrWhiteSpace(unityCommandDto.sync_group) ? (unityCommandDto.action_id + "@" + unityCommandDto.start_time.ToString("R")) : unityCommandDto.sync_group);
				string key = (requestId ?? string.Empty) + "|" + unityCommandDto.agent_id + "|" + text;
				if (recentlyExecuted.ContainsKey(key))
				{
					RecordCommand(requestId, unityCommandDto, "duplicate_command");
					continue;
				}
				if (!dictionary.TryGetValue(key, out var value2))
				{
					value2 = new List<UnityCommandDto>();
					dictionary.Add(key, value2);
				}
				value2.Add(unityCommandDto);
			}
			if (dictionary.Count == 0)
			{
				return;
			}
			int num = ++responseVersion;
			float num2 = float.MaxValue;
			List<string> list = new List<string>();
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			var conversationGroups = new List<string>();
			var responseDelays = new Dictionary<string, float>(StringComparer.Ordinal);
			foreach (var group in dictionary)
			{
				bool synchronizedConversation = false;
				foreach (UnityCommandDto item in group.Value)
				{
					num2 = Mathf.Min(num2, item.start_time);
					latestAgentVersion[item.agent_id] = num;
					if (applyPresets && UsesAudiencePreset(item) && audiencePresets.TryGetValue(item.agent_id, out var preset))
						responseDelays[group.Key] = PresetResponseDelay(preset.responsiveness);
					if (!list.Contains(item.agent_id))
					{
						list.Add(item.agent_id);
					}
					if ((item.selected_variation_id ?? "").StartsWith("ACT_08", StringComparison.Ordinal))
					{
						hashSet.Add(item.agent_id);
						synchronizedConversation = true;
					}
				}
				if (synchronizedConversation)
					conversationGroups.Add(group.Key);
			}
			if (conversationGroups.Count > 0)
			{
				// Keep the participants in one conversation on the same onset offset.
				float sharedDelay = float.MaxValue;
				foreach (string groupKey in conversationGroups)
					sharedDelay = Mathf.Min(sharedDelay, responseDelays.GetValueOrDefault(groupKey));
				foreach (string groupKey in conversationGroups)
					responseDelays[groupKey] = sharedDelay;
			}
			list.Sort((string a, string b) => StableHash(requestId + a).CompareTo(StableHash(requestId + b)));
			Dictionary<string, float> dictionary2 = new Dictionary<string, float>(StringComparer.Ordinal);
			double num3 = Math.Max(0.0, clock.ElapsedSeconds - (double)num2);
			if (independent)
			{
				double num4 = (double)num2 + num3;
				foreach (string item2 in list)
				{
					double num5 = ((recordingPoint | immediateSpeechPoint) ? num4 : Math.Max(num4, speechPoint ? (lastIndependentStart + 0.35) : nextIndependentStart));
					dictionary2[item2] = (float)(num5 - num4);
					nextIndependentStart = Math.Max(nextIndependentStart, num5 + 0.35);
					if (!speechPoint)
					{
						continue;
					}
					double num6 = num5;
					foreach (var group in dictionary)
					{
						foreach (UnityCommandDto item3 in group.Value)
						{
							if (item3.agent_id == item2)
							{
								num6 = Math.Max(num6, (double)item3.start_time + num3 + dictionary2[item2] + responseDelays.GetValueOrDefault(group.Key) + item3.duration);
							}
						}
					}
					if (recordingPoint)
					{
						num6++;
						recordingPointUntil[item2] = num6;
					}
					if (speechPointUntil.TryGetValue(item2, out var value3))
					{
						num6 = Math.Max(num6, value3);
					}
					speechPointUntil[item2] = num6;
					ProtectListenerBackgroundGesture(item2, num6 + 1.0);
				}
			}
			else
			{
				for (int num7 = 0; num7 < list.Count; num7++)
				{
					dictionary2[list[num7]] = ((list.Count < 2) ? 0f : (reactionSpreadSeconds * (float)num7 / (float)(list.Count - 1)));
				}
			}
			float num8 = float.MaxValue;
			foreach (string item4 in hashSet)
			{
				num8 = Mathf.Min(num8, dictionary2[item4]);
			}
			foreach (string item5 in hashSet)
			{
				dictionary2[item5] = num8;
			}
			List<KeyValuePair<string, List<UnityCommandDto>>> list2 = new List<KeyValuePair<string, List<UnityCommandDto>>>(dictionary);
			list2.Sort((KeyValuePair<string, List<UnityCommandDto>> a, KeyValuePair<string, List<UnityCommandDto>> b) => IsBodyAction(a.Value[0]).CompareTo(IsBodyAction(b.Value[0])));
			foreach (KeyValuePair<string, List<UnityCommandDto>> item6 in list2)
			{
				recentlyExecuted[item6.Key] = Time.realtimeSinceStartup;
				string actor = item6.Value[0].agent_id;
				double offset = num3 + dictionary2[actor] + responseDelays.GetValueOrDefault(item6.Key);
				StartCoroutine(ExecuteGroupAtAbsoluteTime(requestId, item6.Value, num, offset, independent, recordingPoint, keyPoint, immediateSpeechPoint, logicalContradiction, hashSet, isCurrent, immediateLocalResponse, alignVerdict, applyPresets));
			}
		}

		public void CancelPendingCommands()
		{
			StopAllCoroutines();
			activeLayers.Clear();
			latestAgentVersion.Clear();
			nextIndependentStart = 0.0;
			evaluationMotionUntil = 0.0;
			roomBackgroundMotionUntil = 0.0;
			listenerBackgroundMotionUntil.Clear();
			speechPointUntil.Clear();
			recordingPointUntil.Clear();
			UpdateAudienceSpeechTurn(active: false);
			lastIndependentStart = double.NegativeInfinity;
			lastIndependentActor = null;
			lastStudyMotionStart = double.NegativeInfinity;
			lastStudyMotionActor = null;
			nextListeningMotionAttempt = 0.0;
		}

		public void CancelAll()
		{
			CancelPendingCommands();
			for (int i = 0; i < agents.Length; i++)
			{
				agents[i]?.StopAll();
			}
		}

		public IReadOnlyList<string> ValidateSceneAgents()
		{
			RebuildAgentLookup();
			List<string> list = new List<string>();
			for (int i = 0; i < EvcContractRules.RequiredAudienceIds.Length; i++)
			{
				string text = EvcContractRules.RequiredAudienceIds[i];
				if (!agentLookup.ContainsKey(text))
				{
					list.Add("Missing audience agent: " + text);
				}
			}
			if (agentLookup.Count < 6 || agentLookup.Count > 10)
			{
				list.Add("The scene must contain six to ten unique audience agents.");
			}
			for (int j = 1; j <= agentLookup.Count; j++)
			{
				if (!agentLookup.ContainsKey("audience_" + j.ToString("00")))
				{
					list.Add("Missing audience agent: audience_" + j.ToString("00"));
				}
			}
			return list;
		}

		private static bool IsSecondaryAppraisal(UnityCommandDto command) =>
			command.selected_variation_id is "RX_28.not_sure_wobble" or "RX_29.interested_lean_in";

		private IEnumerator ExecuteGroupAtAbsoluteTime(string requestId, List<UnityCommandDto> commands, int version, double offset, bool independent, bool recordingPoint, bool keyPoint, bool immediateSpeechPoint, bool logicalContradiction, HashSet<string> conversationActors, Func<bool> isCurrent, bool immediateLocalResponse, bool alignVerdict, bool applyPresets)
		{
			float earliestStart = float.MaxValue;
			for (int index = 0; index < commands.Count; index++)
			{
				earliestStart = Mathf.Min(earliestStart, commands[index].start_time);
			}
			double scheduledStart = (double)earliestStart + offset;
			string actor = commands[0].agent_id;
			bool synchronizedConversation = conversationActors.Contains(actor);
			bool secondaryAppraisal = independent && commands.Exists(IsSecondaryAppraisal);
			double appraisalDeadline = secondaryAppraisal ? StudyRecorder.SecondaryAppraisalMaxDelaySeconds : StudyRecorder.VerdictMaxDelaySeconds;
			// Poll and evaluation responses travel independently. Allow a few frames for their timestamps to join.
			double evidenceWaitUntil = clock.ElapsedSeconds + .25;
			// Visual reactions can start during speech. The animation player checks speech gaps before playing a voice.
			bool paceStudyMotion = study != null && !recordingPoint && !keyPoint && !immediateSpeechPoint && !logicalContradiction && !synchronizedConversation && !immediateLocalResponse && commands.Exists((UnityCommandDto command8) => IsVisibleMotion(command8) && !IsContextualFace(command8));
			while (clock != null && clock.IsRunning)
			{
				string blocked = alignVerdict || secondaryAppraisal
					? study?.VerdictPlaybackBlock(requestId, clock.ElapsedSeconds, appraisalDeadline) : null;
				bool awaitingEvidence = blocked == StudyRecorder.VerdictEvidencePending && clock.ElapsedSeconds < evidenceWaitUntil;
				if (blocked != null && !awaitingEvidence)
				{
					foreach (UnityCommandDto command in commands) RecordCommand(requestId, command, blocked);
					yield break;
				}
				if (!awaitingEvidence && !clock.IsPaused && clock.ElapsedSeconds >= scheduledStart &&
					!(independent && !recordingPoint && !immediateSpeechPoint && (lastIndependentActor != actor || lastIndependentVersion != version) &&
					    !(synchronizedConversation && lastIndependentVersion == version && conversationActors.Contains(lastIndependentActor)) &&
					    clock.ElapsedSeconds < lastIndependentStart + 0.35) &&
					!(paceStudyMotion && clock.ElapsedSeconds < EarliestStudyMotionStart(actor, version)))
					break;
				if (isCurrent != null && !isCurrent())
				{
					yield break;
				}
				if (!latestAgentVersion.TryGetValue(commands[0].agent_id, out var latest) || latest != version)
				{
					foreach (UnityCommandDto command in commands)
					{
						RecordCommand(requestId, command, "superseded");
					}
					yield break;
				}
				yield return null;
			}
			int num;
			if (clock != null && clock.IsRunning)
			{
				num = ((isCurrent != null && !isCurrent()) ? 1 : 0);
			}
			else
			{
				num = 1;
			}
			if (num != 0)
			{
				yield break;
			}
			if (!latestAgentVersion.TryGetValue(commands[0].agent_id, out var current) || current != version)
			{
				foreach (UnityCommandDto command2 in commands)
				{
					RecordCommand(requestId, command2, "superseded");
				}
				yield break;
			}
			if (keyPoint && (study?.IsSpeechBackchannelExpired(requestId, clock.ElapsedSeconds, 2.4) ?? false))
			{
				foreach (UnityCommandDto command3 in commands)
				{
					RecordCommand(requestId, command3, "key_point_reaction_expired");
				}
				yield break;
			}
			if (independent && study != null)
			{
				bool ordinaryNod = (!keyPoint & immediateSpeechPoint) && commands.Exists((UnityCommandDto unityCommandDto) => unityCommandDto.layer == "Body" && unityCommandDto.selected_variation_id == "CT_01.comprehension_nod");
				bool startsRecording = recordingPoint && commands.Exists((UnityCommandDto unityCommandDto) =>
				{
					int result;
					if (unityCommandDto.layer == "Body")
					{
						string selected_behavior_id = unityCommandDto.selected_behavior_id;
						result = ((selected_behavior_id == "ACT_01" || selected_behavior_id == "ACT_09") ? 1 : 0);
					}
					else
					{
						result = 0;
					}
					return (byte)result != 0;
				});
				if ((ordinaryNod | startsRecording) && study.IsSpeechBackchannelExpired(requestId, clock.ElapsedSeconds, ordinaryNod ? 1.8 : 3.2))
				{
					foreach (UnityCommandDto command4 in commands)
					{
						RecordCommand(requestId, command4, ordinaryNod ? "following_nod_expired" : "recording_cue_expired");
					}
					yield break;
				}
			}
			if (independent && study != null && clock.ElapsedSeconds - scheduledStart > 1.5 && commands.Exists((UnityCommandDto unityCommandDto) =>
			{
				if (IsOffTask(unityCommandDto))
				{
					goto IL_006b;
				}
				switch (unityCommandDto.selected_behavior_id)
				{
				case "ACT_03":
				case "ACT_04":
				case "ACT_12":
					goto IL_006b;
				}
				int result;
				if (unityCommandDto.sustainedQuiet)
				{
					string selected_behavior_id = unityCommandDto.selected_behavior_id;
					result = ((selected_behavior_id == "EM_07" || selected_behavior_id == "CT_07") ? 1 : 0);
				}
				else
				{
					result = 0;
				}
				goto IL_006c;
				IL_006b:
				result = 1;
				goto IL_006c;
				IL_006c:
				return (byte)result != 0;
			}))
			{
				foreach (UnityCommandDto command5 in commands)
				{
					RecordCommand(requestId, command5, "disengagement_reaction_expired");
				}
				yield break;
			}
			double dispatchTime = clock.ElapsedSeconds;
			bool protectedBackground = IsBackgroundGesture(commands[0]) && !recordingPoint &&
				(dispatchTime < roomBackgroundMotionUntil ||
				(!immediateSpeechPoint && dispatchTime < listenerBackgroundMotionUntil.GetValueOrDefault(actor)));
			if (audienceSpeechTurnActive || protectedBackground)
			{
				foreach (UnityCommandDto command6 in commands)
				{
					RecordCommand(requestId, command6, audienceSpeechTurnActive ? "audience_speech_turn" : "evaluation_motion_protected");
				}
				yield break;
			}
			if (independent && (lastIndependentActor != actor || lastIndependentVersion != version))
			{
				lastIndependentActor = actor;
				lastIndependentVersion = version;
				lastIndependentStart = clock.ElapsedSeconds;
			}
			commands.Sort((UnityCommandDto left, UnityCommandDto right) => right.priority.CompareTo(left.priority));
			HashSet<string> touchedLayers = new HashSet<string>(StringComparer.Ordinal);
			double recordingEnd = default;
			bool approvalNodAccepted = false;
			for (int index2 = 0; index2 < commands.Count; index2++)
			{
				UnityCommandDto command7 = commands[index2];
				if (command7.action_id == "face.focused_assent" && !approvalNodAccepted)
				{
					RecordCommand(requestId, command7, "approval_nod_not_played");
					continue;
				}
				string layerKey = command7.agent_id + "|" + command7.layer;
				if (command7.layer == "Body")
				{
					layerKey += (IsBodyAction(command7) ? "|action" : "|core");
				}
				if (!touchedLayers.Add(layerKey))
				{
					RecordCommand(requestId, command7, "lower_priority_collision");
					EvcSafeDiagnostics.CommandDropped(requestId, command7.agent_id, command7.layer, "lower_priority_collision");
					continue;
				}
				double now = clock.ElapsedSeconds;
				if (activeLayers.TryGetValue(layerKey, out var reservation) && reservation.Version == version && reservation.EndTime > now && reservation.Priority > command7.priority)
				{
					RecordCommand(requestId, command7, "active_higher_priority");
					EvcSafeDiagnostics.CommandDropped(requestId, command7.agent_id, command7.layer, "active_higher_priority");
					continue;
				}
				if (study != null)
				{
					command7.study_request_id = requestId;
				}
				if (applyPresets && IsVisibleMotion(command7) && UsesAudiencePreset(command7) && audiencePresets.TryGetValue(actor, out var preset))
					command7 = command7.WithIntensity(PresetExpressionIntensity(command7.intensity, preset.expressivity));
				if (!agentLookup[command7.agent_id].TryExecute(command7, out var reason))
				{
					RecordCommand(requestId, command7, reason);
					Debug.LogWarning("[EVC 청중 액션 매핑 실패]\nAgent ID: " + command7.agent_id + "\nAction ID: " + command7.action_id + "\nLayer: " + command7.layer + "\nBlend Mode: " + command7.blend_mode + "\n원인: " + reason);
					EvcSafeDiagnostics.CommandDropped(requestId, command7.agent_id, command7.layer, reason);
					continue;
				}
				approvalNodAccepted |= command7.layer == "Body" && command7.selected_variation_id == "RX_11.approving_nod";
				RecordCommand(requestId, command7, null);
				if (study != null && IsVisibleMotion(command7) && !IsContextualFace(command7))
				{
					lastStudyMotionStart = now;
					lastStudyMotionActor = actor;
					lastStudyMotionVersion = version;
				}
				int num2;
				switch (command7.action_id)
				{
				case "gaze_head.typing_slide_check":
				case "gaze_head.recording_slide_compare":
				case "body.recording_check":
					num2 = (recordingPointUntil.TryGetValue(command7.agent_id, out recordingEnd) ? 1 : 0);
					break;
				default:
					num2 = 0;
					break;
				}
				if (num2 != 0)
				{
					double extension = (double)command7.duration + ((command7.action_id == "gaze_head.typing_slide_check") ? 4.3 : 1.0);
					recordingPointUntil[command7.agent_id] = recordingEnd + extension;
					if (speechPointUntil.TryGetValue(command7.agent_id, out var pointEnd))
					{
						speechPointUntil[command7.agent_id] = pointEnd + extension;
					}
				}
				if (IsEvaluationMotion(command7))
				{
					ProtectListenerBackgroundGesture(command7.agent_id, now + command7.duration + 1.0);
				}
				activeLayers[layerKey] = new LayerReservation
				{
					Priority = command7.priority,
					Version = version,
					EndTime = now + (double)Math.Max(0.01f, command7.duration)
				};
				reason = null;
			}
		}

		private void RecordCommand(string requestId, UnityCommandDto command, string error)
		{
			study?.RecordCommand(requestId, command, clock?.ElapsedSeconds ?? 0.0, error);
		}

		private bool TryValidate(UnityCommandDto command, out string reason)
		{
			reason = string.Empty;
			if (command == null || string.IsNullOrWhiteSpace(command.agent_id) || !agentLookup.ContainsKey(command.agent_id))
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
			if (float.IsNaN(command.start_time) || float.IsInfinity(command.start_time) || command.start_time < 0f || float.IsNaN(command.duration) || float.IsNaN(command.intensity) || command.duration <= 0f || command.duration > 60f || command.intensity < 0f || command.intensity > 1f)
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
			{
				agents = UnityEngine.Object.FindObjectsByType<AudienceAgent>(FindObjectsSortMode.None);
			}
			for (int i = 0; i < agents.Length; i++)
			{
				AudienceAgent audienceAgent = agents[i];
				if (!(audienceAgent == null) && !string.IsNullOrWhiteSpace(audienceAgent.AgentId) && !agentLookup.ContainsKey(audienceAgent.AgentId))
				{
					agentLookup.Add(audienceAgent.AgentId, audienceAgent);
				}
			}
		}

		private void PurgeDedupeCache()
		{
			float num = Time.realtimeSinceStartup - Mathf.Max(1f, dedupeTtlSeconds);
			List<string> list = new List<string>();
			foreach (KeyValuePair<string, float> item in recentlyExecuted)
			{
				if (item.Value < num)
				{
					list.Add(item.Key);
				}
			}
			for (int i = 0; i < list.Count; i++)
			{
				recentlyExecuted.Remove(list[i]);
			}
			if (recentlyExecuted.Count > maxDedupeEntries)
			{
				recentlyExecuted.Clear();
			}
		}

		private double EarliestStudyMotionStart(string actor, int version)
		{
			if (lastStudyMotionActor == actor && lastStudyMotionVersion == version)
			{
				return double.NegativeInfinity;
			}
			return Math.Max(lastStudyMotionStart, study.LastVisibleMotionSeconds) + 1.0;
		}

		private static bool IsBodyAction(UnityCommandDto command)
		{
			return (command.selected_variation_id ?? "").StartsWith("ACT_", StringComparison.Ordinal) || IsOffTask(command);
		}

		private static bool IsOffTask(UnityCommandDto command)
		{
			return (command.selected_variation_id ?? "").StartsWith("DX_", StringComparison.Ordinal);
		}

		internal static bool IsVisibleMotion(UnityCommandDto command)
		{
			string text = command?.layer;
			return text == "Body" || text == "Face";
		}

		private static bool IsContextualFace(UnityCommandDto command)
		{
			return command?.layer == "Face" && (command.selected_variation_id ?? "").StartsWith("FX_", StringComparison.Ordinal);
		}

		private static bool IsBackgroundGesture(UnityCommandDto command)
		{
			if (IsOffTask(command))
			{
				goto IL_00f3;
			}
			switch (command.selected_behavior_id)
			{
			case "ACT_01":
			case "ACT_03":
			case "ACT_04":
			case "ACT_05":
			case "ACT_06":
			case "ACT_07":
			case "ACT_09":
			case "ACT_12":
				goto IL_00f3;
			}
			string text = command.selected_variation_id ?? "";
			int num;
			switch (text)
			{
			default:
				num = ((!(text == "ACT_07.self_contact")) ? 1 : 0);
				break;
			case "ACT_01.laptop_typing":
			case "ACT_01.laptoptyping":
			case "ACT_09.note_taking":
			case "ACT_05.seat_adjust":
			case "ACT_05.seatadjust":
			case "ACT_06.small_stretch":
			case "ACT_06.smallstretch":
				num = 0;
				break;
			}
			int result = ((num == 0) ? 1 : 0);
			goto IL_00f4;
			IL_00f4:
			return (byte)result != 0;
			IL_00f3:
			result = 1;
			goto IL_00f4;
		}

		private static bool IsEvaluationMotion(UnityCommandDto command)
		{
			string layer = command.layer;
			int result;
			if (layer == "Body" || layer == "Face")
			{
				if (!(command.selected_variation_id ?? "").StartsWith("EM_09.", StringComparison.Ordinal))
				{
					layer = command.selected_variation_id ?? "";
					int num;
					switch (layer)
					{
					default:
						num = ((!(layer == "RX_06.small_head_shake")) ? 1 : 0);
						break;
					case "AL_01.active_following":
					case "AL_01.agreement_nod":
					case "AL_02.slight_head_tilt_check":
					case "CT_01.comprehension_nod":
					case "CT_02.limited_nod_reserved":
					case "CT_04.clarity_recovery_01":
					case "CT_04.clarity_recovery_02":
					case "CT_05.confused_glance":
					case "CT_05.head_tilt_recheck":
					case "CT_05.trying_to_understand":
					case "CT_06.furrowed_head_tilt":
					case "ACT_11.confused_01":
					case "ACT_11.confused_02":
					case "EM_01.approving_smile":
					case "EM_01.soft_approval_nod":
					case "EM_02.curious_head_tilt":
					case "EM_05.restrained_disagreement":
					case "EM_05.skeptical_monitoring":
					case "EM_05.cold_monitoring":
					case "RX_05.almost_interject":
						num = 0;
						break;
					}
					result = ((num == 0) ? 1 : 0);
				}
				else
				{
					result = 1;
				}
			}
			else
			{
				result = 0;
			}
			return (byte)result != 0;
		}

		private static uint StableHash(string value)
		{
			uint num = 2166136261u;
			foreach (char c in value)
			{
				num = (num ^ c) * 16777619;
			}
			return num;
		}
	}
}
