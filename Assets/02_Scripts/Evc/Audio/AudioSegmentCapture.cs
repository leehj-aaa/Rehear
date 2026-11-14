using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Contracts;
using Rehear.Evc.Transport;
using UnityEngine;

namespace Rehear.Evc.Audio
{
    public enum MicrophonePermissionState
    {
        Unknown,
        Requesting,
        Granted,
        Denied
    }

   

    public sealed class AudioSegmentCapture : MonoBehaviour
    {
        [SerializeField] private AudioCapturePolicy policy;
        [SerializeField] private string microphoneDevice = string.Empty;

        private AudioClip recording;
        private int lastPosition;
        private bool starting;
        private Func<int, LiveSegmentTranscription> openLiveSegment;
        private LiveSegmentTranscription liveSegment;
        private Task<bool> finalizingLiveSegment;
        private int streamedPosition;
        private float nextLiveReadTime;
        private bool liveReadFailed;
        private float nextSpeechPauseCheck;
        private float[] speechPauseSamples;
        private const int PauseWindows = 21;
        private const int PrecedingSpeechWindows = 30;
        private const int MinimumVoicedWindows = 9;

        public event Action<MicrophonePermissionState> PermissionStateChanged;

        public bool IsRecording => recording != null && Microphone.IsRecording(DeviceName);
        public float LastQuietSegmentSeconds { get; private set; }
        public string LastUtterancePosition { get; private set; } = "during_speech";
        public MicrophonePermissionState PermissionState { get; private set; } = MicrophonePermissionState.Unknown;
        private string DeviceName => string.IsNullOrWhiteSpace(microphoneDevice) ? null : microphoneDevice;

        public async Task<bool> StartCaptureAsync(CancellationToken cancellationToken)
        {
            if (IsRecording)
                return true;
            if (starting)
                return false;
            if (policy == null)
                throw new InvalidOperationException("AudioCapturePolicy가 연결되지 않았습니다.");

            starting = true;
            try
            {
                SetPermissionState(MicrophonePermissionState.Requesting);
                if (!await RequestMicrophonePermissionAsync(cancellationToken))
                {
                    SetPermissionState(MicrophonePermissionState.Denied);
                    return false;
                }

                SetPermissionState(MicrophonePermissionState.Granted);

                recording = Microphone.Start(
                    DeviceName,
                    true,
                    policy.RingBufferSeconds,
                    policy.SampleRate);
                lastPosition = 0;
                nextSpeechPauseCheck = 0f;
                await Task.Yield();
                cancellationToken.ThrowIfCancellationRequested();
                return recording != null;
            }
            finally
            {
                starting = false;
            }
        }

        public void DiscardPendingSamples()
        {
            if (!IsRecording) return;
            DiscardLiveSegment();
            int position = Microphone.GetPosition(DeviceName);
            if (position >= 0) lastPosition = position;
        }

        internal void ConfigureLiveTranscription(Func<int, LiveSegmentTranscription> openSegment)
        {
            DiscardLiveSegment();
            finalizingLiveSegment = null;
            openLiveSegment = openSegment;
        }

        private void Update()
        {
            if (openLiveSegment == null || liveReadFailed || Time.unscaledTime < nextLiveReadTime || !IsRecording)
                return;
            if (finalizingLiveSegment != null)
            {
                if (!finalizingLiveSegment.IsCompleted) return;
                liveReadFailed = !finalizingLiveSegment.IsCompletedSuccessfully || !finalizingLiveSegment.Result;
                finalizingLiveSegment = null;
                if (liveReadFailed) return;
            }
            nextLiveReadTime = Time.unscaledTime + .1f;
            if (recording.channels != 1 || (recording.frequency != 8000 && recording.frequency != 16000 && recording.frequency != 48000))
            {
                openLiveSegment = null;
                return;
            }

            int currentPosition = Microphone.GetPosition(DeviceName);
            if (currentPosition < 0) return;
            if (liveSegment == null)
            {
                if (currentPosition == lastPosition) return;
                liveSegment = openLiveSegment(recording.frequency);
                streamedPosition = lastPosition;
            }
            AppendLiveSamples(currentPosition);
        }

        private void AppendLiveSamples(int currentPosition)
        {
            if (liveSegment == null || currentPosition == streamedPosition) return;
            int frames = FramesBetween(streamedPosition, currentPosition);
            var samples = ReadSamples(streamedPosition, frames);
            if (samples.Length == 0)
            {
                DiscardLiveSegment();
                liveReadFailed = true;
                return;
            }
            liveSegment.Append(WavEncoder.EncodeRawPcm16(samples));
            streamedPosition = currentPosition;
        }

        private void DiscardLiveSegment()
        {
            liveSegment?.Discard();
            liveSegment = null;
            liveReadFailed = false;
            nextLiveReadTime = 0f;
        }

        public BinaryFileDto FlushSegment()
        {
            LastQuietSegmentSeconds = 0f;
            if (!IsRecording || recording == null)
                return null;

            var currentPosition = Microphone.GetPosition(DeviceName);
            if (currentPosition < 0 || currentPosition == lastPosition)
                return null;

            var frameCount = FramesBetween(lastPosition, currentPosition);
            if (frameCount < Mathf.CeilToInt(recording.frequency * policy.MinimumSegmentSeconds))
                return null;

            var samples = ReadSamples(lastPosition, frameCount);
            lastPosition = currentPosition;
            liveReadFailed = false;
            if (samples.Length == 0)
            {
                DiscardLiveSegment();
                return null;
            }
            if (CalculateRms(samples) < policy.SilenceRmsThreshold)
            {
                DiscardLiveSegment();
                LastQuietSegmentSeconds = (float)frameCount / recording.frequency;
                return null;
            }

            LastUtterancePosition = ClassifyUtterancePosition(samples, recording.channels,
                recording.frequency, policy.SilenceRmsThreshold);

            var file = new BinaryFileDto
            {
                bytes = WavEncoder.EncodePcm16(samples, recording.channels, recording.frequency),
                file_name = "segment-" + Guid.NewGuid().ToString("N") + ".wav",
                mime_type = "audio/wav"
            };
            AppendLiveSamples(currentPosition);
            if (liveSegment != null)
            {
                file.StreamingRequestId = liveSegment.RequestId;
                file.StreamingTranscription = finalizingLiveSegment = liveSegment.FinishAsync();
                liveSegment = null;
            }
            liveReadFailed = false;
            nextLiveReadTime = 0f;
            return file;
        }

        internal bool HasSpeechPause()
        {
            if (!IsRecording || Time.unscaledTime < nextSpeechPauseCheck) return false;
            nextSpeechPauseCheck = Time.unscaledTime + .1f;
            int currentPosition = Microphone.GetPosition(DeviceName);
            if (currentPosition < 0) return false;
            int frames = (PauseWindows + PrecedingSpeechWindows) * (recording.frequency / 50);
            if (FramesBetween(lastPosition, currentPosition) < frames) return false;
            int start = (currentPosition - frames + recording.samples) % recording.samples;
            int samples = frames * recording.channels;
            if (speechPauseSamples == null || speechPauseSamples.Length != samples)
                speechPauseSamples = new float[samples];
            return recording.GetData(speechPauseSamples, start) && EndsAtSpeechPause(speechPauseSamples,
                recording.channels, recording.frequency, policy.SilenceRmsThreshold);
        }

        public static bool EndsAtSpeechPause(float[] samples, int channels, int sampleRate, float silenceThreshold)
        {
            if (samples == null || channels < 1 || sampleRate < 50 || silenceThreshold <= 0f) return false;
            int window = sampleRate / 50 * channels;
            int start = samples.Length - (PauseWindows + PrecedingSpeechWindows) * window;
            if (start < 0) return false;

            // Require recent voice before the pause so silence alone cannot trigger evaluations.
            int pauseStart = start + PrecedingSpeechWindows * window;
            double quietEnergy = (double)silenceThreshold * silenceThreshold * window;
            int voicedWindows = 0;
            for (int offset = start; offset < samples.Length; offset += window)
            {
                double energy = 0;
                for (int i = offset; i < offset + window; i++) energy += samples[i] * samples[i];
                if (energy < quietEnergy) continue;
                if (offset >= pauseStart) return false;
                voicedWindows++;
            }
            return voicedWindows >= MinimumVoicedWindows;
        }

        public Task<BinaryFileDto> StopAndFlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var segment = FlushSegment();
            StopCapture();
            return Task.FromResult(segment);
        }

        public Task<bool> RetryStartCaptureAsync(CancellationToken cancellationToken)
        {
            RefreshPermissionState();
            return StartCaptureAsync(cancellationToken);
        }

        public void RefreshPermissionState()
        {
            SetPermissionState(HasMicrophonePermission()
                ? MicrophonePermissionState.Granted
                : PermissionState == MicrophonePermissionState.Unknown
                    ? MicrophonePermissionState.Unknown
                    : MicrophonePermissionState.Denied);
        }

        public void StopCapture()
        {
            DiscardLiveSegment();
            if (Microphone.IsRecording(DeviceName))
                Microphone.End(DeviceName);
            if (recording != null) Destroy(recording);
            recording = null;
            lastPosition = 0;
        }

        private int FramesBetween(int start, int end) =>
            end >= start ? end - start : recording.samples - start + end;

        private float[] ReadSamples(int startFrame, int frameCount)
        {
            var channels = Math.Max(1, recording.channels);
            var result = new float[frameCount * channels];
            // GetData wraps at the ring boundary. Do not copy the entire two-minute
            // buffer on every segment (large allocations can stall animation frames).
            return recording.GetData(result, startFrame) ? result : Array.Empty<float>();
        }

        public static string ClassifyUtterancePosition(float[] samples, int channels, int sampleRate, float silenceThreshold)
        {
            if (samples == null || samples.Length == 0 || channels < 1 || sampleRate < 1) return "during_speech";
            int window = Math.Max(channels, sampleRate / 50 * channels); // 20 ms RMS windows
            int quietSamples = 0;
            for (int end = samples.Length; end >= window; end -= window)
            {
                double energy = 0;
                for (int i = end - window; i < end; i++) energy += samples[i] * samples[i];
                if (Math.Sqrt(energy / window) >= silenceThreshold) break;
                quietSamples += window;
                if (quietSamples >= sampleRate * channels * .6f) return "silence_or_pause";
            }
            return quietSamples >= sampleRate * channels * .18f ? "utterance_boundary" : "during_speech";
        }

        private static float CalculateRms(float[] samples)
        {
            if (samples == null || samples.Length == 0)
                return 0f;

            double squareSum = 0d;
            for (var index = 0; index < samples.Length; index++)
                squareSum += samples[index] * samples[index];
            return (float)Math.Sqrt(squareSum / samples.Length);
        }

        private static bool HasMicrophonePermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return UnityEngine.Android.Permission.HasUserAuthorizedPermission(
                UnityEngine.Android.Permission.Microphone);
#else
            return Application.HasUserAuthorization(UserAuthorization.Microphone);
#endif
        }

        private static async Task<bool> RequestMicrophonePermissionAsync(CancellationToken cancellationToken)
        {
            if (HasMicrophonePermission())
                return true;

#if UNITY_ANDROID && !UNITY_EDITOR
            var completion = new TaskCompletionSource<bool>();
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => completion.TrySetResult(true);
            callbacks.PermissionDenied += _ => completion.TrySetResult(false);
            callbacks.PermissionDeniedAndDontAskAgain += _ => completion.TrySetResult(false);
            UnityEngine.Android.Permission.RequestUserPermission(
                UnityEngine.Android.Permission.Microphone,
                callbacks);

            using (cancellationToken.Register(() => completion.TrySetCanceled()))
                return await completion.Task;
#else
            var permission = Application.RequestUserAuthorization(UserAuthorization.Microphone);
            while (!permission.isDone)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            return HasMicrophonePermission();
#endif
        }

        private void SetPermissionState(MicrophonePermissionState value)
        {
            if (PermissionState == value)
                return;
            PermissionState = value;
            PermissionStateChanged?.Invoke(value);
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus)
                RefreshPermissionState();
        }

        private void OnDestroy()
        {
            StopCapture();
        }
    }

    public static class WavEncoder
    {
        internal static byte[] EncodeRawPcm16(float[] samples)
        {
            var data = new byte[samples.Length * sizeof(short)];
            for (int index = 0; index < samples.Length; index++)
            {
                var value = Quantize(samples[index]);
                data[index * 2] = unchecked((byte)value);
                data[index * 2 + 1] = unchecked((byte)(value >> 8));
            }
            return data;
        }

        private static short Quantize(float sample) =>
            (short)Mathf.RoundToInt(Mathf.Clamp(sample, -1f, 1f) * short.MaxValue);

        public static byte[] EncodePcm16(float[] samples, int channels, int sampleRate)
        {
            if (samples == null || samples.Length == 0)
                return Array.Empty<byte>();
            channels = Math.Max(1, channels);
            sampleRate = Math.Max(8000, sampleRate);
            var dataLength = samples.Length * sizeof(short);

            using (var stream = new MemoryStream(44 + dataLength))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataLength);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)channels);
                writer.Write(sampleRate);
                writer.Write(sampleRate * channels * sizeof(short));
                writer.Write((short)(channels * sizeof(short)));
                writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                writer.Write(dataLength);

                for (var index = 0; index < samples.Length; index++)
                    writer.Write(Quantize(samples[index]));
                writer.Flush();
                return stream.ToArray();
            }
        }
    }
}
