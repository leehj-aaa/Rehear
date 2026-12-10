using UnityEngine;

// Every reaction clip was authored with its own way of sitting. Blending a short reaction over the listening pose
// therefore swung the knees out and back within a few seconds, which no seated person does for a nod. While a
// reaction plays the feet stay planted where the listener was sitting and the knees keep pointing where they were;
// only the hips may move with the body. A real change of sitting pose still moves the legs, but unhurriedly.
// A hand that rests on a thigh goes with that thigh, so it does not hover where the reaction clip's knee would be.
public sealed class AudienceLegHold
{
    // The legs are fully held once reactions make up this share of the pose.
    private const float FullHoldWeight = .20f;
    // How quickly the legs follow a new sitting pose, in seconds (time constant).
    private const float SettleTime = 1.1f;
    // A wrist this close to a thigh, as a share of the thigh's length, is resting on it; beyond the second it is not.
    private const float RestingNear = .40f, RestingFar = .62f;

    private sealed class Leg
    {
        public Transform thigh, calf, foot;
        public Vector3 knee, ankle;                 // in the listener's own space
        public Quaternion thighRotation, calfRotation, footRotation;
        // Some clips store a shorter shin (a foot tucked behind the other leg), so the lengths are remembered too.
        public Vector3 calfOffset, footOffset;
        public Vector3 animatedHip, animatedKnee;   // this frame, before the legs are put back
        public Quaternion animatedRotation;
        public bool Valid => thigh && calf && foot;
    }

    private sealed class Arm
    {
        public Transform upper, lower, hand;
        // How much the hand rests on the left and the right thigh this frame. Hands clasped in the middle of the lap
        // rest on both; picking only the nearer thigh made the hand jump whenever the nearer one changed.
        public float onLeft, onRight;
        public Vector3 animatedPosition;
        public Quaternion animatedRotation;
        public bool Valid => upper && lower && hand;
    }

    private readonly Transform root;
    private readonly Leg[] legs = { new Leg(), new Leg() };
    private readonly Arm[] arms = { new Arm(), new Arm() };
    private bool captured;

    public AudienceLegHold(Transform root)
    {
        this.root = root;
        foreach (var bone in root.GetComponentsInChildren<Transform>())
            for (int i = 0; i < 2; i++)
            {
                string side = i == 0 ? "_l" : "_r";
                if (bone.name == "thigh" + side) legs[i].thigh = bone;
                else if (bone.name == "calf" + side) legs[i].calf = bone;
                else if (bone.name == "foot" + side) legs[i].foot = bone;
                else if (bone.name == "upperarm" + side) arms[i].upper = bone;
                else if (bone.name == "lowerarm" + side) arms[i].lower = bone;
                else if (bone.name == "hand" + side) arms[i].hand = bone;
            }
    }

    public void Reset() => captured = false;

    // reactionWeight: how much of the current pose comes from reactions that must not move the legs (0..1).
    // legsFree: an action that moves the legs on purpose (shifting in the seat) is playing.
    public void Apply(float reactionWeight, float legsFree, float delta)
    {
        if (!root || !legs[0].Valid || !legs[1].Valid) return;
        float hold = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(reactionWeight / FullHoldWeight));
        // With no reaction the remembered legs drift towards the animated sitting pose; during one they stay put.
        float follow = !captured ? 1f : (1f - hold) * (1f - Mathf.Exp(-Mathf.Max(0f, delta) / SettleTime));
        follow = Mathf.Max(follow, Mathf.Clamp01(legsFree));
        captured = true;
        var inverse = Quaternion.Inverse(root.rotation);
        foreach (var leg in legs)
        {
            leg.animatedHip = leg.thigh.position;
            leg.animatedKnee = leg.calf.position;
            leg.animatedRotation = leg.thigh.rotation;
            leg.knee = Vector3.Lerp(leg.knee, root.InverseTransformPoint(leg.calf.position), follow);
            leg.ankle = Vector3.Lerp(leg.ankle, root.InverseTransformPoint(leg.foot.position), follow);
            leg.thighRotation = Quaternion.Slerp(leg.thighRotation, inverse * leg.thigh.rotation, follow);
            leg.calfRotation = Quaternion.Slerp(leg.calfRotation, inverse * leg.calf.rotation, follow);
            leg.footRotation = Quaternion.Slerp(leg.footRotation, inverse * leg.foot.rotation, follow);
            leg.calfOffset = Vector3.Lerp(leg.calfOffset, leg.calf.localPosition, follow);
            leg.footOffset = Vector3.Lerp(leg.footOffset, leg.foot.localPosition, follow);
        }
        if (follow >= 1f) return;

        // Where the hands are in the animated pose, before the thighs under them move.
        foreach (var arm in arms)
        {
            arm.onLeft = arm.onRight = 0f;
            if (!arm.Valid) continue;
            arm.animatedPosition = arm.hand.position;
            arm.animatedRotation = arm.hand.rotation;
            arm.onLeft = RestingOn(arm.animatedPosition, legs[0]);
            arm.onRight = RestingOn(arm.animatedPosition, legs[1]);
        }

        foreach (var leg in legs)
        {
            leg.calf.localPosition = leg.calfOffset;
            leg.foot.localPosition = leg.footOffset;
            leg.thigh.rotation = root.rotation * leg.thighRotation;
            leg.calf.rotation = root.rotation * leg.calfRotation;
            // The hips may have moved with the body: bend the leg so the ankle is back on its spot.
            Reach(leg.thigh, leg.calf, leg.foot, root.TransformPoint(leg.ankle), root.TransformPoint(leg.knee));
            leg.foot.rotation = root.rotation * leg.footRotation;
        }

        foreach (var arm in arms)
        {
            float resting = Mathf.Max(arm.onLeft, arm.onRight);
            if (resting <= 0f) continue;
            // Carry the hand with the thigh(s) it rests on, sharing smoothly between the two.
            float right = arm.onRight / (arm.onLeft + arm.onRight);
            var movedLeft = legs[0].thigh.rotation * Quaternion.Inverse(legs[0].animatedRotation);
            var movedRight = legs[1].thigh.rotation * Quaternion.Inverse(legs[1].animatedRotation);
            var carried = Vector3.Lerp(
                legs[0].thigh.position + movedLeft * (arm.animatedPosition - legs[0].animatedHip),
                legs[1].thigh.position + movedRight * (arm.animatedPosition - legs[1].animatedHip), right);
            var moved = Quaternion.Slerp(movedLeft, movedRight, right);
            Reach(arm.upper, arm.lower, arm.hand, Vector3.Lerp(arm.animatedPosition, carried, resting), arm.lower.position);
            arm.hand.rotation = Quaternion.Slerp(arm.animatedRotation, moved * arm.animatedRotation, resting);
        }
    }

    private static float RestingOn(Vector3 hand, Leg leg)
    {
        float distance = DistanceToSegment(hand, leg.animatedHip, leg.animatedKnee) /
                         Mathf.Max(1e-4f, Vector3.Distance(leg.animatedHip, leg.animatedKnee));
        return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(RestingNear, RestingFar, distance));
    }

    private static float DistanceToSegment(Vector3 point, Vector3 from, Vector3 to)
    {
        var along = to - from;
        float t = Mathf.Clamp01(Vector3.Dot(point - from, along) / Mathf.Max(1e-8f, along.sqrMagnitude));
        return Vector3.Distance(point, from + along * t);
    }

    // Two-bone reach: the end joint goes to the target, the middle joint bends towards bendTowards.
    private static void Reach(Transform upper, Transform middle, Transform end, Vector3 target, Vector3 bendTowards)
    {
        var start = upper.position;
        float a = Vector3.Distance(start, middle.position);
        float b = Vector3.Distance(middle.position, end.position);
        var reach = target - start;
        if (a < 1e-4f || b < 1e-4f || reach.sqrMagnitude < 1e-8f) return;
        float distance = Mathf.Clamp(reach.magnitude, Mathf.Abs(a - b) + 1e-4f, (a + b) * .999f);
        var axis = reach.normalized;
        var bend = Vector3.ProjectOnPlane(bendTowards - start, axis);
        if (bend.sqrMagnitude < 1e-8f) bend = Vector3.ProjectOnPlane(middle.position - start, axis);
        if (bend.sqrMagnitude < 1e-8f) return;
        float along = (a * a - b * b + distance * distance) / (2f * distance);
        var joint = start + axis * along + bend.normalized * Mathf.Sqrt(Mathf.Max(0f, a * a - along * along));
        upper.rotation = Quaternion.FromToRotation(middle.position - start, joint - start) * upper.rotation;
        middle.rotation = Quaternion.FromToRotation(end.position - middle.position,
            start + axis * distance - middle.position) * middle.rotation;
    }
}
