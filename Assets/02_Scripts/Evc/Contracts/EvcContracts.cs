using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class BinaryFileDto
	{
		public byte[] bytes;

		public string file_name;

		public string mime_type;

		[NonSerialized]
		internal string StreamingRequestId;

		[NonSerialized]
		internal Task<bool> StreamingTranscription;

		public bool IsValid => bytes != null && bytes.Length != 0 && !string.IsNullOrWhiteSpace(file_name) && !string.IsNullOrWhiteSpace(mime_type);
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StartSessionRequest
	{
		public string presentation_title;

		public string topic_interest;

		public string prior_knowledge;

		public int audience_count = 6;

		public int? seed;

		public string pre_session_pin;

		public BinaryFileDto slide_file;

		public AudiencePlacement[] audience_layout;

		public int expected_slide_count;
		public string speech_language;
		public string file_bundle_id;
		public int planned_seconds;
		public int qa_requested_count;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceDto
	{
		public string agent_id;

		public string id;

		public AudienceSeatingProfile profile;

		public EvcStateDto state;

		public string AgentId => (!string.IsNullOrWhiteSpace(agent_id)) ? agent_id : id;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceSeatingProfile
	{
		public string seat_id;
		public string actor_code;
		public string conversation_partner_id;
		public string row;

		public string seat;

		public bool has_laptop;

		public float topic_interest;

		public float prior_knowledge;

		public float critical_bias;

		public float responsiveness;

		public float expressivity;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class SmartStartResponse
	{
		public string speech_language;
		public int planned_seconds;
		public int qa_requested_count;
		public bool independent_reactions;

		public bool supports_quiet_evidence;

		public string session_id;

		public string session_token;

		public int seed;

		public int step;

		public int slide_count;

		public string status;

		public AudienceDto[] audiences;

		public StudySlideInfo[] slides;

		public StudyServerSettings study_settings;

		public string visual_slide_flags;

		public string image_led_slide_flags;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StudySlideInfo
	{
		public string text;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StudyServerSettings
	{
		public string llm_provider;

		public string llm_model_id;

		public string evaluation_prompt_version;

		public string temperature;

		public string evc_state_version;

		public string reaction_policy_version;

		public string speech_provider;

		public string azure_region;

		public string speech_config_version;

		public bool live_audience_reply;

		public string live_reply_model_id;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class EvcSegmentRequest
	{
		public string session_id;

		public string session_token;

		public string request_id;

		public int expected_step;

		public double client_time_s;

		public int current_slide_index;

		public string utterance_position;

		public string language = "ko-KR";

		public float quiet_seconds;

		public float? gaze_delivery_score;
		public float? audience_gaze_ratio;

		public BinaryFileDto audio;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class UnityCommandDto
	{
		public string agent_id;

		public float start_time;

		public string layer;

		public string action_id;

		public float duration;

		public string sync_group;

		public string selected_behavior_id;

		public string selected_variation_id;

		public int priority;

		public string blend_mode;

		public float intensity;

		public float? AuthoredIntensity { get; private set; }

		internal UnityCommandDto WithIntensity(float value)
		{
			var command = (UnityCommandDto)MemberwiseClone();
			command.AuthoredIntensity = intensity;
			command.intensity = value;
			return command;
		}

		public BackchannelVocalCue backchannel_vocal;

		public bool has_slide_focus;

		public float slide_focus_x;

		public float slide_focus_y;

		[NonSerialized]
		public string study_request_id;

		[NonSerialized]
		public bool study_uses_baked_clip;

		[NonSerialized]
		public bool sustainedQuiet;

		[NonSerialized]
		public bool sustainedSilence;

		[NonSerialized]
		public bool logicalContradiction;

		[NonSerialized]
		public bool groundedCriticalAppraisal;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class EvcStateDto
	{
		public float E;

		public float V;

		public float C;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceUpdateDto
	{
		public string agent_id;

		public EvcStateDto previous_state;

		public EvcStateDto state;

		public string dominant_axis;

		public string direction;

		public string no_op_reason;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StudySpeechMetrics
	{
		public float duration_s;

		public float speech_rate_wps;

		public float pause_total_s;

		public float avg_confidence;

		public float vocal_delivery_score;

		public float pitch_center_st;

		public float pitch_spread_st;

		public int word_count;

		public int pause_count;

		public int filler_count;

		public int repeated_word_count;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StudyEvaluation
	{
		public string move;

		public string short_reason;

		public float confidence;

		public string[] missing_inputs;

		public StudyContentScores content;

		public StudyDeliveryScores delivery;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StudyContentScores
	{
		public float organization;

		public float supporting_material;

		public float central_message;

		public float cer_validity;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class StudyDeliveryScores
	{
		public float language_clarity;

		public float vocal_delivery;

		public float gaze_delivery;

		public float slide_speech_alignment;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class EvcUpdateResponse
	{
		public bool independent_reactions;

		public string no_op_reason;

		public string latest_speech;

		public string session_id;

		public string request_id;

		public int step;

		public string status;

		public StudySpeechMetrics speech_metrics;

		public StudyEvaluation evaluation;

		public AudienceUpdateDto[] audiences;

		public UnityCommandDto[] commands;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class SessionResponse
	{
		public bool independent_reactions;

		public string session_id;

		public int seed;

		public int step;

		public int slide_count;

		public string status;

		public AudienceDto[] audiences;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceReactionRequest
	{
		public string request_id;

		public double client_time_s;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceReactionResponse
	{
		public string session_id;

		public string request_id;

		public int sequence;

		[NonSerialized]
		public double accepted_client_time_s;

		public AudienceUpdateDto[] audiences;

		public UnityCommandDto[] commands;

		public ReactionStudyDecision study_decision;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReactionStudyDecision
	{
		public int[] evidence_steps;

		public string input_feature_code;

		public EvcStateDto input_feature_value;

		public ReactionTriggerThreshold trigger_threshold;

		public string[] mapping_rule_id;

		public string intended_trigger;

		public double trigger_timestamp_sec;

		public string selected_valence;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReactionTriggerThreshold
	{
		public float state_low_max;

		public float state_high_min;

		public float core_change_min;

		public float core_change_observed;

		public float quiet_evidence_seconds;

		public float closed_posture_quiet_min;

		public float closed_posture_E_max;

		public float closed_posture_V_max;

		public float quiet_check_min;

		public float quiet_disengagement_min;

		public float rear_conversation_quiet_min;

		public float rear_conversation_engagement_max;

		public float note_clarity_min;

		public float note_engagement_min;

		public float note_room_gap_sec;

		public float note_listener_gap_sec;

		public float speech_pace_wps;

		public float speech_pace_slow_max;

		public float speech_pace_fast_min;

		public float speech_pace_min_voiced_sec;

		public float hesitation_seconds;

		public float hesitation_min;

		public float delivery_strain_sec;

		public float elapsed_speech_wps;

		public float filler_share;

		public float voice_level_change_db;

		public float voice_level_dbfs;

		public float low_voice_threshold_dbfs;

		public float low_voice_min_seconds;

		public int evidence_slide_index;

		public float yawn_engagement_max;

		public float yawn_low_energy_sec;

		public float yawn_quiet_sec;

		public bool checks_core_change;
	}
}

namespace Rehear.Evc.Contracts
{
	public interface IAudienceReactionClient
	{
		Task<AudienceReactionResponse> PollReactionsAsync(string sessionId, string token, AudienceReactionRequest request, CancellationToken cancellationToken);
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class QuestionGenerationRequest
	{
		public string request_id;

		public int question_count;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class GeneratedQuestion
	{
		public string id;

		public int order;

		public string question;

		public string intent;

		public int[] source_steps;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class QuestionListResponse
	{
		public string session_id;

		public string status;

		public string generated_at;

		public int requested_count;
		public string reason;
		public bool retryable;
		public GeneratedQuestion[] questions;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportFinishRequest
	{
		public string request_id;

		public int planned_seconds;

		public int qa_seconds;
		public string qa_end_reason;
		public int qa_requested_count;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportGenerationMetadata
	{
		public string generated_at;

		public string generator;

		public int source_segment_count;

		public int transcript_word_count;

		public string[] warnings;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportScore
	{
		public int overall_score;

		public int percentile;

		public string grade;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportDuration
	{
		public int planned_seconds;

		public int actual_seconds;

		public int qa_seconds;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportScoreCardValues
	{
		public int engagement;

		public int clarity;

		public int credibility;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportScoreCardDescriptions
	{
		public string engagement;

		public string clarity;

		public string credibility;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportScoreCard
	{
		public ReportScoreCardValues scores;

		public ReportScoreCardDescriptions descriptions;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class HighlightMetric
	{
		public string name;

		public int score;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportIntegerMap
	{
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class DetailAnalysis
	{
		public HighlightMetric[] highlight_metrics;

		public ReportIntegerMap content_analysis;

		public ReportIntegerMap delivery_analysis;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class TimelineItem
	{
		public int time_sec;

		public string title;

		public string description;

		public string type;

		public int slide;

		public int source_step;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceGraphPoint
	{
		public int time_sec;

		public float E;

		public float V;

		public float C;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceEvent
	{
		public int time_sec;

		public string label;

		public string type;

		public int source_step;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudienceAnalysis
	{
		public AudienceGraphPoint[] graph;

		public AudienceEvent[] events;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AIInsight
	{
		public string title;

		public string description;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportFeedback
	{
		public string version;

		public ReportGenerationMetadata generation;

		public ReportScore score;

		public ReportDuration duration;

		public ReportScoreCard score_card;

		public DetailAnalysis detail_analysis;

		public TimelineItem[] timeline;

		public AudienceAnalysis audience_analysis;

		public AIInsight ai_insight;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportFinishResponse
	{
		public string session_id;

		public string status;

		public string generated_at;

		public string persistent_session_id;

		public ReportFeedback report;
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class ReportStatusResponse
	{
		public string session_id;

		public string status;

		public string persistent_session_id;

		public string error;

		public ReportFeedback report;
	}
}

namespace Rehear.Evc.Contracts
{
	public interface IEvcTranscriptionPreparer
	{
		bool CanPrepareTranscription { get; }

		Task PrepareTranscriptionAsync(string sessionId, string sessionToken, string requestId, BinaryFileDto audio, string language, CancellationToken cancellationToken);
	}
}

namespace Rehear.Evc.Contracts
{
	public interface IEvcApiClient
	{
		Task<SmartStartResponse> StartSessionAsync(StartSessionRequest request, CancellationToken cancellationToken);

		Task<EvcUpdateResponse> SendSegmentAsync(EvcSegmentRequest request, CancellationToken cancellationToken);

		Task<SessionResponse> GetSessionAsync(string sessionId, string token, CancellationToken cancellationToken);

		Task<QuestionListResponse> GenerateQuestionsAsync(string sessionId, string token, string requestId, int count, CancellationToken cancellationToken);

		Task<QuestionListResponse> GetQuestionsAsync(string sessionId, string token, CancellationToken cancellationToken);

		Task<ReportFinishResponse> FinishSessionAsync(string sessionId, string token, string requestId, int plannedSeconds, int qaSeconds, CancellationToken cancellationToken, string qaEndReason = null, int qaRequestedCount = 0);

		Task<ReportStatusResponse> GetReportAsync(string sessionId, string token, CancellationToken cancellationToken);
	}
}

namespace Rehear.Evc.Contracts
{
	public enum EvcErrorKind
	{
		Unknown,
		Cancelled,
		Timeout,
		Unauthorized,
		NotFound,
		Conflict,
		PayloadTooLarge,
		UnsupportedMediaType,
		Validation,
		RateLimited,
		ProviderUnavailable,
		ServerError,
		Network,
		InvalidResponse
	}
}

namespace Rehear.Evc.Contracts
{
	public sealed class EvcApiException : Exception
	{
		public EvcErrorKind Kind { get; }

		public string ErrorCode { get; }

		public long HttpStatus { get; }

		public bool IsTransient => Kind == EvcErrorKind.Timeout || Kind == EvcErrorKind.RateLimited || Kind == EvcErrorKind.ProviderUnavailable || Kind == EvcErrorKind.ServerError || Kind == EvcErrorKind.Network;

		public EvcApiException(EvcErrorKind kind, string errorCode, long httpStatus, string safeMessage, Exception innerException = null)
			: base(safeMessage, innerException)
		{
			Kind = kind;
			ErrorCode = errorCode ?? string.Empty;
			HttpStatus = httpStatus;
		}
	}
}

namespace Rehear.Evc.Contracts
{
	public static class EvcContractRules
	{
		public const int AudienceCount = 6;

		public const int StudyAudienceCount = 10;

		public static readonly string[] RequiredAudienceIds = new string[6] { "audience_01", "audience_02", "audience_03", "audience_04", "audience_05", "audience_06" };

		public static bool IsUtterancePosition(string value)
		{
			int result;
			switch (value)
			{
			default:
				result = ((value == "slide_transition") ? 1 : 0);
				break;
			case "during_speech":
			case "utterance_boundary":
			case "silence_or_pause":
				result = 1;
				break;
			}
			return (byte)result != 0;
		}

		public static bool IsLayer(string value)
		{
			return value == "Face" || value == "Body" || value == "GazeHead";
		}

		public static bool IsBlendMode(string value)
		{
			return value == "override" || value == "additive";
		}

		public static IReadOnlyList<string> ValidateAudienceSet(AudienceDto[] audiences, int expectedCount = 6)
		{
			List<string> list = new List<string>();
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			if (audiences == null || audiences.Length != expectedCount)
			{
				list.Add($"audiences must contain exactly {expectedCount} entries.");
				return list;
			}
			for (int i = 0; i < audiences.Length; i++)
			{
				string text = audiences[i]?.AgentId;
				if (string.IsNullOrWhiteSpace(text) || !hashSet.Add(text))
				{
					list.Add("audiences contains a missing or duplicate agent id.");
				}
			}
			for (int j = 1; j <= expectedCount; j++)
			{
				string text2 = "audience_" + j.ToString("D2", CultureInfo.InvariantCulture);
				if (!hashSet.Contains(text2))
				{
					list.Add("audiences is missing " + text2 + ".");
				}
			}
			return list;
		}
	}
}

namespace Rehear.Evc.Contracts
{
	[Serializable]
	public sealed class AudiencePlacement
	{
		public string seat_id;
		public string character_name;
		public string conversation_partner_id;
		public string agent_id;

		public string row;

		public string seat;

		public bool has_laptop;
	}
}
