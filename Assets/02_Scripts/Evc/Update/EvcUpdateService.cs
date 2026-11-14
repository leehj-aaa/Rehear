using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using Rehear.Evc.Session;
using Rehear.Evc.Transport;

namespace Rehear.Evc.Update
{
    public sealed class AudioSegmentPayload
    {
        public BinaryFileDto Audio;
        public float QuietSeconds;
        public double ClientTimeSeconds;
        public int SlideIndex;
        public int StudySlideIndex;
        public string UtterancePosition;
        public string Language = "ko-KR";
    }

    public interface IAudienceCommandSink
    {
        void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands);
    }

    public interface IAudienceStateSink
    {
        void HandleAudienceStates(IReadOnlyList<AudienceUpdateDto> audiences);
    }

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
        private readonly CancellationTokenSource lifetimeCancellation = new CancellationTokenSource();
        private Task queueTail = Task.CompletedTask;
        private bool accepting = true;
        private bool disposed;
        private double lastClientTime;
        private Exception queueFailure;
        private int pendingCount;
        private int succeededCount;
        private int failedCount;
        private double lastProcessingMilliseconds;

        public EvcUpdateService(
            IEvcApiClient apiClient,
            PresentationSessionContext context,
            EvcSessionService sessionService,
            IAudienceCommandSink commandSink,
            int maxTransientRetries = 2,
            Func<int, CancellationToken, Task> retryDelay = null,
            StudyRecorder study = null, IPresentationClock studyClock = null, Action<double> onHumorCue = null)
        {
            this.apiClient = apiClient ?? throw new ArgumentNullException(nameof(apiClient));
            this.context = context ?? throw new ArgumentNullException(nameof(context));
            this.sessionService = sessionService ?? throw new ArgumentNullException(nameof(sessionService));
            this.commandSink = commandSink;
            this.maxTransientRetries = Math.Max(0, maxTransientRetries);
            this.retryDelay = retryDelay ?? DefaultRetryDelayAsync;
            this.study = study;
            this.studyClock = studyClock;
            this.onHumorCue = onHumorCue;
        }

        public bool IsAccepting
        {
            get { lock (gate) return accepting && !disposed; }
        }

        public int PendingCount
        {
            get { lock (gate) return pendingCount; }
        }

        public int SucceededCount
        {
            get { lock (gate) return succeededCount; }
        }

        public int FailedCount
        {
            get { lock (gate) return failedCount; }
        }

        public double LastProcessingMilliseconds
        {
            get { lock (gate) return lastProcessingMilliseconds; }
        }

        public Task<EvcUpdateResponse> EnqueueAsync(
            AudioSegmentPayload payload,
            CancellationToken cancellationToken)
        {
            ValidatePayload(payload);
            lock (gate)
            {
                ThrowIfDisposed();
                if (!accepting)
                    throw new InvalidOperationException("The EVC update queue no longer accepts segments.");

                var requestId = payload.Audio?.StreamingRequestId ?? Guid.NewGuid().ToString("D");
                var previous = queueTail;
                pendingCount++;
                var operation = ProcessAfterAsync(previous, payload, requestId, cancellationToken);
                queueTail = IgnoreFailureAsync(operation);
                return operation;
            }
        }

        public void StopAccepting()
        {
            lock (gate)
                accepting = false;
        }

        public async Task WhenIdleAsync(CancellationToken cancellationToken)
        {
            Task tail;
            lock (gate)
                tail = queueTail;

            await AwaitWithCancellationAsync(tail, cancellationToken);
            Exception failure;
            lock (gate)
            {
                failure = queueFailure;
                // 한 음성 조각의 실패가 질문/리포트 재시도를 영구적으로
                // 막지 않도록 소비한 실패 상태를 비운다.
                queueFailure = null;
            }

            if (failure != null)
            {
                UnityEngine.Debug.LogWarning(
                    "[EVC] 실패한 음성 조각을 제외하고 " +
                    "이미 처리된 데이터로 계속 진행합니다." +
                    "\n원인: " + failure.Message
                );
            }
        }

        public void Dispose()
        {
            Task tail;
            lock (gate)
            {
                if (disposed)
                    return;
                disposed = true;
                accepting = false;
                tail = queueTail;
            }

            lifetimeCancellation.Cancel();
            _ = DisposeCancellationAfterQueueAsync(tail, lifetimeCancellation);
        }

        private async Task<EvcUpdateResponse> ProcessAfterAsync(
            Task previous,
            AudioSegmentPayload payload,
            string requestId,
            CancellationToken callerCancellation)
        {
            var stopwatch = Stopwatch.StartNew();
            var succeeded = false;
            try
            {
                using (var linked = CancellationTokenSource.CreateLinkedTokenSource(
                           callerCancellation,
                           lifetimeCancellation.Token))
                {
                    var cancellationToken = linked.Token;
                    var language = string.IsNullOrWhiteSpace(payload.Language) ? "ko-KR" : payload.Language;
                    Task preparation = payload.Audio?.StreamingTranscription;
                    if (preparation == null && !previous.IsCompleted && !cancellationToken.IsCancellationRequested &&
                        payload.QuietSeconds <= 0f &&
                        apiClient is IEvcTranscriptionPreparer { CanPrepareTranscription: true } preparer)
                        preparation = PrepareTranscriptionAsync(preparer, payload.Audio, language, requestId, cancellationToken);
                    await previous;
                    if (preparation != null) await preparation;
                    cancellationToken.ThrowIfCancellationRequested();
                    if (payload.Audio?.StreamingTranscription is { Result: false })
                        UnityEngine.Debug.LogWarning("[EVC] 음성 스트리밍 응답이 없어 녹음 구간을 다시 인식합니다.");

                    if (!context.HasEvcSession)
                        throw new InvalidOperationException("EVC session has not started.");
                    if (payload.ClientTimeSeconds + 0.0001d < lastClientTime)
                        throw new InvalidOperationException("client_time_s must be monotonic.");

                    lastClientTime = Math.Max(lastClientTime, payload.ClientTimeSeconds);
                    var expectedStep = context.Step;
                    var slideIndex = Math.Max(0, payload.SlideIndex);
                    if (context.SlideCount > 0)
                        slideIndex = Math.Min(slideIndex, context.SlideCount - 1);

                    var request = new EvcSegmentRequest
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
                        audio = payload.Audio
                    };

                    EvcUpdateResponse response = null;
                    double segmentStart = payload.ClientTimeSeconds;
                    if (study != null)
                    {
                        // Capture is PCM16; use the WAV header for channels and rate.
                        var wav = payload.Audio?.bytes;
                        double seconds = wav != null && wav.Length > 44
                            ? (wav.Length - 44) / (double)Math.Max(1, BitConverter.ToInt32(wav, 28))
                            : payload.QuietSeconds;
                        segmentStart = Math.Max(0, payload.ClientTimeSeconds - seconds);
                        study.Record(new StudyEvent { event_type = "audio_segment", request_id = requestId,
                            slide_index = payload.StudySlideIndex, server_slide_index = slideIndex,
                            segment_end_sec = payload.ClientTimeSeconds,
                            segment_start_sec = segmentStart,
                            reason = payload.QuietSeconds > 0f ? "sustained_silence" : payload.UtterancePosition,
                            time_sec = payload.ClientTimeSeconds });
                    }
                    for (var attempt = 0; ; attempt++)
                    {
                        try
                        {
                            response = await apiClient.SendSegmentAsync(request, cancellationToken);
                            break;
                        }
                        catch (EvcApiException exception)
                        {
                            study?.Record(new StudyEvent { event_type = "technical_error", request_id = requestId,
                                source = "audio_update", technical_error_code = exception.Kind.ToString(),
                                reason = exception.ErrorCode, http_status = exception.HttpStatus,
                                time_sec = studyClock.ElapsedSeconds });
                            EvcSafeDiagnostics.RequestFailed("update", requestId, expectedStep, exception);
                            if (exception.Kind == EvcErrorKind.Conflict && exception.ErrorCode == "step_conflict")
                            {
                                await sessionService.RestoreAsync(cancellationToken);
                                throw;
                            }

                            if (!exception.IsTransient || attempt >= maxTransientRetries)
                                throw;

                            await retryDelay(attempt, cancellationToken);
                        }
                    }

                    ValidateResponse(response, request);
                    context.ConfirmUpdate(response, expectedStep);
                    var transcript = response.latest_speech?.Trim();
                    study?.Record(new StudyEvent { event_type = "audio_evaluation", request_id = requestId,
                        step = response.step, time_sec = payload.ClientTimeSeconds, received_sec = studyClock.ElapsedSeconds,
                        segment_start_sec = segmentStart, segment_end_sec = payload.ClientTimeSeconds,
                        slide_index = payload.StudySlideIndex, server_slide_index = slideIndex, status = response.status,
                        reason = payload.QuietSeconds > 0f ? "sustained_silence" : response.no_op_reason,
                        transcript_excerpt = !string.IsNullOrEmpty(transcript) ? transcript.Substring(0, Math.Min(transcript.Length, 240)) : null,
#if UNITY_EDITOR
                        transcript = EvcEnvironmentConfig.UseLocalRecordingServer && study.HasRecordingConsent ? transcript : null,
#endif
                        speech_metrics = response.speech_metrics, evaluation = response.evaluation, audiences = response.audiences });
                    if (response.evaluation?.short_reason == "deliberate_humor" &&
                        payload.UtterancePosition is "utterance_boundary" or "silence_or_pause")
                        onHumorCue?.Invoke(payload.ClientTimeSeconds);
                    int commandCount =
                        response.commands != null
                            ? response.commands.Length
                            : 0;

                    UnityEngine.Debug.Log(
                        "[EVC] 청중 명령 수신" +
                        "\nStep: " + response.step +
                        "\n명령 개수: " + commandCount
                    );
                    // Analysis snapshots feed reports. Only the independent listener
                    // clock may change visible state/motion in the new protocol.
                    if (!response.independent_reactions)
                    {
                        if (commandSink is IAudienceStateSink stateSink)
                            stateSink.HandleAudienceStates(response.audiences ?? Array.Empty<AudienceUpdateDto>());
                        commandSink?.HandleCommands(requestId, response.commands ?? Array.Empty<UnityCommandDto>());
                    }
                    succeeded = true;
                    return response;
                }
            }
            finally
            {
                stopwatch.Stop();
                int remaining;
                lock (gate)
                {
                    pendingCount = Math.Max(0, pendingCount - 1);
                    if (succeeded)
                        succeededCount++;
                    else
                        failedCount++;
                    lastProcessingMilliseconds = stopwatch.Elapsed.TotalMilliseconds;
                    remaining = pendingCount;
                }

                if (succeeded)
                    EvcSafeDiagnostics.SegmentProcessed(requestId, context.Step, remaining, stopwatch.Elapsed.TotalMilliseconds);
            }
        }

        private async Task PrepareTranscriptionAsync(IEvcTranscriptionPreparer preparer, BinaryFileDto audio,
            string language, string requestId, CancellationToken cancellationToken)
        {
            try
            {
                await preparer.PrepareTranscriptionAsync(context.SessionId, context.SessionToken, requestId,
                    audio, language, cancellationToken);
            }
            catch (EvcApiException exception)
            {
                // The ordered update still includes the original WAV and can transcribe it normally.
                EvcSafeDiagnostics.RequestFailed("prepare-transcription", requestId, context.Step, exception);
            }
        }

        private static void ValidatePayload(AudioSegmentPayload payload)
        {
            if (payload == null)
                throw new ArgumentNullException(nameof(payload));
            if (payload.QuietSeconds <= 0f && (payload.Audio == null || !payload.Audio.IsValid))
                throw new ArgumentException("Segment requires valid audio or measured quiet time.", nameof(payload));
            if (payload.ClientTimeSeconds < 0d)
                throw new ArgumentOutOfRangeException(nameof(payload), "Client time cannot be negative.");
            if (!string.IsNullOrWhiteSpace(payload.UtterancePosition) &&
                !EvcContractRules.IsUtterancePosition(payload.UtterancePosition))
            {
                throw new ArgumentException("Unsupported utterance position.", nameof(payload));
            }
        }

        private static void ValidateResponse(EvcUpdateResponse response, EvcSegmentRequest request)
        {
            if (response == null ||
                response.session_id != request.session_id ||
                response.request_id != request.request_id ||
                (response.step != request.expected_step + 1 &&
                 !(response.step == request.expected_step && response.no_op_reason == "empty_transcript")))
            {
                throw new EvcApiException(
                    EvcErrorKind.InvalidResponse,
                    "invalid_update",
                    200,
                    "EVC update 응답의 세션 또는 step이 올바르지 않습니다.");
            }

            if (response.commands == null)
                response.commands = Array.Empty<UnityCommandDto>();
        }

        private async Task IgnoreFailureAsync(Task task)
        {
            try
            {
                await task;
            }
            catch (Exception exception)
            {
                lock (gate)
                {
                    if (queueFailure == null)
                        queueFailure = exception;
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

            var cancellationSignal = new TaskCompletionSource<bool>();
            using (cancellationToken.Register(() => cancellationSignal.TrySetCanceled()))
            {
                var completed = await Task.WhenAny(task, cancellationSignal.Task);
                if (completed != task)
                    cancellationToken.ThrowIfCancellationRequested();
                await task;
            }
        }

        private static Task DefaultRetryDelayAsync(int attempt, CancellationToken cancellationToken)
        {
            var milliseconds = Math.Min(2000, 250 * (1 << Math.Min(attempt, 3)));
            return Task.Delay(milliseconds, cancellationToken);
        }

        private static async Task DisposeCancellationAfterQueueAsync(
            Task tail,
            CancellationTokenSource cancellation)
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
                throw new ObjectDisposedException(nameof(EvcUpdateService));
        }
    }
}
