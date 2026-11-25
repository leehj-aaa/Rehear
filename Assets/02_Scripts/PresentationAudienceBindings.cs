using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using Rehear.Evc.Update;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using System;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEngine.Networking;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine;

[DefaultExecutionOrder(-150)]
public sealed class PresentationAudienceBindings : MonoBehaviour
{
	private readonly struct EvaluatedSpeech
	{
		public readonly string RequestId;

		public readonly double End;

		public readonly int CaptureEnd;

		public readonly int SlideIndex;

		public readonly bool AtBoundary;

		public EvaluatedSpeech(string requestId, AudioSegmentPayload payload)
		{
			RequestId = requestId;
			End = payload.SpeechEndSeconds;
			CaptureEnd = payload.CaptureEndPosition;
			SlideIndex = payload.StudySlideIndex;
			string utterancePosition = payload.UtterancePosition;
			AtBoundary = utterancePosition == "utterance_boundary" || utterancePosition == "silence_or_pause";
		}
	}

	private sealed class ClarificationAnswer
	{
		public LiveReply Question;

		public double After;

		public string LastReviewed;

		public AudioClip Acknowledgment;
	}

	private sealed class OpeningListener
	{
		public AudienceAnimationPlayer Player;

		public AudienceGazeController Gaze;

		public AudienceSeatAssignment Seat;

		public int Gesture;

		public double Next;

		public float OrientDelay;

		public float InitialSlideSeconds;

		public bool Oriented;

		public bool InOpeningConversation;
	}

	private struct PendingSlideLook
	{
		public int listener;

		public double time;

		public float duration;
	}

	private enum GazePromptTarget
	{
		None,
		DeskSlide,
		Script,
		Counter,
		WallSlide,
		RearRoom
	}

	private static bool IsRearGaze(GazePromptTarget target) =>
		target is GazePromptTarget.WallSlide or GazePromptTarget.RearRoom;

	private sealed class EyeContactGate
	{
		private readonly double dwellSeconds;

		private readonly double intervalSeconds;

		private int listener = -1;

		private double started;

		private double lastSeen;

		private double nextAllowed;

		private bool acknowledged;

		public EyeContactGate(double dwellSeconds = 0.7, double intervalSeconds = 8.0)
		{
			this.dwellSeconds = dwellSeconds;
			this.intervalSeconds = intervalSeconds;
		}

		public void Reset()
		{
			listener = -1;
			acknowledged = false;
		}

		public bool Observe(int hit, bool eligible, double now)
		{
			if (hit != listener)
			{
				if (listener >= 0 && now - lastSeen < 0.2)
				{
					return false;
				}
				listener = hit;
				started = now;
				acknowledged = false;
			}
			if (hit < 0)
			{
				return false;
			}
			lastSeen = now;
			if (!eligible)
			{
				started = now;
				return false;
			}
			if (acknowledged || now < nextAllowed || now - started < dwellSeconds)
			{
				return false;
			}
			acknowledged = true;
			nextAllowed = now + intervalSeconds;
			return true;
		}
	}

	private sealed class PromptGazeReminder
	{
		private const double PromptDwell = 10.0;

		private const double WallDwell = 3.0;
		private const double RepeatRearDwell = 1.0;
		private const double RearRepeatWindow = 25.0;
		private const double PersistentRearDwell = 5.0;


		private GazePromptTarget readingTarget;

		private double dwell = PromptDwell;

		private const double MaxTrackingGap = 0.35;

		private const double VoiceDelay = 4.0;

		private const double VoiceCooldown = 30.0;

		private double visibleSince;

		private double nextVoiceAt;

		private bool spokeForThisLook;

		private double readingSince = double.NaN;

		private double lastSample;

		private double lastPromptLook;
		private double rearLookSince = double.NaN;
		private double lastSustainedRearLook = double.NegativeInfinity;
		private bool repeatedRearLook;

		public bool Visible { get; private set; }
		public bool StrongRearPrompt { get; private set; }

		public bool VoiceDue(double now)
		{
			return Visible && !spokeForThisLook && now - visibleSince >= (StrongRearPrompt ? 1.0 : VoiceDelay) && now >= nextVoiceAt;
		}

		public float AccentAmount(double now)
		{
			if (!Visible)
			{
				return 0f;
			}
			double num = Math.Max(0.0, now - visibleSince) % 4.6;
			if (num >= 2.8)
			{
				return 0f;
			}
			double num2 = Math.Sin(Math.PI * num / 1.4);
			return (float)(num2 * num2);
		}

		public void MarkVoicePlayed(double now)
		{
			spokeForThisLook = true;
			nextVoiceAt = now + 30.0;
		}

		public void SetReadingTarget(GazePromptTarget target)
		{
			if (target != GazePromptTarget.None && readingTarget != target)
			{
				bool stillRearward = IsRearGaze(readingTarget) && IsRearGaze(target);
				readingTarget = target;
				dwell = IsRearGaze(target) ? WallDwell : PromptDwell;
				if (!Visible && !stillRearward)
				{
					readingSince = double.NaN;
				}
			}
		}

		public bool WaitingForPause(double now)
		{
			return !Visible && now - readingSince >= dwell && now - readingSince < dwell + 2.0;
		}

		private void ObserveRearLook(double now, bool tracking, bool canKeepShowing, bool lookingRearward)
		{
			if (!tracking || !canKeepShowing || now < lastSample)
				lastSustainedRearLook = double.NegativeInfinity;
			if (!tracking || !canKeepShowing || !lookingRearward || now < lastSample || now - lastSample > MaxTrackingGap)
				rearLookSince = double.NaN;
			if (!tracking || !canKeepShowing || !lookingRearward)
			{
				repeatedRearLook = false;
				return;
			}
			if (double.IsNaN(rearLookSince))
			{
				rearLookSince = now;
				repeatedRearLook = now - lastSustainedRearLook <= RearRepeatWindow;
			}
			if (now - rearLookSince >= RepeatRearDwell)
				lastSustainedRearLook = now;
		}

		public string Observe(double now, bool tracking, GazePromptTarget target, bool seesAudience, bool eligible, bool canKeepShowing, bool waitForSpeechPause, bool recentPause)
		{
			bool reading = target != GazePromptTarget.None;
			bool lookingRearward = IsRearGaze(target) && !seesAudience;
			ObserveRearLook(now, tracking, canKeepShowing, lookingRearward);
			bool strongRear = lookingRearward && (repeatedRearLook || now - rearLookSince >= PersistentRearDwell);
			if (!tracking || now < lastSample || now - lastSample > MaxTrackingGap)
			{
				readingSince = double.NaN;
			}
			if ((!tracking | seesAudience) || !canKeepShowing || (!reading && now - lastPromptLook > MaxTrackingGap))
			{
				readingSince = double.NaN;
			}
			lastSample = now;
			if (Visible)
			{
				if ((tracking & canKeepShowing & reading) && !seesAudience && (!StrongRearPrompt || lookingRearward))
				{
					if (strongRear && !StrongRearPrompt)
					{
						StrongRearPrompt = true;
						return "rear_escalated";
					}
					return null;
				}
				Visible = false;
				StrongRearPrompt = false;
				readingSince = double.NaN;
				if (!tracking || !canKeepShowing)
				{
					return "interrupted";
				}
				return seesAudience ? "audience_seen" : "looked_away";
			}
			if (((!tracking || !reading) | seesAudience) || !canKeepShowing)
			{
				return null;
			}
			lastPromptLook = now;
			if (double.IsNaN(readingSince))
			{
				readingSince = now;
			}
			double requiredDwell = lookingRearward && repeatedRearLook ? RepeatRearDwell : dwell;
			if (!eligible || now - readingSince < requiredDwell || (waitForSpeechPause && !recentPause && now - readingSince < requiredDwell + 2.0))
			{
				return null;
			}
			Visible = true;
			StrongRearPrompt = strongRear;
			visibleSince = now;
			spokeForThisLook = false;
			return strongRear ? "rear_escalated" : "shown";
		}
	}

	private sealed class LiveReply
	{
		public string RequestId;

		public string Cue;

		public double SpeechEnd;

		public double Received;

		public double GestureStartedAt;

		public int ListenerIndex;

		public int SlideIndex;

		public AudienceAgent Agent;

		public AudienceQuestionSpeaker Speaker;

		public AudienceAnimationPlayer Animation;

		public AudienceGazeController WaitingGaze;

		public UnityWebRequest Request;

		public ReplyPcm Download;

		public AudioClip Clip;

		public bool ReservedTurn;

		public bool StartedPlayback;

		public bool AudioOnset;

		public bool FromAppraiser;

		public bool UsedWavFallback;

		public string ConfirmedThrough;

		public bool IsInvitedQuestion => Cue == "invite_question";

		public bool IsClarification => Cue == "clarify" || IsInvitedQuestion;

		public double Deadline
		{
			get
			{
				double result;
				if (IsClarification)
				{
					result = 3.6;
				}
				else if (UsedWavFallback)
				{
					result = 4.6;
				}
				else
				{
					result = ((Cue == "open_question") ? 2.8 : 2.0);
				}
				return result;
			}
		}
	}

	private sealed class ReplyPcm : DownloadHandlerScript
	{
		private const int SampleRate = 32000;

		private const int MinimumSamples = 1280;

		private const int Fade = 320;

		private readonly float[] samples;

		private int sampleCount;

		private int lowByte = -1;

		private int audibleSamples;

		private double squareSum;

		private float peak;

		public ReplyPcm()
			: this(5)
		{
		}

		public ReplyPcm(int maxSeconds)
			: base(new byte[8192])
		{
			samples = new float[32000 * maxSeconds];
		}

		protected override bool ReceiveData(byte[] bytes, int length)
		{
			for (int i = 0; i < length; i++)
			{
				if (lowByte < 0)
				{
					lowByte = bytes[i];
					continue;
				}
				float num = (float)(short)(lowByte | (bytes[i] << 8)) / 32768f;
				lowByte = -1;
				if (sampleCount != 0 || !(Math.Abs(num) < 0.005f))
				{
					if (sampleCount == samples.Length)
					{
						return false;
					}
					float num2 = Math.Abs(num);
					peak = Math.Max(peak, num2);
					if (num2 >= 0.005f)
					{
						squareSum += num * num;
						audibleSamples++;
					}
					samples[sampleCount] = num * Math.Min(1f, (float)sampleCount / 320f);
					sampleCount++;
				}
			}
			return true;
		}

		public (AudioClip clip, string failure) CreateClip()
		{
			if (lowByte >= 0)
			{
				return (clip: null, failure: "incomplete_audio");
			}
			if (sampleCount < 1280 || audibleSamples < 320)
			{
				return (clip: null, failure: "empty_audio");
			}
			float num = (float)Math.Sqrt(squareSum / (double)audibleSamples);
			float num2 = Math.Min(Math.Clamp(0.16f / num, 1f, 3f), 0.85f / peak);
			for (int i = 0; i < sampleCount; i++)
			{
				samples[i] *= num2;
			}
			for (int j = sampleCount - 320; j < sampleCount; j++)
			{
				samples[j] *= (float)(sampleCount - j - 1) / 320f;
			}
			AudioClip audioClip = AudioClip.Create("Live audience reply", sampleCount, 1, 32000, stream: false);
			if ((bool)audioClip && audioClip.SetData(MemoryExtensions.AsSpan(samples, 0, sampleCount), 0))
			{
				return (clip: audioClip, failure: null);
			}
			if ((bool)audioClip)
			{
				UnityEngine.Object.Destroy(audioClip);
			}
			return (clip: null, failure: "clip_load_failed");
		}
	}

	private double nextClarificationTime;

	private EvaluatedSpeech latestSpeech;

	private EvaluatedSpeech reviewedSpeech;

	private UnityWebRequest clarificationReview;

	private ReplyPcm acknowledgmentDownload;

	private ClarificationAnswer clarificationAnswer;

	public AudienceSeating seating;

	public Transform presenterTarget;

	public Transform slideTarget;

	[SerializeField]
	private AudioClip closingApplause;

	private const float ClosingApplauseVolume = 0.09f;

	private const float ClosingApplauseDuration = 2.8f;

	private const string ClosingApplauseCue = "closing_applause";

	private AudioSource seatedRustleSource;

	private AudioClip seatShiftCloth;

	private AudioClip seatResettleCloth;

	private System.Random seatedRustleRandom;

	private double nextSeatedRustle;

	private int lastRustleSeat = -1;

	private int nextListeningMotionSeat;

	private PresentationFlowController randomReactionFlow;

	private PresentationFlowController waitingForStudyStart;

	private static readonly string[] OpeningGestures = new string[10] { "ACT_05.seatadjust", "ACT_07.self_contact", "ACT_06.smallstretch", "ACT_03.devicechecking", "ACT_01.laptoptyping", "ACT_09.note_taking", "ACT_05.seatadjust", "ACT_07.self_contact", "ACT_06.smallstretch", "" };

	private readonly List<OpeningListener> openingListeners = new List<OpeningListener>();

	private AudienceAnimationPlayer openingSpeaker;

	private double openingConversationAt;

	private readonly List<AudienceAnimationPlayer> presentationPlayers = new List<AudienceAnimationPlayer>();

	private AudienceAnimationPlayer[] randomPlayers;

	private double[] nextReactionTimes;

	private StudyTraceOpportunity[] replay;

	private int replayIndex;

	private PresentationFlowController presentationFlow;

	private int nextSlideListener;

	private const string QuietSlideLookTrigger = "listener_checks_wall_slide";

	private SlideLaserPointer slideLaser;

	private int observedLaserAim;

	private int laserResponders;

	private int nextLaserListener;

	private double nextLaserResponse;

	private double nextSlideGlance;

	private double nextQuietSlideLook = 5.0;

	private double liveHesitationEpisode = double.NegativeInfinity;

	private double nextHesitationAttempt;

	private double liveHesitationGazeAt = double.PositiveInfinity;

	private int liveHesitationGazeStep;

	private int liveHesitationListener = -1;

	private int nextHesitationSeat;

	private double nextHumorReaction;

	private const int MaxLaughingListeners = 4;

	private RectTransform slideSurface;

	private RectTransform deskSlideSurface;

	private RectTransform podiumScriptSurface;

	private MeshCollider podiumCollider;

	private RawImage wallSlideImage;

	private Transform headCamera;

	private Transform headTrackingRoot;

	private AudienceGazeController[] cachedGazes;

	private InputDevice headDevice;

	private double nextGazeCheck;

	private readonly PromptGazeReminder promptGazeReminder = new PromptGazeReminder();

	private GameObject promptGazeCaption;

	private TMP_Text promptGazeLabel;

	private TMP_Text promptGazeArrow;

	private PodiumScriptToggle promptGazeStyle;

	private Material promptGazePanelMaterial;

	private RectTransform centeredGazeHud;

	private GazePromptTarget promptCaptionTarget;

	private TMP_FontAsset promptGazeFont;

	private AudioSource promptGazeVoice;

	private AudioClip promptGazeVoiceClip;

	private string promptGazeVoiceLanguage;

	private readonly EyeContactGate eyeContactGate = new EyeContactGate(0.18, 0.75);

	private double nextEyeContactDiagnostic;

	private string lastEyeContactDiagnostic;

	private int lastEyeContactCandidate = -1;

	private readonly EyeContactGate screenLookGate = new EyeContactGate();

	private readonly PendingSlideLook[] pendingSlideLooks = new PendingSlideLook[5];

	private int pendingSlideCount;

	private int pendingSlideIndex;

	private Vector2? pendingSlideFocus;

	private string pendingSlideTrigger;

	private readonly HashSet<int> photographedSlides = new HashSet<int>();

	private double slidePhotoUntil;

	private double nextSlidePhotoAttempt;

	private double nextRoomPhoto;

	private AudienceAnimationPlayer requestedPhotoPlayer;

	private int requestedPhotoCount;

	private int requestedPhotoSlide = -1;

	private int nextPhotoListener;

	private readonly List<XRDisplaySubsystem> frameTimingDisplays = new List<XRDisplaySubsystem>();

	private int frameTimingCount;

	private int frameTimingSlowCount;

	private float frameTimingSeconds;

	private float frameTimingWorst;

	private const double LiveReplyDeadline = 2.0;

	private const double OpenReplyDeadline = 2.8;

	private const double MinimumDirectReplyAge = 0.3;

	private const double WavFallbackReplyDeadline = 4.6;

	private const double ClarificationDeadline = 3.6;

	private const double AppraisalActorWait = 0.3;

	private const double LiveReplyGestureLead = 0.10;

	private const double LiveReplyMinimumGestureLead = 0.07;

	private const double LiveReplyTransportMargin = 0.06;

	private const double MaxGestureLead = 0.4;

	private const float MinimumReplySignal = 0.0001f;

	private LiveReply currentReply;

	private int nextReplyListener = -1;

	private double nextReplyTime;

	private double lastReplyEndedAt = double.NegativeInfinity;

	private bool PresentationGazeIsRunning => (bool)presentationFlow && presentationFlow.State == PresentationFlowState.Running && !presentationFlow.StudyAudienceFinished && !presentationFlow.Clock.IsPaused;

	private bool CanUseContextGaze => PresentationGazeIsRunning && !presentationFlow.UsesRandomAudienceReactions;

	private void OnAudienceSpeechEvaluated(string requestId, AudioSegmentPayload payload)
	{
		latestSpeech = new EvaluatedSpeech(requestId, payload);
	}

	private bool HasQuietTurn(EvaluatedSpeech speech, double now, double deadline)
	{
		double num = now - speech.End;
		return speech.RequestId != null && num >= (speech.AtBoundary ? 0.42 : 0.68) && num < deadline && !presentationFlow.PresenterResumed(speech.CaptureEnd);
	}

	private void TryBeginClarificationGesture(LiveReply reply, double now)
	{
		if (clarificationReview != null)
		{
			if (!clarificationReview.isDone)
			{
				return;
			}
			string text = ClarificationVerdict();
			ClearClarificationReview();
			if (text != "ask")
			{
				EndLiveReply("clarification_superseded");
				return;
			}
			reply.ConfirmedThrough = reviewedSpeech.RequestId;
		}
		if (latestSpeech.RequestId != reply.ConfirmedThrough)
		{
			if (!BeginClarificationReview(reply, latestSpeech, 0.0, voice: false))
			{
				EndLiveReply("clarification_review_failed");
			}
		}
		else if (HasQuietTurn(latestSpeech, now, 3.6) && BeginBufferedSpeakingTurn(reply, now))
		{
			nextClarificationTime = now + 35.0;
		}
	}

	private void StartClarificationAnswer(LiveReply question)
	{
		clarificationAnswer = new ClarificationAnswer
		{
			Question = question,
			After = presentationFlow.Clock.ElapsedSeconds
		};
	}

	private void UpdateClarificationAnswer()
	{
		ClarificationAnswer clarificationAnswer = this.clarificationAnswer;
		if (clarificationAnswer == null)
		{
			return;
		}
		LiveReply question = clarificationAnswer.Question;
		if (!presentationFlow || !presentationFlow.CanReplyToAudienceQuestion || AudioListener.pause || !question.Animation || !question.Animation.isActiveAndEnabled)
		{
			EndClarificationAnswer();
			return;
		}
		if ((bool)clarificationAnswer.Acknowledgment)
		{
			if (!question.Speaker || !question.Speaker.IsSpeaking)
			{
				EndClarificationAnswer();
			}
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		if (elapsedSeconds - clarificationAnswer.After > 14.0)
		{
			EndClarificationAnswer();
			return;
		}
		if (currentReply != null)
		{
			EndClarificationAnswer();
			return;
		}
		if (clarificationReview != null)
		{
			if (!clarificationReview.isDone)
			{
				return;
			}
			string text = ClarificationVerdict();
			if (text == "clear" || (text == "partial" && reviewedSpeech.RequestId == latestSpeech.RequestId && HasQuietTurn(reviewedSpeech, elapsedSeconds, 2.0)))
			{
				AcknowledgeClarificationAnswer(clarificationAnswer, text, elapsedSeconds);
				return;
			}
			ClearClarificationReview();
		}
		if (!(latestSpeech.RequestId == clarificationAnswer.LastReviewed) && !(latestSpeech.End <= clarificationAnswer.After + 0.1) && (latestSpeech.AtBoundary || !(elapsedSeconds - latestSpeech.End < 0.55)))
		{
			clarificationAnswer.LastReviewed = latestSpeech.RequestId;
			bool voice = Guid.TryParse(question.RequestId, out var result) && (result.GetHashCode() & 3) == 0 && HasQuietTurn(latestSpeech, elapsedSeconds, 2.0);
			if (!BeginClarificationReview(question, latestSpeech, clarificationAnswer.After, voice))
			{
				EndClarificationAnswer();
			}
		}
	}

	private void AcknowledgeClarificationAnswer(ClarificationAnswer answer, string verdict, double now)
	{
		LiveReply question = answer.Question;
		bool flag = question.Animation.PlayClarificationReaction(verdict == "clear", reviewedSpeech.RequestId);
		RecordLiveReply(question, "live_clarification_answer", verdict);
		RecordLiveReply(question, "live_clarification_gesture", flag ? "played" : "suppressed");
		if (verdict == "clear" && acknowledgmentDownload != null && reviewedSpeech.RequestId == latestSpeech.RequestId && HasQuietTurn(reviewedSpeech, now, 2.0))
		{
			AudioClip item = acknowledgmentDownload.CreateClip().clip;
			if ((bool)item && (bool)question.Speaker && question.Speaker.PlayLiveReply(item))
			{
				answer.Acknowledgment = item;
				RecordLiveReply(question, "live_clarification_acknowledgment", null);
			}
			else if ((bool)item)
			{
				UnityEngine.Object.Destroy(item);
			}
		}
		ClearClarificationReview();
		if (!answer.Acknowledgment)
		{
			EndClarificationAnswer();
		}
	}

	private bool BeginClarificationReview(LiveReply reply, EvaluatedSpeech through, double after, bool voice)
	{
		reviewedSpeech = through;
		acknowledgmentDownload = (voice ? new ReplyPcm() : null);
		DownloadHandler downloadHandler = ((acknowledgmentDownload != null) ? ((DownloadHandler)acknowledgmentDownload) : ((DownloadHandler)new DownloadHandlerBuffer()));
		clarificationReview = presentationFlow.CreateClarificationReviewRequest(reply.RequestId, through.RequestId, after, voice, downloadHandler);
		if (clarificationReview == null)
		{
			downloadHandler.Dispose();
			acknowledgmentDownload = null;
			return false;
		}
		try
		{
			clarificationReview.SendWebRequest();
			return true;
		}
		catch (InvalidOperationException)
		{
			ClearClarificationReview();
			return false;
		}
	}

	private string ClarificationVerdict()
	{
		return (clarificationReview.result == UnityWebRequest.Result.Success) ? clarificationReview.GetResponseHeader("X-Rehear-Clarification") : null;
	}

	private void ClearClarificationReview()
	{
		if (clarificationReview != null)
		{
			if (!clarificationReview.isDone)
			{
				clarificationReview.Abort();
			}
			clarificationReview.Dispose();
		}
		clarificationReview = null;
		acknowledgmentDownload = null;
	}

	private void EndClarificationAnswer()
	{
		ClarificationAnswer clarificationAnswer = this.clarificationAnswer;
		if (clarificationAnswer == null)
		{
			return;
		}
		this.clarificationAnswer = null;
		ClearClarificationReview();
		if ((bool)clarificationAnswer.Acknowledgment)
		{
			if ((bool)clarificationAnswer.Question.Speaker)
			{
				clarificationAnswer.Question.Speaker.StopSpeech();
			}
			UnityEngine.Object.Destroy(clarificationAnswer.Acknowledgment);
		}
	}

	public void CloseStudyPlayback(string reason)
	{
		EndLiveReply(reason);
		if ((bool)promptGazeVoice)
		{
			promptGazeVoice.Stop();
		}
		if ((bool)seatedRustleSource)
		{
			seatedRustleSource.Stop();
		}
		AudienceAgent[] members = seating.members;
		foreach (AudienceAgent audienceAgent in members)
		{
			if ((bool)audienceAgent)
			{
				audienceAgent.GetComponent<AudienceAnimationPlayer>()?.CloseStudyPlayback(reason);
			}
		}
	}

	public async Task PlayClosingApplauseAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (!isActiveAndEnabled)
		{
			return;
		}
		AudienceAgent[] obj = (seating ? seating.members : null);
		AudienceAnimationPlayer[] audience = ((obj != null) ? (from member in obj
			where member
			select member.GetComponent<AudienceAnimationPlayer>() into audienceAnimationPlayer
			where (bool)audienceAnimationPlayer && audienceAnimationPlayer.isActiveAndEnabled
			orderby audienceAnimationPlayer.Gender
			select audienceAnimationPlayer).ThenBy((AudienceAnimationPlayer audienceAnimationPlayer) => audienceAnimationPlayer.name, StringComparer.Ordinal).ToArray() : null) ?? Array.Empty<AudienceAnimationPlayer>();
		List<AudienceAnimationPlayer> applauding = new List<AudienceAnimationPlayer>(audience.Length);
		Vector3 center = Vector3.zero;
		AudioSource source = null;
		StudyRecorder study = (presentationFlow ? presentationFlow.Study : null);
		double roundTime = (presentationFlow ? presentationFlow.Clock.ElapsedSeconds : 0.0);
		try
		{
			for (int i = 0; i < audience.Length; i++)
			{
				AudienceAnimationPlayer player = audience[i];
				player.CloseStudyPlayback("presentation_ended");
				if (player.PlayClosingApplause(FeedbackAudienceApplause.VariationFor(audience, i)))
				{
					applauding.Add(player);
				}
				center += player.transform.position;
			}
			if ((bool)closingApplause)
			{
				center = ((audience.Length != 0) ? (center / audience.Length) : transform.position);
				source = CreateClosingApplauseSource(center + Vector3.up * 1.1f);
				source.Play();
				RecordClosingApplause(study, roundTime, "audio_onset", source.volume);
			}
			else
			{
				RecordClosingApplause(study, roundTime, "audio_no_output", 0f, "missing_audio_clip");
			}
			if (!source && applauding.Count == 0)
			{
				return;
			}
			float[] output = ((study != null && (bool)source) ? new float[256] : null);
			double start = Time.unscaledTimeAsDouble;
			float duration = source ? Mathf.Min(ClosingApplauseDuration, closingApplause.length) : ClosingApplauseDuration;
			while ((bool)this && isActiveAndEnabled)
			{
				float elapsed = (float)(Time.unscaledTimeAsDouble - start);
				if (elapsed >= duration)
				{
					break;
				}
				if ((bool)source)
				{
					float envelope = Mathf.Min(elapsed / 0.2f, (duration - elapsed) / 0.5f);
					source.volume = ClosingApplauseVolume * Mathf.SmoothStep(0f, 1f, envelope);
					if (output != null && source.isPlaying && AudioListener.volume > 0.001f)
					{
						source.GetOutputData(output, 0);
						float peak = 0f;
						float[] array = output;
						foreach (float sample in array)
						{
							peak = Mathf.Max(peak, Mathf.Abs(sample));
						}
						if (peak >= 0.0001f)
						{
							RecordClosingApplause(study, roundTime + (double)elapsed, "audio_output", peak);
							output = null;
						}
					}
				}
				await Awaitable.NextFrameAsync(cancellationToken);
			}
			if (output != null)
			{
				RecordClosingApplause(study, roundTime + (double)duration, "audio_no_output", 0f,
					AudioListener.volume <= 0.001f ? "listener_muted" :
					closingApplause.loadState != AudioDataLoadState.Loaded ? "clip_data_not_loaded" : "no_signal_from_source");
			}
		}
		finally
		{
			if ((bool)source)
			{
				source.Stop();
				UnityEngine.Object.Destroy(source.gameObject);
			}
			foreach (AudienceAnimationPlayer player2 in applauding)
			{
				if ((bool)player2 && player2.IsApplauding)
				{
					player2.StopAction();
				}
			}
		}
	}

	private AudioSource CreateClosingApplauseSource(Vector3 position)
	{
		GameObject gameObject = new GameObject("Closing Audience Applause");
		gameObject.transform.SetParent(transform, worldPositionStays: false);
		gameObject.transform.position = position;
		AudioSource audioSource = gameObject.AddComponent<AudioSource>();
		audioSource.playOnAwake = false;
		audioSource.clip = closingApplause;
		audioSource.spatialBlend = 1f;
		audioSource.dopplerLevel = 0f;
		audioSource.minDistance = 3f;
		audioSource.maxDistance = 15f;
		audioSource.spread = 70f;
		audioSource.priority = 16;
		audioSource.ignoreListenerPause = true;
		audioSource.volume = ClosingApplauseVolume * 0.15f;
		return audioSource;
	}

	private void RecordClosingApplause(StudyRecorder study, double time, string eventType, float intensity, string reason = null)
	{
		study?.Record(new StudyEvent
		{
			event_type = eventType,
			time_sec = time,
			action_code = "closing_applause",
			source = (closingApplause ? closingApplause.name : null),
			intensity = intensity,
			reason = reason,
			presentation_success = (reason == null)
		});
	}

	private void Start()
	{
		if (closingApplause && closingApplause.loadState == AudioDataLoadState.Unloaded)
		{
			closingApplause.LoadAudioData();
		}
		PresentationFlowController presentationFlowController = UnityEngine.Object.FindFirstObjectByType<PresentationFlowController>();
		if (!presentationFlowController || presentationFlowController.gameObject.scene != gameObject.scene)
		{
			return;
		}
		presentationFlow = presentationFlowController;
		seatShiftCloth = Resources.Load<AudioClip>("Study/Audio/SeatShiftCloth");
		seatResettleCloth = Resources.Load<AudioClip>("Study/Audio/SeatResettleCloth");
		seatedRustleRandom = new System.Random(AudienceExperiment.SeedFor(gameObject.scene.name) ?? Environment.TickCount);
		nextSeatedRustle = 5.0 + seatedRustleRandom.NextDouble() * 4.0;
		presentationFlowController.SlideTransitioned += OnSlideTransition;
		presentationFlowController.HumorDetected += OnHumorDetected;
		presentationFlowController.ImportantSlideExplained += OpenSlidePhotoWindow;
		presentationFlowController.AudienceQuestionDetected += OnAudienceQuestionDetected;
		presentationFlowController.AudienceSpeechEvaluated += OnAudienceSpeechEvaluated;
		presentationFlowController.LiveReplyVoiceHint = GetLiveReplyVoiceHint;
		slideSurface = (slideTarget ? (slideTarget.Find("SlideScreen") as RectTransform) : null);
		wallSlideImage = (slideSurface ? slideSurface.GetComponent<RawImage>() : null);
		PresentationManager presentationManager = UnityEngine.Object.FindFirstObjectByType<PresentationManager>();
		if ((bool)presentationManager && presentationManager.gameObject.scene == gameObject.scene)
		{
			deskSlideSurface = (presentationManager.deskScreen ? presentationManager.deskScreen.rectTransform : null);
			if (!slideSurface && (bool)presentationManager.slideScreen)
			{
				wallSlideImage = presentationManager.slideScreen;
				slideSurface = wallSlideImage.rectTransform;
			}
			if ((bool)deskSlideSurface)
			{
				podiumCollider = deskSlideSurface.GetComponentInParent<MeshCollider>();
			}
			PodiumScriptToggle podiumScriptToggle = (podiumCollider ? podiumCollider.GetComponentInChildren<PodiumScriptToggle>(includeInactive: true) : UnityEngine.Object.FindFirstObjectByType<PodiumScriptToggle>(FindObjectsInactive.Include));
			if ((bool)podiumScriptToggle && (bool)podiumScriptToggle.scriptPanel)
			{
				podiumScriptSurface = podiumScriptToggle.scriptPanel.transform as RectTransform;
			}
			promptGazeStyle = podiumScriptToggle;
			promptGazeFont = (((bool)podiumScriptToggle && (bool)podiumScriptToggle.label) ? podiumScriptToggle.label.font : TMP_Settings.defaultFontAsset);
			slideLaser = presentationManager.GetSlideLaser();
			if ((bool)slideLaser)
			{
				slideLaser.WallFocusUpdated += UpdateControllerLaser;
			}
		}
		XROrigin xROrigin = UnityEngine.Object.FindFirstObjectByType<XROrigin>();
		if ((bool)xROrigin && (bool)xROrigin.Camera)
		{
			headCamera = xROrigin.Camera.transform;
			headTrackingRoot = xROrigin.transform;
		}
		cachedGazes = new AudienceGazeController[seating.members.Length];
		for (int i = 0; i < cachedGazes.Length; i++)
		{
			if ((bool)seating.members[i])
			{
				cachedGazes[i] = seating.members[i].GetComponent<AudienceGazeController>();
				if ((bool)cachedGazes[i])
				{
					cachedGazes[i].ConfigureSlideLaser(slideLaser);
					cachedGazes[i].SetPresenterEyeTarget(headCamera);
				}
			}
		}
		AudienceAgent[] members = seating.members;
		foreach (AudienceAgent audienceAgent in members)
		{
			AudienceAnimationPlayer component = audienceAgent.GetComponent<AudienceAnimationPlayer>();
			if ((bool)component)
			{
				component.UsePresentationMotionLimits();
				presentationPlayers.Add(component);
			}
			audienceAgent.GetComponent<AudienceGazeController>()?.UsePresentationGazeLimits();
		}
		if (AudienceExperiment.IsStudyRound(gameObject.scene.name))
		{
			StudyRecorder study = AudienceExperiment.Study;
			IOrderedEnumerable<AudienceAgent> orderedEnumerable = seating.members.Where((AudienceAgent agent) => agent).OrderBy((AudienceAgent agent) => agent.AgentId, StringComparer.Ordinal);
			System.Random openingRandom = new System.Random(AudienceExperiment.SeedFor(gameObject.scene.name).GetValueOrDefault());
			int[] array = (from _ in Enumerable.Range(0, OpeningGestures.Length)
				orderby openingRandom.Next()
				select _).ToArray();
			int num = 0;
			foreach (AudienceAgent item in orderedEnumerable)
			{
				AudienceAnimationPlayer component2 = item.GetComponent<AudienceAnimationPlayer>();
				component2?.ConfigureStudy(study, presentationFlowController.Clock, item.AgentId);
				AudienceGazeController component3 = item.GetComponent<AudienceGazeController>();
				int num2 = array[num++ % array.Length];
				if ((bool)component3)
				{
					component3.SetWaitingForPresentation(waiting: true, num2 % 3 == 0 || num2 == 9);
				}
				openingListeners.Add(new OpeningListener
				{
					Player = component2,
					Gaze = component3,
					Seat = item.GetComponent<AudienceSeatAssignment>(),
					Gesture = num2,
					Next = Time.unscaledTimeAsDouble + 0.1 + (double)num2 * 0.16,
					OrientDelay = 0.12f + (float)num2 * 0.13f,
					InitialSlideSeconds = ((num2 % 4 == 0) ? 0f : (3.2f + (float)num2 * 0.37f))
				});
			}
			PlanOpeningActivities(Time.unscaledTimeAsDouble);
			waitingForStudyStart = presentationFlowController;
			if (study.ControlTrace != null && presentationFlowController.UsesRandomAudienceReactions)
			{
				replay = study.ControlTrace.opportunities;
			}
		}
		if (presentationFlowController.UsesRandomAudienceReactions)
		{
			randomReactionFlow = presentationFlowController;
			randomPlayers = new AudienceAnimationPlayer[seating.members.Length];
			nextReactionTimes = new double[randomPlayers.Length];
			for (int num3 = 0; num3 < randomPlayers.Length; num3++)
			{
				randomPlayers[num3] = seating.members[num3].GetComponent<AudienceAnimationPlayer>();
				nextReactionTimes[num3] = UnityEngine.Random.Range(1f, 5f);
			}
		}
	}

	private void OnDestroy()
	{
		if ((bool)slideLaser)
		{
			slideLaser.WallFocusUpdated -= UpdateControllerLaser;
		}
		EndLiveReply("scene_unloaded");
		if ((bool)centeredGazeHud && Application.isPlaying)
		{
			UnityEngine.Object.Destroy(centeredGazeHud.gameObject);
		}
		if ((bool)promptGazePanelMaterial)
		{
			if (Application.isPlaying)
			{
				UnityEngine.Object.Destroy(promptGazePanelMaterial);
			}
			else
			{
				UnityEngine.Object.DestroyImmediate(promptGazePanelMaterial);
			}
		}
		if ((bool)presentationFlow)
		{
			presentationFlow.SlideTransitioned -= OnSlideTransition;
			presentationFlow.HumorDetected -= OnHumorDetected;
			presentationFlow.ImportantSlideExplained -= OpenSlidePhotoWindow;
			presentationFlow.AudienceQuestionDetected -= OnAudienceQuestionDetected;
			presentationFlow.AudienceSpeechEvaluated -= OnAudienceSpeechEvaluated;
			presentationFlow.LiveReplyVoiceHint = null;
		}
	}

	private void PlanOpeningActivities(double now)
	{
		foreach (OpeningListener openingListener2 in openingListeners)
		{
			openingListener2.InOpeningConversation = (bool)openingListener2.Player && (bool)openingListener2.Seat && openingListener2.Seat.TryGetConversationVariation(out var _);
		}
		openingSpeaker = openingListeners.FirstOrDefault((OpeningListener listener) => listener.InOpeningConversation)?.Player;
		if (Enumerable.Count(openingListeners, (OpeningListener listener) => listener.InOpeningConversation) != 2)
		{
			openingSpeaker = null;
			foreach (OpeningListener openingListener3 in openingListeners)
			{
				openingListener3.InOpeningConversation = false;
			}
		}
		openingConversationAt = now + 0.32;
		OpeningListener laptop = openingListeners.FirstOrDefault((OpeningListener listener) => !listener.InOpeningConversation && (bool)listener.Player && (bool)listener.Seat && listener.Seat.Allows("ACT_01.laptoptyping"));
		OpeningListener openingListener = openingListeners.FirstOrDefault((OpeningListener listener) => !listener.InOpeningConversation && listener != laptop && (bool)listener.Player);
		if (laptop != null)
		{
			laptop.Gesture = 4;
			laptop.Next = now + 0.16;
		}
		if (openingListener != null)
		{
			openingListener.Gesture = 3;
			openingListener.Next = now + 0.48;
		}
	}

	private void UpdateOpeningAudience()
	{
		if (!waitingForStudyStart)
		{
			return;
		}
		if (waitingForStudyStart.State == PresentationFlowState.Running)
		{
			double elapsedSeconds = waitingForStudyStart.Clock.ElapsedSeconds;
			foreach (OpeningListener openingListener in openingListeners)
			{
				if (!openingListener.Oriented && !(elapsedSeconds < (double)openingListener.OrientDelay))
				{
					openingListener.Oriented = true;
					if ((bool)openingListener.Player)
					{
						openingListener.Player.FinishOpeningActivity();
					}
					if ((bool)openingListener.Gaze)
					{
						openingListener.Gaze.BeginPresentationFocus(openingListener.InitialSlideSeconds);
					}
				}
			}
			if (openingListeners.All((OpeningListener listener) => listener.Oriented))
			{
				openingListeners.Clear();
				waitingForStudyStart = null;
			}
		}
		else
		{
			if (waitingForStudyStart.Clock.IsRunning)
			{
				return;
			}
			double unscaledTimeAsDouble = Time.unscaledTimeAsDouble;
			if ((bool)openingSpeaker && unscaledTimeAsDouble >= openingConversationAt)
			{
				openingSpeaker.PlayOpeningActivity("ACT_08.side_conversation", 4.2f);
				openingConversationAt = unscaledTimeAsDouble + 17.0;
			}
			foreach (OpeningListener openingListener2 in openingListeners)
			{
				if ((bool)openingListener2.Player && !openingListener2.InOpeningConversation && !(unscaledTimeAsDouble < openingListener2.Next))
				{
					int gesture = openingListener2.Gesture;
					string text = OpeningGestures[gesture];
					if (!string.IsNullOrEmpty(text) && (bool)openingListener2.Seat && !openingListener2.Seat.Allows(text))
					{
						text = OpeningGestures[gesture % 3];
					}
					if (!string.IsNullOrEmpty(text))
					{
						openingListener2.Player.PlayOpeningActivity(text, 2.7f + (float)(gesture % 4) * 0.55f);
					}
					openingListener2.Next = unscaledTimeAsDouble + 8.0 + (double)gesture * 0.55;
					openingListener2.Gesture = (gesture + 3) % OpeningGestures.Length;
				}
			}
		}
	}

	private void OnSlideTransition()
	{
		CompleteSlidePhoto();
		slidePhotoUntil = 0.0;
		foreach (AudienceAnimationPlayer presentationPlayer in presentationPlayers)
		{
			if ((bool)presentationPlayer)
			{
				presentationPlayer.CancelUncapturedSlidePhoto();
			}
		}
		requestedPhotoPlayer = null;
		pendingSlideCount = (pendingSlideIndex = 0);
		SubmitSlideFocus(null, "slide_transition");
	}

	private void OpenSlidePhotoWindow(int slide, double speechEnd)
	{
		if (CanUseContextGaze && presentationFlow.CanStartSlidePhoto && (bool)wallSlideImage && wallSlideImage.isActiveAndEnabled && (bool)wallSlideImage.texture && slide == presentationFlow.CurrentSlideIndex && !(speechEnd <= 0.0))
		{
			double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
			if (!(elapsedSeconds - speechEnd > 4.0) && !(elapsedSeconds < speechEnd))
			{
				slidePhotoUntil = speechEnd + 6.0;
			}
		}
	}

	private void CompleteSlidePhoto()
	{
		if ((bool)requestedPhotoPlayer && requestedPhotoPlayer.SlidePhotoCount != requestedPhotoCount)
		{
			photographedSlides.Add(requestedPhotoSlide);
			nextRoomPhoto = presentationFlow.Clock.ElapsedSeconds + 6.0;
			presentationFlow.Study?.Record(new StudyEvent
			{
				event_type = "slide_photo_captured",
				time_sec = presentationFlow.Clock.ElapsedSeconds,
				slide_index = requestedPhotoSlide,
				agent_id = requestedPhotoPlayer.GetComponent<AudienceAgent>()?.AgentId,
				action_code = "ACT_02.photoslide"
			});
			requestedPhotoPlayer = null;
		}
	}

	private void UpdateSlidePhoto()
	{
		if (!CanUseContextGaze)
		{
			return;
		}
		CompleteSlidePhoto();
		if (!presentationFlow.CanStartSlidePhoto || !wallSlideImage || !wallSlideImage.isActiveAndEnabled || !wallSlideImage.texture)
		{
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		int slide = presentationFlow.CurrentSlideIndex;
		if (elapsedSeconds < nextRoomPhoto || elapsedSeconds < nextSlidePhotoAttempt || photographedSlides.Contains(slide))
		{
			return;
		}
		double minimumVisible = slide == 0 ? 8.0 : 2.0;
		const double imagePhotoWindow = 22.0;
		double slideVisibleSeconds = presentationFlow.SlideVisibleSeconds;
		bool imageLed = elapsedSeconds >= slidePhotoUntil && presentationFlow.CanStartImageLedPhoto &&
			slideVisibleSeconds >= minimumVisible && slideVisibleSeconds < minimumVisible + imagePhotoWindow;
		if (elapsedSeconds >= slidePhotoUntil && !imageLed)
		{
			return;
		}
		double val = imageLed ? elapsedSeconds + minimumVisible + imagePhotoWindow - slideVisibleSeconds : slidePhotoUntil;
		foreach (AudienceAnimationPlayer presentationPlayer in presentationPlayers)
		{
			if ((bool)presentationPlayer && presentationPlayer.HasSlidePhoto)
			{
				return;
			}
		}
		AudienceAgent[] members = seating.members;
		int num2 = nextPhotoListener;
		for (int i = 0; i < members.Length; i++)
		{
			int num3 = (num2 + i) % members.Length;
			AudienceAgent audienceAgent = members[num3];
			if ((bool)audienceAgent && currentReply?.Agent != audienceAgent && cachedGazes[num3] &&
				audienceAgent.TryGetComponent<AudienceAnimationPlayer>(out var player) && player.CanPhotographSlide)
			{
				var gaze = cachedGazes[num3];
				gaze.SetPhotoSlideSurface(wallSlideImage.rectTransform);
				if (!gaze.TryGetPhotoSlidePoint(out _))
				{
					continue;
				}
				requestedPhotoPlayer = player;
				requestedPhotoSlide = slide;
				requestedPhotoCount = player.SlidePhotoCount;
				nextSlidePhotoAttempt = elapsedSeconds + 0.5;
				presentationFlow.SubmitLocalReaction(new UnityCommandDto
				{
					agent_id = audienceAgent.AgentId,
					start_time = (float)elapsedSeconds,
					layer = "Body",
					action_id = "ACT_02.photoslide",
					selected_behavior_id = "ACT_02",
					selected_variation_id = "ACT_02.photoslide",
					duration = 4f,
					intensity = 1f,
					blend_mode = "override"
				}, imageLed ? "image_led_slide_photo" : "important_visual_slide_photo", () =>
					player && player.CanPhotographSlide && presentationFlow.CanStartSlidePhoto &&
					presentationFlow.CurrentSlideIndex == slide && wallSlideImage && wallSlideImage.isActiveAndEnabled &&
					wallSlideImage.texture && presentationFlow.Clock.ElapsedSeconds < val);
				nextPhotoListener = (num3 + 1) % members.Length;
				break;
			}
		}
	}

	private void SubmitSlideFocus(Vector2? focus, string trigger)
	{
		if (!CanUseContextGaze || cachedGazes == null)
		{
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		bool flag = trigger == "slide_transition";
		bool flag2 = trigger == "listener_checks_wall_slide";
		if ((!flag && elapsedSeconds < nextSlideGlance) || pendingSlideCount > 0)
		{
			return;
		}
		AudienceAgent[] members = seating.members;
		int num;
		if (flag2)
		{
			num = UnityEngine.Random.Range(2, 4);
		}
		else
		{
			num = (flag ? Mathf.Min(UnityEngine.Random.Range(2, 5), (members.Length + 1) / 2) : UnityEngine.Random.Range(2, 5));
		}
		int num2 = nextSlideListener;
		double num3 = elapsedSeconds + (double)(flag ? UnityEngine.Random.Range(0.1f, 0.24f) : UnityEngine.Random.Range(0.15f, 0.3f));
		for (int i = 0; i < members.Length; i++)
		{
			if (pendingSlideCount >= num)
			{
				break;
			}
			int num4 = (num2 + i) % members.Length;
			AudienceGazeController audienceGazeController = cachedGazes[num4];
			if ((bool)members[num4] && (bool)audienceGazeController && (flag ? audienceGazeController.CanTakeSlideRefreshLook() : audienceGazeController.CanTakeWallSlideLook(flag2)))
			{
				nextSlideListener = (num4 + 1) % members.Length;
				pendingSlideLooks[pendingSlideCount++] = new PendingSlideLook
				{
					listener = num4,
					time = num3,
					duration = (flag ? UnityEngine.Random.Range(1.7f, 2.65f) : UnityEngine.Random.Range(3.5f, 4.7f))
				};
				num3 += (double)(flag2 ? UnityEngine.Random.Range(0.55f, 0.9f) : (flag ? UnityEngine.Random.Range(0.28f, 0.55f) : UnityEngine.Random.Range(0.2f, 0.45f)));
			}
		}
		if (pendingSlideCount != 0)
		{
			pendingSlideIndex = 0;
			pendingSlideFocus = focus;
			pendingSlideTrigger = trigger;
			if (!flag2)
			{
				nextSlideGlance = elapsedSeconds + 6.0;
			}
		}
	}

	private void UpdateQuietSlideLook()
	{
		if (CanUseContextGaze && pendingSlideCount <= 0 && (bool)wallSlideImage && wallSlideImage.isActiveAndEnabled && (bool)wallSlideImage.texture)
		{
			double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
			if (!(elapsedSeconds < nextQuietSlideLook))
			{
				nextQuietSlideLook = elapsedSeconds + 1.0;
				SubmitSlideFocus(null, "listener_checks_wall_slide");
			}
		}
	}

	private void UpdateLiveHesitation()
	{
		if (!presentationFlow || !presentationFlow.TryGetLiveHesitation(out var episode) || cachedGazes == null)
		{
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		if (liveHesitationEpisode != episode)
		{
			if (elapsedSeconds < nextHesitationAttempt)
			{
				return;
			}
			nextHesitationAttempt = elapsedSeconds + 0.2;
			for (int i = 0; i < cachedGazes.Length; i++)
			{
				int num = (nextHesitationSeat + i) % cachedGazes.Length;
				AudienceGazeController audienceGazeController = cachedGazes[num];
				AudienceAgent audienceAgent = seating.members[num];
				if (!audienceAgent || !audienceGazeController || !audienceGazeController.CanTakeContextGaze || currentReply?.Agent == audienceAgent)
				{
					continue;
				}
				AudienceAnimationPlayer component = audienceAgent.GetComponent<AudienceAnimationPlayer>();
				if ((bool)component && component.PresentationSuppressionForCommand("AL_02.slight_head_tilt_check", sustainedQuiet: true) == null)
				{
					string sync_group = Guid.NewGuid().ToString("N");
					bool played = presentationFlow.TrySubmitLiveHesitation(new UnityCommandDto[2]
					{
						new UnityCommandDto
						{
							agent_id = audienceAgent.AgentId,
							layer = "Body",
							action_id = "body.slight_head_tilt_check",
							selected_variation_id = "AL_02.slight_head_tilt_check",
							duration = 1.4f,
							intensity = 0.94f,
							priority = 45,
							start_time = (float)elapsedSeconds,
							sync_group = sync_group,
							blend_mode = "override",
							backchannel_vocal = BackchannelVocalCue.QuietCheck
						},
						new UnityCommandDto
						{
							agent_id = audienceAgent.AgentId,
							layer = "GazeHead",
							action_id = "gaze_head.presenter_eye_contact",
							selected_variation_id = "AL_02.slight_head_tilt_check",
							duration = 1.5f,
							intensity = 1f,
							start_time = (float)elapsedSeconds,
							sync_group = sync_group,
							blend_mode = "override",
							backchannel_vocal = BackchannelVocalCue.Silent
						}
					});
					if (!played)
					{
						continue;
					}
					liveHesitationEpisode = episode;
					liveHesitationListener = num;
					liveHesitationGazeAt = elapsedSeconds + 1.8;
					liveHesitationGazeStep = 0;
					nextHesitationSeat = (num + 1) % cachedGazes.Length;
					break;
				}
			}
		}
		else
		{
			if (elapsedSeconds < liveHesitationGazeAt || liveHesitationListener < 0 || liveHesitationGazeStep >= 4)
			{
				return;
			}
			bool flag = liveHesitationGazeStep % 2 == 0;
			if (elapsedSeconds > liveHesitationGazeAt + 1.0 || (flag && (!wallSlideImage || !wallSlideImage.isActiveAndEnabled || !wallSlideImage.texture)))
			{
				liveHesitationGazeAt = double.PositiveInfinity;
				return;
			}
			AudienceAgent audienceAgent2 = seating.members[liveHesitationListener];
			AudienceGazeController audienceGazeController2 = cachedGazes[liveHesitationListener];
			if ((bool)audienceAgent2 && (bool)audienceGazeController2 && audienceGazeController2.CanTakeContextGaze && !(currentReply?.Agent == audienceAgent2) && pendingSlideCount <= 0 && (!slideLaser || !slideLaser.TryGetWallFocus(out var _, out var _)) && (!flag || audienceGazeController2.CanTakeWallSlideLook(attentive: true)))
			{
				string text = (flag ? "gaze_head.attentive_slide_check" : "gaze_head.presenter_eye_contact");
				float num2 = (flag ? 1.4f : 1.25f);
				presentationFlow.SubmitLocalReaction(new UnityCommandDto
				{
					agent_id = audienceAgent2.AgentId,
					start_time = (float)elapsedSeconds,
					layer = "GazeHead",
					action_id = text,
					selected_variation_id = text,
					duration = num2,
					intensity = 1f,
					blend_mode = "override"
				}, "sustained_hesitation_live", (Func<bool>)(() => presentationFlow.TryGetLiveHesitation(out var episode2) && episode2 == episode));
				liveHesitationGazeStep++;
				liveHesitationGazeAt = elapsedSeconds + (double)num2 + 0.18;
			}
		}
	}

	private void DispatchSlideLooks(double now)
	{
		if (pendingSlideCount == 0)
		{
			return;
		}
		Vector2? vector = pendingSlideFocus;
		bool flag = pendingSlideTrigger == "listener_checks_wall_slide";
		bool flag2 = pendingSlideTrigger == "slide_transition";
		int slide = presentationFlow.CurrentSlideIndex;
		string text;
		if (flag)
		{
			text = "gaze_head.attentive_slide_check";
		}
		else
		{
			text = (flag2 ? "gaze_head.slide_transition_refresh" : "slide_transition_glance");
		}
		while (pendingSlideIndex < pendingSlideCount)
		{
			PendingSlideLook pendingSlideLook = pendingSlideLooks[pendingSlideIndex];
			if (now < pendingSlideLook.time)
			{
				return;
			}
			pendingSlideIndex++;
			AudienceAgent audienceAgent = seating.members[pendingSlideLook.listener];
			AudienceGazeController audienceGazeController = cachedGazes[pendingSlideLook.listener];
			if (!(now - pendingSlideLook.time > 0.5) && (bool)audienceAgent && (bool)audienceGazeController && (flag2 ? audienceGazeController.CanTakeSlideRefreshLook() : audienceGazeController.CanTakeWallSlideLook(flag)))
			{
				presentationFlow.SubmitLocalReaction(new UnityCommandDto
				{
					agent_id = audienceAgent.AgentId,
					start_time = (float)now,
					layer = "GazeHead",
					action_id = text,
					selected_variation_id = text,
					has_slide_focus = vector.HasValue,
					slide_focus_x = vector.GetValueOrDefault().x,
					slide_focus_y = vector.GetValueOrDefault().y,
					duration = pendingSlideLook.duration,
					intensity = 1f,
					blend_mode = "override"
				}, pendingSlideTrigger, flag2 ? ((Func<bool>)(() => CanUseContextGaze && presentationFlow.CurrentSlideIndex == slide)) : null);
				nextQuietSlideLook = now + (double)UnityEngine.Random.Range(6.5f, 9.5f);
			}
		}
		pendingSlideCount = (pendingSlideIndex = 0);
	}

	private void UpdateControllerLaser(Vector2 focus)
	{
		if (!PresentationGazeIsRunning || cachedGazes == null)
		{
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		int aimSequence = slideLaser.AimSequence;
		if (observedLaserAim != aimSequence)
		{
			observedLaserAim = aimSequence;
			laserResponders = 0;
			nextLaserResponse = Math.Max(nextLaserResponse, elapsedSeconds + 0.22);
		}
		if (laserResponders >= Mathf.Min(2, cachedGazes.Length) || elapsedSeconds < nextLaserResponse)
		{
			return;
		}
		for (int i = 0; i < cachedGazes.Length; i++)
		{
			int num = (nextLaserListener + i) % cachedGazes.Length;
			AudienceAgent audienceAgent = seating.members[num];
			AudienceGazeController audienceGazeController = cachedGazes[num];
			if ((bool)audienceAgent && (bool)audienceGazeController && audienceGazeController.CanFollowSlideLaser && presentationFlow.SubmitSlideLaserLook(new UnityCommandDto
			{
				agent_id = audienceAgent.AgentId,
				start_time = (float)elapsedSeconds,
				layer = "GazeHead",
				action_id = "slide_laser_glance",
				selected_variation_id = "slide_laser_glance",
				has_slide_focus = true,
				slide_focus_x = focus.x,
				slide_focus_y = focus.y,
				duration = 3.2f,
				intensity = 1f,
				blend_mode = "override"
			}))
			{
				nextLaserListener = (num + 1) % cachedGazes.Length;
				laserResponders++;
				nextLaserResponse = elapsedSeconds + (laserResponders == 1 ? 0.55 : 2.8);
				return;
			}
		}
		nextLaserResponse = elapsedSeconds + 0.06;
	}

	private void OnHumorDetected()
	{
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		if (elapsedSeconds < nextHumorReaction)
		{
			return;
		}
		List<(AudienceAgent, AudienceAnimationPlayer)> list = new List<(AudienceAgent, AudienceAnimationPlayer)>(seating.members.Length);
		AudienceAgent[] members = seating.members;
		foreach (AudienceAgent audienceAgent in members)
		{
			if ((bool)audienceAgent && audienceAgent.TryGetComponent<AudienceAnimationPlayer>(out var component) && component.CanReactToHumor)
			{
				list.Add((audienceAgent, component));
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		int num = UnityEngine.Random.Range(2, 5);
		HashSet<AudioClip> hashSet = new HashSet<AudioClip>();
		List<UnityCommandDto> list2 = new List<UnityCommandDto>(num);
		while (list2.Count < num && list.Count > 0)
		{
			int index = UnityEngine.Random.Range(0, list.Count);
			(AudienceAgent, AudienceAnimationPlayer) tuple = list[index];
			AudienceAgent item = tuple.Item1;
			AudienceAnimationPlayer item2 = tuple.Item2;
			list[index] = list[list.Count - 1];
			list.RemoveAt(list.Count - 1);
			if (hashSet.Add(item2.LaughClip))
			{
				string text = item2.PickLaughVariation();
				list2.Add((text != null) ? new UnityCommandDto
				{
					agent_id = item.AgentId,
					start_time = (float)elapsedSeconds,
					layer = "Body",
					action_id = "body.laugh",
					selected_variation_id = text,
					duration = 5f,
					intensity = UnityEngine.Random.Range(0.85f, 1f),
					blend_mode = "override"
				} : new UnityCommandDto
				{
					agent_id = item.AgentId,
					start_time = (float)elapsedSeconds,
					layer = "Face",
					action_id = "face.humor_smile",
					selected_variation_id = "EM_01.approving_smile",
					duration = 1.35f,
					intensity = 0.8f,
					blend_mode = "override"
				});
			}
		}
		nextHumorReaction = elapsedSeconds + 12.0;
		presentationFlow.SubmitLocalReactions(list2.ToArray(), "deliberate_humor", (Func<bool>)null);
	}

	private void UpdateContextGaze()
	{
		double unscaledTimeAsDouble = Time.unscaledTimeAsDouble;
		if (unscaledTimeAsDouble < nextGazeCheck)
		{
			return;
		}
		nextGazeCheck = unscaledTimeAsDouble + 0.1;
		bool canUseContextGaze = CanUseContextGaze;
		bool flag = (bool)presentationFlow && presentationFlow.Study != null && presentationFlow.State == PresentationFlowState.Running && !presentationFlow.StudyAudienceFinished && !presentationFlow.Clock.IsPaused;
		if ((!canUseContextGaze && !flag) || cachedGazes == null)
		{
			UpdatePromptGazeReminder(tracked: false, GazePromptTarget.None, seesAudience: false);
			if ((bool)presentationFlow)
			{
				presentationFlow.ObservePresenterGaze(PresenterGazeTarget.Unavailable);
			}
			eyeContactGate.Reset();
			screenLookGate.Reset();
			pendingSlideCount = (pendingSlideIndex = 0);
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		if (canUseContextGaze)
		{
			DispatchSlideLooks(elapsedSeconds);
		}
		if (!headDevice.isValid)
		{
			headDevice = InputDevices.GetDeviceAtXRNode(XRNode.Head);
		}
		if (!headCamera || !headDevice.TryGetFeatureValue(CommonUsages.isTracked, out var value) || !value)
		{
			UpdatePromptGazeReminder(tracked: false, GazePromptTarget.None, seesAudience: false);
			presentationFlow.ObservePresenterGaze(PresenterGazeTarget.Unavailable);
			eyeContactGate.Reset();
			screenLookGate.Reset();
			return;
		}
		Ray ray = new Ray(headCamera.position, headCamera.forward);
		int num = -1;
		bool flag2 = TryGetSlidePoint(ray, out var focus, out var distance);
		bool flag3 = TryGetScreenPoint(deskSlideSurface, ray, out var _, out var distance2) && (!flag2 || distance2 < distance);
		flag2 &= !flag3;
		float num2;
		if (flag3)
		{
			num2 = distance2;
		}
		else
		{
			num2 = (flag2 ? distance : 20f);
		}
		float num3 = num2;
		float num4 = float.NegativeInfinity;
		int num5 = -1;
		float num6 = 20f;
		int nearbyEyeContact = -1;
		float nearbyEyeAlignment = 0f;
		bool flag4 = false;
		Vector3 audienceCenter = Vector3.zero;
		int visibleAudience = 0;
		for (int i = 0; i < cachedGazes.Length; i++)
		{
			AudienceGazeController audienceGazeController = cachedGazes[i];
			if (!seating.members[i] || !audienceGazeController || !audienceGazeController.isActiveAndEnabled || !audienceGazeController.HeadForwardReference)
			{
				continue;
			}
			flag4 = true;
			Vector3 eyeContactCenter = audienceGazeController.EyeContactCenter;
			audienceCenter += eyeContactCenter;
			visibleAudience++;
			if (canUseContextGaze && !flag2 && !flag3 && num < 0 &&
				MutualGazeHeadHitDistance(ray, eyeContactCenter) < num2)
			{
				float alignment = Vector3.Dot(ray.direction, (eyeContactCenter - ray.origin).normalized);
				if (alignment > nearbyEyeAlignment)
				{
					nearbyEyeAlignment = alignment;
					nearbyEyeContact = i;
				}
			}
			if (flag && !flag2 && !flag3 && num < 0)
			{
				float num7 = AudienceHeadHitDistance(ray, eyeContactCenter, 0.14f, 0.35f, 0.7f);
				if (num7 < num6)
				{
					num5 = i;
					num6 = num7;
				}
			}
			float num8 = FaceHitDistance(ray, eyeContactCenter);
			if (!(num8 >= num2))
			{
				float num9 = Vector3.Dot(ray.direction, (eyeContactCenter - ray.origin).normalized);
				if (!(num9 <= num4))
				{
					num = i;
					num4 = num9;
					num3 = num8;
					flag2 = false;
					flag3 = false;
				}
			}
		}
		int num10 = ((num >= 0) ? num : num5);
		Transform transform;
		if (flag3)
		{
			transform = deskSlideSurface;
		}
		else if (flag2)
		{
			transform = (slideTarget ? slideTarget : slideSurface);
		}
		else
		{
			transform = ((num10 >= 0) ? seating.members[num10].transform : null);
		}
		float num11 = ((num < 0 && !flag2 && !flag3) ? num6 : num3);
		int num12 = num;
		string text = null;
		Ray ray2 = ray;
		float maxDistance = num11;
		if (num >= 0)
		{
			Vector3 vector = cachedGazes[num].EyeContactCenter - ray.origin;
			maxDistance = Mathf.Max(0f, vector.magnitude - 0.02f);
			ray2 = new Ray(ray.origin, vector.normalized);
		}
		if ((bool)transform && Physics.Raycast(ray2, out var hitInfo, maxDistance, -5, QueryTriggerInteraction.Ignore) && !hitInfo.transform.IsChildOf(transform) && (!flag3 || !transform.IsChildOf(hitInfo.transform)) && (!headTrackingRoot || !hitInfo.transform.IsChildOf(headTrackingRoot)))
		{
			text = hitInfo.transform.name;
			num = (num10 = -1);
			flag2 = (flag3 = false);
		}
		GazePromptTarget gazePromptTarget = (flag ? GetPodiumGazeTarget(ray, (flag2 || num10 >= 0) ? num11 : 20f) : GazePromptTarget.None);
		if ((gazePromptTarget == GazePromptTarget.None) & flag2)
		{
			gazePromptTarget = GazePromptTarget.WallSlide;
		}
		if (flag && gazePromptTarget == GazePromptTarget.None && num10 < 0 && visibleAudience > 0 &&
			IsRearwardHeading(ray.direction, audienceCenter / visibleAudience - ray.origin))
		{
			gazePromptTarget = GazePromptTarget.RearRoom;
		}
		if (flag)
		{
			PresenterGazeTarget target = flag2 || flag3 || (gazePromptTarget is not (GazePromptTarget.None or GazePromptTarget.RearRoom))
				? PresenterGazeTarget.Slide
				: num10 >= 0 ? PresenterGazeTarget.Audience : flag4 ? PresenterGazeTarget.Away : PresenterGazeTarget.Unavailable;
			presentationFlow.ObservePresenterGaze(target);
		}
		UpdatePromptGazeReminder(flag & flag4, gazePromptTarget, num10 >= 0 && gazePromptTarget == GazePromptTarget.None);
		if (!canUseContextGaze)
		{
			return;
		}
		if (screenLookGate.Observe((!flag2) ? (-1) : 0, elapsedSeconds >= nextSlideGlance && pendingSlideCount == 0, elapsedSeconds))
		{
			SubmitSlideFocus(focus, "presenter_looked_at_screen");
		}
		int eyeContactCandidate = num;
		if (eyeContactCandidate < 0 && text == null && !flag2 && !flag3 &&
			gazePromptTarget == GazePromptTarget.None && nearbyEyeContact >= 0 &&
			CanSeeEyeContactTarget(ray.origin, nearbyEyeContact))
		{
			eyeContactCandidate = nearbyEyeContact;
		}
		if (eyeContactCandidate < 0 || flag3 || flag2 || gazePromptTarget != GazePromptTarget.None)
		{
			PresentationAudienceBindings presentationAudienceBindings = this;
			int candidate = num12;
			string reason;
			if (text != null)
			{
				reason = "occluded";
			}
			else
			{
				reason = ((gazePromptTarget != GazePromptTarget.None) ? "prompt_or_slide" : "no_visible_face");
			}
			presentationAudienceBindings.RecordEyeContactProbe(candidate, reason, elapsedSeconds, text);
			eyeContactGate.Observe(-1, eligible: false, elapsedSeconds);
			return;
		}
		AcknowledgePresenterLook(eyeContactCandidate, elapsedSeconds);
	}

	private bool CanSeeEyeContactTarget(Vector3 origin, int candidate)
	{
		Vector3 toEyes = cachedGazes[candidate].EyeContactCenter - origin;
		return !Physics.Raycast(origin, toEyes.normalized, out var hit, Mathf.Max(0f, toEyes.magnitude - 0.02f),
				-5, QueryTriggerInteraction.Ignore) ||
			hit.transform.IsChildOf(seating.members[candidate].transform) ||
			(headTrackingRoot && hit.transform.IsChildOf(headTrackingRoot));
	}

	private void AcknowledgePresenterLook(int candidate, double elapsedSeconds)
	{
		if (!CanUseContextGaze || presentationFlow.Study == null)
		{
			return;
		}
		AudienceGazeController gaze = cachedGazes[candidate];
		bool canReciprocate = gaze && gaze.CanMeetPresenterGaze;
		if (!eyeContactGate.Observe(candidate, canReciprocate, elapsedSeconds))
		{
			RecordEyeContactProbe(candidate, canReciprocate ? "awaiting_dwell_or_held" : "listener_occupied", elapsedSeconds);
			return;
		}
		AudienceGazeController.EyeContactStyle eyeContactStyle =
			gaze.ChooseEyeContactStyle(presentationFlow.Study.Condition == "A", UnityEngine.Random.value);
		if (eyeContactStyle == AudienceGazeController.EyeContactStyle.None)
		{
			// An available, reserved listener can briefly acknowledge the look without a nod or smile.
			eyeContactStyle = AudienceGazeController.EyeContactStyle.GazeThenAway;
		}
		RecordEyeContactProbe(candidate, eyeContactStyle.ToString(), elapsedSeconds);
		presentationFlow.SubmitLocalReactions(CreateEyeContactCommands(seating.members[candidate].AgentId,
			(float)elapsedSeconds, eyeContactStyle), "presenter_looked_at_listener");
	}

	private void RecordEyeContactProbe(int candidate, string reason, double now, string occluder = null)
	{
		StudyRecorder study = presentationFlow.Study;
		if (study != null && study.IsTest && (candidate != lastEyeContactCandidate || !(reason == lastEyeContactDiagnostic) || !(now < nextEyeContactDiagnostic)))
		{
			lastEyeContactCandidate = candidate;
			lastEyeContactDiagnostic = reason;
			nextEyeContactDiagnostic = now + 2.0;
			study.Record(new StudyEvent
			{
				event_type = "eye_contact_probe",
				time_sec = now,
				agent_id = ((candidate >= 0) ? seating.members[candidate].AgentId : null),
				reason = reason,
				source = occluder
			});
		}
	}

	private static UnityCommandDto[] CreateEyeContactCommands(string agentId, float now, AudienceGazeController.EyeContactStyle style)
	{
		string group = Guid.NewGuid().ToString("N");
		string text = "gaze_head.presenter_mutual_gaze";
		string text2 = "gaze_head.presenter_mutual_gaze_then_away";
		if (1 == 0)
		{
		}
		UnityCommandDto[] result = style switch
		{
			AudienceGazeController.EyeContactStyle.Gaze => new UnityCommandDto[1] { Cue("GazeHead", text, text, 2f, 1f) }, 
			AudienceGazeController.EyeContactStyle.GazeThenAway => new UnityCommandDto[1] { Cue("GazeHead", text2, text2, 2.4f, 1f) }, 
			AudienceGazeController.EyeContactStyle.Nod => new UnityCommandDto[2]
			{
				Cue("GazeHead", text, text, 1.65f, 1f),
				Cue("Body", "body.comprehension_nod", "CT_01.comprehension_nod", 1.2f, 0.72f)
			}, 
			AudienceGazeController.EyeContactStyle.Smile => new UnityCommandDto[2]
			{
				Cue("GazeHead", text, text, 1.85f, 1f),
				Cue("Face", "face.eye_contact_smile", "EM_01.approving_smile", 1.25f, 0.32f)
			}, 
			AudienceGazeController.EyeContactStyle.EvaluativeGaze => new UnityCommandDto[2]
			{
				Cue("GazeHead", text, text, 2.8f, 1f),
				Cue("Face", "face.withheld_approval", "face.withheld_approval", 2.7f, 0.78f)
			}, 
			AudienceGazeController.EyeContactStyle.EvaluativeGazeThenAway => new UnityCommandDto[2]
			{
				Cue("GazeHead", text2, text2, 2.6f, 1f),
				Cue("Face", "face.withheld_approval", "face.withheld_approval", 2.45f, 0.7f)
			}, 
			_ => Array.Empty<UnityCommandDto>(), 
		};
		if (1 == 0)
		{
		}
		return result;
		UnityCommandDto Cue(string layer, string action, string variation, float duration, float intensity)
		{
			return new UnityCommandDto
			{
				agent_id = agentId,
				start_time = now,
				layer = layer,
				action_id = action,
				selected_variation_id = variation,
				duration = duration,
				intensity = intensity,
				blend_mode = "override",
				sync_group = group,
				backchannel_vocal = BackchannelVocalCue.Silent
			};
		}
	}

	private GazePromptTarget GetPodiumGazeTarget(Ray ray, float limit)
	{
		bool flag = TryGetScreenPoint(podiumScriptSurface, ray, out var focus, out var distance, 0.08f) && distance <= limit;
		bool flag2 = TryGetScreenPoint(deskSlideSurface, ray, out focus, out var distance2, 0.08f) && distance2 <= limit;
		GazePromptTarget gazePromptTarget = ((flag && (!flag2 || distance <= distance2)) ? GazePromptTarget.Script : (flag2 ? GazePromptTarget.DeskSlide : GazePromptTarget.None));
		if (gazePromptTarget == GazePromptTarget.None && (!podiumCollider || !podiumCollider.bounds.IntersectRay(ray, out var distance3) || distance3 > limit))
		{
			return gazePromptTarget;
		}
		float maxDistance = gazePromptTarget switch
		{
			GazePromptTarget.DeskSlide => distance2, 
			GazePromptTarget.Script => distance, 
			_ => limit, 
		};
		if (!gameObject.scene.GetPhysicsScene().Raycast(ray.origin, ray.direction, out var hitInfo, maxDistance, -5, QueryTriggerInteraction.Ignore))
		{
			return gazePromptTarget;
		}
		if (!podiumCollider || !hitInfo.transform.IsChildOf(podiumCollider.transform))
		{
			return GazePromptTarget.None;
		}
		return (gazePromptTarget == GazePromptTarget.None) ? GazePromptTarget.Counter : gazePromptTarget;
	}

	private static bool IsRearwardHeading(Vector3 heading, Vector3 towardAudience)
	{
		Vector3 horizontalHeading = Vector3.ProjectOnPlane(heading, Vector3.up);
		Vector3 horizontalAudience = Vector3.ProjectOnPlane(towardAudience, Vector3.up);
		return horizontalHeading.sqrMagnitude >= .25f && horizontalAudience.sqrMagnitude > .01f &&
			Vector3.Dot(horizontalHeading.normalized, horizontalAudience.normalized) <= -.174f;
	}

	private void UpdatePromptGazeReminder(bool tracked, GazePromptTarget target, bool seesAudience)
	{
		if (!presentationFlow || presentationFlow.Study == null)
		{
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		bool flag = target != GazePromptTarget.None;
		bool canKeepPresenterGazePrompt = presentationFlow.CanKeepPresenterGazePrompt;
		bool canShowPresenterGazePrompt = IsRearGaze(target)
			? canKeepPresenterGazePrompt
			: presentationFlow.CanShowPresenterGazePrompt;
		promptGazeReminder.SetReadingTarget(target);
		bool flag2 = target == GazePromptTarget.Script || target == GazePromptTarget.Counter;
		bool recentPause = (flag2 & canShowPresenterGazePrompt & tracked & flag) && promptGazeReminder.WaitingForPause(elapsedSeconds) && presentationFlow.HasPresenterGazePromptSpeechPause;
		string text = promptGazeReminder.Observe(elapsedSeconds, tracked, target, seesAudience, canShowPresenterGazePrompt, canKeepPresenterGazePrompt, flag2, recentPause);
		if (!canKeepPresenterGazePrompt && (bool)promptGazeVoice && promptGazeVoice.isPlaying)
		{
			promptGazeVoice.Stop();
		}
		if (promptGazeReminder.Visible)
		{
			if (!promptGazeCaption)
			{
				int layer = (deskSlideSurface ? deskSlideSurface.gameObject.layer : gameObject.layer);
				promptGazeCaption = CreatePromptGazeCaption(GetOrCreateCenteredGazeHud(layer));
			}
			if (text is "shown" or "rear_escalated")
			{
				promptCaptionTarget = target;
			}
			if (flag)
			{
				if (1 == 0)
				{
				}
				string text2 = target switch
				{
					GazePromptTarget.DeskSlide => "←", 
					GazePromptTarget.WallSlide or GazePromptTarget.RearRoom => ArrowTowardAudience(),
					_ => "↖", 
				};
				if (1 == 0)
				{
				}
				string text3 = text2;
				bool strongRear = promptGazeReminder.StrongRearPrompt;
				promptGazeLabel.text = RehearUiLocalization.Translate(strongRear
					? "고개를 돌려 앞을 봐 주세요"
					: IsRearGaze(target) ? "앞 슬라이드를 보면서\n청중도 바라봐 주세요"
					: "청중도 바라보면서 발표해 주세요");
				promptGazeArrow.text = text3;
				float t = promptGazeReminder.AccentAmount(elapsedSeconds);
				promptGazeArrow.color = strongRear ? new Color32(255, 196, 103, byte.MaxValue)
					: Color.Lerp(new Color32(232, 239, 250, byte.MaxValue), new Color32(112, 184, byte.MaxValue, byte.MaxValue), t);
				if ((bool)promptGazePanelMaterial)
				{
					Color color = strongRear ? new Color32(255, 159, 61, byte.MaxValue)
						: Color.Lerp(new Color32(92, 96, 105, byte.MaxValue), new Color32(41, 148, byte.MaxValue, byte.MaxValue), t);
					promptGazePanelMaterial.SetFloat("_BorderWidth", strongRear ? 6f : 3f);
					promptGazePanelMaterial.SetColor("_BorderColor", (QualitySettings.activeColorSpace == ColorSpace.Linear) ? color.linear : color);
				}
			}
		}
		if (promptGazeReminder.VoiceDue(elapsedSeconds) && currentReply == null && !AudioListener.pause && presentationFlow.HasPresenterGazePromptQuietWindow)
		{
			PlayGazePromptVoice(elapsedSeconds, target);
		}
		if (text != null)
		{
			if ((bool)promptGazeCaption)
			{
				promptGazeCaption.SetActive(promptGazeReminder.Visible);
			}
			presentationFlow.Study.Record(new StudyEvent
			{
				event_type = text == "rear_escalated" ? "presenter_gaze_prompt_escalated"
					: promptGazeReminder.Visible ? "presenter_gaze_prompt_shown" : "presenter_gaze_prompt_dismissed",
				time_sec = elapsedSeconds,
				slide_index = presentationFlow.CurrentSlideIndex,
				source = GazePromptSource(promptCaptionTarget),
				reason = text,
				presentation_success = (promptGazeReminder.Visible || text == "audience_seen")
			});
		}
	}

	private static string GazePromptSource(GazePromptTarget target)
	{
		if (1 == 0)
		{
		}
		string result = target switch
		{
			GazePromptTarget.DeskSlide => "desk_slide", 
			GazePromptTarget.Script => "podium_script", 
			GazePromptTarget.Counter => "podium_counter", 
			GazePromptTarget.RearRoom => "rear_room",
			_ => "wall_slide", 
		};
		if (1 == 0)
		{
		}
		return result;
	}

	private void PlayGazePromptVoice(double now, GazePromptTarget target)
	{
		string speechLanguage = presentationFlow.Study.SpeechLanguage;
		if (1 == 0)
		{
		}
		string text;
		if (speechLanguage == "en-US")
		{
			text = "en-US";
		}
		else
		{
			text = ((!(speechLanguage == "zh-CN")) ? "ko-KR" : "zh-CN");
		}
		if (1 == 0)
		{
		}
		string text2 = text;
		if (promptGazeVoiceLanguage != text2)
		{
			promptGazeVoiceLanguage = text2;
			promptGazeVoiceClip = Resources.Load<AudioClip>("Study/Audio/" + text2 + "/GazePrompt");
		}
		promptGazeReminder.MarkVoicePlayed(now);
		if ((bool)promptGazeVoiceClip)
		{
			if (!promptGazeVoice)
			{
				GameObject gameObject = new GameObject("Presenter gaze instruction");
				gameObject.transform.SetParent(transform, worldPositionStays: false);
				promptGazeVoice = gameObject.AddComponent<AudioSource>();
				promptGazeVoice.playOnAwake = false;
				promptGazeVoice.spatialBlend = 0f;
				promptGazeVoice.dopplerLevel = 0f;
			}
			promptGazeVoice.PlayOneShot(promptGazeVoiceClip, 0.42f);
			presentationFlow.Study.Record(new StudyEvent
			{
				event_type = "presenter_gaze_prompt_voice_started",
				time_sec = now,
				slide_index = presentationFlow.CurrentSlideIndex,
				source = GazePromptSource(target),
				speech_language = text2,
				reason = "continued_screen_gaze",
				presentation_success = true
			});
		}
	}

	private string ArrowTowardAudience()
	{
		if (!headCamera || cachedGazes == null)
		{
			return "↩";
		}
		Vector3 zero = Vector3.zero;
		int num = 0;
		AudienceGazeController[] array = cachedGazes;
		foreach (AudienceGazeController audienceGazeController in array)
		{
			if ((bool)audienceGazeController && (bool)audienceGazeController.HeadForwardReference)
			{
				zero += audienceGazeController.HeadForwardReference.position;
				num++;
			}
		}
		if (num == 0)
		{
			return "↩";
		}
		Vector3 to = Vector3.ProjectOnPlane(zero / num - headCamera.position, Vector3.up);
		Vector3 vector = Vector3.ProjectOnPlane(headCamera.forward, Vector3.up);
		float num2 = Vector3.SignedAngle(vector, to, Vector3.up);
		if (Mathf.Abs(num2) < 15f)
		{
			return "↑";
		}
		if (Mathf.Abs(num2) >= 110f)
		{
			return (num2 > 0f) ? "↪" : "↩";
		}
		return (num2 > 0f) ? "→" : "←";
	}

	private RectTransform GetOrCreateCenteredGazeHud(int layer)
	{
		if ((bool)centeredGazeHud)
		{
			return centeredGazeHud;
		}
		GameObject gameObject = new GameObject("Presenter gaze HUD", typeof(RectTransform), typeof(Canvas));
		gameObject.layer = layer;
		centeredGazeHud = (RectTransform)gameObject.transform;
		centeredGazeHud.SetParent(headCamera, worldPositionStays: false);
		centeredGazeHud.localPosition = new Vector3(0f, -0.035f, 0.55f);
		centeredGazeHud.localScale = Vector3.one * 0.00036f;
		centeredGazeHud.sizeDelta = new Vector2(760f, 104f);
		Canvas component = gameObject.GetComponent<Canvas>();
		component.renderMode = RenderMode.WorldSpace;
		Transform transform = headCamera.Find("Presentation UI Overlay Camera");
		component.worldCamera = (((bool)transform && transform.TryGetComponent<Camera>(out var component2)) ? component2 : headCamera.GetComponent<Camera>());
		component.sortingOrder = 100;
		return centeredGazeHud;
	}

	private GameObject CreatePromptGazeCaption(RectTransform parent)
	{
		GameObject gameObject = new GameObject("Audience look reminder", typeof(RectTransform), typeof(Image));
		gameObject.layer = parent.gameObject.layer;
		RectTransform rectTransform = (RectTransform)gameObject.transform;
		rectTransform.SetParent(parent, worldPositionStays: false);
		rectTransform.anchorMin = Vector2.zero;
		rectTransform.anchorMax = Vector2.one;
		Vector2 offsetMin = (rectTransform.offsetMax = Vector2.zero);
		rectTransform.offsetMin = offsetMin;
		float height = parent.rect.height;
		Image component = gameObject.GetComponent<Image>();
		component.color = new Color32(53, 56, 65, 250);
		component.raycastTarget = false;
		Material material = (((bool)promptGazeStyle && (bool)promptGazeStyle.background) ? promptGazeStyle.background.material : null);
		if ((bool)material && material.HasProperty("_PanelSize") && material.HasProperty("_BorderColor"))
		{
			promptGazePanelMaterial = new Material(material);
			promptGazePanelMaterial.SetVector("_PanelSize", new Vector4(parent.rect.width, height, 0f, 0f));
			promptGazePanelMaterial.SetFloat("_Radius", height * 0.5f);
			promptGazePanelMaterial.SetFloat("_BorderWidth", 3f);
			component.material = promptGazePanelMaterial;
		}
		TMP_Text style = (promptGazeStyle ? promptGazeStyle.label : null);
		promptGazeLabel = CreatePromptGazeLabel(rectTransform, style, "Reminder text", new Vector2(0.14f, 0.08f), new Vector2(0.95f, 0.92f), height);
		promptGazeArrow = CreatePromptGazeLabel(rectTransform, style, "Reminder arrow", new Vector2(0.035f, 0.08f), new Vector2(0.125f, 0.92f), height);
		gameObject.SetActive(value: false);
		return gameObject;
	}

	private TMP_Text CreatePromptGazeLabel(RectTransform plate, TMP_Text style, string name, Vector2 anchorMin, Vector2 anchorMax, float bannerHeight)
	{
		GameObject gameObject = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI));
		gameObject.layer = plate.gameObject.layer;
		TextMeshProUGUI component = gameObject.GetComponent<TextMeshProUGUI>();
		RectTransform rectTransform = component.rectTransform;
		rectTransform.SetParent(plate, worldPositionStays: false);
		rectTransform.anchorMin = anchorMin;
		rectTransform.anchorMax = anchorMax;
		Vector2 offsetMin = (rectTransform.offsetMax = Vector2.zero);
		rectTransform.offsetMin = offsetMin;
		component.font = (promptGazeFont ? promptGazeFont : TMP_Settings.defaultFontAsset);
		if ((bool)style && style.font == component.font)
		{
			component.fontSharedMaterial = style.fontSharedMaterial;
			component.fontStyle = style.fontStyle;
			component.fontWeight = style.fontWeight;
			component.characterSpacing = style.characterSpacing;
		}
		component.color = Color.white;
		component.fontSize = bannerHeight * 0.46f;
		component.enableAutoSizing = true;
		component.fontSizeMin = bannerHeight * 0.34f;
		component.fontSizeMax = bannerHeight * 0.46f;
		component.textWrappingMode = TextWrappingModes.NoWrap;
		component.alignment = TextAlignmentOptions.Center;
		component.raycastTarget = false;
		return component;
	}

	private static float FaceHitDistance(Ray ray, Vector3 center)
	{
		return AudienceHeadHitDistance(ray, center, 0.12f, 0.26f, 0.49f);
	}

	private static float MutualGazeHeadHitDistance(Ray ray, Vector3 center)
	{
		return AudienceHeadHitDistance(ray, center, 0.18f, 0.35f, 0.86f);
	}

	private static float AudienceHeadHitDistance(Ray ray, Vector3 center, float scale, float minRadius, float maxRadius)
	{
		Vector3 lhs = center - ray.origin;
		float num = Vector3.Dot(lhs, ray.direction);
		float num2 = Mathf.Clamp(num * scale, minRadius, maxRadius);
		float num3 = num2 * num2;
		float num4 = Mathf.Max(0f, lhs.sqrMagnitude - num * num);
		if (num <= 0f || num4 > num3)
		{
			return float.PositiveInfinity;
		}
		return Mathf.Max(0f, num - Mathf.Sqrt(num3 - num4));
	}

	private bool TryGetSlidePoint(Ray ray, out Vector2 focus, out float distance)
	{
		return TryGetScreenPoint(slideSurface, ray, out focus, out distance);
	}

	private static bool TryGetScreenPoint(RectTransform surface, Ray ray, out Vector2 focus, out float distance, float padding = 0f)
	{
		focus = default;
		distance = 0f;
		if (!surface || !surface.gameObject.activeInHierarchy)
		{
			return false;
		}
		if (!new Plane(surface.forward, surface.position).Raycast(ray, out distance) || distance > 20f)
		{
			return false;
		}
		Vector2 point = surface.InverseTransformPoint(ray.GetPoint(distance));
		Rect rect = surface.rect;
		if (!new Rect(rect.position - rect.size * padding, rect.size * (1f + 2f * padding)).Contains(point))
		{
			return false;
		}
		focus = Rect.PointToNormalized(rect, point);
		return true;
	}

	private void Update()
	{
		SampleStudyFrameTiming();
		UpdateLiveReply();
		UpdateSeatedRustle();
		if ((bool)presentationFlow)
		{
			foreach (AudienceAnimationPlayer presentationPlayer in presentationPlayers)
			{
				if ((bool)presentationPlayer && presentationPlayer.IsQuietConversation && presentationFlow.QuietTurnEnded)
				{
					presentationPlayer.EndQuietConversation();
					break;
				}
			}
		}
		UpdateOpeningAudience();
		UpdateSlidePhoto();
		UpdateLiveHesitation();
		UpdateContextGaze();
		UpdateQuietSlideLook();
		if (!randomReactionFlow || randomReactionFlow.StudyAudienceFinished || randomReactionFlow.State != PresentationFlowState.Running || randomReactionFlow.Clock.IsPaused)
		{
			UpdateStudyListeningMotion();
			return;
		}
		double elapsedSeconds = randomReactionFlow.Clock.ElapsedSeconds;
		if (replay != null)
		{
			while (replayIndex < replay.Length && elapsedSeconds >= (double)replay[replayIndex].time_sec)
			{
				StudyTraceOpportunity studyTraceOpportunity = replay[replayIndex];
				randomReactionFlow.SubmitStudyControlReaction(new AudienceReactionResponse
				{
					request_id = "replay-" + ++replayIndex,
					accepted_client_time_s = studyTraceOpportunity.time_sec,
					audiences = studyTraceOpportunity.audiences,
					commands = ResolveReplayCommands(studyTraceOpportunity.commands)
				});
			}
			UpdateStudyListeningMotion();
			return;
		}
		for (int i = 0; i < randomPlayers.Length; i++)
		{
			if (elapsedSeconds < nextReactionTimes[i])
			{
				continue;
			}
			AudienceAnimationPlayer audienceAnimationPlayer = randomPlayers[i];
			if ((bool)audienceAnimationPlayer && audienceAnimationPlayer.TrySelectRandomReaction(out var action, out var duration))
			{
				if (randomReactionFlow.Study == null)
				{
					audienceAnimationPlayer.PlayServerVariation(action, duration, 1f);
				}
				else
				{
					SubmitPilotOpportunity(i, elapsedSeconds, action, duration);
				}
			}
			else if (randomReactionFlow.Study != null)
			{
				SubmitPilotOpportunity(i, elapsedSeconds, null, 0f);
			}
			nextReactionTimes[i] = elapsedSeconds + (double)UnityEngine.Random.Range(3f, 5f);
		}
		UpdateStudyListeningMotion();
	}

	private void SampleStudyFrameTiming()
	{
		if (!PresentationGazeIsRunning || presentationFlow.Study == null)
		{
			frameTimingCount = (frameTimingSlowCount = 0);
			frameTimingSeconds = (frameTimingWorst = 0f);
			return;
		}
		float unscaledDeltaTime = Time.unscaledDeltaTime;
		frameTimingCount++;
		if (unscaledDeltaTime > 1f / 30f)
		{
			frameTimingSlowCount++;
		}
		frameTimingSeconds += unscaledDeltaTime;
		frameTimingWorst = Mathf.Max(frameTimingWorst, unscaledDeltaTime);
		if (frameTimingSeconds < 5f)
		{
			return;
		}
		StudyFrameTiming studyFrameTiming = new StudyFrameTiming
		{
			frames = frameTimingCount,
			frames_over_33ms = frameTimingSlowCount,
			mean_ms = 1000f * frameTimingSeconds / (float)frameTimingCount,
			max_ms = 1000f * frameTimingWorst,
			xr_refresh_hz = -1f,
			xr_app_gpu_last_frame_ms = -1f
		};
		SubsystemManager.GetSubsystems(frameTimingDisplays);
		foreach (XRDisplaySubsystem frameTimingDisplay in frameTimingDisplays)
		{
			if (!frameTimingDisplay.running)
			{
				continue;
			}
			if (frameTimingDisplay.TryGetDisplayRefreshRate(out var displayRefreshRate))
			{
				studyFrameTiming.xr_refresh_hz = displayRefreshRate;
			}
			if (frameTimingDisplay.TryGetAppGPUTimeLastFrame(out var gpuTimeLastFrame))
			{
				studyFrameTiming.xr_app_gpu_last_frame_ms = 1000f * gpuTimeLastFrame;
			}
			break;
		}
		presentationFlow.Study.Record(new StudyEvent
		{
			event_type = "frame_timing",
			time_sec = presentationFlow.Clock.ElapsedSeconds,
			frame_timing = studyFrameTiming
		});
		frameTimingCount = (frameTimingSlowCount = 0);
		frameTimingSeconds = (frameTimingWorst = 0f);
	}

	private void UpdateStudyListeningMotion()
	{
		if (!presentationFlow || !presentationFlow.StudyListeningMotionDue)
		{
			return;
		}
		double num = presentationFlow.Clock.ElapsedSeconds + 1.0;
		int num2 = replayIndex;
		while (replay != null && num2 < replay.Length && (double)replay[num2].time_sec < num)
		{
			UnityCommandDto[] commands = replay[num2].commands;
			if (commands != null && commands.Any((UnityCommandDto command) =>
			{
				string text = command?.layer;
				return text == "Body" || text == "Face";
			}))
			{
				return;
			}
			num2++;
		}
		presentationFlow.TryFillStudyListeningGap((Func<string, bool>)PlayStudyListeningMotion);
	}

	private bool PlayStudyListeningMotion(string requestId)
	{
		for (int i = 0; i < presentationPlayers.Count; i++)
		{
			int num = (nextListeningMotionSeat + i) % presentationPlayers.Count;
			AudienceAnimationPlayer audienceAnimationPlayer = presentationPlayers[num];
			if ((bool)audienceAnimationPlayer && audienceAnimationPlayer.TryPlayStudyListeningMotion(requestId))
			{
				nextListeningMotionSeat = (num + 1) % presentationPlayers.Count;
				return true;
			}
		}
		return false;
	}

	private void UpdateSeatedRustle()
	{
		if ((bool)presentationFlow && presentationFlow.State == PresentationFlowState.Running && !presentationFlow.StudyAudienceFinished && !presentationFlow.Clock.IsPaused && !AudioListener.pause)
		{
			LiveReply liveReply = currentReply;
			if ((liveReply == null || !liveReply.ReservedTurn) && !(clarificationAnswer?.Acknowledgment))
			{
				double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
				if (elapsedSeconds < nextSeatedRustle || presentationPlayers.Count == 0)
				{
					return;
				}
				nextSeatedRustle = elapsedSeconds + 10.0 + seatedRustleRandom.NextDouble() * 7.0;
				bool flag = seatedRustleRandom.Next(2) == 0;
				AudioClip audioClip = (flag ? seatShiftCloth : seatResettleCloth);
				if (!audioClip)
				{
					return;
				}
				float num = (flag ? 0.009f : 0.016f);
				float num2 = 0.94f + (float)seatedRustleRandom.NextDouble() * 0.12f;
				int start = seatedRustleRandom.Next(presentationPlayers.Count);
				int num3 = FindSeatedRustleListener(start);
				if (num3 >= 0)
				{
					AudienceAnimationPlayer audienceAnimationPlayer = presentationPlayers[num3];
					AudienceAgent component = audienceAnimationPlayer.GetComponent<AudienceAgent>();
					AudienceSeat audienceSeat = audienceAnimationPlayer.GetComponent<AudienceSeatAssignment>()?.Seat;
					if (!seatedRustleSource)
					{
						seatedRustleSource = CreateSeatedRustleSource();
					}
					seatedRustleSource.transform.position = audienceAnimationPlayer.transform.position + audienceAnimationPlayer.transform.up * 0.65f;
					seatedRustleSource.pitch = num2;
					seatedRustleSource.volume = num;
					seatedRustleSource.clip = audioClip;
					seatedRustleSource.Play();
					lastRustleSeat = num3;
					presentationFlow.Study?.Record(new StudyEvent
					{
						event_type = "ambient_audio_onset",
						action_code = "seated_cloth_rustle",
						time_sec = elapsedSeconds,
						agent_id = (component ? component.AgentId : null),
						seat_id = (audienceSeat ? audienceSeat.SeatId : null),
						source = audioClip.name,
						intensity = num,
						requested_duration_sec = audioClip.length / num2,
						presentation_success = true
					});
				}
				return;
			}
		}
		if ((bool)seatedRustleSource && seatedRustleSource.isPlaying)
		{
			seatedRustleSource.Stop();
		}
	}

	private int FindSeatedRustleListener(int start)
	{
		for (int i = 0; i < presentationPlayers.Count; i++)
		{
			int num = (start + i) % presentationPlayers.Count;
			AudienceAnimationPlayer audienceAnimationPlayer = presentationPlayers[num];
			if (num != lastRustleSeat && (bool)audienceAnimationPlayer && audienceAnimationPlayer.CanPlaySeatedRustle)
			{
				return num;
			}
		}
		return -1;
	}

	private AudioSource CreateSeatedRustleSource()
	{
		GameObject gameObject = new GameObject("Seated audience cloth");
		gameObject.transform.SetParent(transform, worldPositionStays: false);
		AudioSource audioSource = gameObject.AddComponent<AudioSource>();
		audioSource.playOnAwake = false;
		audioSource.spatialBlend = 1f;
		audioSource.dopplerLevel = 0f;
		audioSource.rolloffMode = AudioRolloffMode.Linear;
		audioSource.minDistance = 0.9f;
		audioSource.maxDistance = 7f;
		audioSource.priority = 200;
		return audioSource;
	}

	private UnityCommandDto[] ResolveReplayCommands(UnityCommandDto[] commands)
	{
		if (commands == null)
		{
			return null;
		}
		commands = commands.Where((UnityCommandDto command) =>
		{
			int result;
			if (command != null && command.selected_behavior_id != "ACT_02" && command.action_id != "slide_laser_glance")
			{
				string selected_variation_id = command.selected_variation_id;
				result = ((!(selected_variation_id == "ACT_02.photoslide") && !(selected_variation_id == "ACT_02.photo_slide")) ? 1 : 0);
			}
			else
			{
				result = 0;
			}
			return (byte)result != 0;
		}).ToArray();
		if (!commands.Any((UnityCommandDto command) =>
		{
			string selected_variation_id = command.selected_variation_id;
			return selected_variation_id == "ACT_01.laptop_typing" || selected_variation_id == "ACT_09.note_taking";
		}))
		{
			return commands;
		}
		AudienceAgent[] listeners = seating.members.OrderBy((AudienceAgent agent) => agent.AgentId, StringComparer.Ordinal).ToArray();
		return (from command in commands.Select((UnityCommandDto command) =>
			{
				string selected_variation_id = command.selected_variation_id;
				if (!(selected_variation_id == "ACT_01.laptop_typing") && !(selected_variation_id == "ACT_09.note_taking"))
				{
					return command;
				}
				AudienceAgent[] array = listeners.Where((AudienceAgent agent) =>
				{
					AudienceSeatAssignment component = agent.GetComponent<AudienceSeatAssignment>();
					return (bool)component && (bool)component.Seat && (bool)component.Seat.laptopAnchor && component.Allows(command.selected_variation_id);
				}).ToArray();
				if (array.Any((AudienceAgent agent) => agent.AgentId == command.agent_id))
				{
					return command;
				}
				if (command.selected_variation_id == "ACT_09.note_taking")
				{
					AudienceAgent audienceAgent = listeners.FirstOrDefault((AudienceAgent agent) => agent.AgentId == command.agent_id);
					AudienceSeat audienceSeat = ((!audienceAgent) ? null : audienceAgent.GetComponent<AudienceSeatAssignment>()?.Seat);
					if ((bool)audienceSeat && audienceSeat.row != "front")
					{
						array = array.Where((AudienceAgent agent) => agent.GetComponent<AudienceSeatAssignment>().Seat.row != "front").ToArray();
					}
				}
				if (array.Length == 0)
				{
					return (UnityCommandDto)null;
				}
				UnityCommandDto unityCommandDto = JsonUtility.FromJson<UnityCommandDto>(JsonUtility.ToJson(command));
				unityCommandDto.agent_id = array.FirstOrDefault((AudienceAgent agent) => string.CompareOrdinal(agent.AgentId, command.agent_id) >= 0)?.AgentId ?? array[0].AgentId;
				return unityCommandDto;
			})
			where command != null
			select command).ToArray();
	}

	private void SubmitPilotOpportunity(int member, double elapsed, string action, float duration)
	{
		randomReactionFlow.SubmitStudyControlReaction(new AudienceReactionResponse
		{
			request_id = Guid.NewGuid().ToString("N"),
			accepted_client_time_s = elapsed,
			commands = ((action == null) ? Array.Empty<UnityCommandDto>() : new UnityCommandDto[1]
			{
				new UnityCommandDto
				{
					agent_id = seating.members[member].AgentId,
					start_time = (float)elapsed,
					layer = "Body",
					action_id = action,
					selected_variation_id = action,
					selected_behavior_id = action.Split('.')[0],
					duration = Mathf.Clamp(duration, 0.2f, 60f),
					intensity = 1f,
					blend_mode = "override"
				}
			})
		});
	}

	private void Awake()
	{
		AudienceAgent[] members = seating.members;
		foreach (AudienceAgent audienceAgent in members)
		{
			AudienceAnimationPlayer component = audienceAgent.GetComponent<AudienceAnimationPlayer>();
			RandomAudienceAnimator component2 = audienceAgent.GetComponent<RandomAudienceAnimator>();
			if ((bool)component2)
			{
				component2.enabled = false;
			}
			if ((bool)component)
			{
				component.enabled = true;
			}
			LegacyAudienceEvcPlayer legacyAudienceEvcPlayer = audienceAgent.GetComponent<LegacyAudienceEvcPlayer>();
			if (!legacyAudienceEvcPlayer)
			{
				legacyAudienceEvcPlayer = audienceAgent.gameObject.AddComponent<LegacyAudienceEvcPlayer>();
			}
			legacyAudienceEvcPlayer.Configure(component);
			audienceAgent.Configure(audienceAgent.AgentId, audienceAgent.ActionRegistry);
			AudienceGazeController audienceGazeController = audienceAgent.GetComponent<AudienceGazeController>();
			if (!audienceGazeController)
			{
				audienceGazeController = AudienceGazeController.AttachUnconfiguredActor(audienceAgent.gameObject, presenterTarget, slideTarget);
			}
			if ((bool)audienceGazeController)
			{
				audienceGazeController.ConfigureTargets(presenterTarget, slideTarget);
				audienceGazeController.enabled = true;
			}
		}
	}

	private void OnDisable()
	{
		if ((bool)seatedRustleSource)
		{
			seatedRustleSource.Stop();
		}
		EndLiveReply("disabled");
		EndClarificationAnswer();
	}

	private void OnAudienceQuestionDetected(string requestId, string cue, double speechEnd, int captureEnd, bool usedWavFallback, AudienceUpdateDto[] _)
	{
		if (!isActiveAndEnabled || !presentationFlow || !presentationFlow.CanReplyToAudienceQuestion)
		{
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		LiveReply liveReply = new LiveReply
		{
			RequestId = requestId,
			Cue = cue,
			SpeechEnd = speechEnd,
			Received = elapsedSeconds,
			UsedWavFallback = usedWavFallback,
			SlideIndex = ((latestSpeech.RequestId == requestId) ? latestSpeech.SlideIndex : presentationFlow.CurrentSlideIndex)
		};
		if ((liveReply.IsClarification && ((!liveReply.IsInvitedQuestion && elapsedSeconds < nextClarificationTime) || clarificationAnswer != null)) || (clarificationAnswer != null && (bool)clarificationAnswer.Acknowledgment))
		{
			return;
		}
		if (!liveReply.IsClarification || liveReply.IsInvitedQuestion)
		{
			LiveReply liveReply2 = currentReply;
			if (liveReply2 != null && liveReply2.IsClarification && !liveReply2.IsInvitedQuestion && !liveReply2.ReservedTurn)
			{
				EndLiveReply("presenter_invited_reply");
			}
		}
		string text;
		if (speechEnd <= lastReplyEndedAt)
		{
			text = "speech_before_reply_end";
		}
		else if (elapsedSeconds - speechEnd >= liveReply.Deadline)
		{
			text = "late_detection";
		}
		else
		{
			text = ((currentReply != null || elapsedSeconds < nextReplyTime) ? "recent_reply" : null);
		}
		if (text != null)
		{
			RecordLiveReply(liveReply, "live_reply_skipped", text);
			return;
		}
		currentReply = liveReply;
		if (!liveReply.IsClarification || liveReply.IsInvitedQuestion)
		{
			StartLiveReplyRequest(liveReply, elapsedSeconds);
		}
	}

	private void StartLiveReplyRequest(LiveReply reply, double now)
	{
		bool spontaneousClarification = reply.IsClarification && !reply.IsInvitedQuestion;
		string appraiser = spontaneousClarification ? presentationFlow.Study?.AppraisingListenerForSpeech(reply.RequestId) : null;
		if (spontaneousClarification && appraiser == null && now - reply.Received < 0.3)
		{
			return;
		}
		AudienceAgent[] array = (seating ? seating.members : null);
		int index = ((appraiser == null || array == null) ? (-1) : Array.FindIndex(array, (AudienceAgent member) => (bool)member && member.AgentId == appraiser));
		(int index, string actor, AudienceAnimationPlayer animation) tuple = ReplyActorAt(array, index, allowNotes: true);
		int num = tuple.index;
		string actor = tuple.actor;
		AudienceAnimationPlayer audienceAnimationPlayer = tuple.animation;
		reply.FromAppraiser = num >= 0;
		if (!reply.FromAppraiser)
		{
			(num, actor, audienceAnimationPlayer) = FindLiveReplySpeaker();
		}
		if (num < 0)
		{
			EndLiveReply("no_available_listener");
			return;
		}
		reply.Agent = array[num];
		reply.Animation = audienceAnimationPlayer;
		reply.ListenerIndex = num;
		try
		{
			reply.Speaker = reply.Agent.GetComponent<AudienceQuestionSpeaker>();
			if (!reply.Speaker)
			{
				reply.Speaker = reply.Agent.gameObject.AddComponent<AudienceQuestionSpeaker>();
			}
			reply.Download = new ReplyPcm(reply.IsClarification ? 8 : 5);
			double num2 = (reply.IsClarification ? 0.4 : 0.07);
			int value = (int)Math.Ceiling(Math.Max(0.0, reply.Deadline - (now - reply.SpeechEnd) - num2 - 0.06) * 1000.0);
			reply.Request = presentationFlow.CreateLiveReplyRequest(reply.RequestId, actor, reply.Download, reply.IsClarification, value);
			if (reply.Request == null)
			{
				reply.Download.Dispose();
				EndLiveReply("not_running");
				return;
			}
			reply.Request.SendWebRequest();
			RecordLiveReply(reply, "live_reply_requested", reply.FromAppraiser ? "same_appraising_listener" : null);
			reply.ConfirmedThrough = reply.RequestId;
			reply.Speaker.PrepareLiveReply();
			if (!reply.IsClarification && reply.Agent.TryGetComponent<AudienceGazeController>(out var component) && component.BeginLiveReplyGaze())
			{
				reply.WaitingGaze = component;
				RecordLiveReply(reply, "live_reply_gaze_requested", null);
			}
		}
		catch (Exception)
		{
			if (reply.Request == null)
			{
				reply.Download?.Dispose();
			}
			EndLiveReply("request_failed");
		}
	}

	private string GetLiveReplyVoiceHint()
	{
		return (presentationFlow.CanReplyToAudienceQuestion && currentReply == null && presentationFlow.Clock.ElapsedSeconds >= nextReplyTime) ? FindLiveReplySpeaker().actor : null;
	}

	private (int index, string actor, AudienceAnimationPlayer animation) FindLiveReplySpeaker()
	{
		AudienceAgent[] array = (seating ? seating.members : null);
		if (nextReplyListener < 0 && array != null && array.Length > 0)
		{
			nextReplyListener = UnityEngine.Random.Range(0, array.Length);
		}
		return SelectLiveReplySpeaker(array, nextReplyListener);
	}

	private static (int index, string actor, AudienceAnimationPlayer animation) SelectLiveReplySpeaker(AudienceAgent[] members, int firstIndex)
	{
		if (members == null)
		{
			return (index: -1, actor: null, animation: null);
		}
		for (int i = 0; i < members.Length; i++)
		{
			int index = (firstIndex + i) % members.Length;
			(int, string, AudienceAnimationPlayer) result = ReplyActorAt(members, index, allowNotes: false);
			if (result.Item1 >= 0)
			{
				return result;
			}
		}
		return (index: -1, actor: null, animation: null);
	}

	private static (int index, string actor, AudienceAnimationPlayer animation) ReplyActorAt(AudienceAgent[] members, int index, bool allowNotes)
	{
		if (members == null || index < 0 || index >= members.Length)
		{
			return (index: -1, actor: null, animation: null);
		}
		AudienceAgent audienceAgent = members[index];
		if (!audienceAgent || !audienceAgent.gameObject.activeInHierarchy || !audienceAgent.TryGetComponent<AudienceAnimationPlayer>(out var component) || !CanSpeak(component, allowNotes))
		{
			return (index: -1, actor: null, animation: null);
		}
		string text = audienceAgent.name;
		if (text.Length >= 9 && text.StartsWith("Aud_", StringComparison.Ordinal))
		{
			char c = text[4];
			if ((c == 'M' || c == 'W') && text[5] == '_' && text[6] == '0')
			{
				c = text[7];
				if (c >= '1' && c <= '5' && text[8] == '_')
				{
					return (index: index, actor: string.Concat(text[4], text[6], text[7]), animation: component);
				}
			}
		}
		return (index: -1, actor: null, animation: null);
	}

	private static bool CanSpeak(AudienceAnimationPlayer animation, bool allowNotes = false)
	{
		return (bool)animation && animation.isActiveAndEnabled && !animation.IsQuestionTurn && !animation.IsYawning && (allowNotes || (!animation.TypingLookTarget && !animation.IsTakingNotes)) && !animation.DeviceLookTarget && !animation.HasSlidePhoto && animation.ConversationWeight <= 0.1f;
	}

	private void UpdateLiveReply()
	{
		UpdateClarificationAnswer();
		LiveReply liveReply = currentReply;
		if (liveReply == null)
		{
			return;
		}
		if (!presentationFlow || !presentationFlow.CanReplyToAudienceQuestion || AudioListener.pause)
		{
			EndLiveReply(AudioListener.pause ? "audio_listener_paused" : "presentation_inactive");
			return;
		}
		double elapsedSeconds = presentationFlow.Clock.ElapsedSeconds;
		if (!liveReply.StartedPlayback)
		{
			string text;
			if (elapsedSeconds - liveReply.SpeechEnd >= liveReply.Deadline)
			{
				text = "audio_deadline";
			}
			else if (liveReply.SlideIndex != presentationFlow.CurrentSlideIndex)
			{
				text = "reply_slide_changed";
			}
			else
			{
				text = (ClarificationContextChanged(liveReply) ? "presenter_resumed_before_reply" : null);
			}
			if (text != null)
			{
				EndLiveReply(text);
				return;
			}
		}
		if (liveReply.Request == null)
		{
			StartLiveReplyRequest(liveReply, elapsedSeconds);
			return;
		}
		if (!liveReply.Animation || !liveReply.Animation.isActiveAndEnabled)
		{
			EndLiveReply("listener_unavailable");
			return;
		}
		UnityWebRequest request = liveReply.Request;
		if (request.isDone && (request.result != UnityWebRequest.Result.Success || request.responseCode != 200))
		{
			string responseHeader = request.GetResponseHeader("X-Rehear-Reply-Mode");
			PresentationAudienceBindings presentationAudienceBindings = this;
			string reason;
			if (responseHeader == "deadline_missed")
			{
				reason = "audio_deadline";
			}
			else
			{
				reason = ((request.responseCode == 204) ? "no_question_audio" : "request_failed");
			}
			presentationAudienceBindings.EndLiveReply(reason);
			return;
		}
		if (liveReply.StartedPlayback)
		{
			if ((bool)liveReply.Speaker && liveReply.Speaker.IsSpeaking)
			{
				if (!liveReply.AudioOnset && liveReply.Speaker.Voice.timeSamples > 0)
				{
					liveReply.AudioOnset = true;
					RecordLiveReply(liveReply, "live_reply_audio_onset", null);
				}
			}
			else
			{
				PresentationAudienceBindings presentationAudienceBindings2 = this;
				string reason2;
				if (liveReply.AudioOnset)
				{
					if (!liveReply.Speaker || liveReply.Speaker.OutputPeak < 0.0001f)
					{
						reason2 = "audio_source_silent";
					}
					else if (AudioListener.volume <= 0.001f)
					{
						reason2 = "audio_listener_muted";
					}
					else
					{
						reason2 = ((liveReply.Speaker.ListenerPeak < 0.0001f) ? "audio_listener_mix_silent" : "finished");
					}
				}
				else
				{
					reason2 = "audio_not_started";
				}
				presentationAudienceBindings2.EndLiveReply(reason2);
			}
			return;
		}
		if (!liveReply.Clip)
		{
			if (!request.isDone)
			{
				return;
			}
			string responseHeader2 = request.GetResponseHeader("X-Rehear-Reply-Mode");
			if (responseHeader2 == "deadline_fallback")
			{
				EndLiveReply("audio_deadline");
				return;
			}
			(AudioClip clip, string failure) tuple = liveReply.Download.CreateClip();
			AudioClip item = tuple.clip;
			string item2 = tuple.failure;
			liveReply.Clip = item;
			if (!item)
			{
				EndLiveReply(item2);
				return;
			}
			RecordLiveReply(liveReply, "live_reply_audio_ready", responseHeader2);
		}
		if (!liveReply.ReservedTurn)
		{
			if (liveReply.IsClarification)
			{
				TryBeginClarificationGesture(liveReply, elapsedSeconds);
			}
			else if (elapsedSeconds - liveReply.SpeechEnd >= 0.3)
			{
				BeginBufferedSpeakingTurn(liveReply, elapsedSeconds);
			}
			return;
		}
		double num = liveReply.IsClarification ? 0.4 : LiveReplyGestureLead;
		if (!liveReply.IsClarification)
		{
			num = Math.Clamp(liveReply.SpeechEnd + liveReply.Deadline - liveReply.GestureStartedAt - 0.06, LiveReplyMinimumGestureLead, LiveReplyGestureLead);
		}
		if (liveReply.Animation.IsReadyForQuestionSpeech || !(elapsedSeconds - liveReply.GestureStartedAt < num))
		{
			liveReply.Animation.ContinueLiveReplyGesture();
			if (!liveReply.Speaker.PlayLiveReply(liveReply.Clip))
			{
				EndLiveReply("speaker_unavailable");
				return;
			}
			liveReply.StartedPlayback = true;
			nextReplyListener = (liveReply.ListenerIndex + 1) % seating.members.Length;
			nextReplyTime = presentationFlow.Clock.ElapsedSeconds + 2.0;
		}
	}

	private bool ClarificationContextChanged(LiveReply reply)
	{
		if (!reply.IsClarification || !reply.ReservedTurn)
		{
			return false;
		}
		return (latestSpeech.RequestId != null && latestSpeech.RequestId != reply.ConfirmedThrough && latestSpeech.End >= reply.SpeechEnd) || presentationFlow.PresenterResumed(latestSpeech.CaptureEnd);
	}

	private bool BeginBufferedSpeakingTurn(LiveReply reply, double now)
	{
		if (!reply.Clip || !reply.Speaker || !CanSpeak(reply.Animation, reply.FromAppraiser) || !reply.Animation.BeginLiveReplyGesture())
		{
			EndLiveReply("listener_unavailable");
			return false;
		}
		reply.ReservedTurn = true;
		if ((bool)reply.WaitingGaze)
		{
			reply.WaitingGaze.EndLiveReplyGaze();
		}
		reply.WaitingGaze = null;
		if ((bool)presentationFlow)
		{
			presentationFlow.SetAudienceSpeechTurn(active: true);
		}
		reply.GestureStartedAt = now;
		RecordLiveReply(reply, "live_reply_gesture_started", null);
		return true;
	}

	private void EndLiveReply(string reason)
	{
		LiveReply liveReply = currentReply;
		if (liveReply == null)
		{
			return;
		}
		currentReply = null;
		if ((bool)liveReply.WaitingGaze)
		{
			liveReply.WaitingGaze.EndLiveReplyGaze();
		}
		if (liveReply.StartedPlayback && (bool)presentationFlow)
		{
			lastReplyEndedAt = presentationFlow.Clock.ElapsedSeconds;
		}
		if ((bool)liveReply.Speaker)
		{
			liveReply.Speaker.StopSpeech();
		}
		if (liveReply.ReservedTurn)
		{
			if ((bool)presentationFlow)
			{
				presentationFlow.SetAudienceSpeechTurn(active: false);
			}
			if ((bool)liveReply.Animation)
			{
				liveReply.Animation.ReleaseLiveReplyTurn();
			}
		}
		if (liveReply.Request != null)
		{
			if (!liveReply.Request.isDone)
			{
				liveReply.Request.Abort();
			}
			liveReply.Request.Dispose();
		}
		if (liveReply.IsClarification)
		{
			ClearClarificationReview();
			if (reason == "finished")
			{
				StartClarificationAnswer(liveReply);
			}
		}
		if (liveReply.StartedPlayback && (bool)liveReply.Speaker)
		{
			RecordLiveReply(liveReply, "live_reply_listener_mix", reason, liveReply.Speaker.ListenerPeak);
		}
		RecordLiveReply(liveReply, liveReply.AudioOnset ? "live_reply_audio_end" : "live_reply_skipped", reason);
		if ((bool)liveReply.Clip)
		{
			UnityEngine.Object.Destroy(liveReply.Clip);
		}
	}

	private void RecordLiveReply(LiveReply reply, string type, string reason, float? measuredPeak = null)
	{
		if ((bool)presentationFlow && presentationFlow.Study != null)
		{
			AudienceSeat audienceSeat = ((!reply.Agent) ? null : reply.Agent.GetComponent<AudienceSeatAssignment>()?.Seat);
			presentationFlow.Study.Record(new StudyEvent
			{
				event_type = type,
				source = (reply.UsedWavFallback ? "jev_typecast_wav_fallback" : "jev_typecast"),
				request_id = reply.RequestId,
				action_code = reply.Cue,
				agent_id = (reply.Agent ? reply.Agent.AgentId : null),
				actor_name = (reply.Agent ? reply.Agent.name : null),
				seat_id = (audienceSeat ? audienceSeat.SeatId : null),
				time_sec = presentationFlow.Clock.ElapsedSeconds,
				segment_end_sec = reply.SpeechEnd,
				received_sec = reply.Received,
				requested_duration_sec = (reply.Clip ? reply.Clip.length : 0f),
				intensity = (measuredPeak ?? ((reply.AudioOnset && (bool)reply.Speaker) ? reply.Speaker.OutputPeak : 0f)),
				reason = reason
			});
		}
	}
}
