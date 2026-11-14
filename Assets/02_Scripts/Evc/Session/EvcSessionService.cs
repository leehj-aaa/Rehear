using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;

namespace Rehear.Evc.Session
{
    public sealed class EvcSessionService
    {
        private readonly IEvcApiClient apiClient;
        private readonly PresentationSessionContext context;
        private int expectedAudienceCount = EvcContractRules.AudienceCount;

        public EvcSessionService(IEvcApiClient apiClient, PresentationSessionContext context)
        {
            this.apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
            this.context = context ?? throw new ArgumentNullException(nameof(context));
        }

        public async Task<SmartStartResponse> StartAsync(
            BinaryFileDto optionalSlideFile,
            int? seed,
            CancellationToken cancellationToken,
            bool linkPresentationPin = true,
            int audienceCount = EvcContractRules.AudienceCount)
        {
            var presentation = context.Presentation;
            if (presentation == null)
                throw new InvalidOperationException("Presentation context is not ready.");

            var request = new StartSessionRequest
            {
                presentation_title = presentation.presentation_title,
                topic_interest = NormalizeProfileLevel(presentation.page_3?.audience_interest),
                prior_knowledge = NormalizeProfileLevel(presentation.page_3?.audience_expertise),
                audience_count = audienceCount,
                pre_session_pin = linkPresentationPin ? presentation.pin : null,
                seed = seed,
                slide_file = optionalSlideFile
            };

#if UNITY_EDITOR
            // Read the PIN presentation normally, but never claim its production
            // session or persist a recording rehearsal to the production website.
            if (Rehear.Evc.Config.EvcEnvironmentConfig.UseLocalRecordingServer)
                request.pre_session_pin = null;
#endif
            var response = await apiClient.StartSessionAsync(request, cancellationToken);
            ValidateResponse(response, audienceCount);
            if (audienceCount == EvcContractRules.StudyAudienceCount && seed.HasValue && response.seed != seed.Value)
                throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_study_audience_profiles", 200,
                    "실험 청중 배정 시드가 일치하지 않습니다.");
            context.ApplySmartStart(response);
            expectedAudienceCount = audienceCount;
            return response;
        }

        public async Task<SessionResponse> RestoreAsync(CancellationToken cancellationToken)
        {
            if (!context.HasEvcSession)
                throw new InvalidOperationException("There is no EVC session to restore.");

            var response = await apiClient.GetSessionAsync(
                context.SessionId,
                context.SessionToken,
                cancellationToken);
            var errors = EvcContractRules.ValidateAudienceSet(response?.audiences, expectedAudienceCount);
            if (response == null ||
                string.IsNullOrWhiteSpace(response.session_id) ||
                response.step < 0 ||
                response.slide_count < 0 ||
                errors.Count > 0)
                throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_session", 200, JoinErrors(errors));

            context.ApplyServerState(response);
            return response;
        }

        private static void ValidateResponse(SmartStartResponse response, int audienceCount)
        {
            if (response == null ||
                string.IsNullOrWhiteSpace(response.session_id) ||
                string.IsNullOrWhiteSpace(response.session_token) ||
                response.step != 0 ||
                response.slide_count < 0)
            {
                throw new EvcApiException(
                    EvcErrorKind.InvalidResponse,
                    "invalid_smart_start",
                    200,
                    "EVC smart-start 응답에 필수 세션 정보가 없습니다.");
            }

            var errors = EvcContractRules.ValidateAudienceSet(response.audiences, audienceCount);
            if (errors.Count > 0)
            {
                throw new EvcApiException(
                    EvcErrorKind.InvalidResponse,
                    audienceCount == EvcContractRules.StudyAudienceCount
                        ? "invalid_study_audience_profiles" : "invalid_audiences",
                    200,
                    JoinErrors(errors));
            }
            if (audienceCount == EvcContractRules.StudyAudienceCount &&
                (response.audiences.Any(a => a.profile == null ||
                    !(a.profile.topic_interest > 0f && a.profile.topic_interest < 1f) ||
                    !(a.profile.prior_knowledge > 0f && a.profile.prior_knowledge < 1f)) ||
                 response.audiences.Select(a => a.profile.topic_interest).Distinct().Count() != audienceCount ||
                 response.audiences.Select(a => a.profile.prior_knowledge).Distinct().Count() != audienceCount))
            {
                throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_study_audience_profiles", 200,
                    "실험 청중 10명의 개별 관심도와 배경지식이 필요합니다.");
            }
        }

        private static string NormalizeProfileLevel(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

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
            return errors == null || errors.Count == 0
                ? "EVC session response is invalid."
                : string.Join(" ", errors);
        }
    }
}
