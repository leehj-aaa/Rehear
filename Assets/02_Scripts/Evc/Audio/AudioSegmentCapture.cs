using Rehear.Evc.Contracts;
using Rehear.Evc.Transport;
using System.Buffers;
using System.Threading.Tasks;
using System.Threading;
using System;
using UnityEngine;

namespace Rehear.Evc.Audio
{
	public sealed class AudioSegmentCapture : MonoBehaviour
	{
		internal sealed class FragmentedSpeechWindow
		{
			private double voiceStart = double.NegativeInfinity;

			private double lastVoice = double.NegativeInfinity;

			private double lastPhraseEnd = double.NegativeInfinity;

			private double lastBurstEnd = double.NegativeInfinity;

			private double firstBurst = double.NegativeInfinity;

			private int shortBursts;

			internal bool HasResumedSpeaking => double.IsFinite(voiceStart) && lastVoice - voiceStart >= 0.9;

			internal void Reset()
			{
				voiceStart = (lastVoice = (lastPhraseEnd = (lastBurstEnd = (firstBurst = double.NegativeInfinity))));
				shortBursts = 0;
			}

			internal void Observe(bool voiced, double now)
			{
				if (voiced)
				{
					if (double.IsNegativeInfinity(voiceStart))
					{
						voiceStart = now;
					}
					lastVoice = now;
					if (HasResumedSpeaking)
					{
						shortBursts = 0;
					}
				}
				else
				{
					if (double.IsNegativeInfinity(voiceStart) || now - lastVoice < 0.25)
					{
						return;
					}
					double duration = lastVoice - voiceStart;
					if (duration >= 0.65)
					{
						lastPhraseEnd = lastVoice;
					}
					if (duration >= 0.15 && duration < 0.9)
					{
						if (shortBursts == 0 || voiceStart - lastBurstEnd > 3.0)
						{
							shortBursts = 0;
							firstBurst = voiceStart;
						}
						shortBursts++;
						lastBurstEnd = lastVoice;
					}
					voiceStart = double.NegativeInfinity;
				}
			}

			internal double EpisodeAt(double now)
			{
				double quietSeconds = now - lastVoice;
				if (quietSeconds < 0.3 || quietSeconds > 10.0)
				{
					return double.NegativeInfinity;
				}
				if (shortBursts >= 2 && now - firstBurst >= 2.4)
				{
					return firstBurst;
				}
				return lastPhraseEnd == lastVoice && quietSeconds >= 3.0 ? lastVoice : double.NegativeInfinity;
			}
		}

		[SerializeField]
		private AudioCapturePolicy policy;

		[SerializeField]
		private string microphoneDevice = string.Empty;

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

		private float[] gazePromptSpeechSamples;

		private float[] gazePromptQuietSamples;

		private float[] predictedBoundarySamples;

		private float[] speechPauseSamples;

		private float[] backchannelPauseSamples;

		private float[] replyVoiceSamples;

		private float[] hesitationSamples;

		private float[] microphoneReadBuffer = Array.Empty<float>();

		private double nextHesitationSample;

		private readonly FragmentedSpeechWindow fragmentedSpeech = new FragmentedSpeechWindow();

		private int replyCaptureEnd = -1;

		private int replyScannedFrames;

		private int replyVoicedWindows;

		private const int ReplyMicHistorySeconds = 4;

		private const int ReplySpeechWindows = 6;

		private const int PauseWindows = 21;

		private const int PredictedBoundaryPauseWindows = 7;

		private const int PrecedingSpeechWindows = 30;

		private const int MinimumVoicedWindows = 9;

		public bool IsRecording => recording != null && Microphone.IsRecording(DeviceName);

		public float LastQuietSegmentSeconds { get; private set; }

		public string LastUtterancePosition { get; private set; } = "during_speech";

		internal int LastCaptureEndPosition { get; private set; } = -1;

		internal double LastAudioSegmentSeconds { get; private set; }

		internal float LastTrailingSilenceSeconds { get; private set; }

		public MicrophonePermissionState PermissionState { get; private set; } = MicrophonePermissionState.Unknown;

		private string DeviceName => string.IsNullOrWhiteSpace(microphoneDevice) ? null : microphoneDevice;

		public event Action<MicrophonePermissionState> PermissionStateChanged;

		public async Task<bool> StartCaptureAsync(CancellationToken cancellationToken)
		{
			if (IsRecording)
			{
				return true;
			}
			if (starting)
			{
				return false;
			}
			if (policy == null)
			{
				throw new InvalidOperationException("AudioCapturePolicy가 연결되지 않았습니다.");
			}
			starting = true;
			try
			{
				SetPermissionState(MicrophonePermissionState.Requesting);
				if (!(await RequestMicrophonePermissionAsync(cancellationToken)))
				{
					SetPermissionState(MicrophonePermissionState.Denied);
					return false;
				}
				SetPermissionState(MicrophonePermissionState.Granted);
				string device = DeviceName;
				for (int attempt = 0; attempt < 2; attempt++)
				{
					cancellationToken.ThrowIfCancellationRequested();
					recording = Microphone.Start(device, loop: true, policy.RingBufferSeconds, policy.SampleRate);
					if (recording != null)
					{
						double deadline = Time.realtimeSinceStartupAsDouble + 0.75;
						do
						{
							if (Microphone.IsRecording(device) && Microphone.GetPosition(device) > 0)
							{
								lastPosition = 0;
								nextSpeechPauseCheck = 0f;
								return true;
							}
							await Task.Yield();
							cancellationToken.ThrowIfCancellationRequested();
						}
						while (Time.realtimeSinceStartupAsDouble < deadline);
					}
					StopCapture();
					if (attempt == 0)
					{
						await Task.Delay(120, cancellationToken);
					}
				}
				return false;
			}
			catch
			{
				StopCapture();
				throw;
			}
			finally
			{
				starting = false;
			}
		}

		public void DiscardPendingSamples()
		{
			if (IsRecording)
			{
				DiscardLiveSegment();
				int position = Microphone.GetPosition(DeviceName);
				if (position >= 0)
				{
					lastPosition = position;
				}
			}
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
			{
				return;
			}
			if (finalizingLiveSegment != null)
			{
				if (!finalizingLiveSegment.IsCompleted)
				{
					return;
				}
				liveReadFailed = !finalizingLiveSegment.IsCompletedSuccessfully || !finalizingLiveSegment.Result;
				finalizingLiveSegment = null;
				if (liveReadFailed)
				{
					return;
				}
			}
			nextLiveReadTime = Time.unscaledTime + 0.1f;
			if (recording.channels != 1 || (recording.frequency != 8000 && recording.frequency != 16000 && recording.frequency != 48000))
			{
				openLiveSegment = null;
				return;
			}
			int position = Microphone.GetPosition(DeviceName);
			if (position < 0)
			{
				return;
			}
			if (liveSegment == null)
			{
				if (position == lastPosition)
				{
					return;
				}
				liveSegment = openLiveSegment(recording.frequency);
				streamedPosition = lastPosition;
			}
			AppendLiveSamples(position);
		}

		private void AppendLiveSamples(int currentPosition)
		{
			if (liveSegment != null && currentPosition != streamedPosition)
			{
				int frameCount = FramesBetween(streamedPosition, currentPosition);
				ReadOnlySpan<float> samples = ReadSamples(streamedPosition, frameCount);
				if (samples.Length == 0)
				{
					DiscardLiveSegment();
					liveReadFailed = true;
					return;
				}
				int num = samples.Length * 2;
				byte[] array = ArrayPool<byte>.Shared.Rent(num);
				WavEncoder.EncodeRawPcm16(samples, MemoryExtensions.AsSpan(array, 0, num));
				liveSegment.AppendPooledPcm(array, num);
				streamedPosition = currentPosition;
			}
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
			LastCaptureEndPosition = -1;
			LastAudioSegmentSeconds = 0.0;
			if (!IsRecording || recording == null)
			{
				return null;
			}
			int position = Microphone.GetPosition(DeviceName);
			if (position < 0 || position == lastPosition)
			{
				return null;
			}
			int num = FramesBetween(lastPosition, position);
			if (num < Mathf.CeilToInt((float)recording.frequency * policy.MinimumSegmentSeconds))
			{
				return null;
			}
			ReadOnlySpan<float> samples = ReadSamples(lastPosition, num);
			lastPosition = position;
			liveReadFailed = false;
			if (samples.Length == 0)
			{
				DiscardLiveSegment();
				return null;
			}
			if (CalculateRms(samples) < policy.SilenceRmsThreshold)
			{
				DiscardLiveSegment();
				LastCaptureEndPosition = position;
				LastQuietSegmentSeconds = (float)num / (float)recording.frequency;
				return null;
			}
			LastCaptureEndPosition = position;
			LastAudioSegmentSeconds = (double)num / (double)recording.frequency;
			LastTrailingSilenceSeconds = TrailingSilence(samples, recording.channels, recording.frequency, policy.SilenceRmsThreshold);
			LastUtterancePosition = UtterancePosition(LastTrailingSilenceSeconds);
			BinaryFileDto binaryFileDto = new BinaryFileDto
			{
				bytes = WavEncoder.EncodePcm16(samples, recording.channels, recording.frequency),
				file_name = "segment-" + Guid.NewGuid().ToString("N") + ".wav",
				mime_type = "audio/wav"
			};
			AppendLiveSamples(position);
			if (liveSegment != null)
			{
				binaryFileDto.StreamingRequestId = liveSegment.RequestId;
				binaryFileDto.StreamingTranscription = (finalizingLiveSegment = liveSegment.FinishAsync());
				liveSegment = null;
			}
			liveReadFailed = false;
			nextLiveReadTime = 0f;
			return binaryFileDto;
		}

		internal bool HasSpeechPause(bool forLiveReply = false)
		{
			if (!IsRecording || Time.unscaledTime < nextSpeechPauseCheck)
			{
				return false;
			}
			nextSpeechPauseCheck = Time.unscaledTime + 0.1f;
			int position = Microphone.GetPosition(DeviceName);
			if (position < 0)
			{
				return false;
			}
			int num = (forLiveReply ? 13 : 21);
			int num2 = (num + 30) * (recording.frequency / 50);
			if (FramesBetween(lastPosition, position) < num2)
			{
				return false;
			}
			return DetectSpeechPause(position, num2, num, ref speechPauseSamples);
		}

		internal bool HasPredictedSpeechBoundary()
		{
			LiveSegmentTranscription liveSegmentTranscription = liveSegment;
			if (liveSegmentTranscription == null || !liveSegmentTranscription.HasBoundaryCandidate || !IsRecording)
			{
				return false;
			}
			int position = Microphone.GetPosition(DeviceName);
			if (position < 0)
			{
				return false;
			}
			int num = 37 * (recording.frequency / 50);
			if (FramesBetween(lastPosition, position) < Mathf.Max(num, Mathf.CeilToInt((float)recording.frequency * policy.MinimumSegmentSeconds)))
			{
				return false;
			}
			return DetectSpeechPause(position, num, 7, ref predictedBoundarySamples);
		}

		internal bool HasBackchannelSpeechPause()
		{
			if (!IsRecording)
			{
				return false;
			}
			// Use the microphone ring buffer so a transcript flush cannot erase a recent pause.
			const int pauseWindows = 12;
			int frames = (pauseWindows + 30) * (recording.frequency / 50);
			int position = Microphone.GetPosition(DeviceName);
			return position >= 0 && frames > 0 && frames < recording.samples &&
				DetectSpeechPause(position, frames, pauseWindows, ref backchannelPauseSamples);
		}

		internal bool HasGazePromptSpeechPause()
		{
			if (!IsRecording)
			{
				return false;
			}
			int position = Microphone.GetPosition(DeviceName);
			int frames = 51 * (recording.frequency / 50);
			return position >= 0 && DetectSpeechPause(position, frames, 21, ref gazePromptSpeechSamples);
		}

		internal bool HasGazePromptQuietWindow()
		{
			if (!IsRecording)
			{
				return false;
			}
			int position = Microphone.GetPosition(DeviceName);
			int num = recording.frequency * 36 / 100;
			if (position < 0 || num <= 0 || num >= recording.samples)
			{
				return false;
			}
			int num2 = num * recording.channels;
			if (gazePromptQuietSamples == null || gazePromptQuietSamples.Length != num2)
			{
				gazePromptQuietSamples = new float[num2];
			}
			int offsetSamples = (position - num + recording.samples) % recording.samples;
			return recording.GetData(gazePromptQuietSamples, offsetSamples) && CalculateRms(gazePromptQuietSamples) < policy.SilenceRmsThreshold * 0.7f;
		}

		private bool DetectSpeechPause(int currentPosition, int frames, int pauseWindows, ref float[] samplesBuffer)
		{
			int offsetSamples = (currentPosition - frames + recording.samples) % recording.samples;
			int num = frames * recording.channels;
			if (samplesBuffer == null || samplesBuffer.Length != num)
			{
				samplesBuffer = new float[num];
			}
			return recording.GetData(samplesBuffer, offsetSamples) && EndsAtSpeechPause(samplesBuffer, recording.channels, recording.frequency, policy.SilenceRmsThreshold, pauseWindows);
		}

		internal bool HasVoiceSince(int captureEnd)
		{
			if (!IsRecording || captureEnd < 0 || captureEnd >= recording.samples)
			{
				return true;
			}
			int position = Microphone.GetPosition(DeviceName);
			if (position < 0)
			{
				return true;
			}
			if (replyCaptureEnd != captureEnd)
			{
				replyCaptureEnd = captureEnd;
				replyScannedFrames = (replyVoicedWindows = 0);
			}
			if (replyVoicedWindows >= 6)
			{
				return true;
			}
			int num = FramesBetween(captureEnd, position);
			if (num > recording.frequency * 4)
			{
				return true;
			}
			int num2 = recording.frequency / 50;
			if (num2 <= 0)
			{
				return true;
			}
			int num3 = (num - replyScannedFrames) / num2;
			if (num3 <= 0)
			{
				return false;
			}
			int num4 = num2 * recording.channels;
			if (replyVoiceSamples == null || replyVoiceSamples.Length != num4 * 10)
			{
				replyVoiceSamples = new float[num4 * 10];
			}
			double threshold = (double)policy.SilenceRmsThreshold * (double)policy.SilenceRmsThreshold * (double)num4;
			while (num3 > 0)
			{
				int num5 = Math.Min(num3, 10);
				int offsetSamples = (captureEnd + replyScannedFrames) % recording.samples;
				if (!recording.GetData(replyVoiceSamples, offsetSamples))
				{
					return true;
				}
				if (HasSustainedReplyVoice(replyVoiceSamples, num5, num4, threshold, ref replyVoicedWindows))
				{
					return true;
				}
				replyScannedFrames += num5 * num2;
				num3 -= num5;
			}
			return false;
		}

		internal void ResetFragmentedSpeech()
		{
			nextHesitationSample = 0.0;
			fragmentedSpeech.Reset();
		}

		internal bool HasResumedHesitationSpeech => fragmentedSpeech.HasResumedSpeaking;

		internal double ObserveFragmentedSpeech(double now)
		{
			if (now < nextHesitationSample)
			{
				return fragmentedSpeech.EpisodeAt(now);
			}
			nextHesitationSample = now + 0.1;
			if (!IsRecording)
			{
				fragmentedSpeech.Reset();
				return double.NegativeInfinity;
			}
			int position = Microphone.GetPosition(DeviceName);
			int num = recording.frequency / 10;
			if (position < 0 || num <= 0 || num >= recording.samples)
			{
				fragmentedSpeech.Reset();
				return double.NegativeInfinity;
			}
			int num2 = num * recording.channels;
			if (hesitationSamples == null || hesitationSamples.Length != num2)
			{
				hesitationSamples = new float[num2];
			}
			int offsetSamples = (position - num + recording.samples) % recording.samples;
			if (!recording.GetData(hesitationSamples, offsetSamples))
			{
				fragmentedSpeech.Reset();
				return double.NegativeInfinity;
			}
			fragmentedSpeech.Observe(CalculateRms(hesitationSamples) >= policy.SilenceRmsThreshold, now);
			return fragmentedSpeech.EpisodeAt(now);
		}

		private static bool HasSustainedReplyVoice(float[] samples, int windows, int window, double threshold, ref int voiced)
		{
			for (int i = 0; i < windows * window; i += window)
			{
				double num = 0.0;
				for (int j = i; j < i + window; j++)
				{
					num += (double)(samples[j] * samples[j]);
				}
				voiced = ((num >= threshold) ? (voiced + 1) : 0);
				if (voiced >= 6)
				{
					return true;
				}
			}
			return false;
		}

		public static bool EndsAtSpeechPause(float[] samples, int channels, int sampleRate, float silenceThreshold)
		{
			return EndsAtSpeechPause(samples, channels, sampleRate, silenceThreshold, 21);
		}

		private static bool EndsAtSpeechPause(float[] samples, int channels, int sampleRate, float silenceThreshold, int pauseWindows)
		{
			if (samples == null || channels < 1 || sampleRate < 50 || silenceThreshold <= 0f)
			{
				return false;
			}
			int num = sampleRate / 50 * channels;
			int num2 = samples.Length - (pauseWindows + 30) * num;
			if (num2 < 0)
			{
				return false;
			}
			int num3 = num2 + 30 * num;
			double num4 = (double)silenceThreshold * (double)silenceThreshold * (double)num;
			int num5 = 0;
			for (int i = num2; i < samples.Length; i += num)
			{
				double num6 = 0.0;
				for (int j = i; j < i + num; j++)
				{
					num6 += (double)(samples[j] * samples[j]);
				}
				if (!(num6 < num4))
				{
					if (i >= num3)
					{
						return false;
					}
					num5++;
				}
			}
			return num5 >= 9;
		}

		public Task<BinaryFileDto> StopAndFlushAsync(CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			BinaryFileDto result = FlushSegment();
			StopCapture();
			return Task.FromResult(result);
		}

		public Task<bool> RetryStartCaptureAsync(CancellationToken cancellationToken)
		{
			RefreshPermissionState();
			return StartCaptureAsync(cancellationToken);
		}

		public void RefreshPermissionState()
		{
			SetPermissionState(HasMicrophonePermission() ? MicrophonePermissionState.Granted : ((PermissionState != MicrophonePermissionState.Unknown) ? MicrophonePermissionState.Denied : MicrophonePermissionState.Unknown));
		}

		public void StopCapture()
		{
			DiscardLiveSegment();
			if (Microphone.IsRecording(DeviceName))
			{
				Microphone.End(DeviceName);
			}
			if (recording != null)
			{
				UnityEngine.Object.Destroy(recording);
			}
			recording = null;
			lastPosition = 0;
			replyCaptureEnd = -1;
		}

		private int FramesBetween(int start, int end)
		{
			return (end >= start) ? (end - start) : (recording.samples - start + end);
		}

		private ReadOnlySpan<float> ReadSamples(int startFrame, int frameCount)
		{
			int num = Math.Max(1, recording.channels);
			int num2 = frameCount * num;
			if (microphoneReadBuffer.Length < num2)
			{
				microphoneReadBuffer = new float[Math.Max(num2, Math.Max(2048, microphoneReadBuffer.Length * 2))];
			}
			Span<float> span = MemoryExtensions.AsSpan(microphoneReadBuffer, 0, num2);
			return recording.GetData(span, startFrame) ? ((ReadOnlySpan<float>)span) : ReadOnlySpan<float>.Empty;
		}

		public static string ClassifyUtterancePosition(float[] samples, int channels, int sampleRate, float silenceThreshold)
		{
			return UtterancePosition(TrailingSilence(samples, channels, sampleRate, silenceThreshold));
		}

		private static string UtterancePosition(float silence)
		{
			string result;
			if (silence >= 0.6f)
			{
				result = "silence_or_pause";
			}
			else
			{
				result = ((silence >= 0.18f) ? "utterance_boundary" : "during_speech");
			}
			return result;
		}

		private static float TrailingSilence(ReadOnlySpan<float> samples, int channels, int sampleRate, float silenceThreshold)
		{
			if (channels < 1 || sampleRate < 1)
			{
				return 0f;
			}
			int num = Math.Max(channels, sampleRate / 50 * channels);
			int num2 = 0;
			for (int num3 = samples.Length; num3 >= num; num3 -= num)
			{
				double num4 = 0.0;
				for (int i = num3 - num; i < num3; i++)
				{
					num4 += (double)(samples[i] * samples[i]);
				}
				if (Math.Sqrt(num4 / (double)num) >= (double)silenceThreshold)
				{
					break;
				}
				num2 += num;
				if ((float)num2 >= (float)(sampleRate * channels) * 1.5f)
				{
					break;
				}
			}
			return (float)num2 / (float)(sampleRate * channels);
		}

		private static float CalculateRms(ReadOnlySpan<float> samples)
		{
			if (samples.IsEmpty)
			{
				return 0f;
			}
			double num = 0.0;
			for (int i = 0; i < samples.Length; i++)
			{
				num += (double)(samples[i] * samples[i]);
			}
			return (float)Math.Sqrt(num / (double)samples.Length);
		}

		private static bool HasMicrophonePermission()
		{
			return Application.HasUserAuthorization(UserAuthorization.Microphone);
		}

		public static async Task<bool> RequestMicrophonePermissionAsync(CancellationToken cancellationToken)
		{
			if (HasMicrophonePermission())
			{
				return true;
			}
			AsyncOperation permission = Application.RequestUserAuthorization(UserAuthorization.Microphone);
			while (!permission.isDone)
			{
				cancellationToken.ThrowIfCancellationRequested();
				await Task.Yield();
			}
			return HasMicrophonePermission();
		}

		private void SetPermissionState(MicrophonePermissionState value)
		{
			if (PermissionState != value)
			{
				PermissionState = value;
				PermissionStateChanged?.Invoke(value);
			}
		}

		private void OnApplicationFocus(bool hasFocus)
		{
			if (hasFocus)
			{
				RefreshPermissionState();
			}
		}

		private void OnDestroy()
		{
			StopCapture();
		}
	}
}
