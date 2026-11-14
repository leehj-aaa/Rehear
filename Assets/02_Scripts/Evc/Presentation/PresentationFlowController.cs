using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Audio;
using Rehear.Evc.Audience;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Questions;
using Rehear.Evc.Session;
using Rehear.Evc.Transport;
using Rehear.Evc.Update;
using Rehear.Evc.Report;
using UnityEngine;

namespace Rehear.Evc.Presentation
{
    public enum PresentationFlowState
    {
        Idle,
        Starting,
        Running,
        Paused,
        Finishing,
        QuestionsReady,
        Failed,
        Stopped
    }

    public sealed class PresentationFlowController : MonoBehaviour
    {
        [SerializeField] private EvcEnvironmentConfig environmentConfig;
        [SerializeField] private AudioSegmentCapture audioCapture;
        [SerializeField] private AudienceReactionCoordinator audienceCoordinator;
        [SerializeField] private bool useRandomAudienceReactions;
        [SerializeField] private bool autoStart;
        [SerializeField] private string language = "ko-KR";

        private readonly PresentationClock clock = new PresentationClock();
        private CancellationTokenSource lifetimeCancellation;
        private IEvcApiClient apiClient;
        private EvcSessionService sessionService;
        private EvcUpdateService updateService;
        private PresentationQuestionService questionService;
        private Task startTask;
        private int lastSlideIndex;
        private int pendingSlideTransition = -1;
        private bool presentationFinalizedForQuestions;
        private PresentationReportService reportService;
        private bool questionFlowStarted;
        private bool pausedByApplication;
        private CancellationTokenSource reactionCancellation;
        private StudyRecorder study;
        private const float QuietGraceSeconds = 4f;
        private float continuousQuietSeconds;
        private bool sendQuietEvidence;
        private int startAttempt;
        private int lastChangedSlide = -1;
        private double lastSlideChangeTime;
        

        public ReportFeedback CurrentReport { get; private set; }
        public event Action<PresentationFlowState, string> StateChanged;
        public event Action SlideTransitioned;
        public event Action HumorDetected;

        public PresentationFlowState State { get; private set; } = PresentationFlowState.Idle;
        public IPresentationClock Clock => clock;
        public bool UsesRandomAudienceReactions => useRandomAudienceReactions;
        public StudyRecorder Study => study;
        public bool StudyAudienceFinished { get; private set; }
        public float LocalMaxSegmentSeconds { get; private set; } = 4f;
        public bool UsesSpeechPauseSegmentation
        {
            get
            {
#if UNITY_EDITOR
                return EvcEnvironmentConfig.UseLocalRecordingServer;
#else
                return false;
#endif
            }
        }
        public bool HasSpeechPause => UsesSpeechPauseSegmentation && updateService?.PendingCount == 0 &&
            audioCapture != null && audioCapture.HasSpeechPause();
        public IReadOnlyList<GeneratedQuestion> Questions { get; private set; } = Array.Empty<GeneratedQuestion>();
        public bool CanRetryQuestions =>
                    questionFlowStarted &&
                    State == PresentationFlowState.Failed;

        private void Awake()
        {
            lifetimeCancellation = new CancellationTokenSource();
            if (audienceCoordinator != null)
                audienceCoordinator.SetClock(clock);
        }

        private void Start()
        {
            if (autoStart)
                _ = StartPresentationAsync();
        }

        public Task StartPresentationAsync()
        {
            if (startTask != null && !startTask.IsCompleted)
                return startTask;
            if (State == PresentationFlowState.Running || State == PresentationFlowState.Paused)
                return Task.CompletedTask;

            startTask = StartInternalAsync(lifetimeCancellation.Token);
            return startTask;
        }

        public void MarkSlideTransition(int slideIndex)
        {
            if (State != PresentationFlowState.Running || StudyAudienceFinished || clock.IsPaused) return;
            pendingSlideTransition = slideIndex;
            lastChangedSlide = slideIndex;
            lastSlideChangeTime = clock.ElapsedSeconds;
            if (!useRandomAudienceReactions) SlideTransitioned?.Invoke();
        }

        public void SubmitLocalReaction(UnityCommandDto command, string trigger)
        {
            if (useRandomAudienceReactions || audienceCoordinator == null ||
                StudyAudienceFinished || State != PresentationFlowState.Running || clock.IsPaused) return;
            var response = new AudienceReactionResponse
            {
                request_id = "local-" + Guid.NewGuid().ToString("N"),
                accepted_client_time_s = clock.ElapsedSeconds,
                commands = new[] { command },
                study_decision = new ReactionStudyDecision
                {
                    input_feature_code = trigger,
                    mapping_rule_id = new[] { command.action_id },
                    intended_trigger = trigger,
                    trigger_timestamp_sec = clock.ElapsedSeconds
                }
            };
            study?.RecordOpportunity(response, clock.ElapsedSeconds, replay: false);
            audienceCoordinator.HandleCommands(response.request_id, response.commands);
        }

        public async Task FlushSegmentAsync(
            string utterancePosition,
            int currentSlideIndex,
            CancellationToken cancellationToken)
        {
            if (State != PresentationFlowState.Running && State != PresentationFlowState.Paused)
                return;
            if (audioCapture == null || updateService == null)
                return;

            lastSlideIndex =
            NormalizeServerSlideIndex(
                currentSlideIndex
            );

            var audio = audioCapture.FlushSegment();
            string position = string.IsNullOrEmpty(utterancePosition)
                ? audioCapture.LastUtterancePosition : utterancePosition;
            if (audio != null && pendingSlideTransition == currentSlideIndex)
            {
                position = "slide_transition";
                pendingSlideTransition = -1;
            }
            study?.Record(new StudyEvent
            {
                event_type = "audio_capture", time_sec = clock.ElapsedSeconds, slide_index = currentSlideIndex,
                status = audio == null ? "no_segment" : "captured",
                reason = audio == null ? (audioCapture.LastQuietSegmentSeconds > 0f ? "silence" : null) : position
            });
            float quietEvidence = 0f;
            float capturedQuiet = audioCapture.LastQuietSegmentSeconds;
            if (sendQuietEvidence && State == PresentationFlowState.Running &&
                string.IsNullOrEmpty(utterancePosition) && capturedQuiet > 0f)
            {
                float remainingGrace = Mathf.Max(0f, QuietGraceSeconds - continuousQuietSeconds);
                continuousQuietSeconds += capturedQuiet;
                quietEvidence = Mathf.Clamp(capturedQuiet - remainingGrace, 0f, 30f);
                if (quietEvidence < .1f) quietEvidence = 0f;
            }
            else
            {
                continuousQuietSeconds = 0f;
            }
            if (audio == null && quietEvidence <= 0f)
                return;

            await updateService.EnqueueAsync(new AudioSegmentPayload
            {
                Audio = audio,
                ClientTimeSeconds = clock.ElapsedSeconds,
                StudySlideIndex = currentSlideIndex,
                SlideIndex = lastSlideIndex,
                UtterancePosition = quietEvidence > 0f ? "silence_or_pause" : position,
                QuietSeconds = quietEvidence,
                Language = language
            }, cancellationToken);
        }

        public Task PauseAsync(int currentSlideIndex, CancellationToken cancellationToken)
        {
            if (State != PresentationFlowState.Running)
                return Task.CompletedTask;

            cancellationToken.ThrowIfCancellationRequested();

            lastSlideIndex =
            NormalizeServerSlideIndex(
                currentSlideIndex
            );
            // Capture the valid remainder before stopping the microphone. The capture
            // policy still filters silence and segments below the minimum duration.
            continuousQuietSeconds = 0f;
            var pendingSegment = FlushSegmentAsync("utterance_boundary", currentSlideIndex, cancellationToken);
            audioCapture?.StopCapture();
            clock.Pause();
            SetState(PresentationFlowState.Paused, string.Empty);
            return pendingSegment;
        }

        public async Task ResumeAsync(CancellationToken cancellationToken)
        {
            if (State != PresentationFlowState.Paused)
                return;
            if (audioCapture != null && !await audioCapture.StartCaptureAsync(cancellationToken))
            {
                SetState(PresentationFlowState.Failed, "마이크 권한이 필요합니다.");
                return;
            }
            clock.Resume();
            SetState(PresentationFlowState.Running, string.Empty);
        }

        public async Task<IReadOnlyList<GeneratedQuestion>> EndPresentationAndLoadQuestionsAsync(
            int currentSlideIndex,
            CancellationToken cancellationToken)
        {
            if (State == PresentationFlowState.QuestionsReady)
                return Questions;
           var isActivePresentation =
                State == PresentationFlowState.Running ||
                State == PresentationFlowState.Paused;

            if (!isActivePresentation && !CanRetryQuestions)
            {
                throw new InvalidOperationException(
                    "Presentation is not active."
                );
            }

            questionFlowStarted = true;
            reactionCancellation?.Cancel();
            audienceCoordinator?.EnterQuestionPhase();
            try
            {
                audienceCoordinator?.SetQuestionGenerationWaiting(true);
                SetState(PresentationFlowState.Finishing, string.Empty);
                if (isActivePresentation)
                {
                    if (!presentationFinalizedForQuestions && audioCapture != null && updateService != null)
                    {
                        var finalAudio = audioCapture.FlushSegment();
                        audioCapture.StopCapture();
                        presentationFinalizedForQuestions = true;
                        if (finalAudio != null)
                            await updateService.EnqueueAsync(new AudioSegmentPayload {
                                Audio = finalAudio, ClientTimeSeconds = clock.ElapsedSeconds,
                                SlideIndex = NormalizeServerSlideIndex(currentSlideIndex),
                                UtterancePosition = "utterance_boundary", Language = language
                            }, cancellationToken);
                    }
                    audioCapture?.StopCapture();
                    presentationFinalizedForQuestions = true;
                }

                var count = PresentationSessionContext.Current.Presentation?.page_1?.qa_count ?? 3;
                Questions = await questionService.RestoreOrGenerateAfterLastSegmentAsync(
                    count,
                    true,
                    cancellationToken);
                if (Questions == null || Questions.Count != count)
                    throw new InvalidOperationException("웹에서 설정한 Q&A 개수와 받은 질문 개수가 다릅니다. 다시 시도해주세요.");
                clock.Stop();
                SetState(PresentationFlowState.QuestionsReady, string.Empty);
                return Questions;
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                SetState(PresentationFlowState.Failed, ToUserMessage(exception));
                throw;
            }
            finally
            {
                if (audienceCoordinator) audienceCoordinator.SetQuestionGenerationWaiting(false);
            }
        }

        public void PrepareFinishWithoutQuestions()
        {
            if (State != PresentationFlowState.Running &&
                State != PresentationFlowState.Paused &&
                State != PresentationFlowState.QuestionsReady)
            {
                return;
            }

            audioCapture?.StopCapture();
            updateService?.StopAccepting();
            clock.Stop();
            reactionCancellation?.Cancel();
            audienceCoordinator?.EnterQuestionPhase();
            Questions = Array.Empty<GeneratedQuestion>();
            SetState(PresentationFlowState.QuestionsReady, string.Empty);
        }

        public void StopFlow()
        {
            if (audienceCoordinator) audienceCoordinator.SetQuestionGenerationWaiting(false);
            lifetimeCancellation?.Cancel();
            audioCapture?.StopCapture();
            audienceCoordinator?.CancelAll();
            audienceCoordinator?.SetServerMode(false);
            updateService?.StopAccepting();
            clock.Stop();
            SetState(PresentationFlowState.Stopped, string.Empty);
        }

        public void FinishStudyAudience()
        {
            if (StudyAudienceFinished) return;
            StudyAudienceFinished = true;
            reactionCancellation?.Cancel();
            audienceCoordinator?.EnterQuestionPhase();
        }

        public async Task FinishStudyRoundAsync(int slideIndex, CancellationToken cancellationToken)
        {
            FinishStudyAudience();
            try
            {
                await PauseAsync(slideIndex, cancellationToken);
            }
            catch (Exception error) when (!(error is OperationCanceledException))
            {
                study?.Record(new StudyEvent { event_type = "technical_error",
                    time_sec = clock.ElapsedSeconds, technical_error_code = error.GetType().Name, source = "final_audio" });
            }
            if (updateService != null)
            {
                updateService.StopAccepting();
                await updateService.WhenIdleAsync(cancellationToken);
            }
#if UNITY_EDITOR
            if (study != null && EvcEnvironmentConfig.UseLocalRecordingServer && reportService != null)
            {
                try
                {
                    var report = await reportService.FinishAfterLastSegmentAsync(study.DurationSeconds, 0, cancellationToken);
                    study.SaveRoundEvaluationEvidence(report);
                }
                catch (Exception error) when (error is EvcApiException || error is System.IO.IOException ||
                    error is UnauthorizedAccessException)
                {
                    study.Record(new StudyEvent { event_type = "study_report_unavailable", time_sec = clock.ElapsedSeconds,
                        technical_error_code = error is EvcApiException apiError ? apiError.ErrorCode : error.GetType().Name });
                }
            }
#endif
        }

        public void SubmitStudyControlReaction(AudienceReactionResponse response)
        {
            if (study == null || StudyAudienceFinished || !useRandomAudienceReactions ||
                State != PresentationFlowState.Running || clock.IsPaused)
                return;
            study.RecordOpportunity(response, clock.ElapsedSeconds, replay: true);
            audienceCoordinator?.HandleIndependentReaction(response);
        }

        private async Task StartInternalAsync(CancellationToken cancellationToken)
        {
            StudyAudienceFinished = false;
            pendingSlideTransition = -1;
            lastChangedSlide = -1;
            continuousQuietSeconds = 0f;
            study = AudienceExperiment.IsStudyRound(gameObject.scene.name) ? AudienceExperiment.Study : null;
            audienceCoordinator?.SetStudyRecorder(study);
            questionFlowStarted = false;
            presentationFinalizedForQuestions = false;
            int attempt = ++startAttempt;
            var startup = System.Diagnostics.Stopwatch.StartNew();
            string phase = "configuration";
            study?.Record(new StudyEvent { event_type = "round_start_attempt", start_attempt = attempt,
                evc_server_base_url = environmentConfig?.ServerBaseUrl });

            SetState(PresentationFlowState.Starting, string.Empty);
            try
            {
                if (environmentConfig == null)
                    throw new InvalidOperationException("EVC 환경 설정이 없습니다.");
                if (!environmentConfig.TryValidate(out var configError))
                    throw new InvalidOperationException(configError);
                if (!PresentationSessionContext.Current.HasPresentation)
                    throw new InvalidOperationException("발표 자료가 준비되지 않았습니다.");

                Func<CancellationToken, Task> ensureLocalReady = null;
#if UNITY_EDITOR
                if (EvcEnvironmentConfig.UseLocalRecordingServer &&
                    EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync != null)
                    ensureLocalReady = EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync;
#endif
                if (ensureLocalReady != null)
                {
                    phase = "local_server_health";
                    await ensureLocalReady(cancellationToken);
                    study?.Record(new StudyEvent { event_type = "round_start_ready", startup_phase = phase,
                        start_attempt = attempt, startup_elapsed_sec = startup.Elapsed.TotalSeconds });
                }

                updateService?.Dispose();
                updateService = null;
                questionService = null;
                Questions = Array.Empty<GeneratedQuestion>();
                presentationFinalizedForQuestions = false;

                apiClient = new UnityWebRequestEvcApiClient(environmentConfig);
                sessionService = new EvcSessionService(apiClient, PresentationSessionContext.Current);
                updateService = new EvcUpdateService(
                    apiClient,
                    PresentationSessionContext.Current,
                    sessionService,
                    useRandomAudienceReactions ? null : audienceCoordinator,
                    environmentConfig.TransientRetryCount, study: study, studyClock: clock,
                    onHumorCue: at =>
                    {
                        if (!useRandomAudienceReactions && !StudyAudienceFinished && State == PresentationFlowState.Running &&
                            !clock.IsPaused && clock.ElapsedSeconds - at <= 3.5)
                            HumorDetected?.Invoke();
                    });
                questionService = new PresentationQuestionService(
                    apiClient,
                    PresentationSessionContext.Current,
                    updateService,
                    environmentConfig.TransientRetryCount);
                reportService = new PresentationReportService(
                        apiClient,
                        PresentationSessionContext.Current,
                        updateService,
                        environmentConfig.TransientRetryCount
                    );

                CurrentReport = null;

                phase = "microphone";
                if (audioCapture == null)
                    throw new InvalidOperationException("오디오 캡처가 연결되지 않았습니다.");
                audioCapture.ConfigureLiveTranscription(null);
                if (!await audioCapture.StartCaptureAsync(cancellationToken))
                    throw new InvalidOperationException("마이크 권한이 거부되었습니다.");

                phase = "smart_start";
                var slideFile = study == null ? null : AudienceExperiment.StudySlideFile;
                var audienceSeed = AudienceExperiment.SeedFor(gameObject.scene.name);
                var audienceCount = study == null ? EvcContractRules.AudienceCount : EvcContractRules.StudyAudienceCount;
                var linkPin = study == null && !useRandomAudienceReactions;
                SmartStartResponse startResponse;
                try
                {
                    startResponse = await sessionService.StartAsync(slideFile, audienceSeed, cancellationToken, linkPin, audienceCount);
                }
                catch (EvcApiException error) when (study != null && ensureLocalReady != null &&
                    error.Kind == EvcErrorKind.Network && error.HttpStatus == 0)
                {
                    study.Record(new StudyEvent { event_type = "round_start_retry", startup_phase = phase,
                        start_attempt = attempt, startup_elapsed_sec = startup.Elapsed.TotalSeconds,
                        technical_error_code = error.Kind.ToString(), reason = error.ErrorCode });
                    phase = "local_server_recovery";
                    await ensureLocalReady(cancellationToken);
                    phase = "smart_start";
                    startResponse = await sessionService.StartAsync(slideFile, audienceSeed, cancellationToken, linkPin, audienceCount);
                }
                phase = "session_validation";
                int displayedSlides = study == null ? 0 : AudienceExperiment.StudySlides.Length;
                LocalMaxSegmentSeconds = UsesSpeechPauseSegmentation && startResponse.study_settings?.llm_provider == "jev"
                    ? 2.5f : 4f;
                int textSlides = startResponse.slides?.Count(slide => !string.IsNullOrWhiteSpace(slide?.text)) ?? -1;
                if (slideFile != null && startResponse.slide_count != displayedSlides)
                {
                    study.Record(new StudyEvent { event_type = "slide_context_validation_failed",
                        slide_count = displayedSlides, server_slide_count = startResponse.slide_count,
                        slide_context_status = "page_count_mismatch" });
                    throw new EvcApiException(EvcErrorKind.InvalidResponse, "study_slide_count_mismatch", 200,
                        "The evaluation server returned a different page count from the study deck.");
                }
                if (study != null && !useRandomAudienceReactions && !startResponse.independent_reactions)
                    throw new InvalidOperationException("서버가 실험용 청중 반응을 지원하지 않습니다.");
                var seating = FindFirstObjectByType<AudienceSeating>();
                seating?.ApplyServerProfiles(startResponse.audiences);
                sendQuietEvidence = study != null && !useRandomAudienceReactions && startResponse.supports_quiet_evidence;
                if (study != null && !useRandomAudienceReactions && !sendQuietEvidence)
                    Debug.LogWarning("[EVC] 서버가 무음 시간에 따른 상태 변화를 지원하지 않습니다.");
                study?.Record(new StudyEvent { event_type = "server_session_started",
                    evc_session_id = startResponse.session_id, audience_profiles = startResponse.audiences,
                    audience_seed = startResponse.seed, evc_server_base_url = environmentConfig.ServerBaseUrl,
                    server_settings = startResponse.study_settings,
                    slide_count = displayedSlides, server_slide_count = startResponse.slide_count,
                    server_text_slide_count = textSlides, slide_context_status = slideFile == null ? "no_pdf" :
                        textSlides < 0 ? "pdf_text_unverified" : textSlides == 0 ? "pdf_no_extractable_text" :
                        textSlides < displayedSlides ? "pdf_partial_text" : "pdf_registered" });
                if (study != null && seating)
                    foreach (var agent in seating.members)
                    {
                        var seat = agent.GetComponent<AudienceSeatAssignment>()?.Seat;
                        study.Record(new StudyEvent { event_type = "audience_seat", agent_id = agent.AgentId,
                            actor_name = agent.name, seat_id = seat?.SeatId, has_laptop = seat && seat.HasLaptop });
                    }

                audienceCoordinator?.SetServerMode(true);
                if (study != null) audioCapture.DiscardPendingSamples();
                if (apiClient is UnityWebRequestEvcApiClient { CanStreamTranscription: true } streamingClient)
                {
                    var context = PresentationSessionContext.Current;
                    audioCapture.ConfigureLiveTranscription(rate =>
                        streamingClient.OpenTranscriptionStream(context.SessionId, context.SessionToken, rate, language));
                }
                clock.Start();
                SetState(PresentationFlowState.Running, string.Empty);
                study?.Record(new StudyEvent { event_type = "round_started", start_attempt = attempt,
                    startup_elapsed_sec = startup.Elapsed.TotalSeconds });
                if (!useRandomAudienceReactions && startResponse.independent_reactions && audienceCoordinator != null)
                {
                    reactionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var session = PresentationSessionContext.Current;
                    _ = new AudienceReactionPoller((IAudienceReactionClient)apiClient).RunAsync(
                        session.SessionId, session.SessionToken, clock,
                        () => State == PresentationFlowState.Running || State == PresentationFlowState.Paused,
                        response =>
                        {
                            study?.Record(new StudyEvent { event_type = "reaction_poll",
                                request_id = response.request_id, time_sec = response.accepted_client_time_s,
                                received_sec = clock.ElapsedSeconds, step = response.sequence });
                            if ((response.audiences?.Length ?? 0) > 0 || (response.commands?.Length ?? 0) > 0)
                                study?.RecordOpportunity(response, clock.ElapsedSeconds, replay: false);
                            if (study != null) LimitStudyPropCommands(response);
                            audienceCoordinator.HandleIndependentReaction(response);
                        },
                        message =>
                        {
                            study?.Record(new StudyEvent { event_type = "technical_error", time_sec = clock.ElapsedSeconds,
                                source = "reaction_poll", technical_error_code = "poll_failed" });
                            Debug.LogWarning("[EVC] " + message);
                        }, reactionCancellation.Token, pollIntervalMs: UsesSpeechPauseSegmentation ? 100 : 250);
                }
                else if (!useRandomAudienceReactions && !startResponse.independent_reactions)
                    Debug.LogWarning("[EVC] 서버가 청중별 평가 주기를 아직 지원하지 않습니다. 서버 변경 사항을 배포해야 적용됩니다.");
            }
            catch (Exception exception) when (!(exception is OperationCanceledException))
            {
                var api = exception as EvcApiException;
                study?.Record(new StudyEvent { event_type = "technical_error", source = "round_start",
                    technical_error_code = api?.Kind.ToString() ?? exception.GetType().Name,
                    reason = api?.ErrorCode, http_status = api?.HttpStatus ?? 0,
                    startup_phase = phase, start_attempt = attempt, startup_elapsed_sec = startup.Elapsed.TotalSeconds,
                    evc_server_base_url = environmentConfig?.ServerBaseUrl });
                audioCapture?.StopCapture();
                audienceCoordinator?.SetServerMode(false);
                clock.Stop();
                SetState(PresentationFlowState.Failed, ToUserMessage(exception));
                throw;
            }
        }

        private void LimitStudyPropCommands(AudienceReactionResponse response)
        {
            if (response.commands == null || response.commands.Length == 0) return;
            string trigger = response.study_decision?.intended_trigger;
            bool allowPhoto = lastChangedSlide >= 0 && clock.ElapsedSeconds - lastSlideChangeTime <= 2.5 &&
                trigger == "slide_transition";
            bool allowTyping = trigger is "utterance_boundary" or "silence_or_pause";
            response.commands = response.commands.Where(command =>
            {
                string variation = command?.selected_variation_id;
                bool rejected = variation != null &&
                    ((!allowPhoto && variation.StartsWith("ACT_02.", StringComparison.Ordinal)) ||
                     (!allowTyping && variation.StartsWith("ACT_01.", StringComparison.Ordinal)));
                if (rejected)
                    study.RecordCommand(response.request_id, command, clock.ElapsedSeconds,
                        "prop_reaction_outside_context");
                return !rejected;
            }).ToArray();
        }

        private static string ToUserMessage(Exception exception)
        {
            if (exception is EvcApiException apiException)
            {
                switch (apiException.Kind)
                {
                    case EvcErrorKind.Unauthorized: return "AI 세션이 만료되었습니다. 다시 시작해주세요.";
                    case EvcErrorKind.NotFound: return "AI 세션 또는 질문 결과를 찾을 수 없습니다.";
                    case EvcErrorKind.Conflict: return "AI 세션 상태가 변경되었습니다. 잠시 후 다시 시도해주세요.";
                    case EvcErrorKind.Timeout: return "AI 서버 응답이 지연되고 있습니다. 다시 시도해주세요.";
                    case EvcErrorKind.Network: return "네트워크 연결을 확인해주세요.";
                    case EvcErrorKind.Validation: return "발표 데이터 또는 오디오 형식을 확인해주세요.";
                    case EvcErrorKind.PayloadTooLarge: return "녹음 구간이 너무 큽니다.";
                    case EvcErrorKind.UnsupportedMediaType: return "지원하지 않는 오디오 형식입니다.";
                    case EvcErrorKind.RateLimited: return "요청이 많습니다. 잠시 후 다시 시도해주세요.";
                    case EvcErrorKind.ProviderUnavailable: return "질문 생성 서버를 사용할 수 없습니다. 다시 시도해주세요.";
                    case EvcErrorKind.ServerError: return "AI 서버에 일시적인 문제가 있습니다. 다시 시도해주세요.";
                    default: return "AI 발표 세션을 처리하지 못했습니다.";
                }
            }

            return exception.Message;
        }

        private void SetState(PresentationFlowState state, string message)
        {
            if (State != state && state != PresentationFlowState.Stopped)
                study?.Record(new StudyEvent { event_type = "flow_state", status = state.ToString(), time_sec = clock.ElapsedSeconds });
            if (state != PresentationFlowState.Running && state != PresentationFlowState.Paused)
            {
                reactionCancellation?.Cancel();
                reactionCancellation?.Dispose();
                reactionCancellation = null;
                audienceCoordinator?.CancelPendingCommands();
            }
            State = state;
            StateChanged?.Invoke(state, message ?? string.Empty);
        }

        private void OnDestroy()
        {
            StopFlow();
            updateService?.Dispose();
            lifetimeCancellation?.Dispose();
        }

        private async void OnApplicationPause(bool paused)
        {
            if (lifetimeCancellation == null || lifetimeCancellation.IsCancellationRequested)
                return;
            try
            {
                if (paused && State == PresentationFlowState.Running)
                {
                    pausedByApplication = true;
                    await PauseAsync(lastSlideIndex, lifetimeCancellation.Token);
                }
                else if (!paused && pausedByApplication && State == PresentationFlowState.Paused)
                {
                    pausedByApplication = false;
                    await ResumeAsync(lifetimeCancellation.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                SetState(PresentationFlowState.Failed, ToUserMessage(exception));
            }
        }

        private static int NormalizeServerSlideIndex(
            int requestedIndex)
        {
            int serverSlideCount =
                PresentationSessionContext.Current
                    .SlideCount;

            // Smart Start에 PDF/PPT를 보내지 않은 경우
            // 서버에는 슬라이드가 등록되지 않았으므로 0만 전송한다.
            if (serverSlideCount <= 0)
                return 0;

            return Math.Max(
                0,
                Math.Min(
                    requestedIndex,
                    serverSlideCount - 1
                )
                    );
        }
        public async Task<ReportFeedback> FinishReportAsync(
            int plannedSeconds,
            int qaSeconds,
            CancellationToken cancellationToken)
        {
            if (reportService == null)
            {
                throw new InvalidOperationException(
                    "EVC 리포트 서비스가 준비되지 않았습니다."
                );
            }

            Debug.Log(
                "[EVC] AI 리포트 생성 요청" +
                "\n발표 예정 시간: " + plannedSeconds + "초" +
                "\n질의응답 시간: " + qaSeconds + "초"
            );

            CurrentReport =
                await reportService.FinishAfterLastSegmentAsync(
                    plannedSeconds,
                    qaSeconds,
                    cancellationToken
                );

            Debug.Log(
                "[EVC] AI 리포트 생성 완료" +
                "\n종합 점수: " +
                CurrentReport.score.overall_score +
                "\n참여도: " +
                CurrentReport.score_card.scores.engagement +
                "\n명확도: " +
                CurrentReport.score_card.scores.clarity +
                "\n신뢰도: " +
                CurrentReport.score_card.scores.credibility
            );

            return CurrentReport;
        }
    }
}
