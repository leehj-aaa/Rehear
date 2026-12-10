using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System;
using Unity.Profiling;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine;

public class AudienceAnimationPlayer : MonoBehaviour, IAudienceStateReceiver, IAudienceSpeechTurnReceiver, IAudienceSeatPropReceiver
{
	private enum VocalMouth
	{
		None,
		Ah,
		Oh
	}

	private struct FaceRestPose
	{
		public Transform target;

		public Vector3 position;

		public Vector3 scale;

		public Quaternion rotation;
	}

	private sealed class FaceShape
	{
		public SkinnedMeshRenderer renderer;

		public int index;

		public float baseWeight;

		public bool applied;

		public AnimationCurve curve;

		public float curveDuration;

		public float expressionGain = 1f;

		public float offset;
	}

	private sealed class Voice
	{
		public AnimationClipPlayable playable;

		public AnimationLayerMixerPlayable upperBodyMixer;

		public AnimationClipPlayable lowerBodyPose;

		public AnimationClip clip;

		public string variation;

		public int port;

		public BlendWeight blend;

		public bool shutterPlayed;

		public bool gestureAudioPlayed;

		public bool gestureExitAudioPlayed;

		public float noteAge;

		public bool sighConsidered;

		public bool reactionAudioConsidered;

		public BackchannelVocalCue vocalCue;

		public bool listeningFaceConsidered;

		public string vocalRequestId;

		public float recoveryAudioCueTime;

		public bool oneShot;

		public bool backgroundListening;

		public bool returningFromOneShot;

		public float positiveStrength;

		public float positiveAge;

		public float nodGain;

		public float shortNodDuration;

		public bool authoredNod;

		public float quietCheckStart;

		public float quietCheckEnd;

		public float quietDiscomfortCue;

		public string quietDiscomfortRequestId;

		public string studyResponseId;

		public string studyRequestId;

		public Vector2 poseHoldRange;

		public bool poseExiting;

		public AnimationMixerPlayable poseExitMixer;

		public AnimationClipPlayable poseExitSource;

		public float poseExitBlendElapsed;

		public double queuedSpeed;
	}

	private struct BlendWeight
	{
		private float start;

		private float control;

		private float end;

		public float Velocity { get; private set; }

		public void Begin(float current, float destination, float tangentSeconds)
		{
			start = current;
			control = Mathf.Clamp01(current + Velocity * tangentSeconds);
			end = destination;
		}

		public float Evaluate(float time, float duration)
		{
			float num = 1f - time;
			float num2 = num * num * num;
			float num3 = 3f * num * num * time;
			Velocity = (3f * num * num * (control - start) + 6f * num * time * (end - control)) / duration;
			return Mathf.Clamp01(num2 * start + num3 * control + (1f - num2 - num3) * end);
		}
	}

	private sealed class SeatAdjustArm
	{
		public Transform upper;

		public Transform lower;

		public Transform hand;

		public Vector3 position;

		public Quaternion rotation;

		public Quaternion upperRest;

		public Quaternion lowerRest;

		public Quaternion handRest;
	}

	private static readonly ProfilerMarker BodyUpdateMarker = new ProfilerMarker("Rehear.AudienceBody");

	[SerializeField]
	private Animator targetAnimator;

	private bool cullIdleTransforms;

	[SerializeField]
	private AudienceGender gender = AudienceGender.Male;

	[SerializeField]
	private AudienceAnimationCatalog catalog;

	[SerializeField]
	private AnimationClip idleClipOverride;

	[SerializeField]
	private Vector3 headLocalGazeForward;

	[SerializeField]
	private GameObject nativeFaceRig;

	[SerializeField]
	private string defaultIdleVariation = "BL_03.quiet_stable_posture";

	[SerializeField]
	private bool randomizeIdleStartTime = true;

	[SerializeField]
	[Range(0.3f, 2.5f)]
	private float blendDuration = 1.4f;

	[SerializeField]
	private bool printAnimationLog;

	[SerializeField]
	private GameObject photoPhone;

	[SerializeField]
	private GameObject devicePhone;

	[SerializeField]
	private AudioClip photoShutter;

	[SerializeField]
	[Range(0f, 1f)]
	private float photoShutterVolume = 0.1f;

	private const float PhotoShutterGain = 0.14f;

	private const float StudyPhotoRaiseSpeed = 1.8f;

	[SerializeField]
	[Range(0f, 1f)]
	private float photoShutterNormalizedTime = 0.3f;

	[SerializeField]
	[Range(0.2f, 1.5f)]
	private float photoTurnSmoothTime = 0.55f;

	[SerializeField]
	[Range(0.2f, 2f)]
	private float returnTurnSmoothTime = 0.75f;

	[SerializeField]
	[Range(15f, 120f)]
	private float photoTurnMaxSpeed = 55f;

	[SerializeField]
	[Range(15f, 120f)]
	private float returnTurnMaxSpeed = 40f;

	[SerializeField]
	[Range(0.15f, 0.65f)]
	private float photoRootTurnFraction = 0.35f;

	private const float PhotoShutterAimTolerance = 12f;

	private AudioSource photoAudio;

	private AudioSource conversationAudio;

	private AudioSource typingAudio;

	private AudioSource vocalAudio;

	private static readonly Dictionary<AudioClip, (AudioClip clip, int onsetSample)> leveledVocalClips = new Dictionary<AudioClip, (AudioClip, int)>();

	private readonly float[] vocalOutput = new float[256];

	private AudioClip pendingVocalOutput;

	private string vocalOutputVariation;

	private string vocalOutputRequestId;

	private double vocalPlaybackStarted;

	private AudioClip comprehensionClip;

	private AudioClip confusionClip;

	private AudioClip studyConfusionBreath;

	private AudioClip laughClip;

	private const int MouthEnvelopeRate = 100;

	private FaceShape[] comprehensionMouthShapes;

	private float[] comprehensionMouthEnvelope;

	private bool followComprehensionMouth;

	private AudioClip slideCheckHmClip;

	private AudioClip skepticalHumClip;

	private AudioClip reservedEvaluationHumClip;

	private AudioClip quietDiscomfortClip;

	private AudioClip boredSighClip;

	private const string ApprovedAudio = "Study/Audio/ApprovedReactions/";

	private AudioClip approvalClip;

	private AudioClip encouragingClip;

	private AudioClip realizationClip;

	private AudioClip nasalReleaseClip;

	private AudioClip throatClearClip;

	private AudioClip interjectionBreathClip;

	private AudioClip interjectionAhClip;

	private AudioClip risingQuestionClip;

	private AudioClip underlineFirstClip;

	private AudioClip underlineSecondClip;

	private AudioClip penRestClip;

	private AudioClip chairCreakClip;

	private AudioClip elbowContactClip;

	private AudioClip penClickClip;

	private AudioClip sleeveClip;

	private AudioClip neighborWhisperClip;

	private static float nextRoomPenClick;

	private static float nextRoomThroatClear;

	private static StudyRecorder approvedAudioStudy;

	private static int approvedAudioRound;

	private const float LaughVolume = 0.34f;

	private const float ComprehensionClarityThreshold = 0.39f;

	private const float ComprehensionEngagementThreshold = 0.32f;

	private const float ComprehensionGain = 0.85f;

	private const float ComprehensionVolume = 0.026f;

	private const float ClarityRecoveryVolume = 0.016f;

	private const float ConfusionClarityThreshold = -0.3f;

	private const float ConfusionEngagementThreshold = 0.2f;

	private const float ConfusionVolume = 0.02f;

	private const float SlideCheckVolume = 0.16f;

	private const string SlideCheckLean = "ACT_11.confused_01";

	private const string SlideCheckTrace = "ACT_11.confused_02";

	private const string QuietCheckVariation = "AL_02.slight_head_tilt_check";

	private const string ClosedPostureVariation = "EM_07.closed_posture_negative";

	private const float QuietCheckBlendIn = 0.5f;

	private const float QuietCheckBlendOut = 0.7f;

	private const float PoseExitBlendSeconds = 0.32f;

	private const float QuietDiscomfortVolume = 0.10f;

	private const float BoredSighVolume = 0.054f;

	private const string CriticalLook = "EM_05.cold_monitoring";

	private const string SkepticalLook = "EM_05.skeptical_monitoring";

	private const float CriticalHumVolume = 0.075f;

	private const float ThinkingHumVolume = 0.12f;

	private const float ThinkingAudioCueTime = 1.5f;

	private const float ReservedEvaluationHumCueTime = 0.45f;

	private const string ComprehensionNod = "CT_01.comprehension_nod";

	private const float ComprehensionBodyWeight = 0.24f;

	private const float ComprehensionBodyBlendIn = 0.6f;

	private const float ComprehensionBodyBlendOut = 0.75f;

	private const float StudyComprehensionDuration = 1.45f;

	private const float StudyComprehensionBlendIn = 0.4f;

	private const float StudyComprehensionVolume = 0.085f;

	private const float FollowingComprehensionVolume = 0.068f;

	private const float StudyConfusionVolume = 0.055f;

	private const double BackchannelCooldownSeconds = 30.0;

	private const double BackchannelPlaybackPadding = 0.35;

	private const double SpeechBackchannelMaxDelaySeconds = 1.8;

	private const double ComprehensionBackchannelMaxDelaySeconds = 1.2;

	private const double AppraisalBreathMaxDelaySeconds = 3.5;

	private const double AppraisalVocalMaxDelaySeconds = 4.0;

	private const double StudyAppraisalRoomGapSeconds = 7.0;

	private const double StudyBackchannelRoomGapSeconds = 4.5;

	private const double FollowingExtraRoomGapSeconds = 4.5;

	private const double StudyConfusionRoomGapSeconds = 4.5;

	private static int lastBackchannelScene = -1;

	private static StudyRecorder lastBackchannelStudy;

	private static int lastBackchannelRound;

	private static double nextRoomBackchannelTime;

	private static double nextRoomComprehensionAudioTime;

	private static double nextRoomConfusionAudioTime;

	private static double nextRoomAppraisalAudioTime;

	private string photoOutputRequestId;

	private bool pendingPhotoOutput;

	private double photoPlaybackStarted;

	private bool ownsConversationAudio;

	private bool conversationAudioStarted;

	private bool typingAudioStarted;

	private const string ConversationAudioPath = "Study/Audio/SideConversation";

	private const string TypingAudioPath = "Study/Audio/LaptopTyping";

	private const string NoteAudioPath = "Study/Audio/NoteWriting";

	private const string NotePageTurnPath = "Study/Audio/NotePageTurn";

	private const string LongNoteClipVariation = "ACT_09.note_taking_long";

	private const float NoteAudioVolume = 0.08f;

	private const float NoteAudioFadeInSeconds = 0.14f;

	private const float NoteAudioFadeOutSeconds = 0.09f;

	private const string SeatAdjustVariation = "ACT_05.seatadjust";

	private const string SmallStretchVariation = "ACT_06.smallstretch";

	private const float SeatAdjustAudioTime = 0.91f;

	private const float SmallStretchAudioTime = 1.15f;

	private const float SeatAdjustAudioVolume = 0.065f;

	private const float SmallStretchAudioVolume = 0.035f;

	private const float FoldedArmClothVolume = 0.028f;

	private const float NotePageTurnVolume = 0.045f;

	private const string DrowsyNodVariation = "ACT_04.drowsynod";

	private const float DrowsyAudioTime = 1.35f;

	private const float DrowsyBreathVolume = 0.38f;

	private const float CoveredYawnVolume = 0.045f;

	private const float OpenYawnVolume = 0.062f;

	private const string YawnCoverVariation = "ACT_12.yawn_01";

	private const string YawnBareVariation = "ACT_12.yawn_02";

	private const float HandRaiseClothLift = 0.035f;

	private const float HandRaiseClothVolume = 0.22f;

	private const float GestureFadeInSeconds = 0.04f;

	private const float GestureEndFadeSeconds = 0.1f;

	private const float GestureInterruptFadeSeconds = 0.12f;

	private AudioSource gestureAudio;

	private bool gestureAudioDuringQuestion;

	private float gestureVolume;

	private float gestureInterruptVolume;

	private float gestureFadeRemaining;

	private AudioClip seatAdjustClip;

	private AudioClip smallStretchClip;

	private AudioClip drowsyBreathClip;

	private AudioClip drowsyYawnClip;

	private AudioClip handRaiseClothClip;

	private AudioSource noteAudio;

	private AudioClip noteClip;

	private AudioClip notePageTurnClip;

	private bool noteAudioStarted;

	private bool noteAudioOutputPending;

	private string noteAudioRequestId;

	private bool noteAudioInGesture;

	private float noteAudioTargetVolume;

	private static readonly HashSet<AudienceAnimationPlayer> playingNoteAudio = new HashSet<AudienceAnimationPlayer>();

	private FaceRestPose[] nativeFacePose;

	private FaceShape[] eyelidShapes;

	private FaceShape[] smileShapes;

	private FaceShape[] reactionShapes;

	private FaceShape[] listeningPostureShapes;

	private float listeningPostureFocus;

	private float listeningPostureSmile;

	private float listeningPostureBlend;

	private (SkinnedMeshRenderer renderer, int index, string key)[] faceChannels;

	private FaceShape leftLidReference;

	private FaceShape rightLidReference;

	private System.Random blinkRandom;

	private float blinkCountdown;

	private float blinkAge = -1f;

	private float blinkCloseSeconds;

	private float blinkOpenSeconds;

	private float blinkPeak;

	private bool authoredBlinkHeld;

	private AudienceAnimationCatalog.FaceCurve[] faceCurves;

	private bool ambientFaceActive;

	private System.Random ambientFaceRandom;

	private string[] ambientFaceOrder;

	private int ambientFaceIndex;

	private double nextAmbientFace;

	private string faceVariation;

	private string faceRequestId;

	private string faceResponseId;

	private bool facePairedWithBody;

	private BackchannelVocalCue faceVocalCue;

	private float faceAge;

	private float faceDuration;

	private float faceIntensity;

	private AudienceGazeController eyelidGaze;

	private bool presentationMotionLimits;

	private float engagementLeanTarget;

	private float engagementLean;

	private bool engagementLeanApplied;

	private Quaternion leanSpineRest;

	private Quaternion leanChestRest;

	private Quaternion leanNeckRest;

	private Transform engagementChest;

	private float headNodCooldown;

	private float headTiltCooldown;

	private float corePoseHold;

	private float coreAge = float.PositiveInfinity;

	private const float CoreMinimumDwell = 5f;

	private int lowEngagementSamples;

	private double lowEngagementSince = -1.0;

	private int negativeEvaluationSamples;

	private int closedPostureEvaluationSamples;

	private float nextSighTime;

	private static StudyRecorder drowsyStudy;

	private static int drowsyScene;

	private static int drowsyRound;

	private static int lastSighScene;

	private static float nextRoomSighTime;

	private bool highUnderstandingAndInterest;

	private bool lowUnderstandingAndInterest;

	private bool followingWithCriticalAppraisal;

	private bool engagedButConfused;

	private double nextComprehensionAudioTime;

	private double nextConfusionAudioTime;

	private double nextDiscomfortAudioTime;

	private double nextCriticalAudioTime;

	private double nextThinkingAudioTime;

	public static Action<AudienceAnimationPlayer, AudioClip, float> PreviewPhotoShutter;

	public static Action<AudienceAnimationPlayer, string, AudioClip> PreviewActionAudio;

	private AvatarMask upperBodyMask;

	private readonly List<Voice> voices = new List<Voice>();

	private PlayableGraph playableGraph;

	private AnimationMixerPlayable mixer;

	private Voice target;

	private Voice pendingComprehensionVoice;

	private double pendingComprehensionUntil;

	private Voice core;

	private Voice deferredPoseTarget;

	private bool awaitingPoseExit;

	private float deferredPoseWeight;

	private float deferredPoseRemaining;

	private float? deferredPoseBlend;

	private const string TypingSlideLookVariation = "ACT_01.typing_slide_look";

	internal const string PenPauseLookVariation = "RX_01.pen_pause_look";

	internal const string TypingCompareVariation = "RX_02.typing_compare";

	internal const string NoteNodVariation = "RX_13.note_nod";

	internal const string TypingNodVariation = "RX_14.typing_nod";

	internal const string SlideCrosscheckVariation = "RX_03.slide_crosscheck";

	internal const string TensionReleaseVariation = "RX_04.tension_release";

	private const string AlmostInterjectVariation = "RX_05.almost_interject";

	internal const string UnderlineVariation = "RX_07.underline";

	internal const string PenRestVariation = "RX_08.pen_rest_lean_back";

	private Voice suspendedRecording;

	private double suspendedRecordingSpeed;

	private float suspendedRecordingTime;

	private float suspendedRecordingWeight;

	private AnimationClip resumeTypingClip;

	private float resumeTypingDuration;

	private float typingLookHoldDuration;

	private string resumeTypingRequest;

	private float coreWeight = 1f;

	private BlendWeight idleBlend;

	private float targetWeight;

	private float transitionElapsed;

	private float transitionDuration;

	private float remaining;

	private bool transitioning;

	private AnimationClip pendingTypingClip;

	private const float TypingSlideReturnSeconds = 0.85f;

	private float recordingLookIn;

	private float recordingLookOut;

	private float recordingLookTotal;

	private Voice pausedTypingVoice;

	private Voice pausedNoteVoice;

	private double noteSpeedBeforePause;

	private float notePauseRemaining;

	private double typingSpeedBeforePause;

	private float typingPauseRemaining;

	private float typingAudioGain = 1f;

	private string pendingTypingVariation;

	private float pendingTypingDuration;

	private float pendingTypingTurnSeconds;

	private float pendingTypingIntensity;

	private AnimationClip pendingPhotoClip;

	private float pendingPhotoTurnSeconds;

	private string pendingPhotoVariation;

	private float pendingPhotoDuration;

	private float pendingPhotoIntensity;

	private bool ownsSeatFacing;

	private float seatFacingYawVelocity;

	private float seatFacingTurnVariation;

	private float photoTorsoYaw;

	private float photoTorsoYawTarget;

	private float photoTorsoYawVelocity;

	private Transform photoFacingSpine;

	private bool questionTurn;

	private bool questionPaused;

	private bool audienceSpeechTurn;

	private bool questionGestureStarted;

	private bool questionSpeechReady;

	private bool holdLiveReplyGesture;

	private const float LiveReplyRaiseSpeed = 3.15f;

	private const float LiveReplyGestureSpeed = 2.25f;

	private Transform[] questionHands;

	private readonly float[] questionHandStart = new float[2];

	private readonly float[] questionHandPeak = new float[2];

	private AudienceAnimationPlayer conversationPartner;

	private StudyRecorder study;

	private IPresentationClock studyClock;

	private string studyAgentId;

	private string pendingTypingRequestId;

	private string pendingPhotoRequestId;

	private AudienceNoteTakingProps noteTakingProps;

	private float laughAudioDelay = -1f;

	private string laughAudioVariation;

	private string laughAudioRequest;

	public const string QuestionGesture = "QS_01.raise_hand_question";

	internal const string SlidePhotoVariation = "ACT_02.photoslide";

	private AudienceTypingPose typingPose;

	private AudienceLegHold legHold;

	private Transform seatAdjustPelvis;

	private Transform seatAdjustSpine;

	private Transform seatAdjustNeck;

	private const float ChairBackTorsoClearance = 0.075f;

	private AudienceSeatAssignment seatAssignment;

	private AudienceSeatedPose seatedPose;

	private bool chairBackCorrectionApplied;

	private Vector3 chairBackSpinePosition;

	private Quaternion chairBackSpineRotation;

	private Quaternion chairBackNeckRotation;

	private SeatAdjustArm[] seatAdjustArms;

	private const float VocalOnsetLeadSeconds = 0.02f;

	private const float FaceEaseIn = 0.22f;

	private const float FaceEaseOut = 0.35f;

	private const float FaceRelease = 0.25f;

	private FaceShape[] releasingShapes;

	private float releaseRemaining;

	private const float LongFaceCurve = 2.5f;

	private float faceSegmentStart;

	private static readonly Dictionary<AudienceAnimationCatalog.FaceCurve[], Vector2> facePeaks = new Dictionary<AudienceAnimationCatalog.FaceCurve[], Vector2>();

	private static readonly AudienceAnimationCatalog.FaceCurve[] ApprovalFace = new AudienceAnimationCatalog.FaceCurve[4]
	{
		FacePulse("mouthSmileLeft", 48f),
		FacePulse("mouthSmileRight", 48f),
		FacePulse("cheekSquintLeft", 15f),
		FacePulse("cheekSquintRight", 15f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] DisagreementFace = new AudienceAnimationCatalog.FaceCurve[3]
	{
		FacePulse("mouthPressLeft", 33f),
		FacePulse("mouthPressRight", 23f),
		FacePulse("browOuterUpRight", 18f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] QuietCheckFace = new AudienceAnimationCatalog.FaceCurve[4]
	{
		FacePulse("browInnerUp", 27f),
		FacePulse("browDownLeft", 16f),
		FacePulse("browOuterUpRight", 22f),
		FacePulse("mouthPressRight", 10f)
	};

	private const string ProposalScrutinyFaceAction = "face.proposal_scrutiny";

	private const string ProposalRationaleFaceAction = "face.proposal_rationale";

	private const string ProposalEffectFaceAction = "face.proposal_effect";

	internal const string WithheldApprovalFaceAction = "face.withheld_approval";

	private const string MildDoubtFaceAction = "face.mild_doubt";

	private const string ConcentratedReviewFaceAction = "face.concentrated_review";

	private const string PressedLipsFaceAction = "face.pressed_lips";

	private const string ListeningStrainFaceAction = "face.listening_strain";

	private const string VoiceEmphasisFaceAction = "face.voice_emphasis";

	private const string ReviewReleaseFaceAction = "face.review_release";

	private const string ApprovalAppraisalFaceAction = "face.approving_smile";

	private const string ImpressedFaceAction = "face.impressed";

	private const string QuestioningBrowFaceAction = "face.questioning_brow";

	private const string RealizationFaceAction = "face.soft_realization";

	private const string AwkwardLookFaceAction = "face.awkward_look_away";

	private const string FollowingSmileFaceAction = "face.following_smile";

	private const string BrowFlashFace = "FX_05.brow_flash";

	private const string FaintSmileFace = "FX_06.faint_smile";

	private const string ThinkingPurseFace = "FX_07.lip_purse_think";

	private const string FocusedBrowFace = "FX_08.brow_knit_focus";

	private const string AssessingSquintFace = "FX_09.assess_squint";

	private const string LipRollFace = "FX_10.lip_roll";

	private const string CornerDoubtFace = "FX_11.corner_doubt";

	private const string GlanceBlinkFace = "FX_12.glance_blink";

	private const string AbsorbedFocusFace = "FX_13.absorbed_focus";

	private const float MicroExpressionSeconds = 2.4f;

	private static readonly string[] AmbientNeutralFaces = new string[2] { "FX_10.lip_roll", "FX_12.glance_blink" };

	private static readonly AudienceAnimationCatalog.FaceCurve[] ProposalScrutinyFace = new AudienceAnimationCatalog.FaceCurve[7]
	{
		ReviewHold("browDownLeft", 28f),
		ReviewHold("browOuterUpRight", 27f),
		ReviewHold("eyeSquintLeft", 15f),
		ReviewHold("mouthPressLeft", 25f),
		ReviewHold("mouthPressRight", 17f),
		ReviewHold("mouthSmileLeft", -16f),
		ReviewHold("mouthSmileRight", -16f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] ProposalRationaleFace = new AudienceAnimationCatalog.FaceCurve[6]
	{
		ReviewHold("browInnerUp", 22f),
		ReviewHold("browOuterUpLeft", 31f),
		ReviewHold("browDownRight", 25f),
		ReviewHold("mouthPressRight", 29f),
		ReviewHold("eyeSquintRight", 16f),
		ReviewHold("mouthSmileRight", -20f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] ProposalEffectFace = new AudienceAnimationCatalog.FaceCurve[4]
	{
		ReviewHold("browDownLeft", 22f),
		ReviewHold("browDownRight", 16f),
		ReviewHold("mouthPressLeft", 26f),
		ReviewHold("eyeSquintLeft", 12f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] WithheldApprovalFace = new AudienceAnimationCatalog.FaceCurve[6]
	{
		ReviewHold("mouthSmileLeft", -18f),
		ReviewHold("mouthSmileRight", -18f),
		ReviewHold("mouthPressLeft", 15f),
		ReviewHold("mouthPressRight", 12f),
		ReviewHold("browDownLeft", 10f),
		ReviewHold("browDownRight", 8f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] MildDoubtFace = new AudienceAnimationCatalog.FaceCurve[7]
	{
		ReviewHold("browDownLeft", 30f),
		ReviewHold("browOuterUpRight", 25f),
		ReviewHold("eyeSquintLeft", 17f),
		ReviewHold("mouthPressLeft", 31f),
		ReviewHold("mouthPressRight", 22f),
		ReviewHold("mouthSmileLeft", -25f),
		ReviewHold("mouthSmileRight", -25f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] ConcentratedReviewFace = new AudienceAnimationCatalog.FaceCurve[8]
	{
		ReviewHold("browDownLeft", 38f, 0.13f),
		ReviewHold("browDownRight", 28f, 0.15f),
		ReviewHold("eyeSquintLeft", 18f, 0.16f),
		ReviewHold("eyeSquintRight", 12f, 0.16f),
		ReviewHold("mouthPressLeft", 36f, 0.14f),
		ReviewHold("mouthPressRight", 30f, 0.16f),
		ReviewHold("mouthSmileLeft", -24f, 0.12f),
		ReviewHold("mouthSmileRight", -24f, 0.12f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] PressedLipsFace = new AudienceAnimationCatalog.FaceCurve[6]
	{
		ReviewHold("mouthPressLeft", 43f),
		ReviewHold("mouthPressRight", 35f),
		ReviewHold("browDownLeft", 18f),
		ReviewHold("browDownRight", 13f),
		ReviewHold("mouthSmileLeft", -30f),
		ReviewHold("mouthSmileRight", -30f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] ListeningStrainFace = new AudienceAnimationCatalog.FaceCurve[6]
	{
		ReviewHold("browDownLeft", 36f),
		ReviewHold("browInnerUp", 20f),
		ReviewHold("browDownRight", 23f),
		ReviewHold("eyeSquintLeft", 24f),
		ReviewHold("eyeSquintRight", 15f),
		ReviewHold("mouthPressLeft", 22f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] VoiceEmphasisFace = new AudienceAnimationCatalog.FaceCurve[5]
	{
		FacePulse("browInnerUp", 29f),
		FacePulse("browOuterUpLeft", 25f),
		FacePulse("browOuterUpRight", 20f),
		FacePulse("eyeWideLeft", 12f),
		FacePulse("eyeWideRight", 10f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] AbsorbedFace = new AudienceAnimationCatalog.FaceCurve[7]
	{
		ReviewHold("eyeWideLeft", 17f),
		ReviewHold("eyeWideRight", 15f),
		ReviewHold("browInnerUp", 20f),
		ReviewHold("browDownLeft", 16f),
		ReviewHold("browDownRight", 12f),
		ReviewHold("mouthPressLeft", 13f),
		ReviewHold("mouthPressRight", 11f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] ReviewReleaseFace = new AudienceAnimationCatalog.FaceCurve[5]
	{
		FacePulse("browDownLeft", -24f),
		FacePulse("browDownRight", -19f),
		FacePulse("mouthPressLeft", -18f),
		FacePulse("mouthPressRight", -14f),
		FacePulse("browInnerUp", 10f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] ImpressedFace = new AudienceAnimationCatalog.FaceCurve[5]
	{
		FacePulse("browInnerUp", 34f),
		FacePulse("browOuterUpLeft", 31f),
		FacePulse("browOuterUpRight", 28f),
		FacePulse("eyeWideLeft", 17f),
		FacePulse("eyeWideRight", 14f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] QuestioningBrowFace = new AudienceAnimationCatalog.FaceCurve[5]
	{
		ReviewHold("browOuterUpRight", 43f),
		ReviewHold("browDownLeft", 25f),
		ReviewHold("eyeSquintLeft", 25f),
		ReviewHold("mouthPressLeft", 29f),
		ReviewHold("mouthPressRight", 18f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] RealizationFace = new AudienceAnimationCatalog.FaceCurve[3]
	{
		FacePulse("jawOpen", 15f),
		FacePulse("browInnerUp", 15f),
		FacePulse("mouthFunnel", 12f)
	};

	private static readonly AudienceAnimationCatalog.FaceCurve[] AwkwardLookFace = new AudienceAnimationCatalog.FaceCurve[3]
	{
		FacePulse("mouthPressLeft", 20f),
		FacePulse("mouthPressRight", 18f),
		FacePulse("browInnerUp", 13f)
	};

	private readonly Dictionary<string, AudienceAnimationCatalog.FaceCurve[]> appraisalFaceCurves = new Dictionary<string, AudienceAnimationCatalog.FaceCurve[]>();

	private static readonly AudienceAnimationCatalog.FaceCurve[] CriticalFace = new AudienceAnimationCatalog.FaceCurve[8]
	{
		FacePulse("browDownLeft", 37f),
		FacePulse("browDownRight", 30f),
		FacePulse("eyeSquintLeft", 19f),
		FacePulse("eyeSquintRight", 16f),
		FacePulse("mouthPressLeft", 21f),
		FacePulse("mouthPressRight", 18f),
		FacePulse("mouthSmileLeft", -24f),
		FacePulse("mouthSmileRight", -24f)
	};

	private Transform[] gripJoints;

	private string openingVariation;

	internal Vector3 HeadLocalGazeForward => headLocalGazeForward;

	private AudioClip ConfusionReactionClip => study != null && studyConfusionBreath ? studyConfusionBreath : confusionClip;

	internal bool IsQuietConversation { get; private set; }

	public bool IsQuestionTurn => questionTurn;

	internal bool IsApplauding => target?.variation.StartsWith("AP_", StringComparison.Ordinal) ?? false;

	internal bool IsCheckingSlide => IsSlideCheck(target?.variation) && !target.returningFromOneShot;

	internal bool HasAnchoredListeningPose
	{
		get
		{
			string text = target?.variation;
			return text == "BL_01.neutral_listening" || text == "BL_03.quiet_stable_posture" || AudienceAnimationCatalog.IsReservedEvaluation(target?.variation);
		}
	}

	internal bool IsSkepticalHeadShake => target?.variation == "RX_06.small_head_shake" && !target.returningFromOneShot;

	internal bool IsPlayingOffTask
	{
		get
		{
			if (AudienceAnimationCatalog.IsOffTask(target?.variation))
			{
				return true;
			}
			if (!mixer.IsValid())
			{
				return false;
			}
			foreach (Voice voice in voices)
			{
				if (AudienceAnimationCatalog.IsOffTask(voice.variation) && mixer.GetInputWeight(voice.port) > 0.12f)
				{
					return true;
				}
			}
			return false;
		}
	}

	internal bool HoldsDisengagedPose
	{
		get
		{
			string text = target?.variation;
			int num;
			switch (text)
			{
			default:
				num = ((!(text == "CT_07.low_response_flat")) ? 1 : 0);
				break;
			case "EM_07.closed_posture_negative":
			case "EM_07.disengaged_negative":
			case "EM_07.gaze_withdrawal_negative":
				num = 0;
				break;
			}
			return num == 0;
		}
	}

	internal bool IsFinishingRecording => target != null && (target.variation == "ACT_09.note_taking" || IsTyping(target.variation)) && (target.poseExiting || target.returningFromOneShot);

	internal bool IsYawning => AudienceAnimationCatalog.IsYawn(target?.variation) && !target.returningFromOneShot;

	internal AudioClip LaughClip => laughClip;

	internal bool CanReactToHumor => isActiveAndEnabled && (bool)laughClip && !questionTurn && (faceVariation == null || ambientFaceActive) && !TypingLookTarget && !DeviceLookTarget && !IsTakingPhoto && ConversationWeight <= 0.1f && (!presentationMotionLimits || !lowUnderstandingAndInterest);

	public bool IsAtBaseline => !IsBusy && !ownsSeatFacing;

	internal bool CanPlaySeatedRustle => isActiveAndEnabled && !questionTurn && !IsApplauding && !IsYawning && !IsTakingNotes && !TypingLookTarget && !IsTakingPhoto && ConversationWeight <= 0.1f && (!vocalAudio || !vocalAudio.isPlaying) && (!gestureAudio || !gestureAudio.isPlaying);

	public bool IsReadyForQuestionSpeech => questionTurn && questionGestureStarted && (questionSpeechReady || IsAtBaseline);

	public Transform TypingLookTarget
	{
		get
		{
			bool flag = pendingTypingClip;
			if (!flag && mixer.IsValid())
			{
				foreach (Voice voice in voices)
				{
					if (IsTyping(voice.variation) && mixer.GetInputWeight(voice.port) > 0.05f)
					{
						flag = true;
						break;
					}
				}
			}
			if (!flag)
			{
				return null;
			}
			AudienceSeatAssignment component = GetComponent<AudienceSeatAssignment>();
			return (flag && (bool)component && (bool)component.Seat && component.Seat.HasLaptop) ? component.Seat.laptopAnchor : null;
		}
	}

	internal bool HasAuthoredReviewGaze
	{
		get
		{
			if (AudienceAnimationCatalog.IsStrongBodyReaction(target?.variation))
				return true;
			int result;
			if (!IsRecordingReview(target?.variation))
			{
				string text = target?.variation;
				int num;
				switch (text)
				{
				default:
					num = ((!(text == "RX_12.slide_to_speaker_nod")) ? 1 : 0);
					break;
				case "RX_03.slide_crosscheck":
				case "RX_05.almost_interject":
				case "RX_06.small_head_shake":
				case "RX_09.neighbor_glance_l":
				case "RX_09.neighbor_glance_r":
				case "RX_18.puzzled_neighbor_l":
				case "RX_18.puzzled_neighbor_r":
				case "RX_16.double_take":
				case "RX_10.encouraging_wait":
				case "RX_11.approving_nod":
					num = 0;
					break;
				}
				result = ((num == 0) ? 1 : 0);
			}
			else
			{
				result = 1;
			}
			return (byte)result != 0;
		}
	}

	internal bool TracksPresentationDuringReaction
	{
		get
		{
			Voice voice = target;
			if (voice != null && !voice.returningFromOneShot)
			{
				switch (voice.variation)
				{
				case "CT_01.comprehension_nod":
				case "CT_02.understood_but_reserved":
				case "CT_05.trying_to_understand":
				case "RX_15.puzzled_tilt":
				case "AL_01.agreement_nod":
				case "EM_01.soft_approval_nod":
				case "RX_11.approving_nod":
				case "RX_12.slide_to_speaker_nod":
					return true;
				}
			}
			return false;
		}
	}

	internal bool CanKeepContextSlideDuringReaction
	{
		get
		{
			string text = target?.variation;
			return text == "CT_02.understood_but_reserved" || text == "CT_05.trying_to_understand";
		}
	}

	internal float ApprovalSlideLookWeight => (target?.variation == "RX_12.slide_to_speaker_nod" && target.playable.IsValid()) ? (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2.05f, 2.8f, (float)target.playable.GetTime()))) : 0f;

	internal bool IsLookingUpFromTyping => (!(target?.variation == "ACT_01.typing_slide_look")) ? (pausedTypingVoice != null && target == pausedTypingVoice && typingPauseRemaining > 0.85f) : (target.playable.GetTime() >= (double)(((gender == AudienceGender.Female) ? 36f : 40f) / 30f) && target.playable.GetTime() <= (double)(((gender == AudienceGender.Female) ? 120f : 130f) / 30f));

	internal float RecordingSlideWeight
	{
		get
		{
			float num;
			if (pausedNoteVoice != null && target == pausedNoteVoice)
			{
				num = notePauseRemaining;
			}
			else
			{
				num = ((pausedTypingVoice != null && target == pausedTypingVoice) ? typingPauseRemaining : 0f);
			}
			if (recordingLookTotal > 0f && num > 0.1f)
			{
				return Mathf.SmoothStep(0f, 1f, Mathf.Min((recordingLookTotal - num) / recordingLookIn, (num - 0.1f) / recordingLookOut));
			}
			return (recordingLookTotal <= 0f && IsLookingUpFromTyping) ? 1f : 0f;
		}
	}

	public Transform DeviceLookTarget => ((bool)devicePhone && devicePhone.activeInHierarchy) ? devicePhone.transform : null;

	public bool IsTakingPhoto => (bool)photoPhone && photoPhone.activeInHierarchy;

	internal bool HasSlidePhoto => (bool)pendingPhotoClip || (target != null && IsPhoto(target.variation)) || IsTakingPhoto;

	internal int SlidePhotoCount { get; private set; }

	internal bool CanPhotographSlide
	{
		get
		{
			AnimationClip clip;
			return isActiveAndEnabled && (bool)photoPhone && (bool)catalog && lowEngagementSamples == 0 && !questionTurn && !questionPaused && !audienceSpeechTurn && !IsApplauding && !IsTakingNotes && !TypingLookTarget && !DeviceLookTarget && !IsPlayingOffTask && !HoldsDisengagedPose && ConversationWeight <= 0.1f && catalog.TryGetClip("ACT_02.photoslide", gender, out clip) && PresentationSuppression("ACT_02.photoslide") == null;
		}
	}

	internal Transform LapNotebookLookTarget => noteTakingProps?.LapLookTarget;

	internal Transform NotebookLookTarget => noteTakingProps?.NotebookLookTarget;

	internal bool IsTakingNotes
	{
		get
		{
			if (target?.variation == "ACT_09.note_taking" || IsPenReview(target?.variation))
			{
				return true;
			}
			if (!mixer.IsValid())
			{
				return false;
			}
			foreach (Voice voice in voices)
			{
				if ((voice.variation == "ACT_09.note_taking" || IsPenReview(voice.variation)) && mixer.GetInputWeight(voice.port) > 0.05f)
				{
					return true;
				}
			}
			return false;
		}
	}

	public float ConversationWeight
	{
		get
		{
			if (!mixer.IsValid())
			{
				return 0f;
			}
			float num = 0f;
			foreach (Voice voice in voices)
			{
				if (AudienceSeatAssignment.IsSideConversation(voice.variation))
				{
					num += mixer.GetInputWeight(voice.port);
				}
			}
			return Mathf.Clamp01(num);
		}
	}

	public float HeadNodWeight
	{
		get
		{
			if (!mixer.IsValid())
			{
				return 0f;
			}
			float num = 0f;
			foreach (Voice voice in voices)
			{
				if (IsHeadNod(voice.variation))
				{
					num += ((voice.shortNodDuration > 0f && !voice.authoredNod) ? voice.nodGain : mixer.GetInputWeight(voice.port));
				}
			}
			return Mathf.Clamp01(num);
		}
	}

	internal bool HasShortComprehensionNod
	{
		get
		{
			Voice voice = target;
			return voice != null && voice.shortNodDuration > 0f;
		}
	}

	internal float QuietCheckWeight
	{
		get
		{
			if (!mixer.IsValid())
			{
				return 0f;
			}
			float num = 0f;
			foreach (Voice voice in voices)
			{
				if (!(voice.quietCheckEnd <= 0f))
				{
					float num2 = Mathf.InverseLerp(voice.quietCheckStart, voice.quietCheckEnd, (float)voice.playable.GetTime());
					float num3 = Mathf.SmoothStep(0f, 1f, Mathf.Min(num2 / 0.28f, (1f - num2) / 0.38f));
					num += num3 * mixer.GetInputWeight(voice.port);
				}
			}
			return Mathf.Clamp01(num);
		}
	}

	internal float UnderstandingNodPitch
	{
		get
		{
			if (!mixer.IsValid())
			{
				return 0f;
			}
			float num = 0f;
			foreach (Voice voice in voices)
			{
				if (!voice.authoredNod)
				{
					string variation = voice.variation;
					if (1 == 0)
					{
					}
					float num2 = variation switch
					{
						"CT_01.comprehension_nod" => (voice.shortNodDuration > 0f) ? 8f : 7f, 
						"AL_01.agreement_nod" => 4f, 
						"EM_01.soft_approval_nod" => 3f, 
						_ => 0f, 
					};
					if (1 == 0)
					{
					}
					float num3 = num2;
					float age = (float)voice.playable.GetTime();
					num += num3 * Mathf.Max(mixer.GetInputWeight(voice.port), voice.nodGain) * NodPulse(age, 0.12f, Mathf.Min(0.85f, voice.clip.length * 0.68f));
				}
			}
			return num;
		}
	}

	public AudienceGender Gender => gender;

	public bool IsBusy => target != null || transitioning || (bool)pendingTypingClip || (bool)pendingPhotoClip;

	public bool HasQuestionGesture
	{
		get
		{
			AnimationClip clip;
			return (bool)catalog && catalog.TryGetClip("QS_01.raise_hand_question", gender, out clip) && clip.length > 0f;
		}
	}

	private static bool IsTyping(string variation)
	{
		int result;
		switch (variation)
		{
		default:
			result = ((variation == "RX_14.typing_nod") ? 1 : 0);
			break;
		case "ACT_01.laptoptyping":
		case "ACT_01.typing_slide_look":
		case "RX_02.typing_compare":
			result = 1;
			break;
		}
		return (byte)result != 0;
	}

	private static bool IsPenReview(string variation)
	{
		int result;
		switch (variation)
		{
		default:
			result = ((variation == "RX_13.note_nod") ? 1 : 0);
			break;
		case "RX_01.pen_pause_look":
		case "RX_07.underline":
		case "RX_08.pen_rest_lean_back":
		case AudienceAnimationCatalog.PenEvidenceReview:
		case "RX_26.note_doubt":
			result = 1;
			break;
		}
		return (byte)result != 0;
	}

	internal static bool IsRecordingReview(string variation)
	{
		return IsPenReview(variation) || variation is "RX_02.typing_compare" or "RX_14.typing_nod" or "RX_27.typing_doubt";
	}

	private bool IsAuthoredTypingPause(double clipTime)
	{
		bool flag = gender == AudienceGender.Female;
		return clipTime >= (flag ? 26.0 : 28.0) / 30.0 && clipTime < (flag ? 136.0 : 148.0) / 30.0;
	}

	internal bool TryPauseTypingForSlide(float lookDuration)
	{
		if (questionTurn || pausedTypingVoice != null || target?.variation != "ACT_01.laptoptyping" || remaining <= 0.2f || !mixer.IsValid() || !target.playable.IsValid() || !TypingLookTarget || mixer.GetInputWeight(target.port) < 0.35f)
		{
			return false;
		}
		if (catalog.TryGetClip("ACT_01.typing_slide_look", gender, out var clip))
		{
			resumeTypingClip = target.clip;
			resumeTypingDuration = remaining;
			resumeTypingRequest = target.studyRequestId;
			typingLookHoldDuration = Mathf.Clamp(lookDuration, 1.5f, 2.2f);
			PlayClip("ACT_01.typing_slide_look", clip, clip.length, 1f, resumeTypingRequest, 0.22f);
			return true;
		}
		PauseTypingHandsForSlide(lookDuration);
		return true;
	}

	private void PauseTypingHandsForSlide(float lookDuration)
	{
		pausedTypingVoice = target;
		typingSpeedBeforePause = target.playable.GetSpeed();
		typingPauseRemaining = Mathf.Clamp(lookDuration, 1.5f, 2.2f) + 0.85f;
		remaining += typingPauseRemaining;
		target.playable.SetSpeed(0.0);
	}

	internal bool TryCompareRecordingWithSlide(float duration)
	{
		if (questionTurn || audienceSpeechTurn || pausedTypingVoice != null || pausedNoteVoice != null || target == null || target.returningFromOneShot || target.poseExiting || remaining <= 0.55f || !mixer.IsValid() || !target.playable.IsValid() || mixer.GetInputWeight(target.port) < 0.6f)
		{
			return false;
		}
		bool flag = target.variation == "ACT_01.laptoptyping" && (bool)TypingLookTarget;
		bool flag2 = target.variation == "ACT_09.note_taking" && (target.poseHoldRange.y <= target.poseHoldRange.x || target.playable.GetTime() >= (double)target.poseHoldRange.x);
		double speed = target.playable.GetSpeed();
		if ((!flag && !flag2) || speed <= 0.0 || (target.oneShot && ((double)target.clip.length - target.playable.GetTime()) / speed < 0.55))
		{
			return false;
		}
		float num = (float)((uint)Animator.StringToHash(name) % 100u) / 100f;
		recordingLookIn = 0.25f + 0.12f * num;
		recordingLookOut = 0.31f + 0.15f * (1f - num);
		recordingLookTotal = recordingLookIn + Mathf.Clamp(duration, 0.8f, 2.1f) + recordingLookOut + 0.1f;
		if (flag)
		{
			pausedTypingVoice = target;
			typingSpeedBeforePause = speed;
			typingPauseRemaining = recordingLookTotal;
		}
		else
		{
			pausedNoteVoice = target;
			noteSpeedBeforePause = speed;
			notePauseRemaining = recordingLookTotal;
		}
		if (!target.oneShot)
		{
			remaining += recordingLookTotal;
		}
		target.playable.SetSpeed(0.0);
		return true;
	}

	internal bool TryPlayRecordingReview(string variation, string requestId, BackchannelVocalCue vocalCue)
	{
		if (!IsRecordingReview(variation) || !catalog || questionTurn || questionPaused || audienceSpeechTurn || suspendedRecording != null || pausedTypingVoice != null || pausedNoteVoice != null || target == null || target.returningFromOneShot || target.poseExiting || remaining <= 0.55f || !mixer.IsValid() || mixer.GetInputWeight(target.port) < 0.65f || !target.playable.IsValid() || !catalog.TryGetClip(variation, gender, out var clip))
		{
			return false;
		}
		string text = (IsPenReview(variation) ? "ACT_09.note_taking" : "ACT_01.laptoptyping");
		if (target.variation != text || target.playable.GetSpeed() <= 0.0 || target.playable.GetTime() < (double)target.poseHoldRange.x || (target.oneShot && (double)target.clip.length - target.playable.GetTime() < 0.6499999761581421))
		{
			return false;
		}
		suspendedRecording = target;
		suspendedRecordingSpeed = target.playable.GetSpeed();
		suspendedRecordingTime = remaining;
		suspendedRecordingWeight = targetWeight;
		target.playable.SetSpeed(0.0);
		PlayClip(variation, clip, clip.length, 1f, requestId);
		if (target?.variation != variation)
		{
			suspendedRecording.playable.SetSpeed(suspendedRecordingSpeed);
			suspendedRecording = null;
			return false;
		}
		target.vocalCue = vocalCue;
		target.vocalRequestId = requestId;
		return true;
	}

	private static bool IsPhoto(string variation)
	{
		return variation == "ACT_02.photoslide";
	}

	private static bool IsHeadNod(string variation)
	{
		return !string.IsNullOrEmpty(variation) && (variation.IndexOf("nod", StringComparison.OrdinalIgnoreCase) >= 0 || AudienceAnimationCatalog.IsClarityRecovery(variation));
	}

	private static float NodPulse(float age, float start, float duration)
	{
		float num = Mathf.Clamp01((age - start) / duration);
		float num2 = Mathf.Sin(num * MathF.PI);
		return num2 * num2;
	}

	public void SampleEditorSeatedPose()
	{
		if (!Application.isPlaying && (bool)catalog && catalog.TryGetClip(defaultIdleVariation, gender, out var clip))
		{
			Vector3 position = transform.position;
			Quaternion rotation = transform.rotation;
			(idleClipOverride ? idleClipOverride : clip).SampleAnimation(gameObject, 0f);
			transform.SetPositionAndRotation(position, rotation);
			RestoreNativeFacePose();
		}
	}

	public bool SampleEditorPose(string variationId, float phase, Transform keyboard = null)
	{
		if (Application.isPlaying || !catalog || !catalog.TryGetClip(variationId, gender, out var clip))
		{
			return false;
		}
		Vector3 position = transform.position;
		Quaternion rotation = transform.rotation;
		clip.SampleAnimation(gameObject, clip.length * Mathf.Clamp01(phase));
		transform.SetPositionAndRotation(position, rotation);
		RestoreNativeFacePose();
		if ((bool)keyboard)
		{
			new AudienceTypingPose(transform).Apply(keyboard, 1f);
		}
		return true;
	}

	private void Reset()
	{
		targetAnimator = GetComponentInChildren<Animator>();
	}

	private void OnEnable()
	{
		EnsureSeatFacingTiming();
		seatedPose = GetComponent<AudienceSeatedPose>();
		seatFacingYawVelocity = 0f;
		legHold?.Reset();
		if (Application.isPlaying)
		{
			handRaiseClothClip = Resources.Load<AudioClip>("Study/Audio/HandRaiseCloth");
		}
		CreateAnimationGraph();
	}

	private void EnsureSeatFacingTiming()
	{
		if (!(seatFacingTurnVariation > 0f))
		{
			uint num = (uint)Animator.StringToHash(name);
			seatFacingTurnVariation = Mathf.Lerp(0.9f, 1.12f, (float)(num & 0x3FF) / 1023f);
		}
	}

	private void OnDisable()
	{
		noteTakingProps?.Hide();
		DestroyAnimationGraph();
	}

	private void OnDestroy()
	{
		DestroyAnimationGraph();
		noteTakingProps?.Dispose();
		noteTakingProps = null;
	}

	private void Update()
	{
		using (BodyUpdateMarker.Auto())
		{
			RestoreFaceWeights(comprehensionMouthShapes);
			if (!questionPaused)
			{
				Advance(Time.deltaTime);
			}
			if (presentationMotionLimits && (bool)targetAnimator)
			{
				bool flag = !transitioning && !questionPaused && !questionTurn && (target == null || (target == core && target.variation.StartsWith("BL_", StringComparison.Ordinal)));
				if (flag != cullIdleTransforms)
				{
					cullIdleTransforms = flag;
					targetAnimator.cullingMode = (flag ? AnimatorCullingMode.CullUpdateTransforms : AnimatorCullingMode.AlwaysAnimate);
				}
			}
		}
	}

	private void LateUpdate()
	{
		using (BodyUpdateMarker.Auto())
		{
			if (studyClock != null && (studyClock.IsPaused || (!gestureAudioDuringQuestion && !studyClock.IsRunning)))
			{
				FadeOutGestureAudio();
			}
			UpdateGestureAudioFade();
			UpdateNoteAudioFade(Time.unscaledDeltaTime);
			UpdateVocalOutput();
			UpdatePhotoOutput();
			ApplyLegHold(Time.deltaTime);
			if (!questionPaused)
			{
				ApplyEngagementLean(Time.deltaTime);
				KeepSeatedMotionAtChair();
				ApplyPropPoses();
				if (followComprehensionMouth && (bool)vocalAudio && vocalAudio.isPlaying && !AudioListener.pause)
				{
					ApplyComprehensionMouth(vocalAudio.timeSamples, vocalAudio.clip.frequency);
				}
			}
		}
	}

	private void KeepSeatedMotionAtChair()
	{
		var seat = seatAssignment ? seatAssignment.Seat : null;
		if (!seat || !seatedPose) return;

		var expectedRoot = seat.transform.position - transform.TransformVector(seatedPose.localHip);
		if ((transform.position - expectedRoot).sqrMagnitude > 0.12f * 0.12f)
		{
			transform.position = expectedRoot;
		}

		CacheSeatedBones();
		if (!seatAdjustPelvis) return;

		Vector3 offset = seat.transform.InverseTransformPoint(seatAdjustPelvis.position);
		const float maxPlanarTravel = 0.26f;
		const float maxVerticalTravel = 0.19f;
		var planar = Vector2.ClampMagnitude(new Vector2(offset.x, offset.z), maxPlanarTravel);
		var bounded = new Vector3(planar.x, Mathf.Clamp(offset.y, -maxVerticalTravel, maxVerticalTravel), planar.y);
		if ((bounded - offset).sqrMagnitude > 0.0001f)
		{
			seatAdjustPelvis.position = seat.transform.TransformPoint(bounded);
		}
	}

	private void ApplyLegHold(float delta)
	{
		if (!Application.isPlaying || !mixer.IsValid())
		{
			return;
		}
		float num = 0f;
		float num2 = 0f;
		foreach (Voice voice in voices)
		{
			float inputWeight = mixer.GetInputWeight(voice.port);
			if (voice.variation == "ACT_05.seatadjust")
			{
				num2 += inputWeight;
			}
			else if (voice.oneShot)
			{
				num += inputWeight;
			}
		}
		if (legHold == null)
		{
			legHold = new AudienceLegHold(transform);
		}
		legHold.Apply(num, num2, delta);
	}

	private void ApplySeatAdjustPose()
	{
		if (!mixer.IsValid())
		{
			return;
		}
		float num = 0f;
		foreach (Voice voice in voices)
		{
			if (voice.variation == "ACT_05.seatadjust")
			{
				num += mixer.GetInputWeight(voice.port);
			}
		}
		if (num <= 0f)
		{
			return;
		}
		AudienceSeatedPose component = GetComponent<AudienceSeatedPose>();
		if ((bool)component)
		{
			CacheSeatedBones();
			if ((bool)seatAdjustPelvis && (bool)seatAdjustSpine && (bool)seatAdjustNeck)
			{
				CaptureSeatedHands();
				Vector3 position = transform.InverseTransformPoint(seatAdjustPelvis.position);
				position.z = Mathf.Lerp(position.z, Mathf.Max(position.z, component.localHip.z), Mathf.Clamp01(num));
				seatAdjustPelvis.position = transform.TransformPoint(position);
				Vector3 lhs = seatAdjustNeck.position - seatAdjustSpine.position;
				float num2 = Mathf.Atan2(Vector3.Dot(lhs, transform.forward), Vector3.Dot(lhs, transform.up)) * 57.29578f;
				float angle = Mathf.Max(0f, -4f - num2) * Mathf.Clamp01(num);
				seatAdjustSpine.rotation = Quaternion.AngleAxis(angle, transform.right) * seatAdjustSpine.rotation;
				RestoreSeatedHandTargets();
			}
		}
	}

	private void KeepTorsoInFrontOfChair(AudienceSeat seat)
	{
		if (!seat || !seat.HasBackrest || !mixer.IsValid() || chairBackCorrectionApplied)
		{
			return;
		}
		CacheSeatedBones();
		if (!seatAdjustSpine || !seatAdjustNeck)
		{
			return;
		}
		float num = BackrestOverlap(seat);
		if (!(num <= 0.001f))
		{
			chairBackSpinePosition = seatAdjustSpine.localPosition;
			chairBackSpineRotation = seatAdjustSpine.localRotation;
			chairBackNeckRotation = seatAdjustNeck.localRotation;
			Quaternion rotation = seatAdjustNeck.rotation;
			Vector3 chairForward = seat.ChairForward;
			float x = Mathf.Max(0.2f, seatAdjustNeck.position.y - seatAdjustSpine.position.y);
			float angle = Mathf.Min(22f, Mathf.Atan2(num, x) * 57.29578f);
			seatAdjustSpine.rotation = Quaternion.AngleAxis(angle, Vector3.Cross(Vector3.up, chairForward)) * seatAdjustSpine.rotation;
			float num2 = BackrestOverlap(seat);
			if (num2 > 0f)
			{
				seatAdjustSpine.position += chairForward * num2;
			}
			seatAdjustNeck.rotation = rotation;
			chairBackCorrectionApplied = true;
		}
	}

	private float BackrestOverlap(AudienceSeat seat)
	{
		Vector3 position = seatAdjustSpine.position;
		Vector3 position2 = seatAdjustNeck.position;
		if (position.y > seat.BackrestHigh || position2.y < seat.BackrestLow)
		{
			return 0f;
		}
		Vector3 point = Vector3.Lerp(position, position2, Mathf.InverseLerp(position.y, position2.y, seat.BackrestLow));
		Vector3 point2 = Vector3.Lerp(position, position2, Mathf.InverseLerp(position.y, position2.y, seat.BackrestHigh));
		Plane backrest = seat.Backrest;
		float num = Mathf.Min(backrest.GetDistanceToPoint(point), backrest.GetDistanceToPoint(point2));
		return Mathf.Max(0f, 0.075f - num) / Vector3.Dot(backrest.normal, seat.ChairForward);
	}

	private void RestoreChairBackCorrection()
	{
		if (chairBackCorrectionApplied)
		{
			seatAdjustSpine.localPosition = chairBackSpinePosition;
			seatAdjustSpine.localRotation = chairBackSpineRotation;
			seatAdjustNeck.localRotation = chairBackNeckRotation;
			chairBackCorrectionApplied = false;
		}
	}

	private void CacheSeatedBones()
	{
		if (seatAdjustArms != null)
		{
			return;
		}
		seatAdjustArms = new SeatAdjustArm[2]
		{
			new SeatAdjustArm(),
			new SeatAdjustArm()
		};
		Transform[] componentsInChildren = GetComponentsInChildren<Transform>();
		foreach (Transform transform in componentsInChildren)
		{
			if (transform.name == "pelvis")
			{
				seatAdjustPelvis = transform;
			}
			else if (transform.name == "spine_01")
			{
				seatAdjustSpine = transform;
			}
			else if (transform.name == "spine_03")
			{
				engagementChest = transform;
			}
			else if (transform.name == "neck_01")
			{
				seatAdjustNeck = transform;
			}
			for (int j = 0; j < 2; j++)
			{
				string text = ((j == 0) ? "l" : "r");
				if (transform.name == "upperarm_" + text)
				{
					seatAdjustArms[j].upper = transform;
				}
				else if (transform.name == "lowerarm_" + text)
				{
					seatAdjustArms[j].lower = transform;
				}
				else if (transform.name == "hand_" + text)
				{
					seatAdjustArms[j].hand = transform;
				}
			}
		}
	}

	private void CaptureSeatedHands()
	{
		SeatAdjustArm[] array = seatAdjustArms;
		foreach (SeatAdjustArm seatAdjustArm in array)
		{
			if ((bool)seatAdjustArm.hand)
			{
				seatAdjustArm.position = seatAdjustArm.hand.position;
				seatAdjustArm.rotation = seatAdjustArm.hand.rotation;
			}
		}
	}

	private void RestoreSeatedHandTargets()
	{
		SeatAdjustArm[] array = seatAdjustArms;
		foreach (SeatAdjustArm seatAdjustArm in array)
		{
			if (!seatAdjustArm.upper || !seatAdjustArm.lower || !seatAdjustArm.hand)
			{
				continue;
			}
			Vector3 position = seatAdjustArm.upper.position;
			float num = Vector3.Distance(position, seatAdjustArm.lower.position);
			float num2 = Vector3.Distance(seatAdjustArm.lower.position, seatAdjustArm.hand.position);
			Vector3 vector = seatAdjustArm.position - position;
			if (!(vector.sqrMagnitude < 1E-06f) && !(num < 0.001f) && !(num2 < 0.001f))
			{
				Vector3 normalized = vector.normalized;
				float num3 = Mathf.Clamp(vector.magnitude, Mathf.Abs(num - num2) + 0.001f, (num + num2) * 0.999f);
				Vector3 vector2 = Vector3.ProjectOnPlane(seatAdjustArm.lower.position - position, normalized);
				if (vector2.sqrMagnitude < 1E-06f)
				{
					vector2 = Vector3.ProjectOnPlane(-transform.up, normalized);
				}
				float num4 = (num * num - num2 * num2 + num3 * num3) / (2f * num3);
				Vector3 vector3 = position + normalized * num4 + vector2.normalized * Mathf.Sqrt(Mathf.Max(0f, num * num - num4 * num4));
				seatAdjustArm.upper.rotation = Quaternion.FromToRotation(seatAdjustArm.lower.position - position, vector3 - position) * seatAdjustArm.upper.rotation;
				seatAdjustArm.lower.rotation = Quaternion.FromToRotation(seatAdjustArm.hand.position - seatAdjustArm.lower.position, position + normalized * num3 - seatAdjustArm.lower.position) * seatAdjustArm.lower.rotation;
				seatAdjustArm.hand.rotation = seatAdjustArm.rotation;
			}
		}
	}

	private void ApplyEngagementLean(float delta)
	{
		if (!presentationMotionLimits || !mixer.IsValid() || engagementLeanApplied)
		{
			return;
		}
		float num = 0f;
		foreach (Voice voice in voices)
		{
			if (voice.variation.StartsWith("ACT_", StringComparison.Ordinal) || voice.variation.StartsWith("AP_", StringComparison.Ordinal))
			{
				num += mixer.GetInputWeight(voice.port);
			}
		}
		float num2 = ((questionTurn || ownsSeatFacing) ? 0f : engagementLeanTarget);
		engagementLean = Mathf.Lerp(engagementLean, num2, 1f - Mathf.Exp((0f - delta) / ((num2 > engagementLean) ? 1.35f : 0.9f)));
		float num3 = engagementLean * (1f - Mathf.Clamp01(num));
		if (num3 < 0.02f)
		{
			return;
		}
		CacheSeatedBones();
		if (!seatAdjustSpine || !engagementChest || !seatAdjustNeck)
		{
			return;
		}
		leanSpineRest = seatAdjustSpine.localRotation;
		leanChestRest = engagementChest.localRotation;
		leanNeckRest = seatAdjustNeck.localRotation;
		SeatAdjustArm[] array = seatAdjustArms;
		foreach (SeatAdjustArm seatAdjustArm in array)
		{
			if ((bool)seatAdjustArm.upper && (bool)seatAdjustArm.lower && (bool)seatAdjustArm.hand)
			{
				seatAdjustArm.upperRest = seatAdjustArm.upper.localRotation;
				seatAdjustArm.lowerRest = seatAdjustArm.lower.localRotation;
				seatAdjustArm.handRest = seatAdjustArm.hand.localRotation;
			}
		}
		CaptureSeatedHands();
		Quaternion rotation = seatAdjustNeck.rotation;
		seatAdjustSpine.rotation = Quaternion.AngleAxis(num3 * 0.7f, transform.right) * seatAdjustSpine.rotation;
		engagementChest.rotation = Quaternion.AngleAxis(num3 * 0.3f, transform.right) * engagementChest.rotation;
		seatAdjustNeck.rotation = Quaternion.Slerp(seatAdjustNeck.rotation, rotation, 0.85f);
		RestoreSeatedHandTargets();
		engagementLeanApplied = true;
	}

	private void RestoreEngagementLean()
	{
		if (!engagementLeanApplied)
		{
			return;
		}
		seatAdjustSpine.localRotation = leanSpineRest;
		engagementChest.localRotation = leanChestRest;
		seatAdjustNeck.localRotation = leanNeckRest;
		SeatAdjustArm[] array = seatAdjustArms;
		foreach (SeatAdjustArm seatAdjustArm in array)
		{
			if ((bool)seatAdjustArm.upper && (bool)seatAdjustArm.lower && (bool)seatAdjustArm.hand)
			{
				seatAdjustArm.upper.localRotation = seatAdjustArm.upperRest;
				seatAdjustArm.lower.localRotation = seatAdjustArm.lowerRest;
				seatAdjustArm.hand.localRotation = seatAdjustArm.handRest;
			}
		}
		engagementLeanApplied = false;
	}

	public void ApplyPropPoses()
	{
		RestoreNativeFacePose();
		UpdateAmbientListeningFace();
		ApplyListeningPostureFace();
		ApplyPositiveSmile();
		ApplyFaceReaction();
		ApplyEyelids();
		UpdateQuestionSpeechCue();
		ApplySeatAdjustPose();
		if (!seatAssignment)
		{
			seatAssignment = GetComponent<AudienceSeatAssignment>();
		}
		AudienceSeat audienceSeat = (seatAssignment ? seatAssignment.Seat : null);
		KeepTorsoInFrontOfChair(audienceSeat);
		UpdateGestureAudio();
		ApplyPhotoFacingPose();
		AimPhotoPhoneAtSlide();
		ApplyDeviceGrip();
		UpdatePhotoShutter();
		UpdateBoredSigh();
		UpdateReactionAudio();
		UpdateConversationAudio();
		UpdateNoteTakingProps(audienceSeat);
		Transform transform = (((bool)audienceSeat && audienceSeat.HasLaptop) ? audienceSeat.laptopAnchor : null);
		float num = 0f;
		if ((bool)transform && mixer.IsValid())
		{
			foreach (Voice voice in voices)
			{
				if (IsTyping(voice.variation))
				{
					num += mixer.GetInputWeight(voice.port);
				}
			}
		}
		UpdateTypingAudio(transform, num);
		if (!(num <= 0f))
		{
			if (typingPose == null)
			{
				typingPose = new AudienceTypingPose(base.transform);
			}
			typingPose.Apply(transform, num);
		}
	}

	private void UpdateGestureAudio()
	{
		if (!Application.isPlaying || target == null)
		{
			return;
		}
		UpdateApprovedGestureAudio();
		if (target.variation == "EM_07.closed_posture_negative")
		{
			UpdateFoldedArmCloth();
		}
		else
		{
			if (target.gestureAudioPlayed)
			{
				return;
			}
			if (target.variation == "QS_01.raise_hand_question")
			{
				UpdateHandRaiseCloth();
				return;
			}
			bool flag = AudienceAnimationCatalog.IsYawn(target.variation);
			if (questionTurn)
			{
				return;
			}
			switch (target.variation)
			{
			case "ACT_05.seatadjust":
			case "ACT_06.smallstretch":
			case "ACT_04.drowsynod":
			case "ACT_12.yawn_01":
			case "ACT_12.yawn_02":
			{
				if (target.returningFromOneShot || targetWeight <= 0f || mixer.GetInputWeight(target.port) < targetWeight * 0.35f || (studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)))
				{
					break;
				}
				string variation = target.variation;
				if (1 == 0)
				{
				}
				float num;
				switch (variation)
				{
				case "ACT_05.seatadjust":
					num = 0.91f;
					break;
				case "ACT_06.smallstretch":
					num = 1.15f;
					break;
				case "ACT_12.yawn_01":
				case "ACT_12.yawn_02":
					num = YawnAudioCueTime(target.variation);
					break;
				default:
					num = 1.35f;
					break;
				}
				if (1 == 0)
				{
				}
				float num2 = num;
				double time = target.playable.GetTime();
				bool flag2 = flag || target.variation == "ACT_04.drowsynod";
				if (time < (double)num2 || (!flag2 && (bool)gestureAudio && gestureAudio.isPlaying))
				{
					break;
				}
				target.gestureAudioPlayed = true;
				if (!flag && time >= (double)(num2 + 0.3f))
				{
					break;
				}
				if (flag2)
				{
					if (audienceSpeechTurn)
					{
						break;
					}
					BackchannelVocalCue backchannelVocalCue = (flag ? BackchannelVocalCue.Yawn : BackchannelVocalCue.DrowsyBreath);
					if (target.vocalCue == BackchannelVocalCue.Legacy || target.vocalCue == backchannelVocalCue)
					{
						bool flag3 = flag && (bool)drowsyYawnClip;
						float volume;
						if (flag3)
						{
							volume = ((target.variation == "ACT_12.yawn_01") ? 0.045f : 0.062f);
						}
						else
						{
							volume = 0.38f;
						}
						if (PlayVocalReaction(flag3 ? drowsyYawnClip : drowsyBreathClip, volume, target.variation, target.vocalRequestId ?? target.studyRequestId, flag, useAudibleOnset: true) & flag3)
						{
							lastSighScene = gameObject.scene.handle;
							nextRoomSighTime = Mathf.Max(nextRoomSighTime, Time.unscaledTime + 6f);
						}
					}
				}
				else if (target.variation == "ACT_05.seatadjust")
				{
					Vector3 position = (seatAdjustPelvis ? seatAdjustPelvis.position : (transform.position + Vector3.up * 0.6f));
					PlayGestureAudio(seatAdjustClip, 0.065f, position);
				}
				else
				{
					PlayGestureAudio(smallStretchClip, 0.035f, transform.position + Vector3.up * 0.9f);
				}
				break;
			}
			}
		}
	}

	private void UpdateApprovedGestureAudio()
	{
		if (!presentationMotionLimits || questionTurn || questionPaused || audienceSpeechTurn || target.returningFromOneShot || !mixer.IsValid() || mixer.GetInputWeight(target.port) < 0.28f || (studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)))
		{
			return;
		}
		if (study != null && (study != approvedAudioStudy || study.Round != approvedAudioRound))
		{
			approvedAudioStudy = study;
			approvedAudioRound = study.Round;
			nextRoomPenClick = (nextRoomThroatClear = 0f);
		}
		double time = target.playable.GetTime();
		float unscaledTime = Time.unscaledTime;
		if (target.variation == "RX_08.pen_rest_lean_back" && !target.gestureExitAudioPlayed && time >= 2.1)
		{
			target.gestureExitAudioPlayed = true;
			if (time < 2.42 && (!gestureAudio || !gestureAudio.isPlaying))
			{
				PlayGestureAudio(chairCreakClip, 0.05f, transform.position + transform.up * 0.5f);
			}
		}
		if (target.variation == "ACT_09.note_taking" && !target.gestureExitAudioPlayed && time >= 0.65)
		{
			target.gestureExitAudioPlayed = true;
			if (time < 0.95 && unscaledTime >= nextRoomPenClick && (!gestureAudio || !gestureAudio.isPlaying))
			{
				nextRoomPenClick = unscaledTime + 28f;
				PlayGestureAudio(penClickClip, 0.032f, transform.position + transform.up * 0.78f);
			}
		}
		bool flag = (bool)interjectionAhClip && (study?.Condition != "A" || study.IsPresenterInLiveSpeechPause);
		string variation = target.variation;
		if (1 == 0)
		{
		}
		(AudioClip, float, float, bool) tuple;
		switch (variation)
		{
		case "RX_08.pen_rest_lean_back":
			tuple = (penRestClip, 1.58f, 0.065f, true);
			break;
		case "DX_04.cheek_slump":
			tuple = (elbowContactClip, 2.38f, 0.06f, true);
			break;
		case "DX_01.watch_check":
			tuple = (sleeveClip, 0.75f, 0.044f, true);
			break;
		case "DX_06.look_around":
			tuple = (sleeveClip, 0.95f, 0.037f, true);
			break;
		case "RX_09.neighbor_glance_l":
		case "RX_09.neighbor_glance_r":
			tuple = (neighborWhisperClip, 1.5f, 0.024f, false);
			break;
		case "RX_04.tension_release":
			tuple = (nasalReleaseClip, 1.14f, 0.02f, false);
			break;
		case "RX_05.almost_interject":
			tuple = ((!flag) ? (interjectionBreathClip, 0.56f, 0.023f, false) : (interjectionAhClip, 0.96f, 0.032f, false));
			break;
		default:
			tuple = (null, 0f, 0f, false);
			break;
		}
		if (1 == 0)
		{
		}
		var (audioClip, num, volume, flag2) = tuple;
		if (target.variation == "ACT_05.seatadjust" && (bool)throatClearClip && !target.gestureExitAudioPlayed && time >= 1.3)
		{
			target.gestureExitAudioPlayed = true;
			if (time < 1.65 && unscaledTime >= nextRoomThroatClear && (study?.Condition != "A" || study.IsPresenterInLiveSpeechPause) && PlayVocalReaction(throatClearClip, 0.035f, target.variation, target.studyRequestId, replaceCurrent: false, useAudibleOnset: true))
			{
				nextRoomThroatClear = unscaledTime + 50f;
			}
		}
		if (!audioClip || target.gestureAudioPlayed || time < (double)num)
		{
			return;
		}
		target.gestureAudioPlayed = true;
		if (time >= (double)(num + 0.32f))
		{
			return;
		}
		if (flag2)
		{
			if (!gestureAudio || !gestureAudio.isPlaying)
			{
				PlayGestureAudio(audioClip, volume, transform.position + transform.up * 0.76f + transform.forward * 0.22f);
			}
		}
		else
		{
			PlayVocalReaction(audioClip, volume, target.variation, target.studyRequestId, replaceCurrent: false, useAudibleOnset: true);
		}
	}

	private void UpdateFoldedArmCloth()
	{
		Vector2 poseHoldRange = target.poseHoldRange;
		if (poseHoldRange.y <= poseHoldRange.x || questionTurn || questionPaused || audienceSpeechTurn || (studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)) || mixer.GetInputWeight(target.port) < 0.35f)
		{
			return;
		}
		bool flag = target.poseExiting && target.playable.GetSpeed() > 0.0;
		bool num;
		if (!flag)
		{
			if (target.poseExiting)
			{
				return;
			}
			num = target.gestureAudioPlayed;
		}
		else
		{
			num = target.gestureExitAudioPlayed;
		}
		if (num)
		{
			return;
		}
		double time = target.playable.GetTime();
		float num2 = (flag ? (poseHoldRange.y + 0.13f) : poseHoldRange.x);
		if (!(time < (double)num2) && !(time > (double)(num2 + 0.24f)) && (!gestureAudio || !gestureAudio.isPlaying))
		{
			if (flag)
			{
				target.gestureExitAudioPlayed = true;
			}
			else
			{
				target.gestureAudioPlayed = true;
			}
			CacheSeatedBones();
			Transform hand = seatAdjustArms[(gender == AudienceGender.Female) ? 1u : 0u].hand;
			PlayGestureAudio(seatAdjustClip, 0.028f, hand ? hand.position : (transform.position + Vector3.up));
		}
	}

	private float YawnAudioCueTime(string variation)
	{
		bool flag = variation == "ACT_12.yawn_01";
		int num;
		if (gender != AudienceGender.Female)
		{
			num = (flag ? 22 : 19);
		}
		else
		{
			num = (flag ? 16 : 14);
		}
		return (float)num / 30f - 0.02f;
	}

	private void UpdateHandRaiseCloth()
	{
		if (!handRaiseClothClip || !questionTurn || !questionGestureStarted || questionPaused)
		{
			return;
		}
		IPresentationClock presentationClock = studyClock;
		if ((presentationClock != null && presentationClock.IsPaused) || mixer.GetInputWeight(target.port) < 0.2f || gestureFadeRemaining > 0f || ((bool)gestureAudio && gestureAudio.isPlaying))
		{
			return;
		}
		Vector3 position = base.transform.position;
		Vector3 up = base.transform.up;
		for (int i = 0; i < questionHands.Length; i++)
		{
			Transform transform = questionHands[i];
			if ((bool)transform && !(Vector3.Dot(transform.position - position, up) - questionHandStart[i] < 0.035f))
			{
				target.gestureAudioPlayed = true;
				PlayGestureAudio(handRaiseClothClip, 0.22f, transform.position);
				break;
			}
		}
	}

	private void PlayGestureAudio(AudioClip clip, float volume, Vector3 position)
	{
		if ((bool)clip && !(gestureFadeRemaining > 0f))
		{
			gestureAudio = GetOrCreateAudienceEmitter(gestureAudio, "Quiet Audience Gesture");
			gestureAudio.minDistance = 1.25f;
			gestureAudio.maxDistance = 12f;
			gestureAudio.transform.position = position;
			gestureAudio.clip = clip;
			gestureAudioDuringQuestion = target.variation == "QS_01.raise_hand_question";
			gestureVolume = volume;
			gestureAudio.volume = 0f;
			gestureAudio.Play();
			RecordAudienceAudio(clip, target.variation, target.studyRequestId, volume);
		}
	}

	private void FadeOutGestureAudio()
	{
		if ((bool)gestureAudio && gestureAudio.isPlaying && !(gestureFadeRemaining > 0f))
		{
			gestureInterruptVolume = gestureAudio.volume;
			gestureFadeRemaining = 0.12f;
		}
	}

	private void UpdateGestureAudioFade()
	{
		if (!gestureAudio || !gestureAudio.isPlaying)
		{
			gestureFadeRemaining = 0f;
			return;
		}
		AudioClip clip = gestureAudio.clip;
		float num = (float)gestureAudio.timeSamples / (float)clip.frequency;
		float num2 = Mathf.SmoothStep(0f, 1f, (clip.length - num) / Mathf.Min(0.1f, clip.length * 0.4f));
		if (gestureFadeRemaining > 0f)
		{
			gestureFadeRemaining = Mathf.Max(0f, gestureFadeRemaining - Time.unscaledDeltaTime);
			float num3 = Mathf.SmoothStep(0f, 1f, gestureFadeRemaining / 0.12f);
			gestureAudio.volume = Mathf.Min(gestureInterruptVolume * num3, gestureVolume * num2);
			if (gestureFadeRemaining <= 0f)
			{
				gestureAudio.Stop();
			}
		}
		else
		{
			float num4 = Mathf.SmoothStep(0f, 1f, num / Mathf.Min(0.04f, clip.length * 0.25f));
			gestureAudio.volume = gestureVolume * num4 * num2;
		}
	}

	private void UpdateNoteTakingProps(AudienceSeat seat)
	{
		if (!seat || !seat.laptopAnchor || !seat.HasNotebook)
		{
			noteTakingProps?.Hide();
			StopNoteAudio();
			return;
		}
		if (noteTakingProps == null)
		{
			noteTakingProps = new AudienceNoteTakingProps(transform);
		}
		float num = 0f;
		float num2 = 0f;
		Voice voice = null;
		if (mixer.IsValid())
		{
			foreach (Voice voice2 in voices)
			{
				if ((voice2.variation == "ACT_09.note_taking" || IsPenReview(voice2.variation)) && mixer.GetInputWeight(voice2.port) > num)
				{
					voice = voice2;
					num = mixer.GetInputWeight(voice2.port);
					num2 = (float)voice2.playable.GetTime();
				}
			}
		}
		double num3 = ((target?.variation == "RX_07.underline") ? target.playable.GetTime() : (-1.0));
		bool flag = num3 >= 2.7 && num3 <= 3.25;
		bool flag2 = num3 >= 3.75 && num3 <= 4.25;
		bool flag3 = flag | flag2;
		bool flag4 = (pausedNoteVoice != null && voice == pausedNoteVoice) || IsPenReview(target?.variation) || (suspendedRecording != null && target == suspendedRecording);
		bool checkingEarlierLine = voice?.variation == AudienceAnimationCatalog.PenEvidenceReview;
		if (flag4 && !checkingEarlierLine && suspendedRecording?.variation == "ACT_09.note_taking")
		{
			num2 = (float)suspendedRecording.playable.GetTime();
		}
		float penLift;
		if (flag3)
		{
			penLift = 0f;
		}
		else if (checkingEarlierLine)
		{
			// Keep the tip on the marked line while looking up. Lift on the trips between lines.
			penLift = 0.016f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.45f, .85f, num2))
				* Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(1.6f, 1.85f, num2))
				+ 0.012f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(5f, 5.3f, num2))
				* Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(5.5f, 5.9f, num2));
		}
		else
		{
			penLift = (flag4 ? 0.012f : AuthoredPenLift(voice, num2));
		}
		noteTakingProps.Update(seat, num, num2, penLift);
		bool flag5 = voice == null || voice.poseHoldRange.y <= voice.poseHoldRange.x || (!voice.poseExiting && num2 >= voice.poseHoldRange.x);
		bool authoredWriting = checkingEarlierLine && (num2 < .45f || num2 >= 5.9f);
		UpdateNoteAudio(num, flag5 && (!flag4 || authoredWriting));
		if (flag3 && Application.isPlaying && !target.returningFromOneShot && num > 0.35f && !questionTurn && !questionPaused && !audienceSpeechTurn && (studyClock == null || (studyClock.IsRunning && !studyClock.IsPaused)))
		{
			if (flag && !target.gestureAudioPlayed)
			{
				target.gestureAudioPlayed = true;
				if (!gestureAudio || !gestureAudio.isPlaying)
				{
					PlayGestureAudio(underlineFirstClip, 0.022f, noteTakingProps.WritingPosition);
				}
			}
			else if (flag2 && !target.gestureExitAudioPlayed)
			{
				target.gestureExitAudioPlayed = true;
				if (!gestureAudio || !gestureAudio.isPlaying)
				{
					PlayGestureAudio(underlineSecondClip, 0.022f, noteTakingProps.WritingPosition);
				}
			}
		}
		if (!flag4 && voice != null && voice == target && !voice.poseExiting && voice.poseHoldRange.y > voice.poseHoldRange.x)
		{
			UpdateNotePageTurn(voice, num2, num, penLift);
		}
	}

	private float AuthoredPenLift(Voice note, float elapsed)
	{
		if (note == null || note.poseHoldRange.y <= note.poseHoldRange.x)
		{
			return 0f;
		}
		float num = elapsed - note.poseHoldRange.x;
		if (num < 0f || note.poseExiting)
		{
			return 0f;
		}
		bool flag = gender == AudienceGender.Female;
		float num2 = (flag ? 0.5f : 0.6f);
		float num3;
		if (num < (flag ? 2.9f : 3.8f))
		{
			num3 = (flag ? 2.4f : 3.2f);
		}
		else if (num < (flag ? 6.4f : 6.6f))
		{
			num3 = (flag ? 5.9f : 6f);
		}
		else
		{
			num3 = (flag ? 8.2f : 9.4f);
		}
		if (num >= num3)
		{
			return 0.011f * Mathf.Sin(MathF.PI * Mathf.Clamp01((num - num3) / num2));
		}
		float num4 = Mathf.Repeat(num, flag ? 0.75f : 0.9f) / (flag ? 0.75f : 0.9f);
		return (num4 <= 0.85f) ? 0f : (0.0035f * Mathf.Sin(MathF.PI * (num4 - 0.85f) / 0.15f));
	}

	private void UpdateNotePageTurn(Voice note, float elapsed, float weight, float penLift)
	{
		if (Application.isPlaying && (bool)notePageTurnClip && !questionTurn && !questionPaused && !audienceSpeechTurn && (studyClock == null || (studyClock.IsRunning && !studyClock.IsPaused)) && !note.gestureAudioPlayed && !(note.noteAge < 12f) && !(remaining < 0.1f) && !(weight < 0.65f) && !(penLift < 0.005f) && (!gestureAudio || !gestureAudio.isPlaying))
		{
			float num = elapsed - note.poseHoldRange.x;
			if (!(num > ((gender == AudienceGender.Female) ? 2.9f : 3.8f)))
			{
				note.gestureAudioPlayed = true;
				PlayGestureAudio(notePageTurnClip, 0.045f, noteTakingProps.WritingPosition);
			}
		}
	}

	private void UpdateNoteAudio(float weight, bool penInWritingLoop)
	{
		noteAudioInGesture = target?.variation == "ACT_09.note_taking" && weight > 0.08f && !questionTurn && !questionPaused && (studyClock == null || (studyClock.IsRunning && !studyClock.IsPaused));
		if (!noteAudioInGesture)
		{
			StopNoteAudio();
			return;
		}
		bool flag = noteTakingProps.IsWriting & penInWritingLoop;
		noteAudioTargetVolume = (flag ? (0.08f * Mathf.InverseLerp(0.55f, 0.95f, weight)) : 0f);
		if (flag && !noteAudioStarted)
		{
			if (!noteClip)
			{
				noteClip = Resources.Load<AudioClip>("Study/Audio/NoteWriting");
			}
			if (!noteClip)
			{
				return;
			}
			if (!Application.isPlaying)
			{
				noteAudioStarted = true;
				PreviewActionAudio?.Invoke(this, "Study/Audio/NoteWriting", noteClip);
				return;
			}
			noteAudio = PrepareActionAudio(noteAudio, noteClip, "Quiet Note Writing", noteTakingProps.WritingPosition);
			noteAudio.minDistance = 0.6f;
			noteAudio.maxDistance = 5f;
			noteAudio.pitch = Mathf.Lerp(0.96f, 1.04f, (float)noteAudio.timeSamples / (float)noteClip.samples);
			noteAudio.Play();
			noteAudioStarted = true;
			playingNoteAudio.Add(this);
			noteAudioRequestId = target.studyRequestId;
			noteAudioOutputPending = study != null;
			RecordAudienceAudio(noteClip, "ACT_09.note_taking", noteAudioRequestId, 0.08f);
		}
		if (noteAudioStarted && (bool)noteAudio)
		{
			noteAudio.transform.position = noteTakingProps.WritingPosition;
		}
	}

	private void UpdateNoteAudioFade(float deltaTime)
	{
		if (!noteAudioStarted || !noteAudio)
		{
			return;
		}
		int num = 0;
		foreach (AudienceAnimationPlayer item in playingNoteAudio)
		{
			if (item.gameObject.scene == gameObject.scene && item.noteAudioTargetVolume > 0f)
			{
				num++;
			}
		}
		float num2 = noteAudioTargetVolume / Mathf.Sqrt(Mathf.Max(1, num));
		float num3 = ((num2 > noteAudio.volume) ? 0.14f : 0.09f);
		float t = 1f - Mathf.Exp(-4.6f * deltaTime / num3);
		noteAudio.volume = Mathf.Lerp(noteAudio.volume, num2, t);
		if (noteAudioOutputPending && noteAudio.isPlaying && !AudioListener.pause &&
		    AudioListener.volume > 0.001f && noteAudio.volume > 0.003f)
		{
			noteAudio.GetOutputData(vocalOutput, 0);
			float peak = OutputPeak();
			if (peak > 0.001f)
			{
				noteAudioOutputPending = false;
				RecordAudienceAudio(noteClip, "ACT_09.note_taking", noteAudioRequestId, peak, "audio_output");
			}
		}
		if (!noteAudioInGesture && num2 == 0f && noteAudio.volume < 0.0001f)
		{
			noteAudio.volume = 0f;
			StopActionAudio(noteAudio, "Study/Audio/NoteWriting", ref noteAudioStarted);
			playingNoteAudio.Remove(this);
		}
	}

	private void StopNoteAudio()
	{
		noteAudioInGesture = false;
		noteAudioTargetVolume = 0f;
		if (!Application.isPlaying)
		{
			StopActionAudio(noteAudio, "Study/Audio/NoteWriting", ref noteAudioStarted);
		}
	}

	public void ApplyAudienceState(float engagement, float clarity, float valence = 0f)
	{
		if (!presentationMotionLimits)
		{
			return;
		}
		if (!float.IsNaN(engagement) && !float.IsInfinity(engagement))
		{
			engagementLeanTarget = Mathf.SmoothStep(0f, 8f, Mathf.InverseLerp(0.4f, 1f, engagement));
		}
		bool flag = study?.Condition == "A";
		highUnderstandingAndInterest = clarity >= (flag ? 0.32f : 0.39f) && engagement >= (flag ? (-0.05f) : 0.32f);
		followingWithCriticalAppraisal = engagement >= 0.1f && clarity >= 0.05f && valence <= -0.1f;
		engagedButConfused = clarity <= -0.3f && engagement >= 0.2f;
		lowUnderstandingAndInterest = engagement <= -0.55f && clarity <= -0.55f;
		lowEngagementSamples = ((engagement <= -0.34f) ? Mathf.Min(2, lowEngagementSamples + 1) : 0);
		if (study?.Condition == "A" && studyClock != null)
		{
			if (lowEngagementSamples == 0)
			{
				lowEngagementSince = -1.0;
			}
			else if (lowEngagementSince < 0.0)
			{
				lowEngagementSince = studyClock.ElapsedSeconds;
			}
		}
		bool flag2 = valence <= -0.3f || (engagement <= -0.32f && clarity <= -0.35f);
		negativeEvaluationSamples = (flag2 ? Mathf.Min(2, negativeEvaluationSamples + 1) : 0);
		bool flag3 = engagement <= -0.24f && valence <= -0.045f;
		closedPostureEvaluationSamples = (flag3 ? Mathf.Min(2, closedPostureEvaluationSamples + 1) : 0);
	}

	private void UpdateBoredSigh()
	{
		if (!Application.isPlaying || questionTurn || questionPaused || audienceSpeechTurn || (studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused || studyClock.ElapsedSeconds < 45.0)) || (study?.Condition == "A" && (studyClock == null || lowEngagementSince < 0.0 || studyClock.ElapsedSeconds - lowEngagementSince < 8.0)) || lowEngagementSamples < 2 || target == null || target.vocalCue != BackchannelVocalCue.Legacy || target.sighConsidered)
		{
			return;
		}
		switch (target.variation)
		{
		case "EM_07.disengaged_negative":
		case "EM_07.gaze_withdrawal_negative":
		case "CT_07.low_response_flat":
			if (!(mixer.GetInputWeight(target.port) < 0.55f))
			{
				target.sighConsidered = true;
				PlayBoredSigh(target.studyRequestId);
			}
			break;
		}
	}

	private void PlayBoredSigh(string requestId)
	{
		int num = gameObject.scene.handle;
		float unscaledTime = Time.unscaledTime;
		if ((num == lastSighScene && unscaledTime < nextRoomSighTime) || unscaledTime < nextSighTime)
		{
			RecordAudienceAudio(boredSighClip, target.variation, requestId, 0f, "audio_suppressed", (unscaledTime < nextSighTime) ? "listener_audio_cooldown" : "room_audio_cooldown");
		}
		else if (PlayVocalReaction(boredSighClip, 0.054f, target.variation, requestId))
		{
			nextSighTime = unscaledTime + 65f;
			lastSighScene = num;
			nextRoomSighTime = unscaledTime + 35f;
		}
	}

	private void UpdateReactionAudio()
	{
		UpdatePendingComprehension();
		if (!Application.isPlaying || !presentationMotionLimits || questionTurn || questionPaused || audienceSpeechTurn || (studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)))
		{
			return;
		}
		float faceVocalOnset = study?.Condition == "A" && IsLiveSpeechVocal(faceVocalCue, faceVariation) ? .08f : .2f;
		if (faceVariation != null && faceAge >= faceVocalOnset)
		{
			BackchannelVocalCue backchannelVocalCue = faceVocalCue;
			if (!WaitingForAppraisalPause(backchannelVocalCue, faceVariation, faceRequestId))
			{
				switch (backchannelVocalCue)
				{
				case BackchannelVocalCue.SkepticalHum:
					PlaySkepticalHum(faceVariation, faceRequestId);
					break;
				case BackchannelVocalCue.Confusion:
					PlayConfusionReaction(faceVariation, faceRequestId, backchannelVocalCue);
					break;
				case BackchannelVocalCue.Realization:
					if ((bool)realizationClip)
					{
						PlayQuietBackchannel(realizationClip, 0.032f, ref nextComprehensionAudioTime, faceVariation, faceRequestId, backchannelVocalCue);
					}
					break;
				}
				faceVocalCue = BackchannelVocalCue.Silent;
			}
		}
		if (target == null || target.reactionAudioConsidered)
		{
			return;
		}
		if (target.vocalCue != BackchannelVocalCue.Legacy)
		{
			UpdatePlannedReactionAudio();
			return;
		}
		bool flag = target.recoveryAudioCueTime > 0f;
		if (flag && !RecoveryAudioCueReached())
		{
			return;
		}
		bool flag2 = study?.Condition == "A";
		bool flag3 = target.variation == "CT_01.comprehension_nod";
		if ((study != null) & flag3)
		{
			target.reactionAudioConsidered = true;
		}
		else
		{
			if (target.shortNodDuration > 0f && UnderstandingNodPitch < 2f)
			{
				return;
			}
			int num;
			if (!flag3)
			{
				if (study == null)
				{
					string variation = target.variation;
					num = ((variation == "EM_01.soft_approval_nod" || variation == "AL_01.agreement_nod") ? 1 : 0);
				}
				else
				{
					num = 0;
				}
			}
			else
			{
				num = 1;
			}
			bool flag4 = (byte)num != 0;
			bool flag5 = IsConfusionGesture(target.variation);
			bool flag6 = IsSlideCheck(target.variation);
			bool flag7 = flag2 && target.variation == "EM_05.cold_monitoring";
			bool flag8 = target.quietDiscomfortCue > 0f;
			bool flag9 = IsThinkingPose(target.variation);
			if ((flag6 && (target.returningFromOneShot || target.playable.GetTime() < (double)SlideCheckAudioCueTime(target.variation))) || (flag9 && (target.returningFromOneShot || target.playable.GetTime() < 1.5)) || (flag8 && target.playable.GetTime() < (double)target.quietDiscomfortCue))
			{
				return;
			}
			float num2 = mixer.GetInputWeight(target.port);
			if (flag3)
			{
				num2 = Mathf.Max(num2, target.nodGain);
			}
			if ((!flag && !flag4 && !flag5 && !flag6 && !flag8 && !flag7 && !flag9) || targetWeight <= 0f || num2 < 0.55f * targetWeight)
			{
				return;
			}
			target.reactionAudioConsidered = true;
			if (flag)
			{
				PlayQuietBackchannel(comprehensionClip, (study != null) ? 0.085f : 0.016f, ref nextComprehensionAudioTime, target.variation, target.studyRequestId);
			}
			else if (flag4 && study == null && highUnderstandingAndInterest)
			{
				PlayQuietBackchannel(comprehensionClip, 0.026f, ref nextComprehensionAudioTime, target.variation, target.studyRequestId);
			}
			else if (target.variation == "ACT_11.confused_02")
			{
				PlayQuietBackchannel(slideCheckHmClip, 0.16f, ref nextConfusionAudioTime, target.variation, target.studyRequestId);
			}
			else if (flag7)
			{
				PlaySkepticalHum(target.variation, target.studyRequestId);
			}
			else if (flag9)
			{
				PlayQuietBackchannel(slideCheckHmClip, 0.12f, ref nextThinkingAudioTime, target.variation, target.studyRequestId);
			}
			else if (flag8)
			{
				if (target.variation == "EM_07.closed_posture_negative")
				{
					PlayBoredSigh(target.quietDiscomfortRequestId);
				}
				else
				{
					PlayQuietBackchannel(quietDiscomfortClip, QuietDiscomfortVolume, ref nextDiscomfortAudioTime, target.variation, target.quietDiscomfortRequestId);
				}
			}
			else if (flag5 && (flag2 || study?.Condition == "B" || engagedButConfused))
			{
				PlayConfusionReaction(target.variation, target.studyRequestId);
			}
		}
	}

	private void UpdatePlannedReactionAudio()
	{
		BackchannelVocalCue vocalCue = target.vocalCue;
		if (vocalCue == BackchannelVocalCue.Silent || vocalCue == BackchannelVocalCue.Yawn || vocalCue == BackchannelVocalCue.DrowsyBreath || vocalCue == BackchannelVocalCue.Laugh || target.returningFromOneShot || targetWeight <= 0f)
		{
			return;
		}
		string variation = target.variation;
		double time = target.playable.GetTime();
		float num = mixer.GetInputWeight(target.port);
		if (variation == "CT_01.comprehension_nod")
		{
			num = Mathf.Max(num, target.nodGain);
		}
		bool liveSpeechVocal = study?.Condition == "A" && IsLiveSpeechVocal(vocalCue, variation);
		float audibleMotionWeight = liveSpeechVocal || IsSynchronizedAppraisalVocal(vocalCue) ? .25f :
			IsComprehensionVocal(vocalCue) ? (study?.Condition == "A" ? .25f : .35f) : .55f;
		if (num < audibleMotionWeight * targetWeight)
		{
			return;
		}
		if (1 == 0)
		{
		}
		float num2;
		switch (vocalCue)
		{
		case BackchannelVocalCue.Comprehension:
			num2 = target.recoveryAudioCueTime;
			break;
		case BackchannelVocalCue.RecheckHum:
		case BackchannelVocalCue.RecheckBreath:
			num2 = SlideCheckAudioCueTime(variation);
			break;
		case BackchannelVocalCue.ThinkingHum:
			if (variation == "RX_08.pen_rest_lean_back")
			{
				num2 = 2.15f;
			}
			else
			{
				num2 = (AudienceAnimationCatalog.IsReservedEvaluation(variation) ? 0.45f : 1.5f);
			}
			break;
		case BackchannelVocalCue.SkepticalHum:
			num2 = ((variation == "RX_06.small_head_shake") ? 0.55f : 0.25f);
			break;
		case BackchannelVocalCue.QuietCheck:
			num2 = target.quietDiscomfortCue;
			break;
		case BackchannelVocalCue.BoredSigh:
			num2 = Mathf.Max(0.35f, target.quietDiscomfortCue);
			break;
		case BackchannelVocalCue.Approval:
			num2 = 0.25f;
			break;
		case BackchannelVocalCue.EncouragingWait:
			num2 = 0.95f;
			break;
		default:
			num2 = 0f;
			break;
		}
		if (1 == 0)
		{
		}
		float num3 = liveSpeechVocal ? Mathf.Min(num2, .15f) : num2;
		if (time < (double)num3 || (variation == "CT_01.comprehension_nod" && num3 <= 0f && target.shortNodDuration > 0f && !target.authoredNod && UnderstandingNodPitch < 2f) || (!liveSpeechVocal && WaitingForAppraisalPause(vocalCue, variation, target.vocalRequestId)))
		{
			return;
		}
		if (liveSpeechVocal && studyClock != null)
		{
			string block = LiveSpeechVocalBlock(vocalCue, target.vocalRequestId);
			if (CanWaitForVocalPause(block))
				return;
		}
		target.reactionAudioConsidered = true;
		string vocalRequestId = target.vocalRequestId;
		switch (vocalCue)
		{
		case BackchannelVocalCue.Comprehension:
		case BackchannelVocalCue.KeyPointComprehension:
		case BackchannelVocalCue.FollowingComprehension:
		{
			PlayComprehensionVocal(target);
			break;
		}
		case BackchannelVocalCue.Confusion:
			PlayConfusionReaction(variation, vocalRequestId, vocalCue);
			break;
		case BackchannelVocalCue.RecheckHum:
			if (variation == "ACT_11.confused_02" && (bool)risingQuestionClip)
			{
				PlayQuietBackchannel(risingQuestionClip, 0.038f, ref nextConfusionAudioTime, variation, vocalRequestId);
			}
			else
			{
				AudioClip clip = slideCheckHmClip ? slideCheckHmClip : risingQuestionClip;
				PlayQuietBackchannel(clip, slideCheckHmClip ? 0.16f : 0.038f, ref nextConfusionAudioTime, variation, vocalRequestId);
			}
			break;
		case BackchannelVocalCue.SkepticalHum:
			PlaySkepticalHum(variation, vocalRequestId);
			break;
		case BackchannelVocalCue.ThinkingHum:
		{
			AudioClip clip = IsAppraisalVocal(vocalCue, variation) ? reservedEvaluationHumClip : slideCheckHmClip;
			PlayQuietBackchannel(clip ? clip : interjectionBreathClip, clip ? 0.12f : 0.032f,
				ref nextThinkingAudioTime, variation, vocalRequestId, vocalCue);
			break;
		}
		case BackchannelVocalCue.QuietCheck:
			PlayQuietBackchannel(quietDiscomfortClip, QuietDiscomfortVolume, ref nextDiscomfortAudioTime, variation, vocalRequestId, vocalCue);
			break;
		case BackchannelVocalCue.BoredSigh:
			PlayBoredSigh(vocalRequestId);
			break;
		case BackchannelVocalCue.Approval:
			PlayApprovalHum(variation, vocalRequestId);
			break;
		case BackchannelVocalCue.EncouragingWait:
			if ((bool)encouragingClip)
			{
				PlayQuietBackchannel(encouragingClip, 0.042f, ref nextDiscomfortAudioTime, variation, vocalRequestId, vocalCue);
			}
			break;
		case BackchannelVocalCue.RecheckBreath:
		case BackchannelVocalCue.DrowsyBreath:
		case BackchannelVocalCue.Yawn:
		case BackchannelVocalCue.Laugh:
			break;
		}
	}

	private void PlayComprehensionVocal(Voice voice)
	{
		float volume = study != null ? .085f : voice.recoveryAudioCueTime > 0f ? .016f : .026f;
		if (voice.vocalCue == BackchannelVocalCue.FollowingComprehension)
			volume = study?.Condition == "A" ? .085f : .068f;
		PlayQuietBackchannel(comprehensionClip, volume, ref nextComprehensionAudioTime,
			voice.variation, voice.vocalRequestId, voice.vocalCue);
	}

	private void UpdatePendingComprehension()
	{
		if (pendingComprehensionVoice == null) return;
		if (study?.Condition != "A" || studyClock == null || !studyClock.IsRunning || studyClock.IsPaused ||
			questionTurn || questionPaused || audienceSpeechTurn)
		{
			ClearPendingComprehension("audience_speech_or_pause");
			return;
		}
		string block = LiveSpeechVocalBlock(pendingComprehensionVoice.vocalCue, pendingComprehensionVoice.vocalRequestId);
		if (Time.unscaledTimeAsDouble > pendingComprehensionUntil)
		{
			ClearPendingComprehension(block ?? "speech_backchannel_expired");
			return;
		}
		if (block == null)
		{
			var voice = pendingComprehensionVoice;
			pendingComprehensionVoice = null;
			if (voice.vocalCue == BackchannelVocalCue.Approval)
				PlayApprovalHum(voice.variation, voice.vocalRequestId);
			else if (voice.vocalCue == BackchannelVocalCue.SkepticalHum)
				PlaySkepticalHum(voice.variation, voice.vocalRequestId);
			else if (voice.vocalCue == BackchannelVocalCue.Confusion)
				PlayConfusionReaction(voice.variation, voice.vocalRequestId, voice.vocalCue);
			else
				PlayComprehensionVocal(voice);
		}
		else if (!CanWaitForVocalPause(block))
		{
			ClearPendingComprehension(block);
		}
	}

	private void ClearPendingComprehension(string reason)
	{
		if (pendingComprehensionVoice == null) return;
		var voice = pendingComprehensionVoice;
		pendingComprehensionVoice = null;
		RecordAudienceAudio(null, voice.variation, voice.vocalRequestId, 0f, "audio_suppressed", reason);
	}

	private bool RecoveryAudioCueReached()
	{
		return target != null && !target.reactionAudioConsidered && target.recoveryAudioCueTime > 0f && target.playable.GetTime() >= (double)target.recoveryAudioCueTime;
	}

	private float SlideCheckAudioCueTime(string variation)
	{
		float result;
		if (variation == "ACT_11.confused_01")
		{
			result = ((gender == AudienceGender.Female) ? (2f / 3f) : 1f);
		}
		else
		{
			result = 1f;
		}
		return result;
	}

	private void PlaySkepticalHum(string variation, string requestId)
	{
		PlayQuietBackchannel(skepticalHumClip, 0.075f, ref nextCriticalAudioTime, variation, requestId, BackchannelVocalCue.SkepticalHum);
	}

	private void PlayApprovalHum(string variation, string requestId)
	{
		PlayQuietBackchannel(approvalClip, study?.Condition == "A" ? 0.063f : 0.047f, ref nextThinkingAudioTime, variation, requestId, BackchannelVocalCue.Approval);
	}

	private static bool IsAppraisalVocal(BackchannelVocalCue cue, string variation)
	{
		int result;
		switch (cue)
		{
		case BackchannelVocalCue.ThinkingHum:
			result = ((AudienceAnimationCatalog.IsReservedEvaluation(variation) || variation == "RX_08.pen_rest_lean_back") ? 1 : 0);
			break;
		default:
			result = 0;
			break;
		case BackchannelVocalCue.SkepticalHum:
		case BackchannelVocalCue.Approval:
		case BackchannelVocalCue.Realization:
			result = 1;
			break;
		}
		return (byte)result != 0;
	}

	private static bool IsSynchronizedAppraisalVocal(BackchannelVocalCue cue)
	{
		return cue == BackchannelVocalCue.SkepticalHum || cue == BackchannelVocalCue.Approval;
	}

	private static bool IsComprehensionVocal(BackchannelVocalCue cue)
	{
		return cue is BackchannelVocalCue.Comprehension or BackchannelVocalCue.KeyPointComprehension or
			BackchannelVocalCue.FollowingComprehension;
	}

	private static bool IsLiveSpeechVocal(BackchannelVocalCue cue, string variation) =>
		IsComprehensionVocal(cue) || cue is BackchannelVocalCue.Approval or BackchannelVocalCue.SkepticalHum ||
		(cue == BackchannelVocalCue.Confusion && (IsQuestioningTilt(variation) || variation == "EM_02.curious_head_tilt"));

	private static bool IsQuestioningTilt(string variation) =>
		variation is "CT_05.confused_glance" or "CT_05.head_tilt_recheck" or "CT_05.trying_to_understand" or "RX_15.puzzled_tilt";

	private string LiveSpeechVocalBlock(BackchannelVocalCue cue, string requestId) =>
		LiveSpeechVocalBlock(cue, requestId, out _);

	private string LiveSpeechVocalBlock(BackchannelVocalCue cue, string requestId, out bool softContinuation) =>
		study.TimelyBackchannelBlock(requestId, studyClock.ElapsedSeconds,
			IsComprehensionVocal(cue) || cue == BackchannelVocalCue.Confusion, out softContinuation);

	private static bool CanWaitForVocalPause(string block) =>
		block is "speech_boundary_unconfirmed" or "presenter_resumed_or_mic_unavailable";

	private bool WaitingForAppraisalPause(BackchannelVocalCue cue, string variation, string requestId)
	{
		if (study?.Condition != "A" || studyClock == null)
			return false;
		if (IsLiveSpeechVocal(cue, variation))
			return CanWaitForVocalPause(LiveSpeechVocalBlock(cue, requestId));
		if (cue == BackchannelVocalCue.Realization)
			return study.ComprehensionVocalBlock(requestId, studyClock.ElapsedSeconds) == "speech_boundary_unconfirmed";
		if (requestId == null || !IsAppraisalVocal(cue, variation))
			return false;
		bool synchronized = IsSynchronizedAppraisalVocal(cue);
		string block = study.ContentVocalBlock(requestId, studyClock.ElapsedSeconds, 4.0,
			allowLivePause: true, synchronizedAppraisal: synchronized);
		return block == "speech_boundary_unconfirmed" || (!synchronized && block == "presenter_resumed_or_mic_unavailable");
	}

	private void PlayConfusionReaction(string variation, string requestId, BackchannelVocalCue cue = BackchannelVocalCue.Legacy)
	{
		bool flag = (bool)risingQuestionClip && (IsQuestioningTilt(variation) ||
			(cue == BackchannelVocalCue.Confusion && variation == "EM_02.curious_head_tilt"));
		AudienceAnimationPlayer audienceAnimationPlayer = this;
		AudioClip clip = (flag ? risingQuestionClip : ConfusionReactionClip);
		float volume;
		if (flag)
		{
			volume = study?.Condition == "A" && cue == BackchannelVocalCue.Confusion ? 0.065f : 0.038f;
		}
		else
		{
			volume = ((study != null) ? 0.055f : 0.02f);
		}
		audienceAnimationPlayer.PlayQuietBackchannel(clip, volume, ref nextConfusionAudioTime, variation, requestId, cue);
	}

	private void PlayQuietBackchannel(AudioClip clip, float volume, ref double nextPlaybackTime, string variation, string requestId, BackchannelVocalCue cue = BackchannelVocalCue.Legacy)
	{
		double num = studyClock?.ElapsedSeconds ?? ((double)Time.timeSinceLevelLoad);
		bool flag = study != null;
		int num2 = gameObject.scene.handle;
		bool flag2 = flag && num2 == lastBackchannelScene && study == lastBackchannelStudy && study.Round == lastBackchannelRound;
		bool flag3 = clip == comprehensionClip;
		bool flag4 = IsAppraisalVocal(cue, variation);
		bool liveSpeechVocal = study?.Condition == "A" && IsLiveSpeechVocal(cue, variation);
		double num3;
		if (flag4)
		{
			num3 = nextRoomAppraisalAudioTime;
		}
		else
		{
			num3 = (flag3 ? nextRoomComprehensionAudioTime : nextRoomConfusionAudioTime);
		}
		if (cue == BackchannelVocalCue.FollowingComprehension)
		{
			num3 += liveSpeechVocal ? 1.5 : 4.5;
		}
		bool flag5 = AudienceAnimationCatalog.IsReservedEvaluation(variation) || cue == BackchannelVocalCue.QuietCheck;
		string text;
		bool softContinuation = false;
		if (liveSpeechVocal)
		{
			text = LiveSpeechVocalBlock(cue, requestId, out softContinuation);
		}
		else if (flag && (IsComprehensionVocal(cue) || cue == BackchannelVocalCue.Realization))
		{
			text = study.ComprehensionVocalBlock(requestId, num);
		}
		else if (flag & flag4)
		{
			text = study.ContentVocalBlock(requestId, num, 4.0, allowLivePause: true, IsSynchronizedAppraisalVocal(cue));
		}
		else if (flag & flag3)
		{
			text = study.ContentVocalBlock(requestId, num, 1.2);
		}
		else
		{
			text = ((flag && cue != BackchannelVocalCue.BoredSigh && study.IsSpeechBackchannelExpired(requestId, num, flag5 ? 3.5 : 1.8)) ? "speech_backchannel_expired" : null);
		}
		string text2 = ((!clip) ? "missing_audio_clip" : (text ?? ((num < nextPlaybackTime) ? "listener_audio_cooldown" : ((flag2 && (num < nextRoomBackchannelTime || num < num3)) ? "room_audio_cooldown" : null))));
		if (text2 != null)
		{
			if (flag && requestId != null)
			{
				study.Record(new StudyEvent
				{
					event_type = "audio_suppressed",
					request_id = requestId,
					agent_id = studyAgentId,
					action_code = variation,
					time_sec = num,
					reason = text2
				});
			}
		}
		else
		{
			if (!PlayVocalReaction(clip, softContinuation ? volume * .72f : volume, variation, requestId,
				replaceCurrent: false, useAudibleOnset: !flag3 || softContinuation, softContinuation: softContinuation,
				applyBackchannelPreference: true))
			{
				return;
			}
			nextPlaybackTime = num + (liveSpeechVocal ? 11.0 : flag ? (flag4 ? 16.0 : flag5 ? 14.0 : 22.0) : 30.0);
			if (flag)
			{
				lastBackchannelScene = num2;
				lastBackchannelStudy = study;
				lastBackchannelRound = study.Round;
				nextRoomBackchannelTime = num + (softContinuation ? Math.Min(clip.length, .65) : clip.length) + .35;
				if (!flag2)
				{
					nextRoomComprehensionAudioTime = (nextRoomConfusionAudioTime = (nextRoomAppraisalAudioTime = 0.0));
				}
				if (flag4)
				{
					nextRoomAppraisalAudioTime = num + (liveSpeechVocal ? 4.5 : 7.0);
				}
				else if (flag3)
				{
					nextRoomComprehensionAudioTime = num + (liveSpeechVocal ? 3.0 : 4.5);
				}
				else
				{
					nextRoomConfusionAudioTime = num + (liveSpeechVocal ? 3.5 : 4.5);
				}
			}
		}
	}

	private void PlayLaughAudio(string variation, string requestId)
	{
		if (Application.isPlaying && (bool)laughClip && !questionTurn && !questionPaused && !audienceSpeechTurn && (studyClock == null || (studyClock.IsRunning && !studyClock.IsPaused)))
		{
			PlayVocalReaction(laughClip, 0.34f, variation, requestId);
		}
	}

	private bool PlayVocalReaction(AudioClip clip, float volume, string variation, string requestId, bool replaceCurrent = false,
		bool useAudibleOnset = false, bool softContinuation = false, bool applyBackchannelPreference = false)
	{
		string text;
		if ((bool)clip)
		{
			text = (((bool)vocalAudio && vocalAudio.isPlaying && !replaceCurrent) ? "listener_vocal_channel_busy" : null);
		}
		else
		{
			text = "missing_audio_clip";
		}
		if (text == null && applyBackchannelPreference && study != null)
			text = study.BackchannelVocalPreferenceBlock(requestId, studyAgentId, variation, studyClock?.ElapsedSeconds ?? 0.0);
		if (text != null)
		{
			RecordAudienceAudio(clip, variation, requestId, 0f, "audio_suppressed", text);
			return false;
		}
		vocalAudio = GetOrCreateAudienceEmitter(vocalAudio, "Audience Vocal Reaction");
		bool flag = clip == comprehensionClip;
		vocalAudio.priority = 40;
		bool flag2 = flag || variation == "EM_05.cold_monitoring" || clip == approvalClip || clip == skepticalHumClip || clip == encouragingClip || clip == realizationClip || clip == nasalReleaseClip || clip == interjectionBreathClip || clip == interjectionAhClip || clip == risingQuestionClip || clip == neighborWhisperClip || clip == throatClearClip || clip == boredSighClip;
		bool flag3 = AudienceAnimationCatalog.IsYawn(variation);
		AudioSource audioSource = vocalAudio;
		float spatialBlend;
		if (flag)
		{
			spatialBlend = 0.86f;
		}
		else
		{
			spatialBlend = ((flag2 | flag3) ? 1f : 0.72f);
		}
		audioSource.spatialBlend = spatialBlend;
		AudioSource audioSource2 = vocalAudio;
		float minDistance;
		if (flag)
		{
			minDistance = 5f;
		}
		else if (flag3)
		{
			minDistance = 1.2f;
		}
		else
		{
			minDistance = (flag2 ? 3f : 8f);
		}
		audioSource2.minDistance = minDistance;
		AudioSource audioSource3 = vocalAudio;
		float maxDistance;
		if (flag)
		{
			maxDistance = 18f;
		}
		else if (flag3)
		{
			maxDistance = 12f;
		}
		else
		{
			maxDistance = (flag2 ? 14f : 24f);
		}
		audioSource3.maxDistance = maxDistance;
		vocalAudio.bypassReverbZones = true;
		if (!eyelidGaze)
		{
			eyelidGaze = GetComponent<AudienceGazeController>();
		}
		Transform transform = (eyelidGaze ? eyelidGaze.HeadForwardReference : null);
		vocalAudio.transform.SetParent(transform ? transform : base.transform, worldPositionStays: false);
		vocalAudio.transform.localPosition = (transform ? Vector3.zero : (Vector3.up * 1.1f));
		if ((bool)pendingVocalOutput)
		{
			CompleteVocalOutput(0f, "replaced_before_output");
		}
		if (vocalAudio.isPlaying)
		{
			vocalAudio.Stop();
		}
		RestoreFaceWeights(comprehensionMouthShapes);
		if (!leveledVocalClips.TryGetValue(clip, out (AudioClip, int) value) || !value.Item1)
		{
			value = (clip, 0);
		}
		vocalAudio.clip = value.Item1;
		vocalAudio.timeSamples = (useAudibleOnset ? value.Item2 : 0);
		if (flag)
		{
			volume *= 0.85f;
		}
		vocalAudio.volume = volume;
		followComprehensionMouth = flag && comprehensionMouthEnvelope != null;
		vocalAudio.Play();
		if (softContinuation)
			vocalAudio.SetScheduledEndTime(AudioSettings.dspTime + .65);
		RecordAudienceAudio(clip, variation, requestId, volume,
			reason: softContinuation ? "short_continuing_phrase" : null);
		if (study != null)
		{
			pendingVocalOutput = clip;
			vocalOutputVariation = variation;
			vocalOutputRequestId = requestId;
			vocalPlaybackStarted = AudioSettings.dspTime;
		}
		return true;
	}

	private static (AudioClip clip, int onsetSample) LevelVocalClip(AudioClip clip)
	{
		if (!clip)
		{
			return default;
		}
		if (leveledVocalClips.TryGetValue(clip, out (AudioClip, int) value) && (bool)value.Item1)
		{
			return value;
		}
		float[] array = new float[clip.samples * clip.channels];
		AudioClip audioClip = clip;
		int item = 0;
		if (array.Length != 0 && clip.GetData(array, 0))
		{
			float num = 0f;
			float num2 = 0f;
			int num3 = Mathf.Max(1, clip.frequency * clip.channels / 10);
			for (int i = 0; i < array.Length; i += num3)
			{
				int num4 = Mathf.Min(i + num3, array.Length);
				double num5 = 0.0;
				for (int j = i; j < num4; j++)
				{
					float num6 = array[j];
					num = Mathf.Max(num, Mathf.Abs(num6));
					num5 += (double)(num6 * num6);
				}
				num2 = Mathf.Max(num2, Mathf.Sqrt((float)(num5 / (double)(num4 - i))));
			}
			if (num2 > 0.0001f)
			{
				item = VocalOnsetSample(array, clip.channels, clip.frequency, num2);
				float num7 = Mathf.Min(6f, Mathf.Min(0.14f / num2, 0.8f / num));
				for (int k = 0; k < array.Length; k++)
				{
					array[k] *= num7;
				}
				audioClip = AudioClip.Create(clip.name, clip.samples, clip.channels, clip.frequency, stream: false);
				audioClip.SetData(array, 0);
			}
		}
		value = (audioClip, item);
		leveledVocalClips[clip] = value;
		return value;
	}

	private static int VocalOnsetSample(float[] samples, int channels, int frequency, float activeRms)
	{
		int num = Mathf.Max(1, frequency / 100);
		int num2 = Mathf.Min(samples.Length / channels, frequency * 3 / 10);
		int num3 = num * channels;
		double num4 = activeRms * 0.08f;
		for (int i = 0; i + num <= num2; i += num)
		{
			double num5 = 0.0;
			int num6 = i * channels;
			for (int j = num6; j < num6 + num3; j++)
			{
				num5 += (double)(samples[j] * samples[j]);
			}
			if (num5 >= num4 * num4 * (double)num3)
			{
				return Mathf.Max(0, i - Mathf.RoundToInt((float)frequency * 0.02f));
			}
		}
		return 0;
	}

	private void UpdateVocalOutput()
	{
		if (!vocalAudio)
		{
			return;
		}
		if (!questionPaused)
		{
			IPresentationClock presentationClock = studyClock;
			if (presentationClock == null || !presentationClock.IsPaused)
			{
				if (!pendingVocalOutput || AudioListener.pause)
				{
					return;
				}
				if (AudioListener.volume <= 0.001f)
				{
					CompleteVocalOutput(0f, "listener_volume_zero");
					return;
				}
				if (vocalAudio.isPlaying)
				{
					vocalAudio.GetOutputData(vocalOutput, 0);
					float num = OutputPeak();
					if (num >= 0.003f)
					{
						CompleteVocalOutput(num, null);
						return;
					}
				}
				double num2 = AudioSettings.dspTime - vocalPlaybackStarted;
				if (num2 > (double)pendingVocalOutput.length + 0.25 || (!vocalAudio.isPlaying && num2 > 0.25))
				{
					CompleteVocalOutput(0f, vocalAudio.isVirtual ? "source_virtualized" : "no_signal_from_source");
				}
				return;
			}
		}
		if (vocalAudio.isPlaying || (bool)pendingVocalOutput)
		{
			StopVocalReaction();
		}
	}

	private void CompleteVocalOutput(float peak, string reason)
	{
		RecordAudienceAudio(pendingVocalOutput, vocalOutputVariation, vocalOutputRequestId, peak, (reason == null) ? "audio_output" : "audio_no_output", reason);
		pendingVocalOutput = null;
	}

	private float OutputPeak()
	{
		float num = 0f;
		float[] array = vocalOutput;
		foreach (float f in array)
		{
			num = Mathf.Max(num, Mathf.Abs(f));
		}
		return num;
	}

	private void UpdatePhotoOutput()
	{
		if (!pendingPhotoOutput || !photoAudio || AudioListener.pause)
		{
			return;
		}
		string text = ((AudioListener.volume <= 0.001f) ? "listener_volume_zero" : null);
		float num = 0f;
		if (text == null && photoAudio.isPlaying)
		{
			photoAudio.GetOutputData(vocalOutput, 0);
			num = OutputPeak();
		}
		if (num < 0.003f && text == null)
		{
			if (AudioSettings.dspTime - photoPlaybackStarted <= (double)photoShutter.length + 0.25)
			{
				return;
			}
			text = (photoAudio.isVirtual ? "source_virtualized" : "no_signal_from_source");
		}
		RecordAudienceAudio(photoShutter, "ACT_02.photoslide", photoOutputRequestId, num, (text == null) ? "audio_output" : "audio_no_output", text);
		pendingPhotoOutput = false;
	}

	private void StopVocalReaction()
	{
		if ((bool)vocalAudio)
		{
			vocalAudio.Stop();
		}
		pendingVocalOutput = null;
		followComprehensionMouth = false;
		RestoreFaceWeights(comprehensionMouthShapes);
	}

	public void SetAudienceSpeechTurn(bool active)
	{
		audienceSpeechTurn = active;
		if (!active)
		{
			return;
		}
		if ((bool)pendingVocalOutput)
		{
			CompleteVocalOutput(0f, "audience_speech_turn");
		}
		StopVocalReaction();
		if (laughAudioDelay >= 0f)
		{
			RecordAudienceAudio(laughClip, laughAudioVariation, laughAudioRequest, 0f, "audio_suppressed", "audience_speech_turn");
			laughAudioDelay = -1f;
		}
		BackchannelVocalCue backchannelVocalCue = faceVocalCue;
		if (backchannelVocalCue == BackchannelVocalCue.SkepticalHum || backchannelVocalCue == BackchannelVocalCue.Confusion)
		{
			RecordAudienceAudio(null, faceVariation, faceRequestId, 0f, "audio_suppressed", "audience_speech_turn");
			faceVocalCue = BackchannelVocalCue.Silent;
		}
		if (target == null || target.reactionAudioConsidered)
		{
			return;
		}
		backchannelVocalCue = target.vocalCue;
		if (backchannelVocalCue != BackchannelVocalCue.Legacy && backchannelVocalCue != BackchannelVocalCue.Silent && backchannelVocalCue != BackchannelVocalCue.Laugh)
		{
			backchannelVocalCue = target.vocalCue;
			if ((backchannelVocalCue != BackchannelVocalCue.Yawn && backchannelVocalCue != BackchannelVocalCue.DrowsyBreath) || !target.gestureAudioPlayed)
			{
				RecordAudienceAudio(null, target.variation, target.vocalRequestId, 0f, "audio_suppressed", "audience_speech_turn");
				target.vocalCue = BackchannelVocalCue.Silent;
				target.reactionAudioConsidered = true;
			}
		}
	}

	private void PrepareComprehensionMouth(VocalMouth vowel)
	{
		RestoreFaceWeights(comprehensionMouthShapes);
		comprehensionMouthShapes = null;
		comprehensionMouthEnvelope = null;
		if (vowel == VocalMouth.None || !comprehensionClip)
		{
			return;
		}
		List<FaceShape> list = new List<FaceShape>();
		SkinnedMeshRenderer[] componentsInChildren = GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
		foreach (SkinnedMeshRenderer skinnedMeshRenderer in componentsInChildren)
		{
			Mesh sharedMesh = skinnedMeshRenderer.sharedMesh;
			if (!sharedMesh)
			{
				continue;
			}
			int num = 0;
			while (num < sharedMesh.blendShapeCount)
			{
				string text = AudienceAnimationCatalog.BlendShapeKey(sharedMesh.GetBlendShapeName(num)).ToLowerInvariant();
				if (1 == 0)
				{
				}
				if (vowel != VocalMouth.Ah)
				{
					if (vowel == VocalMouth.Oh)
					{
						switch (text)
						{
						case "jawopen":
							goto IL_0181;
						case "mouthfunnel":
							goto IL_018a;
						case "mouthpucker":
							goto IL_0193;
						case "mouthstretchleft":
						case "mouthstretchright":
							goto IL_019c;
						}
					}
					if (text == "mouthclose")
					{
						goto IL_01a5;
					}
					goto IL_01ae;
				}
				switch (text)
				{
				case "jawopen":
					break;
				case "mouthstretchleft":
				case "mouthstretchright":
					goto IL_016f;
				case "mouthfunnel":
				case "mouthpucker":
					goto IL_0178;
				case "mouthclose":
					goto IL_01a5;
				default:
					goto IL_01ae;
				}
				float num2 = 32f;
				goto IL_01b7;
				IL_0178:
				num2 = 0f;
				goto IL_01b7;
				IL_01ae:
				num2 = -1f;
				goto IL_01b7;
				IL_01a5:
				num2 = 0f;
				goto IL_01b7;
				IL_01b7:
				if (1 == 0)
				{
				}
				float num3 = num2;
				if (num3 >= 0f)
				{
					list.Add(new FaceShape
					{
						renderer = skinnedMeshRenderer,
						index = num,
						offset = num3
					});
				}
				num++;
				continue;
				IL_019c:
				num2 = 0f;
				goto IL_01b7;
				IL_0193:
				num2 = 10f;
				goto IL_01b7;
				IL_018a:
				num2 = 43f;
				goto IL_01b7;
				IL_0181:
				num2 = 20f;
				goto IL_01b7;
				IL_016f:
				num2 = 9f;
				goto IL_01b7;
			}
		}
		if (list.Count == 0)
		{
			return;
		}
		AudioClip audioClip = comprehensionClip;
		float[] array = new float[audioClip.samples * audioClip.channels];
		if (!audioClip.GetData(array, 0))
		{
			return;
		}
		int num4 = Mathf.Max(1, audioClip.frequency / 100) * audioClip.channels;
		float[] array2 = new float[Mathf.CeilToInt((float)array.Length / (float)num4) + 4];
		for (int j = 2; j < array2.Length - 2; j++)
		{
			int num5 = (j - 2) * num4;
			int num6 = Mathf.Min(num5 + num4, array.Length);
			float num7 = 0f;
			for (int k = num5; k < num6; k++)
			{
				num7 += array[k] * array[k];
			}
			array2[j] = Mathf.Sqrt(num7 / (float)(num6 - num5));
		}
		float[] array3 = new float[array2.Length - 2];
		float num8 = 0f;
		for (int l = 1; l < array3.Length - 1; l++)
		{
			array3[l] = (array2[l - 1] + 2f * array2[l] + 3f * array2[l + 1] + 2f * array2[l + 2] + array2[l + 3]) / 9f;
			num8 = Mathf.Max(num8, array3[l]);
		}
		if (!(num8 <= 0.0001f))
		{
			for (int m = 1; m < array3.Length - 1; m++)
			{
				array3[m] = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.09f, 0.63f, array3[m] / num8));
			}
			comprehensionMouthShapes = list.ToArray();
			comprehensionMouthEnvelope = array3;
		}
	}

	private void ApplyComprehensionMouth(int sample, int frequency)
	{
		float[] array = comprehensionMouthEnvelope;
		float num = Mathf.Clamp(0.5f + (float)sample * 100f / (float)frequency, 0f, (float)array.Length - 1f);
		int num2 = Mathf.FloorToInt(num);
		float num3 = Mathf.Lerp(array[num2], array[Mathf.Min(num2 + 1, array.Length - 1)], num - (float)num2);
		if (num3 <= 0.001f)
		{
			return;
		}
		FaceShape[] array2 = comprehensionMouthShapes;
		foreach (FaceShape faceShape in array2)
		{
			if ((bool)faceShape.renderer)
			{
				faceShape.baseWeight = faceShape.renderer.GetBlendShapeWeight(faceShape.index);
				float num4 = Mathf.Lerp(faceShape.baseWeight, faceShape.offset, num3);
				if (!(Mathf.Abs(num4 - faceShape.baseWeight) < 0.12f))
				{
					faceShape.renderer.SetBlendShapeWeight(faceShape.index, num4);
					faceShape.applied = true;
				}
			}
		}
	}

	private void RecordAudienceAudio(AudioClip clip, string variation, string requestId, float volume, string eventType = "audio_onset", string reason = null)
	{
		if (study != null && studyClock != null && studyClock.IsRunning && !studyClock.IsPaused)
		{
			study?.Record(new StudyEvent
			{
				event_type = eventType,
				time_sec = studyClock.ElapsedSeconds,
				agent_id = studyAgentId,
				request_id = requestId,
				action_code = variation,
				audio_cue_version = ((variation == "CT_01.comprehension_nod") ? "early-nod-v2" : (AudienceAnimationCatalog.IsYawn(variation) ? "act12-jaw-v2" : null)),
				source = (clip ? clip.name : null),
				intensity = volume,
				requested_duration_sec = (clip ? clip.length : 0f),
				reason = reason,
				presentation_success = (reason == null)
			});
		}
	}

	private void ApplyEyelids()
	{
		if (mixer.IsValid())
		{
			if (!eyelidGaze)
			{
				eyelidGaze = GetComponent<AudienceGazeController>();
			}
			Transform transform = (eyelidGaze ? eyelidGaze.HeadForwardReference : null);
			float value = (transform ? Vector3.Dot(transform.forward, -base.transform.up) : 0f);
			float num = Mathf.SmoothStep(0f, 18f, Mathf.InverseLerp(0.208f, 0.53f, value));
			bool flag = Application.isPlaying && presentationMotionLimits;
			if (flag || !(num <= 0.001f))
			{
				CacheEyelidShapes();
				float b = ((flag && eyelidShapes.Length != 0) ? UpdateNaturalBlink(Time.deltaTime) : 0f);
				ApplyLidClosure(Mathf.Max(num, b));
			}
		}
	}

	private void CacheEyelidShapes()
	{
		if (eyelidShapes != null)
		{
			return;
		}
		List<FaceShape> list = new List<FaceShape>();
		(SkinnedMeshRenderer, int, string)[] array = FaceChannels();
		for (int i = 0; i < array.Length; i++)
		{
			(SkinnedMeshRenderer, int, string) tuple = array[i];
			SkinnedMeshRenderer item = tuple.Item1;
			int item2 = tuple.Item2;
			string item3 = tuple.Item3;
			bool flag = item3.Equals("eyeBlinkLeft", StringComparison.OrdinalIgnoreCase);
			if (!flag && !item3.Equals("eyeBlinkRight", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			FaceShape item4 = new FaceShape
			{
				renderer = item,
				index = item2
			};
			list.Add(item4);
			if (flag)
			{
				if (leftLidReference == null)
				{
					leftLidReference = item4;
				}
			}
			else if (rightLidReference == null)
			{
				rightLidReference = item4;
			}
		}
		eyelidShapes = list.ToArray();
	}

	private void ApplyLidClosure(float closure)
	{
		if (closure <= 0.001f)
		{
			return;
		}
		FaceShape[] array = eyelidShapes;
		foreach (FaceShape faceShape in array)
		{
			if ((bool)faceShape.renderer)
			{
				if (!faceShape.applied)
				{
					faceShape.baseWeight = faceShape.renderer.GetBlendShapeWeight(faceShape.index);
				}
				if (!(faceShape.baseWeight >= closure))
				{
					faceShape.renderer.SetBlendShapeWeight(faceShape.index, closure);
					faceShape.applied = true;
				}
			}
		}
	}

	private float UpdateNaturalBlink(float delta)
	{
		if (blinkRandom == null)
		{
			blinkRandom = new System.Random(GetInstanceID());
			blinkCountdown = 1.5f + 4.1f * (float)blinkRandom.NextDouble();
		}
		bool flag = Mathf.Max(ReadLid(leftLidReference), ReadLid(rightLidReference)) >= 28f || target?.variation == "ACT_04.drowsynod" || IsYawning || faceVariation == "FX_12.glance_blink";
		if (flag && !authoredBlinkHeld)
		{
			blinkCountdown = Mathf.Max(blinkCountdown, 1.6f);
		}
		authoredBlinkHeld = flag;
		if (blinkAge < 0f)
		{
			if (flag)
			{
				return 0f;
			}
			blinkCountdown -= delta;
			if (blinkCountdown > 0f)
			{
				return 0f;
			}
			blinkAge = 0f;
			blinkCloseSeconds = 0.065f + 0.02f * (float)blinkRandom.NextDouble();
			blinkOpenSeconds = 0.105f + 0.04f * (float)blinkRandom.NextDouble();
			blinkPeak = 92f + 8f * (float)blinkRandom.NextDouble();
			float num = (float)blinkRandom.NextDouble();
			blinkCountdown = 2.4f + 5.3f * num * num;
		}
		blinkAge += delta;
		float num2 = NaturalBlinkClosure(blinkAge, blinkCloseSeconds, blinkOpenSeconds, 0.027f);
		if (blinkAge >= blinkCloseSeconds + 0.027f + blinkOpenSeconds)
		{
			blinkAge = -1f;
		}
		return blinkPeak * num2;
		static float ReadLid(FaceShape lid)
		{
			return (lid != null && (bool)lid.renderer) ? lid.renderer.GetBlendShapeWeight(lid.index) : 0f;
		}
	}

	private static float NaturalBlinkClosure(float age, float close, float open, float hold)
	{
		return (age < close) ? Mathf.SmoothStep(0f, 1f, age / close) : Mathf.SmoothStep(1f, 0f, Mathf.Clamp01((age - close - hold) / open));
	}

	private static void RestoreFaceWeights(FaceShape[] shapes)
	{
		if (shapes == null)
		{
			return;
		}
		foreach (FaceShape faceShape in shapes)
		{
			if (faceShape.applied && (bool)faceShape.renderer && Mathf.Abs(faceShape.renderer.GetBlendShapeWeight(faceShape.index) - faceShape.baseWeight) >= 0.12f)
			{
				faceShape.renderer.SetBlendShapeWeight(faceShape.index, faceShape.baseWeight);
			}
			faceShape.applied = false;
		}
	}

	private void ApplyPositiveSmile()
	{
		if (!mixer.IsValid() || questionTurn)
		{
			return;
		}
		float num = 0f;
		foreach (Voice voice in voices)
		{
			float inputWeight = mixer.GetInputWeight(voice.port);
			if (IsPhoto(voice.variation) && IsTakingPhoto)
			{
				float value = (float)voice.playable.GetTime() - voice.clip.length * photoShutterNormalizedTime;
				float num2 = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1f, -0.25f, value));
				float num3 = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(0.45f, 1.4f, value));
				num += 0.48f * num2 * num3 * inputWeight;
			}
			else if (!(voice.positiveStrength <= 0f))
			{
				float num4 = Mathf.SmoothStep(1f, 0.48f, Mathf.InverseLerp(2.25f, 4.2f, voice.positiveAge));
				num += voice.positiveStrength * num4 * inputWeight;
			}
		}
		if (num < 0.001f)
		{
			return;
		}
		if (smileShapes == null)
		{
			List<FaceShape> list = new List<FaceShape>();
			SkinnedMeshRenderer[] componentsInChildren = GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
			foreach (SkinnedMeshRenderer skinnedMeshRenderer in componentsInChildren)
			{
				Mesh sharedMesh = skinnedMeshRenderer.sharedMesh;
				if (!sharedMesh)
				{
					continue;
				}
				for (int j = 0; j < sharedMesh.blendShapeCount; j++)
				{
					string text = sharedMesh.GetBlendShapeName(j);
					int num5 = text.LastIndexOf('.');
					if (num5 >= 0)
					{
						text = text.Substring(num5 + 1);
					}
					if (text == "mouthSmileLeft" || text == "mouthSmileRight")
					{
						list.Add(new FaceShape
						{
							renderer = skinnedMeshRenderer,
							index = j
						});
					}
				}
			}
			smileShapes = list.ToArray();
		}
		float b = 72f * Mathf.Clamp01(num);
		FaceShape[] array = smileShapes;
		foreach (FaceShape faceShape in array)
		{
			if ((bool)faceShape.renderer)
			{
				float blendShapeWeight = faceShape.renderer.GetBlendShapeWeight(faceShape.index);
				if (!faceShape.applied)
				{
					faceShape.baseWeight = blendShapeWeight;
				}
				float num6 = Mathf.Max(faceShape.baseWeight, b);
				if (!(Mathf.Abs(num6 - blendShapeWeight) < 0.12f))
				{
					faceShape.renderer.SetBlendShapeWeight(faceShape.index, num6);
					faceShape.applied = true;
				}
			}
		}
	}

	private void ApplyListeningPostureFace()
	{
		if (study == null || !mixer.IsValid())
		{
			return;
		}
		bool expressiveAction = questionTurn || audienceSpeechTurn || IsYawning || IsTakingPhoto ||
			AudienceAnimationCatalog.IsStrongBodyReaction(faceVariation) || AudienceAnimationCatalog.IsStrongFaceReaction(faceVariation) ||
			(target != null && (IsLaugh(target.variation) || target.positiveStrength > 0.08f));
		bool positiveExpression = !ambientFaceActive && (faceVariation is FaintSmileFace or FollowingSmileFaceAction or
			"face.approving_smile" or "EM_01.approving_smile" or "face.soft_realization");
		float desiredBlend = expressiveAction ? 0f : positiveExpression ? 0.15f : 1f;
		listeningPostureBlend = Mathf.MoveTowards(listeningPostureBlend, desiredBlend, Time.deltaTime * 4f);
		if (listeningPostureBlend <= 0.001f)
		{
			return;
		}
		if (listeningPostureShapes == null)
		{
			List<FaceShape> list = new List<FaceShape>();
			(SkinnedMeshRenderer, int, string)[] array = FaceChannels();
			for (int i = 0; i < array.Length; i++)
			{
				(SkinnedMeshRenderer, int, string) tuple = array[i];
				SkinnedMeshRenderer item = tuple.Item1;
				int item2 = tuple.Item2;
				string item3 = tuple.Item3;
				float num4 = ListeningPostureWeight(item3, listeningPostureFocus);
				if (num4 != 0f)
				{
					list.Add(new FaceShape
					{
						renderer = item,
						index = item2,
						offset = num4
					});
				}
			}
			listeningPostureShapes = list.ToArray();
		}
		FaceShape[] array2 = listeningPostureShapes;
		foreach (FaceShape faceShape in array2)
		{
			if ((bool)faceShape.renderer)
			{
				faceShape.baseWeight = faceShape.renderer.GetBlendShapeWeight(faceShape.index);
				float b = faceShape.offset < 0f ? listeningPostureSmile : Mathf.Max(faceShape.baseWeight, faceShape.offset);
				float num5 = Mathf.Lerp(faceShape.baseWeight, b, listeningPostureBlend);
				if (!(Mathf.Abs(num5 - faceShape.baseWeight) < 0.1f))
				{
					faceShape.renderer.SetBlendShapeWeight(faceShape.index, num5);
					faceShape.applied = true;
				}
			}
		}
	}

	private static float ListeningPostureWeight(string key, float focus)
	{
		return key switch
		{
			"mouthSmileLeft" or "mouthSmileRight" => -1f,
			"browDownLeft" => 48f * focus,
			"browDownRight" => 40f * focus,
			"mouthPressLeft" => 24f * focus,
			"mouthPressRight" => 20f * focus,
			"eyeSquintLeft" => 15f * focus,
			"eyeSquintRight" => 11f * focus,
			"mouthFrownLeft" or "mouthFrownRight" => 12f * focus,
			_ => 0f
		};
	}

	private static float FaceSegmentStart(AudienceAnimationCatalog.FaceCurve[] curves, float duration)
	{
		if (!facePeaks.TryGetValue(curves, out var value))
		{
			float num = 0f;
			foreach (AudienceAnimationCatalog.FaceCurve faceCurve in curves)
			{
				if (faceCurve?.weight == null || faceCurve.shape == null || faceCurve.shape.StartsWith("eyeBlink", StringComparison.OrdinalIgnoreCase) || faceCurve.shape.StartsWith("eyeLook", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				for (int j = 0; j < faceCurve.weight.length; j++)
				{
					Keyframe keyframe = faceCurve.weight[j];
					value.y = Mathf.Max(value.y, keyframe.time);
					if (!(Mathf.Abs(keyframe.value) <= num))
					{
						num = Mathf.Abs(keyframe.value);
						value.x = keyframe.time;
					}
				}
			}
			facePeaks[curves] = value;
		}
		return Mathf.Clamp(value.x - duration * 0.4f, 0f, Mathf.Max(0f, value.y - duration));
	}

	private void ApplyFaceReaction()
	{
		if (releasingShapes != null)
		{
			float num = Mathf.SmoothStep(0f, 1f, releaseRemaining / 0.25f);
			FaceShape[] array = releasingShapes;
			foreach (FaceShape faceShape in array)
			{
				ApplyFaceOffset(faceShape, faceShape.offset * num);
			}
		}
		if (faceCurves != null && !(faceAge >= faceDuration))
		{
			float num2 = Mathf.SmoothStep(0f, 1f, faceAge / 0.22f) * Mathf.SmoothStep(0f, 1f, (faceDuration - faceAge) / 0.35f);
			FaceShape[] array2 = reactionShapes;
			foreach (FaceShape faceShape2 in array2)
			{
				float time = ((faceShape2.curveDuration > 2.5f) ? (faceSegmentStart + faceAge) : (faceAge / faceDuration * faceShape2.curveDuration));
				faceShape2.offset = faceShape2.curve.Evaluate(time) * faceIntensity * faceShape2.expressionGain * num2;
				ApplyFaceOffset(faceShape2, faceShape2.offset);
			}
		}
	}

	private static void ApplyFaceOffset(FaceShape shape, float offset)
	{
		if ((bool)shape.renderer)
		{
			float blendShapeWeight = shape.renderer.GetBlendShapeWeight(shape.index);
			if (!shape.applied)
			{
				shape.baseWeight = blendShapeWeight;
			}
			float num = Mathf.Clamp(shape.baseWeight + offset, 0f, 100f);
			if (!(Mathf.Abs(num - blendShapeWeight) < 0.12f))
			{
				shape.renderer.SetBlendShapeWeight(shape.index, num);
				shape.applied = true;
			}
		}
	}

	private static AudienceAnimationCatalog.FaceCurve FacePulse(string shape, float weight)
	{
		AudienceAnimationCatalog.FaceCurve faceCurve = new AudienceAnimationCatalog.FaceCurve();
		faceCurve.shape = shape;
		faceCurve.weight = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(0.32f, weight), new Keyframe(0.55f, weight * 0.85f), new Keyframe(1f, 0f));
		return faceCurve;
	}

	internal static bool IsContextualMicroExpression(string variation)
	{
		int result;
		switch (variation)
		{
		default:
			result = ((variation == "FX_13.absorbed_focus") ? 1 : 0);
			break;
		case "FX_02.one_brow_doubt":
		case "FX_05.brow_flash":
		case "FX_06.faint_smile":
		case "FX_07.lip_purse_think":
		case "FX_08.brow_knit_focus":
		case "FX_09.assess_squint":
		case "FX_11.corner_doubt":
		case "FX_14.puzzled_frown":
			result = 1;
			break;
		}
		return (byte)result != 0;
	}

	private static AudienceAnimationCatalog.FaceCurve ReviewHold(string shape, float weight, float rise = 0.23f)
	{
		AudienceAnimationCatalog.FaceCurve faceCurve = new AudienceAnimationCatalog.FaceCurve();
		faceCurve.shape = shape;
		faceCurve.weight = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(rise, weight), new Keyframe(0.7f, weight * 0.9f), new Keyframe(1f, 0f));
		return faceCurve;
	}

	private void UpdateAmbientListeningFace()
	{
		if (study == null)
		{
			return;
		}
		IPresentationClock presentationClock = studyClock;
		if (presentationClock == null || !presentationClock.IsRunning || presentationClock.IsPaused || questionTurn || questionPaused || audienceSpeechTurn || studyClock.ElapsedSeconds < nextAmbientFace)
		{
			return;
		}
		double elapsedSeconds = studyClock.ElapsedSeconds;
		if (faceVariation != null || target != core || (bool)pendingTypingClip || (bool)pendingPhotoClip)
		{
			nextAmbientFace = elapsedSeconds + 0.65 + ambientFaceRandom.NextDouble() * 0.85;
			return;
		}
		if (ambientFaceIndex >= ambientFaceOrder.Length)
		{
			for (int num = ambientFaceOrder.Length - 1; num > 0; num--)
			{
				int num2 = ambientFaceRandom.Next(num + 1);
				ref string reference = ref ambientFaceOrder[num];
				ref string reference2 = ref ambientFaceOrder[num2];
				string text = ambientFaceOrder[num2];
				string text2 = ambientFaceOrder[num];
				reference = text;
				reference2 = text2;
			}
			ambientFaceIndex = 0;
		}
		string text3 = ambientFaceOrder[ambientFaceIndex++];
		float intensity = 0.34f + (float)ambientFaceRandom.NextDouble() * 0.12f;
		nextAmbientFace = elapsedSeconds + 18.0 + ambientFaceRandom.NextDouble() * 18.0;
		ambientFaceActive = TryPlayFace(text3, 2.4f, intensity, null, BackchannelVocalCue.Silent);
		if (ambientFaceActive)
		{
			study.Record(new StudyEvent
			{
				event_type = "ambient_face_onset",
				agent_id = studyAgentId,
				action_code = text3,
				source = "Face",
				time_sec = studyClock.ElapsedSeconds,
				intensity = intensity
			});
		}
	}

	private void ApplyBodyListeningFace(Voice voice)
	{
		if (study == null || voice == null || voice.studyRequestId == null || voice.listeningFaceConsidered || questionTurn || questionPaused || audienceSpeechTurn)
		{
			return;
		}
		voice.listeningFaceConsidered = true;
		if (faceVariation != null && !ambientFaceActive)
		{
			return;
		}
		string variation = voice.variation;
		string text = variation;
		if (1 == 0)
		{
		}
		string text2;
		switch (text)
		{
		case "CT_01.comprehension_nod":
			text2 = "FX_05.brow_flash";
			break;
		case "CT_02.understood_but_reserved":
		case "CT_02.limited_nod_reserved":
			text2 = "face.withheld_approval";
			break;
		case "RX_11.approving_nod":
			text2 = FaintSmileFace;
			break;
		case "AL_02.slight_head_tilt_check":
			if (!(voice.quietCheckEnd > 0f))
			{
				goto case "CT_05.confused_glance";
			}
			text2 = null;
			break;
		case "CT_05.confused_glance":
		case "CT_05.head_tilt_recheck":
		case "CT_05.trying_to_understand":
			text2 = "FX_08.brow_knit_focus";
			break;
		case "CT_02.closed_comprehension":
		case "RX_03.slide_crosscheck":
			text2 = "face.concentrated_review";
			break;
		case "ACT_09.note_taking":
		case "ACT_01.laptoptyping":
			text2 = "FX_09.assess_squint";
			break;
		default:
			text2 = ((!AudienceAnimationCatalog.IsReservedEvaluation(variation)) ? null : "FX_07.lip_purse_think");
			break;
		}
		if (1 == 0)
		{
		}
		string text3 = text2;
		if (text3 != null)
		{
			TryPlayFace(text3, 2.4f, (variation == "CT_01.comprehension_nod") ? 0.85f : 0.95f, voice.studyRequestId, BackchannelVocalCue.Silent, pairedWithBody: true);
		}
	}

	private AudienceAnimationCatalog.FaceCurve[] GetAppraisalFaceCurves(string variation)
	{
		if (1 == 0)
		{
		}
		(string, AudienceAnimationCatalog.FaceCurve[]) tuple = variation switch
		{
			"face.withheld_approval" => ("FX_09.assess_squint", PressedLipsFace), 
			"face.mild_doubt" => ("FX_11.corner_doubt", MildDoubtFace), 
			"face.concentrated_review" => ("FX_08.brow_knit_focus", ConcentratedReviewFace), 
			_ => (null, null), 
		};
		if (1 == 0)
		{
		}
		var (variationId, array) = tuple;
		if (array == null)
		{
			return null;
		}
		if (appraisalFaceCurves.TryGetValue(variation, out var value))
		{
			return value;
		}
		List<AudienceAnimationCatalog.FaceCurve> list = new List<AudienceAnimationCatalog.FaceCurve>(array);
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		AudienceAnimationCatalog.FaceCurve[] array2 = array;
		foreach (AudienceAnimationCatalog.FaceCurve faceCurve in array2)
		{
			hashSet.Add(faceCurve.shape);
		}
		AudienceAnimationCatalog.FaceCurve[] array3 = catalog.GetFaceCurves(variationId, gender);
		if (array3 != null)
		{
			AudienceAnimationCatalog.FaceCurve[] array4 = array3;
			foreach (AudienceAnimationCatalog.FaceCurve faceCurve2 in array4)
			{
				if (faceCurve2 != null && faceCurve2.shape != null && hashSet.Add(faceCurve2.shape))
				{
					list.Add(faceCurve2);
				}
			}
		}
		return appraisalFaceCurves[variation] = list.ToArray();
	}

	internal static bool IsProposalReviewFace(string action)
	{
		int result;
		switch (action)
		{
		default:
			result = ((action == "face.awkward_look_away") ? 1 : 0);
			break;
		case "face.proposal_scrutiny":
		case "face.proposal_rationale":
		case "face.proposal_effect":
		case "face.withheld_approval":
		case "face.mild_doubt":
		case "face.concentrated_review":
		case "face.pressed_lips":
		case "face.listening_strain":
		case "face.voice_emphasis":
		case "face.review_release":
		case "face.approving_smile":
		case "face.impressed":
		case "face.questioning_brow":
		case "face.soft_realization":
			result = 1;
			break;
		}
		return (byte)result != 0;
	}

	internal bool PlayProposalReviewFace(string action, float duration, float intensity, string requestId, BackchannelVocalCue vocalCue)
	{
		return !questionTurn && TryPlayFace(action, duration, intensity, requestId, (vocalCue == BackchannelVocalCue.Legacy) ? BackchannelVocalCue.Silent : vocalCue);
	}

	internal bool PlayContextualMicroExpression(string variation, float duration, float intensity, string requestId, float? authoredIntensity = null)
	{
		return !questionTurn && !audienceSpeechTurn && TryPlayFace(variation, duration, intensity, requestId, BackchannelVocalCue.Silent, authoredIntensity: authoredIntensity);
	}

	internal static bool IsLaugh(string variation)
	{
		return variation?.StartsWith("ACT_10.laugh", StringComparison.Ordinal) ?? false;
	}

	internal string PickLaughVariation()
	{
		if (!catalog)
		{
			return null;
		}
		string result = null;
		int num = 0;
		foreach (AudienceAnimationCatalog.Entry entry in catalog.Entries)
		{
			if (IsLaugh(entry?.variationId))
			{
				AnimationClip animationClip = ((gender == AudienceGender.Female) ? entry.femaleClip : entry.maleClip);
				if ((bool)animationClip && UnityEngine.Random.Range(0, ++num) == 0)
				{
					result = entry.variationId;
				}
			}
		}
		return result;
	}

	private bool TryPlayFace(string variation, float duration, float intensity, string requestId, BackchannelVocalCue vocalCue = BackchannelVocalCue.Legacy, bool pairedWithBody = false, float? authoredIntensity = null)
	{
		bool strongBody = AudienceAnimationCatalog.IsStrongBodyReaction(target?.variation);
		bool authoredBodyFace = pairedWithBody && strongBody && variation == target.variation;
		bool strongFace = AudienceAnimationCatalog.IsStrongFaceReaction(variation);
		if (strongBody && !authoredBodyFace)
			return false;
		if (1 == 0)
		{
		}
		string text = variation switch
		{
			"face.impressed" => "FX_01.brow_surprise", 
			"face.questioning_brow" => "FX_02.one_brow_doubt", 
			"face.soft_realization" => "FX_03.aha", 
			"face.awkward_look_away" => "FX_04.awkward_look_away", 
			"face.following_smile" => "FX_06.faint_smile", 
			"AL_02.slight_head_tilt_check" => "FX_08.brow_knit_focus", 
			_ => variation, 
		};
		if (1 == 0)
		{
		}
		string text2 = text;
		int num;
		switch (text2)
		{
		default:
			num = ((text2 == "FX_13.absorbed_focus") ? 1 : 0);
			break;
		case "FX_05.brow_flash":
		case "FX_06.faint_smile":
		case "FX_07.lip_purse_think":
		case "FX_08.brow_knit_focus":
		case "FX_09.assess_squint":
		case "FX_10.lip_roll":
		case "FX_11.corner_doubt":
		case "FX_12.glance_blink":
		case "FX_14.puzzled_frown":
			num = 1;
			break;
		}
		bool flag = (byte)num != 0;
		AudienceAnimationCatalog.FaceCurve[] array = GetAppraisalFaceCurves(variation) ?? catalog.GetFaceCurves(text2, gender);
		if (array == null || array.Length == 0)
		{
			if (strongFace || authoredBodyFace)
				return false;
			flag = false;
			if (1 == 0)
			{
			}
			AudienceAnimationCatalog.FaceCurve[] array2;
			switch (variation)
			{
			case "EM_01.approving_smile":
			case "face.approving_smile":
			case "face.following_smile":
				array2 = ApprovalFace;
				break;
			case "EM_05.cold_monitoring":
			case "EM_05.skeptical_monitoring":
				array2 = CriticalFace;
				break;
			case "AL_02.slight_head_tilt_check":
				array2 = QuietCheckFace;
				break;
			case "FX_05.brow_flash":
			case "FX_12.glance_blink":
				array2 = VoiceEmphasisFace;
				break;
			case "FX_07.lip_purse_think":
			case "FX_10.lip_roll":
				array2 = PressedLipsFace;
				break;
			case "FX_08.brow_knit_focus":
			case "FX_09.assess_squint":
				array2 = ConcentratedReviewFace;
				break;
			case "FX_06.faint_smile":
				array2 = ApprovalFace;
				break;
			case "FX_11.corner_doubt":
				array2 = MildDoubtFace;
				break;
			case "FX_13.absorbed_focus":
				array2 = AbsorbedFace;
				break;
			case "face.proposal_scrutiny":
				array2 = ProposalScrutinyFace;
				break;
			case "face.proposal_rationale":
				array2 = ProposalRationaleFace;
				break;
			case "face.proposal_effect":
				array2 = ProposalEffectFace;
				break;
			case "face.withheld_approval":
				array2 = WithheldApprovalFace;
				break;
			case "face.mild_doubt":
				array2 = MildDoubtFace;
				break;
			case "face.concentrated_review":
				array2 = ConcentratedReviewFace;
				break;
			case "face.pressed_lips":
				array2 = PressedLipsFace;
				break;
			case "face.listening_strain":
				array2 = ListeningStrainFace;
				break;
			case "face.voice_emphasis":
				array2 = VoiceEmphasisFace;
				break;
			case "face.review_release":
				array2 = ReviewReleaseFace;
				break;
			case "face.impressed":
				array2 = ImpressedFace;
				break;
			case "face.questioning_brow":
				array2 = QuestioningBrowFace;
				break;
			case "face.soft_realization":
				array2 = RealizationFace;
				break;
			case "face.awkward_look_away":
				array2 = AwkwardLookFace;
				break;
			default:
				array2 = DisagreementFace;
				break;
			}
			if (1 == 0)
			{
			}
			array = array2;
		}
		FaceShape[] array3 = BindFaceCurves(array, variation);
		if (array3.Length == 0 || intensity <= 0f || (faceVariation == variation && !ambientFaceActive))
		{
			return false;
		}
		StopFaceReaction("interrupted");
		faceCurves = array;
		reactionShapes = array3;
		faceVariation = variation;
		faceAge = 0f;
		bool flag2 = variation == "EM_05.cold_monitoring" || variation == "EM_05.skeptical_monitoring" || IsProposalReviewFace(variation);
		float max;
		if (variation == "EM_05.cold_monitoring" || variation == "EM_05.skeptical_monitoring")
		{
			max = 4f;
		}
		else
		{
			max = (flag2 ? 4.8f : 1.6f);
		}
		faceDuration = authoredBodyFace ? duration :
			strongFace ? 3.4f : flag ? (text2 == "FX_14.puzzled_frown" ? 3.4f : 2.4f) : Mathf.Clamp(duration, 0.75f, max);
		faceSegmentStart = flag || strongFace || authoredBodyFace ? 0f : FaceSegmentStart(array, faceDuration);
		float referenceIntensity = authoredIntensity ?? intensity;
		faceIntensity = strongFace
			? Mathf.Clamp(referenceIntensity, .9f, 1f) * (intensity / referenceIntensity)
			: Mathf.Clamp01(intensity);
		if (text2 == "FX_14.puzzled_frown")
			faceIntensity *= 1.18f;
		faceRequestId = requestId;
		facePairedWithBody = pairedWithBody;
		faceVocalCue = vocalCue;
		if (vocalCue == BackchannelVocalCue.Legacy && Application.isPlaying && study?.Condition == "A" && !questionPaused && IsConfusionGesture(variation))
		{
			IPresentationClock presentationClock = studyClock;
			if (presentationClock != null && presentationClock.IsRunning && !presentationClock.IsPaused)
			{
				PlayConfusionReaction(variation, requestId);
			}
		}
		if (study == null || requestId == null)
		{
			return true;
		}
		faceResponseId = Guid.NewGuid().ToString("N");
		RecordFaceEvent(facePairedWithBody ? "paired_face_onset" : "motion_onset", null);
		return true;
	}

	private FaceShape[] BindFaceCurves(AudienceAnimationCatalog.FaceCurve[] curves, string variation)
	{
		bool strongExpression = AudienceAnimationCatalog.IsStrongBodyReaction(variation) ||
			AudienceAnimationCatalog.IsStrongFaceReaction(variation);
		Dictionary<string, (AnimationCurve, float)> dictionary = new Dictionary<string, (AnimationCurve, float)>(StringComparer.OrdinalIgnoreCase);
		foreach (AudienceAnimationCatalog.FaceCurve faceCurve in curves)
		{
			if (!string.IsNullOrEmpty(faceCurve?.shape))
			{
				AnimationCurve weight = faceCurve.weight;
				if (weight != null && weight.length > 0)
				{
					dictionary.TryAdd(faceCurve.shape, (weight, weight[weight.length - 1].time));
				}
			}
		}
		List<FaceShape> list = new List<FaceShape>();
		(SkinnedMeshRenderer, int, string)[] array = FaceChannels();
		for (int j = 0; j < array.Length; j++)
		{
			var (skinnedMeshRenderer, index, key) = array[j];
			if ((bool)skinnedMeshRenderer && dictionary.TryGetValue(key, out var value))
			{
				FaceShape faceShape = new FaceShape
				{
					renderer = skinnedMeshRenderer,
					index = index,
					// Emphasize expression at seating distance while preserving authored gaze and blink.
					expressionGain = strongExpression && (key.StartsWith("brow", StringComparison.OrdinalIgnoreCase) ||
						key.StartsWith("mouth", StringComparison.OrdinalIgnoreCase) ||
						key.StartsWith("cheek", StringComparison.OrdinalIgnoreCase)) ? 1.20f : 1f
				};
				(faceShape.curve, faceShape.curveDuration) = value;
				list.Add(faceShape);
			}
		}
		return list.ToArray();
	}

	private (SkinnedMeshRenderer renderer, int index, string key)[] FaceChannels()
	{
		if (faceChannels != null)
		{
			return faceChannels;
		}
		List<(SkinnedMeshRenderer, int, string)> list = new List<(SkinnedMeshRenderer, int, string)>();
		SkinnedMeshRenderer[] componentsInChildren = GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
		foreach (SkinnedMeshRenderer skinnedMeshRenderer in componentsInChildren)
		{
			Mesh sharedMesh = skinnedMeshRenderer.sharedMesh;
			if ((bool)sharedMesh)
			{
				for (int j = 0; j < sharedMesh.blendShapeCount; j++)
				{
					list.Add((skinnedMeshRenderer, j, AudienceAnimationCatalog.BlendShapeKey(sharedMesh.GetBlendShapeName(j))));
				}
			}
		}
		return faceChannels = list.ToArray();
	}

	private void RecordFaceEvent(string eventType, string reason)
	{
		study?.Record(new StudyEvent
		{
			event_type = eventType,
			request_id = faceRequestId,
			status = faceResponseId,
			agent_id = studyAgentId,
			action_code = faceVariation,
			time_sec = studyClock.ElapsedSeconds,
			intensity = faceIntensity,
			requested_duration_sec = faceDuration,
			source = (facePairedWithBody ? "LocalPairedFace" : "Face"),
			reason = reason,
			presentation_success = true
		});
	}

	private void StopFaceReaction(string reason)
	{
		ambientFaceActive = false;
		if (faceVocalCue == BackchannelVocalCue.SkepticalHum)
		{
			RecordAudienceAudio(skepticalHumClip, faceVariation, faceRequestId, 0f, "audio_suppressed", reason);
		}
		else if (faceVocalCue == BackchannelVocalCue.Confusion)
		{
			RecordAudienceAudio(ConfusionReactionClip, faceVariation, faceRequestId, 0f, "audio_suppressed", reason);
		}
		faceVocalCue = BackchannelVocalCue.Legacy;
		RestoreFaceWeights(eyelidShapes);
		RestoreFaceWeights(reactionShapes);
		bool flag = reactionShapes != null && faceCurves != null && faceAge < faceDuration && reason != "graph_destroyed";
		RestoreFaceWeights(releasingShapes);
		releasingShapes = (flag ? reactionShapes : null);
		releaseRemaining = 0.25f;
		if (faceResponseId != null)
		{
			RecordFaceEvent(facePairedWithBody ? "paired_face_offset" : "motion_offset", reason);
		}
		facePairedWithBody = false;
		faceResponseId = (faceRequestId = (faceVariation = null));
		faceCurves = null;
		reactionShapes = null;
	}

	private void RestoreNativeFacePose()
	{
		if (!nativeFaceRig || !targetAnimator)
		{
			return;
		}
		if (nativeFacePose == null)
		{
			Transform transform = FindFaceRoot(nativeFaceRig.transform);
			Transform transform2 = FindFaceRoot(targetAnimator.transform);
			if (!transform || !transform2)
			{
				nativeFacePose = Array.Empty<FaceRestPose>();
				return;
			}
			Dictionary<string, Transform> dictionary = new Dictionary<string, Transform>(StringComparer.Ordinal);
			Transform[] componentsInChildren = transform2.GetComponentsInChildren<Transform>(includeInactive: true);
			foreach (Transform transform3 in componentsInChildren)
			{
				if (transform3 != transform2)
				{
					dictionary.TryAdd(transform3.name, transform3);
				}
			}
			List<FaceRestPose> list = new List<FaceRestPose>(dictionary.Count);
			Transform[] componentsInChildren2 = transform.GetComponentsInChildren<Transform>(includeInactive: true);
			foreach (Transform transform4 in componentsInChildren2)
			{
				if (dictionary.TryGetValue(transform4.name, out var value))
				{
					list.Add(new FaceRestPose
					{
						target = value,
						position = transform4.localPosition,
						rotation = transform4.localRotation,
						scale = transform4.localScale
					});
				}
			}
			nativeFacePose = list.ToArray();
		}
		FaceRestPose[] array = nativeFacePose;
		for (int k = 0; k < array.Length; k++)
		{
			FaceRestPose faceRestPose = array[k];
			faceRestPose.target.SetLocalPositionAndRotation(faceRestPose.position, faceRestPose.rotation);
			faceRestPose.target.localScale = faceRestPose.scale;
		}
	}

	private static Transform FindFaceRoot(Transform root)
	{
		Transform[] componentsInChildren = root.GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform in componentsInChildren)
		{
			if (transform.name == "head" && (bool)transform.parent && transform.parent.name == "neck_02")
			{
				return transform;
			}
		}
		return null;
	}

	private void ApplyPhotoFacingPose()
	{
		if (Mathf.Abs(photoTorsoYaw) < 0.001f)
		{
			return;
		}
		if (!photoFacingSpine)
		{
			Transform[] componentsInChildren = GetComponentsInChildren<Transform>(includeInactive: true);
			foreach (Transform transform in componentsInChildren)
			{
				if (transform.name == "spine_01")
				{
					photoFacingSpine = transform;
					break;
				}
			}
		}
		if ((bool)photoFacingSpine)
		{
			photoFacingSpine.rotation = Quaternion.AngleAxis(photoTorsoYaw, Vector3.up) * photoFacingSpine.rotation;
		}
	}

	private bool TryGetPhotoAim(out Vector3 aim)
	{
		if (!eyelidGaze)
		{
			eyelidGaze = GetComponentInChildren<AudienceGazeController>();
		}
		if ((bool)eyelidGaze)
		{
			return eyelidGaze.TryGetPhotoSlidePoint(out aim);
		}
		aim = default;
		return false;
	}

	private void AimPhotoPhoneAtSlide()
	{
		if (!IsTakingPhoto || !mixer.IsValid() || target == null || !IsPhoto(target.variation) || !TryGetPhotoAim(out var aim))
		{
			return;
		}
		Transform transform = photoPhone.transform;
		Transform parent = transform.parent;
		if ((bool)parent && parent.name == "PhoneGripPivot")
		{
			parent = parent.parent;
		}
		if ((bool)parent)
		{
			float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.75f, mixer.GetInputWeight(target.port)));
			Vector3 toDirection = aim - transform.position;
			if (!(toDirection.sqrMagnitude < 0.0001f))
			{
				Quaternion b = Quaternion.FromToRotation(-transform.forward, toDirection);
				parent.rotation = Quaternion.Slerp(Quaternion.identity, b, t) * parent.rotation;
			}
		}
	}

	private void UpdatePhotoShutter()
	{
		if (!IsTakingPhoto || !mixer.IsValid() || target == null || target.variation != "ACT_02.photoslide" || questionPaused || (studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)) || target.shutterPlayed || target.playable.GetTime() < (double)(target.clip.length * photoShutterNormalizedTime) || mixer.GetInputWeight(target.port) < 0.5f)
		{
			return;
		}
		if (target.playable.GetSpeed() > 1.0)
		{
			target.playable.SetSpeed(1.0);
		}
		if (Application.isPlaying && (!TryGetPhotoAim(out var aim) ||
			Vector3.Angle(-photoPhone.transform.forward, aim - photoPhone.transform.position) > PhotoShutterAimTolerance))
		{
			return;
		}
		target.shutterPlayed = true;
		SlidePhotoCount++;
		if (!photoShutter)
		{
			return;
		}
		float num = photoShutterVolume * PhotoShutterGain;
		if (!Application.isPlaying)
		{
			PreviewPhotoShutter?.Invoke(this, photoShutter, num);
			return;
		}
		if (!photoAudio)
		{
			photoAudio = GetOrCreateAudienceEmitter(photoAudio, "Photo Shutter");
			photoAudio.loop = false;
			photoAudio.priority = 45;
			photoAudio.spatialBlend = 0.9f;
			photoAudio.minDistance = 3f;
			photoAudio.maxDistance = 18f;
			photoAudio.dopplerLevel = 0f;
			photoAudio.rolloffMode = AudioRolloffMode.Linear;
		}
		photoAudio.transform.position = photoPhone.transform.position;
		photoAudio.clip = photoShutter;
		photoAudio.volume = num;
		photoAudio.Play();
		RecordAudienceAudio(photoShutter, target.variation, target.studyRequestId, num);
		pendingPhotoOutput = study != null;
		photoOutputRequestId = target.studyRequestId;
		photoPlaybackStarted = AudioSettings.dspTime;
	}

	public void ApplyDeviceGrip()
	{
		if (!DeviceLookTarget || !mixer.IsValid())
		{
			return;
		}
		float num = 0f;
		foreach (Voice voice in voices)
		{
			if (voice.variation == "ACT_03.devicechecking")
			{
				num += mixer.GetInputWeight(voice.port);
			}
		}
		Transform parent = devicePhone.transform.parent;
		Quaternion quaternion = Quaternion.LookRotation(devicePhone.transform.forward, -base.transform.up);
		Quaternion quaternion2 = quaternion * Quaternion.Inverse(devicePhone.transform.rotation);
		parent.rotation = Quaternion.RotateTowards(parent.rotation, quaternion2 * parent.rotation, 25f * Mathf.Clamp01(num));
		if (gripJoints == null)
		{
			List<Transform> list = new List<Transform>();
			Transform[] componentsInChildren = GetComponentsInChildren<Transform>();
			foreach (Transform transform in componentsInChildren)
			{
				if ((transform.name.EndsWith("_02_r") || transform.name.EndsWith("_03_r")) && (transform.name.StartsWith("index_") || transform.name.StartsWith("middle_") || transform.name.StartsWith("ring_") || transform.name.StartsWith("pinky_")))
				{
					list.Add(transform);
				}
			}
			gripJoints = list.ToArray();
		}
		Transform[] array = gripJoints;
		foreach (Transform transform2 in array)
		{
			if ((bool)transform2 && transform2.childCount != 0)
			{
				Vector3 lhs = transform2.GetChild(0).position - transform2.position;
				Vector3 vector = Vector3.Cross(lhs, devicePhone.transform.forward);
				if (!(vector.sqrMagnitude < 1E-06f))
				{
					float num2 = (transform2.name.Contains("_02_") ? 45f : 35f);
					transform2.rotation = Quaternion.AngleAxis(num2 * Mathf.Clamp01(num), vector.normalized) * transform2.rotation;
				}
			}
		}
	}

	public void ReserveQuestionTurn()
	{
		questionTurn = true;
		questionGestureStarted = (questionSpeechReady = false);
		StopAction();
	}

	public bool PlayQuestionGesture()
	{
		if (!questionTurn || !IsAtBaseline || !playableGraph.IsValid() || !catalog || !catalog.TryGetClip("QS_01.raise_hand_question", gender, out var clip))
		{
			return false;
		}
		StartQuestionGesture(clip);
		return true;
	}

	internal bool BeginLiveReplyGesture()
	{
		if (questionTurn || !playableGraph.IsValid() || !catalog || !catalog.TryGetClip("QS_01.raise_hand_question", gender, out var clip))
		{
			return false;
		}
		ReserveQuestionTurn();
		StartQuestionGesture(clip, liveReply: true);
		return true;
	}

	private void StartQuestionGesture(AnimationClip clip, bool liveReply = false)
	{
		if (questionHands == null)
		{
			questionHands = new Transform[2];
			Transform[] componentsInChildren = GetComponentsInChildren<Transform>();
			foreach (Transform transform in componentsInChildren)
			{
				if (transform.name == "hand_l")
				{
					questionHands[0] = transform;
				}
				if (transform.name == "hand_r")
				{
					questionHands[1] = transform;
				}
			}
		}
		for (int j = 0; j < 2; j++)
		{
			questionHandStart[j] = (questionHandPeak[j] = (questionHands[j] ? Vector3.Dot(questionHands[j].position - base.transform.position, base.transform.up) : 0f));
		}
		questionSpeechReady = false;
		questionGestureStarted = true;
		holdLiveReplyGesture = liveReply;
		PlayClip("QS_01.raise_hand_question", clip, liveReply ? float.PositiveInfinity : clip.length, 1f, null, liveReply ? new float?(0.15f) : ((float?)null));
		target.gestureAudioPlayed = false;
		if (liveReply)
		{
			target.playable.SetSpeed(3.1500000953674316);
		}
	}

	private void UpdateQuestionSpeechCue()
	{
		if (!questionTurn || !questionGestureStarted || questionSpeechReady || questionPaused)
		{
			return;
		}
		for (int i = 0; i < 2; i++)
		{
			if ((bool)questionHands[i])
			{
				float num = Vector3.Dot(questionHands[i].position - transform.position, transform.up);
				questionHandPeak[i] = Mathf.Max(questionHandPeak[i], num);
				if (holdLiveReplyGesture && target?.variation == "QS_01.raise_hand_question" && num - questionHandStart[i] >= 0.15f)
				{
					questionSpeechReady = true;
					target.playable.SetSpeed(0.0);
					break;
				}
				if (questionHandPeak[i] - questionHandStart[i] >= 0.15f && questionHandPeak[i] - num >= 0.025f)
				{
					questionSpeechReady = true;
				}
			}
		}
	}

	public void SetQuestionPaused(bool paused)
	{
		questionPaused = paused;
		if (paused)
		{
			StopNoteAudio();
			FadeOutGestureAudio();
		}
		if (mixer.IsValid())
		{
			mixer.SetSpeed((!paused) ? 1 : 0);
		}
	}

	public void ReleaseQuestionTurn()
	{
		SetQuestionPaused(paused: false);
		if (gestureAudioDuringQuestion)
		{
			FadeOutGestureAudio();
		}
		questionTurn = false;
		questionGestureStarted = (questionSpeechReady = false);
		holdLiveReplyGesture = false;
	}

	internal void ContinueLiveReplyGesture()
	{
		holdLiveReplyGesture = false;
		if (!(target?.variation != "QS_01.raise_hand_question"))
		{
			target.playable.SetSpeed(2.25);
			remaining = Mathf.Max(0.05f, (target.clip.length - (float)target.playable.GetTime()) / 2.25f);
		}
	}

	internal void ReleaseLiveReplyTurn()
	{
		if (target?.variation == "QS_01.raise_hand_question")
		{
			remaining = float.PositiveInfinity;
			BeginTransition(core, (core != null) ? coreWeight : 0f, 0.22f);
		}
		ReleaseQuestionTurn();
	}

	private bool CreateAnimationGraph()
	{
		DestroyAnimationGraph();
		if (!targetAnimator)
		{
			targetAnimator = GetComponentInChildren<Animator>();
		}
		AnimationClip clip = idleClipOverride;
		if (!clip && (bool)catalog)
		{
			catalog.TryGetClip(defaultIdleVariation, gender, out clip);
		}
		if (!clip && (bool)catalog)
		{
			catalog.TryGetClip("BL_01.neutral_listening", gender, out clip);
		}
		if (!targetAnimator || !clip)
		{
			return false;
		}
		playableGraph = PlayableGraph.Create(name + "_ServerAudienceGraph");
		playableGraph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
		mixer = AnimationMixerPlayable.Create(playableGraph, 1);
		AnimationClipPlayable animationClipPlayable = AnimationClipPlayable.Create(playableGraph, clip);
		animationClipPlayable.SetApplyFootIK(value: false);
		animationClipPlayable.SetApplyPlayableIK(value: false);
		if (randomizeIdleStartTime)
		{
			animationClipPlayable.SetTime(UnityEngine.Random.Range(0f, clip.length));
		}
		playableGraph.Connect(animationClipPlayable, 0, mixer, 0);
		mixer.SetInputWeight(0, 1f);
		AnimationPlayableOutput output = AnimationPlayableOutput.Create(playableGraph, "AudienceAnimation", targetAnimator);
		output.SetSourcePlayable(mixer);
		playableGraph.Play();
		return true;
	}

	private AvatarMask GetUpperBodyMask()
	{
		if ((bool)upperBodyMask)
		{
			return upperBodyMask;
		}
		Transform transform = targetAnimator.transform;
		Transform transform2 = null;
		Transform[] componentsInChildren = targetAnimator.GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform3 in componentsInChildren)
		{
			if (string.Equals(transform3.name, "spine_01", StringComparison.OrdinalIgnoreCase))
			{
				transform2 = transform3;
				break;
			}
		}
		if (!transform2)
		{
			return null;
		}
		string text = transform2.name;
		Transform parent = transform2.parent;
		while (parent != transform)
		{
			text = parent.name + "/" + text;
			parent = parent.parent;
		}
		upperBodyMask = new AvatarMask
		{
			hideFlags = HideFlags.HideAndDontSave
		};
		upperBodyMask.AddTransformPath(transform, recursive: true);
		for (int j = 0; j < upperBodyMask.transformCount; j++)
		{
			string transformPath = upperBodyMask.GetTransformPath(j);
			upperBodyMask.SetTransformActive(j, transformPath == text || transformPath.StartsWith(text + "/", StringComparison.Ordinal));
		}
		upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.Root, value: false);
		upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftLeg, value: false);
		upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightLeg, value: false);
		upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftFootIK, value: false);
		upperBodyMask.SetHumanoidBodyPartActive(AvatarMaskBodyPart.RightFootIK, value: false);
		return upperBodyMask;
	}

	public bool TrySelectRandomReaction(out string action, out float duration)
	{
		action = null;
		duration = 0f;
		if (!catalog || questionTurn)
		{
			return false;
		}
		AudienceSeatAssignment component = GetComponent<AudienceSeatAssignment>();
		AudienceAnimationCatalog.Entry entry = null;
		AnimationClip animationClip = null;
		int num = 0;
		foreach (AudienceAnimationCatalog.Entry entry2 in catalog.Entries)
		{
			string text = entry2?.variationId;
			if (string.IsNullOrEmpty(text) || text == target?.variation || text.StartsWith("AP_") || text.StartsWith("QS_") || AudienceAnimationCatalog.IsClarityRecovery(text))
			{
				continue;
			}
			switch (text)
			{
			case "ACT_05.seatadjust":
			case "ACT_06.smallstretch":
			case "ACT_07.self_contact":
			case "ACT_01.typing_slide_look":
			case "ACT_08.side_conversation_r":
			case "ACT_09.note_taking":
			case "ACT_09.note_taking_long":
				continue;
			}
			if (!text.StartsWith("RX_", StringComparison.Ordinal) && !text.StartsWith("FX_", StringComparison.Ordinal) && !IsLaugh(text) && !IsSlideCheck(text) && !IsPhoto(text) && !AudienceAnimationCatalog.IsYawn(text) && !AudienceAnimationCatalog.IsReservedEvaluation(text) && !AudienceAnimationCatalog.IsOffTask(text) && (!component || component.Allows(text)))
			{
				AnimationClip animationClip2 = ((gender == AudienceGender.Female) ? entry2.femaleClip : entry2.maleClip);
				if ((bool)animationClip2 && UnityEngine.Random.Range(0, ++num) == 0)
				{
					entry = entry2;
					animationClip = animationClip2;
				}
			}
		}
		if (entry == null)
		{
			return false;
		}
		action = entry.variationId;
		duration = animationClip.length;
		return true;
	}

	internal bool TryPlayStudyListeningMotion(string requestId)
	{
		if (!isActiveAndEnabled || study == null || questionTurn || !playableGraph.IsValid() || !catalog || target != core || transitioning || ownsSeatFacing || (bool)pendingTypingClip || (bool)pendingPhotoClip || IsCheckingSlide || (faceVariation != null && !ambientFaceActive) || ((bool)vocalAudio && vocalAudio.isPlaying))
		{
			return false;
		}
		string text = core?.variation ?? defaultIdleVariation;
		if (!(text == "BL_01.neutral_listening") && !(text == "BL_03.quiet_stable_posture") && !(text == "AL_01.stable_attention"))
		{
			return false;
		}
		string variationId = ((text == "BL_03.quiet_stable_posture") ? "BL_01.neutral_listening" : "BL_03.quiet_stable_posture");
		if (!catalog.TryGetClip(variationId, gender, out var clip))
		{
			return false;
		}
		PlayClip(variationId, clip, 2.35f, 0.28f, requestId, 0.85f, sustainedQuiet: false, backgroundListening: true);
		return true;
	}

	internal void PlayOpeningActivity(string variation, float duration)
	{
		if (PlayServerVariation(variation, duration, 0.78f, null, humor: false, faceOnly: false, sustainedQuiet: false, sustainedSilence: false, logicalContradiction: false, BackchannelVocalCue.Silent))
		{
			openingVariation = variation;
			if (AudienceSeatAssignment.IsSideConversation(variation) && (bool)conversationPartner)
			{
				conversationPartner.openingVariation = variation;
			}
		}
	}

	internal void FinishOpeningActivity()
	{
		string text = openingVariation;
		openingVariation = null;
		if (text == "ACT_01.laptoptyping")
		{
			pendingTypingClip = null;
		}
		if (text != null && mixer.IsValid() && target != null)
		{
			if (AudienceSeatAssignment.IsSideConversation(text) && AudienceSeatAssignment.IsSideConversation(target.variation))
			{
				ReleaseConversationPartner();
			}
			else if (target.variation != text)
			{
				return;
			}
			FadeOutGestureAudio();
			remaining = float.PositiveInfinity;
			BeginTransition(core, (core != null) ? coreWeight : 0f, 0.6f);
		}
	}

	public void ConfigureStudy(StudyRecorder recorder, IPresentationClock clock, string agentId)
	{
		pendingComprehensionVoice = null;
		study = recorder;
		studyClock = clock;
		studyAgentId = agentId;
		int result = 0;
		if (agentId != null && agentId.StartsWith("audience_", StringComparison.Ordinal))
		{
			int.TryParse(agentId.Substring("audience_".Length), out result);
		}
		// The seated cast keeps the same starting demeanor in both study conditions.
		RestoreFaceWeights(listeningPostureShapes);
		listeningPostureFocus = result switch
		{
			2 => 0.88f,
			3 => 0.59f,
			4 => 0.74f,
			7 => 0.65f,
			9 => 0.95f,
			8 => 0.29f,
			_ => 0f,
		};
		listeningPostureSmile = result switch { 5 => 5f, 10 => 3f, _ => 0f };
		listeningPostureShapes = null;
		listeningPostureBlend = 0f;
		ambientFaceRandom = new System.Random(Animator.StringToHash($"{recorder?.SessionId}:{recorder?.Round}:{agentId ?? name}"));
		ambientFaceOrder = (string[])AmbientNeutralFaces.Clone();
		ambientFaceIndex = ambientFaceOrder.Length;
		nextAmbientFace = 10.0 + ambientFaceRandom.NextDouble() * 22.0;
		lowEngagementSince = -1.0;
		nextComprehensionAudioTime = 0.0;
		nextConfusionAudioTime = 0.0;
		nextDiscomfortAudioTime = 0.0;
		nextCriticalAudioTime = 0.0;
		nextThinkingAudioTime = 0.0;
	}

	public void CloseStudyPlayback(string reason)
	{
		ClearPendingComprehension(reason);
		StopNoteAudio();
		EndQuietConversation();
		engagementLeanTarget = 0f;
		StopVocalReaction();
		FadeOutGestureAudio();
		foreach (Voice voice in voices)
		{
			RecordStudyOffset(voice, reason);
		}
		StopFaceReaction(reason);
	}

	internal bool PlayClosingApplause(string variation)
	{
		if (!isActiveAndEnabled || !playableGraph.IsValid() || !catalog || !catalog.TryGetClip(variation, gender, out var clip))
		{
			return false;
		}
		ReleaseQuestionTurn();
		StopAction();
		PlayClip(variation, clip, float.PositiveInfinity, 1f, null, 0.24f);
		return true;
	}

	internal bool PlayClarificationReaction(bool understood, string requestId)
	{
		string variationId = (understood ? "CT_01.comprehension_nod" : "CT_05.head_tilt_recheck");
		return PlayServerVariation(variationId, understood ? 1.2f : 1.6f, 0.8f, requestId, humor: false, faceOnly: false, sustainedQuiet: false, sustainedSilence: false, logicalContradiction: false, BackchannelVocalCue.Silent, clarificationAnswer: true);
	}

	public bool PlayServerVariation(string variationId, float requestedDuration, float intensity, string studyRequestId = null, bool humor = false, bool faceOnly = false, bool sustainedQuiet = false, bool sustainedSilence = false, bool logicalContradiction = false, BackchannelVocalCue vocalCue = BackchannelVocalCue.Legacy, bool clarificationAnswer = false, bool groundedCriticalAppraisal = false, float? authoredIntensity = null)
	{
		if (questionTurn)
		{
			return false;
		}
		if (humor && !CanReactToHumor)
		{
			return false;
		}
		if (!isActiveAndEnabled || !playableGraph.IsValid() || !catalog)
		{
			return false;
		}
		AudienceSeatAssignment component = GetComponent<AudienceSeatAssignment>();
		if ((bool)component && !component.Allows(variationId))
		{
			return false;
		}
		bool flag = catalog.TryResolveClip(variationId, gender, out var clip, out var canonicalId);
		bool flag2 = ((canonicalId == "EM_05.restrained_disagreement") & flag) && !faceOnly;
		if ((faceOnly && canonicalId == "EM_05.cold_monitoring") || (!flag2 && AudienceAnimationCatalog.IsFaceReaction(canonicalId) && (((canonicalId != "EM_01.approving_smile") | faceOnly | humor) || catalog.GetFaceCurves(canonicalId, gender) == null)))
		{
			bool flag3 = PresentationSuppression(canonicalId, sustainedQuiet: false, logicalContradiction, clarificationAnswer: false, groundedCriticalAppraisal) == null && TryPlayFace(canonicalId, requestedDuration, intensity, studyRequestId, vocalCue, authoredIntensity: authoredIntensity);
			if (flag3 && (vocalCue == BackchannelVocalCue.Laugh || ((vocalCue == BackchannelVocalCue.Legacy) & humor)))
			{
				PlayLaughAudio(canonicalId, studyRequestId);
			}
			return flag3;
		}
		if (canonicalId == AudienceAnimationCatalog.PenEvidenceReview ||
			target?.variation == AudienceAnimationCatalog.PenEvidenceReview && !target.returningFromOneShot)
		{
			return false;
		}
		if (AudienceAnimationCatalog.IsClarityRecovery(target?.variation) || voices.Exists((Voice voice2) => voice2.returningFromOneShot && AudienceAnimationCatalog.IsClarityRecovery(voice2.variation)))
		{
			return false;
		}
		if (IsLaugh(target?.variation) && !target.returningFromOneShot)
		{
			return false;
		}
		if (AudienceSeatAssignment.IsSideConversation(variationId))
		{
			return TryStartConversationPair(component, requestedDuration, intensity, studyRequestId, sustainedSilence);
		}
		if (!flag)
		{
			return false;
		}
		variationId = canonicalId;
		if (AudienceAnimationCatalog.IsStrongBodyReaction(variationId))
		{
			if (IsTakingNotes || TypingLookTarget || suspendedRecording != null || IsFinishingRecording)
				return false;
			requestedDuration = clip.length;
		}
		bool deliveryDisengagement = vocalCue == BackchannelVocalCue.BoredSigh &&
			variationId == "EM_07.disengaged_negative" && study?.Condition == "A";
		string suppression = PresentationSuppression(variationId, sustainedQuiet, logicalContradiction,
			clarificationAnswer, groundedCriticalAppraisal);
		if (suppression != null && !(deliveryDisengagement &&
			suppression is "negative_evaluation_not_sustained" or "core_pose_minimum_hold" or "core_pose_minimum_dwell"))
		{
			return false;
		}
		if (humor && ambientFaceActive)
		{
			StopFaceReaction("humor_started");
		}
		if (IsSlideCheck(variationId))
		{
			StopFaceReaction("slide_check_started");
		}
		if (AudienceAnimationCatalog.IsYawn(variationId))
		{
			StopFaceReaction("yawn_started");
		}
		if (variationId == "EM_01.approving_smile" && faceVariation == variationId)
		{
			StopFaceReaction("body_clip_started");
		}
		if (study != null && study.Condition != "A" && variationId == "ACT_04.drowsynod")
		{
			drowsyStudy = study;
			drowsyScene = gameObject.scene.handle;
			drowsyRound = study.Round;
		}
		if (presentationMotionLimits && IsHeadGesture(variationId))
		{
			uint num = (uint)Animator.StringToHash(name);
			float num2 = 22f + (float)(num % 7);
			if (IsHeadNod(variationId))
			{
				headNodCooldown = num2;
			}
			else
			{
				headTiltCooldown = num2;
			}
		}
		ReleaseConversationPartner();
		if (variationId == "ACT_09.note_taking" && (bool)component && (bool)component.Seat && (bool)component.Seat.laptopAnchor && component.Seat.HasNotebook)
		{
			if (noteTakingProps == null)
			{
				noteTakingProps = new AudienceNoteTakingProps(transform);
			}
			if (!noteTakingProps.UsesLap(component.Seat))
			{
				ownsSeatFacing = true;
			}
		}
		if (IsTyping(variationId))
		{
			if (!component || !component.Seat || !component.Seat.HasLaptop || !component.Seat.laptopAnchor)
			{
				return false;
			}
			ownsSeatFacing = true;
			if (target == null || !IsTyping(target.variation))
			{
				if (!pendingTypingClip)
				{
					BeginTransition(core, (core != null) ? coreWeight : 0f);
					pendingTypingTurnSeconds = 0f;
				}
				pendingTypingClip = clip;
				pendingTypingVariation = variationId;
				pendingTypingDuration = requestedDuration;
				pendingTypingIntensity = intensity;
				pendingTypingRequestId = studyRequestId;
				return true;
			}
		}
		if (IsPhoto(variationId))
		{
			if (!component || !component.Seat)
			{
				return false;
			}
			ownsSeatFacing = true;
			if (target == null || !IsPhoto(target.variation))
			{
				if (!pendingPhotoClip)
				{
					BeginTransition(core, (core != null) ? coreWeight : 0f);
					pendingPhotoTurnSeconds = 0f;
				}
				pendingPhotoClip = clip;
				pendingPhotoVariation = variationId;
				pendingPhotoDuration = requestedDuration;
				pendingPhotoIntensity = intensity;
				pendingPhotoRequestId = studyRequestId;
				return true;
			}
		}
		pendingTypingClip = null;
		pendingPhotoClip = null;
		string variationId2 = variationId;
		AnimationClip clip2 = clip;
		bool sustainedQuiet2 = sustainedQuiet || (variationId == "AL_02.slight_head_tilt_check" && vocalCue == BackchannelVocalCue.QuietCheck);
		bool groundedCriticalAppraisal2 = groundedCriticalAppraisal;
		PlayClip(variationId2, clip2, requestedDuration, intensity, studyRequestId, null, sustainedQuiet2, backgroundListening: false, groundedCriticalAppraisal2, authoredIntensity);
		Voice voice = (awaitingPoseExit ? deferredPoseTarget : target);
		if (vocalCue != BackchannelVocalCue.Legacy && voice?.variation == variationId && (voice.vocalCue == BackchannelVocalCue.Legacy || !voice.reactionAudioConsidered || ((vocalCue == BackchannelVocalCue.QuietCheck || vocalCue == BackchannelVocalCue.BoredSigh) && voice.vocalRequestId != studyRequestId)))
		{
			voice.vocalCue = vocalCue;
			voice.vocalRequestId = studyRequestId;
			if (vocalCue == BackchannelVocalCue.QuietCheck || vocalCue == BackchannelVocalCue.BoredSigh)
			{
				voice.quietDiscomfortCue = (float)voice.playable.GetTime() + 0.6f;
				voice.reactionAudioConsidered = false;
			}
		}
		if (variationId == "AL_02.slight_head_tilt_check" && (sustainedQuiet || vocalCue == BackchannelVocalCue.QuietCheck) && voice?.variation == variationId)
		{
			TryPlayFace(variationId, 1.55f, 0.9f, studyRequestId, BackchannelVocalCue.Silent, pairedWithBody: true);
		}
		if ((variationId == "EM_05.cold_monitoring" || variationId == "EM_05.skeptical_monitoring") && study?.Condition == "A" && (followingWithCriticalAppraisal | groundedCriticalAppraisal) && (!(faceRequestId == studyRequestId) || !IsProposalReviewFace(faceVariation)))
		{
			TryPlayFace(variationId, requestedDuration, intensity, studyRequestId);
		}
		if (((vocalCue == BackchannelVocalCue.Legacy && presentationMotionLimits) & sustainedQuiet) && (variationId == "AL_02.slight_head_tilt_check" || variationId == "EM_07.closed_posture_negative") && voice?.variation == variationId && (voice.quietDiscomfortCue <= 0f || voice.quietDiscomfortRequestId != studyRequestId))
		{
			voice.quietDiscomfortCue = (float)voice.playable.GetTime() + 0.6f;
			voice.quietDiscomfortRequestId = studyRequestId;
			voice.reactionAudioConsidered = false;
		}
		if (IsLaugh(variationId) && (vocalCue == BackchannelVocalCue.Laugh || ((vocalCue == BackchannelVocalCue.Legacy) & humor)))
		{
			laughAudioDelay = Mathf.Max(0f, catalog.ComprehensionCueTime(variationId, gender));
			laughAudioVariation = variationId;
			laughAudioRequest = studyRequestId;
		}
		return true;
	}

	internal void UsePresentationMotionLimits()
	{
		presentationMotionLimits = true;
		if ((bool)catalog && AudienceExperiment.Study != null)
		{
			AudienceAnimationCatalog.RetainForStudy(catalog);
		}
		bool flag = gender == AudienceGender.Female;
		int num;
		if (name.Length > 7)
		{
			char c = name[7];
			if (c >= '1' && c <= '5')
			{
				num = name[7] - 48;
				goto IL_0074;
			}
		}
		num = 1;
		goto IL_0074;
		IL_075f:
		if (Application.isPlaying)
		{
			AudioClip[] array = new AudioClip[20]
			{
				drowsyYawnClip, drowsyBreathClip, quietDiscomfortClip, boredSighClip, slideCheckHmClip, skepticalHumClip, reservedEvaluationHumClip, comprehensionClip, confusionClip, studyConfusionBreath,
				laughClip, approvalClip, encouragingClip, realizationClip, nasalReleaseClip, interjectionBreathClip, throatClearClip, neighborWhisperClip, interjectionAhClip, risingQuestionClip
			};
			foreach (AudioClip clip in array)
			{
				LevelVocalClip(clip);
			}
		}
		return;
		IL_0074:
		int num2 = num;
		bool flag2 = num2 % 2 == 0;
		seatAdjustClip = Resources.Load<AudioClip>("Study/Audio/SeatShiftCloth");
		smallStretchClip = Resources.Load<AudioClip>("Study/Audio/SeatResettleCloth");
		notePageTurnClip = Resources.Load<AudioClip>("Study/Audio/NotePageTurn");
		penRestClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/pen_rest");
		chairCreakClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/chair_creak");
		elbowContactClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/elbow_contact");
		penClickClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/pen_click");
		sleeveClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/sleeve_reuse");
		neighborWhisperClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/neighbor_whisper");
		underlineFirstClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + (flag2 ? "underline_3_v2" : "underline_1_v2"));
		underlineSecondClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + (flag2 ? "underline_4_v2" : "underline_2_v2"));
		nasalReleaseClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + (flag ? "nasal_release_w" : "male_nasal_release"));
		ref AudioClip reference = ref interjectionBreathClip;
		string text;
		if (flag)
		{
			text = "inhale_w";
		}
		else
		{
			text = (flag2 ? "inhale_m_soft" : "inhale_m_v2");
		}
		reference = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + text);
		if (!flag)
		{
			throatClearClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + ((num2 == 4) ? "male_throat_clear" : $"throat_{1 + (num2 - 1) % 3}"));
		}
		realizationClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + ((gender == AudienceGender.Female) ? "aha_female_reuse" : "aha_male_reuse"));
		drowsyBreathClip = Resources.Load<AudioClip>("Study/Audio/DrowsyBreath");
		ref AudioClip reference2 = ref drowsyYawnClip;
		string text2;
		if (flag)
		{
			text2 = "yawn_2";
		}
		else
		{
			text2 = (flag2 ? "yawn_3" : "yawn_1");
		}
		reference2 = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + text2);
		quietDiscomfortClip = Resources.Load<AudioClip>((gender == AudienceGender.Female) ? "Study/Audio/QuietDiscomfortFemale" : "Study/Audio/QuietDiscomfortMale");
		studyConfusionBreath = Resources.Load<AudioClip>((gender == AudienceGender.Female) ? "Study/Audio/Confusion/ACT11_Natural_F_Exhale" : "Study/Audio/Confusion/ACT11_Natural_M_Exhale");
		ref AudioClip reference3 = ref boredSighClip;
		string text3;
		if (flag)
		{
			text3 = "sigh_w_quiet_new";
		}
		else
		{
			text3 = (flag2 ? "sigh_2" : "sigh_1");
		}
		reference3 = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/" + text3);
		slideCheckHmClip = ((gender == AudienceGender.Male) ? Resources.Load<AudioClip>("Study/Audio/Confusion/ACT11_Natural_Hm") : null);
		reservedEvaluationHumClip = Resources.Load<AudioClip>((gender == AudienceGender.Female) ? "Study/Audio/Confusion/EM09_ThinkingHum_Female" : "Study/Audio/Confusion/EM09_ThinkingHum_Male");
		skepticalHumClip = Resources.Load<AudioClip>(ApprovedAudio + (gender == AudienceGender.Female ? "doubt_hum_female" : "02_doubt_hum"));
		comprehensionClip = null;
		// Retain an approved, gender-matched voice for listeners without a dedicated take.
		risingQuestionClip = Resources.Load<AudioClip>(ApprovedAudio + (gender == AudienceGender.Female ? "tc_rising_W02" : "tc_rising_M01"));
		confusionClip = Resources.Load<AudioClip>("Study/Audio/Confusion/" + (gender == AudienceGender.Female ? "W03_confusion" : "M03_confusion"));
		approvalClip = Resources.Load<AudioClip>(ApprovedAudio + (gender == AudienceGender.Female ? "assent_hum_female" : "01_assent_hum"));
		string text4;
		VocalMouth vocalMouth2;
		string text5;
		if (name.Length >= 9 && name.StartsWith("Aud_", StringComparison.Ordinal) && name[4] == ((gender == AudienceGender.Female) ? 87 : 77) && name[5] == '_' && name[6] == '0')
		{
			char c = name[7];
			if (c >= '1' && c <= '5' && name[8] == '_')
			{
				text4 = $"{name[4]}{name[6]}{name[7]}";
				if (text4 == "M03" || text4 == "W03")
				{
					interjectionAhClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/tc_ah_" + name[4]);
				}
				if (text4 == "M01" || text4 == "W02" || text4 == "W03")
				{
					AudioClip personalQuestion = Resources.Load<AudioClip>(ApprovedAudio + "tc_rising_" + text4);
					if (personalQuestion) risingQuestionClip = personalQuestion;
				}
				switch (text4)
				{
				default:
					if (!(text4 == "W05"))
					{
						break;
					}
					goto case "M03";
				case "M03":
				case "W02":
				case "W03":
					encouragingClip = Resources.Load<AudioClip>("Study/Audio/ApprovedReactions/encourage_" + text4);
					break;
				}
				if (1 == 0)
				{
				}
				VocalMouth vocalMouth;
				switch (text4)
				{
				case "M01":
				case "M04":
				case "W01":
				case "W02":
				case "W05":
					vocalMouth = VocalMouth.Ah;
					break;
				case "M02":
				case "M03":
				case "M05":
				case "W03":
					vocalMouth = VocalMouth.Oh;
					break;
				default:
					vocalMouth = VocalMouth.None;
					break;
				}
				if (1 == 0)
				{
				}
				vocalMouth2 = vocalMouth;
				char c2 = name[4];
				if (1 == 0)
				{
				}
				if (vocalMouth2 != VocalMouth.Oh)
				{
					goto IL_0686;
				}
				if (c2 != 'M')
				{
					if (c2 != 'W')
					{
						goto IL_0686;
					}
					text5 = "OhUnderstandingFemale";
				}
				else
				{
					text5 = "OhUnderstanding";
				}
				goto IL_0696;
			}
		}
		goto IL_075f;
		IL_0696:
		if (1 == 0)
		{
		}
		string voicePath = "Study/Audio/Comprehension/";
		comprehensionClip = Resources.Load<AudioClip>(voicePath + text5);
		if (!comprehensionClip)
		{
			comprehensionClip = Resources.Load<AudioClip>(voicePath + text4 + "_comprehension");
			vocalMouth2 = VocalMouth.None;
		}
		PrepareComprehensionMouth(vocalMouth2);
		AudioClip personalConfusion = Resources.Load<AudioClip>("Study/Audio/Confusion/" + text4 + "_confusion");
		if (personalConfusion) confusionClip = personalConfusion;
		if (gender == AudienceGender.Female)
		{
			slideCheckHmClip = ((text4 == "W05") ? Resources.Load<AudioClip>("Study/Audio/Confusion/W05_thinking") : reservedEvaluationHumClip);
			if (text4 == "W05" && !slideCheckHmClip) slideCheckHmClip = confusionClip;
		}
		char c3 = ((name[7] == '5') ? '1' : name[7]);
		laughClip = Resources.Load<AudioClip>($"Study/Audio/Laughter/{name[4]}0{c3}_laugh");
		goto IL_075f;
		IL_0686:
		text5 = text4 + "_comprehension";
		goto IL_0696;
	}

	private static bool IsHeadTilt(string variation)
	{
		int result;
		switch (variation)
		{
		default:
			result = ((variation == "CT_06.furrowed_head_tilt") ? 1 : 0);
			break;
		case "AL_02.slight_head_tilt_check":
		case "EM_02.curious_head_tilt":
		case "CT_05.head_tilt_recheck":
			result = 1;
			break;
		}
		return (byte)result != 0;
	}

	private static bool IsHeadGesture(string variation)
	{
		return IsHeadTilt(variation) || variation == "ACT_07.self_contact" || (IsHeadNod(variation) && !AudienceAnimationCatalog.IsClarityRecovery(variation));
	}

	private static bool IsConfusionGesture(string variation)
	{
		return variation == "CT_05.confused_glance" || variation == "CT_05.head_tilt_recheck";
	}

	private static bool IsThinkingPose(string variation)
	{
		return variation == "CT_05.trying_to_understand";
	}

	private static bool IsSlideCheck(string variation)
	{
		return variation == "ACT_11.confused_01" || variation == "ACT_11.confused_02";
	}

	internal string PresentationSuppressionForCommand(string variation, bool sustainedQuiet = false, bool logicalContradiction = false, bool groundedCriticalAppraisal = false)
	{
		AnimationClip clip;
		string canonicalId;
		return ((bool)catalog && catalog.TryResolveClip(variation, gender, out clip, out canonicalId)) ? PresentationSuppression(canonicalId, sustainedQuiet, logicalContradiction, clarificationAnswer: false, groundedCriticalAppraisal) : null;
	}

	private string PresentationSuppression(string variation, bool sustainedQuiet = false, bool logicalContradiction = false, bool clarificationAnswer = false, bool groundedCriticalAppraisal = false)
	{
		if (!IsPhoto(variation) && ((bool)pendingPhotoClip || (target != null && IsPhoto(target.variation) && !target.shutterPlayed && target.playable.GetTime() < (double)(target.clip.length * photoShutterNormalizedTime + 0.25f))))
		{
			return "photo_capture_pending";
		}
		if (faceVariation == variation)
		{
			return "face_reaction_playing";
		}
		if (AudienceAnimationCatalog.IsOffTask(variation) && (IsTakingNotes || (bool)TypingLookTarget || IsTakingPhoto))
		{
			return "recording_or_photo_in_progress";
		}
		if (voices.Exists((Voice voice2) => voice2.returningFromOneShot && voice2.variation == variation))
		{
			return "one_shot_returning";
		}
		if (!presentationMotionLimits)
		{
			return null;
		}
		if (IsCheckingSlide)
		{
			return "slide_check_playing";
		}
		if (IsYawning)
		{
			return "yawn_playing";
		}
		if (IsQuietConversation && variation.StartsWith("BL_", StringComparison.Ordinal))
		{
			return "side_conversation_playing";
		}
		Voice voice = target;
		if (voice != null && voice.quietCheckEnd > 0f && !target.returningFromOneShot)
		{
			return "quiet_check_playing";
		}
		if (HasShortComprehensionNod && IsCoreVariation(variation, catalog.IsOneShot(variation)))
		{
			return "comprehension_nod_playing";
		}
		bool flag = sustainedQuiet && study?.Condition == "A" && (variation == "AL_02.slight_head_tilt_check" || variation == "EM_07.closed_posture_negative");
		if (study != null && study.Condition == "A" && !study.HasOpeningSpeechEvidence && IsConfusionGesture(variation))
		{
			return "opening_speech_evidence";
		}
		if (study != null && variation == "ACT_04.drowsynod")
		{
			if (studyClock.ElapsedSeconds < 45.0)
			{
				return "opening_listening_window";
			}
			if (study.Condition != "A" && drowsyStudy == study && drowsyScene == gameObject.scene.handle && drowsyRound == study.Round)
			{
				return "room_drowsiness_limit";
			}
		}
		bool flag2 = logicalContradiction && study?.Condition == "A" && (variation == "EM_05.restrained_disagreement" || variation == "EM_05.skeptical_monitoring");
		bool flag3 = study?.Condition == "A" && (followingWithCriticalAppraisal | groundedCriticalAppraisal) && (variation == "EM_05.cold_monitoring" || variation == "EM_05.skeptical_monitoring");
		if (!flag && !flag2 && !flag3 && studyClock != null && (variation.StartsWith("EM_05.", StringComparison.Ordinal) || variation.StartsWith("EM_06.", StringComparison.Ordinal) || variation.StartsWith("EM_07.", StringComparison.Ordinal) || variation.StartsWith("CT_06.", StringComparison.Ordinal) || variation.StartsWith("CT_07.", StringComparison.Ordinal) || variation.StartsWith("CT_08.", StringComparison.Ordinal)))
		{
			bool flag4 = variation == "EM_07.closed_posture_negative" && closedPostureEvaluationSamples >= 2;
			double num = (flag4 ? 20.0 : 30.0);
			if (studyClock.ElapsedSeconds < num)
			{
				return "opening_listening_window";
			}
			if (negativeEvaluationSamples < 2 && !flag4)
			{
				return "negative_evaluation_not_sustained";
			}
		}
		if (!flag && !clarificationAnswer && IsHeadGesture(variation) && (IsHeadNod(variation) ? headNodCooldown : headTiltCooldown) > 0f)
		{
			return "head_gesture_cooldown";
		}
		bool flag5 = study?.Condition == "A" && (variation == "AL_01.active_following" || variation == "AL_01.stable_attention");
		if (!flag && !flag5 && !flag3 && corePoseHold > 0f && core != null && core.variation != variation && !AudienceAnimationCatalog.IsFaceReaction(variation) && IsCoreVariation(variation, catalog.IsOneShot(variation)))
		{
			return "core_pose_minimum_hold";
		}
		if (!flag3 && coreAge < 5f && core != null && core.variation != variation && !AudienceAnimationCatalog.IsFaceReaction(variation) && IsCoreVariation(variation, catalog.IsOneShot(variation)))
		{
			return "core_pose_minimum_dwell";
		}
		return null;
	}

	private static bool IsCoreVariation(string variation, bool oneShot)
	{
		int result;
		if (!oneShot && !variation.StartsWith("ACT_", StringComparison.Ordinal))
		{
			switch (variation)
			{
			default:
				result = ((!(variation == "CT_03.understood_low_engagement")) ? 1 : 0);
				break;
			case "QS_01.raise_hand_question":
			case "EM_09.folded_arms_review":
			case "EM_09.folded_arms_review_compact":
			case "CT_02.closed_comprehension":
				result = 0;
				break;
			}
		}
		else
		{
			result = 0;
		}
		return (byte)result != 0;
	}

	private bool TryStartConversationPair(AudienceSeatAssignment seat, float duration, float intensity, string studyRequestId, bool duringQuiet)
	{
		if (!seat || !seat.TryGetConversationVariation(out var variation))
		{
			return false;
		}
		AudienceSeatAssignment occupant = seat.Seat.conversationPartner.Occupant;
		AudienceAnimationPlayer component = occupant.GetComponent<AudienceAnimationPlayer>();
		if (!isActiveAndEnabled || !playableGraph.IsValid() || !catalog || !component || !component.isActiveAndEnabled || component.questionTurn || !component.playableGraph.IsValid() || !component.catalog || !occupant.TryGetConversationVariation(out var variation2) || !catalog.TryResolveClip(variation, gender, out var clip, out var canonicalId) || !component.catalog.TryResolveClip(variation2, component.gender, out var clip2, out var canonicalId2))
		{
			return false;
		}
		if (conversationPartner == component)
		{
			return true;
		}
		if (duringQuiet && (PresentationSuppression(canonicalId) != null || component.PresentationSuppression(canonicalId2) != null || (bool)pendingPhotoClip || (bool)component.pendingPhotoClip || IsTakingPhoto || component.IsTakingPhoto))
		{
			return false;
		}
		ReleaseConversationPartner();
		if (component.conversationPartner != this)
		{
			component.ReleaseConversationPartner();
		}
		if (!conversationPartner)
		{
			ownsConversationAudio = true;
		}
		conversationPartner = component;
		component.conversationPartner = this;
		bool isQuietConversation = (component.IsQuietConversation = duringQuiet);
		IsQuietConversation = isQuietConversation;
		pendingTypingClip = null;
		component.pendingTypingClip = null;
		PlayClip(canonicalId, clip, duration, intensity, studyRequestId);
		component.PlayClip(canonicalId2, clip2, duration, intensity, studyRequestId);
		return true;
	}

	private void ReleaseConversationPartner()
	{
		AudienceAnimationPlayer audienceAnimationPlayer = conversationPartner;
		StopConversationAudio();
		conversationPartner = null;
		IsQuietConversation = false;
		if ((bool)audienceAnimationPlayer && !(audienceAnimationPlayer.conversationPartner != this))
		{
			audienceAnimationPlayer.StopConversationAudio();
			audienceAnimationPlayer.conversationPartner = null;
			audienceAnimationPlayer.IsQuietConversation = false;
			if (audienceAnimationPlayer.mixer.IsValid() && audienceAnimationPlayer.target != null && AudienceSeatAssignment.IsSideConversation(audienceAnimationPlayer.target.variation))
			{
				audienceAnimationPlayer.remaining = float.PositiveInfinity;
				audienceAnimationPlayer.BeginTransition(audienceAnimationPlayer.core, (audienceAnimationPlayer.core != null) ? audienceAnimationPlayer.coreWeight : 0f);
			}
		}
	}

	internal void EndQuietConversation()
	{
		if (IsQuietConversation)
		{
			ReleaseConversationPartner();
			remaining = float.PositiveInfinity;
			BeginTransition(core, (core != null) ? coreWeight : 0f);
		}
	}

	private void UpdateConversationAudio()
	{
		if (!ownsConversationAudio || !conversationPartner)
		{
			return;
		}
		float num = Mathf.Min(ConversationWeight, conversationPartner.ConversationWeight);
		if (num < 0.12f)
		{
			return;
		}
		if (!conversationAudioStarted)
		{
			conversationAudioStarted = true;
			conversationAudio = StartActionAudio(conversationAudio, "Study/Audio/SideConversation", "Quiet Side Conversation", 0.35f);
			if ((bool)conversationAudio)
			{
				conversationAudio.minDistance = 3.5f;
				conversationAudio.maxDistance = 14f;
			}
		}
		if ((bool)conversationAudio)
		{
			conversationAudio.transform.position = (transform.position + conversationPartner.transform.position) * 0.5f + Vector3.up * 1.15f;
			float num2 = Mathf.Clamp01(Mathf.Min(remaining, conversationPartner.remaining) / 0.18f);
			conversationAudio.volume = 0.35f * Mathf.InverseLerp(0.12f, 0.75f, num) * num2;
		}
	}

	private void UpdateTypingAudio(Transform laptop, float weight)
	{
		if (!laptop || weight < 0.12f)
		{
			StopActionAudio(typingAudio, "Study/Audio/LaptopTyping", ref typingAudioStarted);
			return;
		}
		if (!typingAudioStarted && IsTyping(target?.variation))
		{
			typingAudioStarted = true;
			typingAudio = StartActionAudio(typingAudio, "Study/Audio/LaptopTyping", "Quiet Laptop Typing", 0.25f, laptop.position);
		}
		if ((bool)typingAudio)
		{
			typingAudio.transform.position = laptop.position;
			typingAudio.volume = 0.25f * Mathf.InverseLerp(0.12f, 0.75f, weight) * typingAudioGain;
		}
	}

	private AudioSource StartActionAudio(AudioSource source, string clipPath, string emitterName, float maxVolume, Vector3? deskPosition = null)
	{
		AudioClip audioClip = Resources.Load<AudioClip>(clipPath);
		if (!audioClip)
		{
			return source;
		}
		if (!Application.isPlaying)
		{
			PreviewActionAudio?.Invoke(this, clipPath, audioClip);
			return source;
		}
		source = PrepareActionAudio(source, audioClip, emitterName, deskPosition);
		source.Play();
		RecordAudienceAudio(audioClip, target?.variation, target?.studyRequestId, maxVolume);
		return source;
	}

	private AudioSource PrepareActionAudio(AudioSource source, AudioClip clip, string emitterName, Vector3? deskPosition)
	{
		source = GetOrCreateAudienceEmitter(source, emitterName);
		source.loop = true;
		source.clip = clip;
		source.volume = 0f;
		if (deskPosition.HasValue)
		{
			Vector3 valueOrDefault = deskPosition.GetValueOrDefault();
			if (true)
			{
				source.transform.position = valueOrDefault;
				source.spread = 0f;
					source.minDistance = 1.25f;
					source.maxDistance = 8f;
				uint num = (uint)Animator.StringToHash(studyAgentId ?? name) % 1024u;
				source.timeSamples = (int)(clip.samples * num / 1024);
			}
		}
		return source;
	}

	private AudioSource GetOrCreateAudienceEmitter(AudioSource source, string emitterName)
	{
		if ((bool)source)
		{
			return source;
		}
		GameObject gameObject = new GameObject(emitterName);
		gameObject.transform.SetParent(transform, worldPositionStays: false);
		source = gameObject.AddComponent<AudioSource>();
		source.playOnAwake = false;
		source.spatialBlend = 1f;
		source.dopplerLevel = 0f;
		source.rolloffMode = AudioRolloffMode.Linear;
		source.minDistance = 2f;
		source.maxDistance = 10f;
		return source;
	}

	private void StopConversationAudio()
	{
		StopActionAudio(conversationAudio, "Study/Audio/SideConversation", ref conversationAudioStarted);
		ownsConversationAudio = false;
	}

	private void StopActionAudio(AudioSource source, string clipPath, ref bool started)
	{
		if (started)
		{
			if ((bool)source)
			{
				source.Stop();
			}
			if (!Application.isPlaying)
			{
				PreviewActionAudio?.Invoke(this, clipPath, null);
			}
			started = false;
		}
	}

	private void PlayClip(string variationId, AnimationClip clip, float requestedDuration, float intensity, string studyRequestId = null, float? transitionTime = null, bool sustainedQuiet = false, bool backgroundListening = false, bool groundedCriticalAppraisal = false, float? authoredIntensity = null)
	{
		bool strongAuthoredMotion = (authoredIntensity ?? intensity) >= .9f;
		if (IsPhoto(variationId))
		{
			requestedDuration = Mathf.Max(requestedDuration, clip.length * photoShutterNormalizedTime + 0.25f);
		}
		bool shortNod = presentationMotionLimits && variationId == "CT_01.comprehension_nod";
		bool flag = shortNod && studyClock != null;
		Vector2 poseHoldRange = catalog.PoseHoldRange(variationId, gender);
		if (variationId == "ACT_09.note_taking" && requestedDuration > 6f && catalog.TryGetClip("ACT_09.note_taking_long", gender, out var clip2))
		{
			clip = clip2;
			poseHoldRange = catalog.PoseHoldRange("ACT_09.note_taking_long", gender);
		}
		bool flag2 = variationId == "EM_05.cold_monitoring" && study?.Condition == "A" && (followingWithCriticalAppraisal | groundedCriticalAppraisal);
		bool flag3 = variationId == "ACT_09.note_taking" && studyClock != null && requestedDuration <= 6f;
		bool flag4 = variationId == "ACT_09.note_taking" && studyClock != null && requestedDuration > 6f && clip.isLooping;
		bool oneShot = !backgroundListening && ((shortNod | flag3) || catalog.IsOneShot(variationId));
		if (flag4 || poseHoldRange.y > poseHoldRange.x)
		{
			oneShot = false;
		}
		bool flag5 = !backgroundListening && !flag2 && IsCoreVariation(variationId, oneShot);
		bool quietCheck = (presentationMotionLimits & sustainedQuiet & oneShot) && variationId == "AL_02.slight_head_tilt_check";
		bool timedTyping = presentationMotionLimits && study?.Condition == "A" &&
			variationId == "ACT_01.laptoptyping" && requestedDuration > 0f;
		float typingSpeed = timedTyping ? Mathf.Clamp(clip.length / requestedDuration, .75f, 1.3f) : 1f;
		Voice voice = voices.Find((Voice v) => !v.poseExiting && v.variation == variationId && v.clip == clip && v.backgroundListening == backgroundListening && quietCheck == v.quietCheckEnd > 0f && shortNod == v.shortNodDuration > 0f && (!shortNod || !v.returningFromOneShot) && ((!oneShot && clip.isLooping) || v.playable.GetTime() < (double)(clip.length - 0.01f)));
		if (voice == null)
		{
			int port;
			for (port = 1; voices.Exists((Voice v) => v.port == port); port++)
			{
			}
			if (port >= mixer.GetInputCount())
			{
				mixer.SetInputCount(port + 1);
			}
			AnimationClipPlayable animationClipPlayable = AnimationClipPlayable.Create(playableGraph, clip);
			animationClipPlayable.SetApplyFootIK(value: false);
			animationClipPlayable.SetApplyPlayableIK(value: false);
			animationClipPlayable.SetSpeed(timedTyping ? typingSpeed : flag3 ? (clip.length / Mathf.Clamp(requestedDuration, 3.5f, 6f)) : ((presentationMotionLimits && study != null && IsPhoto(variationId)) ? 1.8f : 1f));
			if (flag5 && clip.isLooping && randomizeIdleStartTime && !variationId.StartsWith("AP_", StringComparison.Ordinal))
			{
				uint num = (uint)Animator.StringToHash(name + "|" + variationId);
				float num2 = Mathf.Lerp(0f, 0.08f, (float)(num & 0x3FF) / 1023f);
				animationClipPlayable.SetTime(clip.length * num2);
			}
			voice = new Voice
			{
				playable = animationClipPlayable,
				clip = clip,
				variation = variationId,
				port = port,
				oneShot = oneShot,
				backgroundListening = backgroundListening,
				shortNodDuration = (shortNod ? Mathf.Min(clip.length, Mathf.Clamp(requestedDuration, 1.2f, 1.6f)) : 0f),
				positiveStrength = ((presentationMotionLimits && variationId == "AL_01.agreement_nod") ? 0.8f : 0f),
				recoveryAudioCueTime = (((bool)catalog && AudienceAnimationCatalog.IsClarityRecovery(variationId)) ? catalog.ComprehensionCueTime(variationId, gender) : 0f),
				poseHoldRange = poseHoldRange
			};
			AudienceAnimationCatalog.Entry entry = catalog.MotionSettings(variationId);
			AvatarMask avatarMask = ((entry != null && entry.upperBodyOnly &&
				variationId != "RX_24.slow_head_shake") ? GetUpperBodyMask() : null);
			if ((bool)avatarMask)
			{
				Voice voice2 = target ?? core;
				AnimationClipPlayable playable = (AnimationClipPlayable)mixer.GetInput(0);
				voice.lowerBodyPose = AnimationClipPlayable.Create(playableGraph, voice2?.clip ?? playable.GetAnimationClip());
				voice.lowerBodyPose.SetApplyFootIK(value: false);
				voice.lowerBodyPose.SetApplyPlayableIK(value: false);
				voice.lowerBodyPose.SetTime(voice2?.playable.GetTime() ?? playable.GetTime());
				voice.lowerBodyPose.SetSpeed(0.0);
				voice.upperBodyMixer = AnimationLayerMixerPlayable.Create(playableGraph, 2);
				playableGraph.Connect(voice.lowerBodyPose, 0, voice.upperBodyMixer, 0);
				playableGraph.Connect(animationClipPlayable, 0, voice.upperBodyMixer, 1);
				voice.upperBodyMixer.SetLayerMaskFromAvatarMask(1u, avatarMask);
				voice.upperBodyMixer.SetInputWeight(0, 1f);
				voice.upperBodyMixer.SetInputWeight(1, 1f);
				playableGraph.Connect(voice.upperBodyMixer, 0, mixer, port);
			}
			else
			{
				playableGraph.Connect(animationClipPlayable, 0, mixer, port);
			}
			mixer.SetInputWeight(port, 0f);
			if (flag)
			{
				bool flag6 = gender == AudienceGender.Female;
				float num3 = clip.length * (flag6 ? 0.09f : 0.16f);
				float num4 = (voice.shortNodDuration = clip.length * (flag6 ? 0.205f : 0.36f));
				voice.authoredNod = true;
				animationClipPlayable.SetTime(num3);
				animationClipPlayable.SetSpeed((num4 - num3) / (strongAuthoredMotion ? 1.2f : 1.45f));
			}
			if (quietCheck)
			{
				bool flag7 = gender == AudienceGender.Female;
				voice.quietCheckEnd = Mathf.Min(clip.length, flag7 ? 4.5f : 3.32f);
				voice.quietCheckStart = Mathf.Clamp(flag7 ? 1.55f : 0.9f, 0f, 0.5f * voice.quietCheckEnd);
				animationClipPlayable.SetTime(voice.quietCheckStart);
				animationClipPlayable.SetSpeed((voice.quietCheckEnd - voice.quietCheckStart) / (flag7 ? 2.35f : 2.15f));
			}
			voices.Add(voice);
		}
		float num5 = Mathf.Clamp01(intensity);
		float num6 = ((shortNod && !flag) ? (num5 * 0.24f) : num5);
		if (flag5)
		{
			if (core != voice)
			{
				coreAge = 0f;
			}
			if (presentationMotionLimits && core != voice)
			{
				corePoseHold = 7f + (float)((uint)Animator.StringToHash(name) % 4u);
			}
			core = voice;
			coreWeight = num6;
		}
		ref float reference = ref remaining;
		float num7;
		if (flag5)
		{
			num7 = float.PositiveInfinity;
		}
		else
		{
			num7 = timedTyping ? clip.length / typingSpeed : oneShot ? clip.length : Mathf.Max(.2f, requestedDuration);
		}
		reference = num7;
		if (target != voice || !Mathf.Approximately(targetWeight, num6))
		{
			if (study != null && studyRequestId != null && num6 > 0f && voice.studyResponseId == null)
			{
				voice.studyResponseId = Guid.NewGuid().ToString("N");
				voice.studyRequestId = studyRequestId;
				voice.listeningFaceConsidered = false;
				study.Record(new StudyEvent
				{
					event_type = "motion_onset",
					request_id = studyRequestId,
					status = voice.studyResponseId,
					agent_id = studyAgentId,
					action_code = variationId,
					time_sec = studyClock.ElapsedSeconds,
					intensity = num5,
					presentation_success = true,
					source = "Body",
					reason = (backgroundListening ? "ambient_listening" : null)
				});
			}
			float? num8 = (AudienceAnimationCatalog.IsYawn(variationId) ? new float?((variationId == "ACT_12.yawn_01") ? 0.64f : 0.52f) : ((float?)null));
			BeginTransition(voice, num6, transitionTime ?? num8 ?? (quietCheck ? new float?(strongAuthoredMotion ? 0.35f : 0.5f) : (flag ? new float?(strongAuthoredMotion ? 0.28f : 0.4f) : (shortNod ? new float?(0.6f) : (flag2 ? new float?(0.4f) : ((float?)null))))));
		}
		if (printAnimationLog)
		{
			Debug.Log($"[청중 전환] {name}: {variationId}, 요청 {remaining:F1}s, 블렌드 {transitionDuration:F1}s", this);
		}
	}

	private void RecordStudyOffset(Voice voice, string reason)
	{
		if (voice.studyResponseId != null)
		{
			study.Record(new StudyEvent
			{
				event_type = "motion_offset",
				request_id = voice.studyRequestId,
				status = voice.studyResponseId,
				agent_id = studyAgentId,
				action_code = voice.variation,
				time_sec = studyClock.ElapsedSeconds,
				reason = reason,
				source = "Body"
			});
			voice.studyResponseId = null;
		}
	}

	private void BeginTransition(Voice next, float weight, float? duration = null)
	{
		if (target != null && target != next && target.poseHoldRange.y > target.poseHoldRange.x && target != suspendedRecording && !questionTurn && (!target.poseExiting || awaitingPoseExit))
		{
			bool flag = deferredPoseTarget != next;
			deferredPoseTarget = next;
			deferredPoseWeight = weight;
			deferredPoseBlend = duration;
			deferredPoseRemaining = remaining;
			if (next != null)
			{
				if (flag || !awaitingPoseExit)
				{
					next.queuedSpeed = next.playable.GetSpeed();
				}
				next.playable.SetSpeed(0.0);
			}
			if (!awaitingPoseExit)
			{
				StartPoseExit(target);
				awaitingPoseExit = true;
				transitioning = false;
				remaining = float.PositiveInfinity;
			}
			return;
		}
		if (awaitingPoseExit)
		{
			if (deferredPoseTarget != null && deferredPoseTarget.playable.IsValid())
			{
				deferredPoseTarget.playable.SetSpeed(deferredPoseTarget.queuedSpeed);
			}
			awaitingPoseExit = false;
			deferredPoseTarget = null;
		}
		if (next?.variation != "ACT_01.typing_slide_look")
		{
			resumeTypingClip = null;
		}
		if (suspendedRecording != null && target != suspendedRecording && next != suspendedRecording && !IsRecordingReview(next?.variation))
		{
			suspendedRecording = null;
		}
		if (next != null && next.poseExiting && next != target)
		{
			next.playable.SetTime(0.0);
			next.playable.SetSpeed(1.0);
			next.poseExiting = false;
		}
		bool flag3 = AudienceAnimationCatalog.IsClarityRecovery(target?.variation);
		if (target != next && next != core)
			ClearPendingComprehension("superseded_by_new_motion");
		if (target != null && target != next && !target.reactionAudioConsidered)
		{
			BackchannelVocalCue vocalCue = target.vocalCue;
			// Keep the same speech point eligible while the listener returns to their resting pose.
			if (next == core && study?.Condition == "A" && IsLiveSpeechVocal(vocalCue, target.variation) &&
				target.vocalRequestId != null && studyClock != null &&
				CanWaitForVocalPause(LiveSpeechVocalBlock(vocalCue, target.vocalRequestId)))
			{
				ClearPendingComprehension("superseded_by_new_motion");
				pendingComprehensionVoice = target;
				pendingComprehensionUntil = Time.unscaledTimeAsDouble + .45;
				target.reactionAudioConsidered = true;
			}
			else if (IsComprehensionVocal(vocalCue) || vocalCue == BackchannelVocalCue.Confusion || vocalCue == BackchannelVocalCue.RecheckHum || vocalCue == BackchannelVocalCue.RecheckBreath || vocalCue == BackchannelVocalCue.SkepticalHum || vocalCue == BackchannelVocalCue.ThinkingHum || vocalCue == BackchannelVocalCue.QuietCheck || vocalCue == BackchannelVocalCue.BoredSigh)
			{
				RecordAudienceAudio(null, target.variation, target.vocalRequestId, 0f, "audio_suppressed", "motion_ended_before_audio");
				target.reactionAudioConsidered = true;
			}
		}
		EnsureSeatFacingTiming();
		bool startingStrongBody = target != next && weight > 0f && AudienceAnimationCatalog.IsStrongBodyReaction(next?.variation);
		if (startingStrongBody || (target != next && AudienceAnimationCatalog.IsStrongBodyReaction(target?.variation) && facePairedWithBody))
		{
			StopFaceReaction("strong_body_transition");
			if (startingStrongBody)
				releasingShapes = null;
		}
		if (target != next && weight > 0f && !startingStrongBody)
		{
			ApplyBodyListeningFace(next);
		}
		target = next;
		if (startingStrongBody)
			TryPlayFace(next.variation, next.clip.length, 1f, next.studyRequestId, BackchannelVocalCue.Silent, pairedWithBody: true);
		targetWeight = ((next != null) ? weight : 0f);
		transitionElapsed = 0f;
		transitionDuration = Mathf.Max(0.1f, blendDuration * seatFacingTurnVariation);
		if (next != null && next.oneShot)
		{
			transitionDuration = Mathf.Min(transitionDuration, next.clip.length * 0.25f);
		}
		else if (next != null && next != core && !next.clip.isLooping)
		{
			transitionDuration = Mathf.Min(transitionDuration, Mathf.Max(presentationMotionLimits ? 0.45f : 0.2f, next.clip.length * 0.35f));
		}
		if (AudienceAnimationCatalog.IsClarityRecovery(next?.variation))
		{
			transitionDuration = Mathf.Min(presentationMotionLimits ? 0.55f : 0.28f, next.clip.length * 0.25f);
		}
		else if (flag3)
		{
			transitionDuration = (presentationMotionLimits ? 0.7f : 0.45f);
		}
		AudienceAnimationCatalog.Entry entry = ((next != null) ? catalog.MotionSettings(next.variation) : null);
		transitionDuration = Mathf.Max(0.001f, duration ?? ((entry != null && entry.blendInSeconds > 0f) ? (entry.blendInSeconds * (entry.startsNeutral ? 1f : Mathf.Min(1.15f, seatFacingTurnVariation))) : transitionDuration));
		float tangent = transitionDuration / 3f;
		tangent = LimitBlendTangent(tangent, mixer.GetInputWeight(0), idleBlend.Velocity);
		foreach (Voice voice in voices)
		{
			tangent = LimitBlendTangent(tangent, mixer.GetInputWeight(voice.port), voice.blend.Velocity);
		}
		float num2 = ((core != null && target != core) ? ((1f - targetWeight) * coreWeight) : 0f);
		idleBlend.Begin(mixer.GetInputWeight(0), 1f - targetWeight - num2, tangent);
		foreach (Voice voice2 in voices)
		{
			ref BlendWeight blend = ref voice2.blend;
			float inputWeight = mixer.GetInputWeight(voice2.port);
			float destination;
			if (voice2 == target)
			{
				destination = targetWeight;
			}
			else
			{
				destination = ((voice2 == core) ? num2 : 0f);
			}
			blend.Begin(inputWeight, destination, tangent);
		}
		transitioning = true;
	}

	private static float LimitBlendTangent(float tangent, float weight, float velocity)
	{
		return (velocity < 0f) ? Mathf.Min(tangent, weight / (0f - velocity)) : tangent;
	}

	private void StartPoseExit(Voice voice)
	{
		float speed = voice.variation == "ACT_09.note_taking" ? 1.55f / Mathf.Max(0.9f, seatFacingTurnVariation) : 1f;
		voice.poseExiting = true;
		if (voice.playable.GetTime() < voice.poseHoldRange.x)
		{
			voice.playable.SetSpeed(-speed);
			return;
		}

		// Keep the last visible pose while the authored release takes over.
		voice.poseExitSource = voice.playable;
		voice.poseExitSource.SetSpeed(0.0);
		voice.playable = AnimationClipPlayable.Create(playableGraph, voice.clip);
		voice.playable.SetApplyFootIK(false);
		voice.playable.SetApplyPlayableIK(false);
		voice.playable.SetTime(voice.poseHoldRange.y);
		voice.playable.SetSpeed(speed);
		voice.poseExitMixer = AnimationMixerPlayable.Create(playableGraph, 2);
		voice.poseExitBlendElapsed = 0f;
		ConnectVoiceInput(voice, voice.poseExitMixer);
		playableGraph.Connect(voice.poseExitSource, 0, voice.poseExitMixer, 0);
		playableGraph.Connect(voice.playable, 0, voice.poseExitMixer, 1);
		voice.poseExitMixer.SetInputWeight(0, 1f);
		voice.poseExitMixer.SetInputWeight(1, 0f);
	}

	private void ConnectVoiceInput(Voice voice, Playable input)
	{
		bool hasUpperBodyMask = voice.upperBodyMixer.IsValid();
		Playable parent = hasUpperBodyMask ? (Playable)voice.upperBodyMixer : (Playable)mixer;
		int port = hasUpperBodyMask ? 1 : voice.port;
		float weight = parent.GetInputWeight(port);
		playableGraph.Disconnect(parent, port);
		playableGraph.Connect(input, 0, parent, port);
		parent.SetInputWeight(port, weight);
	}

	private void UpdatePoseExitBlend(Voice voice, float delta)
	{
		if (!voice.poseExitMixer.IsValid())
		{
			return;
		}
		voice.poseExitBlendElapsed += Mathf.Max(0f, delta);
		if (voice.poseExitBlendElapsed >= PoseExitBlendSeconds)
		{
			playableGraph.Disconnect(voice.poseExitMixer, 1);
			ConnectVoiceInput(voice, voice.playable);
			voice.poseExitMixer.Destroy();
			voice.poseExitSource.Destroy();
			return;
		}

		float releaseWeight = Mathf.SmoothStep(0f, 1f, voice.poseExitBlendElapsed / PoseExitBlendSeconds);
		voice.poseExitMixer.SetInputWeight(0, 1f - releaseWeight);
		voice.poseExitMixer.SetInputWeight(1, releaseWeight);
	}

	private void UpdateAuthoredTransitions(float delta)
	{
		if (awaitingPoseExit && target != null && target.poseExiting)
		{
			double time = target.playable.GetTime();
			if ((target.playable.GetSpeed() < 0.0) ? (time <= 0.0) : (time >= (double)(target.clip.length - 0.002f)))
			{
				target.playable.SetTime((target.playable.GetSpeed() < 0.0) ? 0f : (target.clip.length - 0.001f));
				target.playable.SetSpeed(0.0);
				Voice voice = deferredPoseTarget;
				float weight = deferredPoseWeight;
				float? num = deferredPoseBlend;
				remaining = deferredPoseRemaining;
				awaitingPoseExit = false;
				deferredPoseTarget = null;
				voice?.playable.SetSpeed(voice.queuedSpeed);
				bool flag = target.variation == "ACT_09.note_taking";
				BeginTransition(voice, weight, num ?? (flag ? 0.29f : 0.22f));
			}
		}
		foreach (Voice voice2 in voices)
		{
			UpdatePoseExitBlend(voice2, delta);
			Vector2 poseHoldRange = voice2.poseHoldRange;
			double time2 = voice2.playable.GetTime();
			if (!voice2.poseExiting && poseHoldRange.y > poseHoldRange.x && time2 >= (double)poseHoldRange.y)
			{
				voice2.playable.SetTime((double)poseHoldRange.x + (time2 - (double)poseHoldRange.x) % (double)(poseHoldRange.y - poseHoldRange.x));
			}
		}
		if (!(target?.variation != "ACT_01.typing_slide_look") && (bool)resumeTypingClip)
		{
			bool flag2 = gender == AudienceGender.Female;
			double time3 = target.playable.GetTime();
			float num2 = (flag2 ? 50f : 57f) / 30f;
			float num3 = (flag2 ? 106f : 114f) / 30f;
			target.playable.SetSpeed((time3 >= (double)num2 && time3 < (double)num3) ? ((num3 - num2) / typingLookHoldDuration) : 1f);
			if (!(time3 < (double)(target.clip.length - 0.025f)))
			{
				AnimationClip clip = resumeTypingClip;
				float requestedDuration = resumeTypingDuration;
				string studyRequestId = resumeTypingRequest;
				resumeTypingClip = null;
				PlayClip("ACT_01.laptoptyping", clip, requestedDuration, 1f, studyRequestId, 0.22f);
				target.playable.SetTime(flag2 ? 1.0 : 2.4);
				target.playable.SetSpeed(1.0);
			}
		}
	}

	private float OneShotReturnDuration(Voice voice)
	{
		AudienceAnimationCatalog.Entry entry = catalog.MotionSettings(voice.variation);
		if (entry != null && entry.blendOutSeconds > 0f)
		{
			return entry.blendOutSeconds;
		}
		if (voice.variation == "ACT_09.note_taking")
		{
			return 0.48f;
		}
		float a;
		if (AudienceAnimationCatalog.IsClarityRecovery(voice.variation))
		{
			a = (presentationMotionLimits ? 0.7f : 0.45f);
		}
		else
		{
			a = 1.25f * seatFacingTurnVariation;
		}
		return Mathf.Min(a, voice.clip.length * 0.3f);
	}

	internal void YieldBackgroundGesture()
	{
		pendingTypingClip = null;
		if (!mixer.IsValid() || target == null)
		{
			return;
		}
		if (!target.backgroundListening && !AudienceAnimationCatalog.IsOffTask(target.variation))
		{
			string variation = target.variation;
			switch (variation)
			{
			default:
				if (!(variation == "ACT_09.note_taking"))
				{
					return;
				}
				break;
			case "ACT_05.seatadjust":
			case "ACT_06.smallstretch":
			case "ACT_07.self_contact":
			case "ACT_01.laptoptyping":
			case "ACT_01.typing_slide_look":
				break;
			}
		}
		FadeOutGestureAudio();
		float value = OneShotReturnDuration(target);
		remaining = float.PositiveInfinity;
		BeginTransition(core, (core != null) ? coreWeight : 0f, value);
	}

	internal void CancelUncapturedSlidePhoto()
	{
		pendingPhotoClip = null;
		if (mixer.IsValid() && target != null && IsPhoto(target.variation) && !target.shutterPlayed)
		{
			remaining = float.PositiveInfinity;
			BeginTransition(core, (core != null) ? coreWeight : 0f, OneShotReturnDuration(target));
		}
	}

	public void StopAction()
	{
		engagementLeanTarget = 0f;
		FadeOutGestureAudio();
		StopFaceReaction("action_stopped");
		ReleaseConversationPartner();
		pendingTypingClip = null;
		pendingPhotoClip = null;
		core = null;
		if (mixer.IsValid())
		{
			BeginTransition(null, 0f);
		}
		else
		{
			SetPhotoPhoneVisible(visible: false);
		}
	}

	private void Advance(float delta)
	{
		noteTakingProps?.RestoreArm();
		RestoreChairBackCorrection();
		RestoreEngagementLean();
		RestoreFaceWeights(eyelidShapes);
		RestoreFaceWeights(reactionShapes);
		RestoreFaceWeights(releasingShapes);
		if (releasingShapes != null && (releaseRemaining -= delta) <= 0f)
		{
			releasingShapes = null;
		}
		RestoreFaceWeights(smileShapes);
		RestoreFaceWeights(listeningPostureShapes);
		if (faceCurves != null && (faceAge += delta) >= faceDuration)
		{
			StopFaceReaction("face_finished");
		}
		if (laughAudioDelay >= 0f && (laughAudioDelay -= delta) <= 0f)
		{
			laughAudioDelay = -1f;
			PlayLaughAudio(laughAudioVariation, laughAudioRequest);
		}
		if (!mixer.IsValid())
		{
			return;
		}
		UpdateAuthoredTransitions(delta);
		if (pausedTypingVoice != null && (target != pausedTypingVoice || pausedTypingVoice.poseExiting || (typingPauseRemaining -= delta) <= 0f))
		{
			if (pausedTypingVoice.playable.IsValid() && !pausedTypingVoice.poseExiting)
			{
				pausedTypingVoice.playable.SetSpeed(typingSpeedBeforePause);
			}
			pausedTypingVoice = null;
			typingPauseRemaining = 0f;
		}
		if (pausedNoteVoice != null && (target != pausedNoteVoice || pausedNoteVoice.poseExiting || (notePauseRemaining -= delta) <= 0f))
		{
			if (pausedNoteVoice.playable.IsValid() && !pausedNoteVoice.poseExiting)
			{
				pausedNoteVoice.playable.SetSpeed(noteSpeedBeforePause);
			}
			pausedNoteVoice = null;
			notePauseRemaining = 0f;
		}
		if (pausedTypingVoice == null && pausedNoteVoice == null)
		{
			recordingLookTotal = 0f;
		}
		string text = target?.variation;
		bool flag = text == "RX_02.typing_compare" || text == "RX_14.typing_nod" || (suspendedRecording != null && IsTyping(suspendedRecording.variation)) || (target?.variation == "ACT_01.typing_slide_look" && IsAuthoredTypingPause(target.playable.GetTime()));
		typingAudioGain = Mathf.MoveTowards(typingAudioGain, (pausedTypingVoice == null && !flag) ? 1f : 0f, Mathf.Max(0f, delta) / 0.045f);
		if (target?.variation == "ACT_09.note_taking")
		{
			target.noteAge += Mathf.Max(0f, delta);
		}
		headNodCooldown = Mathf.Max(0f, headNodCooldown - delta);
		headTiltCooldown = Mathf.Max(0f, headTiltCooldown - delta);
		corePoseHold = Mathf.Max(0f, corePoseHold - delta);
		coreAge += delta;
		if (target != null && AudienceSeatAssignment.IsSideConversation(target.variation))
		{
			AudienceSeatAssignment component = GetComponent<AudienceSeatAssignment>();
			if (!component || !component.TryGetConversationVariation(out var variation) || variation != target.variation)
			{
				StopAction();
			}
		}
		UpdateSeatFacing(delta);
		Voice voice = target;
		if (voice != null && voice.oneShot && target.variation != "ACT_01.typing_slide_look")
		{
			bool flag2 = target.shortNodDuration > 0f;
			bool flag3 = target.quietCheckEnd > 0f;
			float num;
			if (flag3)
			{
				num = 0.7f;
			}
			else
			{
				num = (flag2 ? 0.75f : OneShotReturnDuration(target));
			}
			float num2;
			if (flag3)
			{
				num2 = target.quietCheckEnd;
			}
			else
			{
				num2 = (flag2 ? target.shortNodDuration : target.clip.length);
			}
			double returnStart = Mathf.Min(num2, target.clip.length - 0.002f) - num * Math.Max(0.0, target.playable.GetSpeed());
			if (target.playable.GetTime() >= returnStart)
			{
				target.returningFromOneShot = true;
				Voice voice2 = suspendedRecording;
				if (voice2 != null && IsRecordingReview(target.variation))
				{
					remaining = suspendedRecordingTime + num;
					BeginTransition(voice2, suspendedRecordingWeight, num);
				}
				else
				{
					remaining = float.PositiveInfinity;
					BeginTransition(core, (core != null) ? coreWeight : 0f, num);
				}
			}
		}
		foreach (Voice voice4 in voices)
		{
			if (voice4.positiveStrength > 0f && voice4.positiveAge < 4.2f)
			{
				voice4.positiveAge += delta;
			}
			if (voice4.variation == "CT_01.comprehension_nod" && !voice4.authoredNod)
			{
				ref float nodGain = ref voice4.nodGain;
				float nodGain2 = voice4.nodGain;
				float num4;
				if (voice4 != target || voice4.returningFromOneShot)
				{
					num4 = 0f;
				}
				else
				{
					num4 = ((voice4.shortNodDuration > 0f) ? (targetWeight / 0.24f) : 1f);
				}
				nodGain = Mathf.MoveTowards(nodGain2, num4, delta / 0.15f);
			}
			if ((!voice4.clip.isLooping || voice4.oneShot) && !voice4.poseExiting && voice4 != suspendedRecording)
			{
				double num5 = Mathf.Max(0f, voice4.clip.length - 0.001f);
				if (voice4.playable.GetTime() + (double)delta >= num5)
				{
					voice4.playable.SetTime(num5);
					voice4.playable.SetSpeed(0.0);
				}
			}
		}
		if (transitioning)
		{
			transitionElapsed += Mathf.Max(0f, delta);
			float time = Mathf.Clamp01(transitionElapsed / transitionDuration);
			mixer.SetInputWeight(0, idleBlend.Evaluate(time, transitionDuration));
			foreach (Voice voice5 in voices)
			{
				mixer.SetInputWeight(voice5.port, voice5.blend.Evaluate(time, transitionDuration));
			}
			if (transitionElapsed >= transitionDuration)
			{
				transitioning = false;
				if (suspendedRecording != null && target == suspendedRecording)
				{
					suspendedRecording.playable.SetSpeed(suspendedRecordingSpeed);
					suspendedRecording = null;
				}
				for (int num6 = voices.Count - 1; num6 >= 0; num6--)
				{
					Voice voice3 = voices[num6];
					if (voice3 != target && voice3 != core && voice3 != suspendedRecording)
					{
						RecordStudyOffset(voice3, "blend_finished");
						playableGraph.Disconnect(mixer, voice3.port);
						if (voice3.poseExitMixer.IsValid())
						{
							voice3.poseExitMixer.Destroy();
							voice3.poseExitSource.Destroy();
						}
						if (voice3.upperBodyMixer.IsValid())
						{
							voice3.upperBodyMixer.Destroy();
							voice3.lowerBodyPose.Destroy();
						}
						voice3.playable.Destroy();
						voices.RemoveAt(num6);
					}
				}
			}
		}
		if (target != null && !target.oneShot)
		{
			remaining -= delta;
			if (remaining <= 0f)
			{
				ReleaseConversationPartner();
				remaining = float.PositiveInfinity;
				BeginTransition(core, (core != null) ? coreWeight : 0f);
			}
		}
		float num7 = 0f;
		float num8 = 0f;
		foreach (Voice voice6 in voices)
		{
			if (voice6.variation == "ACT_02.photoslide")
			{
				num7 += mixer.GetInputWeight(voice6.port);
			}
			if (voice6.variation == "ACT_03.devicechecking")
			{
				num8 += mixer.GetInputWeight(voice6.port);
			}
		}
		SetPhotoPhoneVisible(num7 > 0.05f && num7 >= num8, num8 > 0.05f && num8 > num7);
	}

	private void UpdateSeatFacing(float delta)
	{
		if (!ownsSeatFacing)
		{
			return;
		}
		EnsureSeatFacingTiming();
		AudienceSeatAssignment component = GetComponent<AudienceSeatAssignment>();
		AudienceSeat audienceSeat = (component ? component.Seat : null);
		if (!audienceSeat)
		{
			pendingTypingClip = null;
			pendingPhotoClip = null;
			ownsSeatFacing = false;
			return;
		}
		if (((bool)pendingTypingClip || (target != null && IsTyping(target.variation))) && (!audienceSeat.HasLaptop || !audienceSeat.laptopAnchor))
		{
			pendingTypingClip = null;
			BeginTransition(core, (core != null) ? coreWeight : 0f);
		}
		int num;
		if (!pendingTypingClip && (target == null || !IsTyping(target.variation)))
		{
			if (IsTakingNotes && (bool)audienceSeat.laptopAnchor && audienceSeat.HasNotebook)
			{
				AudienceNoteTakingProps audienceNoteTakingProps = noteTakingProps;
				num = ((audienceNoteTakingProps == null || !audienceNoteTakingProps.UsesLap(audienceSeat)) ? 1 : 0);
			}
			else
			{
				num = 0;
			}
		}
		else
		{
			num = 1;
		}
		bool flag = (byte)num != 0;
		float num2 = 0f;
		if (mixer.IsValid())
		{
			foreach (Voice voice in voices)
			{
				if (IsPhoto(voice.variation))
				{
					num2 += mixer.GetInputWeight(voice.port);
				}
			}
		}
		bool flag2 = (bool)pendingPhotoClip || (target != null && IsPhoto(target.variation)) || num2 > 0.01f;
		AudienceSeatedPose component2 = GetComponent<AudienceSeatedPose>();
		Quaternion quaternion = (component2 ? component2.facingCorrection : Quaternion.identity);
		Quaternion quaternion2 = audienceSeat.transform.rotation;
		Vector3 aim;
		if (flag)
		{
			Vector3 forward = audienceSeat.laptopAnchor.position - audienceSeat.transform.position;
			forward.y = 0f;
			if (forward.sqrMagnitude > 0.0001f)
			{
				quaternion2 = Quaternion.LookRotation(forward, Vector3.up);
			}
		}
		else if (flag2 && TryGetPhotoAim(out aim))
		{
			Vector3 forward2 = aim - audienceSeat.transform.position;
			forward2.y = 0f;
			if (forward2.sqrMagnitude > 0.0001f)
			{
				quaternion2 = Quaternion.LookRotation(forward2, Vector3.up);
			}
		}
		Quaternion quaternion3 = quaternion2 * quaternion;
		photoTorsoYawTarget = 0f;
		if (flag2)
		{
			Quaternion quaternion4 = audienceSeat.transform.rotation * quaternion;
			float num3 = Mathf.DeltaAngle(quaternion4.eulerAngles.y, quaternion3.eulerAngles.y);
			photoTorsoYawTarget = num3 * (1f - photoRootTurnFraction);
			Vector3 eulerAngles = quaternion3.eulerAngles;
			quaternion3 = Quaternion.Euler(eulerAngles.x, quaternion4.eulerAngles.y + num3 * photoRootTurnFraction, eulerAngles.z);
		}
		bool flag3 = flag | flag2;
		float smoothTime = (flag3 ? photoTurnSmoothTime : returnTurnSmoothTime) * seatFacingTurnVariation;
		float maxSpeed = (flag3 ? photoTurnMaxSpeed : returnTurnMaxSpeed) / seatFacingTurnVariation;
		float deltaTime = Mathf.Min(0.05f, Mathf.Max(0f, delta));
		float y = Mathf.SmoothDampAngle(transform.eulerAngles.y, quaternion3.eulerAngles.y, ref seatFacingYawVelocity, smoothTime, maxSpeed, deltaTime);
		photoTorsoYaw = Mathf.SmoothDampAngle(photoTorsoYaw, photoTorsoYawTarget, ref photoTorsoYawVelocity, smoothTime, maxSpeed, deltaTime);
		Vector3 eulerAngles2 = quaternion3.eulerAngles;
		transform.rotation = Quaternion.Euler(eulerAngles2.x, y, eulerAngles2.z);
		if ((bool)component2)
		{
			transform.position = audienceSeat.transform.position - transform.rotation * Vector3.Scale(component2.localHip, transform.localScale);
		}
		float num4 = Quaternion.Angle(transform.rotation, quaternion3);
		if (pendingTypingClip)
		{
			pendingTypingTurnSeconds += deltaTime;
			if (num4 < 10f || pendingTypingTurnSeconds >= 0.75f && num4 < 25f)
			{
				AnimationClip clip = pendingTypingClip;
				pendingTypingClip = null;
				PlayClip(pendingTypingVariation, clip, pendingTypingDuration, pendingTypingIntensity, pendingTypingRequestId);
			}
		}
		float num5 = Mathf.Abs(Mathf.DeltaAngle(photoTorsoYaw, photoTorsoYawTarget));
		if (pendingPhotoClip)
		{
			pendingPhotoTurnSeconds += deltaTime;
			if (Mathf.Max(num4, num5) < 3f || pendingPhotoTurnSeconds >= 0.9f)
			{
				AnimationClip clip2 = pendingPhotoClip;
				pendingPhotoClip = null;
				PlayClip(pendingPhotoVariation, clip2, pendingPhotoDuration, pendingPhotoIntensity, pendingPhotoRequestId);
			}
		}
		if (!flag && !flag2 && num4 < 0.1f && num5 < 0.1f)
		{
			transform.rotation = quaternion3;
			seatFacingYawVelocity = 0f;
			photoTorsoYaw = (photoTorsoYawTarget = (photoTorsoYawVelocity = 0f));
			ownsSeatFacing = false;
		}
	}

	private void SetPhotoPhoneVisible(bool visible, bool deviceVisible = false)
	{
		if ((bool)photoPhone && photoPhone.activeSelf != visible)
		{
			photoPhone.SetActive(visible);
		}
		if ((bool)devicePhone && devicePhone.activeSelf != deviceVisible)
		{
			devicePhone.SetActive(deviceVisible);
		}
	}

	public void EditorReloadCatalog(AudienceAnimationCatalog updated)
	{
		if (!catalog || catalog != updated)
		{
			return;
		}
		if (mixer.IsValid())
		{
			AnimationClip clip = idleClipOverride;
			if (!clip)
			{
				catalog.TryGetClip(defaultIdleVariation, gender, out clip);
			}
			if (!clip)
			{
				catalog.TryGetClip("BL_01.neutral_listening", gender, out clip);
			}
			if ((bool)clip)
			{
				EditorReplaceInput(0, clip, oneShot: false);
			}
			foreach (Voice voice in voices)
			{
				if (catalog.TryGetClip(voice.variation, gender, out var clip2))
				{
					voice.clip = clip2;
					voice.poseHoldRange = catalog.PoseHoldRange(voice.variation, gender);
					voice.oneShot = catalog.IsOneShot(voice.variation) && voice.poseHoldRange.y <= voice.poseHoldRange.x;
					voice.playable = (voice.upperBodyMixer.IsValid() ? EditorReplaceInput(1, clip2, voice.oneShot, voice.upperBodyMixer) : EditorReplaceInput(voice.port, clip2, voice.oneShot));
					voice.recoveryAudioCueTime = catalog.ComprehensionCueTime(voice.variation, gender);
					if (voice == target && voice.oneShot && !voice.returningFromOneShot)
					{
						remaining = Mathf.Max(0f, clip2.length - (float)voice.playable.GetTime());
					}
				}
			}
		}
		if ((bool)pendingTypingClip)
		{
			catalog.TryGetClip(pendingTypingVariation, gender, out pendingTypingClip);
		}
		if ((bool)pendingPhotoClip)
		{
			catalog.TryGetClip(pendingPhotoVariation, gender, out pendingPhotoClip);
		}
		if (faceVariation != null)
		{
			RestoreFaceWeights(reactionShapes);
			AudienceAnimationCatalog.FaceCurve[] array = catalog.GetFaceCurves(faceVariation, gender);
			ref AudienceAnimationCatalog.FaceCurve[] reference = ref faceCurves;
			AudienceAnimationCatalog.FaceCurve[] array2;
			if (array != null && array.Length != 0)
			{
				array2 = array;
			}
			else
			{
				array2 = ((faceVariation == "EM_01.approving_smile") ? ApprovalFace : DisagreementFace);
			}
			reference = array2;
			reactionShapes = BindFaceCurves(faceCurves, faceVariation);
		}
	}

	private AnimationClipPlayable EditorReplaceInput(int port, AnimationClip clip, bool oneShot, Playable parent = default(Playable))
	{
		if (!parent.IsValid())
		{
			parent = mixer;
		}
		Playable input = parent.GetInput(port);
		double num = (input.IsValid() ? input.GetTime() : 0.0);
		double value = (input.IsValid() ? input.GetSpeed() : 1.0);
		float inputWeight = parent.GetInputWeight(port);
		AnimationClipPlayable animationClipPlayable = AnimationClipPlayable.Create(playableGraph, clip);
		animationClipPlayable.SetApplyFootIK(value: false);
		animationClipPlayable.SetApplyPlayableIK(value: false);
		animationClipPlayable.SetSpeed(value);
		animationClipPlayable.SetTime((oneShot || !clip.isLooping) ? Math.Min(num, clip.length) : num);
		playableGraph.Disconnect(parent, port);
		playableGraph.Connect(animationClipPlayable, 0, parent, port);
		parent.SetInputWeight(port, inputWeight);
		if (input.IsValid())
		{
			playableGraph.DestroyPlayable(input);
		}
		return animationClipPlayable;
	}

	private void DestroyAnimationGraph()
	{
		if (cullIdleTransforms && (bool)targetAnimator)
		{
			targetAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
		}
		cullIdleTransforms = false;
		RestoreChairBackCorrection();
		RestoreEngagementLean();
		engagementLean = 0f;
		CloseStudyPlayback("graph_destroyed");
		StopActionAudio(noteAudio, "Study/Audio/NoteWriting", ref noteAudioStarted);
		playingNoteAudio.Remove(this);
		RestoreFaceWeights(eyelidShapes);
		faceChannels = null;
		eyelidShapes = null;
		leftLidReference = (rightLidReference = null);
		blinkRandom = null;
		blinkAge = -1f;
		authoredBlinkHeld = false;
		RestoreFaceWeights(smileShapes);
		RestoreFaceWeights(listeningPostureShapes);
		listeningPostureShapes = null;
		listeningPostureBlend = 0f;
		ReleaseConversationPartner();
		StopActionAudio(typingAudio, "Study/Audio/LaptopTyping", ref typingAudioStarted);
		SetPhotoPhoneVisible(visible: false);
		if (playableGraph.IsValid())
		{
			playableGraph.Destroy();
		}
		if ((bool)upperBodyMask)
		{
			if (Application.isPlaying)
			{
				UnityEngine.Object.Destroy(upperBodyMask);
			}
			else
			{
				UnityEngine.Object.DestroyImmediate(upperBodyMask);
			}
			upperBodyMask = null;
		}
		voices.Clear();
		target = (core = null);
		transitioning = false;
		awaitingPoseExit = false;
		deferredPoseTarget = null;
		resumeTypingClip = null;
		suspendedRecording = null;
		idleBlend = default;
		pendingTypingClip = null;
		pendingPhotoClip = null;
		ownsSeatFacing = false;
		seatFacingYawVelocity = 0f;
		pausedTypingVoice = null;
		pausedNoteVoice = null;
		notePauseRemaining = 0f;
		typingPauseRemaining = 0f;
		recordingLookTotal = 0f;
		typingAudioGain = 1f;
		photoTorsoYaw = (photoTorsoYawTarget = (photoTorsoYawVelocity = 0f));
		photoFacingSpine = null;
		questionTurn = (questionPaused = false);
	}
}
