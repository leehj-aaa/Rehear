using Rehear.Evc.Audience;
using UnityEngine;

[DefaultExecutionOrder(100)]
public class AudienceGazeController : MonoBehaviour, IAudienceStateReceiver, IAudienceQuestionWaitReceiver, IAudienceQuestionPhaseReceiver
{
    private const float MaximumSlideGlance = 1.4f;
    private const float PresentationSlideGlance = 2.25f;
    private const float MaximumRoomGlance = 0.95f;
    private const float DisengageThreshold = -.20f;
    private const float ReengageThreshold = -.08f;
    internal const string SlideTransitionAction = "slide_transition_glance";
    internal const string EyeContactAction = "gaze_head.presenter_eye_contact";

    public Transform SlideTarget => slideTarget;
    internal Transform HeadForwardReference => gazeForwardReference;
    internal bool CanTakeContextGaze => isActiveAndEnabled && headBone && gazeForwardReference &&
        !questionPhaseActive && !questionGenerationWaiting && !waitingForPresentation && !disengaged &&
        targetEngagement > DisengageThreshold &&
        (!animationPlayer || (!animationPlayer.IsQuestionTurn && !animationPlayer.TypingLookTarget &&
         !animationPlayer.DeviceLookTarget && !animationPlayer.IsTakingPhoto && animationPlayer.ConversationWeight <= .1f));
    public void ConfigureTargets(Transform presenter, Transform slide)
    {
        presenterTarget=presenter; slideTarget=slide;
        slideImage = slide ? slide.Find("SlideScreen") as RectTransform : null;
        slideMesh = slide ? slide.GetComponent<MeshFilter>() : null;
    }
    private enum GazeState
    {
        Presenter,
        Slide,
        Authored
    }

    [Header("머리 설정")]

    [Tooltip("실제 캐릭터의 머리 뼈")]
    [SerializeField]
    private Transform headBone;

    [Tooltip(
        "머리의 정면 방향을 나타내는 빈 오브젝트. " +
        "파란색 Z축이 얼굴 정면을 향해야 합니다."
    )]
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
    private float slideProbability = 0.30f;

    [SerializeField]
    [Range(0f, 1f)]
    private float aroundProbability = 0.15f;

    [Header("시간 설정")]

    [SerializeField]
    private Vector2 initialDelayRange =
        new Vector2(0.5f, 4f);

    [SerializeField]
    private Vector2 presenterDurationRange =
        new Vector2(2.5f, 6f);

    [SerializeField]
    private Vector2 slideDurationRange =
        new Vector2(1.5f, 4f);

    [SerializeField]
    private Vector2 aroundDurationRange =
        new Vector2(0.8f, 2.5f);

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

    [Tooltip(
        "청중마다 목표 지점이 조금 다르게 보이도록 하는 범위"
    )]
    [SerializeField]
    private Vector3 randomTargetOffsetRange =
        new Vector3(0.12f, 0.08f, 0.05f);

    [Header("디버그")]

    [SerializeField]
    private bool printStateLog;

    private GazeState currentState;
    private Transform currentTarget;
    private Vector3 personalTargetOffset;
    private Vector3 smoothedDirection;
    private Quaternion authoredHeadLocalRotation;
    private bool lastTrackingSlide;
    private Quaternion displayedHeadPose;
    private Vector3 displayedHeadVelocity;
    private bool hasDisplayedHeadPose;
    private bool disengaged;

    private float ruleTimeRemaining;
    private float targetEngagement, targetClarity;
    private float engagement, clarity;

    private bool hasServerOverride;
    private float serverOverrideEndTime;
    private GazeState serverOverrideState;
    private Transform serverOverrideTarget;

    private float blendedGazeWeight;
    private AudienceAnimationPlayer animationPlayer;
    private MeshFilter slideMesh;
    private RectTransform slideImage;
    private float slideElapsed, serverSlideElapsed;
    private float slideDuration = MaximumSlideGlance;
    private float serverSlideDuration = MaximumSlideGlance;
    private Vector2? serverSlideFocus;
    private bool questionGenerationWaiting;
    private bool questionPhaseActive;
    private bool waitingForPresentation;
    private bool hadPriorityGaze;
    private bool presentationGazeLimits;
    private float slideRecovery;
    public void SetQuestionGenerationWaiting(bool waiting) => questionGenerationWaiting = waiting;
    public void SetQuestionPhaseActive(bool active) => questionPhaseActive = active;
    public float CurrentGazeWeight => blendedGazeWeight;

    internal void UsePresentationGazeLimits() => presentationGazeLimits = true;

    public static AudienceGazeController AttachUnconfiguredActor(GameObject actor, Transform presenter, Transform slide)
    {
        foreach (var bone in actor.GetComponentsInChildren<Transform>())
        {
            if (bone.name != "head") continue;
            var reference = new GameObject("Gaze Reference");
            reference.transform.SetParent(bone, false);
            var body = actor.GetComponent<AudienceAnimationPlayer>();
            var localForward = body ? body.HeadLocalGazeForward : Vector3.zero;
            if (localForward.sqrMagnitude > .01f)
                reference.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, localForward);
            else
            {
                var eyes = System.Array.Find(actor.GetComponentsInChildren<Transform>(), t => t.name == "eyes");
                Vector3 forward = eyes ? Vector3.ProjectOnPlane(eyes.forward, actor.transform.up) : actor.transform.forward;
                reference.transform.rotation = Quaternion.LookRotation(forward.sqrMagnitude > .01f ? forward : actor.transform.forward, actor.transform.up);
            }
            var gaze = actor.AddComponent<AudienceGazeController>();
            gaze.headBone = bone;
            gaze.gazeForwardReference = reference.transform;
            gaze.gazeWeight = .95f;
            gaze.maximumHeadAngle = 55f;
            gaze.ConfigureTargets(presenter, slide);
            gaze.ResetRuleGaze();
            return gaze;
        }
        return null;
    }

    public void SetWaitingForPresentation(bool waiting)
    {
        waitingForPresentation = waiting;
        if (!presenterTarget) return;
        ResetRuleGaze();
        if (waiting && gazeForwardReference)
        {
            smoothedDirection = (presenterTarget.position + personalTargetOffset - gazeForwardReference.position).normalized;
            blendedGazeWeight = gazeWeight;
        }
    }

    private void Awake()
    {
        animationPlayer = GetComponentInParent<AudienceAnimationPlayer>();
    }

    private void OnEnable()
    {
        // The runtime fallback fills the rig references immediately after AddComponent.
        if (gazeForwardReference) smoothedDirection = gazeForwardReference.forward;
        ResetRuleGaze();
        blendedGazeWeight = 0f;
    }

    private void OnDisable()
    {
        RestoreAuthoredHeadPose();
        ResetGazeState();
    }

    // A constant clip curve may not write the head every frame. Clear the last
    // displayed pose before Animator evaluation, so gaze cannot feed into itself.
    private void Update() => RestoreAuthoredHeadPose();

    private void RestoreAuthoredHeadPose()
    {
        if (hasDisplayedHeadPose && headBone)
            headBone.localRotation = authoredHeadLocalRotation;
    }

    private void LateUpdate()
    {
        ApplyGaze(Time.deltaTime, Time.unscaledTime);
    }

#if UNITY_EDITOR
    public void ResetManualGaze()
    {
        ResetGazeState();
        blendedGazeWeight = 0f;
        smoothedDirection = gazeForwardReference ? gazeForwardReference.forward : transform.forward;
        ResetRuleGaze();
    }
#endif

    private void ResetGazeState()
    {
        hasDisplayedHeadPose = false;
        displayedHeadVelocity = Vector3.zero;
        hasServerOverride = false;
        serverSlideFocus = null;
        waitingForPresentation = false;
        questionPhaseActive = false;
        questionGenerationWaiting = false;
        hadPriorityGaze = false;
        slideRecovery = 0f;
        disengaged = false;
        lastTrackingSlide = false;
        engagement = clarity = targetEngagement = targetClarity = 0f;
    }

    // Shared by runtime LateUpdate and the editor's manual animation preview.
    public void ApplyGaze(float deltaTime, float clock)
    {
        if (headBone == null ||
            gazeForwardReference == null)
        {
            return;
        }

        authoredHeadLocalRotation = headBone.localRotation;
        if (smoothedDirection.sqrMagnitude < .0001f) smoothedDirection = gazeForwardReference.forward;
        float evaluationBlend = 1f - Mathf.Exp(-deltaTime / 1.5f);
        engagement = Mathf.Lerp(engagement, targetEngagement, evaluationBlend);
        clarity = Mathf.Lerp(clarity, targetClarity, evaluationBlend);
        if (targetEngagement <= DisengageThreshold)
        {
            if (!disengaged) SetState(GazeState.Authored, null);
            disengaged = true;
            hasServerOverride = false;
            serverOverrideTarget = null;
        }
        else if (targetEngagement >= ReengageThreshold && engagement >= ReengageThreshold)
            disengaged = false;
        slideRecovery = Mathf.Max(0f, slideRecovery - deltaTime);
        UpdateServerOverride(clock);
        if (!animationPlayer) animationPlayer = GetComponentInParent<AudienceAnimationPlayer>();
        var body = animationPlayer;
        Transform typingTarget = body ? body.TypingLookTarget : null;
        Transform deviceTarget = body ? body.DeviceLookTarget : null;
        bool takingPhoto = body && body.IsTakingPhoto;
        bool propAction = typingTarget || deviceTarget || takingPhoto;
        bool questionTurn = body && body.IsQuestionTurn;
        bool focusPresenter = (waitingForPresentation || questionGenerationWaiting || questionPhaseActive) && presenterTarget;
        bool authoredPose = disengaged || propAction || (body && body.ConversationWeight > .1f);
        bool priorityGaze = focusPresenter || hasServerOverride || authoredPose || questionTurn;
        if (!priorityGaze)
        {
            if (hadPriorityGaze) ResetRuleGaze();
            ruleTimeRemaining -= deltaTime;
            if (ruleTimeRemaining <= 0f) SelectNextRuleState();
        }
        hadPriorityGaze = priorityGaze;

        Transform target =
            hasServerOverride
                ? serverOverrideTarget
                : currentTarget;
        if (authoredPose) target = null;
        if (questionTurn) target = presenterTarget;

        var state = hasServerOverride ? serverOverrideState : currentState;
        // Keep authored nods readable while retaining enough gaze correction to
        // face the presenter. At full nod weight, roughly half of each system is kept.
        float nodGazeMultiplier = body ? Mathf.Lerp(1f, .55f, body.HeadNodWeight) : 1f;
        float desiredWeight = target
            ? gazeWeight * nodGazeMultiplier * (body ? 1f - body.ConversationWeight : 1f)
            : 0f;
        if(takingPhoto)desiredWeight=0f;
        // All listeners face the presenter throughout Q&A, independent of E/C,
        // random gaze and any remaining body-action look target.
        // Keep the evaluation values intact so normal gaze resumes afterwards.
        if (focusPresenter)
        {
            target = presenterTarget;
            desiredWeight = gazeWeight;
        }
        float gazeBlendSpeed = desiredWeight > blendedGazeWeight
            ? gazeBlendInSpeed
            : !target ? Mathf.Max(gazeReleaseSpeed, 5f) : gazeReleaseSpeed;
        blendedGazeWeight = Mathf.MoveTowards(
            blendedGazeWeight,
            desiredWeight,
            Mathf.Max(0f, deltaTime) * gazeBlendSpeed
        );
        // Fade the last applied rotation without trying to keep the animated head
        // pointed at a stale world-space target after attention has dropped.
        bool activelyTracking = target && desiredWeight > .0001f;
        bool trackingSlide = !focusPresenter && !questionTurn && state == GazeState.Slide && target == slideTarget;
        if (activelyTracking)
        {
            lastTrackingSlide = trackingSlide;
            Vector3 offset = personalTargetOffset;
            if (target == presenterTarget) offset *= Mathf.Lerp(1f, .15f, Mathf.Max(0f, engagement));
            Vector3 targetPosition = target.position + offset;
            if (trackingSlide)
            {
                if (hasServerOverride)
                {
                    serverSlideElapsed += deltaTime;
                    if (serverSlideFocus is Vector2 focus && slideImage)
                    {
                        var rect = slideImage.rect;
                        targetPosition = slideImage.TransformPoint(new Vector3(
                            Mathf.Lerp(rect.xMin, rect.xMax, focus.x),
                            Mathf.Lerp(rect.yMin, rect.yMax, focus.y)));
                    }
                    else targetPosition = SlideScanTarget(serverSlideElapsed / serverSlideDuration);
                }
                else
                {
                    slideElapsed += deltaTime;
                    targetPosition = SlideScanTarget(slideElapsed / slideDuration);
                }
            }
            Debug.DrawLine(gazeForwardReference.position, targetPosition, Color.cyan);

            Vector3 desiredDirection =
                targetPosition -
                gazeForwardReference.position;

            if (desiredDirection.sqrMagnitude > 0.0001f)
            {
                desiredDirection.Normalize();
                float lowestElevation = trackingSlide && !serverSlideFocus.HasValue ? 0f : -.21f;
                if (presentationGazeLimits && desiredDirection.y < lowestElevation)
                    desiredDirection = Vector3.ProjectOnPlane(desiredDirection, Vector3.up).normalized *
                        Mathf.Sqrt(1f - lowestElevation * lowestElevation) + Vector3.up * lowestElevation;

                float smoothFactor =
                    1f -
                    Mathf.Exp(
                        -(presentationGazeLimits ? Mathf.Min(directionSmoothSpeed, 1.35f) : directionSmoothSpeed) *
                        Mathf.Max(0f, deltaTime)
                    );

                smoothedDirection =
                    Vector3.Slerp(
                        smoothedDirection,
                        desiredDirection,
                        smoothFactor
                    ).normalized;
            }
        }

        var nodRotation = Quaternion.identity;
        if (body && !propAction && !focusPresenter && !questionTurn && !trackingSlide)
        {
            float nod = body.UnderstandingNodPitch;
            var right = Vector3.Cross(Vector3.up, gazeForwardReference.forward);
            if (nod > .001f && right.sqrMagnitude > .001f)
                nodRotation = Quaternion.AngleAxis(nod, right);
        }

        if (blendedGazeWeight <= 0f)
        {
            // Only reset after the correction is fully invisible, so the next
            // tracking interval starts from the current authored head direction.
            smoothedDirection = gazeForwardReference.forward;
            ApplyFinalHeadPose(nodRotation * headBone.rotation, deltaTime);
            return;
        }

        var from = gazeForwardReference.forward;
        var fromHeading = Vector3.ProjectOnPlane(from, Vector3.up);
        var toHeading = Vector3.ProjectOnPlane(smoothedDirection, Vector3.up);
        Quaternion correction;
        if (fromHeading.sqrMagnitude > .001f && toHeading.sqrMagnitude > .001f)
        {
            float yaw = Vector3.SignedAngle(fromHeading, toHeading, Vector3.up);
            float pitch = presentationGazeLimits && lastTrackingSlide && !serverSlideFocus.HasValue ? 0f :
                (Mathf.Asin(Mathf.Clamp(from.y, -1f, 1f)) -
                 Mathf.Asin(Mathf.Clamp(smoothedDirection.y, -1f, 1f))) * Mathf.Rad2Deg;
            float angle = new Vector2(yaw, pitch).magnitude;
            float weight = blendedGazeWeight * Mathf.Min(1f, maximumHeadAngle / Mathf.Max(.01f, angle));
            var turn = Quaternion.AngleAxis(yaw * weight, Vector3.up);
            var right = Vector3.Cross(Vector3.up, turn * fromHeading).normalized;
            correction = Quaternion.AngleAxis(pitch * weight, right) * turn;
        }
        else
        {
            var aim = Quaternion.FromToRotation(from, smoothedDirection);
            correction = Quaternion.Slerp(Quaternion.identity,
                Quaternion.RotateTowards(Quaternion.identity, aim, maximumHeadAngle), blendedGazeWeight);
        }
        ApplyFinalHeadPose(nodRotation * correction * headBone.rotation, deltaTime);
    }

    private void ApplyFinalHeadPose(Quaternion desiredRotation, float deltaTime)
    {
        if (!presentationGazeLimits)
        {
            headBone.rotation = desiredRotation;
            return;
        }

        // Include the animated neck in the speed limit, relative to the seated actor.
        var rootRotation = animationPlayer ? animationPlayer.transform.rotation : transform.rotation;
        var desiredPose = Quaternion.Inverse(rootRotation) * desiredRotation;
        if (!hasDisplayedHeadPose)
        {
            displayedHeadPose = desiredPose;
            displayedHeadVelocity = Vector3.zero;
            hasDisplayedHeadPose = true;
        }
        else
        {
            const float maximumSpeed = 36f;
            const float maximumAcceleration = 145f;
            float dt = Mathf.Clamp(deltaTime, 0f, .05f);
            var error = desiredPose * Quaternion.Inverse(displayedHeadPose);
            error.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            var desiredVelocity = Mathf.Abs(angle) > .01f
                ? axis * Mathf.Clamp(6f * angle, -maximumSpeed, maximumSpeed)
                : Vector3.zero;
            var nextVelocity = Vector3.Lerp(displayedHeadVelocity, desiredVelocity, 1f - Mathf.Exp(-24f * dt));
            nextVelocity = Vector3.MoveTowards(displayedHeadVelocity, nextVelocity, maximumAcceleration * dt);
            var averageVelocity = (displayedHeadVelocity + nextVelocity) * .5f;
            float speed = averageVelocity.magnitude;
            if (speed > .001f)
                displayedHeadPose = (Quaternion.AngleAxis(speed * dt, averageVelocity / speed) * displayedHeadPose).normalized;
            displayedHeadVelocity = nextVelocity;
        }
        headBone.rotation = rootRotation * displayedHeadPose;
    }

    private void ResetRuleGaze()
    {
        SetState(GazeState.Presenter, presenterTarget);
        ruleTimeRemaining = presentationGazeLimits ? Random.Range(4.5f, 7.5f) :
            Random.Range(initialDelayRange.x, initialDelayRange.y);
    }

    private void SelectNextRuleState()
    {
        // A short glance ends with a presenter look before another glance is drawn.
        // Disengaged listeners bypass rule selection and keep their authored motion.
        if (presentationGazeLimits && presenterTarget && currentState != GazeState.Presenter)
        {
            ResetRuleGaze();
            return;
        }

        float focus = (engagement + 1f) * .5f;
        var neutral = new Vector3(presenterProbability, slideProbability, aroundProbability);
        var share = engagement < 0f
            ? Vector3.Lerp(neutral, new Vector3(.27f, .20f, .53f), -engagement)
            : Vector3.Lerp(neutral, new Vector3(.77f, .19f, .04f), engagement);
        // Engaged but confused listeners check the slide more often.
        float slideCheck = Mathf.Min(share.x, Mathf.Max(0f, -clarity) * focus * .14f);
        float slideRead = Mathf.Min(share.z * .5f, Mathf.Max(0f, clarity) * .05f);
        share.x -= slideCheck;
        share.y += slideCheck + slideRead;
        share.z -= slideRead;

        Vector2 presenterHold = presenterDurationRange * Mathf.Lerp(.42f, 1f, focus);
        Vector2 slideHold = LimitGlance(slideDurationRange, MaximumSlideGlance);
        Vector2 aroundHold = LimitGlance(aroundDurationRange, Mathf.Lerp(2.5f, MaximumRoomGlance, focus));
        if (presentationGazeLimits)
        {
            presenterHold = new Vector2(5f, 8f);
            slideHold = new Vector2(1.9f, PresentationSlideGlance);
            aroundHold = new Vector2(2.5f, 4.2f);
        }
        // These are target shares of time. Compensate for different dwell lengths
        // so long speaker fixations do not crowd out slide and room looks.
        float speaker = presenterTarget ? share.x / MeanDuration(presenterHold) : 0f;
        float slide = slideTarget ? share.y / MeanDuration(slideHold) : 0f;
        float room = share.z / MeanDuration(aroundHold);
        float sample = Random.value * (speaker + slide + room);
        if (sample < speaker || speaker + slide + room <= 0f)
        {
            if (currentState != GazeState.Presenter || currentTarget != presenterTarget)
                SetState(GazeState.Presenter, presenterTarget);
            ruleTimeRemaining = Random.Range(presenterHold.x, presenterHold.y);
        }
        else if (slide > 0f && (sample < speaker + slide || room <= 0f))
        {
            bool newScan = currentState != GazeState.Slide || currentTarget != slideTarget;
            if (presentationGazeLimits && newScan && slideRecovery > 0f)
            {
                SetState(GazeState.Presenter, presenterTarget);
                ruleTimeRemaining = slideRecovery;
                return;
            }
            if (newScan) SetState(GazeState.Slide, slideTarget);
            ruleTimeRemaining = Random.Range(slideHold.x, slideHold.y);
            if (newScan) slideDuration = Mathf.Max(.1f, ruleTimeRemaining);
            if (presentationGazeLimits && newScan) slideRecovery = ruleTimeRemaining + Random.Range(8f, 11f);
        }
        else
        {
            SetState(GazeState.Authored, null);
            ruleTimeRemaining = Random.Range(aroundHold.x, aroundHold.y);
        }
        ruleTimeRemaining = Mathf.Max(.1f, ruleTimeRemaining);
    }

    public void ApplyAudienceState(float engagement, float clarity, float valence = 0f)
    {
        if (!float.IsNaN(engagement)) targetEngagement = Mathf.Clamp(engagement, -1f, 1f);
        if (!float.IsNaN(clarity)) targetClarity = Mathf.Clamp(clarity, -1f, 1f);
    }
    private void SetState(
        GazeState state,
        Transform target)
    {
        currentState = state;
        currentTarget = target;
        if (state == GazeState.Slide) slideElapsed = 0;

        personalTargetOffset =
            new Vector3(
                Random.Range(
                    -randomTargetOffsetRange.x,
                    randomTargetOffsetRange.x
                ),
                Random.Range(
                    -randomTargetOffsetRange.y,
                    randomTargetOffsetRange.y
                ),
                Random.Range(
                    -randomTargetOffsetRange.z,
                    randomTargetOffsetRange.z
                )
            );

        if (printStateLog)
        {
            Debug.Log(
                "[청중 시선] " +
                gameObject.name +
                " → " +
                state
            );
        }
    }

    private static float MeanDuration(Vector2 range) => Mathf.Max(.1f, (range.x + range.y) * .5f);

    private static Vector2 LimitGlance(Vector2 range, float maximum)
    {
        return range * Mathf.Min(1f, maximum / Mathf.Max(.01f, range.x, range.y));
    }
    private Vector3 SlideScanTarget(float progress)
    {
        if (slideImage)
        {
            var rect = slideImage.rect;
            var left = slideImage.TransformPoint(new Vector3(Mathf.Lerp(rect.xMin, rect.xMax, .225f), rect.center.y));
            var right = slideImage.TransformPoint(new Vector3(Mathf.Lerp(rect.xMin, rect.xMax, .775f), rect.center.y));
            var screenRight = Vector3.Cross(Vector3.up, (left + right) * .5f - gazeForwardReference.position);
            if (Vector3.Dot(right - left, screenRight) < 0f) (left, right) = (right, left);
            return Vector3.Lerp(left, right, Mathf.SmoothStep(0f, 1f, progress));
        }
        if (!slideMesh || slideMesh.transform != slideTarget)
            slideMesh = slideTarget.GetComponent<MeshFilter>();
        if (!slideMesh || !slideMesh.sharedMesh) return slideTarget.position + personalTargetOffset;
        var bounds = slideMesh.sharedMesh.bounds;
        Vector3 width = Vector3.zero;
        for (int axis = 0; axis < 3; axis++)
        {
            var extent = Vector3.zero;
            extent[axis] = bounds.extents[axis];
            Vector3 horizontal = Vector3.ProjectOnPlane(slideTarget.TransformVector(extent), Vector3.up);
            if (horizontal.sqrMagnitude > width.sqrMagnitude) width = horizontal;
        }
        Vector3 center = slideTarget.TransformPoint(bounds.center);
        Vector3 viewerRight = Vector3.Cross(Vector3.up, center - gazeForwardReference.position);
        if (Vector3.Dot(width, viewerRight) < 0) width = -width;
        return center + width * Mathf.Lerp(-.55f, .55f, Mathf.SmoothStep(0f, 1f, progress)) +
            Vector3.up * personalTargetOffset.y;
    }

    internal bool ApplyPointedSlideGaze(float duration, float x, float y)
    {
        if (!slideImage || !ApplyServerGaze(SlideTransitionAction, duration)) return false;
        serverSlideFocus = new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
        return true;
    }

    public bool ApplyServerGaze(
        string actionId,
        float duration,
        float clock = -1f)
    {
        if (string.IsNullOrWhiteSpace(
                actionId))
        {
            return false;
        }

        if (!headBone || !gazeForwardReference) return false;
        bool slideTransition = actionId == SlideTransitionAction;
        bool eyeContact = actionId == EyeContactAction;
        if ((slideTransition || eyeContact) && !CanTakeContextGaze) return false;
        if (disengaged || targetEngagement <= DisengageThreshold) return true;
        string normalized = actionId.ToLowerInvariant();
        var state = normalized.Contains("slide") || normalized.Contains("screen") ? GazeState.Slide :
            normalized.Contains("off_target") || normalized.Contains("withdrawal") ||
            normalized.Contains("disengaged") || normalized.Contains("gaze_shift") ||
            normalized.Contains("confused_glance") || normalized.Contains("device") ||
            normalized.Contains("laptop") || normalized.Contains("side_conversation") ? GazeState.Authored :
            GazeState.Presenter;
        if (state == GazeState.Presenter && !normalized.Contains("presenter") && !normalized.Contains("speaker"))
            return true;
        float now = clock < 0f ? Time.unscaledTime : clock;
        UpdateServerOverride(now);
        if (!slideTransition && presentationGazeLimits && ((hasServerOverride && state == serverOverrideState) ||
            (state == GazeState.Slide && slideRecovery > 0f))) return true;
        if (!eyeContact && presentationGazeLimits && hasServerOverride && serverOverrideState == GazeState.Slide && state == GazeState.Presenter)
            return true;
        if (presentationGazeLimits && state == GazeState.Presenter && !hasServerOverride && currentState == GazeState.Presenter)
            return true;
        Transform target = state == GazeState.Slide ? slideTarget :
            state == GazeState.Presenter ? presenterTarget : null;
        if (state != GazeState.Authored && !target) return false;
        serverOverrideState = state;
        serverOverrideTarget = target;
        serverSlideFocus = null;
        hasServerOverride = true;
        float limit = state == GazeState.Slide ? (presentationGazeLimits ? PresentationSlideGlance : MaximumSlideGlance) :
            state == GazeState.Authored ? Mathf.Lerp(2.5f, MaximumRoomGlance, (engagement + 1f) * .5f) : 2.5f;
        float hold = Mathf.Clamp(duration, state == GazeState.Slide && presentationGazeLimits ? 1.9f : .2f, limit);
        serverOverrideEndTime = now + hold;
        if (state == GazeState.Slide)
        {
            serverSlideElapsed = 0f;
            serverSlideDuration = hold;
            if (presentationGazeLimits) slideRecovery = hold + Random.Range(8f, 11f);
        }
        if (printStateLog)
        {
            Debug.Log(
                "[청중 시선 AI Override] " +
                gameObject.name +
                " → " +
                serverOverrideState +
                "\nAction ID: " +
                actionId
            );
        }
        return true;
    }

    private void UpdateServerOverride(float clock)
    {
        if (!hasServerOverride)
            return;

        if (clock >=
            serverOverrideEndTime)
        {
            hasServerOverride = false;
            serverOverrideTarget = null;
        }
    }
}
