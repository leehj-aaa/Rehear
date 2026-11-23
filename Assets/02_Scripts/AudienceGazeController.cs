using Rehear.Evc.Audience;
using System;
using Unity.Profiling;
using UnityEngine;

[DefaultExecutionOrder(100)]
public class AudienceGazeController : MonoBehaviour, IAudienceStateReceiver, IAudienceQuestionWaitReceiver, IAudienceQuestionPhaseReceiver, IAudienceEvaluationProfileReceiver
{
	private enum GazeState
	{
		Presenter,
		Slide,
		Room,
		Authored
	}

	internal enum EyeContactStyle
	{
		None,
		Gaze,
		Nod,
		Smile,
		EvaluativeGaze,
		GazeThenAway,
		EvaluativeGazeThenAway
	}

	private static readonly ProfilerMarker GazeUpdateMarker = new ProfilerMarker("Rehear.AudienceGaze");

	private const float MaximumSlideGlance = 1.4f;

	private const float PresentationSlideGlance = 2.25f;

	private const float ContextSlideGlanceLimit = 4.8f;

	private const float MaximumRoomGlance = 0.95f;

	private const float DisengageThreshold = -0.2f;

	private const float ReengageThreshold = -0.08f;

	private const float MinimumAppraisalEngagement = -0.34f;

	internal const string SlideTransitionAction = "slide_transition_glance";

	internal const string SlideRefreshAction = "gaze_head.slide_transition_refresh";

	internal const string SlideLaserAction = "slide_laser_glance";

	internal const string AttentiveSlideAction = "gaze_head.attentive_slide_check";

	internal const string AppraisalSlideAction = "gaze_head.appraisal_slide_to_presenter";

	internal const string AppraisalPresenterAction = "gaze_head.appraisal_presenter_eye_contact";

	internal const string SlideComprehensionPrepare = "gaze_head.slide_comprehension_prepare";

	internal const string SlideComprehensionReturn = "body.slide_comprehension_return";

	internal const string EyeContactAction = "gaze_head.presenter_eye_contact";

	internal const string MutualGazeAction = "gaze_head.presenter_mutual_gaze";

	internal const string MutualGazeThenAwayAction = "gaze_head.presenter_mutual_gaze_then_away";

	internal const string BriefAversionAction = "gaze_head.presenter_brief_aversion";

	internal const string DelayedGazeReturnAction = "gaze_head.delayed_gaze_return";

	private float aversionStart;

	private float aversionEnd;
	private bool attentionDriftOverride;
	private bool attentionCueOverride;

	private Transform leftEye;

	private Transform rightEye;

	private Quaternion authoredLeftEye;

	private Quaternion authoredRightEye;

	private Quaternion eyeContactOffset = Quaternion.identity;

	private bool eyePoseApplied;

	private Transform presenterEyeTarget;

	[Header("머리 설정")]
	[Tooltip("실제 캐릭터의 머리 뼈")]
	[SerializeField]
	private Transform headBone;

	[Tooltip("머리의 정면 방향을 나타내는 빈 오브젝트. 파란색 Z축이 얼굴 정면을 향해야 합니다.")]
	[SerializeField]
	private Transform gazeForwardReference;

	[Header("시선 목표")]
	[Tooltip("발표자 또는 Main Camera")]
	[SerializeField]
	private Transform presenterTarget;

	[Tooltip("발표자료 화면 앞에 만든 시선 목표")]
	[SerializeField]
	private Transform slideTarget;

	[Header("상태 확률")]
	[SerializeField]
	[Range(0f, 1f)]
	private float presenterProbability = 0.55f;

	[SerializeField]
	[Range(0f, 1f)]
	private float slideProbability = 0.3f;

	[SerializeField]
	[Range(0f, 1f)]
	private float aroundProbability = 0.15f;

	[Header("시간 설정")]
	[SerializeField]
	private Vector2 initialDelayRange = new Vector2(0.5f, 4f);

	[SerializeField]
	private Vector2 presenterDurationRange = new Vector2(2.5f, 6f);

	[SerializeField]
	private Vector2 slideDurationRange = new Vector2(1.5f, 4f);

	[SerializeField]
	private Vector2 aroundDurationRange = new Vector2(0.8f, 2.5f);

	[Header("회전 설정")]
	[Tooltip("기존 자세 애니메이션 위에 적용할 시선 가중치")]
	[SerializeField]
	[Range(0f, 1f)]
	private float gazeWeight = 0.65f;

	[Tooltip("머리가 기존 자세에서 벗어날 수 있는 최대 각도")]
	[SerializeField]
	[Range(5f, 80f)]
	private float maximumHeadAngle = 40f;

	[Tooltip("높을수록 목표를 빠르게 바라봅니다")]
	[SerializeField]
	[Range(0.5f, 15f)]
	private float directionSmoothSpeed = 4f;

	[Tooltip("애니메이션 자세에서 시선 목표로 전환되는 속도")]
	[SerializeField]
	[Range(0.1f, 5f)]
	private float gazeBlendInSpeed = 2.2f;

	[Tooltip("시선 목표에서 원래 애니메이션 자세로 복귀하는 속도")]
	[SerializeField]
	[Range(0.1f, 5f)]
	private float gazeReleaseSpeed = 0.65f;

	[Header("개인차")]
	[Tooltip("청중마다 목표 지점이 조금 다르게 보이도록 하는 범위")]
	[SerializeField]
	private Vector3 randomTargetOffsetRange = new Vector3(0.12f, 0.08f, 0.05f);

	[Header("디버그")]
	[SerializeField]
	private bool printStateLog;

	private GazeState currentState;

	private Transform currentTarget;

	private Vector3 personalTargetOffset;

	private Vector3 roomLookPoint;

	private uint roomLookSequence;

	private Vector3 smoothedDirection;

	private Quaternion authoredHeadLocalRotation;

	private bool lastTrackingSlide;

	private bool wasCheckingSlide;

	private Quaternion displayedHeadPose;

	private Vector3 displayedHeadVelocity;

	private bool hasDisplayedHeadPose;

	private float headLiftTempo = 1f;

	private bool disengaged;

	private float ruleTimeRemaining;

	private float targetEngagement;

	private float targetClarity;

	private float targetValence;

	private float engagement;

	private float clarity;

	private bool hasServerOverride;

	private bool eyeContactOverride;

	private bool contextSlideOverride;

	private bool slideRefreshOverride;

	private bool appraisalGazeOverride;

	private bool delayedGazeReturn;

	private float appraisalPresenterHold;

	private float serverOverrideEndTime;

	private float mutualGazeUntil;

	private float mutualGazeAwayAt;

	private GazeState serverOverrideState;

	private Transform serverOverrideTarget;

	private float blendedGazeWeight;

	private float authoredNodWeight;

	private AudienceAnimationPlayer animationPlayer;

	private MeshFilter slideMesh;

	private RectTransform slideImage;

	private float slideElapsed;

	private float serverSlideElapsed;

	private float slideDuration = 1.4f;

	private float serverSlideDuration = 1.4f;

	private Vector2? serverSlideFocus;

	private SlideLaserPointer slideLaser;

	private int laserAimSequence;

	private float laserGazeUntil;

	private float comprehensionReturnUntil;

	private bool questionGenerationWaiting;

	private bool questionPhaseActive;

	private bool liveReplyWaiting;

	private bool waitingForPresentation;

	private bool waitingLooksAtSlide;

	private bool hadPriorityGaze;

	private bool presentationGazeLimits;

	private float slideRecovery;

	private bool wasRecording;

	private bool wasFinishingRecording;

	private float recordingReturnTime;

	private float criticalBias;

	private EyeContactStyle lastEyeContactStyle;

	public Transform SlideTarget => slideTarget;

	internal Transform HeadForwardReference => gazeForwardReference;

	internal Vector3 EyeContactCenter => ((bool)leftEye && (bool)rightEye) ? ((leftEye.position + rightEye.position) * 0.5f) : (gazeForwardReference.position + Vector3.up * 0.045f + gazeForwardReference.forward * 0.065f);

	public bool HasEyeContactRig => (bool)leftEye && (bool)rightEye;

	internal bool CanTakeContextGaze => CanTrackContextTarget && !disengaged && targetEngagement > -0.2f;

	internal bool CanMeetPresenterGaze => ((bool)presenterEyeTarget || (bool)presenterTarget) && CanTrackContextTarget && targetEngagement > -0.32f && !liveReplyWaiting && (!animationPlayer || (!animationPlayer.IsYawning && !animationPlayer.HoldsDisengagedPose && !animationPlayer.HasAuthoredReviewGaze));

	private bool CanTakeAppraisalGaze => CanTrackContextTarget && !liveReplyWaiting && targetEngagement > -0.34f && (!animationPlayer || (!animationPlayer.IsYawning && !animationPlayer.HasAuthoredReviewGaze));

	private bool CanTrackContextTarget => isActiveAndEnabled && (bool)headBone && (bool)gazeForwardReference && !questionPhaseActive && !questionGenerationWaiting && !waitingForPresentation && (!animationPlayer || (!animationPlayer.IsQuestionTurn && !animationPlayer.TypingLookTarget && !animationPlayer.DeviceLookTarget && !animationPlayer.IsTakingPhoto && !animationPlayer.IsTakingNotes && !animationPlayer.IsPlayingOffTask && animationPlayer.ConversationWeight <= 0.1f));

	public float CurrentGazeWeight => blendedGazeWeight;

	internal bool CanFollowSlideLaser => CanTakeContextGaze && (bool)slideTarget && (bool)slideLaser && !liveReplyWaiting && (!animationPlayer || !animationPlayer.IsYawning) && (laserAimSequence != slideLaser.AimSequence || Time.unscaledTime >= laserGazeUntil);

	internal void SetPhotoSlideSurface(RectTransform wallSurface)
	{
		if ((bool)wallSurface)
		{
			slideImage = wallSurface;
		}
	}

	internal bool TryGetPhotoSlidePoint(out Vector3 point)
	{
		if ((bool)slideImage && slideImage.gameObject.activeInHierarchy)
		{
			point = slideImage.TransformPoint(slideImage.rect.center);
			return true;
		}
		point = (slideTarget ? slideTarget.position : default(Vector3));
		return (bool)slideTarget && !slideImage;
	}

	internal void SetPresenterEyeTarget(Transform eyes)
	{
		presenterEyeTarget = eyes;
	}

	public void ConfigureTargets(Transform presenter, Transform slide)
	{
		presenterTarget = presenter;
		slideTarget = slide;
		slideImage = (slide ? (slide.Find("SlideScreen") as RectTransform) : null);
		slideMesh = (slide ? slide.GetComponent<MeshFilter>() : null);
	}

	public void SetQuestionGenerationWaiting(bool waiting)
	{
		questionGenerationWaiting = waiting;
	}

	public void SetQuestionPhaseActive(bool active)
	{
		questionPhaseActive = active;
	}

	internal bool BeginLiveReplyGaze()
	{
		liveReplyWaiting = isActiveAndEnabled && (bool)presenterTarget && (bool)headBone && (bool)gazeForwardReference;
		return liveReplyWaiting;
	}

	internal void EndLiveReplyGaze()
	{
		liveReplyWaiting = false;
	}

	internal bool TryLookUpFromTyping(float duration)
	{
		if (!isActiveAndEnabled || !headBone || !gazeForwardReference || !slideTarget || questionPhaseActive || questionGenerationWaiting || waitingForPresentation || liveReplyWaiting)
		{
			return false;
		}
		if (!animationPlayer)
		{
			animationPlayer = GetComponentInParent<AudienceAnimationPlayer>();
		}
		return (bool)animationPlayer && animationPlayer.TryPauseTypingForSlide(duration);
	}

	internal bool TryCompareRecordingWithSlide(float duration)
	{
		if (!isActiveAndEnabled || !headBone || !gazeForwardReference || !slideTarget || questionPhaseActive || questionGenerationWaiting || waitingForPresentation || liveReplyWaiting)
		{
			return false;
		}
		if (!animationPlayer)
		{
			animationPlayer = GetComponentInParent<AudienceAnimationPlayer>();
		}
		return (bool)animationPlayer && animationPlayer.TryCompareRecordingWithSlide(duration);
	}

	internal void UsePresentationGazeLimits()
	{
		presentationGazeLimits = true;
		if (!headBone)
		{
			return;
		}
		Transform[] componentsInChildren = headBone.GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform in componentsInChildren)
		{
			if (transform.name == "DEF_eye.L")
			{
				leftEye = transform;
			}
			else if (transform.name == "DEF_eye.R")
			{
				rightEye = transform;
			}
		}
	}

	internal void ConfigureSlideLaser(SlideLaserPointer laser)
	{
		slideLaser = laser;
	}

	internal bool ApplySlideLaserGaze(float duration, float x, float y)
	{
		if (!CanFollowSlideLaser || !slideLaser.TryGetWallFocus(out var _, out var _) || !ApplyServerGaze("slide_laser_glance", duration))
		{
			return false;
		}
		laserAimSequence = slideLaser.AimSequence;
		laserGazeUntil = serverOverrideEndTime;
		serverSlideFocus = new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
		return true;
	}

	internal bool PrepareSlideComprehension(float duration, float clock)
	{
		if (!CanTakeContextGaze || !slideTarget || clock < comprehensionReturnUntil)
		{
			return false;
		}
		if (lastTrackingSlide || clock < laserGazeUntil || (hasServerOverride && serverOverrideState == GazeState.Slide))
		{
			return true;
		}
		return ApplyServerGaze("slide_transition_glance", duration, clock);
	}

	internal void ReturnToPresenterForComprehension(bool slidePoint, float clock)
	{
		if ((bool)presenterTarget && (bool)headBone && (bool)gazeForwardReference && (slidePoint || lastTrackingSlide || !(clock >= laserGazeUntil) || (hasServerOverride && serverOverrideState == GazeState.Slide)))
		{
			laserGazeUntil = 0f;
			serverSlideFocus = null;
			contextSlideOverride = (eyeContactOverride = (slideRefreshOverride = false));
			appraisalGazeOverride = false;
			delayedGazeReturn = false;
			appraisalPresenterHold = 0f;
			serverOverrideState = GazeState.Presenter;
			serverOverrideTarget = presenterTarget;
			hasServerOverride = true;
			serverOverrideEndTime = (comprehensionReturnUntil = clock + 1.6f);
			SetState(GazeState.Presenter, presenterTarget);
		}
	}

	public static AudienceGazeController AttachUnconfiguredActor(GameObject actor, Transform presenter, Transform slide)
	{
		Transform[] componentsInChildren = actor.GetComponentsInChildren<Transform>(includeInactive: true);
		Transform[] array = componentsInChildren;
		foreach (Transform transform in array)
		{
			if (transform.name != "head")
			{
				continue;
			}
			GameObject gameObject = new GameObject("Gaze Reference");
			gameObject.transform.SetParent(transform, worldPositionStays: false);
			AudienceAnimationPlayer component = actor.GetComponent<AudienceAnimationPlayer>();
			Vector3 toDirection = (component ? component.HeadLocalGazeForward : Vector3.zero);
			if (toDirection.sqrMagnitude > 0.01f)
			{
				gameObject.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, toDirection);
			}
			else
			{
				Transform transform2 = Array.Find(componentsInChildren, (Transform t) => t.name == "eyes");
				Vector3 vector = (transform2 ? Vector3.ProjectOnPlane(transform2.forward, actor.transform.up) : actor.transform.forward);
				gameObject.transform.rotation = Quaternion.LookRotation((vector.sqrMagnitude > 0.01f) ? vector : actor.transform.forward, actor.transform.up);
			}
			AudienceGazeController audienceGazeController = actor.AddComponent<AudienceGazeController>();
			audienceGazeController.headBone = transform;
			audienceGazeController.gazeForwardReference = gameObject.transform;
			audienceGazeController.gazeWeight = 0.95f;
			audienceGazeController.maximumHeadAngle = 55f;
			audienceGazeController.ConfigureTargets(presenter, slide);
			audienceGazeController.ResetRuleGaze();
			return audienceGazeController;
		}
		return null;
	}

	public void SetWaitingForPresentation(bool waiting, bool lookAtSlide = false)
	{
		waitingForPresentation = waiting;
		waitingLooksAtSlide = waiting & lookAtSlide;
		ResetRuleGaze();
		if (!waiting && presentationGazeLimits)
		{
			ruleTimeRemaining = UnityEngine.Random.Range(1.8f, 4f);
		}
	}

	internal void BeginPresentationFocus(float slideSeconds)
	{
		SetWaitingForPresentation(waiting: false);
		if (!(slideSeconds <= 0f) && (bool)slideTarget)
		{
			SetState(GazeState.Slide, slideTarget);
			ruleTimeRemaining = (slideDuration = slideSeconds);
			hadPriorityGaze = false;
		}
	}

	private void Awake()
	{
		animationPlayer = GetComponentInParent<AudienceAnimationPlayer>();
		uint num = (uint)Animator.StringToHash(animationPlayer ? animationPlayer.name : name) % 17u;
		headLiftTempo = Mathf.Lerp(0.9f, 1.1f, (float)num / 16f);
	}

	private void OnEnable()
	{
		if ((bool)gazeForwardReference)
		{
			smoothedDirection = gazeForwardReference.forward;
		}
		ResetRuleGaze();
		blendedGazeWeight = 0f;
	}

	private void OnDisable()
	{
		RestoreAuthoredHeadPose();
		RestoreAuthoredEyePose();
		ResetGazeState();
	}

	private void Update()
	{
		RestoreAuthoredHeadPose();
		RestoreAuthoredEyePose();
	}

	private void RestoreAuthoredHeadPose()
	{
		if (hasDisplayedHeadPose && (bool)headBone)
		{
			headBone.localRotation = authoredHeadLocalRotation;
		}
	}

	private void RestoreAuthoredEyePose()
	{
		if (eyePoseApplied)
		{
			if ((bool)leftEye)
			{
				leftEye.localRotation = authoredLeftEye;
			}
			if ((bool)rightEye)
			{
				rightEye.localRotation = authoredRightEye;
			}
			eyePoseApplied = false;
		}
	}

	private void LateUpdate()
	{
		using (GazeUpdateMarker.Auto())
		{
			ApplyGaze(Time.deltaTime, Time.unscaledTime);
		}
	}

	public void ResetManualGaze()
	{
		ResetGazeState();
		blendedGazeWeight = 0f;
		smoothedDirection = (gazeForwardReference ? gazeForwardReference.forward : transform.forward);
		ResetRuleGaze();
	}

	private void ResetGazeState()
	{
		hasDisplayedHeadPose = false;
		displayedHeadVelocity = Vector3.zero;
		hasServerOverride = false;
		lastEyeContactStyle = EyeContactStyle.None;
		mutualGazeUntil = 0f;
		mutualGazeAwayAt = float.PositiveInfinity;
		eyeContactOffset = Quaternion.identity;
		contextSlideOverride = false;
		slideRefreshOverride = false;
		appraisalGazeOverride = false;
		delayedGazeReturn = false;
		appraisalPresenterHold = 0f;
		serverSlideFocus = null;
		laserGazeUntil = 0f;
		comprehensionReturnUntil = 0f;
		waitingForPresentation = false;
		questionPhaseActive = false;
		questionGenerationWaiting = false;
		liveReplyWaiting = false;
		hadPriorityGaze = false;
		slideRecovery = 0f;
		disengaged = false;
		lastTrackingSlide = false;
		wasCheckingSlide = false;
		wasRecording = (wasFinishingRecording = false);
		recordingReturnTime = 0f;
		engagement = (clarity = (targetEngagement = (targetClarity = (targetValence = 0f))));
	}

	public void ApplyGaze(float deltaTime, float clock)
	{
		if ((bool)animationPlayer && animationPlayer.IsApplauding)
		{
			hasDisplayedHeadPose = false;
			eyeContactOffset = Quaternion.identity;
			return;
		}
		if (headBone == null || gazeForwardReference == null)
		{
			return;
		}
		authoredHeadLocalRotation = headBone.localRotation;
		if (smoothedDirection.sqrMagnitude < 0.0001f)
		{
			smoothedDirection = gazeForwardReference.forward;
		}
		float t = 1f - Mathf.Exp((0f - deltaTime) / 1.5f);
		engagement = Mathf.Lerp(engagement, targetEngagement, t);
		clarity = Mathf.Lerp(clarity, targetClarity, t);
		if (targetEngagement <= -0.2f)
		{
			if (!disengaged && !presentationGazeLimits)
			{
				SetState(GazeState.Authored, null);
			}
			disengaged = true;
			if ((!appraisalGazeOverride || !CanTakeAppraisalGaze) && !delayedGazeReturn && !attentionCueOverride)
			{
				hasServerOverride = false;
				appraisalGazeOverride = false;
				serverOverrideTarget = null;
			}
		}
		else if (targetEngagement >= -0.08f && engagement >= -0.08f)
		{
			disengaged = false;
		}
		slideRecovery = Mathf.Max(0f, slideRecovery - deltaTime);
		UpdateServerOverride(clock);
		if (!animationPlayer)
		{
			animationPlayer = GetComponentInParent<AudienceAnimationPlayer>();
		}
		AudienceAnimationPlayer audienceAnimationPlayer = animationPlayer;
		Transform transform = (audienceAnimationPlayer ? audienceAnimationPlayer.TypingLookTarget : null);
		Transform transform2 = (audienceAnimationPlayer ? audienceAnimationPlayer.DeviceLookTarget : null);
		Transform transform3 = (audienceAnimationPlayer ? audienceAnimationPlayer.NotebookLookTarget : null);
		bool flag = (bool)audienceAnimationPlayer && audienceAnimationPlayer.IsTakingPhoto;
		bool flag2 = (bool)audienceAnimationPlayer && audienceAnimationPlayer.IsTakingNotes;
		bool flag3 = flag2 || (bool)transform;
		bool flag4 = (bool)audienceAnimationPlayer && audienceAnimationPlayer.IsFinishingRecording;
		if ((flag4 && !wasFinishingRecording) || (wasRecording && !flag3 && recordingReturnTime <= 0f))
		{
			recordingReturnTime = 0.55f;
		}
		else
		{
			recordingReturnTime = Mathf.Max(0f, recordingReturnTime - deltaTime);
		}
		wasRecording = flag3;
		wasFinishingRecording = flag4;
		bool flag5 = ((bool)transform || (bool)transform2) | flag | flag2;
		bool flag6 = (bool)audienceAnimationPlayer && audienceAnimationPlayer.IsQuestionTurn;
		bool flag7 = (questionGenerationWaiting || questionPhaseActive) && (bool)presenterTarget;
		bool flag8 = liveReplyWaiting && (bool)presenterTarget && !flag5 && !flag6 && (!audienceAnimationPlayer || (!audienceAnimationPlayer.IsCheckingSlide && !audienceAnimationPlayer.IsYawning && audienceAnimationPlayer.ConversationWeight <= 0.1f));
		float num = (((bool)audienceAnimationPlayer && (bool)slideTarget && !flag7 && !flag6) ? audienceAnimationPlayer.RecordingSlideWeight : 0f);
		bool flag9 = num > 0f;
		bool flag10 = (bool)audienceAnimationPlayer && (audienceAnimationPlayer.ConversationWeight > 0.1f || audienceAnimationPlayer.IsYawning || audienceAnimationPlayer.IsPlayingOffTask || audienceAnimationPlayer.HoldsDisengagedPose || audienceAnimationPlayer.HasAuthoredReviewGaze);
		Transform transform4;
		if (flag7 || flag6 || flag10)
		{
			transform4 = null;
		}
		else if (presentationGazeLimits)
		{
			if ((bool)transform)
			{
				transform4 = transform;
			}
			else
			{
				transform4 = (transform2 ? transform2 : transform3);
			}
		}
		else
		{
			transform4 = (audienceAnimationPlayer ? audienceAnimationPlayer.LapNotebookLookTarget : null);
		}
		bool flag11 = (bool)transform4 && !flag9;
		bool flag12 = (disengaged && !presentationGazeLimits && !appraisalGazeOverride) | flag5 | flag10;
		bool flag13 = (bool)audienceAnimationPlayer && audienceAnimationPlayer.IsCheckingSlide && (bool)slideTarget && !flag5 && !flag7 && !flag6;
		if (wasCheckingSlide && !flag13 && !flag5 && !flag7 && !flag6 && !hasServerOverride && clock >= laserGazeUntil)
		{
			HoldPresenterAfterSlide();
		}
		wasCheckingSlide = flag13;
		Vector3 worldPoint = Vector3.zero;
		Vector2 focus = default;
		bool flag14 = !flag8 && clock < laserGazeUntil && (bool)slideLaser && slideLaser.AimSequence == laserAimSequence && CanTakeContextGaze && slideLaser.TryGetWallFocus(out focus, out worldPoint);
		if (flag14)
		{
			laserGazeUntil = Mathf.Max(laserGazeUntil, clock + 0.55f);
			if (hasServerOverride && contextSlideOverride && serverOverrideState == GazeState.Slide)
			{
				serverSlideFocus = focus;
				serverOverrideEndTime = laserGazeUntil;
			}
		}
		else if (laserGazeUntil > 0f && ((clock >= laserGazeUntil || !slideLaser || !slideLaser.IsHeld || slideLaser.AimSequence != laserAimSequence || !CanTakeContextGaze) | flag8))
		{
			laserGazeUntil = 0f;
			if (!hasServerOverride || serverOverrideState == GazeState.Presenter)
			{
				HoldPresenterAfterSlide();
			}
		}
		float num2 = (((bool)audienceAnimationPlayer && !flag5 && !flag7 && !flag6) ? audienceAnimationPlayer.QuietCheckWeight : 0f);
		bool flag15 = (bool)audienceAnimationPlayer && (audienceAnimationPlayer.HasShortComprehensionNod || num2 > 0f) && (bool)presenterTarget && !hasServerOverride && !flag12 && !flag14 && !flag13;
		bool flag16 = presentationGazeLimits && (bool)audienceAnimationPlayer && audienceAnimationPlayer.TracksPresentationDuringReaction && (bool)presenterTarget && !waitingForPresentation && !flag7 && !flag6 && !flag8 && !flag5 && !flag14;
		float num3 = ((flag16 && (bool)slideTarget) ? audienceAnimationPlayer.ApprovalSlideLookWeight : 0f);
		if (flag16 && (bool)slideTarget && audienceAnimationPlayer.CanKeepContextSlideDuringReaction && hasServerOverride && contextSlideOverride && serverOverrideState == GazeState.Slide)
		{
			num3 = 1f;
		}
		bool flag17 = clock < mutualGazeUntil && CanMeetPresenterGaze && !flag14;
		bool flag18 = flag17 && clock >= mutualGazeAwayAt;
		bool flag19 = ((waitingForPresentation | flag7) || hasServerOverride) | flag12 | flag6 | flag14 | flag13 | flag15 | flag17 | flag16;
		if (!flag19)
		{
			if (hadPriorityGaze)
			{
				ResetRuleGaze();
			}
			ruleTimeRemaining -= deltaTime;
			if (ruleTimeRemaining <= 0f)
			{
				SelectNextRuleState();
			}
		}
		hadPriorityGaze = flag19;
		Transform transform5 = (hasServerOverride ? serverOverrideTarget : currentTarget);
		if (flag12)
		{
			transform5 = null;
		}
		if (flag6 | flag15)
		{
			transform5 = presenterTarget;
		}
		if (flag14 | flag13)
		{
			transform5 = slideTarget;
		}
		if (flag11)
		{
			transform5 = transform4;
		}
		bool flag20 = (bool)presenterTarget && presentationGazeLimits && (bool)audienceAnimationPlayer && audienceAnimationPlayer.HasAnchoredListeningPose && !flag12 && (!transform5 || transform5 == presenterTarget);
		bool flag21 = (bool)presenterTarget && (bool)audienceAnimationPlayer && audienceAnimationPlayer.IsSkepticalHeadShake && !flag5 && !flag6 && !flag14;
		if (flag20 | flag21)
		{
			transform5 = presenterTarget;
		}
		GazeState gazeState = (flag13 ? GazeState.Slide : (hasServerOverride ? serverOverrideState : currentState));
		bool flag22 = presentationGazeLimits && gazeState == GazeState.Room && !flag12 && !waitingForPresentation && !flag7 && !flag8 && !flag15 && !flag17 && !transform5;
		authoredNodWeight = (((bool)audienceAnimationPlayer && !flag5 && !flag7 && !flag6) ? audienceAnimationPlayer.HeadNodWeight : 0f);
		authoredNodWeight = (flag14 ? 0f : Mathf.Max(authoredNodWeight, num2 * 0.8f));
		float num4 = ((clock < comprehensionReturnUntil) ? 1f : Mathf.Lerp(1f, 0.55f, authoredNodWeight));
		float num5 = (((bool)transform5 | flag22) ? (gazeWeight * num4 * (audienceAnimationPlayer ? (1f - audienceAnimationPlayer.ConversationWeight) : 1f)) : 0f);
		if (flag14)
		{
			num5 = 1f;
		}
		else if (flag20)
		{
			num5 = Mathf.Max(num5, 0.87f);
		}
		else if (flag21)
		{
			num5 = 0.4f;
		}
		else if (flag13)
		{
			num5 *= 0.65f;
		}
		else if (slideRefreshOverride && (bool)transform5 && transform5 == slideTarget)
		{
			num5 = Mathf.Min(1f, num5 + 0.12f * num4);
		}
		if (flag11)
		{
			num5 = 1f;
		}
		else if (flag22)
		{
			num5 = Mathf.Max(0.75f, gazeWeight);
		}
		if (flag)
		{
			num5 = 0f;
		}
		Vector3 point = default;
		bool flag23 = flag && !flag7 && !flag6 && TryGetPhotoSlidePoint(out point);
		if (waitingForPresentation && !flag7)
		{
			if (flag11)
			{
				transform5 = transform4;
			}
			else
			{
				transform5 = ((waitingLooksAtSlide && !flag5) ? slideTarget : null);
			}
			if (flag11)
			{
				num5 = 0.85f;
			}
			else
			{
				num5 = (transform5 ? (gazeWeight * 0.85f) : 0f);
			}
		}
		if (flag7)
		{
			transform5 = presenterTarget;
			num5 = gazeWeight;
		}
		else if (flag23)
		{
			transform5 = (slideImage ? slideImage.transform : slideTarget);
			num5 = Mathf.Max(0.9f, gazeWeight);
		}
		else if (flag8)
		{
			transform5 = presenterTarget;
			num5 = gazeWeight * num4;
		}
		else if (flag9 && !flag14)
		{
			transform5 = slideTarget;
			num5 = Mathf.Max(0.9f, gazeWeight) * (transform4 ? 1f : num);
		}
		else if (flag16)
		{
			transform5 = ((num3 > 0f) ? slideTarget : presenterTarget);
			num5 = Mathf.Max(0.9f, gazeWeight);
		}
		else if (flag17)
		{
			Transform transform6 = (presenterEyeTarget ? presenterEyeTarget : presenterTarget);
			transform5 = ((flag18 && (bool)slideTarget) ? slideTarget : transform6);
			num5 = (flag18 ? 0.85f : 1f) * num4;
		}
		float num6;
		if (num5 > blendedGazeWeight)
		{
			num6 = gazeBlendInSpeed;
		}
		else
		{
			num6 = ((!transform5) ? Mathf.Max(gazeReleaseSpeed, 5f) : gazeReleaseSpeed);
		}
		if ((flag9 && !flag14) | flag16)
		{
			num6 = Mathf.Max(num6, 7f);
		}
		blendedGazeWeight = Mathf.MoveTowards(blendedGazeWeight, num5, Mathf.Max(0f, deltaTime) * num6);
		bool flag24 = ((bool)transform5 | flag22) && num5 > 0.0001f;
		bool flag25 = (flag16 ? (num3 > 0f) : (!flag17 && ((flag23 | flag9 | flag14) || (!flag7 && !flag6 && gazeState == GazeState.Slide && transform5 == slideTarget))));
		bool readingWall = flag25 && hasServerOverride && contextSlideOverride;
		Vector3? target = null;
		Vector3 vector2;
		if (flag24)
		{
			lastTrackingSlide = flag25;
			Vector3 vector = (flag11 ? Vector3.zero : personalTargetOffset);
			if (flag17 || (hasServerOverride && eyeContactOverride))
			{
				vector = Vector3.zero;
			}
			if (transform5 == presenterTarget)
			{
				vector *= Mathf.Lerp(1f, 0.15f, Mathf.Max(0f, engagement));
			}
			if (flag22)
			{
				vector2 = roomLookPoint;
			}
			else
			{
				vector2 = ((transform5 == presenterTarget && (bool)presenterEyeTarget) ? (presenterEyeTarget.position + vector) : (transform5.position + vector));
			}
			if (flag11 && transform5 == transform)
			{
				vector2 = transform.TransformPoint(new Vector3(0f, 0.14f, 0.07f));
			}
			if (flag23)
			{
				vector2 = point;
			}
			else if (flag14)
			{
				// Follow the pointing region without raising the gaze to the display frame.
				if (slideImage)
				{
					Rect rect = slideImage.rect;
					vector2 = slideImage.TransformPoint(new Vector3(
						Mathf.Lerp(rect.xMin, rect.xMax, Mathf.Clamp(focus.x, .08f, .92f)),
						Mathf.Lerp(rect.yMin, rect.yMax, Mathf.Clamp(focus.y, .10f, .85f))));
				}
				else
				{
					vector2 = worldPoint;
				}
			}
			else if (flag9)
			{
				vector2 = (transform4 ? Vector3.Lerp(transform4.position, slideTarget.position, num) : slideTarget.position);
			}
			else if (flag16)
			{
				Vector3 vector3 = (presenterEyeTarget ? presenterEyeTarget.position : presenterTarget.position);
				Vector3 b = (flag25 ? SlideScanTarget(0.5f) : vector3);
				vector2 = Vector3.Lerp(vector3, b, num3);
			}
			else if (flag25)
			{
				if (hasServerOverride)
				{
					serverSlideElapsed += deltaTime;
					Vector2? vector4 = serverSlideFocus;
					if (vector4.HasValue)
					{
						Vector2 valueOrDefault = vector4.GetValueOrDefault();
						if ((bool)slideImage)
						{
							Rect rect = slideImage.rect;
							vector2 = slideImage.TransformPoint(new Vector3(Mathf.Lerp(rect.xMin, rect.xMax, valueOrDefault.x), Mathf.Lerp(rect.yMin, rect.yMax, valueOrDefault.y)));
							goto IL_0fd0;
						}
					}
					vector2 = SlideScanTarget(serverSlideElapsed / serverSlideDuration, readingWall);
				}
				else
				{
					slideElapsed += deltaTime;
					vector2 = SlideScanTarget(slideElapsed / slideDuration);
				}
			}
			goto IL_0fd0;
		}
		goto IL_12f3;
		IL_12f3:
		Quaternion quaternion = Quaternion.identity;
		Quaternion quaternion2 = Quaternion.identity;
		if ((bool)audienceAnimationPlayer && !flag5 && !flag7 && !flag6 && !flag25)
		{
			float understandingNodPitch = audienceAnimationPlayer.UnderstandingNodPitch;
			Vector3 axis = Vector3.Cross(Vector3.up, gazeForwardReference.forward);
			if (understandingNodPitch > 0.001f && axis.sqrMagnitude > 0.001f)
			{
				quaternion = Quaternion.AngleAxis(understandingNodPitch, axis);
			}
			if (audienceAnimationPlayer.Gender == AudienceGender.Male && num2 > 0f)
			{
				quaternion2 = Quaternion.AngleAxis(11f * num2, gazeForwardReference.forward);
			}
		}
		if (blendedGazeWeight <= 0f)
		{
			smoothedDirection = gazeForwardReference.forward;
			ApplyFinalHeadPose(quaternion * quaternion2 * headBone.rotation, deltaTime);
			ApplyEyeContactPose(null, deltaTime);
			return;
		}
		Vector3 forward = gazeForwardReference.forward;
		Vector3 vector5 = Vector3.ProjectOnPlane(forward, Vector3.up);
		Vector3 to = Vector3.ProjectOnPlane(smoothedDirection, Vector3.up);
		float num7 = (flag11 ? Mathf.Max(55f, maximumHeadAngle) : maximumHeadAngle);
		Quaternion quaternion4;
		if (vector5.sqrMagnitude > 0.001f && to.sqrMagnitude > 0.001f)
		{
			float num8 = Vector3.SignedAngle(vector5, to, Vector3.up);
			float num9 = (Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) - Mathf.Asin(Mathf.Clamp(smoothedDirection.y, -1f, 1f))) * 57.29578f;
			if ((presentationGazeLimits & flag25) && !flag14 && !serverSlideFocus.HasValue)
			{
				num9 = Mathf.Clamp(num9, -18f, 12f);
			}
			num9 *= 1f - authoredNodWeight;
			float magnitude = new Vector2(num8, num9).magnitude;
			float num10 = blendedGazeWeight * Mathf.Min(1f, num7 / Mathf.Max(0.01f, magnitude));
			Quaternion quaternion3 = Quaternion.AngleAxis(num8 * num10, Vector3.up);
			Vector3 normalized = Vector3.Cross(Vector3.up, quaternion3 * vector5).normalized;
			quaternion4 = Quaternion.AngleAxis(num9 * num10, normalized) * quaternion3;
		}
		else
		{
			Quaternion to2 = Quaternion.FromToRotation(forward, smoothedDirection);
			quaternion4 = Quaternion.Slerp(Quaternion.identity, Quaternion.RotateTowards(Quaternion.identity, to2, num7), blendedGazeWeight);
		}
		ApplyFinalHeadPose(quaternion * quaternion4 * quaternion2 * headBone.rotation, deltaTime, flag14 | flag17 | flag16, flag9 | flag11);
		if (flag17 && !flag16)
		{
			ApplyEyeContactPose(transform5, deltaTime);
		}
		else
		{
			ApplyEyeAim(target, deltaTime, 10f);
		}
		return;
		IL_0fd0:
		if (presentationGazeLimits && !flag23 && (!flag10 | flag16))
		{
			target = vector2;
		}
		if (printStateLog)
		{
			Debug.DrawLine(gazeForwardReference.position, vector2, Color.cyan);
		}
		Vector3 vector6 = vector2 - gazeForwardReference.position;
		if (vector6.sqrMagnitude > 0.0001f)
		{
			vector6.Normalize();
			if (flag18 && !slideTarget)
			{
				float num11 = (((Animator.StringToHash(name) & 1) == 0) ? (-1f) : 1f);
				vector6 = Quaternion.AngleAxis(num11 * 14f, Vector3.up) * vector6;
			}
			bool flag26 = !flag17 && !flag16 && transform5 == presenterTarget && eyeContactOverride && !flag7 && clock >= aversionStart && clock < aversionEnd;
			if (flag26)
			{
				target = null;
				float num12 = Mathf.Sin(MathF.PI * Mathf.InverseLerp(aversionStart, aversionEnd, clock));
				float num13 = (((Animator.StringToHash(name) & 1) == 0) ? (-1f) : 1f);
				vector6 = (Quaternion.AngleAxis(num13 * 13f * num12, Vector3.up) * vector6 - Vector3.up * (0.065f * num12)).normalized;
			}
			if (presentationGazeLimits && !flag17 && !flag23 && !flag14 && !flag11 && !flag9 && vector6.y < -0.27f)
			{
				vector6 = Vector3.ProjectOnPlane(vector6, Vector3.up).normalized * Mathf.Sqrt(0.9271f) + Vector3.up * -0.27f;
			}
			float num14 = directionSmoothSpeed;
			if (flag16)
			{
				num14 = 6.5f;
			}
			else if ((flag17 | flag26 | flag9) || (recordingReturnTime > 0f && transform5 == presenterTarget))
			{
				num14 = 5.5f;
			}
			else if (presentationGazeLimits && !flag14 && !flag11)
			{
				num14 = Mathf.Min(directionSmoothSpeed, (flag8 | flag25 | flag22) ? 2.8f : 2.15f);
			}
			if (presentationGazeLimits && !flag11)
			{
				float t2 = HeadLiftWeight(smoothedDirection.y, vector6.y);
				num14 = Mathf.Lerp(num14, Mathf.Max(num14, 10f * headLiftTempo), t2);
			}
			float t3 = 1f - Mathf.Exp((0f - num14) * Mathf.Max(0f, deltaTime));
			smoothedDirection = Vector3.Slerp(smoothedDirection, vector6, t3).normalized;
		}
		goto IL_12f3;
	}

	private void ApplyEyeContactPose(Transform target, float deltaTime)
	{
		ApplyEyeAim(target ? new Vector3?(target.position) : ((Vector3?)null), deltaTime, 14f);
	}

	private void ApplyEyeAim(Vector3? target, float deltaTime, float limit)
	{
		if (!HasEyeContactRig || (!target.HasValue && eyeContactOffset == Quaternion.identity))
		{
			return;
		}
		Quaternion to = Quaternion.identity;
		Quaternion rotation = gazeForwardReference.rotation;
		if (target.HasValue)
		{
			Vector3 valueOrDefault = target.GetValueOrDefault();
			if (true)
			{
				Vector3 toDirection = Quaternion.Inverse(rotation) * (valueOrDefault - EyeContactCenter);
				if (toDirection.sqrMagnitude > 0.001f)
				{
					to = Quaternion.RotateTowards(Quaternion.identity, Quaternion.FromToRotation(Vector3.forward, toDirection), limit);
				}
			}
		}
		eyeContactOffset = Quaternion.RotateTowards(eyeContactOffset, to, deltaTime * 185f);
		if (!(eyeContactOffset == Quaternion.identity))
		{
			authoredLeftEye = leftEye.localRotation;
			authoredRightEye = rightEye.localRotation;
			Quaternion quaternion = rotation * eyeContactOffset * Quaternion.Inverse(rotation);
			leftEye.rotation = quaternion * leftEye.rotation;
			rightEye.rotation = quaternion * rightEye.rotation;
			eyePoseApplied = true;
		}
	}

	private static float HeadLiftWeight(float currentElevation, float targetElevation)
	{
		return Mathf.InverseLerp(-0.07f, -0.29f, currentElevation) * Mathf.InverseLerp(0.033f, 0.2f, targetElevation - currentElevation);
	}

	private void ApplyFinalHeadPose(Quaternion desiredRotation, float deltaTime, bool trackingLaser = false, bool recordingLook = false)
	{
		if (!presentationGazeLimits)
		{
			headBone.rotation = desiredRotation;
			return;
		}
		Quaternion quaternion = (animationPlayer ? animationPlayer.transform.rotation : transform.rotation);
		Quaternion quaternion2 = Quaternion.Inverse(quaternion) * desiredRotation;
		if (!hasDisplayedHeadPose)
		{
			displayedHeadPose = quaternion2;
			displayedHeadVelocity = Vector3.zero;
			hasDisplayedHeadPose = true;
		}
		else
		{
			float t = (trackingLaser ? 1f : Mathf.Max(recordingLook ? 0.8f : 0f, Mathf.SmoothStep(0f, 1f, recordingReturnTime / 0.36f)));
			Vector3 vector = Quaternion.Inverse(headBone.rotation) * gazeForwardReference.forward;
			Vector3 rhs = Quaternion.Inverse(quaternion) * Vector3.up;
			float t2 = HeadLiftWeight(Vector3.Dot(displayedHeadPose * vector, rhs), Vector3.Dot(quaternion2 * vector, rhs));
			float num = Mathf.Lerp(Mathf.Lerp(36f, 78f, t), 108f * headLiftTempo, t2);
			float num2 = Mathf.Lerp(Mathf.Lerp(145f, 420f, t), 680f * headLiftTempo, t2);
			float num3 = Mathf.Clamp(deltaTime, 0f, 0.12f);
			int num4 = Mathf.Max(1, Mathf.CeilToInt(num3 / 0.025f));
			float num5 = num3 / (float)num4;
			float t3 = 1f - Mathf.Exp(-24f * num5);
			float num6 = Mathf.Lerp(6f, 11f, t2);
			for (int i = 0; i < num4; i++)
			{
				(quaternion2 * Quaternion.Inverse(displayedHeadPose)).ToAngleAxis(out var angle, out var axis);
				if (angle > 180f)
				{
					angle -= 360f;
				}
				Vector3 b = ((Mathf.Abs(angle) > 0.01f) ? (axis * Mathf.Clamp(num6 * angle, 0f - num, num)) : Vector3.zero);
				Vector3 vector2 = Vector3.Lerp(displayedHeadVelocity, b, t3);
				float num7 = ((Vector3.Dot(vector2 - displayedHeadVelocity, displayedHeadVelocity) < 0f) ? Mathf.Max(num2, displayedHeadVelocity.magnitude * 12f) : num2);
				vector2 = Vector3.MoveTowards(displayedHeadVelocity, vector2, num7 * num5);
				Vector3 vector3 = (displayedHeadVelocity + vector2) * 0.5f;
				float magnitude = vector3.magnitude;
				float num8 = Vector3.Dot(vector3, axis) * Mathf.Sign(angle);
				if (num8 > 0.98f * magnitude && num8 * num5 >= Mathf.Abs(angle))
				{
					displayedHeadPose = quaternion2;
					displayedHeadVelocity = Vector3.zero;
					break;
				}
				if (magnitude > 0.001f)
				{
					displayedHeadPose = (Quaternion.AngleAxis(magnitude * num5, vector3 / magnitude) * displayedHeadPose).normalized;
				}
				displayedHeadVelocity = vector2;
			}
		}
		if (authoredNodWeight > 0f)
		{
			displayedHeadPose = Quaternion.Slerp(displayedHeadPose, quaternion2, authoredNodWeight);
			displayedHeadVelocity *= 1f - authoredNodWeight;
		}
		headBone.rotation = quaternion * displayedHeadPose;
	}

	private void ResetRuleGaze()
	{
		SetState(GazeState.Presenter, presenterTarget);
		ruleTimeRemaining = (presentationGazeLimits ? UnityEngine.Random.Range(4.5f, 7.5f) : UnityEngine.Random.Range(initialDelayRange.x, initialDelayRange.y));
	}

	private void SelectNextRuleState()
	{
		if (presentationGazeLimits && (bool)presenterTarget && currentState != GazeState.Presenter)
		{
			ResetRuleGaze();
			return;
		}
		float num = (engagement + 1f) * 0.5f;
		Vector3 a = (presentationGazeLimits ? new Vector3(0.48f, 0.29f, 0.23f) : new Vector3(presenterProbability, slideProbability, aroundProbability));
		Vector3 vector = ((engagement < 0f) ? Vector3.Lerp(a, new Vector3(0.27f, 0.2f, 0.53f), 0f - engagement) : Vector3.Lerp(a, presentationGazeLimits ? new Vector3(0.65f, 0.27f, 0.08f) : new Vector3(0.77f, 0.19f, 0.04f), engagement));
		float num2 = Mathf.Min(vector.x, Mathf.Max(0f, 0f - clarity) * num * 0.14f);
		float num3 = Mathf.Min(vector.z * 0.5f, Mathf.Max(0f, clarity) * 0.05f);
		vector.x -= num2;
		vector.y += num2 + num3;
		vector.z -= num3;
		Vector2 range = presenterDurationRange * Mathf.Lerp(0.42f, 1f, num);
		Vector2 range2 = LimitGlance(slideDurationRange, 1.4f);
		Vector2 range3 = LimitGlance(aroundDurationRange, Mathf.Lerp(2.5f, 0.95f, num));
		if (presentationGazeLimits)
		{
			float num4 = (float)((uint)Animator.StringToHash(animationPlayer ? animationPlayer.name : name) % 9u) * 0.025f;
			vector.x += 0.1f - num4;
			vector.y += num4 - 0.1f;
			range = new Vector2(2.5f, 5.4f);
			range2 = new Vector2(1.65f, 2.25f);
			range3 = new Vector2(0.85f, 2.15f);
		}
		float num5 = (presenterTarget ? (vector.x / MeanDuration(range)) : 0f);
		float num6 = (slideTarget ? (vector.y / MeanDuration(range2)) : 0f);
		float num7 = vector.z / MeanDuration(range3);
		float num8 = UnityEngine.Random.value * (num5 + num6 + num7);
		if (num8 < num5 || num5 + num6 + num7 <= 0f)
		{
			if (currentState != GazeState.Presenter || currentTarget != presenterTarget)
			{
				SetState(GazeState.Presenter, presenterTarget);
			}
			ruleTimeRemaining = UnityEngine.Random.Range(range.x, range.y);
		}
		else if (num6 > 0f && (num8 < num5 + num6 || num7 <= 0f))
		{
			bool flag = currentState != GazeState.Slide || currentTarget != slideTarget;
			if ((presentationGazeLimits & flag) && slideRecovery > 0f)
			{
				SetState(GazeState.Presenter, presenterTarget);
				ruleTimeRemaining = slideRecovery;
				return;
			}
			if (flag)
			{
				SetState(GazeState.Slide, slideTarget);
			}
			ruleTimeRemaining = UnityEngine.Random.Range(range2.x, range2.y);
			if (flag)
			{
				slideDuration = Mathf.Max(0.1f, ruleTimeRemaining);
			}
			if (presentationGazeLimits & flag)
			{
				slideRecovery = ruleTimeRemaining + UnityEngine.Random.Range(8f, 11f);
			}
		}
		else
		{
			SetState(presentationGazeLimits ? GazeState.Room : GazeState.Authored, null);
			ruleTimeRemaining = UnityEngine.Random.Range(range3.x, range3.y);
		}
		ruleTimeRemaining = Mathf.Max(0.1f, ruleTimeRemaining);
	}

	public void ApplyCriticalBias(float value)
	{
		criticalBias = Mathf.Clamp01(value);
	}

	internal EyeContactStyle ChooseEyeContactStyle(bool evaluative, float sample)
	{
		if (!CanTrackContextTarget || targetEngagement <= -0.32f)
		{
			return EyeContactStyle.None;
		}
		EyeContactStyle eyeContactStyle;
		if (evaluative && targetEngagement >= 0.1f && targetClarity >= -0.12f && (targetValence < -0.12f || (criticalBias >= 0.5f && targetValence < 0.16f && sample < 0.78f)))
		{
			eyeContactStyle = ((sample >= 0.42f && sample < 0.68f) ? EyeContactStyle.EvaluativeGazeThenAway : EyeContactStyle.EvaluativeGaze);
		}
		else
		{
			eyeContactStyle = ((!(targetValence <= -0.3f) && !(targetEngagement < -0.15f)) ? ((targetEngagement >= 0.04f && targetClarity >= -0.1f && targetValence >= (evaluative ? (-0.08f) : 0.12f) && sample < ((targetValence >= 0.12f) ? 0.28f : 0.21f) - 0.14f * criticalBias) ? EyeContactStyle.Nod : ((!(targetEngagement >= 0.04f) || !(targetValence >= ((evaluative && criticalBias < 0.5f) ? (-0.02f) : 0.22f)) || !(sample < ((targetValence >= 0.22f) ? 0.46f : 0.34f) - 0.16f * criticalBias)) ? ((!evaluative || !(sample >= 0.58f) || !(sample < 0.78f)) ? EyeContactStyle.Gaze : EyeContactStyle.GazeThenAway) : EyeContactStyle.Smile)) : EyeContactStyle.None);
		}
		if (eyeContactStyle == lastEyeContactStyle && (eyeContactStyle == EyeContactStyle.Nod || eyeContactStyle == EyeContactStyle.Smile || eyeContactStyle == EyeContactStyle.EvaluativeGaze || eyeContactStyle == EyeContactStyle.EvaluativeGazeThenAway))
		{
			eyeContactStyle = EyeContactStyle.Gaze;
		}
		lastEyeContactStyle = eyeContactStyle;
		return eyeContactStyle;
	}

	public void ApplyAudienceState(float engagement, float clarity, float valence = 0f)
	{
		if (!float.IsNaN(engagement))
		{
			targetEngagement = Mathf.Clamp(engagement, -1f, 1f);
		}
		if (!float.IsNaN(clarity))
		{
			targetClarity = Mathf.Clamp(clarity, -1f, 1f);
		}
		if (!float.IsNaN(valence))
		{
			targetValence = Mathf.Clamp(valence, -1f, 1f);
		}
	}

	private void SetState(GazeState state, Transform target)
	{
		currentState = state;
		currentTarget = target;
		if (state == GazeState.Slide)
		{
			slideElapsed = 0f;
		}
		if (state == GazeState.Room)
		{
			Transform transform = (animationPlayer ? animationPlayer.transform : base.transform);
			Vector3 position = transform.position;
			Vector3 normalized = Vector3.ProjectOnPlane(presenterTarget ? (presenterTarget.position - position) : transform.forward, Vector3.up).normalized;
			if (normalized.sqrMagnitude < 0.01f)
			{
				normalized = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
			}
			Vector3 vector = Vector3.Cross(Vector3.up, normalized);
			uint num = (uint)Animator.StringToHash(transform.name) + 23 * ++roomLookSequence;
			float num2 = (((num & 1) == 0) ? (-1f) : 1f);
			roomLookPoint = position + normalized * (2.3f + (float)(num % 5) * 0.24f) + vector * (num2 * (1.3f + (float)(num % 7) * 0.16f)) + Vector3.up * (0.65f + (float)(num % 9) * 0.045f);
		}
		personalTargetOffset = new Vector3(UnityEngine.Random.Range(0f - randomTargetOffsetRange.x, randomTargetOffsetRange.x), UnityEngine.Random.Range(0f - randomTargetOffsetRange.y, randomTargetOffsetRange.y), UnityEngine.Random.Range(0f - randomTargetOffsetRange.z, randomTargetOffsetRange.z));
		if (printStateLog)
		{
			Debug.Log("[청중 시선] " + gameObject.name + " → " + state);
		}
	}

	private static float MeanDuration(Vector2 range)
	{
		return Mathf.Max(0.1f, (range.x + range.y) * 0.5f);
	}

	private static Vector2 LimitGlance(Vector2 range, float maximum)
	{
		return range * Mathf.Min(1f, maximum / Mathf.Max(0.01f, range.x, range.y));
	}

	private Vector3 SlideScanTarget(float progress, bool readingWall = false)
	{
		if ((bool)slideImage)
		{
			Rect rect = slideImage.rect;
			float num = (readingWall ? 0.32f : 0.225f);
			float y = Mathf.Lerp(rect.yMin, rect.yMax, readingWall ? 0.43f : 0.5f);
			Vector3 vector = slideImage.TransformPoint(new Vector3(Mathf.Lerp(rect.xMin, rect.xMax, num), y));
			Vector3 vector2 = slideImage.TransformPoint(new Vector3(Mathf.Lerp(rect.xMin, rect.xMax, 1f - num), y));
			Vector3 rhs = Vector3.Cross(Vector3.up, (vector + vector2) * 0.5f - gazeForwardReference.position);
			if (Vector3.Dot(vector2 - vector, rhs) < 0f)
			{
				Vector3 vector3 = vector2;
				Vector3 vector4 = vector;
				vector = vector3;
				vector2 = vector4;
			}
			return Vector3.Lerp(vector, vector2, Mathf.SmoothStep(0f, 1f, progress));
		}
		if (!slideMesh || slideMesh.transform != slideTarget)
		{
			slideMesh = slideTarget.GetComponent<MeshFilter>();
		}
		if (!slideMesh || !slideMesh.sharedMesh)
		{
			return slideTarget.position + personalTargetOffset;
		}
		Bounds bounds = slideMesh.sharedMesh.bounds;
		Vector3 vector5 = Vector3.zero;
		for (int i = 0; i < 3; i++)
		{
			Vector3 zero = Vector3.zero;
			zero[i] = bounds.extents[i];
			Vector3 vector6 = Vector3.ProjectOnPlane(slideTarget.TransformVector(zero), Vector3.up);
			if (vector6.sqrMagnitude > vector5.sqrMagnitude)
			{
				vector5 = vector6;
			}
		}
		Vector3 vector7 = slideTarget.TransformPoint(bounds.center);
		Vector3 rhs2 = Vector3.Cross(Vector3.up, vector7 - gazeForwardReference.position);
		if (Vector3.Dot(vector5, rhs2) < 0f)
		{
			vector5 = -vector5;
		}
		return vector7 + vector5 * Mathf.Lerp(-0.55f, 0.55f, Mathf.SmoothStep(0f, 1f, progress)) + Vector3.up * personalTargetOffset.y;
	}

	internal bool ApplyPointedSlideGaze(float duration, float x, float y)
	{
		if (!slideImage || !ApplyServerGaze("slide_transition_glance", duration))
		{
			return false;
		}
		serverSlideFocus = new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
		return true;
	}

	internal bool CanTakeWallSlideLook(bool attentive)
	{
		return CanTakeWallSlideLook(attentive, Time.unscaledTime);
	}

	internal bool CanTakeSlideRefreshLook()
	{
		return CanTakeSlideRefreshLook(Time.unscaledTime);
	}

	private bool CanTakeSlideRefreshLook(float now)
	{
		if (attentionDriftOverride && hasServerOverride && now < serverOverrideEndTime)
		{
			return now >= laserGazeUntil && CanTakeWallSlideLook(attentive: false, now);
		}
		return !lastTrackingSlide && CanTakeWallSlideLook(attentive: true, now) && (!animationPlayer || !animationPlayer.HoldsDisengagedPose);
	}

	private bool CanTakeWallSlideLook(bool attentive, float now)
	{
		if (!slideTarget || !CanTakeContextGaze || liveReplyWaiting || now < comprehensionReturnUntil || ((bool)animationPlayer && (animationPlayer.IsYawning || animationPlayer.IsCheckingSlide)))
		{
			return false;
		}
		return !attentive || (now >= laserGazeUntil && (!hasServerOverride || now >= serverOverrideEndTime || (!eyeContactOverride && serverOverrideState != GazeState.Slide)) && (!animationPlayer || !animationPlayer.HasShortComprehensionNod));
	}

	public bool ApplyServerGaze(string actionId, float duration, float clock = -1f)
	{
		if (string.IsNullOrWhiteSpace(actionId))
		{
			return false;
		}
		if (!headBone || !gazeForwardReference)
		{
			return false;
		}
		if (actionId == "gaze_head.delayed_gaze_return")
		{
			float num = ((clock < 0f) ? Time.unscaledTime : clock);
			if (!CanTrackContextTarget || !slideTarget || !presenterTarget || liveReplyWaiting || num < laserGazeUntil || num < mutualGazeUntil || ((bool)animationPlayer && animationPlayer.IsYawning))
			{
				return false;
			}
			float num2 = Mathf.Clamp(duration * 0.55f, 0.75f, 1.15f);
			delayedGazeReturn = (hasServerOverride = (contextSlideOverride = true));
			appraisalGazeOverride = (slideRefreshOverride = (eyeContactOverride = false));
			serverOverrideState = GazeState.Slide;
			serverOverrideTarget = slideTarget;
			serverSlideFocus = null;
			serverSlideElapsed = 0f;
			serverSlideDuration = num2;
			serverOverrideEndTime = num + num2;
			appraisalPresenterHold = 1.5f;
			return true;
		}
		if (actionId == "gaze_head.presenter_mutual_gaze" || actionId == "gaze_head.presenter_mutual_gaze_then_away")
		{
			if (!CanMeetPresenterGaze)
			{
				return false;
			}
			float num3 = ((clock < 0f) ? Time.unscaledTime : clock);
			mutualGazeUntil = num3 + Mathf.Clamp(duration, 1.3f, 2.8f);
			mutualGazeAwayAt = ((actionId == "gaze_head.presenter_mutual_gaze_then_away") ? (num3 + 0.68f + (float)((uint)Animator.StringToHash(name) % 31u) * 0.01f) : float.PositiveInfinity);
			return true;
		}
		bool flag = actionId == "slide_transition_glance";
		bool attentionSlide = actionId == "gaze_head.attention_slide_refocus";
		bool flag2 = actionId == "gaze_head.slide_transition_refresh" || attentionSlide;
		bool flag3 = actionId == "gaze_head.appraisal_slide_to_presenter";
		bool flag4 = flag3 || actionId == "gaze_head.appraisal_presenter_eye_contact";
		bool flag5 = actionId == "gaze_head.attentive_slide_check";
		bool flag6 = actionId == "slide_laser_glance";
		bool attentionDrift = actionId == "gaze_head.presenter_attention_drift";
		bool attentionReturn = actionId == "gaze_head.presenter_attention_return";
		bool attentionCue = attentionDrift || attentionReturn || attentionSlide || (flag2 && attentionDriftOverride && hasServerOverride);
		bool flag7 = actionId == "gaze_head.presenter_brief_aversion" || attentionDrift;
		bool flag8 = (actionId == "gaze_head.presenter_eye_contact" || actionId == "gaze_head.appraisal_presenter_eye_contact" || attentionReturn) | flag7;
		if (flag6 && !CanFollowSlideLaser)
		{
			return false;
		}
		bool num4;
		if (attentionCue)
		{
			float gazeTime = clock < 0f ? Time.unscaledTime : clock;
			num4 = !CanTrackContextTarget || liveReplyWaiting || gazeTime < laserGazeUntil ||
				gazeTime < mutualGazeUntil || (animationPlayer && (animationPlayer.IsYawning || animationPlayer.IsCheckingSlide));
		}
		else if (!flag4)
		{
			if (!(flag | flag2 | flag5 | flag8))
			{
				goto IL_02eb;
			}
			num4 = !CanTakeContextGaze;
		}
		else
		{
			num4 = !CanTakeAppraisalGaze;
		}
		if (num4)
		{
			return false;
		}
		goto IL_02eb;
		IL_02eb:
		if (!flag4 && !flag2 && !attentionDrift && !attentionReturn && (disengaged || targetEngagement <= -0.2f))
		{
			return true;
		}
		string text = actionId.ToLowerInvariant();
		GazeState gazeState = ((text.Contains("slide") || text.Contains("screen")) ? GazeState.Slide : ((text.Contains("off_target") || text.Contains("withdrawal") || text.Contains("disengaged") || text.Contains("gaze_shift") || text.Contains("confused_glance") || text.Contains("device") || text.Contains("laptop") || text.Contains("side_conversation")) ? GazeState.Authored : GazeState.Presenter));
		if (gazeState == GazeState.Presenter && !text.Contains("presenter") && !text.Contains("speaker"))
		{
			return true;
		}
		float num5 = ((clock < 0f) ? Time.unscaledTime : clock);
		if (gazeState == GazeState.Slide && !flag6 && num5 < comprehensionReturnUntil)
		{
			return false;
		}
		UpdateServerOverride(num5);
		if (flag4 && num5 < laserGazeUntil)
		{
			return false;
		}
		if ((flag5 | flag) && !CanTakeWallSlideLook(flag5, num5))
		{
			return false;
		}
		if (flag2 && !attentionCue && !CanTakeSlideRefreshLook(num5))
		{
			return false;
		}
		if (!flag && !flag2 && !flag5 && !flag4 && !flag6 && !flag8 && presentationGazeLimits && ((hasServerOverride && gazeState == serverOverrideState) || (gazeState == GazeState.Slide && slideRecovery > 0f)))
		{
			return true;
		}
		if (!flag8 && presentationGazeLimits && hasServerOverride && serverOverrideState == GazeState.Slide && gazeState == GazeState.Presenter)
		{
			return true;
		}
		if (!flag8 && presentationGazeLimits && gazeState == GazeState.Presenter && !hasServerOverride && currentState == GazeState.Presenter)
		{
			return true;
		}
		Transform transform = gazeState switch
		{
			GazeState.Presenter => presenterTarget, 
			GazeState.Slide => slideTarget, 
			_ => null, 
		};
		if (gazeState != GazeState.Authored && !transform)
		{
			return false;
		}
		serverOverrideState = gazeState;
		serverOverrideTarget = transform;
		serverSlideFocus = null;
		hasServerOverride = true;
		eyeContactOverride = flag8;
		contextSlideOverride = flag5 | flag3 | flag | flag2 | flag6;
		appraisalGazeOverride = flag4;
		delayedGazeReturn = false;
		slideRefreshOverride = flag2;
		float max = gazeState switch
		{
			GazeState.Authored => Mathf.Lerp(2.5f, 0.95f, (engagement + 1f) * 0.5f), 
			GazeState.Slide => contextSlideOverride ? 4.8f : (presentationGazeLimits ? 2.25f : 1.4f), 
			_ => 2.5f, 
		};
		float min;
		if (flag5 | flag2)
		{
			min = 1.4f;
		}
		else
		{
			min = ((gazeState == GazeState.Slide && presentationGazeLimits) ? 1.9f : 0.2f);
		}
		float num6 = Mathf.Clamp(duration, min, max);
		appraisalPresenterHold = 0f;
		if (flag3)
		{
			num6 = Mathf.Min(num6, UnityEngine.Random.Range(1.35f, 1.7f));
			appraisalPresenterHold = Mathf.Clamp(duration - num6, 1.8f, 2.6f);
		}
		serverOverrideEndTime = num5 + num6;
		aversionStart = (flag7 ? (num5 + 0.15f) : 0f);
		aversionEnd = attentionDrift ? serverOverrideEndTime : (flag7 ? Mathf.Min(num5 + 1.3f, serverOverrideEndTime) : 0f);
		attentionDriftOverride = attentionDrift;
		attentionCueOverride = attentionCue;
		if (gazeState == GazeState.Slide)
		{
			serverSlideElapsed = 0f;
			serverSlideDuration = num6;
			if (presentationGazeLimits)
			{
				slideRecovery = num6 + UnityEngine.Random.Range(8f, 11f);
			}
		}
		if (printStateLog)
		{
			Debug.Log("[청중 시선 AI Override] " + gameObject.name + " → " + serverOverrideState.ToString() + "\nAction ID: " + actionId);
		}
		return true;
	}

	private void UpdateServerOverride(float clock)
	{
		if (!hasServerOverride)
		{
			return;
		}
		if ((appraisalGazeOverride && !CanTakeAppraisalGaze) || (delayedGazeReturn && !CanTrackContextTarget))
		{
			appraisalGazeOverride = (delayedGazeReturn = false);
			appraisalPresenterHold = 0f;
			hasServerOverride = false;
			serverOverrideTarget = null;
			contextSlideOverride = false;
			serverSlideFocus = null;
		}
		else
		{
			if (!(clock >= serverOverrideEndTime))
			{
				return;
			}
			if (appraisalPresenterHold > 0f && (bool)presenterTarget)
			{
				serverOverrideState = GazeState.Presenter;
				serverOverrideTarget = presenterTarget;
				serverOverrideEndTime = clock + appraisalPresenterHold;
				eyeContactOverride = true;
				contextSlideOverride = false;
				serverSlideFocus = null;
				appraisalPresenterHold = 0f;
				return;
			}
			appraisalGazeOverride = (delayedGazeReturn = false);
			appraisalPresenterHold = 0f;
			hasServerOverride = false;
			serverOverrideTarget = null;
			if (contextSlideOverride || serverSlideFocus.HasValue)
			{
				HoldPresenterAfterSlide();
			}
			contextSlideOverride = false;
			slideRefreshOverride = false;
			serverSlideFocus = null;
		}
	}

	private void HoldPresenterAfterSlide()
	{
		if ((bool)presenterTarget)
		{
			SetState(GazeState.Presenter, presenterTarget);
			ruleTimeRemaining = UnityEngine.Random.Range(2.5f, 4f);
			hadPriorityGaze = false;
		}
	}
}
