using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Rehear.Evc.Presentation;
using Rehear.Evc.Audience;

public class AudienceAnimationPlayer : MonoBehaviour, IAudienceStateReceiver
{
    [SerializeField] private Animator targetAnimator;
    [SerializeField] private AudienceGender gender = AudienceGender.Male;
    [SerializeField] private AudienceAnimationCatalog catalog;
    [SerializeField] private AnimationClip idleClipOverride;
    [SerializeField] private Vector3 headLocalGazeForward;
    internal Vector3 HeadLocalGazeForward => headLocalGazeForward;
    [SerializeField] private GameObject nativeFaceRig;
    [SerializeField] private string defaultIdleVariation = "BL_03.quiet_stable_posture";
    [SerializeField] private bool randomizeIdleStartTime = true;
    [SerializeField, Range(.3f, 2.5f)] private float blendDuration = 1.4f;
    [SerializeField] private bool printAnimationLog = true;
    [SerializeField] private GameObject photoPhone;
    [SerializeField] private GameObject devicePhone;
    [SerializeField] private AudioClip photoShutter;
    [SerializeField, Range(0,1)] private float photoShutterVolume=.10f;
    [SerializeField, Range(0,1)] private float photoShutterNormalizedTime=.30f;
    [SerializeField, Range(.2f, 1.5f)] private float photoTurnSmoothTime=.55f;
    [SerializeField, Range(.2f, 2f)] private float returnTurnSmoothTime=.75f;
    [SerializeField, Range(15f, 120f)] private float photoTurnMaxSpeed=55f;
    [SerializeField, Range(15f, 120f)] private float returnTurnMaxSpeed=40f;
    [SerializeField, Range(.15f, .65f)] private float photoRootTurnFraction=.35f;
    private AudioSource photoAudio;
    private AudioSource conversationAudio, typingAudio, sighAudio, reactionAudio;
    private AudioClip impressedClip, uncertainClip;
    private AudioClip understandingClip, realizationClip, laughClip;
    private bool ownsConversationAudio, conversationAudioStarted, typingAudioStarted;
    private const string ConversationAudioPath = "Study/Audio/SideConversation";
    private const string TypingAudioPath = "Study/Audio/LaptopTyping";
    private struct FaceRestPose
    {
        public Transform target;
        public Vector3 position, scale;
        public Quaternion rotation;
    }
    private FaceRestPose[] nativeFacePose;
    private sealed class FaceShape
    {
        public SkinnedMeshRenderer renderer;
        public int index;
        public float baseWeight;
        public bool applied;
        public AnimationCurve curve;
        public float curveDuration;
    }
    private FaceShape[] eyelidShapes, smileShapes, reactionShapes;
    private AudienceAnimationCatalog.FaceCurve[] faceCurves;
    private string faceVariation, faceRequestId, faceResponseId;
    private float faceAge, faceDuration, faceIntensity;
    private AudienceGazeController eyelidGaze;
    private bool presentationMotionLimits;
    private float headTiltCooldown;
    private float corePoseHold;
    private int lowEngagementSamples;
    private int negativeEvaluationSamples;
    private int closedPostureEvaluationSamples;
    private float nextSighTime;
    private static StudyRecorder drowsyStudy;
    private static int drowsyScene, drowsyRound;
    private static int lastSighScene;
    private static float nextRoomSighTime;
    private bool highUnderstandingAndInterest, lowUnderstandingAndInterest;
    private static int reactionAudioScene, reactionAudioRound, roomReactionAudioCount;
    private static StudyRecorder reactionAudioStudy;
    private static double nextRoomReactionAudioTime;
#if UNITY_EDITOR
    public static System.Action<AudienceAnimationPlayer,AudioClip,float> PreviewPhotoShutter;
    public static System.Action<AudienceAnimationPlayer, string, AudioClip> PreviewActionAudio;
#endif

    private sealed class Voice
    {
        public AnimationClipPlayable playable;
        public AnimationClip clip;
        public string variation;
        public int port;
        public BlendWeight blend;
        public bool shutterPlayed;
        public bool sighConsidered;
        public bool reactionAudioConsidered;
        public bool oneShot;
        public bool returningFromOneShot;
        public float positiveStrength, positiveAge;
        public string studyResponseId, studyRequestId;
    }
    private struct BlendWeight
    {
        private float start, control, end;
        public float Velocity { get; private set; }

        public void Begin(float current, float destination, float tangentSeconds)
        {
            start = current;
            control = Mathf.Clamp01(current + Velocity * tangentSeconds);
            end = destination;
        }

        public float Evaluate(float time, float duration)
        {
            float inverse = 1f - time;
            float startWeight = inverse * inverse * inverse;
            float controlWeight = 3f * inverse * inverse * time;
            Velocity = (3f * inverse * inverse * (control - start) +
                6f * inverse * time * (end - control)) / duration;
            return Mathf.Clamp01(startWeight * start + controlWeight * control +
                (1f - startWeight - controlWeight) * end);
        }
    }
    private readonly List<Voice> voices = new List<Voice>();
    private PlayableGraph playableGraph;
    private AnimationMixerPlayable mixer;
    private Voice target;
    // Keep the evaluated listening pose alive underneath temporary actions.
    private Voice core;
    private float coreWeight = 1f;
    private BlendWeight idleBlend;
    private float targetWeight, transitionElapsed, transitionDuration, remaining;
    private bool transitioning;
    private AnimationClip pendingTypingClip;
    private string pendingTypingVariation;
    private float pendingTypingDuration, pendingTypingIntensity;
    private AnimationClip pendingPhotoClip;
    private string pendingPhotoVariation;
    private float pendingPhotoDuration, pendingPhotoIntensity;
    private bool ownsSeatFacing;
    private float seatFacingYawVelocity;
    private float seatFacingTurnVariation;
    private float photoTorsoYaw, photoTorsoYawTarget, photoTorsoYawVelocity;
    private Transform photoFacingSpine;
    private bool questionTurn, questionPaused;
    private bool questionGestureStarted, questionSpeechReady;
    private Transform[] questionHands;
    private readonly float[] questionHandStart = new float[2], questionHandPeak = new float[2];
    private AudienceAnimationPlayer conversationPartner;
    private StudyRecorder study;
    private IPresentationClock studyClock;
    private string studyAgentId;
    private string pendingTypingRequestId, pendingPhotoRequestId;
    public bool IsQuestionTurn => questionTurn;
    internal bool CanReactToHumor => isActiveAndEnabled && !questionTurn && faceVariation == null &&
        !TypingLookTarget && !DeviceLookTarget && !IsTakingPhoto && ConversationWeight <= .1f &&
        (!presentationMotionLimits || !lowUnderstandingAndInterest);
    public bool IsAtBaseline => !IsBusy && !ownsSeatFacing;
    public bool IsReadyForQuestionSpeech => questionTurn && questionGestureStarted &&
        (questionSpeechReady || IsAtBaseline);
    public const string QuestionGesture = "QS_01.raise_hand_question";
    public Transform TypingLookTarget
    {
        get
        {
            bool typing = pendingTypingClip || voices.Exists(v => IsTyping(v.variation) && mixer.IsValid() && mixer.GetInputWeight(v.port) > .05f);
            var assignment = GetComponent<AudienceSeatAssignment>();
            return typing && assignment && assignment.Seat && assignment.Seat.HasLaptop ? assignment.Seat.laptopAnchor : null;
        }
    }
    private static bool IsTyping(string variation) => variation == "ACT_01.laptoptyping";
    private static bool IsPhoto(string variation) => variation == "ACT_02.photoslide";
    public Transform DeviceLookTarget => devicePhone && devicePhone.activeInHierarchy ? devicePhone.transform : null;
    public bool IsTakingPhoto => photoPhone && photoPhone.activeInHierarchy;
    public float ConversationWeight
    {
        get
        {
            if (!mixer.IsValid()) return 0;
            float weight = 0;
            foreach (var voice in voices)
                if (AudienceSeatAssignment.IsSideConversation(voice.variation)) weight += mixer.GetInputWeight(voice.port);
            return Mathf.Clamp01(weight);
        }
    }
    public float HeadNodWeight
    {
        get
        {
            if (!mixer.IsValid()) return 0;
            float weight = 0;
            foreach (var voice in voices)
                if (IsHeadNod(voice.variation)) weight += mixer.GetInputWeight(voice.port);
            return Mathf.Clamp01(weight);
        }
    }
    private static bool IsHeadNod(string variation) =>
        !string.IsNullOrEmpty(variation) &&
        (variation.IndexOf("nod", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
         AudienceAnimationCatalog.IsClarityRecovery(variation));
    private static float PositiveStrength(string variation) => variation switch
    {
        "EM_01.approving_smile" or "EM_01.soft_approval_nod" => 1f,
        "EM_01.positive_monitoring" or "AL_01.agreement_nod" => .8f,
        _ => 0f
    };

    internal float UnderstandingNodPitch
    {
        get
        {
            if (!mixer.IsValid()) return 0f;
            float pitch = 0f;
            foreach (var voice in voices)
            {
                float amplitude = voice.variation switch
                {
                    "CT_01.comprehension_nod" => 7f,
                    "AL_01.agreement_nod" => 4f,
                    "EM_01.soft_approval_nod" => 3f,
                    _ => 0f
                };
                float age = (float)voice.playable.GetTime();
                pitch += amplitude * mixer.GetInputWeight(voice.port) *
                    NodPulse(age, .12f, Mathf.Min(.85f, voice.clip.length * .68f));
            }
            return pitch;
        }
    }

    private static float NodPulse(float age, float start, float duration)
    {
        float phase = Mathf.Clamp01((age - start) / duration);
        float sine = Mathf.Sin(phase * Mathf.PI);
        return sine * sine;
    }
    public AudienceGender Gender => gender;
    public bool IsBusy => target != null || transitioning || pendingTypingClip || pendingPhotoClip;

#if UNITY_EDITOR
    public void SampleEditorSeatedPose()
    {
        if (Application.isPlaying || !catalog) return;
        if (!catalog.TryGetClip(defaultIdleVariation, gender, out var clip)) return;
        var position = transform.position; var rotation = transform.rotation;
        (idleClipOverride ? idleClipOverride : clip).SampleAnimation(gameObject, 0);
        transform.SetPositionAndRotation(position, rotation);
        RestoreNativeFacePose();
    }

    public bool SampleEditorPose(string variationId, float phase, Transform keyboard = null)
    {
        if (Application.isPlaying || !catalog || !catalog.TryGetClip(variationId, gender, out var clip))
            return false;
        var position = transform.position;
        var rotation = transform.rotation;
        clip.SampleAnimation(gameObject, clip.length * Mathf.Clamp01(phase));
        transform.SetPositionAndRotation(position, rotation);
        RestoreNativeFacePose();
        if (keyboard) new AudienceTypingPose(transform).Apply(keyboard, 1f);
        return true;
    }
#endif
    private void Reset() => targetAnimator = GetComponentInChildren<Animator>();
    private void OnEnable()
    {
        EnsureSeatFacingTiming();
        seatFacingYawVelocity=0;
        CreateAnimationGraph();
    }
    private void EnsureSeatFacingTiming()
    {
        if(seatFacingTurnVariation>0) return;
        // Editor previews build playable graphs manually, so OnEnable is not
        // guaranteed to run. Keep the per-audience timing deterministic there.
        uint hash=(uint)Animator.StringToHash(name);
        seatFacingTurnVariation=Mathf.Lerp(.9f,1.12f,(hash&1023)/1023f);
    }
    private void OnDisable() => DestroyAnimationGraph();
    private void OnDestroy() => DestroyAnimationGraph();
    private void Update() { if (!questionPaused) Advance(Time.deltaTime); }
    private void LateUpdate() { if (!questionPaused) ApplyPropPoses(); }

    private AudienceTypingPose typingPose;
    private Transform seatAdjustPelvis, seatAdjustSpine, seatAdjustNeck;
    private sealed class SeatAdjustArm
    {
        public Transform upper, lower, hand;
        public Vector3 position;
        public Quaternion rotation;
    }
    private SeatAdjustArm[] seatAdjustArms;

    // SeatAdjust was captured on a different chair. Preserve its lift and lateral
    // shuffle, but keep the pelvis and upper back in front of our fixed backrest.
    private void ApplySeatAdjustPose()
    {
        if (!mixer.IsValid()) return;
        float weight = 0;
        foreach (var voice in voices)
            if (voice.variation == "ACT_05.seatadjust") weight += mixer.GetInputWeight(voice.port);
        if (weight <= 0) return;
        var pose = GetComponent<AudienceSeatedPose>();
        if (!pose) return;
        if (!seatAdjustPelvis || !seatAdjustSpine || !seatAdjustNeck)
        {
            seatAdjustArms = new[] { new SeatAdjustArm(), new SeatAdjustArm() };
            foreach (var bone in GetComponentsInChildren<Transform>())
            {
                if (bone.name == "pelvis") seatAdjustPelvis = bone;
                else if (bone.name == "spine_01") seatAdjustSpine = bone;
                else if (bone.name == "neck_01") seatAdjustNeck = bone;
                for (int i = 0; i < 2; i++)
                {
                    string side = i == 0 ? "l" : "r";
                    if (bone.name == "upperarm_" + side) seatAdjustArms[i].upper = bone;
                    else if (bone.name == "lowerarm_" + side) seatAdjustArms[i].lower = bone;
                    else if (bone.name == "hand_" + side) seatAdjustArms[i].hand = bone;
                }
            }
        }
        if (!seatAdjustPelvis || !seatAdjustSpine || !seatAdjustNeck) return;
        foreach (var arm in seatAdjustArms)
            if (arm.hand) { arm.position = arm.hand.position; arm.rotation = arm.hand.rotation; }
        var hip = transform.InverseTransformPoint(seatAdjustPelvis.position);
        hip.z = Mathf.Lerp(hip.z, Mathf.Max(hip.z, pose.localHip.z), Mathf.Clamp01(weight));
        seatAdjustPelvis.position = transform.TransformPoint(hip);
        var torso = seatAdjustNeck.position - seatAdjustSpine.position;
        float pitch = Mathf.Atan2(Vector3.Dot(torso, transform.forward),
            Vector3.Dot(torso, transform.up)) * Mathf.Rad2Deg;
        float correction = Mathf.Max(0, -4f - pitch) * Mathf.Clamp01(weight);
        seatAdjustSpine.rotation = Quaternion.AngleAxis(correction, transform.right) * seatAdjustSpine.rotation;
        // Moving the torso must not push the authored hands through the thighs.
        foreach (var arm in seatAdjustArms)
        {
            if (!arm.upper || !arm.lower || !arm.hand) continue;
            var shoulder = arm.upper.position;
            float a = Vector3.Distance(shoulder, arm.lower.position);
            float b = Vector3.Distance(arm.lower.position, arm.hand.position);
            var delta = arm.position - shoulder;
            if (delta.sqrMagnitude < .000001f || a < .001f || b < .001f) continue;
            var direction = delta.normalized;
            float distance = Mathf.Clamp(delta.magnitude, Mathf.Abs(a - b) + .001f, (a + b) * .999f);
            var bend = Vector3.ProjectOnPlane(arm.lower.position - shoulder, direction);
            if (bend.sqrMagnitude < .000001f) bend = Vector3.ProjectOnPlane(-transform.up, direction);
            float along = (a * a - b * b + distance * distance) / (2 * distance);
            var elbow = shoulder + direction * along + bend.normalized * Mathf.Sqrt(Mathf.Max(0, a * a - along * along));
            arm.upper.rotation = Quaternion.FromToRotation(arm.lower.position - shoulder, elbow - shoulder) * arm.upper.rotation;
            arm.lower.rotation = Quaternion.FromToRotation(arm.hand.position - arm.lower.position,
                shoulder + direction * distance - arm.lower.position) * arm.lower.rotation;
            arm.hand.rotation = arm.rotation;
        }
    }

    public void ApplyPropPoses()
    {
        RestoreNativeFacePose();
        ApplyEyelids();
        ApplyPositiveSmile();
        ApplyFaceReaction();
        UpdateQuestionSpeechCue();
        ApplySeatAdjustPose();
        ApplyPhotoFacingPose();
        ApplyDeviceGrip();
        UpdatePhotoShutter();
        UpdateBoredSigh();
        UpdateReactionAudio();
        UpdateConversationAudio();
        var assignment=GetComponent<AudienceSeatAssignment>();
        var laptop = assignment && assignment.Seat && assignment.Seat.HasLaptop ? assignment.Seat.laptopAnchor : null;
        float weight=0;
        if (laptop && mixer.IsValid())
            foreach(var voice in voices) if(IsTyping(voice.variation)) weight+=mixer.GetInputWeight(voice.port);
        UpdateTypingAudio(laptop, weight);
        if(weight<=0) return;
        if(typingPose==null)typingPose=new AudienceTypingPose(transform);
        typingPose.Apply(assignment.Seat.laptopAnchor,weight);
    }

    public void ApplyAudienceState(float engagement, float clarity, float valence = 0f)
    {
        if (!presentationMotionLimits) return;
        highUnderstandingAndInterest = engagement >= .55f && clarity >= .55f;
        lowUnderstandingAndInterest = engagement <= -.55f && clarity <= -.55f;
        lowEngagementSamples = engagement <= -.34f ? Mathf.Min(2, lowEngagementSamples + 1) : 0;
        bool negative = valence <= -.30f || (engagement <= -.32f && clarity <= -.35f);
        negativeEvaluationSamples = negative ? Mathf.Min(2, negativeEvaluationSamples + 1) : 0;
        bool lowEngagementAndValence = engagement <= -.24f && valence <= -.045f;
        closedPostureEvaluationSamples = lowEngagementAndValence
            ? Mathf.Min(2, closedPostureEvaluationSamples + 1) : 0;
    }

    private void UpdateBoredSigh()
    {
        if (!Application.isPlaying || (lowUnderstandingAndInterest && uncertainClip) || lowEngagementSamples < 2 || target == null || target.sighConsidered ||
            target.variation is not ("EM_07.disengaged_negative" or "EM_07.gaze_withdrawal_negative" or "CT_07.low_response_flat") ||
            mixer.GetInputWeight(target.port) < .55f) return;

        target.sighConsidered = true;
        int scene = gameObject.scene.handle;
        float now = Time.unscaledTime;
        if (scene == lastSighScene && now < nextRoomSighTime || now < nextSighTime) return;
        var clip = Resources.Load<AudioClip>(gender == AudienceGender.Female
            ? "Study/Audio/BoredSighFemale" : "Study/Audio/BoredSighMale");
        if (!clip) return;

        sighAudio = GetOrCreateAudienceEmitter(sighAudio, "Audience Sigh");
        var head = eyelidGaze ? eyelidGaze.HeadForwardReference : null;
        sighAudio.transform.position = head ? head.position : transform.position + Vector3.up * 1.1f;
        sighAudio.PlayOneShot(clip, .33f);
        nextSighTime = now + 65f;
        lastSighScene = scene;
        nextRoomSighTime = now + 35f;
    }

    private void UpdateReactionAudio()
    {
        if (!Application.isPlaying || !presentationMotionLimits || questionTurn ||
            target == null || target.reactionAudioConsidered || mixer.GetInputWeight(target.port) < .55f ||
            studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)) return;

        bool impressed = highUnderstandingAndInterest && target.variation == "EM_01.soft_approval_nod";
        bool understood = highUnderstandingAndInterest &&
            target.variation is "CT_01.comprehension_nod" or "AL_01.agreement_nod";
        bool uncertain = lowUnderstandingAndInterest && target.variation is
            "CT_07.lost_understanding" or "CT_07.low_response_flat" or "CT_08.strong_confusion_disengagement";
        if (!impressed && !understood && !uncertain) return;
        var clip = impressed ? impressedClip : uncertain ? uncertainClip :
            target.variation == "CT_01.comprehension_nod" ? realizationClip : understandingClip;
        if (!clip) return;

        // Consider each gesture once so a held pose cannot repeat a vocal reaction.
        target.reactionAudioConsidered = true;
        PlayReactionAudio(clip, target.variation, target.studyRequestId, .18f);
    }

    private void PlayReactionAudio(AudioClip clip, string variation, string requestId, float volume)
    {
        if (!Application.isPlaying || !clip ||
            studyClock != null && (!studyClock.IsRunning || studyClock.IsPaused)) return;
        int scene = gameObject.scene.handle;
        int round = study?.Round ?? 0;
        if (reactionAudioScene != scene || reactionAudioStudy != study || reactionAudioRound != round)
        {
            reactionAudioScene = scene;
            reactionAudioStudy = study;
            reactionAudioRound = round;
            roomReactionAudioCount = 0;
            nextRoomReactionAudioTime = 15;
        }
        double now = studyClock?.ElapsedSeconds ?? Time.timeSinceLevelLoad;
        if (roomReactionAudioCount >= 2 || now < nextRoomReactionAudioTime) return;

        // A shared room limit lets only one listener react, including simultaneous commands.
        roomReactionAudioCount++;
        nextRoomReactionAudioTime = now + 60;
        reactionAudio = GetOrCreateAudienceEmitter(reactionAudio, "Quiet Listener Reaction");
        var head = eyelidGaze ? eyelidGaze.HeadForwardReference : null;
        reactionAudio.transform.position = head ? head.position : transform.position + Vector3.up * 1.1f;
        reactionAudio.PlayOneShot(clip, volume);
        study?.Record(new StudyEvent
        {
            event_type = "audio_onset", time_sec = now, agent_id = studyAgentId,
            request_id = requestId, action_code = variation,
            source = clip.name, intensity = volume, requested_duration_sec = clip.length,
            presentation_success = true
        });
    }

    private void ApplyEyelids()
    {
        if (!mixer.IsValid()) return;
        float drowsyWeight = 0f;
        foreach (var voice in voices)
            if (voice.variation == "ACT_04.drowsynod") drowsyWeight += mixer.GetInputWeight(voice.port);

        if (!eyelidGaze) eyelidGaze = GetComponent<AudienceGazeController>();
        var forward = eyelidGaze ? eyelidGaze.HeadForwardReference : null;
        // Ease the lids as the head lowers past 12°, reaching a slight closure at 32°.
        float down = forward ? Vector3.Dot(forward.forward, -transform.up) : 0f;
        float loweredLids = Mathf.SmoothStep(0f, 18f, Mathf.InverseLerp(.208f, .530f, down));
        if (drowsyWeight <= .001f && loweredLids <= .001f) return;

        if (eyelidShapes == null)
        {
            var eyelids = new List<FaceShape>();
            foreach (var renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = renderer.sharedMesh;
                if (!mesh) continue;
                for (int index = 0; index < mesh.blendShapeCount; index++)
                {
                    string name = mesh.GetBlendShapeName(index);
                    if (name.EndsWith("eyeBlinkLeft", System.StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith("eyeBlinkRight", System.StringComparison.OrdinalIgnoreCase))
                        eyelids.Add(new FaceShape { renderer = renderer, index = index });
                }
            }
            eyelidShapes = eyelids.ToArray();
        }
        foreach (var eyelid in eyelidShapes)
        {
            if (!eyelid.renderer) continue;
            if (!eyelid.applied) eyelid.baseWeight = eyelid.renderer.GetBlendShapeWeight(eyelid.index);
            float drowsyLids = Mathf.Lerp(eyelid.baseWeight, Mathf.Max(eyelid.baseWeight, 50f), drowsyWeight);
            eyelid.renderer.SetBlendShapeWeight(eyelid.index, Mathf.Max(drowsyLids, loweredLids));
            eyelid.applied = true;
        }
    }

    private static void RestoreFaceWeights(FaceShape[] shapes)
    {
        if (shapes == null) return;
        foreach (var shape in shapes)
        {
            if (shape.applied && shape.renderer)
                shape.renderer.SetBlendShapeWeight(shape.index, shape.baseWeight);
            shape.applied = false;
        }
    }

    private void ApplyPositiveSmile()
    {
        if (!mixer.IsValid() || questionTurn) return;
        float strength = 0f;
        foreach (var voice in voices)
        {
            if (voice.positiveStrength <= 0f) continue;
            float settled = Mathf.SmoothStep(1f, .48f, Mathf.InverseLerp(2.25f, 4.2f, voice.positiveAge));
            strength += voice.positiveStrength * settled * mixer.GetInputWeight(voice.port);
        }
        if (strength < .001f) return;
        if (smileShapes == null)
        {
            var smiles = new List<FaceShape>();
            foreach (var renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = renderer.sharedMesh;
                if (!mesh) continue;
                for (int index = 0; index < mesh.blendShapeCount; index++)
                {
                    string name = mesh.GetBlendShapeName(index);
                    int separator = name.LastIndexOf('.');
                    if (separator >= 0) name = name.Substring(separator + 1);
                    if (name is "mouthSmileLeft" or "mouthSmileRight")
                        smiles.Add(new FaceShape { renderer = renderer, index = index });
                }
            }
            smileShapes = smiles.ToArray();
        }
        float desired = 72f * Mathf.Clamp01(strength);
        foreach (var smile in smileShapes)
        {
            if (!smile.renderer) continue;
            if (!smile.applied) smile.baseWeight = smile.renderer.GetBlendShapeWeight(smile.index);
            smile.renderer.SetBlendShapeWeight(smile.index, Mathf.Max(smile.baseWeight, desired));
            smile.applied = true;
        }
    }

    private void ApplyFaceReaction()
    {
        if (faceCurves == null || faceAge >= faceDuration) return;
        foreach (var shape in reactionShapes)
        {
            if (!shape.renderer) continue;
            if (!shape.applied) shape.baseWeight = shape.renderer.GetBlendShapeWeight(shape.index);
            float clipTime = faceAge / faceDuration * shape.curveDuration;
            float weight = shape.curve.Evaluate(clipTime) * faceIntensity;
            shape.renderer.SetBlendShapeWeight(shape.index, Mathf.Clamp(shape.baseWeight + weight, 0f, 100f));
            shape.applied = true;
        }
    }

    private static AudienceAnimationCatalog.FaceCurve FacePulse(string shape, float weight) => new()
    {
        shape = shape,
        weight = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(.32f, weight),
            new Keyframe(.55f, weight * .85f), new Keyframe(1f, 0f))
    };

    private static readonly AudienceAnimationCatalog.FaceCurve[] ApprovalFace =
        { FacePulse("mouthSmileLeft", 48f), FacePulse("mouthSmileRight", 48f),
          FacePulse("cheekSquintLeft", 15f), FacePulse("cheekSquintRight", 15f) };
    private static readonly AudienceAnimationCatalog.FaceCurve[] TryingFace =
        { FacePulse("browDownLeft", 27f), FacePulse("browDownRight", 27f),
          FacePulse("mouthPressLeft", 15f), FacePulse("mouthPressRight", 15f) };
    private static readonly AudienceAnimationCatalog.FaceCurve[] DisagreementFace =
        { FacePulse("mouthPressLeft", 33f), FacePulse("mouthPressRight", 23f),
          FacePulse("browOuterUpRight", 18f) };

    private bool TryPlayFace(string variation, float duration, float intensity, string requestId)
    {
        var curves = catalog.GetFaceCurves(variation, gender);
        if (curves == null || curves.Length == 0)
            curves = variation switch
            {
                "EM_01.approving_smile" => ApprovalFace,
                "CT_05.trying_to_understand" => TryingFace,
                _ => DisagreementFace
            };
        var shapes = new List<FaceShape>();
        foreach (var renderer in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = renderer.sharedMesh;
            if (!mesh) continue;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                string key = AudienceAnimationCatalog.BlendShapeKey(mesh.GetBlendShapeName(i));
                var channel = System.Array.Find(curves, candidate =>
                    string.Equals(candidate.shape, key, System.StringComparison.OrdinalIgnoreCase));
                if (channel != null)
                    shapes.Add(new FaceShape { renderer = renderer, index = i, curve = channel.weight,
                        curveDuration = channel.weight[channel.weight.length - 1].time });
            }
        }
        if (shapes.Count == 0 || intensity <= 0f || faceVariation == variation) return false;

        StopFaceReaction("interrupted");
        faceCurves = curves;
        reactionShapes = shapes.ToArray();
        faceVariation = variation;
        faceAge = 0f;
        faceDuration = Mathf.Clamp(duration, .75f, 1.6f);
        faceIntensity = Mathf.Clamp01(intensity);
        faceRequestId = requestId;
        if (study == null || requestId == null) return true;
        faceResponseId = System.Guid.NewGuid().ToString("N");
        RecordFaceEvent("motion_onset", null);
        return true;
    }

    private void RecordFaceEvent(string eventType, string reason) => study?.Record(new StudyEvent
    {
        event_type = eventType, request_id = faceRequestId, status = faceResponseId,
        agent_id = studyAgentId, action_code = faceVariation, time_sec = studyClock.ElapsedSeconds,
        intensity = faceIntensity, requested_duration_sec = faceDuration,
        source = "Face", reason = reason, presentation_success = true
    });

    private void StopFaceReaction(string reason)
    {
        RestoreFaceWeights(reactionShapes);
        if (faceResponseId != null) RecordFaceEvent("motion_offset", reason);
        faceResponseId = faceRequestId = faceVariation = null;
        faceCurves = null;
        reactionShapes = null;
    }

    private void RestoreNativeFacePose()
    {
        if (!nativeFaceRig || !targetAnimator) return;
        if (nativeFacePose == null)
        {
            var reference = FindFaceRoot(nativeFaceRig.transform);
            var target = FindFaceRoot(targetAnimator.transform);
            if (!reference || !target)
            {
                nativeFacePose = System.Array.Empty<FaceRestPose>();
                return;
            }
            var localBones = new Dictionary<string, Transform>(System.StringComparer.Ordinal);
            foreach (var bone in target.GetComponentsInChildren<Transform>(true))
                if (bone != target) localBones.TryAdd(bone.name, bone);
            var poses = new List<FaceRestPose>(localBones.Count);
            foreach (var bone in reference.GetComponentsInChildren<Transform>(true))
                if (localBones.TryGetValue(bone.name, out var destination))
                    poses.Add(new FaceRestPose
                    {
                        target = destination, position = bone.localPosition,
                        rotation = bone.localRotation, scale = bone.localScale
                    });
            nativeFacePose = poses.ToArray();
        }
        // A shared Generic clip can animate this rig with another avatar's bind offsets.
        // Keep the native face skeleton and let blend shapes and late gaze drive expressions.
        foreach (var bone in nativeFacePose)
        {
            bone.target.SetLocalPositionAndRotation(bone.position, bone.rotation);
            bone.target.localScale = bone.scale;
        }
    }

    private static Transform FindFaceRoot(Transform root)
    {
        foreach (var bone in root.GetComponentsInChildren<Transform>(true))
            if (bone.name == "head" && bone.parent && bone.parent.name == "neck_02") return bone;
        return null;
    }

    private void ApplyPhotoFacingPose()
    {
        if(Mathf.Abs(photoTorsoYaw)<.001f) return;
        if(!photoFacingSpine)
            foreach(var bone in GetComponentsInChildren<Transform>(true))
                if(bone.name=="spine_01") { photoFacingSpine=bone; break; }
        if(photoFacingSpine)
            photoFacingSpine.rotation=Quaternion.AngleAxis(photoTorsoYaw,Vector3.up)*photoFacingSpine.rotation;
    }

    private Transform[] gripJoints;
    private void UpdatePhotoShutter()
    {
        if(!IsTakingPhoto || !mixer.IsValid() || target==null || target.variation!="ACT_02.photoslide")return;
        // One shutter at the held shooting pose, never during entry/exit or per frame.
        if(target.shutterPlayed || target.playable.GetTime()<target.clip.length*photoShutterNormalizedTime || mixer.GetInputWeight(target.port)<.5f)return;
        target.shutterPlayed=true;
        if(!photoShutter)return;
#if UNITY_EDITOR
        if(!Application.isPlaying){PreviewPhotoShutter?.Invoke(this,photoShutter,photoShutterVolume);return;}
#endif
        if(!photoAudio){
            var emitter = new GameObject("Photo Shutter");
            emitter.transform.SetParent(transform, false);
            photoAudio=emitter.AddComponent<AudioSource>();
            photoAudio.playOnAwake=false;photoAudio.loop=false;photoAudio.spatialBlend=1;
            photoAudio.minDistance=1;photoAudio.maxDistance=12;
            photoAudio.dopplerLevel=0f;
            photoAudio.rolloffMode=AudioRolloffMode.Linear;
        }
        photoAudio.transform.position = photoPhone.transform.position;
        photoAudio.PlayOneShot(photoShutter,photoShutterVolume);
    }
    // Apply after animation evaluation, including in the manual editor preview.
    // The source clip leaves the distal fingers straight; curl them round the
    // handset while preserving its animated wrist and palm pose.
    public void ApplyDeviceGrip()
    {
        if (!DeviceLookTarget || !mixer.IsValid()) return;
        float weight = 0;
        foreach (var voice in voices)
            if (voice.variation == "ACT_03.devicechecking") weight += mixer.GetInputWeight(voice.port);
        // Rotate the wrist together with the prop so the palm never separates
        // from it. The handset's physical top is its local -Y axis.
        var hand = devicePhone.transform.parent;
        var upright = Quaternion.LookRotation(devicePhone.transform.forward, -transform.up);
        var correction = upright * Quaternion.Inverse(devicePhone.transform.rotation);
        hand.rotation = Quaternion.RotateTowards(hand.rotation, correction * hand.rotation, 25f * Mathf.Clamp01(weight));
        if (gripJoints == null)
        {
            var found = new List<Transform>();
            foreach (var bone in GetComponentsInChildren<Transform>())
                if (bone.name.EndsWith("_02_r") || bone.name.EndsWith("_03_r"))
                    if (bone.name.StartsWith("index_") || bone.name.StartsWith("middle_") ||
                        bone.name.StartsWith("ring_") || bone.name.StartsWith("pinky_")) found.Add(bone);
            gripJoints = found.ToArray();
        }
        foreach (var joint in gripJoints)
        {
            if (!joint || joint.childCount == 0) continue;
            var direction = joint.GetChild(0).position - joint.position;
            var axis = Vector3.Cross(direction, devicePhone.transform.forward);
            if (axis.sqrMagnitude < 0.000001f) continue;
            float curl = joint.name.Contains("_02_") ? 45f : 35f;
            joint.rotation = Quaternion.AngleAxis(curl * Mathf.Clamp01(weight), axis.normalized) * joint.rotation;
        }
    }

    public bool HasQuestionGesture => catalog && catalog.TryGetClip(QuestionGesture, gender, out var clip) && clip.length > 0;

    public void ReserveQuestionTurn()
    {
        questionTurn = true;
        questionGestureStarted = questionSpeechReady = false;
        StopAction();
    }

    public bool PlayQuestionGesture()
    {
        if (!questionTurn || !IsAtBaseline || !playableGraph.IsValid() || !catalog ||
            !catalog.TryGetClip(QuestionGesture, gender, out var clip)) return false;
        questionHands = new Transform[2];
        foreach (var bone in GetComponentsInChildren<Transform>())
        {
            if (bone.name == "hand_l") questionHands[0] = bone;
            if (bone.name == "hand_r") questionHands[1] = bone;
        }
        for (int i = 0; i < 2; i++)
            questionHandStart[i] = questionHandPeak[i] = questionHands[i] ?
                Vector3.Dot(questionHands[i].position - transform.position, transform.up) : 0;
        questionSpeechReady = false;
        questionGestureStarted = true;
        PlayClip(QuestionGesture, clip, clip.length, 1);
        return true;
    }

    // Read the evaluated pose: begin speaking as the raised hand starts descending,
    // independently of the male/female clip length and its final baseline blend.
    private void UpdateQuestionSpeechCue()
    {
        if (!questionTurn || !questionGestureStarted || questionSpeechReady || questionPaused) return;
        for (int i = 0; i < 2; i++)
        {
            if (!questionHands[i]) continue;
            float height = Vector3.Dot(questionHands[i].position - transform.position, transform.up);
            questionHandPeak[i] = Mathf.Max(questionHandPeak[i], height);
            if (questionHandPeak[i] - questionHandStart[i] >= .15f &&
                questionHandPeak[i] - height >= .025f)
                questionSpeechReady = true;
        }
    }

    public void SetQuestionPaused(bool paused)
    {
        questionPaused = paused;
        if (mixer.IsValid()) mixer.SetSpeed(paused ? 0 : 1);
    }

    public void ReleaseQuestionTurn()
    {
        SetQuestionPaused(false);
        questionTurn = false;
        questionGestureStarted = questionSpeechReady = false;
    }

    private bool CreateAnimationGraph()
    {
        DestroyAnimationGraph();
        if (!targetAnimator) targetAnimator = GetComponentInChildren<Animator>();
        var idle = idleClipOverride;
        if (!idle && catalog) catalog.TryGetClip(defaultIdleVariation, gender, out idle);
        if (!idle && catalog) catalog.TryGetClip("BL_01.neutral_listening", gender, out idle);
        if (!targetAnimator || !idle) return false;
        playableGraph = PlayableGraph.Create(name + "_ServerAudienceGraph");
        playableGraph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
        mixer = AnimationMixerPlayable.Create(playableGraph, 1);
        var idlePlayable = AnimationClipPlayable.Create(playableGraph, idle);
        idlePlayable.SetApplyFootIK(false);
        idlePlayable.SetApplyPlayableIK(false);
        if (randomizeIdleStartTime) idlePlayable.SetTime(Random.Range(0, idle.length));
        playableGraph.Connect(idlePlayable, 0, mixer, 0);
        mixer.SetInputWeight(0, 1);
        var output = AnimationPlayableOutput.Create(playableGraph, "AudienceAnimation", targetAnimator);
        output.SetSourcePlayable(mixer);
        playableGraph.Play();
        return true;
    }

    public bool TrySelectRandomReaction(out string action, out float duration)
    {
        action = null;
        duration = 0;
        if (!catalog || questionTurn) return false;

        var seat = GetComponent<AudienceSeatAssignment>();
        AudienceAnimationCatalog.Entry selected = null;
        AnimationClip selectedClip = null;
        int candidateCount = 0;
        foreach (var entry in catalog.Entries)
        {
            string id = entry?.variationId;
            if (string.IsNullOrEmpty(id) || id == target?.variation ||
                id.StartsWith("AP_") || id.StartsWith("QS_") || AudienceAnimationCatalog.IsClarityRecovery(id) ||
                id == "ACT_08.side_conversation_r" || (seat && !seat.Allows(id)))
                continue;

            var clip = gender == AudienceGender.Female ? entry.femaleClip : entry.maleClip;
            if (clip && Random.Range(0, ++candidateCount) == 0)
            {
                selected = entry;
                selectedClip = clip;
            }
        }

        if (selected == null) return false;
        action = selected.variationId;
        duration = selectedClip.length;
        return true;
    }

    public void ConfigureStudy(StudyRecorder recorder, IPresentationClock clock, string agentId)
    {
        study = recorder;
        studyClock = clock;
        studyAgentId = agentId;
    }

    public void CloseStudyPlayback(string reason)
    {
        foreach (var voice in voices) RecordStudyOffset(voice, reason);
        StopFaceReaction(reason);
    }

    public bool PlayServerVariation(string variationId, float requestedDuration, float intensity,
        string studyRequestId = null, bool humor = false)
    {
        // Presentation reactions can interrupt each other; the explicit Q&A speaking turn is reserved.
        if (questionTurn) return false;
        if (!isActiveAndEnabled || !playableGraph.IsValid() || !catalog) return false;
        var seat = GetComponent<AudienceSeatAssignment>();
        if (seat && !seat.Allows(variationId)) return false;
        bool hasBodyClip = catalog.TryResolveClip(variationId, gender, out var clip, out var canonicalId);
        if (AudienceAnimationCatalog.IsFaceReaction(canonicalId))
        {
            bool played = PresentationSuppression(canonicalId) == null &&
                TryPlayFace(canonicalId, requestedDuration, intensity, studyRequestId);
            if (played && humor) PlayReactionAudio(laughClip, canonicalId, studyRequestId, .15f);
            return played;
        }
        if (AudienceAnimationCatalog.IsClarityRecovery(target?.variation) ||
            voices.Exists(voice => voice.returningFromOneShot && AudienceAnimationCatalog.IsClarityRecovery(voice.variation)))
            return false;
        if (AudienceSeatAssignment.IsSideConversation(variationId))
        {
            // Never trust a character ID or an incoming L/R suffix to choose the side.
            return TryStartConversationPair(seat, requestedDuration, intensity, studyRequestId);
        }
        if (!hasBodyClip) return false;
        // The wire format contains aliases such as device_checking/laptop_typing.
        // Props, seat-facing and interruption deduplication must use the resolved ID.
        variationId = canonicalId;
        if (PresentationSuppression(variationId) != null) return false;
        if (study != null && variationId == "ACT_04.drowsynod")
        {
            // One visible drowsiness gesture per study round, independent of
            // the separate quiet sigh limiter.
            drowsyStudy = study;
            drowsyScene = gameObject.scene.handle;
            drowsyRound = study.Round;
        }
        if (presentationMotionLimits && IsHeadGesture(variationId))
        {
            uint actorHash = (uint)Animator.StringToHash(name);
            headTiltCooldown = 22f + actorHash % 7;
        }
        ReleaseConversationPartner();
        if(IsTyping(variationId))
        {
            if(!seat || !seat.Seat || !seat.Seat.HasLaptop || !seat.Seat.laptopAnchor) return false;
            ownsSeatFacing=true;
            if(target == null || !IsTyping(target.variation))
            {
                if(!pendingTypingClip) BeginTransition(core, core != null ? coreWeight : 0);
                pendingTypingClip=clip; pendingTypingVariation=variationId;
                pendingTypingDuration=requestedDuration; pendingTypingIntensity=intensity;
                pendingTypingRequestId = studyRequestId;
                return true;
            }
        }
        if(IsPhoto(variationId))
        {
            if(!seat || !seat.Seat) return false;
            ownsSeatFacing=true;
            if(target == null || !IsPhoto(target.variation))
            {
                if(!pendingPhotoClip) BeginTransition(core,core != null ? coreWeight : 0);
                pendingPhotoClip=clip; pendingPhotoVariation=variationId;
                pendingPhotoDuration=requestedDuration; pendingPhotoIntensity=intensity;
                pendingPhotoRequestId = studyRequestId;
                return true;
            }
        }
        pendingTypingClip=null; pendingPhotoClip=null;
        PlayClip(variationId,clip,requestedDuration,intensity,studyRequestId);
        return true;
    }

    internal void UsePresentationMotionLimits()
    {
        presentationMotionLimits = true;
        // Load the short clips during setup, before the presenter starts speaking.
        impressedClip = Resources.Load<AudioClip>(gender == AudienceGender.Female
            ? "Study/Audio/ImpressedOhFemale" : "Study/Audio/ImpressedOhMale");
        uncertainClip = Resources.Load<AudioClip>(gender == AudienceGender.Female
            ? "Study/Audio/UncertainHmmFemale" : "Study/Audio/UncertainHmmMale");
        string suffix = gender == AudienceGender.Female ? "Female" : "Male";
        understandingClip = Resources.Load<AudioClip>("Study/Audio/UnderstandingAh" + suffix);
        realizationClip = Resources.Load<AudioClip>("Study/Audio/UnderstoodAha" + suffix);
        laughClip = Resources.Load<AudioClip>("Study/Audio/ShortLaugh" + suffix);
    }

    private static bool IsHeadTilt(string variation) => variation is "AL_02.slight_head_tilt_check" or
        "EM_02.curious_head_tilt" or "CT_05.head_tilt_recheck" or "CT_06.furrowed_head_tilt";

    private static bool IsHeadGesture(string variation) => IsHeadTilt(variation) || variation == "ACT_07.self_contact" ||
        (IsHeadNod(variation) && !AudienceAnimationCatalog.IsClarityRecovery(variation));

    internal string PresentationSuppressionForCommand(string variation) => catalog &&
        catalog.TryResolveClip(variation, gender, out _, out var resolved) ? PresentationSuppression(resolved) : null;

    private string PresentationSuppression(string variation)
    {
        if (faceVariation == variation) return "face_reaction_playing";
        if (voices.Exists(voice => voice.returningFromOneShot && voice.variation == variation))
            return "one_shot_returning";
        if (!presentationMotionLimits) return null;
        if (study != null && variation == "ACT_04.drowsynod")
        {
            if (studyClock.ElapsedSeconds < 45d) return "opening_listening_window";
            if (drowsyStudy == study && drowsyScene == gameObject.scene.handle && drowsyRound == study.Round)
                return "room_drowsiness_limit";
        }
        if (studyClock != null && (variation.StartsWith("EM_05.", System.StringComparison.Ordinal) ||
            variation.StartsWith("EM_06.", System.StringComparison.Ordinal) || variation.StartsWith("EM_07.", System.StringComparison.Ordinal) ||
            variation.StartsWith("CT_06.", System.StringComparison.Ordinal) || variation.StartsWith("CT_07.", System.StringComparison.Ordinal) ||
            variation.StartsWith("CT_08.", System.StringComparison.Ordinal)))
        {
            bool sustainedClosedPosture = variation == "EM_07.closed_posture_negative" &&
                closedPostureEvaluationSamples >= 2;
            double openingSeconds = sustainedClosedPosture ? 20d : 30d;
            if (studyClock.ElapsedSeconds < openingSeconds) return "opening_listening_window";
            if (negativeEvaluationSamples < 2 && !sustainedClosedPosture) return "negative_evaluation_not_sustained";
        }
        if (headTiltCooldown > 0f && IsHeadGesture(variation)) return "head_gesture_cooldown";
        if (corePoseHold > 0f && core != null && core.variation != variation &&
            !AudienceAnimationCatalog.IsFaceReaction(variation) && IsCoreVariation(variation, catalog.IsOneShot(variation)))
            return "core_pose_minimum_hold";
        return null;
    }

    private static bool IsCoreVariation(string variation, bool oneShot) => !oneShot &&
        !variation.StartsWith("ACT_", System.StringComparison.Ordinal) && variation != QuestionGesture;

    private bool TryStartConversationPair(AudienceSeatAssignment seat, float duration, float intensity, string studyRequestId)
    {
        if(!seat || !seat.TryGetConversationVariation(out var ownVariation))return false;
        var otherSeat=seat.Seat.conversationPartner.Occupant;
        var other=otherSeat.GetComponent<AudienceAnimationPlayer>();
        // Validate both participants before changing either pose. A Q&A turn wins.
        if(!isActiveAndEnabled || !playableGraph.IsValid() || !catalog ||
           !other || !other.isActiveAndEnabled || other.questionTurn ||
           !other.playableGraph.IsValid() || !other.catalog ||
           !otherSeat.TryGetConversationVariation(out var otherVariation) ||
           !catalog.TryResolveClip(ownVariation,gender,out var ownClip,out var ownId) ||
           !other.catalog.TryResolveClip(otherVariation,other.gender,out var otherClip,out var otherId))return false;
        if(conversationPartner!=other)ReleaseConversationPartner();
        if(other.conversationPartner!=this)other.ReleaseConversationPartner();
        if (!conversationPartner) ownsConversationAudio = true;
        conversationPartner=other;other.conversationPartner=this;
        pendingTypingClip=null;other.pendingTypingClip=null;
        PlayClip(ownId,ownClip,duration,intensity,studyRequestId);
        other.PlayClip(otherId,otherClip,duration,intensity,studyRequestId);
        return true;
    }

    private void ReleaseConversationPartner()
    {
        var other=conversationPartner;
        StopConversationAudio();
        conversationPartner=null;
        if(!other || other.conversationPartner!=this)return;
        other.StopConversationAudio();
        other.conversationPartner=null;
        if(other.mixer.IsValid() && other.target!=null && AudienceSeatAssignment.IsSideConversation(other.target.variation)) {
            other.remaining=float.PositiveInfinity;
            other.BeginTransition(other.core,other.core!=null?other.coreWeight:0);
        }
    }

    private void UpdateConversationAudio()
    {
        if (!ownsConversationAudio || !conversationPartner) return;
        float weight = Mathf.Min(ConversationWeight, conversationPartner.ConversationWeight);
        if (weight < .12f) return;
        if (!conversationAudioStarted)
        {
            conversationAudioStarted = true;
            conversationAudio = StartActionAudio(conversationAudio, ConversationAudioPath, "Quiet Side Conversation");
        }
        if (conversationAudio)
        {
            conversationAudio.transform.position = (transform.position + conversationPartner.transform.position) * .5f + Vector3.up * 1.15f;
            float ending = Mathf.Clamp01(Mathf.Min(remaining, conversationPartner.remaining) / .18f);
            conversationAudio.volume = .35f * Mathf.InverseLerp(.12f, .75f, weight) * ending;
        }
    }

    private void UpdateTypingAudio(Transform laptop, float weight)
    {
        if (!laptop || weight < .12f)
        {
            StopActionAudio(typingAudio, TypingAudioPath, ref typingAudioStarted);
            return;
        }
        if (!typingAudioStarted)
        {
            typingAudioStarted = true;
            typingAudio = StartActionAudio(typingAudio, TypingAudioPath, "Quiet Laptop Typing");
        }
        if (typingAudio)
        {
            typingAudio.transform.position = laptop.position;
            typingAudio.volume = .25f * Mathf.InverseLerp(.12f, .75f, weight);
        }
    }

    private AudioSource StartActionAudio(AudioSource source, string clipPath, string emitterName)
    {
        var clip = Resources.Load<AudioClip>(clipPath);
        if (!clip) return source;
#if UNITY_EDITOR
        if (!Application.isPlaying)
        {
            PreviewActionAudio?.Invoke(this, clipPath, clip);
            return source;
        }
#endif
        source = GetOrCreateAudienceEmitter(source, emitterName);
        source.loop = true;
        source.clip = clip;
        source.volume = 0f;
        source.Play();
        return source;
    }

    private AudioSource GetOrCreateAudienceEmitter(AudioSource source, string emitterName)
    {
        if (source) return source;
        var emitter = new GameObject(emitterName);
        emitter.transform.SetParent(transform, false);
        source = emitter.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 1f;
        source.dopplerLevel = 0f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 2f;
        source.maxDistance = 8f;
        return source;
    }

    private void StopConversationAudio()
    {
        StopActionAudio(conversationAudio, ConversationAudioPath, ref conversationAudioStarted);
        ownsConversationAudio = false;
    }

    private void StopActionAudio(AudioSource source, string clipPath, ref bool started)
    {
        if (!started) return;
        if (source) source.Stop();
#if UNITY_EDITOR
        if (!Application.isPlaying) PreviewActionAudio?.Invoke(this, clipPath, null);
#endif
        started = false;
    }

    private void PlayClip(string variationId, AnimationClip clip, float requestedDuration, float intensity, string studyRequestId = null)
    {
        // Repeated evaluations of the same gesture update its strength/time without rewinding it.
        // A completed one-shot needs a NEW input to crossfade into, never a time reset
        // on an input which is still contributing to the visible pose.
        bool oneShot = catalog.IsOneShot(variationId);
        bool isCore = IsCoreVariation(variationId, oneShot);
        var next = voices.Find(v => v.variation == variationId && v.clip == clip &&
            ((!oneShot && clip.isLooping) || v.playable.GetTime() < clip.length - .01f));
        if (next == null)
        {
            int port = 1;
            while (voices.Exists(v => v.port == port)) port++;
            if (port >= mixer.GetInputCount()) mixer.SetInputCount(port + 1);
            var playable = AnimationClipPlayable.Create(playableGraph, clip);
            playable.SetApplyFootIK(false);
            playable.SetApplyPlayableIK(false);
            playable.SetSpeed(1);
            // Enter looping listening clips close to their authored neutral start.
            // Starting at an arbitrary point can crossfade into a completely different
            // limb pose and produces a visible pop. A small deterministic offset keeps
            // listeners from moving in lockstep without skipping into mid-gesture.
            if (isCore && clip.isLooping && randomizeIdleStartTime && !variationId.StartsWith("AP_", System.StringComparison.Ordinal))
            {
                uint phaseHash = (uint)Animator.StringToHash(name + "|" + variationId);
                float normalizedOffset = Mathf.Lerp(0f, .08f, (phaseHash & 1023) / 1023f);
                playable.SetTime(clip.length * normalizedOffset);
            }
            playableGraph.Connect(playable, 0, mixer, port);
            mixer.SetInputWeight(port, 0);
            next = new Voice { playable = playable, clip = clip, variation = variationId, port = port, oneShot = oneShot,
                positiveStrength = presentationMotionLimits ? PositiveStrength(variationId) : 0f };
            voices.Add(next);
        }
        float weight = Mathf.Clamp01(intensity);
        if (isCore)
        {
            if (presentationMotionLimits && core != next)
                corePoseHold = 7f + ((uint)Animator.StringToHash(name) % 4);
            core = next;
            coreWeight = weight;
        }
        remaining = isCore ? float.PositiveInfinity : oneShot ? clip.length : Mathf.Max(.2f, requestedDuration);
        // Same target refreshes must not restart the easing curve every evaluation.
        if (target != next || !Mathf.Approximately(targetWeight, weight))
        {
            if (study != null && studyRequestId != null && weight > 0 && next.studyResponseId == null)
            {
                next.studyResponseId = System.Guid.NewGuid().ToString("N");
                next.studyRequestId = studyRequestId;
                study.Record(new StudyEvent
                {
                    event_type = "motion_onset", request_id = studyRequestId, status = next.studyResponseId,
                    agent_id = studyAgentId, action_code = variationId, time_sec = studyClock.ElapsedSeconds,
                    intensity = weight, presentation_success = true, source = "Body"
                });
            }
            BeginTransition(next, weight);
        }
        if (printAnimationLog) Debug.Log($"[청중 전환] {name}: {variationId}, 요청 {remaining:F1}s, 블렌드 {transitionDuration:F1}s", this);
    }

    private void RecordStudyOffset(Voice voice, string reason)
    {
        if (voice.studyResponseId == null) return;
        study.Record(new StudyEvent
        {
            event_type = "motion_offset", request_id = voice.studyRequestId, status = voice.studyResponseId,
            agent_id = studyAgentId, action_code = voice.variation, time_sec = studyClock.ElapsedSeconds,
            reason = reason, source = "Body"
        });
        voice.studyResponseId = null;
    }

    private void BeginTransition(Voice next, float weight, float? duration = null)
    {
        bool leavingRecovery = AudienceAnimationCatalog.IsClarityRecovery(target?.variation);
        EnsureSeatFacingTiming();
        target = next;
        targetWeight = next != null ? weight : 0;
        transitionElapsed = 0;
        transitionDuration = Mathf.Max(.1f, blendDuration*seatFacingTurnVariation);
        if (next?.oneShot == true)
            transitionDuration = Mathf.Min(transitionDuration, next.clip.length * .25f);
        else if (next != null && next != core && !next.clip.isLooping)
            transitionDuration = Mathf.Min(transitionDuration,
                Mathf.Max(presentationMotionLimits ? .45f : .2f, next.clip.length * .35f));
        // Let the opening head motion of a comprehension nod contribute early.
        if (next?.variation == "CT_01.comprehension_nod")
            transitionDuration = Mathf.Min(transitionDuration, .20f);
        if (AudienceAnimationCatalog.IsClarityRecovery(next?.variation))
            transitionDuration = Mathf.Min(presentationMotionLimits ? .55f : .28f, next.clip.length * .25f);
        else if (leavingRecovery)
            transitionDuration = presentationMotionLimits ? .70f : .45f;
        transitionDuration = Mathf.Max(.001f, duration ?? transitionDuration);

        // Carry the current mix and its rate into an interrupted transition.
        // Shorten the shared tangent only when a weight would leave the valid mix.
        float tangent = transitionDuration / 3f;
        tangent = LimitBlendTangent(tangent, mixer.GetInputWeight(0), idleBlend.Velocity);
        foreach (var voice in voices)
            tangent = LimitBlendTangent(tangent, mixer.GetInputWeight(voice.port), voice.blend.Velocity);

        float backgroundWeight = core != null && target != core ? (1f - targetWeight) * coreWeight : 0f;
        idleBlend.Begin(mixer.GetInputWeight(0), 1f - targetWeight - backgroundWeight, tangent);
        foreach (var voice in voices)
            voice.blend.Begin(mixer.GetInputWeight(voice.port),
                voice == target ? targetWeight : voice == core ? backgroundWeight : 0f, tangent);
        transitioning = true;
    }

    private static float LimitBlendTangent(float tangent, float weight, float velocity) =>
        velocity < 0f ? Mathf.Min(tangent, weight / -velocity) : tangent;

    private float OneShotReturnDuration(Voice voice)
    {
        float preferred = AudienceAnimationCatalog.IsClarityRecovery(voice.variation)
            ? (presentationMotionLimits ? .70f : .45f)
            : .85f * seatFacingTurnVariation;
        return Mathf.Min(preferred, voice.clip.length * .25f);
    }

    public void StopAction()
    {
        StopFaceReaction("action_stopped");
        ReleaseConversationPartner();
        pendingTypingClip=null; pendingPhotoClip=null;
        core = null;
        if (mixer.IsValid()) BeginTransition(null, 0);
        else SetPhotoPhoneVisible(false);
    }

    private void Advance(float delta)
    {
        RestoreFaceWeights(reactionShapes);
        RestoreFaceWeights(eyelidShapes);
        RestoreFaceWeights(smileShapes);
        if (faceCurves != null && (faceAge += delta) >= faceDuration) StopFaceReaction("face_finished");
        if (!mixer.IsValid()) return;
        headTiltCooldown = Mathf.Max(0f, headTiltCooldown - delta);
        corePoseHold = Mathf.Max(0f, corePoseHold - delta);
        if (target != null && AudienceSeatAssignment.IsSideConversation(target.variation))
        {
            var assignment = GetComponent<AudienceSeatAssignment>();
            if (!assignment || !assignment.TryGetConversationVariation(out var direction) || direction != target.variation)
                StopAction();
        }
        UpdateSeatFacing(delta);
        if (target?.oneShot == true)
        {
            // Use the clip clock so the return overlaps the authored tail of the gesture.
            float duration = OneShotReturnDuration(target);
            if (target.playable.GetTime() >= target.clip.length - duration)
            {
                target.returningFromOneShot = true;
                remaining = float.PositiveInfinity;
                BeginTransition(core, core != null ? coreWeight : 0, duration);
            }
        }
        // One-shot clips hold their final pose rather than wrapping while fading out.
        foreach (var voice in voices)
        {
            if (voice.positiveStrength > 0f && voice.positiveAge < 4.2f) voice.positiveAge += delta;
            if (voice.clip.isLooping && !voice.oneShot) continue;
            double end = Mathf.Max(0, voice.clip.length - .001f);
            if (voice.playable.GetTime() + delta >= end)
            {
                voice.playable.SetTime(end);
                voice.playable.SetSpeed(0);
            }
        }
        if (transitioning)
        {
            // A delayed frame must not skip most of a visible crossfade.
            transitionElapsed += Mathf.Min(delta, .067f);
            float t = Mathf.Clamp01(transitionElapsed / transitionDuration);
            mixer.SetInputWeight(0, idleBlend.Evaluate(t, transitionDuration));
            foreach (var voice in voices)
                mixer.SetInputWeight(voice.port, voice.blend.Evaluate(t, transitionDuration));
            if (transitionElapsed >= transitionDuration)
            {
                transitioning = false;
                for (int i = voices.Count - 1; i >= 0; i--)
                {
                    var voice = voices[i];
                    if (voice == target || voice == core) continue;
                    RecordStudyOffset(voice, "blend_finished");
                    playableGraph.Disconnect(mixer, voice.port);
                    voice.playable.Destroy();
                    voices.RemoveAt(i);
                }
            }
        }
        if (target != null && !target.oneShot)
        {
            remaining -= delta;
            if (remaining <= 0)
            {
                ReleaseConversationPartner();
                remaining = float.PositiveInfinity;
                BeginTransition(core, core != null ? coreWeight : 0);
            }
        }
        float photoWeight = 0, deviceWeight = 0;
        foreach (var voice in voices)
        {
            if (voice.variation == "ACT_02.photoslide") photoWeight += mixer.GetInputWeight(voice.port);
            if (voice.variation == "ACT_03.devicechecking") deviceWeight += mixer.GetInputWeight(voice.port);
        }
        // Photo uses both hands; device checking holds the phone in the right hand.
        // During a crossfade show only the dominant action's grip, never two phones.
        SetPhotoPhoneVisible(photoWeight > .05f && photoWeight >= deviceWeight,
            deviceWeight > .05f && deviceWeight > photoWeight);
    }

    private void UpdateSeatFacing(float delta)
    {
        if(!ownsSeatFacing) return;
        EnsureSeatFacingTiming();
        var assignment=GetComponent<AudienceSeatAssignment>();
        var seat=assignment ? assignment.Seat : null;
        if(!seat) { pendingTypingClip=null; pendingPhotoClip=null; ownsSeatFacing=false; return; }
        if((pendingTypingClip || (target != null && IsTyping(target.variation))) && (!seat.HasLaptop || !seat.laptopAnchor))
        {
            pendingTypingClip=null;
            BeginTransition(core, core != null ? coreWeight : 0);
        }
        bool faceLaptop=pendingTypingClip || (target != null && IsTyping(target.variation));
        float photoWeight=0;
        if(mixer.IsValid())
            foreach(var voice in voices)
                if(IsPhoto(voice.variation)) photoWeight+=mixer.GetInputWeight(voice.port);
        // Keep the root facing the screen until the outgoing photo pose has
        // completely faded. This prevents the torso blend and root return from
        // pulling in opposite directions.
        bool faceSlide=pendingPhotoClip || (target != null && IsPhoto(target.variation)) || photoWeight>.01f;
        var pose=GetComponent<AudienceSeatedPose>();
        var correction=pose ? pose.facingCorrection : Quaternion.identity;
        var facing=seat.transform.rotation;
        if(faceLaptop)
        {
            var direction=seat.laptopAnchor.position-seat.transform.position;
            direction.y=0;
            if(direction.sqrMagnitude>.0001f) facing=Quaternion.LookRotation(direction,Vector3.up);
        }
        else if(faceSlide)
        {
            var gaze=GetComponentInChildren<AudienceGazeController>();
            var slide=gaze ? gaze.SlideTarget : null;
            if(slide)
            {
                var direction=slide.position-seat.transform.position;
                direction.y=0;
                if(direction.sqrMagnitude>.0001f) facing=Quaternion.LookRotation(direction,Vector3.up);
            }
        }
        var desired=facing*correction;
        photoTorsoYawTarget=0;
        if(faceSlide)
        {
            // A seated person turns mostly from the waist. Rotating the entire
            // character makes the feet and knees skate around the chair.
            var seated=seat.transform.rotation*correction;
            float totalYaw=Mathf.DeltaAngle(seated.eulerAngles.y,desired.eulerAngles.y);
            photoTorsoYawTarget=totalYaw*(1f-photoRootTurnFraction);
            var euler=desired.eulerAngles;
            desired=Quaternion.Euler(euler.x,seated.eulerAngles.y+totalYaw*photoRootTurnFraction,euler.z);
        }
        // Ease the seated root into and out of the slide-facing pose. A bounded
        // angular speed prevents a large target change from snapping in one frame.
        bool turningToAction=faceLaptop||faceSlide;
        float smoothTime=(turningToAction?photoTurnSmoothTime:returnTurnSmoothTime)*seatFacingTurnVariation;
        float maxSpeed=(turningToAction?photoTurnMaxSpeed:returnTurnMaxSpeed)/seatFacingTurnVariation;
        float turnDelta=Mathf.Min(.05f,Mathf.Max(0,delta));
        float yaw=Mathf.SmoothDampAngle(transform.eulerAngles.y,desired.eulerAngles.y,
            ref seatFacingYawVelocity,smoothTime,maxSpeed,turnDelta);
        photoTorsoYaw=Mathf.SmoothDampAngle(photoTorsoYaw,photoTorsoYawTarget,
            ref photoTorsoYawVelocity,smoothTime,maxSpeed,turnDelta);
        var desiredEuler=desired.eulerAngles;
        transform.rotation=Quaternion.Euler(desiredEuler.x,yaw,desiredEuler.z);
        // Turn around the seated hip, not the FBX's offset root pivot.
        if(pose) transform.position=seat.transform.position-transform.rotation*Vector3.Scale(pose.localHip,transform.localScale);
        float angle=Quaternion.Angle(transform.rotation,desired);
        if(pendingTypingClip && angle<4f)
        {
            var clip=pendingTypingClip;
            pendingTypingClip=null;
            PlayClip(pendingTypingVariation,clip,pendingTypingDuration,pendingTypingIntensity,pendingTypingRequestId);
        }
        float torsoAngle=Mathf.Abs(Mathf.DeltaAngle(photoTorsoYaw,photoTorsoYawTarget));
        if(pendingPhotoClip && Mathf.Max(angle,torsoAngle)<3f)
        {
            var clip=pendingPhotoClip;
            pendingPhotoClip=null;
            PlayClip(pendingPhotoVariation,clip,pendingPhotoDuration,pendingPhotoIntensity,pendingPhotoRequestId);
        }
        if(!faceLaptop && !faceSlide && angle<.1f && torsoAngle<.1f)
        {
            transform.rotation=desired;
            seatFacingYawVelocity=0; photoTorsoYaw=photoTorsoYawTarget=photoTorsoYawVelocity=0;
            ownsSeatFacing=false;
        }
    }

    private void SetPhotoPhoneVisible(bool visible, bool deviceVisible = false)
    {
        if (photoPhone && photoPhone.activeSelf != visible) photoPhone.SetActive(visible);
        if (devicePhone && devicePhone.activeSelf != deviceVisible) devicePhone.SetActive(deviceVisible);
    }
    private void DestroyAnimationGraph()
    {
        CloseStudyPlayback("graph_destroyed");
        if (sighAudio) sighAudio.Stop();
        if (reactionAudio) reactionAudio.Stop();
        RestoreFaceWeights(eyelidShapes);
        RestoreFaceWeights(smileShapes);
        ReleaseConversationPartner();
        StopActionAudio(typingAudio, TypingAudioPath, ref typingAudioStarted);
        SetPhotoPhoneVisible(false);
        if (playableGraph.IsValid()) playableGraph.Destroy();
        voices.Clear(); target = core = null; transitioning = false;
        idleBlend = default;
        pendingTypingClip=null; pendingPhotoClip=null; ownsSeatFacing=false; seatFacingYawVelocity=0;
        photoTorsoYaw=photoTorsoYawTarget=photoTorsoYawVelocity=0; photoFacingSpine=null;
        questionTurn = questionPaused = false;
    }
}
