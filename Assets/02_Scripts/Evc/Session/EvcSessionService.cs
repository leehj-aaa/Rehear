using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Data;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;

namespace Rehear.Evc.Session
{
	public sealed class EvcSessionService
	{
		private readonly IEvcApiClient apiClient;

		private readonly PresentationSessionContext context;

		private int expectedAudienceCount = 6;

		public EvcSessionService(IEvcApiClient apiClient, PresentationSessionContext context)
		{
			this.apiClient = apiClient ?? throw new ArgumentNullException("apiClient");
			this.context = context ?? throw new ArgumentNullException("context");
		}

		public async Task<SmartStartResponse> StartAsync(BinaryFileDto optionalSlideFile, int? seed, CancellationToken cancellationToken, bool linkPresentationPin = true, int audienceCount = 6, AudiencePlacement[] audienceLayout = null)
		{
			PresentationDataDto presentation = context.Presentation;
			if (presentation == null)
			{
				throw new InvalidOperationException("Presentation context is not ready.");
			}
			StartSessionRequest request = new StartSessionRequest
			{
				presentation_title = presentation.presentation_title,
				topic_interest = NormalizeProfileLevel(presentation.page_3?.audience_interest),
				prior_knowledge = NormalizeProfileLevel(presentation.page_3?.audience_expertise),
				audience_count = audienceCount,
				pre_session_pin = (linkPresentationPin ? presentation.pin : null),
				seed = seed,
				slide_file = optionalSlideFile,
				audience_layout = audienceLayout,
				expected_slide_count = linkPresentationPin && !presentation.is_demo_fallback ? presentation.page_2?.slide_image?.image_urls?.Length ?? 0 : 0
			};
			if (linkPresentationPin && !presentation.is_demo_fallback && !string.IsNullOrEmpty(presentation.file_bundle_id))
			{
				request.file_bundle_id = presentation.file_bundle_id;
				request.planned_seconds = PresentationTiming.ResolveSeconds(presentation.page_1.duration_minutes, presentation.page_1.duration_seconds);
				request.qa_requested_count = presentation.page_1.qa_count;
				request.speech_language = PresentationLanguage.Resolve(presentation.page_1.used_language);
			}
			if (EvcEnvironmentConfig.UseLocalRecordingServer)
			{
				request.pre_session_pin = null;
				request.expected_slide_count = 0;
			}
			SmartStartResponse response = await apiClient.StartSessionAsync(request, cancellationToken);
			ValidateResponse(response, audienceCount);
			if (!string.IsNullOrEmpty(request.speech_language) && response.speech_language != request.speech_language)
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_speech_language", 200L, "발표 언어가 웹에서 설정한 언어와 다릅니다.");
			if (request.expected_slide_count > 0 && response.slide_count != request.expected_slide_count)
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "study_slide_count_mismatch", 200L, "평가 서버의 PDF 쪽수가 발표 자료와 다릅니다.");
			if (linkPresentationPin && presentation.page_1 != null && response.planned_seconds > 0 &&
				(response.planned_seconds != PresentationTiming.ResolveSeconds(presentation.page_1.duration_minutes, presentation.page_1.duration_seconds) ||
				response.qa_requested_count != presentation.page_1.qa_count))
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_presentation_settings", 200L, "웹에서 설정한 발표 시간이나 질문 개수가 일치하지 않습니다.");
			if (audienceCount == 10 && seed.HasValue && response.seed != seed.Value)
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_study_audience_profiles", 200L, "실험 청중 배정 시드가 일치하지 않습니다.");
			}
			context.ApplySmartStart(response);
			expectedAudienceCount = audienceCount;
			return response;
		}

		public async Task<SessionResponse> RestoreAsync(CancellationToken cancellationToken)
		{
			if (!context.HasEvcSession)
			{
				throw new InvalidOperationException("There is no EVC session to restore.");
			}
			SessionResponse response = await apiClient.GetSessionAsync(context.SessionId, context.SessionToken, cancellationToken);
			IReadOnlyList<string> errors = EvcContractRules.ValidateAudienceSet(response?.audiences, expectedAudienceCount);
			if (response == null || string.IsNullOrWhiteSpace(response.session_id) || response.step < 0 || response.slide_count < 0 || errors.Count > 0)
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_session", 200L, JoinErrors(errors));
			}
			context.ApplyServerState(response);
			return response;
		}

		private static void ValidateResponse(SmartStartResponse response, int audienceCount)
		{
			if (response == null || string.IsNullOrWhiteSpace(response.session_id) || string.IsNullOrWhiteSpace(response.session_token) || response.step != 0 || response.slide_count < 0)
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_smart_start", 200L, "EVC smart-start 응답에 필수 세션 정보가 없습니다.");
			}
			IReadOnlyList<string> readOnlyList = EvcContractRules.ValidateAudienceSet(response.audiences, audienceCount);
			if (readOnlyList.Count > 0)
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, (audienceCount == 10) ? "invalid_study_audience_profiles" : "invalid_audiences", 200L, JoinErrors(readOnlyList));
			}
			if (audienceCount == 10 && (response.audiences.Any((AudienceDto a) => a.profile == null || !(a.profile.topic_interest > 0f) || !(a.profile.topic_interest < 1f) || !(a.profile.prior_knowledge > 0f) || !(a.profile.prior_knowledge < 1f)) || response.audiences.Select((AudienceDto a) => a.profile.topic_interest).Distinct().Count() != audienceCount || response.audiences.Select((AudienceDto a) => a.profile.prior_knowledge).Distinct().Count() != audienceCount))
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_study_audience_profiles", 200L, "실험 청중 10명의 개별 관심도와 배경지식이 필요합니다.");
			}
		}

		private static string NormalizeProfileLevel(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return null;
			}
			switch (value.Trim().ToLowerInvariant())
			{
			case "low":
			case "낮음":
			case "0.25":
				return "low";
			case "middle":
			case "medium":
			case "보통":
			case "중간":
			case "0.5":
				return "middle";
			case "high":
			case "높음":
			case "0.75":
				return "high";
			default:
				return null;
			}
		}

		private static string JoinErrors(IReadOnlyList<string> errors)
		{
			return (errors == null || errors.Count == 0) ? "EVC session response is invalid." : string.Join(" ", errors);
		}
	}
}
