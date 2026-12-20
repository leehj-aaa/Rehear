using Rehear.Evc.Audience;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using Rehear.Evc.Session;
using Rehear.Evc.Transport;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using System.Threading;
using System;
using UnityEngine;

namespace Rehear.Evc.Update
{
	public sealed class AudioSegmentPayload
	{
		public BinaryFileDto Audio;

		public float QuietSeconds;

		public float? GazeDeliveryScore;
		public float? AudienceGazeRatio;

		public double ClientTimeSeconds;

		public double SpeechEndSeconds;

		public int CaptureEndPosition = -1;

		public int SlideIndex;

		public int StudySlideIndex;

		public string UtterancePosition;

		public string Language = "ko-KR";
	}
}

namespace Rehear.Evc.Update
{
	public sealed class EvcUpdateService : IDisposable
	{
		private readonly object gate = new object();

		private readonly IEvcApiClient apiClient;

		private readonly PresentationSessionContext context;

		private readonly EvcSessionService sessionService;

		private readonly IAudienceCommandSink commandSink;

		private readonly int maxTransientRetries;

		private readonly Func<int, CancellationToken, Task> retryDelay;

		private readonly StudyRecorder study;

		private readonly IPresentationClock studyClock;

		private readonly Action<double> onHumorCue;

		private readonly Action<string, string, AudioSegmentPayload, AudienceUpdateDto[]> onAudienceQuestion;

		private readonly Action<string, AudioSegmentPayload> onSpeechEvaluated;

		private readonly Action<AudioSegmentPayload> onImportantSlide;

		private readonly CancellationTokenSource lifetimeCancellation = new CancellationTokenSource();

		private Task queueTail = Task.CompletedTask;

		private bool accepting = true;

		private bool disposed;

		private double lastClientTime;

		private Exception queueFailure;
		private readonly Queue<(AudioSegmentPayload Payload, string RequestId)> recoverySegments =
			new Queue<(AudioSegmentPayload Payload, string RequestId)>();
		private readonly SemaphoreSlim recoveryGate = new SemaphoreSlim(1, 1);

		public int PendingRecoveryCount
		{
			get { lock (gate) return recoverySegments.Count; }
		}

		private int pendingCount;

		private int succeededCount;

		private int failedCount;

		private double lastProcessingMilliseconds;

		public bool IsAccepting
		{
			get
			{
				lock (gate)
				{
					return accepting && !disposed;
				}
			}
		}

		public int PendingCount
		{
			get
			{
				lock (gate)
				{
					return pendingCount;
				}
			}
		}

		public int SucceededCount
		{
			get
			{
				lock (gate)
				{
					return succeededCount;
				}
			}
		}

		public int FailedCount
		{
			get
			{
				lock (gate)
				{
					return failedCount;
				}
			}
		}

		public double LastProcessingMilliseconds
		{
			get
			{
				lock (gate)
				{
					return lastProcessingMilliseconds;
				}
			}
		}

		public EvcUpdateService(IEvcApiClient apiClient, PresentationSessionContext context, EvcSessionService sessionService, IAudienceCommandSink commandSink, int maxTransientRetries = 2, Func<int, CancellationToken, Task> retryDelay = null, StudyRecorder study = null, IPresentationClock studyClock = null, Action<double> onHumorCue = null, Action<string, string, AudioSegmentPayload, AudienceUpdateDto[]> onAudienceQuestion = null, Action<string, AudioSegmentPayload> onSpeechEvaluated = null, Action<AudioSegmentPayload> onImportantSlide = null)
		{
			this.apiClient = apiClient ?? throw new ArgumentNullException("apiClient");
			this.context = context ?? throw new ArgumentNullException("context");
			this.sessionService = sessionService ?? throw new ArgumentNullException("sessionService");
			this.commandSink = commandSink;
			this.maxTransientRetries = Math.Max(0, maxTransientRetries);
			this.retryDelay = retryDelay ?? new Func<int, CancellationToken, Task>(DefaultRetryDelayAsync);
			this.study = study;
			this.studyClock = studyClock;
			this.onHumorCue = onHumorCue;
			this.onAudienceQuestion = onAudienceQuestion;
			this.onSpeechEvaluated = onSpeechEvaluated;
			this.onImportantSlide = onImportantSlide;
		}

		public Task<EvcUpdateResponse> EnqueueAsync(AudioSegmentPayload payload, CancellationToken cancellationToken)
		{
			ValidatePayload(payload);
			lock (gate)
			{
				ThrowIfDisposed();
				if (!accepting)
				{
					throw new InvalidOperationException("The EVC update queue no longer accepts segments.");
				}
				string requestId = payload.Audio?.StreamingRequestId ?? Guid.NewGuid().ToString("D");
				Task previous = queueTail;
				pendingCount++;
				Task<EvcUpdateResponse> task = ProcessAfterAsync(previous, payload, requestId, cancellationToken);
				queueTail = RetainFailureAsync(task, payload, requestId);
				return task;
			}
		}

		public void StopAccepting()
		{
			lock (gate)
			{
				accepting = false;
			}
		}

		public async Task WhenIdleAsync(CancellationToken cancellationToken)
		{
			await recoveryGate.WaitAsync(cancellationToken);
			try
			{
				Task tail;
				lock (gate) tail = queueTail;
				await AwaitWithCancellationAsync(tail, cancellationToken);

				while (true)
				{
					(AudioSegmentPayload Payload, string RequestId) segment;
					lock (gate)
					{
						if (recoverySegments.Count == 0) return;
						if (accepting)
							throw new InvalidOperationException("음성 구간을 복구하기 전에 녹음을 종료해주세요.", queueFailure);
						segment = recoverySegments.Peek();
						pendingCount++;
					}
					try
					{
						await ProcessAfterAsync(Task.CompletedTask, segment.Payload, segment.RequestId, cancellationToken, recovering: true);
					}
					catch (Exception ex)
					{
						lock (gate) queueFailure = ex;
						throw;
					}
					lock (gate)
					{
						recoverySegments.Dequeue();
						if (recoverySegments.Count == 0) queueFailure = null;
					}
				}
			}
			finally { recoveryGate.Release(); }
		}

		public void Dispose()
		{
			Task tail;
			lock (gate)
			{
				if (disposed)
				{
					return;
				}
				disposed = true;
				accepting = false;
				tail = queueTail;
			}
			lifetimeCancellation.Cancel();
			DisposeCancellationAfterQueueAsync(tail, lifetimeCancellation);
		}

		private async Task<EvcUpdateResponse> ProcessAfterAsync(Task previous, AudioSegmentPayload payload, string requestId, CancellationToken callerCancellation, bool recovering = false)
		{
			Stopwatch stopwatch = Stopwatch.StartNew();
			bool succeeded = false;
			try
			{
				using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(callerCancellation, lifetimeCancellation.Token);
				CancellationToken cancellationToken = linked.Token;
				string language = (string.IsNullOrWhiteSpace(payload.Language) ? "ko-KR" : payload.Language);
				Task preparation = payload.Audio?.StreamingTranscription;
				IEvcTranscriptionPreparer preparer = default;
				int num;
				if (preparation == null && !previous.IsCompleted && !cancellationToken.IsCancellationRequested && payload.QuietSeconds <= 0f)
				{
					IEvcApiClient evcApiClient = apiClient;
					preparer = evcApiClient as IEvcTranscriptionPreparer;
					num = ((preparer?.CanPrepareTranscription ?? false) ? 1 : 0);
				}
				else
				{
					num = 0;
				}
				if (num != 0)
				{
					preparation = PrepareTranscriptionAsync(preparer, payload.Audio, language, requestId, cancellationToken);
				}
				await previous;
				lock (gate)
				{
					if (!recovering && queueFailure != null)
						throw new InvalidOperationException("이전 음성 구간의 복구가 필요합니다.", queueFailure);
				}
				if (preparation != null)
				{
					await preparation;
				}
				cancellationToken.ThrowIfCancellationRequested();
				Task<bool> task = payload.Audio?.StreamingTranscription;
				if (task != null && !task.Result)
				{
					UnityEngine.Debug.LogWarning("[EVC] 음성 스트리밍 응답이 없어 녹음 구간을 다시 인식합니다.");
				}
				if (!context.HasEvcSession)
				{
					throw new InvalidOperationException("EVC session has not started.");
				}
				if (payload.ClientTimeSeconds + 0.0001 < lastClientTime)
				{
					throw new InvalidOperationException("client_time_s must be monotonic.");
				}
				lastClientTime = Math.Max(lastClientTime, payload.ClientTimeSeconds);
				int expectedStep = context.Step;
				int slideIndex = Math.Max(0, payload.SlideIndex);
				if (context.SlideCount > 0)
				{
					slideIndex = Math.Min(slideIndex, context.SlideCount - 1);
				}
				EvcSegmentRequest request = new EvcSegmentRequest
				{
					session_id = context.SessionId,
					session_token = context.SessionToken,
					request_id = requestId,
					expected_step = expectedStep,
					client_time_s = lastClientTime,
					current_slide_index = slideIndex,
					utterance_position = payload.UtterancePosition,
					language = language,
					quiet_seconds = payload.QuietSeconds,
					gaze_delivery_score = payload.GazeDeliveryScore,
					audience_gaze_ratio = payload.AudienceGazeRatio,
					audio = payload.Audio
				};
				double segmentStart = payload.ClientTimeSeconds;
				if (study != null)
				{
					byte[] wav = payload.Audio?.bytes;
					double seconds = ((wav != null && wav.Length > 44) ? ((double)(wav.Length - 44) / (double)Math.Max(1, BitConverter.ToInt32(wav, 28))) : ((double)payload.QuietSeconds));
					segmentStart = Math.Max(0.0, payload.ClientTimeSeconds - seconds);
					study.Record(new StudyEvent
					{
						event_type = "audio_segment",
						request_id = requestId,
						slide_index = payload.StudySlideIndex,
						server_slide_index = slideIndex,
						segment_end_sec = payload.ClientTimeSeconds,
						segment_start_sec = segmentStart,
						has_gaze_delivery_score = request.gaze_delivery_score.HasValue,
						gaze_delivery_score = request.gaze_delivery_score.GetValueOrDefault(),
						reason = ((payload.QuietSeconds > 0f) ? "sustained_silence" : payload.UtterancePosition),
						time_sec = payload.ClientTimeSeconds
					});
				}
				int attempt = 0;
				EvcUpdateResponse response;
				while (true)
				{
					try
					{
						response = await apiClient.SendSegmentAsync(request, cancellationToken);
					}
					catch (EvcApiException ex)
					{
						EvcApiException exception = ex;
						cancellationToken.ThrowIfCancellationRequested();
						study?.Record(new StudyEvent
						{
							event_type = "technical_error",
							request_id = requestId,
							source = "audio_update",
							technical_error_code = exception.Kind.ToString(),
							reason = exception.ErrorCode,
							http_status = exception.HttpStatus,
							time_sec = studyClock.ElapsedSeconds
						});
						EvcSafeDiagnostics.RequestFailed("update", requestId, expectedStep, exception);
						if (exception.Kind == EvcErrorKind.Conflict && exception.ErrorCode == "step_conflict")
						{
							await sessionService.RestoreAsync(cancellationToken);
							if (!(ex is Exception source))
							{
								throw (Exception)ex;
							}
							ExceptionDispatchInfo.Capture(source).Throw();
						}
						if (!exception.IsTransient || attempt >= maxTransientRetries)
						{
							if (!(ex is Exception source2))
							{
								throw (Exception)ex;
							}
							ExceptionDispatchInfo.Capture(source2).Throw();
						}
						await retryDelay(attempt, cancellationToken);
						goto IL_0918;
					}
					break;
					IL_0918:
					attempt++;
				}
				cancellationToken.ThrowIfCancellationRequested();
				ValidateResponse(response, request);
				context.ConfirmUpdate(response, expectedStep);
				if (response.evaluation?.short_reason == "jev_evaluation_unavailable")
				{
					study?.Record(new StudyEvent
					{
						event_type = "technical_error",
						request_id = requestId,
						step = response.step,
						source = "audio_update",
						technical_error_code = "jev_evaluation_unavailable",
						time_sec = studyClock.ElapsedSeconds
					});
					UnityEngine.Debug.LogWarning("[EVC] Jev evaluation unavailable for step " + response.step + ". Transcript retained.");
				}
				string transcript = response.latest_speech?.Trim();
				study?.Record(new StudyEvent
				{
					event_type = "audio_evaluation",
					request_id = requestId,
					step = response.step,
					time_sec = payload.ClientTimeSeconds,
					received_sec = studyClock.ElapsedSeconds,
					segment_start_sec = segmentStart,
					segment_end_sec = payload.ClientTimeSeconds,
					speech_end_sec = payload.SpeechEndSeconds,
					utterance_position = payload.UtterancePosition,
					capture_end_position = payload.CaptureEndPosition,
					slide_index = payload.StudySlideIndex,
					server_slide_index = slideIndex,
					status = response.status,
					reason = ((payload.QuietSeconds > 0f) ? "sustained_silence" : response.no_op_reason),
					transcript_excerpt = ((!string.IsNullOrEmpty(transcript)) ? transcript.Substring(0, Math.Min(transcript.Length, 240)) : null),
					transcript = ((EvcEnvironmentConfig.UseLocalRecordingServer && study.HasRecordingConsent) ? transcript : null),
					speech_metrics = response.speech_metrics,
					evaluation = response.evaluation,
					audiences = response.audiences
				});
				if (!response.independent_reactions)
				{
					AudienceReactionCoordinator.PlanBackchannel(response.commands, response.audiences, payload.UtterancePosition);
					IAudienceCommandSink audienceCommandSink = commandSink;
					if (audienceCommandSink is IAudienceStateSink stateSink)
					{
						stateSink.HandleAudienceStates(response.audiences ?? Array.Empty<AudienceUpdateDto>());
					}
					commandSink?.HandleCommands(requestId, response.commands ?? Array.Empty<UnityCommandDto>());
				}
				if (payload.CaptureEndPosition >= 0 && !string.IsNullOrWhiteSpace(response.latest_speech))
				{
					onSpeechEvaluated?.Invoke(requestId, payload);
				}
				string cue = response.evaluation?.short_reason;
				if (payload.QuietSeconds <= 0f && cue != null && Array.IndexOf(cue.Split('|'), "important_slide_photo") >= 0)
				{
					onImportantSlide?.Invoke(payload);
				}
				if (cue == "deliberate_humor" || (cue?.StartsWith("deliberate_humor|", StringComparison.Ordinal) ?? false))
				{
					onHumorCue?.Invoke(payload.SpeechEndSeconds);
				}
				if (payload.CaptureEndPosition >= 0 && onAudienceQuestion != null && (cue?.Contains("live_question:") ?? false))
				{
					string[] array = cue.Split('|');
					foreach (string part in array)
					{
						int num2;
						switch (part)
						{
						default:
							num2 = ((part == "live_question:clarify") ? 1 : 0);
							break;
						case "live_question:reply_yes":
						case "live_question:reply_no":
						case "live_question:audio_check":
						case "live_question:simple_ack":
						case "live_question:open_question":
						case "live_question:invite_question":
							num2 = 1;
							break;
						}
						if (num2 != 0)
						{
							onAudienceQuestion(requestId, part.Substring("live_question:".Length), payload, response.audiences);
						}
					}
				}
				succeeded = true;
				return response;
			}
			finally
			{
				stopwatch.Stop();
				lock (gate)
				{
					pendingCount = Math.Max(0, pendingCount - 1);
					if (succeeded)
					{
						succeededCount++;
					}
					else
					{
						failedCount++;
					}
					lastProcessingMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
					_ = pendingCount;
				}
				if (!succeeded)
				{
				}
			}
		}

		private async Task PrepareTranscriptionAsync(IEvcTranscriptionPreparer preparer, BinaryFileDto audio, string language, string requestId, CancellationToken cancellationToken)
		{
			try
			{
				await preparer.PrepareTranscriptionAsync(context.SessionId, context.SessionToken, requestId, audio, language, cancellationToken);
			}
			catch (EvcApiException ex)
			{
				EvcApiException exception = ex;
				EvcSafeDiagnostics.RequestFailed("prepare-transcription", requestId, context.Step, exception);
			}
		}

		private static void ValidatePayload(AudioSegmentPayload payload)
		{
			if (payload == null)
			{
				throw new ArgumentNullException("payload");
			}
			if (payload.QuietSeconds <= 0f && (payload.Audio == null || !payload.Audio.IsValid))
			{
				throw new ArgumentException("Segment requires valid audio or measured quiet time.", "payload");
			}
			if (payload.ClientTimeSeconds < 0.0)
			{
				throw new ArgumentOutOfRangeException("payload", "Client time cannot be negative.");
			}
			if (!string.IsNullOrWhiteSpace(payload.UtterancePosition) && !EvcContractRules.IsUtterancePosition(payload.UtterancePosition))
			{
				throw new ArgumentException("Unsupported utterance position.", "payload");
			}
		}

		private static void ValidateResponse(EvcUpdateResponse response, EvcSegmentRequest request)
		{
			if (response == null || response.session_id != request.session_id || response.request_id != request.request_id || (response.step != request.expected_step + 1 && (response.step != request.expected_step || !(response.no_op_reason == "empty_transcript"))))
			{
				throw new EvcApiException(EvcErrorKind.InvalidResponse, "invalid_update", 200L, "EVC update 응답의 세션 또는 step이 올바르지 않습니다.");
			}
			if (response.commands == null)
			{
				response.commands = Array.Empty<UnityCommandDto>();
			}
		}

		private async Task RetainFailureAsync(Task task, AudioSegmentPayload payload, string requestId)
		{
			try { await task; }
			catch (Exception ex)
			{
				lock (gate)
				{
					if (disposed) return;
					if (queueFailure == null) queueFailure = ex;
					recoverySegments.Enqueue((payload, requestId));
				}
			}
		}

		private static async Task AwaitWithCancellationAsync(Task task, CancellationToken cancellationToken)
		{
			if (task.IsCompleted)
			{
				await task;
				return;
			}
			TaskCompletionSource<bool> cancellationSignal = new TaskCompletionSource<bool>();
			using (cancellationToken.Register(() =>
			{
				cancellationSignal.TrySetCanceled();
			}))
			{
				if (await Task.WhenAny(task, cancellationSignal.Task) != task)
				{
					cancellationToken.ThrowIfCancellationRequested();
				}
				await task;
			}
		}

		private static Task DefaultRetryDelayAsync(int attempt, CancellationToken cancellationToken)
		{
			int millisecondsDelay = Math.Min(2000, 250 * (1 << Math.Min(attempt, 3)));
			return Task.Delay(millisecondsDelay, cancellationToken);
		}

		private static async Task DisposeCancellationAfterQueueAsync(Task tail, CancellationTokenSource cancellation)
		{
			try
			{
				await tail;
			}
			finally
			{
				cancellation.Dispose();
			}
		}

		private void ThrowIfDisposed()
		{
			if (disposed)
			{
				throw new ObjectDisposedException("EvcUpdateService");
			}
		}
	}
}
