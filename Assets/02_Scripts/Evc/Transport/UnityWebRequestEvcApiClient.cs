using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Data;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;
using UnityEngine.Networking;
using UnityEngine;

namespace Rehear.Evc.Transport
{
	public sealed class UnityWebRequestEvcApiClient : IEvcApiClient, IAudienceReactionClient, IEvcTranscriptionPreparer
	{
		[Serializable]
		private sealed class StudyFinishRequest
		{
			public string folder;

			public string condition;

			public string subtopic;

			public int round;

			public int planned_seconds;
		}

		[Serializable]
		private sealed class StudyFinishReceipt
		{
			public string status;
		}

		[Serializable]
		private sealed class ErrorEnvelope
		{
			public string code;

			public ErrorDetail detail;
		}

		[Serializable]
		private sealed class ErrorDetail
		{
			public string code;

			public string error_code;
		}

		private const string SessionTokenHeader = "X-EVC-Session-Token";

		private readonly EvcEnvironmentConfig config;

		public bool CanPrepareTranscription { get; private set; }

		internal bool CanStreamTranscription { get; private set; }

		internal bool PrepareLiveReplyDrafts { get; set; }

		internal Func<string> LiveReplyVoiceHint { get; set; }

		public UnityWebRequestEvcApiClient(EvcEnvironmentConfig config)
		{
			if (!(config != null))
			{
				throw new ArgumentNullException("config");
			}
			this.config = config;
			if (!config.TryValidate(out var error))
			{
				throw new ArgumentException(error, "config");
			}
		}

		internal static async Task PrepareStudyDeckAsync(Uri localServer, BinaryFileDto deck, CancellationToken cancellationToken)
		{
			string endpoint = new Uri(localServer, "/odi/xreal_rehear/evc/prepare-study-slides").AbsoluteUri;
			using var request = UnityWebRequest.Post(endpoint, new List<IMultipartFormSection>
			{
				new MultipartFormFileSection("slide_file", deck.bytes, deck.file_name, deck.mime_type)
			});
			request.timeout = 25;
			request.redirectLimit = 0;
			await SendAsync(request, cancellationToken);
		}

		public async Task<SmartStartResponse> StartSessionAsync(StartSessionRequest request, CancellationToken cancellationToken)
		{
			ValidateStartRequest(request);
			List<IMultipartFormSection> sections = new List<IMultipartFormSection> { Field("presentation_title", request.presentation_title) };
			AddOptionalField(sections, "topic_interest", request.topic_interest);
			sections.Add(Field("independent_reactions", "true"));
			AddOptionalField(sections, "prior_knowledge", request.prior_knowledge);
			sections.Add(Field("audience_count", request.audience_count.ToString(CultureInfo.InvariantCulture)));
			if (request.expected_slide_count > 0) sections.Add(Field("expected_slide_count", request.expected_slide_count.ToString(CultureInfo.InvariantCulture)));
			if (!string.IsNullOrEmpty(request.pre_session_pin) && !string.IsNullOrEmpty(request.file_bundle_id))
			{
				sections.Add(Field("file_bundle_id", request.file_bundle_id));
				sections.Add(Field("planned_seconds", request.planned_seconds.ToString(CultureInfo.InvariantCulture)));
				sections.Add(Field("qa_requested_count", request.qa_requested_count.ToString(CultureInfo.InvariantCulture)));
				if (!string.IsNullOrEmpty(request.speech_language)) sections.Add(Field("speech_language", request.speech_language));
			}
			AddOptionalField(sections, "pre_session_pin", request.pre_session_pin);
			if (request.seed.HasValue)
			{
				sections.Add(Field("seed", request.seed.Value.ToString(CultureInfo.InvariantCulture)));
			}
			AudiencePlacement[] layout = request.audience_layout;
			if (layout != null && layout.Length > 0)
			{
				sections.Add(Field("audience_layout", "[" + string.Join(",", Array.ConvertAll(layout, (AudiencePlacement seat) => JsonUtility.ToJson(seat))) + "]"));
			}
			if (request.slide_file != null && request.slide_file.IsValid)
			{
				sections.Add(new MultipartFormFileSection("slide_file", request.slide_file.bytes, request.slide_file.file_name, request.slide_file.mime_type));
			}
			using UnityWebRequest webRequest = UnityWebRequest.Post(config.BuildApiUrl("/smart-start"), sections);
			Configure(webRequest, null);
			SmartStartResponse response = await SendAndReadAsync<SmartStartResponse>(webRequest, cancellationToken);
			response.visual_slide_flags = webRequest.GetResponseHeader("X-Rehear-Visual-Slides");
			response.image_led_slide_flags = webRequest.GetResponseHeader("X-Rehear-Image-Led-Slides");
			CanPrepareTranscription = EvcEnvironmentConfig.UseLocalRecordingServer && webRequest.GetResponseHeader("X-Rehear-Prepare-Transcription") == "1";
			CanStreamTranscription = EvcEnvironmentConfig.UseLocalRecordingServer && new Uri(config.ServerBaseUrl).IsLoopback && webRequest.GetResponseHeader("X-Rehear-Stream-Transcription") == "1";
			string settings = webRequest.GetResponseHeader("X-Rehear-Study-Settings");
			if (!string.IsNullOrWhiteSpace(settings))
			{
				try
				{
					response.study_settings = JsonUtility.FromJson<StudyServerSettings>(settings);
				}
				catch (ArgumentException)
				{
					Debug.LogWarning("[Study] Server settings could not be read.");
				}
			}
			return response;
		}

		internal UnityWebRequest CreateLiveReplyRequest(string sessionId, string token, string requestId, string actor, string language, DownloadHandler download, bool clarification, int? budgetMs)
		{
			string text = (clarification ? "live-clarification" : "live-audience-reply");
			string text2 = "/sessions/" + Uri.EscapeDataString(sessionId) + "/" + text + "/" + Uri.EscapeDataString(requestId) + "?actor=" + Uri.EscapeDataString(actor) + "&language=" + Uri.EscapeDataString(language);
			if (budgetMs.HasValue)
			{
				text2 = text2 + "&budget_ms=" + budgetMs.Value.ToString(CultureInfo.InvariantCulture);
			}
			return CreateAudienceAudioRequest(config.BuildApiUrl(text2), token, download);
		}

		internal UnityWebRequest CreateClarificationReviewRequest(string sessionId, string token, string requestId, string through, double after, bool voiceAck, DownloadHandler download)
		{
			string text = after.ToString("R", CultureInfo.InvariantCulture);
			string url = config.BuildApiUrl("/sessions/" + Uri.EscapeDataString(sessionId) + "/live-clarification/" + Uri.EscapeDataString(requestId) + "/review?through=" + Uri.EscapeDataString(through) + "&after=" + text + "&voice_ack=" + (voiceAck ? "true" : "false"));
			return CreateAudienceAudioRequest(url, token, download);
		}

		private UnityWebRequest CreateAudienceAudioRequest(string url, string token, DownloadHandler download)
		{
			UnityWebRequest unityWebRequest = new UnityWebRequest(url, "POST", download, null);
			Configure(unityWebRequest, token);
			unityWebRequest.timeout = 5;
			unityWebRequest.redirectLimit = 0;
			return unityWebRequest;
		}

		internal LiveSegmentTranscription OpenTranscriptionStream(string sessionId, string token, int sampleRate, string language, Action<bool> hesitationChanged = null, bool predictBoundary = false)
		{
			string text = Guid.NewGuid().ToString("D");
			UriBuilder uriBuilder = new UriBuilder(config.BuildApiUrl("/sessions/" + sessionId + "/stream-transcription"));
			uriBuilder.Scheme = ((uriBuilder.Scheme == "https") ? "wss" : "ws");
			uriBuilder.Query = "request_id=" + text + "&rate=" + sampleRate.ToString(CultureInfo.InvariantCulture) + "&language=" + Uri.EscapeDataString(string.IsNullOrWhiteSpace(language) ? "ko-KR" : language) + ((hesitationChanged == null) ? "" : "&live_hesitation=true") + (predictBoundary ? "&live_boundary=true" : "");
			return new LiveSegmentTranscription(uriBuilder.Uri, token, text, hesitationChanged);
		}

		public async Task PrepareTranscriptionAsync(string sessionId, string sessionToken, string requestId, BinaryFileDto audio, string language, CancellationToken cancellationToken)
		{
			using UnityWebRequest request = UnityWebRequest.Post(multipartFormSections: new List<IMultipartFormSection>
			{
				Field("session_id", sessionId),
				Field("request_id", requestId),
				Field("language", language),
				new MultipartFormFileSection("audio", audio.bytes, audio.file_name, audio.mime_type)
			}, uri: config.BuildApiUrl("/prepare-transcription"));
			Configure(request, sessionToken);
			await SendAsync(request, cancellationToken);
		}

		public async Task<EvcUpdateResponse> SendSegmentAsync(EvcSegmentRequest request, CancellationToken cancellationToken)
		{
			ValidateSegmentRequest(request);
			List<IMultipartFormSection> sections = new List<IMultipartFormSection>
			{
				Field("session_id", request.session_id),
				Field("request_id", request.request_id),
				Field("expected_step", request.expected_step.ToString(CultureInfo.InvariantCulture)),
				Field("client_time_s", request.client_time_s.ToString("R", CultureInfo.InvariantCulture)),
				Field("current_slide_index", Math.Max(0, request.current_slide_index).ToString(CultureInfo.InvariantCulture)),
				Field("language", string.IsNullOrWhiteSpace(request.language) ? "ko-KR" : request.language)
			};
			if (request.quiet_seconds > 0f)
			{
				sections.Add(Field("quiet_seconds", request.quiet_seconds.ToString("R", CultureInfo.InvariantCulture)));
			}
			else
			{
				sections.Add(new MultipartFormFileSection("audio", request.audio.bytes, request.audio.file_name, request.audio.mime_type));
			}
			AddOptionalField(sections, "utterance_position", request.utterance_position);
			float? gaze_delivery_score = request.gaze_delivery_score;
			float gaze = default;
			int num;
			if (gaze_delivery_score.HasValue)
			{
				gaze = gaze_delivery_score.GetValueOrDefault();
				num = 1;
			}
			else
			{
				num = 0;
			}
			if (num != 0)
			{
				sections.Add(Field("gaze_delivery_score", gaze.ToString("R", CultureInfo.InvariantCulture)));
			}
			if (request.audience_gaze_ratio.HasValue)
			{
				float ratio = request.audience_gaze_ratio.Value;
				if (!float.IsFinite(ratio) || ratio < 0f || ratio > 1f)
					throw new ArgumentOutOfRangeException("request", "Audience gaze ratio must be within [0, 1].");
				sections.Add(Field("audience_gaze_ratio", ratio.ToString("R", CultureInfo.InvariantCulture)));
			}
			using UnityWebRequest webRequest = UnityWebRequest.Post(config.BuildApiUrl("/update"), sections);
			Configure(webRequest, request.session_token);
			if (PrepareLiveReplyDrafts && request.quiet_seconds == 0f)
			{
				webRequest.SetRequestHeader("X-Rehear-Prepare-Live-Reply", "1");
				string actor = LiveReplyVoiceHint?.Invoke();
				if (!string.IsNullOrEmpty(actor))
				{
					webRequest.SetRequestHeader("X-Rehear-Live-Reply-Actor", actor);
				}
			}
			EvcUpdateResponse response = await SendAndReadAsync<EvcUpdateResponse>(webRequest, cancellationToken);
			if (response.commands == null)
			{
				response.commands = Array.Empty<UnityCommandDto>();
			}
			return response;
		}

		public async Task<AudienceReactionResponse> PollReactionsAsync(string sessionId, string token, AudienceReactionRequest request, CancellationToken cancellationToken)
		{
			ValidateProtectedRequest(sessionId, token);
			using UnityWebRequest webRequest = CreateJsonPost(config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId) + "/reactions"), JsonUtility.ToJson(request));
			Configure(webRequest, token);
			webRequest.timeout = 8;
			return await SendAndReadAsync<AudienceReactionResponse>(webRequest, cancellationToken);
		}

		public async Task<SessionResponse> GetSessionAsync(string sessionId, string token, CancellationToken cancellationToken)
		{
			ValidateProtectedRequest(sessionId, token);
			using UnityWebRequest webRequest = UnityWebRequest.Get(config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId)));
			Configure(webRequest, token);
			return await SendAndReadAsync<SessionResponse>(webRequest, cancellationToken);
		}

		public async Task<QuestionListResponse> GenerateQuestionsAsync(string sessionId, string token, string requestId, int count, CancellationToken cancellationToken)
		{
			ValidateProtectedRequest(sessionId, token);
			if (string.IsNullOrWhiteSpace(requestId))
			{
				throw new ArgumentException("Question request id is required.", "requestId");
			}
			if (count < 1 || count > 5)
			{
				throw new ArgumentOutOfRangeException("count", "Question count must be between 1 and 5.");
			}
			using UnityWebRequest webRequest = CreateJsonPost(body: JsonUtility.ToJson(new QuestionGenerationRequest
			{
				request_id = requestId,
				question_count = count
			}), url: config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId) + "/questions/generate"));
			Configure(webRequest, token);
			return await SendAndReadAsync<QuestionListResponse>(webRequest, cancellationToken);
		}

		public async Task<QuestionListResponse> GetQuestionsAsync(string sessionId, string token, CancellationToken cancellationToken)
		{
			ValidateProtectedRequest(sessionId, token);
			using UnityWebRequest webRequest = UnityWebRequest.Get(config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId) + "/questions"));
			Configure(webRequest, token);
			return await SendAndReadAsync<QuestionListResponse>(webRequest, cancellationToken);
		}

		internal async Task SaveStudyReportJobAsync(string sessionId, string token, StudyRecorder study, CancellationToken cancellationToken)
		{
			if (!EvcEnvironmentConfig.UseLocalRecordingServer || !new Uri(config.ServerBaseUrl).IsLoopback)
			{
				throw new InvalidOperationException("Deferred study reports require the local recording server.");
			}
			using UnityWebRequest request = CreateJsonPost(body: JsonUtility.ToJson(new StudyFinishRequest
			{
				folder = study.Folder,
				round = study.Round,
				condition = study.Condition,
				subtopic = study.Subtopic,
				planned_seconds = study.DurationSeconds
			}), url: config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId) + "/study-finish"));
			Configure(request, token);
			if ((await SendAndReadAsync<StudyFinishReceipt>(request, cancellationToken)).status != "saved")
			{
				throw new InvalidOperationException("The study report evidence was not acknowledged.");
			}
		}

		public async Task<ReportFinishResponse> FinishSessionAsync(string sessionId, string token, string requestId, int plannedSeconds, int qaSeconds, CancellationToken cancellationToken, string qaEndReason = null, int qaRequestedCount = 0)
		{
			ValidateProtectedRequest(sessionId, token);
			if (!Guid.TryParseExact(requestId, "D", out var _))
			{
				throw new ArgumentException("Finish request id must be a UUID.", "requestId");
			}
			ValidateReportSeconds(plannedSeconds, "plannedSeconds");
			ValidateReportSeconds(qaSeconds, "qaSeconds");
			using UnityWebRequest webRequest = CreateJsonPost(body: JsonUtility.ToJson(new ReportFinishRequest
			{
				request_id = requestId,
				planned_seconds = plannedSeconds,
				qa_seconds = qaSeconds,
				qa_end_reason = qaEndReason ?? string.Empty,
				qa_requested_count = qaRequestedCount
			}), url: config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId) + "/finish"));
			Configure(webRequest, token);
			ReportFinishResponse response = await SendAndReadAsync<ReportFinishResponse>(webRequest, cancellationToken);
			ValidateFinishResponse(response, sessionId);
			return response;
		}

		public async Task<ReportStatusResponse> GetReportAsync(string sessionId, string token, CancellationToken cancellationToken)
		{
			ValidateProtectedRequest(sessionId, token);
			using UnityWebRequest webRequest = UnityWebRequest.Get(config.BuildApiUrl("/sessions/" + UnityWebRequest.EscapeURL(sessionId) + "/report"));
			Configure(webRequest, token);
			ReportStatusResponse response = await SendAndReadAsync<ReportStatusResponse>(webRequest, cancellationToken);
			ValidateReportStatusResponse(response, sessionId);
			return response;
		}

		private static UnityWebRequest CreateJsonPost(string url, string body)
		{
			UnityWebRequest unityWebRequest = new UnityWebRequest(url, "POST")
			{
				uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body)),
				downloadHandler = new DownloadHandlerBuffer()
			};
			unityWebRequest.SetRequestHeader("Content-Type", "application/json");
			return unityWebRequest;
		}

		private void Configure(UnityWebRequest request, string token)
		{
			request.timeout = config.TimeoutSeconds;
			if (request.downloadHandler == null)
			{
				request.downloadHandler = new DownloadHandlerBuffer();
			}
			if (!string.IsNullOrWhiteSpace(token))
			{
				request.SetRequestHeader("X-EVC-Session-Token", token);
			}
		}

		private static async Task SendAsync(UnityWebRequest request, CancellationToken cancellationToken)
		{
			using (cancellationToken.Register(request.Abort))
			{
				UnityWebRequestAsyncOperation operation = request.SendWebRequest();
				while (!operation.isDone)
				{
					cancellationToken.ThrowIfCancellationRequested();
					await Task.Yield();
				}
			}
			cancellationToken.ThrowIfCancellationRequested();
			if (request.result != UnityWebRequest.Result.Success)
			{
				throw CreateException(request);
			}
		}

		private static async Task<T> SendAndReadAsync<T>(UnityWebRequest request, CancellationToken cancellationToken) where T : class
		{
			await SendAsync(request, cancellationToken);
			string body = request.downloadHandler?.text;
			if (string.IsNullOrWhiteSpace(body))
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "empty_response", request.responseCode, "EVC 서버가 빈 응답을 반환했습니다.");
			}
			try
			{
				T result = JsonUtility.FromJson<T>(body);
				if (result == null)
				{
					throw new InvalidOperationException("JSON deserializer returned null.");
				}
				return result;
			}
			catch (Exception innerException)
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_json", request.responseCode, "EVC 서버 응답 형식이 올바르지 않습니다.", innerException);
			}
		}

		private static EvcApiException CreateException(UnityWebRequest request)
		{
			string errorCode = ReadSafeErrorCode(request.downloadHandler?.text);
			long responseCode = request.responseCode;
			bool flag = !string.IsNullOrWhiteSpace(request.error) && request.error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0;
			if (flag)
			{
				errorCode = "timeout";
			}
			EvcErrorKind evcErrorKind = EvcErrorMapper.Map(responseCode, request.result == UnityWebRequest.Result.ConnectionError, flag);
			string safeMessage = ((evcErrorKind == EvcErrorKind.Timeout) ? "EVC 요청 시간이 초과되었습니다." : "EVC 요청을 처리하지 못했습니다.");
			return new EvcApiException(evcErrorKind, errorCode, responseCode, safeMessage);
		}

		private static string ReadSafeErrorCode(string body)
		{
			if (string.IsNullOrWhiteSpace(body))
			{
				return string.Empty;
			}
			try
			{
				ErrorEnvelope errorEnvelope = JsonUtility.FromJson<ErrorEnvelope>(body);
				if (!string.IsNullOrWhiteSpace(errorEnvelope?.detail?.code))
				{
					return errorEnvelope.detail.code;
				}
				if (!string.IsNullOrWhiteSpace(errorEnvelope?.detail?.error_code))
				{
					return errorEnvelope.detail.error_code;
				}
				if (!string.IsNullOrWhiteSpace(errorEnvelope?.code))
				{
					return errorEnvelope.code;
				}
			}
			catch
			{
			}
			return string.Empty;
		}

		private static MultipartFormDataSection Field(string name, string value)
		{
			return new MultipartFormDataSection(name, value ?? string.Empty);
		}

		private static void AddOptionalField(List<IMultipartFormSection> sections, string name, string value)
		{
			if (!string.IsNullOrWhiteSpace(value))
			{
				sections.Add(Field(name, value));
			}
		}

		private static void ValidateStartRequest(StartSessionRequest request)
		{
			if (request == null)
			{
				throw new ArgumentNullException("request");
			}
			if (string.IsNullOrWhiteSpace(request.presentation_title) || request.presentation_title.Length > 200)
			{
				throw new ArgumentException("Presentation title must contain 1-200 characters.", "request");
			}
			if (!string.IsNullOrWhiteSpace(request.pre_session_pin) && !PresentationDataValidator.IsFourDigitPin(request.pre_session_pin))
			{
				throw new ArgumentException("Pre-session PIN must contain four characters.", "request");
			}
		}

		private static void ValidateSegmentRequest(EvcSegmentRequest request)
		{
			if (request == null)
			{
				throw new ArgumentNullException("request");
			}
			ValidateProtectedRequest(request.session_id, request.session_token);
			if (string.IsNullOrWhiteSpace(request.request_id))
			{
				throw new ArgumentException("Segment request id is required.", "request");
			}
			if (request.expected_step < 0 || request.client_time_s < 0.0)
			{
				throw new ArgumentOutOfRangeException("request", "Step and client time cannot be negative.");
			}
			if (request.quiet_seconds <= 0f && (request.audio == null || !request.audio.IsValid))
			{
				throw new ArgumentException("Segment requires valid audio or measured quiet time.", "request");
			}
			float? gaze_delivery_score = request.gaze_delivery_score;
			if (gaze_delivery_score.HasValue)
			{
				float valueOrDefault = gaze_delivery_score.GetValueOrDefault();
				if (!float.IsFinite(valueOrDefault) || valueOrDefault < -1f || valueOrDefault > 1f)
				{
					throw new ArgumentOutOfRangeException("request", "Gaze delivery score must be within [-1, 1].");
				}
			}
			if (!string.IsNullOrWhiteSpace(request.utterance_position) && !EvcContractRules.IsUtterancePosition(request.utterance_position))
			{
				throw new ArgumentException("Unsupported utterance position.", "request");
			}
		}

		private static void ValidateProtectedRequest(string sessionId, string token)
		{
			if (string.IsNullOrWhiteSpace(sessionId))
			{
				throw new ArgumentException("Session id is required.", "sessionId");
			}
			if (string.IsNullOrWhiteSpace(token))
			{
				throw new ArgumentException("Session token is required.", "token");
			}
		}

		private static void ValidateReportSeconds(int value, string parameterName)
		{
			if (value < 0 || value > 86400)
			{
				throw new ArgumentOutOfRangeException(parameterName, "Report seconds must be between 0 and 86400.");
			}
		}

		private static void ValidateFinishResponse(ReportFinishResponse response, string expectedSessionId)
		{
			if (response == null || response.session_id != expectedSessionId || response.status != "ready" || string.IsNullOrWhiteSpace(response.generated_at) || !IsValidReport(response.report))
			{
				throw InvalidReportResponse();
			}
		}

		private static void ValidateReportStatusResponse(ReportStatusResponse response, string expectedSessionId)
		{
			if (response == null || response.session_id != expectedSessionId || (response.status != "not_started" && response.status != "generating" && response.status != "ready" && response.status != "failed") || (response.status == "ready" && !IsValidReport(response.report)))
			{
				throw InvalidReportResponse();
			}
		}

		internal static bool IsValidReport(ReportFeedback report)
		{
			return report != null && report.generation != null && !string.IsNullOrWhiteSpace(report.generation.generated_at) && !string.IsNullOrWhiteSpace(report.generation.generator) && report.score != null && !string.IsNullOrWhiteSpace(report.score.grade) && report.duration != null && report.score_card?.scores != null && report.score_card.descriptions != null && report.score_card.descriptions.engagement != null && report.score_card.descriptions.clarity != null && report.score_card.descriptions.credibility != null && report.detail_analysis?.content_analysis != null && report.detail_analysis.delivery_analysis != null && report.audience_analysis != null && report.ai_insight != null && report.ai_insight.title != null && report.ai_insight.description != null;
		}

		private static EvcApiException InvalidReportResponse()
		{
			return new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_report", 200L, "EVC 보고서 응답의 필수값이 올바르지 않습니다.");
		}
	}
}
