using System.Linq;
using UnityEngine;

internal sealed class AudienceTypingPose
{
	private sealed class Arm
	{
		public Transform upper;

		public Transform lower;

		public Transform hand;

		public Transform index;

		public Transform pinky;

		public Transform middle;

		public Transform tip;

		public float side;
	}

	private readonly Arm[] arms;

	private readonly Transform spine;

	private readonly Transform actor;

	public AudienceTypingPose(Transform root)
	{
		actor = root;
		Transform[] bones = root.GetComponentsInChildren<Transform>();
		spine = Bone("spine_01");
		arms = new string[2] { "l", "r" }.Select((string s) => new Arm
		{
			upper = Bone("upperarm_" + s),
			lower = Bone("lowerarm_" + s),
			hand = Bone("hand_" + s),
			index = Bone("index_01_" + s),
			pinky = Bone("pinky_01_" + s),
			middle = Bone("middle_01_" + s),
			tip = Bone("middle_03_" + s),
			side = ((!(s == "l")) ? 1 : (-1))
		}).ToArray();
		Transform Bone(string name)
		{
			return bones.FirstOrDefault((Transform b) => b.name == name);
		}
	}

	public void Apply(Transform keyboard, float weight)
	{
		weight = Mathf.Clamp01(weight);
		AudienceSeatAssignment component = actor.GetComponent<AudienceSeatAssignment>();
		Vector3 vector = (((bool)component && (bool)component.Seat) ? component.Seat.transform.position : actor.position);
		float magnitude = Vector3.ProjectOnPlane(keyboard.position - vector, keyboard.up).magnitude;
		float num = Mathf.Lerp(6f, 27f, Mathf.InverseLerp(0.5f, 0.71f, magnitude));
		if ((bool)spine)
		{
			spine.rotation = Quaternion.AngleAxis(num * weight, keyboard.right) * spine.rotation;
		}
		Arm[] array = arms;
		foreach (Arm arm in array)
		{
			if (!arm.upper || !arm.lower || !arm.hand || !arm.index || !arm.pinky || !arm.middle || !arm.tip)
			{
				continue;
			}
			Quaternion rotation = arm.hand.rotation;
			Vector3 upwards = Vector3.Cross(arm.index.position - arm.hand.position, arm.pinky.position - arm.hand.position).normalized * arm.side;
			Quaternion rotation2 = Quaternion.LookRotation(arm.middle.position - arm.hand.position, upwards);
			Quaternion quaternion = Quaternion.LookRotation(keyboard.forward, keyboard.up) * Quaternion.Inverse(rotation2) * rotation;
			Quaternion quaternion2 = quaternion * Quaternion.Inverse(rotation);
			Vector3 vector2 = keyboard.TransformPoint(new Vector3(arm.side * 0.065f, 0.02f, -0.015f));
			Vector3 b = vector2 - quaternion2 * (arm.tip.position - arm.hand.position);
			Vector3 vector3 = Vector3.Lerp(arm.hand.position, b, weight);
			Vector3 position = arm.upper.position;
			float num2 = Vector3.Distance(position, arm.lower.position);
			float num3 = Vector3.Distance(arm.lower.position, arm.hand.position);
			Vector3 vector4 = vector3 - position;
			if (!(vector4.sqrMagnitude < 1E-06f) && !(num2 < 0.001f) && !(num3 < 0.001f))
			{
				Vector3 normalized = vector4.normalized;
				float num4 = Mathf.Clamp(vector4.magnitude, Mathf.Abs(num2 - num3) + 0.001f, (num2 + num3) * 0.995f);
				Vector3 vector5 = Vector3.ProjectOnPlane(arm.lower.position - position, normalized);
				if (vector5.sqrMagnitude < 1E-06f)
				{
					vector5 = Vector3.ProjectOnPlane(-keyboard.up + keyboard.right * arm.side, normalized);
				}
				float num5 = (num2 * num2 - num3 * num3 + num4 * num4) / (2f * num4);
				float num6 = Mathf.Sqrt(Mathf.Max(0f, num2 * num2 - num5 * num5));
				Vector3 vector6 = position + normalized * num5 + vector5.normalized * num6;
				arm.upper.rotation = Quaternion.FromToRotation(arm.lower.position - position, vector6 - position) * arm.upper.rotation;
				Vector3 vector7 = position + normalized * num4;
				arm.lower.rotation = Quaternion.FromToRotation(arm.hand.position - arm.lower.position, vector7 - arm.lower.position) * arm.lower.rotation;
				arm.hand.rotation = Quaternion.Slerp(rotation, quaternion, weight);
			}
		}
	}
}
