using System.Collections.Generic;
using UnityEngine;
using Rehear.Evc.Audience;
using Rehear.Evc.Presentation;
using Rehear.Evc.Contracts;
using Unity.XR.CoreUtils;
using UnityEngine.XR.Hands;

[DefaultExecutionOrder(-150)]
public sealed class PresentationAudienceBindings : MonoBehaviour
{
    public AudienceSeating seating;
    public Transform presenterTarget;
    public Transform slideTarget;
    private PresentationFlowController randomReactionFlow;
    private PresentationFlowController waitingForStudyStart;
    private readonly List<AudienceGazeController> openingGazes = new();
    private AudienceAnimationPlayer[] randomPlayers;
    private double[] nextReactionTimes;
    private StudyTraceOpportunity[] replay;
    private int replayIndex;
    private PresentationFlowController presentationFlow;
    private int nextSlideListener;
    private double nextSlideGlance;
    private double nextHumorReaction;
    private RectTransform slideSurface;
    private Transform trackingSpace;
    private XRHandSubsystem hands;
    private readonly List<XRHandSubsystem> handSubsystems = new();
    private bool pointingAtSlide;
    private double pointStart, nextTrackingCheck;
    private AudienceAgent lookedAtListener;
    private double lookStarted, nextEyeContact;
    private bool acknowledgedLook;

    public void CloseStudyPlayback(string reason)
    {
        foreach (var agent in seating.members)
            if (agent) agent.GetComponent<AudienceAnimationPlayer>()?.CloseStudyPlayback(reason);
    }

    private void Start()
    {
        var flow = FindFirstObjectByType<PresentationFlowController>();
        if (!flow || flow.gameObject.scene != gameObject.scene)
            return;
        presentationFlow = flow;
        flow.SlideTransitioned += OnSlideTransition;
        flow.HumorDetected += OnHumorDetected;
        slideSurface = slideTarget ? slideTarget.Find("SlideScreen") as RectTransform : null;
        var origin = FindFirstObjectByType<XROrigin>();
        if (origin && origin.CameraFloorOffsetObject) trackingSpace = origin.CameraFloorOffsetObject.transform;
        if (flow.Study != null || AudienceExperiment.IsStudyRound(gameObject.scene.name))
            AdjustStudyScreen();

        foreach (var agent in seating.members)
        {
            agent.GetComponent<AudienceAnimationPlayer>()?.UsePresentationMotionLimits();
            agent.GetComponent<AudienceGazeController>()?.UsePresentationGazeLimits();
        }

        if (AudienceExperiment.IsStudyRound(gameObject.scene.name))
        {
            var study = AudienceExperiment.Study;
            foreach (var agent in seating.members)
            {
                agent.GetComponent<AudienceAnimationPlayer>()?.ConfigureStudy(study, flow.Clock, agent.AgentId);
                var gaze = agent.GetComponent<AudienceGazeController>();
                if (!gaze) continue;
                gaze.SetWaitingForPresentation(true);
                openingGazes.Add(gaze);
            }
            waitingForStudyStart = flow;
            if (study.ControlTrace != null && flow.UsesRandomAudienceReactions)
                replay = study.ControlTrace.opportunities;
        }
        if (!flow.UsesRandomAudienceReactions) return;
        randomReactionFlow = flow;
        randomPlayers = new AudienceAnimationPlayer[seating.members.Length];
        nextReactionTimes = new double[randomPlayers.Length];
        for (int i = 0; i < randomPlayers.Length; i++)
        {
            randomPlayers[i] = seating.members[i].GetComponent<AudienceAnimationPlayer>();
            nextReactionTimes[i] = Random.Range(1f, 5f);
        }
    }

    private void OnDestroy()
    {
        if (!presentationFlow) return;
        presentationFlow.SlideTransitioned -= OnSlideTransition;
        presentationFlow.HumorDetected -= OnHumorDetected;
    }

    private void AdjustStudyScreen()
    {
        if (!slideTarget || !presenterTarget) return;
        var forward = Vector3.ProjectOnPlane((trackingSpace ? trackingSpace : presenterTarget).forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < .01f) return;
        var right = Vector3.Cross(Vector3.up, forward);
        slideTarget.position += right * .30f - forward * .35f;
        slideTarget.localScale *= 1.12f;
    }

    private void OnSlideTransition() => SubmitSlideFocus(null);

    private void SubmitSlideFocus(Vector2? focus)
    {
        double elapsed = presentationFlow.Clock.ElapsedSeconds;
        if (elapsed < nextSlideGlance) return;
        var members = seating.members;
        for (int i = 0; i < members.Length; i++)
        {
            int index = (nextSlideListener + i) % members.Length;
            var member = members[index];
            if (!member || !member.TryGetComponent<AudienceGazeController>(out var gaze) ||
                !gaze.CanTakeContextGaze || !gaze.SlideTarget) continue;
            nextSlideListener = (index + 1) % members.Length;
            nextSlideGlance = elapsed + 2.5;
            presentationFlow.SubmitLocalReaction(new UnityCommandDto
            {
                agent_id = member.AgentId, start_time = (float)elapsed,
                layer = "GazeHead", action_id = AudienceGazeController.SlideTransitionAction,
                selected_variation_id = AudienceGazeController.SlideTransitionAction,
                has_slide_focus = focus.HasValue,
                slide_focus_x = focus.GetValueOrDefault().x,
                slide_focus_y = focus.GetValueOrDefault().y,
                duration = 1.9f, intensity = 1f, blend_mode = "override"
            }, focus.HasValue ? "pointed_slide_region" : "slide_transition");
            return;
        }
    }

    private void OnHumorDetected()
    {
        double elapsed = presentationFlow.Clock.ElapsedSeconds;
        if (elapsed < nextHumorReaction) return;
        foreach (var member in seating.members)
        {
            if (!member || !member.TryGetComponent<AudienceAnimationPlayer>(out var player) ||
                !player.CanReactToHumor) continue;
            nextHumorReaction = elapsed + 12;
            presentationFlow.SubmitLocalReaction(new UnityCommandDto
            {
                agent_id = member.AgentId, start_time = (float)elapsed, layer = "Face",
                action_id = "face.humor_smile", selected_variation_id = "EM_01.approving_smile",
                duration = 1.35f, intensity = .8f, blend_mode = "override"
            }, "deliberate_humor");
            return;
        }
    }

    private void UpdateSlidePointing()
    {
        if (!presentationFlow || presentationFlow.UsesRandomAudienceReactions ||
            presentationFlow.State != PresentationFlowState.Running ||
            presentationFlow.StudyAudienceFinished || presentationFlow.Clock.IsPaused ||
            !slideSurface || !trackingSpace)
        {
            pointingAtSlide = false;
            pointStart = 0;
            return;
        }

        double now = presentationFlow.Clock.ElapsedSeconds;
        if ((hands == null || !hands.running) && now >= nextTrackingCheck)
        {
            nextTrackingCheck = now + 2;
            SubsystemManager.GetSubsystems(handSubsystems);
            hands = handSubsystems.Find(subsystem => subsystem.running);
        }
        if (hands == null || !hands.running) return;
        if (!TryGetPoint(hands.rightHand, out var focus) && !TryGetPoint(hands.leftHand, out focus))
        {
            pointingAtSlide = false;
            pointStart = 0;
            return;
        }
        if (pointingAtSlide) return;
        if (pointStart == 0) pointStart = now;
        if (now < nextSlideGlance || now - pointStart < .35) return;
        pointingAtSlide = true;
        SubmitSlideFocus(focus);
    }

    private void UpdateEyeContact()
    {
        if (!presentationFlow || presentationFlow.Study == null || presentationFlow.UsesRandomAudienceReactions ||
            presentationFlow.State != PresentationFlowState.Running || presentationFlow.StudyAudienceFinished ||
            presentationFlow.Clock.IsPaused || !presenterTarget || !trackingSpace)
        {
            lookedAtListener = null;
            return;
        }
        var head = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.Head);
        if (!head.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out var rotation))
        {
            lookedAtListener = null;
            return;
        }
        var direction = trackingSpace.TransformDirection(rotation * Vector3.forward);
        AudienceAgent closest = null;
        float alignment = Mathf.Cos(6f * Mathf.Deg2Rad);
        foreach (var member in seating.members)
        {
            if (!member || !member.TryGetComponent<AudienceGazeController>(out var gaze) ||
                !gaze.CanTakeContextGaze) continue;
            var toListener = (gaze.HeadForwardReference.position - presenterTarget.position).normalized;
            float dot = Vector3.Dot(direction, toListener);
            if (dot <= alignment) continue;
            closest = member;
            alignment = dot;
        }
        double now = presentationFlow.Clock.ElapsedSeconds;
        if (closest != lookedAtListener)
        {
            lookedAtListener = closest;
            lookStarted = now;
            acknowledgedLook = false;
        }
        if (!closest || acknowledgedLook || now < nextEyeContact || now - lookStarted < .65) return;
        acknowledgedLook = true;
        nextEyeContact = now + 8;
        presentationFlow.SubmitLocalReaction(new UnityCommandDto
        {
            agent_id = closest.AgentId, start_time = (float)now, layer = "GazeHead",
            action_id = AudienceGazeController.EyeContactAction,
            selected_variation_id = AudienceGazeController.EyeContactAction,
            duration = 1.25f, intensity = 1f, blend_mode = "override"
        }, "presenter_looked_at_listener");
    }

    private bool TryGetPoint(XRHand hand, out Vector2 focus)
    {
        focus = default;
        if (!hand.isTracked ||
            !hand.GetJoint(XRHandJointID.IndexProximal).TryGetPose(out var indexBase) ||
            !hand.GetJoint(XRHandJointID.IndexIntermediate).TryGetPose(out var indexMiddle) ||
            !hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var indexTip) ||
            !hand.GetJoint(XRHandJointID.MiddleProximal).TryGetPose(out var middleBase) ||
            !hand.GetJoint(XRHandJointID.MiddleIntermediate).TryGetPose(out var middleJoint) ||
            !hand.GetJoint(XRHandJointID.MiddleTip).TryGetPose(out var middleTip)) return false;

        var indexDirection = indexTip.position - indexBase.position;
        if (Vector3.Angle(indexMiddle.position - indexBase.position, indexTip.position - indexMiddle.position) > 25f ||
            Vector3.Angle(middleJoint.position - middleBase.position, middleTip.position - middleJoint.position) < 35f)
            return false;
        var ray = new Ray(trackingSpace.TransformPoint(indexTip.position), trackingSpace.TransformDirection(indexDirection));
        var plane = new Plane(slideSurface.forward, slideSurface.position);
        if (!plane.Raycast(ray, out float distance) || distance > 10f) return false;
        var local = (Vector2)slideSurface.InverseTransformPoint(ray.GetPoint(distance));
        var rect = slideSurface.rect;
        if (!rect.Contains(local)) return false;
        focus = Rect.PointToNormalized(rect, local);
        return true;
    }

    private void Update()
    {
        if (waitingForStudyStart && waitingForStudyStart.State == PresentationFlowState.Running)
        {
            foreach (var gaze in openingGazes)
                if (gaze) gaze.SetWaitingForPresentation(false);
            openingGazes.Clear();
            waitingForStudyStart = null;
        }
        UpdateSlidePointing();
        UpdateEyeContact();
        if (!randomReactionFlow || randomReactionFlow.StudyAudienceFinished ||
            randomReactionFlow.State != PresentationFlowState.Running ||
            randomReactionFlow.Clock.IsPaused)
            return;

        double elapsed = randomReactionFlow.Clock.ElapsedSeconds;
        if (replay != null)
        {
            while (replayIndex < replay.Length && elapsed >= replay[replayIndex].time_sec)
            {
                var opportunity = replay[replayIndex];
                randomReactionFlow.SubmitStudyControlReaction(new AudienceReactionResponse
                {
                    request_id = "replay-" + ++replayIndex,
                    accepted_client_time_s = opportunity.time_sec,
                    audiences = opportunity.audiences,
                    commands = opportunity.commands
                });
            }
            return;
        }
        for (int i = 0; i < randomPlayers.Length; i++)
        {
            if (elapsed < nextReactionTimes[i])
                continue;

            var player = randomPlayers[i];
            if (player && player.TrySelectRandomReaction(out var action, out var duration))
            {
                if (randomReactionFlow.Study == null)
                    player.PlayServerVariation(action, duration, 1f);
                else
                    SubmitPilotOpportunity(i, elapsed, action, duration);
            }
            else if (randomReactionFlow.Study != null)
            {
                SubmitPilotOpportunity(i, elapsed, null, 0);
            }
            nextReactionTimes[i] = elapsed + Random.Range(3f, 5f);
        }
    }

    private void SubmitPilotOpportunity(int member, double elapsed, string action, float duration)
    {
        randomReactionFlow.SubmitStudyControlReaction(new AudienceReactionResponse
        {
            request_id = System.Guid.NewGuid().ToString("N"),
            accepted_client_time_s = elapsed,
            commands = action == null ? System.Array.Empty<UnityCommandDto>() : new[]
            {
                new UnityCommandDto
                {
                    agent_id = seating.members[member].AgentId, start_time = (float)elapsed, layer = "Body",
                    action_id = action, selected_variation_id = action, selected_behavior_id = action.Split('.')[0],
                    duration = Mathf.Clamp(duration, .2f, 60f), intensity = 1f, blend_mode = "override"
                }
            }
        });
    }

    private void Awake()
    {
        foreach(var agent in seating.members)
        {
            var body=agent.GetComponent<AudienceAnimationPlayer>();
            var random=agent.GetComponent<RandomAudienceAnimator>();
            if(random) random.enabled=false;
            if(body) body.enabled=true;
            var player=agent.GetComponent<LegacyAudienceEvcPlayer>();
            if(!player) player=agent.gameObject.AddComponent<LegacyAudienceEvcPlayer>();
            player.Configure(body);
            agent.Configure(agent.AgentId,agent.ActionRegistry);
            var gaze=agent.GetComponent<AudienceGazeController>();
            if(!gaze) gaze=AudienceGazeController.AttachUnconfiguredActor(agent.gameObject,presenterTarget,slideTarget);
            if(gaze) {gaze.ConfigureTargets(presenterTarget,slideTarget); gaze.enabled=true;}
        }
    }
}

