using Rehear.Evc.Audience;
using Rehear.Evc.Audio;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Data;
using Rehear.Evc.Questions;
using Rehear.Evc.Report;
using Rehear.Evc.Session;
using Rehear.Evc.Transport;
using Rehear.Evc.Update;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using UnityEngine.Networking;
using UnityEngine;

namespace Rehear.Evc.Presentation
{
	public sealed class PresentationFlowController : MonoBehaviour
	{
		public const int MaxQaQuestions = 5;

		[SerializeField]
		private EvcEnvironmentConfig environmentConfig;

		[SerializeField]
		private AudioSegmentCapture audioCapture;

		[SerializeField]
		private AudienceReactionCoordinator audienceCoordinator;

		[SerializeField]
		private bool useRandomAudienceReactions;

		[SerializeField]
		private bool autoStart;

		[SerializeField]
		private string language = "ko-KR";

		private readonly PresentationClock clock = new PresentationClock();
		private double? qaTimelinePresentationEnd;
		private double qaTimelineRealtime;
		public double? QaTimelineTime => qaTimelinePresentationEnd.HasValue
			? qaTimelinePresentationEnd.Value + (Time.realtimeSinceStartupAsDouble - qaTimelineRealtime) : null;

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
		private AudienceReactionPoller reactionPoller;

		private StudyRecorder study;

		private float quietGraceSeconds = 4f;

		private float continuousQuietSeconds;

		private int quietEvidenceCaptureEnd = -1;

		private bool audienceSpeechTurnActive;

		private double audienceSpeechTurnEndedAt = double.NegativeInfinity;

		private bool sendQuietEvidence;

		private bool liveAudienceReply;

		private int startAttempt;

		private int lastChangedSlide = -1;

		private double lastSlideChangeTime;

		private string visualSlideFlags;

		private string imageLedSlideFlags;

		private readonly PresenterGazeAssessment presenterGaze = new PresenterGazeAssessment();

		private int[] liveHesitationSignal;

		private double liveHesitationStarted = double.NegativeInfinity;

		private double liveHesitationSeen = double.NegativeInfinity;

		private double activeHesitationEpisode = double.NegativeInfinity;

		private double lastLiveHesitationReaction = double.NegativeInfinity;

		private double lastFinalHesitationReaction = double.NegativeInfinity;

		private double lastLiveHesitationEnded = double.NegativeInfinity;

		private const float JevSegmentIntervalSeconds = 1.5f;

		private const int MaxStudyPendingSegments = 6;

		private static readonly TimeSpan StudyAudioDrainBudget = TimeSpan.FromSeconds(4.0);

		private static readonly TimeSpan StudyReportBudget = TimeSpan.FromSeconds(4.0);

		public const string ControllerLaserTrigger = "controller_laser_on_slide";

		public ReportFeedback CurrentReport { get; private set; }

		public Func<string> LiveReplyVoiceHint { get; set; }

		public PresentationFlowState State { get; private set; } = PresentationFlowState.Idle;

		public IPresentationClock Clock => clock;

		public bool UsesRandomAudienceReactions => useRandomAudienceReactions;

		public int CurrentSlideIndex => Math.Max(0, lastChangedSlide);

		public bool CanStartSlidePhoto => !audienceSpeechTurnActive && visualSlideFlags != null && CurrentSlideIndex < visualSlideFlags.Length && visualSlideFlags[CurrentSlideIndex] == '1';

		public bool CanStartImageLedPhoto => CanStartSlidePhoto && imageLedSlideFlags != null && imageLedSlideFlags[CurrentSlideIndex] == '1';

		public double SlideVisibleSeconds => clock.ElapsedSeconds - lastSlideChangeTime;

		public StudyRecorder Study => study;

		public bool StudyListeningMotionDue => State == PresentationFlowState.Running && !StudyAudienceFinished && (bool)audienceCoordinator && audienceCoordinator.StudyListeningMotionDue;

		public PresenterGazeTarget CurrentPresenterGaze => presenterGaze.Target;

		public bool CanKeepPresenterGazePrompt => !audienceSpeechTurnActive && State == PresentationFlowState.Running && !StudyAudienceFinished && !clock.IsPaused;

		public bool CanShowPresenterGazePrompt => CanKeepPresenterGazePrompt && clock.ElapsedSeconds - lastSlideChangeTime >= 2.0;

		public bool HasPresenterGazePromptSpeechPause => (bool)audioCapture && audioCapture.HasGazePromptSpeechPause();

		public bool HasPresenterGazePromptQuietWindow => (bool)audioCapture && audioCapture.HasGazePromptQuietWindow();

		private string SpeechLanguage => study?.SpeechLanguage ??
			(PresentationSessionContext.Current.Presentation != null
				? PresentationLanguage.Resolve(PresentationSessionContext.Current.Presentation.page_1?.used_language) : null) ?? language;

		public bool StudyAudienceFinished { get; private set; }

		public bool CanReplyToAudienceQuestion => liveAudienceReply && !useRandomAudienceReactions && !StudyAudienceFinished && State == PresentationFlowState.Running && !clock.IsPaused && !presentationFinalizedForQuestions;

		public bool QuietTurnEnded => audienceSpeechTurnActive || PresenterResumed(quietEvidenceCaptureEnd);

		public float LocalMaxSegmentSeconds { get; private set; } = 4f;

		public bool CanFlushPeriodicSegment => updateService?.IsAccepting ?? false;

		public bool UsesSpeechPauseSegmentation => EvcEnvironmentConfig.UseLocalRecordingServer;

		public bool HasSpeechPause
		{
			get
			{
				int result;
				if (UsesSpeechPauseSegmentation)
				{
					EvcUpdateService evcUpdateService = updateService;
					if (evcUpdateService != null && evcUpdateService.IsAccepting && audioCapture != null)
					{
						result = (audioCapture.HasSpeechPause(CanReplyToAudienceQuestion) ? 1 : 0);
						goto IL_003e;
					}
				}
				result = 0;
				goto IL_003e;
				IL_003e:
				return (byte)result != 0;
			}
		}

		public bool HasPredictedSpeechBoundary
		{
			get
			{
				int result;
				if (UsesSpeechPauseSegmentation && !audienceSpeechTurnActive)
				{
					EvcUpdateService evcUpdateService = updateService;
					if (evcUpdateService != null && evcUpdateService.IsAccepting && (bool)audioCapture)
					{
						result = (audioCapture.HasPredictedSpeechBoundary() ? 1 : 0);
						goto IL_003f;
					}
				}
				result = 0;
				goto IL_003f;
				IL_003f:
				return (byte)result != 0;
			}
		}

		public IReadOnlyList<GeneratedQuestion> Questions { get; private set; } = Array.Empty<GeneratedQuestion>();

		private bool questionRetryAllowed = true;
		public bool CanRetryQuestions => questionFlowStarted && State == PresentationFlowState.Failed && questionRetryAllowed;
		public bool CanFinishWithoutQuestions => questionFlowStarted && presentationFinalizedForQuestions &&
			State == PresentationFlowState.Failed && updateService != null && updateService.PendingRecoveryCount == 0;

		public event Action<PresentationFlowState, string> StateChanged;

		public event Action SlideTransitioned;

		public event Action HumorDetected;

		public event Action<int, double> ImportantSlideExplained;

		public event Action<string, string, double, int, bool, AudienceUpdateDto[]> AudienceQuestionDetected;

		public event Action<string, AudioSegmentPayload> AudienceSpeechEvaluated;

		public void TryFillStudyListeningGap(Func<string, bool> play)
		{
			if (State == PresentationFlowState.Running && !StudyAudienceFinished)
			{
				audienceCoordinator?.TryFillStudyListeningGap(play);
			}
		}

		public void ObservePresenterGaze(PresenterGazeTarget target)
		{
			if (study != null && clock != null)
			{
				presenterGaze.Observe(clock.ElapsedSeconds, (!audienceSpeechTurnActive && State == PresentationFlowState.Running && !clock.IsPaused) ? target : PresenterGazeTarget.Unavailable);
			}
		}

		private float? PresenterGazeScore(double captureEnd)
		{
			double num = Math.Max(0.0, captureEnd - audioCapture.LastAudioSegmentSeconds);
			double to = captureEnd - (double)audioCapture.LastTrailingSilenceSeconds;
			return presenterGaze.Score(num, to);
		}

		private float? PresenterAudienceRatio(double captureEnd)
		{
			double from = Math.Max(0.0, captureEnd - audioCapture.LastAudioSegmentSeconds);
			double to = captureEnd - (double)audioCapture.LastTrailingSilenceSeconds;
			return presenterGaze.AudienceRatio(from, to);
		}

		public bool PresenterResumed(int captureEndPosition)
		{
			return !audioCapture || audioCapture.HasVoiceSince(captureEndPosition);
		}

		public bool TryGetLiveHesitation(out double episode)
		{
			episode = double.NegativeInfinity;
			if (liveHesitationSignal == null && (study?.Condition != "A" || useRandomAudienceReactions))
			{
				return false;
			}
			int num = ((liveHesitationSignal != null) ? Interlocked.Exchange(ref liveHesitationSignal[0], 0) : 0);
			double elapsedSeconds = clock.ElapsedSeconds;
			if (num == 2 && double.IsFinite(liveHesitationStarted) && elapsedSeconds - liveHesitationStarted >= 3.0)
			{
				lastLiveHesitationEnded = elapsedSeconds;
			}
			if (num == 2 || audienceSpeechTurnActive || State != PresentationFlowState.Running || clock.IsPaused || StudyAudienceFinished || elapsedSeconds - liveHesitationSeen > 10.0)
			{
				liveHesitationStarted = double.NegativeInfinity;
			}
			if (audienceSpeechTurnActive || State != PresentationFlowState.Running || clock.IsPaused || StudyAudienceFinished)
			{
				activeHesitationEpisode = double.NegativeInfinity;
				audioCapture?.ResetFragmentedSpeech();
				return false;
			}
			if (num == 1)
			{
				if (double.IsNegativeInfinity(liveHesitationStarted))
				{
					liveHesitationStarted = elapsedSeconds;
				}
				liveHesitationSeen = elapsedSeconds;
			}
			double microphoneEpisode = audioCapture ? audioCapture.ObserveFragmentedSpeech(elapsedSeconds) : double.NegativeInfinity;
			if (audioCapture && audioCapture.HasResumedHesitationSpeech)
			{
				liveHesitationStarted = activeHesitationEpisode = double.NegativeInfinity;
				return false;
			}
			bool streamingHesitation = double.IsFinite(liveHesitationStarted) && elapsedSeconds - liveHesitationStarted >= 3.0;
			if (!double.IsFinite(microphoneEpisode) && !streamingHesitation)
			{
				activeHesitationEpisode = double.NegativeInfinity;
				return false;
			}
			if (!double.IsFinite(activeHesitationEpisode))
			{
				activeHesitationEpisode = double.IsFinite(microphoneEpisode) ? microphoneEpisode : liveHesitationStarted;
			}
			episode = activeHesitationEpisode;
			return elapsedSeconds - lastFinalHesitationReaction >= 5.0;
		}

		public bool TrySubmitLiveHesitation(UnityCommandDto[] commands)
		{
			if (commands is not { Length: 2 } || useRandomAudienceReactions || !audienceCoordinator ||
				State != PresentationFlowState.Running || StudyAudienceFinished ||
				clock.ElapsedSeconds - lastLiveHesitationReaction < 5.0 ||
				!audienceCoordinator.CanTakeLiveHesitation(commands[0]))
			{
				return false;
			}
			var response = RecordLocalReaction(commands, "sustained_hesitation_live");
			if (!audienceCoordinator.TryPlayLocalHesitation(response.request_id, response.commands))
			{
				return false;
			}
			lastLiveHesitationReaction = clock.ElapsedSeconds;
			return true;
		}

		public void SetAudienceSpeechTurn(bool active)
		{
			if (audienceSpeechTurnActive != active)
			{
				audienceSpeechTurnActive = active;
				audienceCoordinator?.SetAudienceSpeechTurn(active);
				continuousQuietSeconds = 0f;
				quietEvidenceCaptureEnd = -1;
				if (!active)
				{
					audienceSpeechTurnEndedAt = clock.ElapsedSeconds;
				}
			}
		}

		public UnityWebRequest CreateLiveReplyRequest(string requestId, string actor, DownloadHandler download, bool clarification = false, int? budgetMs = null)
		{
			if (!CanReplyToAudienceQuestion || !(apiClient is UnityWebRequestEvcApiClient unityWebRequestEvcApiClient))
			{
				return null;
			}
			PresentationSessionContext current = PresentationSessionContext.Current;
			return unityWebRequestEvcApiClient.CreateLiveReplyRequest(current.SessionId, current.SessionToken, requestId, actor, SpeechLanguage, download, clarification, budgetMs);
		}

		public UnityWebRequest CreateClarificationReviewRequest(string requestId, string through, double after, bool voiceAck, DownloadHandler download)
		{
			if (!CanReplyToAudienceQuestion || !(apiClient is UnityWebRequestEvcApiClient unityWebRequestEvcApiClient))
			{
				return null;
			}
			PresentationSessionContext current = PresentationSessionContext.Current;
			return unityWebRequestEvcApiClient.CreateClarificationReviewRequest(current.SessionId, current.SessionToken, requestId, through, after, voiceAck, download);
		}

		private void Awake()
		{
			lifetimeCancellation = new CancellationTokenSource();
			if (audienceCoordinator != null)
			{
				audienceCoordinator.SetClock(clock);
			}
		}

		private void Start()
		{
			if (autoStart)
			{
				StartPresentationAsync();
			}
		}

		public Task StartPresentationAsync()
		{
			if (startTask != null && !startTask.IsCompleted)
			{
				return startTask;
			}
			if (State == PresentationFlowState.Running || State == PresentationFlowState.Paused)
			{
				return Task.CompletedTask;
			}
			startTask = StartInternalAsync(lifetimeCancellation.Token);
			return startTask;
		}

		public void MarkSlideTransition(int slideIndex)
		{
			if (State == PresentationFlowState.Running && !StudyAudienceFinished && !clock.IsPaused)
			{
				pendingSlideTransition = slideIndex;
				lastChangedSlide = slideIndex;
				lastSlideChangeTime = clock.ElapsedSeconds;
				if (liveHesitationSignal != null)
				{
					Interlocked.Exchange(ref liveHesitationSignal[0], 0);
				}
				liveHesitationStarted = liveHesitationSeen = activeHesitationEpisode = double.NegativeInfinity;
				audioCapture?.ResetFragmentedSpeech();
				if (!useRandomAudienceReactions)
				{
					SlideTransitioned?.Invoke();
				}
			}
		}

		public void SubmitLocalReaction(UnityCommandDto command, string trigger, Func<bool> isCurrent = null)
		{
			SubmitLocalReactions(new UnityCommandDto[1] { command }, trigger, isCurrent);
		}

		public void SubmitLocalReactions(UnityCommandDto[] commands, string trigger, Func<bool> isCurrent = null)
		{
			if (!useRandomAudienceReactions && !(audienceCoordinator == null) && !StudyAudienceFinished && State == PresentationFlowState.Running && !clock.IsPaused && commands.Length != 0)
			{
				AudienceReactionResponse audienceReactionResponse = RecordLocalReaction(commands, trigger);
				if (trigger == "presenter_looked_at_listener")
				{
					audienceCoordinator.HandleLocalMutualGaze(audienceReactionResponse.request_id, audienceReactionResponse.commands);
				}
				else
				{
					bool immediate = trigger is "deliberate_humor" or "sustained_hesitation_live" or
						"image_led_slide_photo" or "important_visual_slide_photo";
					audienceCoordinator.HandleLocalCommands(audienceReactionResponse.request_id, audienceReactionResponse.commands, isCurrent, immediate);
				}
			}
		}

		public bool SubmitSlideLaserLook(UnityCommandDto command)
		{
			if (command?.action_id != "slide_laser_glance" || command.layer != "GazeHead" || !command.has_slide_focus || audienceCoordinator == null || StudyAudienceFinished || State != PresentationFlowState.Running || clock.IsPaused)
			{
				return false;
			}
			AudienceReactionResponse audienceReactionResponse = RecordLocalReaction(new UnityCommandDto[1] { command }, "controller_laser_on_slide");
			return audienceCoordinator.HandleLocalSlideLaser(audienceReactionResponse.request_id, command);
		}

		private AudienceReactionResponse RecordLocalReaction(UnityCommandDto[] commands, string trigger)
		{
			AudienceReactionResponse audienceReactionResponse = new AudienceReactionResponse
			{
				request_id = "local-" + Guid.NewGuid().ToString("N"),
				accepted_client_time_s = clock.ElapsedSeconds,
				commands = commands,
				study_decision = new ReactionStudyDecision
				{
					input_feature_code = trigger,
					mapping_rule_id = commands.Select((UnityCommandDto command) => command.action_id).Distinct().ToArray(),
					intended_trigger = trigger,
					trigger_timestamp_sec = clock.ElapsedSeconds
				}
			};
			AudienceReactionCoordinator.PlanBackchannel(audienceReactionResponse);
			study?.RecordOpportunity(audienceReactionResponse, clock.ElapsedSeconds, replay: false);
			return audienceReactionResponse;
		}

		public async Task FlushSegmentAsync(string utterancePosition, int currentSlideIndex, CancellationToken cancellationToken, bool predictedBoundary = false)
		{
			if ((State != PresentationFlowState.Running && State != PresentationFlowState.Paused) || audioCapture == null || updateService == null)
			{
				return;
			}
			bool periodicCapture = string.IsNullOrEmpty(utterancePosition) | predictedBoundary;
			bool reservedBoundary = State == PresentationFlowState.Paused || !periodicCapture || pendingSlideTransition == currentSlideIndex;
			if (study != null && !reservedBoundary && updateService.PendingCount >= 6)
			{
				return;
			}
			lastSlideIndex = NormalizeServerSlideIndex(currentSlideIndex);
			BinaryFileDto audio = audioCapture.FlushSegment();
			string position = (string.IsNullOrEmpty(utterancePosition) ? audioCapture.LastUtterancePosition : utterancePosition);
			if (audio != null && pendingSlideTransition == currentSlideIndex)
			{
				position = "slide_transition";
				pendingSlideTransition = -1;
			}
			study?.Record(new StudyEvent
			{
				event_type = "audio_capture",
				time_sec = clock.ElapsedSeconds,
				slide_index = currentSlideIndex,
				status = ((audio == null) ? "no_segment" : "captured"),
				source = (((audio != null) & predictedBoundary) ? "streaming_boundary_prediction" : null),
				reason = ((audio != null) ? position : ((audioCapture.LastQuietSegmentSeconds > 0f) ? "silence" : null))
			});
			float quietEvidence = 0f;
			float capturedQuiet = Mathf.Min(audioCapture.LastQuietSegmentSeconds, (float)Math.Max(0.0, clock.ElapsedSeconds - audienceSpeechTurnEndedAt));
			if (sendQuietEvidence && !audienceSpeechTurnActive && State == PresentationFlowState.Running && string.IsNullOrEmpty(utterancePosition) && capturedQuiet > 0f)
			{
				float remainingGrace = Mathf.Max(0f, quietGraceSeconds - continuousQuietSeconds);
				continuousQuietSeconds += capturedQuiet;
				quietEvidence = Mathf.Clamp(capturedQuiet - remainingGrace, 0f, 30f);
				if (quietEvidence < 0.1f)
				{
					quietEvidence = 0f;
				}
				if (quietEvidence > 0f)
				{
					quietEvidenceCaptureEnd = audioCapture.LastCaptureEndPosition;
				}
			}
			else
			{
				continuousQuietSeconds = 0f;
				if (audio != null)
				{
					quietEvidenceCaptureEnd = -1;
				}
			}
			if (audio != null || !(quietEvidence <= 0f))
			{
				double captureEnd = clock.ElapsedSeconds;
				if (study != null && updateService.PendingCount >= 6 + (reservedBoundary ? 2 : 0))
				{
					study.Record(new StudyEvent
					{
						event_type = "technical_error",
						time_sec = captureEnd,
						slide_index = currentSlideIndex,
						source = "audio_update",
						technical_error_code = "study_audio_backlog_full"
					});
				}
				else
				{
					await updateService.EnqueueAsync(new AudioSegmentPayload
					{
						Audio = audio,
						ClientTimeSeconds = captureEnd,
						SpeechEndSeconds = Math.Max(0.0, captureEnd - (double)audioCapture.LastTrailingSilenceSeconds),
						GazeDeliveryScore = ((audio != null && !audienceSpeechTurnActive) ? PresenterGazeScore(captureEnd) : ((float?)null)),
						AudienceGazeRatio = audio != null && !audienceSpeechTurnActive ? PresenterAudienceRatio(captureEnd) : null,
						CaptureEndPosition = ((audio != null) ? audioCapture.LastCaptureEndPosition : (-1)),
						StudySlideIndex = currentSlideIndex,
						SlideIndex = lastSlideIndex,
						UtterancePosition = ((quietEvidence > 0f) ? "silence_or_pause" : position),
						QuietSeconds = quietEvidence,
						Language = SpeechLanguage
					}, cancellationToken);
				}
			}
		}

		public Task PauseAsync(int currentSlideIndex, CancellationToken cancellationToken)
		{
			if (State != PresentationFlowState.Running)
			{
				return Task.CompletedTask;
			}
			cancellationToken.ThrowIfCancellationRequested();
			lastSlideIndex = NormalizeServerSlideIndex(currentSlideIndex);
			continuousQuietSeconds = 0f;
			quietEvidenceCaptureEnd = -1;
			Task result = FlushSegmentAsync("utterance_boundary", currentSlideIndex, cancellationToken);
			audioCapture?.StopCapture();
			clock.Pause();
			SetState(PresentationFlowState.Paused, string.Empty);
			return result;
		}

		public async Task ResumeAsync(CancellationToken cancellationToken)
		{
			if (State == PresentationFlowState.Paused)
			{
				bool flag = audioCapture != null;
				bool flag2 = flag;
				if (flag2)
				{
					flag2 = !(await audioCapture.StartCaptureAsync(cancellationToken));
				}
				if (flag2)
				{
					SetState(PresentationFlowState.Failed, "마이크 권한이 필요합니다.");
					return;
				}
				clock.Resume();
				SetState(PresentationFlowState.Running, string.Empty);
			}
		}

		public async Task<IReadOnlyList<GeneratedQuestion>> EndPresentationAndLoadQuestionsAsync(int currentSlideIndex, CancellationToken cancellationToken)
		{
			if (State == PresentationFlowState.QuestionsReady)
			{
				return Questions;
			}
			bool isActivePresentation = State == PresentationFlowState.Running || State == PresentationFlowState.Paused;
			bool explicitRetry = CanRetryQuestions;
			if (!isActivePresentation && !explicitRetry)
			{
				throw new InvalidOperationException("Presentation is not active.");
			}
			questionFlowStarted = true;
			if (isActivePresentation && !qaTimelinePresentationEnd.HasValue)
			{
				// Keep the capture time as the origin. Q&A waits appear as gaps, not recorded audio.
				qaTimelinePresentationEnd = clock.ElapsedSeconds;
				qaTimelineRealtime = Time.realtimeSinceStartupAsDouble;
			}
			reactionCancellation?.Cancel();
			audienceCoordinator?.EnterQuestionPhase();
			try
			{
				audienceCoordinator?.SetQuestionGenerationWaiting(waiting: true);
				SetState(PresentationFlowState.Finishing, string.Empty);
				if (isActivePresentation)
				{
					if (!presentationFinalizedForQuestions && audioCapture != null && updateService != null)
					{
						BinaryFileDto finalAudio = audioCapture.FlushSegment();
						audioCapture.StopCapture();
						presentationFinalizedForQuestions = true;
						if (finalAudio != null)
						{
							double captureEnd = qaTimelinePresentationEnd ?? clock.ElapsedSeconds;
							await updateService.EnqueueAsync(new AudioSegmentPayload
							{
								Audio = finalAudio,
								ClientTimeSeconds = captureEnd,
								GazeDeliveryScore = ((!audienceSpeechTurnActive) ? PresenterGazeScore(captureEnd) : ((float?)null)),
								AudienceGazeRatio = !audienceSpeechTurnActive ? PresenterAudienceRatio(captureEnd) : null,
								SlideIndex = NormalizeServerSlideIndex(currentSlideIndex),
								UtterancePosition = "utterance_boundary",
								Language = SpeechLanguage
							}, cancellationToken);
						}
					}
					audioCapture?.StopCapture();
					presentationFinalizedForQuestions = true;
				}
				int count = Math.Min(PresentationSessionContext.Current.Presentation?.page_1?.qa_count ?? MaxQaQuestions, study != null ? 2 : MaxQaQuestions);
				Questions = explicitRetry && questionService.LastOutcome?.status == "unavailable"
					? await questionService.RetryUnavailableAsync(count, cancellationToken)
					: await questionService.RestoreOrGenerateAfterLastSegmentAsync(count, presentationEndConfirmed: true, cancellationToken);
				if (Questions == null || Questions.Count == 0)
				{
					questionRetryAllowed = questionService.LastOutcome?.retryable ?? true;
					throw new InvalidOperationException("유효한 질문을 생성하지 못했습니다.");
				}
				if (Questions.Count > count)
				{
					Questions = Questions.Take(count).ToArray();
				}
				clock.Stop();
				SetState(PresentationFlowState.QuestionsReady, string.Empty);
				return Questions;
			}
			catch (Exception ex) when (!(ex is OperationCanceledException))
			{
				if (ex is EvcApiException apiError && (apiError.Kind == EvcErrorKind.Unauthorized || apiError.Kind == EvcErrorKind.Validation))
					questionRetryAllowed = false;
				SetState(PresentationFlowState.Failed, ToUserMessage(ex));
				throw;
			}
			finally
			{
				if ((bool)audienceCoordinator)
				{
					audienceCoordinator.SetQuestionGenerationWaiting(waiting: false);
				}
			}
		}

		public void PrepareFinishWithoutQuestions()
		{
			if (State == PresentationFlowState.Running || State == PresentationFlowState.Paused || State == PresentationFlowState.QuestionsReady || CanFinishWithoutQuestions)
			{
				audioCapture?.StopCapture();
				updateService?.StopAccepting();
				clock.Stop();
				reactionCancellation?.Cancel();
				audienceCoordinator?.EnterQuestionPhase();
				Questions = Array.Empty<GeneratedQuestion>();
				SetState(PresentationFlowState.QuestionsReady, string.Empty);
			}
		}

		public void StopFlow()
		{
			if ((bool)audienceCoordinator)
			{
				audienceCoordinator.SetQuestionGenerationWaiting(waiting: false);
			}
			lifetimeCancellation?.Cancel();
			audioCapture?.StopCapture();
			audienceCoordinator?.CancelAll();
			audienceCoordinator?.SetServerMode(enabled: false);
			updateService?.StopAccepting();
			clock.Stop();
			SetState(PresentationFlowState.Stopped, string.Empty);
		}

		public void FinishStudyAudience()
		{
			if (!StudyAudienceFinished)
			{
				StudyAudienceFinished = true;
				reactionCancellation?.Cancel();
				audienceCoordinator?.EnterQuestionPhase();
			}
		}

		public async Task FinishStudyRoundAsync(int slideIndex, CancellationToken cancellationToken)
		{
			FinishStudyAudience();
			using (CancellationTokenSource audioDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
			{
				audioDeadline.CancelAfter(StudyAudioDrainBudget);
				Task finalSegment = PauseAsync(slideIndex, audioDeadline.Token);
				updateService?.StopAccepting();
				try
				{
					if (updateService != null)
					{
						await updateService.WhenIdleAsync(audioDeadline.Token);
					}
					await finalSegment;
				}
				catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
				{
					updateService?.Dispose();
					ObserveFinalSegmentAsync(finalSegment);
					study?.Record(new StudyEvent
					{
						event_type = "technical_error",
						time_sec = clock.ElapsedSeconds,
						source = "final_audio",
						technical_error_code = "study_audio_drain_timeout"
					});
				}
				catch (Exception ex2) when (!(ex2 is OperationCanceledException))
				{
					study?.Record(new StudyEvent
					{
						event_type = "technical_error",
						time_sec = clock.ElapsedSeconds,
						source = "final_audio",
						technical_error_code = ex2.GetType().Name
					});
				}
			}
			if (study == null || !EvcEnvironmentConfig.UseLocalRecordingServer || reportService == null)
			{
				return;
			}
			using CancellationTokenSource reportDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			reportDeadline.CancelAfter(StudyReportBudget);
			try
			{
				UnityWebRequestEvcApiClient localClient = default;
				int num;
				if (study.HasRecordingConsent)
				{
					IEvcApiClient evcApiClient = apiClient;
					localClient = evcApiClient as UnityWebRequestEvcApiClient;
					num = ((localClient != null) ? 1 : 0);
				}
				else
				{
					num = 0;
				}
				if (num != 0)
				{
					try
					{
						PresentationSessionContext context = PresentationSessionContext.Current;
						await localClient.SaveStudyReportJobAsync(context.SessionId, context.SessionToken, study, reportDeadline.Token);
						study.Record(new StudyEvent
						{
							event_type = "study_report_queued",
							time_sec = clock.ElapsedSeconds,
							source = "local_durable_job"
						});
						return;
					}
					catch (Exception ex3) when (ex3 is EvcApiException || ex3 is InvalidOperationException)
					{
						UnityEngine.Debug.LogWarning("[Study finish] Deferred report unavailable; saving synchronously: " + ex3.GetType().Name);
					}
				}
				ReportFeedback report = await reportService.FinishAfterLastSegmentAsync(study.DurationSeconds, 0, reportDeadline.Token);
				study.SaveRoundEvaluationEvidence(report);
			}
			catch (Exception ex4) when (ex4 is EvcApiException || ex4 is IOException || ex4 is UnauthorizedAccessException || ex4 is InvalidOperationException || (ex4 is OperationCanceledException && !cancellationToken.IsCancellationRequested))
			{
				study.Record(new StudyEvent
				{
					event_type = "study_report_unavailable",
					time_sec = clock.ElapsedSeconds,
					technical_error_code = ((ex4 is OperationCanceledException) ? "study_report_timeout" : ((ex4 is EvcApiException apiError) ? apiError.ErrorCode : ex4.GetType().Name))
				});
			}
		}

		private static async Task ObserveFinalSegmentAsync(Task finalSegment)
		{
			try
			{
				await finalSegment;
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex2)
			{
				Exception error = ex2;
				UnityEngine.Debug.LogWarning("[Study finish] Final segment stopped: " + error.GetType().Name);
			}
		}

		public void SubmitStudyControlReaction(AudienceReactionResponse response)
		{
			if (study != null && !StudyAudienceFinished && useRandomAudienceReactions && State == PresentationFlowState.Running && !clock.IsPaused)
			{
				study.RecordOpportunity(response, clock.ElapsedSeconds, replay: true);
				audienceCoordinator?.HandleIndependentReaction(response);
			}
		}

		private async Task StartInternalAsync(CancellationToken cancellationToken)
		{
			qaTimelinePresentationEnd = null;
			qaTimelineRealtime = 0;
			presenterGaze.Reset();
			StudyAudienceFinished = false;
			pendingSlideTransition = -1;
			lastChangedSlide = -1;
			lastSlideChangeTime = 0.0;
			visualSlideFlags = null;
			imageLedSlideFlags = null;
			continuousQuietSeconds = 0f;
			quietEvidenceCaptureEnd = -1;
			audienceSpeechTurnActive = false;
			audienceSpeechTurnEndedAt = double.NegativeInfinity;
			study = (AudienceExperiment.IsStudyRound(gameObject.scene.name) ? AudienceExperiment.Study : null);
			if (study != null)
			{
				study.HasPresenterResumed = (int capture) => audienceSpeechTurnActive || PresenterResumed(capture);
				study.HasLiveSpeechPause = () => !audienceSpeechTurnActive && (bool)audioCapture && audioCapture.HasBackchannelSpeechPause();
				study.HasLiveComprehensionPause = () => !audienceSpeechTurnActive && (bool)audioCapture && audioCapture.HasBackchannelSpeechPause(6);
				study.HasLiveBackchannelAudio = () => !audienceSpeechTurnActive && (bool)audioCapture && audioCapture.IsRecording;
			}
			audienceCoordinator?.SetStudyRecorder(study);
			questionFlowStarted = false;
			questionRetryAllowed = true;
			presentationFinalizedForQuestions = false;
			int attempt = ++startAttempt;
			Stopwatch startup = Stopwatch.StartNew();
			string phase = "configuration";
			study?.Record(new StudyEvent
			{
				event_type = "round_start_attempt",
				start_attempt = attempt,
				evc_server_base_url = environmentConfig?.ServerBaseUrl
			});
			SetState(PresentationFlowState.Starting, string.Empty);
			try
			{
				updateService?.Dispose();
				updateService = null;
				questionService = null;
				reportService = null;
				CurrentReport = null;
				Questions = Array.Empty<GeneratedQuestion>();
				liveAudienceReply = false;
				liveHesitationSignal = null;
				sendQuietEvidence = false;
				if (study?.Condition == "B")
				{
					phase = "control_replay_local";
					apiClient = null;
					sessionService = null;
					// Keep local pause detection for the shared gaze prompt and audio playback.
					await StartRoundMicrophoneAsync(attempt, startup, cancellationToken);
					audioCapture.DiscardPendingSamples();
					RecordAudienceSeats(FindFirstObjectByType<AudienceSeating>());
					audienceCoordinator?.SetServerMode(enabled: true);
					StartRoundClock(attempt, startup, "control_replay_local");
					return;
				}
				if (environmentConfig == null)
				{
					throw new InvalidOperationException("EVC 환경 설정이 없습니다.");
				}
				if (!environmentConfig.TryValidate(out var configError))
				{
					throw new InvalidOperationException(configError);
				}
				if (!PresentationSessionContext.Current.HasPresentation)
				{
					throw new InvalidOperationException("발표 자료가 준비되지 않았습니다.");
				}
				Func<CancellationToken, Task> ensureLocalReady = null;
				if (EvcEnvironmentConfig.UseLocalRecordingServer && EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync != null)
				{
					ensureLocalReady = EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync;
				}
				if (ensureLocalReady != null)
				{
					phase = "local_server_health";
					await ensureLocalReady(cancellationToken);
					study?.Record(new StudyEvent
					{
						event_type = "round_start_ready",
						startup_phase = phase,
						start_attempt = attempt,
						startup_elapsed_sec = startup.Elapsed.TotalSeconds
					});
				}
				apiClient = new UnityWebRequestEvcApiClient(environmentConfig);
				sessionService = new EvcSessionService(apiClient, PresentationSessionContext.Current);
				updateService = new EvcUpdateService(apiClient, PresentationSessionContext.Current, sessionService, useRandomAudienceReactions ? null : audienceCoordinator, environmentConfig.TransientRetryCount, null, study, clock, (double at) =>
				{
					if (study == null && !useRandomAudienceReactions && !StudyAudienceFinished && State == PresentationFlowState.Running && !clock.IsPaused && clock.ElapsedSeconds - at <= 3.5)
					{
						HumorDetected?.Invoke();
					}
				}, (string id, string cue, AudioSegmentPayload payload, AudienceUpdateDto[] audiences) =>
				{
					if (!useRandomAudienceReactions && study != null && cue != "clarify" && State == PresentationFlowState.Running && !clock.IsPaused && clock.ElapsedSeconds - payload.SpeechEndSeconds <= 1.5)
					{
						audienceCoordinator?.ProtectBackgroundGestures(1.4);
					}
					if (CanReplyToAudienceQuestion)
					{
						Action<string, string, double, int, bool, AudienceUpdateDto[]> action = AudienceQuestionDetected;
						if (action != null)
						{
							double speechEndSeconds = payload.SpeechEndSeconds;
							int captureEndPosition = payload.CaptureEndPosition;
							Task<bool> task = payload.Audio?.StreamingTranscription;
							action(id, cue, speechEndSeconds, captureEndPosition, task != null && !task.Result, audiences);
						}
					}
				}, (string id, AudioSegmentPayload payload) =>
				{
					reactionPoller?.NotifyAppraisalReady();
					if (CanReplyToAudienceQuestion)
					{
						AudienceSpeechEvaluated?.Invoke(id, payload);
					}
				}, (AudioSegmentPayload payload) =>
				{
					if (!useRandomAudienceReactions && State == PresentationFlowState.Running && !StudyAudienceFinished && !clock.IsPaused)
					{
						ImportantSlideExplained?.Invoke(payload.StudySlideIndex, payload.SpeechEndSeconds);
					}
				});
				questionService = new PresentationQuestionService(apiClient, PresentationSessionContext.Current, updateService, environmentConfig.TransientRetryCount);
				reportService = new PresentationReportService(apiClient, PresentationSessionContext.Current, updateService, environmentConfig.TransientRetryCount);
				phase = "microphone";
				await StartRoundMicrophoneAsync(attempt, startup, cancellationToken);
				phase = "smart_start";
				BinaryFileDto slideFile = ((study == null) ? null : AudienceExperiment.StudySlideFile);
				int? audienceSeed = AudienceExperiment.SeedFor(gameObject.scene.name);
				AudienceSeating seating = UnityEngine.Object.FindFirstObjectByType<AudienceSeating>();
				int audienceCount = seating ? seating.members.Length : (study == null ? 6 : 10);
				AudiencePlacement[] placements = seating ? seating.GetScenePlacements() : null;
				bool linkPin = study == null && !useRandomAudienceReactions;
				SmartStartResponse startResponse;
				try
				{
					startResponse = await sessionService.StartAsync(slideFile, audienceSeed, cancellationToken, linkPin, audienceCount, placements);
				}
				catch (EvcApiException ex) when (study != null && ensureLocalReady != null && ((ex.Kind == EvcErrorKind.Network && ex.HttpStatus == 0L) || ex.HttpStatus == 503))
				{
					study.Record(new StudyEvent
					{
						event_type = "round_start_retry",
						startup_phase = phase,
						start_attempt = attempt,
						startup_elapsed_sec = startup.Elapsed.TotalSeconds,
						technical_error_code = ex.Kind.ToString(),
						reason = ex.ErrorCode,
						http_status = ex.HttpStatus
					});
					phase = "local_server_recovery";
					await ensureLocalReady(cancellationToken);
					phase = "smart_start";
					startResponse = await sessionService.StartAsync(slideFile, audienceSeed, cancellationToken, linkPin, audienceCount, placements);
				}
				study?.Record(new StudyEvent
				{
					event_type = "round_start_ready", startup_phase = phase,
					start_attempt = attempt, startup_elapsed_sec = startup.Elapsed.TotalSeconds
				});
				phase = "session_validation";
				int displayedSlides = ((study != null) ? AudienceExperiment.StudySlides.Length : 0);
				string flags = startResponse.visual_slide_flags;
				int num;
				if (displayedSlides > 0)
				{
					string text = flags;
					if (text != null && text.Length == displayedSlides)
					{
						num = (flags.All((char flag) => flag == '0' || flag == '1') ? 1 : 0);
						goto IL_0b13;
					}
				}
				num = 0;
				goto IL_0b13;
				IL_0b96:
				int num2;
				if (num2 != 0)
				{
					imageLedSlideFlags = flags;
				}
				LocalMaxSegmentSeconds = ((UsesSpeechPauseSegmentation && startResponse.study_settings?.llm_provider == "jev") ? 1.5f : 4f);
				int textSlides = startResponse.slides?.Count((StudySlideInfo slide) => !string.IsNullOrWhiteSpace(slide?.text)) ?? (-1);
				if (slideFile != null && startResponse.slide_count != displayedSlides)
				{
					study.Record(new StudyEvent
					{
						event_type = "slide_context_validation_failed",
						slide_count = displayedSlides,
						server_slide_count = startResponse.slide_count,
						slide_context_status = "page_count_mismatch"
					});
					throw new EvcApiException(EvcErrorKind.InvalidResponse, "study_slide_count_mismatch", 200L, "The evaluation server returned a different page count from the study deck.");
				}
				if (study != null && !useRandomAudienceReactions && !startResponse.independent_reactions)
				{
					throw new InvalidOperationException("서버가 실험용 청중 반응을 지원하지 않습니다.");
				}
				seating?.ApplyServerProfiles(startResponse.audiences, placements != null, study == null && placements != null);
				audienceCoordinator?.SetAudiencePresets(useRandomAudienceReactions ? null : startResponse.audiences);
				sendQuietEvidence = study != null && !useRandomAudienceReactions && startResponse.supports_quiet_evidence;
				quietGraceSeconds = (UsesShortQuietGrace(startResponse.study_settings?.reaction_policy_version) ? 2f : 4f);
				liveAudienceReply = (startResponse.study_settings?.live_audience_reply ?? false) && Uri.TryCreate(environmentConfig.ServerBaseUrl, UriKind.Absolute, out var liveReplyServer) && liveReplyServer.IsLoopback;
				IEvcApiClient evcApiClient = apiClient;
				if (evcApiClient is UnityWebRequestEvcApiClient replyClient)
				{
					replyClient.PrepareLiveReplyDrafts = liveAudienceReply && !useRandomAudienceReactions;
					replyClient.LiveReplyVoiceHint = LiveReplyVoiceHint;
				}
				if (study != null && !useRandomAudienceReactions && !sendQuietEvidence)
				{
					UnityEngine.Debug.LogWarning("[EVC] 서버가 무음 시간에 따른 상태 변화를 지원하지 않습니다.");
				}
				study?.Record(new StudyEvent
				{
					event_type = "server_session_started",
					speech_language = SpeechLanguage,
					evc_session_id = startResponse.session_id,
					audience_profiles = startResponse.audiences,
					audience_seed = startResponse.seed,
					evc_server_base_url = environmentConfig.ServerBaseUrl,
					server_settings = startResponse.study_settings,
					slide_count = displayedSlides,
					server_slide_count = startResponse.slide_count,
					server_text_slide_count = textSlides,
					slide_context_status = ((slideFile == null) ? "no_pdf" : ((textSlides < 0) ? "pdf_text_unverified" : ((textSlides == 0) ? "pdf_no_extractable_text" : ((textSlides < displayedSlides) ? "pdf_partial_text" : "pdf_registered"))))
				});
				RecordAudienceSeats(seating);
				audienceCoordinator?.SetServerMode(enabled: true);
				if (study != null)
				{
					audioCapture.DiscardPendingSamples();
				}
				evcApiClient = apiClient;
				UnityWebRequestEvcApiClient streamingClient = evcApiClient as UnityWebRequestEvcApiClient;
				if (streamingClient != null && streamingClient.CanStreamTranscription)
				{
					PresentationSessionContext context = PresentationSessionContext.Current;
					string speechLanguage = SpeechLanguage;
					liveHesitationSignal = ((study?.Condition == "A" && !useRandomAudienceReactions) ? new int[1] : null);
					lastLiveHesitationReaction = (lastFinalHesitationReaction = (lastLiveHesitationEnded = double.NegativeInfinity));
					int[] signal = liveHesitationSignal;
					Action<bool> onHesitationChanged = ((signal == null) ? null : ((Action<bool>)((bool hesitant) =>
					{
						Interlocked.Exchange(ref signal[0], hesitant ? 1 : 2);
					})));
					audioCapture.ConfigureLiveTranscription((int rate) => streamingClient.OpenTranscriptionStream(context.SessionId, context.SessionToken, rate, speechLanguage, onHesitationChanged, UsesSpeechPauseSegmentation && startResponse.study_settings?.llm_provider == "jev"));
				}
				StartRoundClock(attempt, startup);
				if (!useRandomAudienceReactions && startResponse.independent_reactions && audienceCoordinator != null)
				{
					reactionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
					PresentationSessionContext session = PresentationSessionContext.Current;
					reactionPoller = new AudienceReactionPoller((IAudienceReactionClient)apiClient);
					reactionPoller.RunAsync(session.SessionId, session.SessionToken, clock, () => State == PresentationFlowState.Running || State == PresentationFlowState.Paused, (AudienceReactionResponse response) =>
					{
						study?.Record(new StudyEvent
						{
							event_type = "reaction_poll",
							request_id = response.request_id,
							time_sec = response.accepted_client_time_s,
							received_sec = clock.ElapsedSeconds,
							step = response.sequence
						});
						AudienceReactionCoordinator.PlanBackchannel(response, study != null && study.Condition == "A" && response.accepted_client_time_s < 20.0);
						if ((response.audiences?.Length ?? 0) > 0 || (response.commands?.Length ?? 0) > 0)
						{
							study?.RecordOpportunity(response, clock.ElapsedSeconds, replay: false);
						}
						var isCurrent = study != null ? FilterStudyReactionCommands(response) : null;
						audienceCoordinator.HandleIndependentReaction(response, isCurrent);
					}, (string message) =>
					{
						study?.Record(new StudyEvent
						{
							event_type = "technical_error",
							time_sec = clock.ElapsedSeconds,
							source = "reaction_poll",
							technical_error_code = "poll_failed"
						});
						UnityEngine.Debug.LogWarning("[EVC] " + message);
					}, reactionCancellation.Token, UsesSpeechPauseSegmentation ? 100 : 250);
				}
				else if (!useRandomAudienceReactions && !startResponse.independent_reactions)
				{
					UnityEngine.Debug.LogWarning("[EVC] 서버가 청중별 평가 주기를 아직 지원하지 않습니다. 서버 변경 사항을 배포해야 적용됩니다.");
				}
				return;
				IL_0b13:
				if (num != 0)
				{
					visualSlideFlags = flags;
				}
				flags = startResponse.image_led_slide_flags;
				if (visualSlideFlags != null)
				{
					string text2 = flags;
					if (text2 != null && text2.Length == displayedSlides)
					{
						num2 = (flags.All((char flag) => flag == '0' || flag == '1') ? 1 : 0);
						goto IL_0b96;
					}
				}
				num2 = 0;
				goto IL_0b96;
			}
			catch (Exception ex2) when (!(ex2 is OperationCanceledException))
			{
				EvcApiException api = ex2 as EvcApiException;
				study?.Record(new StudyEvent
				{
					event_type = "technical_error",
					source = "round_start",
					technical_error_code = (api?.Kind.ToString() ?? ex2.GetType().Name),
					reason = api?.ErrorCode,
					http_status = (api?.HttpStatus ?? 0),
					startup_phase = phase,
					start_attempt = attempt,
					startup_elapsed_sec = startup.Elapsed.TotalSeconds,
					evc_server_base_url = environmentConfig?.ServerBaseUrl
				});
				audioCapture?.StopCapture();
				audienceCoordinator?.SetServerMode(enabled: false);
				clock.Stop();
				SetState(PresentationFlowState.Failed, ToUserMessage(ex2));
				throw;
			}
		}

		private async Task StartRoundMicrophoneAsync(int attempt, Stopwatch startup, CancellationToken cancellationToken)
		{
			if (!audioCapture)
				throw new InvalidOperationException("오디오 캡처가 연결되지 않았습니다.");
			audioCapture.ConfigureLiveTranscription(null);
			if (!await audioCapture.StartCaptureAsync(cancellationToken))
				throw new InvalidOperationException(audioCapture.PermissionState == MicrophonePermissionState.Denied
					? "마이크 권한이 거부되었습니다."
					: "마이크 입력을 시작하지 못했습니다. 연결과 입력 장치를 확인해 주세요.");
			study?.Record(new StudyEvent
			{
				event_type = "round_start_ready", startup_phase = "microphone",
				start_attempt = attempt, startup_elapsed_sec = startup.Elapsed.TotalSeconds
			});
		}

		private void RecordAudienceSeats(AudienceSeating seating)
		{
			if (study == null || !seating) return;
			foreach (AudienceAgent agent in seating.members)
			{
				AudienceSeat seat = agent.GetComponent<AudienceSeatAssignment>()?.Seat;
				study.Record(new StudyEvent
				{
					event_type = "audience_seat",
					agent_id = agent.AgentId,
					actor_name = agent.name,
					seat_id = seat?.SeatId,
					has_laptop = seat && seat.HasLaptop,
					has_notebook = seat && seat.HasNotebook,
					takes_notes = seat && seat.TakesNotes,
					writing_instrument = seat && seat.HasNotebook ? (seat.UsesPencil ? "pencil" : "pen") : "none"
				});
			}
		}

		private void StartRoundClock(int attempt, Stopwatch startup, string source = null)
		{
			clock.Start();
			SetState(PresentationFlowState.Running, string.Empty);
			study?.Record(new StudyEvent
			{
				event_type = "round_started",
				source = source,
				start_attempt = attempt,
				startup_elapsed_sec = startup.Elapsed.TotalSeconds,
				audience_pacing_version = AudienceReactionCoordinator.StudyPacingVersion
			});
		}

		private Func<bool> FilterStudyReactionCommands(AudienceReactionResponse response)
		{
			if (response.commands == null || response.commands.Length == 0)
			{
				return null;
			}
			string text = response.study_decision?.intended_trigger;
			int num;
			switch (text)
			{
			default:
				num = ((response.study_decision?.input_feature_code == "slide_evidence_review") ? 1 : 0);
				break;
			case "slide_topic_mismatch":
			case "slide_hard_to_read":
			case "slide_hard_to_follow":
			case "understanding_check_slide":
			case "recording_compares_slide":
				num = 1;
				break;
			}
			int num2;
			if (num != 0)
			{
				ReactionTriggerThreshold trigger_threshold = response.study_decision.trigger_threshold;
				if (trigger_threshold != null)
				{
					num2 = ((trigger_threshold.evidence_slide_index != CurrentSlideIndex) ? 1 : 0);
					goto IL_00e9;
				}
			}
			num2 = 0;
			goto IL_00e9;
			IL_00e9:
			bool expiredSlide = (byte)num2 != 0;
			int num3;
			switch (text)
			{
			default:
				if (!(response.study_decision?.input_feature_code == "prolonged_silence"))
				{
					if (text == "sustained_boredom_yawn")
					{
						ReactionTriggerThreshold trigger_threshold2 = response.study_decision.trigger_threshold;
						num3 = ((trigger_threshold2 != null && trigger_threshold2.yawn_quiet_sec > 0f) ? 1 : 0);
					}
					else
					{
						num3 = 0;
					}
					break;
				}
				goto case "sustained_quiet_check";
			case "sustained_quiet_check":
			case "sustained_quiet_disengagement":
			case "sustained_quiet_rear_conversation":
			case "sustained_quiet_device_check":
				num3 = 1;
				break;
			}
			bool flag = (byte)num3 != 0;
			bool expiredQuiet = flag && QuietTurnEnded;
			bool repeatedHesitation = (text is "sustained_hesitation" or "sustained_quiet_check") &&
				clock.ElapsedSeconds - lastLiveHesitationReaction < 8.0;
			bool resumedAfterHesitation = text == "sustained_hesitation" && clock.ElapsedSeconds - lastLiveHesitationEnded < 3.0;
			if (text == "sustained_hesitation" && !repeatedHesitation && !resumedAfterHesitation)
			{
				lastFinalHesitationReaction = clock.ElapsedSeconds;
			}
			bool allowPhoto = visualSlideFlags == null && lastChangedSlide >= 0 && clock.ElapsedSeconds - lastSlideChangeTime <= 2.5 && text == "slide_transition";
			bool allowTyping = response.study_decision?.input_feature_code == "speech_recording_cue" || (response.study_decision?.input_feature_code == "speech_point" && AudienceReactionCoordinator.IsRecordingPoint(text)) || text == "utterance_boundary" || text == "silence_or_pause";
			response.commands = response.commands.Where((UnityCommandDto command) =>
			{
				string text2 = command?.selected_variation_id;
				bool staleAttentionGaze = (command?.action_id is "gaze_head.presenter_attention_drift" or
					"gaze_head.presenter_attention_return" or "gaze_head.attention_slide_refocus") &&
					response.study_decision?.trigger_threshold is { } attentionContext &&
					attentionContext.evidence_slide_index != CurrentSlideIndex;
				bool flag2 = text2 != null && ((!allowPhoto && text2.StartsWith("ACT_02.", StringComparison.Ordinal)) || (!allowTyping && text2.StartsWith("ACT_01.", StringComparison.Ordinal)));
				if (flag2 | expiredSlide | expiredQuiet | repeatedHesitation | resumedAfterHesitation | staleAttentionGaze)
				{
					StudyRecorder studyRecorder = study;
					string request_id = response.request_id;
					UnityCommandDto command2 = command;
					double elapsedSeconds = clock.ElapsedSeconds;
					string error = ((expiredSlide || staleAttentionGaze) ? "slide_changed_since_evaluation" : (repeatedHesitation ? "live_hesitation_already_shown" : (resumedAfterHesitation ? "speaker_resumed_after_hesitation" : ((!expiredQuiet) ? "prop_reaction_outside_context" : (audienceSpeechTurnActive ? "audience_speech_turn" : "speaker_resumed_after_quiet")))));
					studyRecorder.RecordCommand(request_id, command2, elapsedSeconds, error);
				}
				return !flag2 && !expiredSlide && !expiredQuiet && !repeatedHesitation && !resumedAfterHesitation && !staleAttentionGaze;
			}).ToArray();
			if (!flag || response.commands.Length == 0)
				return null;
			int quietCaptureEnd = quietEvidenceCaptureEnd;
			return () => !audienceSpeechTurnActive && !PresenterResumed(quietCaptureEnd);
		}

		private static string ToUserMessage(Exception exception)
		{
			if (exception is EvcApiException ex)
			{
				return ex.Kind switch
				{
					EvcErrorKind.Unauthorized => "AI 세션이 만료되었습니다. 다시 시작해주세요.", 
					EvcErrorKind.NotFound => "AI 세션 또는 질문 결과를 찾을 수 없습니다.", 
					EvcErrorKind.Conflict => "AI 세션 상태가 변경되었습니다. 잠시 후 다시 시도해주세요.", 
					EvcErrorKind.Timeout => "AI 서버 응답이 지연되고 있습니다. 다시 시도해주세요.", 
					EvcErrorKind.Network => "네트워크 연결을 확인해주세요.", 
					EvcErrorKind.Validation => "발표 데이터 또는 오디오 형식을 확인해주세요.", 
					EvcErrorKind.PayloadTooLarge => "녹음 구간이 너무 큽니다.", 
					EvcErrorKind.UnsupportedMediaType => "지원하지 않는 오디오 형식입니다.", 
					EvcErrorKind.RateLimited => "요청이 많습니다. 잠시 후 다시 시도해주세요.", 
					EvcErrorKind.ProviderUnavailable => "질문 생성 서버를 사용할 수 없습니다. 다시 시도해주세요.", 
					EvcErrorKind.ServerError => "AI 서버에 일시적인 문제가 있습니다. 다시 시도해주세요.", 
					_ => "AI 발표 세션을 처리하지 못했습니다.", 
				};
			}
			return exception.Message;
		}

		private void SetState(PresentationFlowState state, string message)
		{
			if (State != state)
			{
				if (liveHesitationSignal != null)
				{
					Interlocked.Exchange(ref liveHesitationSignal[0], 0);
				}
				liveHesitationStarted = liveHesitationSeen = activeHesitationEpisode = double.NegativeInfinity;
				audioCapture?.ResetFragmentedSpeech();
			}
			if (State != state && state != PresentationFlowState.Stopped)
			{
				study?.Record(new StudyEvent
				{
					event_type = "flow_state",
					status = state.ToString(),
					time_sec = clock.ElapsedSeconds
				});
			}
			if (state != PresentationFlowState.Running && state != PresentationFlowState.Paused)
			{
				reactionCancellation?.Cancel();
				reactionCancellation?.Dispose();
				reactionCancellation = null;
				reactionPoller = null;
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

		private static bool UsesShortQuietGrace(string policyVersion)
		{
			if (policyVersion == "jev-staged-quiet-v5")
			{
				return true;
			}
			if (policyVersion == null || !policyVersion.StartsWith("jev-content-backchannel-v", StringComparison.Ordinal))
			{
				return false;
			}
			ReadOnlySpan<char> s = MemoryExtensions.AsSpan(policyVersion, "jev-content-backchannel-v".Length);
			if (s.IsEmpty || s.Length > 3 || s[0] == '0')
			{
				return false;
			}
			int result;
			return int.TryParse(s, NumberStyles.None, null, out result) && (result == 6 || result == 7 || result == 8 || result == 11 || result == 18 || result >= 57);
		}

		private async void OnApplicationPause(bool paused)
		{
			if (lifetimeCancellation == null || lifetimeCancellation.IsCancellationRequested || StudyAudienceFinished)
			{
				return;
			}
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

		private static int NormalizeServerSlideIndex(int requestedIndex)
		{
			int slideCount = PresentationSessionContext.Current.SlideCount;
			if (slideCount <= 0)
			{
				return 0;
			}
			return Math.Max(0, Math.Min(requestedIndex, slideCount - 1));
		}

		public async Task<ReportFeedback> FinishReportAsync(int plannedSeconds, int qaSeconds, CancellationToken cancellationToken, string qaEndReason = null, int qaRequestedCount = 0)
		{
			if (reportService == null)
			{
				throw new InvalidOperationException("EVC 리포트 서비스가 준비되지 않았습니다.");
			}
			UnityEngine.Debug.Log("[EVC] AI 리포트 생성 요청\n발표 예정 시간: " + plannedSeconds + "초\n질의응답 시간: " + qaSeconds + "초");
			CurrentReport = await reportService.FinishAfterLastSegmentAsync(plannedSeconds, qaSeconds, cancellationToken, qaEndReason, qaRequestedCount);
			UnityEngine.Debug.Log("[EVC] AI 리포트 생성 완료\n종합 점수: " + CurrentReport.score.overall_score + "\n참여도: " + CurrentReport.score_card.scores.engagement + "\n명확도: " + CurrentReport.score_card.scores.clarity + "\n신뢰도: " + CurrentReport.score_card.scores.credibility);
			return CurrentReport;
		}
	}
}
