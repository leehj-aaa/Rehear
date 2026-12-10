using System.Linq;
using UnityEngine;

internal sealed class AudienceNoteTakingProps
{
	private sealed class Arm
	{
		private readonly Transform upper;

		private readonly Transform lower;

		private readonly Transform hand;

		private Quaternion upperPose;

		private Quaternion lowerPose;

		private Quaternion handPose;

		private bool adjusted;

		private Vector3 elbowHang;

		private float elbowHangWeight;

		public void HangElbow(Vector3 direction, float weight)
		{
			elbowHang = direction;
			elbowHangWeight = Mathf.Clamp01(weight);
		}

		public Arm(Transform[] bones, string side)
		{
			upper = bones.FirstOrDefault((Transform b) => b.name == "upperarm_" + side);
			lower = bones.FirstOrDefault((Transform b) => b.name == "lowerarm_" + side);
			hand = bones.FirstOrDefault((Transform b) => b.name == "hand_" + side);
		}

		public Vector3 ReachOnPlane(Vector3 wrist, Vector3 normal)
		{
			if (!upper || !lower || !hand)
			{
				return wrist;
			}
			Vector3 vector = wrist - upper.position;
			float num = (Vector3.Distance(upper.position, lower.position) + Vector3.Distance(lower.position, hand.position)) * 0.994f;
			if (vector.sqrMagnitude <= num * num)
			{
				return wrist;
			}
			Vector3 vector2 = normal * Vector3.Dot(vector, normal);
			float num2 = num * num - vector2.sqrMagnitude;
			if (num2 <= 0f)
			{
				return wrist;
			}
			return upper.position + vector2 + Vector3.ClampMagnitude(vector - vector2, Mathf.Sqrt(num2));
		}

		public Vector3 ForearmDirectionAt(Vector3 target)
		{
			Vector3 elbow;
			Vector3 wrist;
			return TrySolveWrist(target, out elbow, out wrist) ? (wrist - elbow).normalized : Vector3.zero;
		}

		public void Move(Vector3 offset, float weight, Quaternion? wrist = null)
		{
			if ((bool)upper && (bool)lower && (bool)hand)
			{
				upperPose = upper.localRotation;
				lowerPose = lower.localRotation;
				handPose = hand.localRotation;
				adjusted = true;
				Quaternion rotation = (wrist.HasValue ? Quaternion.Slerp(hand.rotation, wrist.Value, weight) : hand.rotation);
				Vector3 elbow;
				Vector3 wrist2;
				if (offset.sqrMagnitude < 1E-06f)
				{
					hand.rotation = rotation;
				}
				else if (TrySolveWrist(hand.position + offset * weight, out elbow, out wrist2))
				{
					upper.rotation = Quaternion.FromToRotation(lower.position - upper.position, elbow - upper.position) * upper.rotation;
					lower.rotation = Quaternion.FromToRotation(hand.position - lower.position, wrist2 - lower.position) * lower.rotation;
					hand.rotation = rotation;
				}
			}
		}

		private bool TrySolveWrist(Vector3 target, out Vector3 elbow, out Vector3 wrist)
		{
			elbow = (wrist = Vector3.zero);
			if (!upper || !lower || !hand)
			{
				return false;
			}
			Vector3 position = upper.position;
			float num = Vector3.Distance(position, lower.position);
			float num2 = Vector3.Distance(lower.position, hand.position);
			Vector3 vector = target - position;
			if (num < 0.001f || num2 < 0.001f || vector.sqrMagnitude < 1E-06f)
			{
				return false;
			}
			Vector3 normalized = vector.normalized;
			Vector3 vector2 = Vector3.ProjectOnPlane(lower.position - position, normalized);
			if (vector2.sqrMagnitude < 1E-06f)
			{
				return false;
			}
			if (elbowHangWeight > 0f)
			{
				Vector3 vector3 = Vector3.ProjectOnPlane(elbowHang, normalized);
				if (vector3.sqrMagnitude > 1E-06f)
				{
					vector2 = Vector3.Slerp(vector2.normalized, vector3.normalized, elbowHangWeight);
				}
			}
			float num3 = Mathf.Clamp(vector.magnitude, Mathf.Abs(num - num2) + 0.001f, (num + num2) * 0.995f);
			float num4 = (num * num - num2 * num2 + num3 * num3) / (2f * num3);
			elbow = position + normalized * num4 + vector2.normalized * Mathf.Sqrt(Mathf.Max(0f, num * num - num4 * num4));
			wrist = position + normalized * num3;
			return true;
		}

		public void Restore()
		{
			if (adjusted)
			{
				if ((bool)upper)
				{
					upper.localRotation = upperPose;
				}
				if ((bool)lower)
				{
					lower.localRotation = lowerPose;
				}
				if ((bool)hand)
				{
					hand.localRotation = handPose;
				}
				adjusted = false;
			}
		}
	}

	public const string Variation = "ACT_09.note_taking";

	private AudienceSeat seat;

	private readonly Transform hand;

	private readonly Transform middleKnuckle;

	private readonly Transform index;

	private readonly Transform thumb;

	private readonly Transform supportHand;

	private readonly Transform spine;

	private readonly Transform neck;

	private readonly Transform leftThigh;

	private readonly Transform rightThigh;

	private readonly Transform leftKnee;

	private readonly Transform rightKnee;

	private Quaternion spinePose;

	private Quaternion neckPose;

	private bool leaned;

	private const float ClipReach = 0.5f;

	private const float ShoulderHeight = 0.4f;

	private const float MaximumLean = 28f;

	private const float PenGripDistance = 0.033f;

	private const float TipClearance = 0.0005f;

	private const float MaximumLapWristBend = 22f;

	private const float LapNotebookAlongThighs = 0.76f;

	private const float LapUprightDegrees = 8f;

	private const float LapElbowHang = 0.65f;

	private static readonly Vector3 LapWritingSpot = new Vector3(0.03f, 0f, 0.02f);

	private readonly Arm writingArm;

	private readonly Arm supportArm;

	private readonly GameObject notebook;

	private readonly float lapNotebookClearance;

	private Vector3 placementOffset;

	private Bounds paperBounds;

	private Vector3[] paperVertices;

	private int[] paperTriangles;

	private Vector3 previousTip;

	private float previousTime = -1f;

	private GameObject notebookModel;

	private GameObject restingPen;

	private GameObject writingPen;

	private bool pencil;

	private bool restsOnLap;

	private int notebookVariant = -1;

	private int instrumentVariant = -1;

	internal bool IsWriting { get; private set; }

	internal Vector3 WritingPosition => writingPen ? writingPen.transform.position : notebook.transform.position;

	internal Transform NotebookLookTarget => ((bool)writingPen && writingPen.activeInHierarchy) ? notebook.transform : null;

	internal Transform LapLookTarget => restsOnLap ? NotebookLookTarget : null;

	public AudienceNoteTakingProps(Transform actor)
	{
		lapNotebookClearance = actor.GetComponent<AudienceSeatedPose>()?.lapNotebookClearance ?? 0f;
		Transform[] componentsInChildren = actor.GetComponentsInChildren<Transform>(includeInactive: true);
		writingArm = new Arm(componentsInChildren, "r");
		supportArm = new Arm(componentsInChildren, "l");
		hand = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "hand_r");
		middleKnuckle = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "middle_01_r");
		index = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "index_03_r");
		thumb = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "thumb_03_r");
		supportHand = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "hand_l");
		spine = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "spine_01");
		neck = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "neck_01");
		leftThigh = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "thigh_l");
		rightThigh = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "thigh_r");
		leftKnee = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "calf_l");
		rightKnee = componentsInChildren.FirstOrDefault((Transform bone) => bone.name == "calf_r");
		for (int num = actor.childCount - 1; num >= 0; num--)
		{
			Transform child = actor.GetChild(num);
			if (!(child.name != "Audience notebook"))
			{
				child.gameObject.SetActive(value: false);
				DestroyProp(child.gameObject);
			}
		}
		notebook = new GameObject("Audience notebook");
		notebook.hideFlags = HideFlags.DontSave;
		notebook.transform.SetParent(actor, worldPositionStays: false);
		notebook.SetActive(value: false);
	}

	internal bool UsesLap(AudienceSeat currentSeat)
	{
		int result;
		if (currentSeat.side == "right")
		{
			switch (currentSeat.row)
			{
			case "front":
			case "extra_1":
			case "middle":
				break;
			default:
				goto IL_0074;
			}
			if ((bool)leftThigh && (bool)rightThigh && (bool)leftKnee)
			{
				result = (((bool)rightKnee) ? 1 : 0);
				goto IL_0075;
			}
		}
		goto IL_0074;
		IL_0075:
		return (byte)result != 0;
		IL_0074:
		result = 0;
		goto IL_0075;
	}

	private void PlaceNotebookOnLap()
	{
		Vector3 vector = (leftThigh.position + rightThigh.position) * 0.5f;
		Vector3 vector2 = (leftKnee.position + rightKnee.position) * 0.5f;
		Vector3 vector3 = vector2 - vector;
		Vector3 vector4 = Vector3.ProjectOnPlane(vector3, Vector3.up);
		if (vector4.sqrMagnitude < 0.0001f)
		{
			vector4 = seat.transform.forward;
		}
		float num = Mathf.Clamp(Vector3.Dot(vector3, Vector3.up) / vector4.magnitude, -0.16f, 0.16f);
		Quaternion quaternion = Quaternion.LookRotation(vector4.normalized + Vector3.up * num, Vector3.up);
		float num2 = Mathf.Clamp(vector3.magnitude * 0.28f, 0.085f, 0.115f) + lapNotebookClearance;
		Vector3 vector5 = Vector3.Lerp(vector, vector2, 0.76f) + Vector3.up * num2;
		notebook.transform.SetPositionAndRotation(vector5 - quaternion * new Vector3(0f, paperBounds.min.y, 0f), quaternion);
	}

	private void PlaceNotebookOnDesk()
	{
		Transform laptopAnchor = seat.laptopAnchor;
		Quaternion rotation = laptopAnchor.rotation;
		Vector3 vector = laptopAnchor.position + laptopAnchor.right * (0.044f + placementOffset.x) + laptopAnchor.forward * (0.035f + placementOffset.z);
		Vector3 vector2 = new Vector3(paperBounds.center.x, paperBounds.min.y, paperBounds.center.z);
		if ((bool)seat.Tabletop)
		{
			Transform transform = seat.Tabletop.transform;
			Bounds localBounds = seat.Tabletop.localBounds;
			Vector3 position = transform.InverseTransformPoint(vector + rotation * vector2);
			Vector3 vector3 = transform.InverseTransformVector(rotation * Vector3.right * paperBounds.extents.x);
			Vector3 vector4 = transform.InverseTransformVector(rotation * Vector3.forward * paperBounds.extents.z);
			float a = Mathf.Abs(vector3.x) + Mathf.Abs(vector4.x);
			float a2 = Mathf.Abs(vector3.z) + Mathf.Abs(vector4.z);
			a = Mathf.Min(a, localBounds.extents.x);
			a2 = Mathf.Min(a2, localBounds.extents.z);
			position.x = Mathf.Clamp(position.x, localBounds.min.x + a, localBounds.max.x - a);
			position.z = Mathf.Clamp(position.z, localBounds.min.z + a2, localBounds.max.z - a2);
			position.y = localBounds.max.y;
			vector = transform.TransformPoint(position) - rotation * vector2;
		}
		else
		{
			vector -= rotation * new Vector3(0f, paperBounds.min.y, 0f);
		}
		notebook.transform.SetPositionAndRotation(vector, rotation);
	}

	private void SetNotebookModel(int variant)
	{
		if ((bool)notebookModel)
		{
			DestroyProp(notebookModel);
		}
		notebookVariant = variant;
		int num = variant % 5;
		float num2 = ((variant < 5) ? 1f : 0.85f);
		GameObject gameObject = Resources.Load<GameObject>($"AudienceProps/Note_{num + 1:000}");
		placementOffset = ((num < 2) ? (new Vector3(0.14f, 0f, -0.06f) * num2) : Vector3.zero);
		paperBounds = new Bounds(new Vector3(0f, 0.008f, 0f), new Vector3(0.22f, 0.012f, 0.28f) * num2);
		paperVertices = null;
		paperTriangles = null;
		if ((bool)gameObject)
		{
			notebookModel = Object.Instantiate(gameObject, notebook.transform, worldPositionStays: false);
			notebookModel.name = gameObject.name;
			notebookModel.transform.localScale *= num2;
			bool flag = true;
			MeshFilter[] componentsInChildren = notebookModel.GetComponentsInChildren<MeshFilter>(includeInactive: true);
			foreach (MeshFilter meshFilter in componentsInChildren)
			{
				if (!meshFilter.sharedMesh)
				{
					continue;
				}
				Bounds bounds = meshFilter.sharedMesh.bounds;
				for (int j = 0; j < 8; j++)
				{
					Vector3 position = bounds.center + Vector3.Scale(bounds.extents, new Vector3(((j & 1) != 0) ? 1 : (-1), ((j & 2) != 0) ? 1 : (-1), ((j & 4) != 0) ? 1 : (-1)));
					Vector3 vector = notebook.transform.InverseTransformPoint(meshFilter.transform.TransformPoint(position));
					if (flag)
					{
						paperBounds = new Bounds(vector, Vector3.zero);
						flag = false;
					}
					else
					{
						paperBounds.Encapsulate(vector);
					}
				}
				if (paperVertices == null && meshFilter.sharedMesh.isReadable)
				{
					paperVertices = meshFilter.sharedMesh.vertices;
					paperTriangles = meshFilter.sharedMesh.triangles;
					Matrix4x4 matrix4x = notebook.transform.worldToLocalMatrix * meshFilter.transform.localToWorldMatrix;
					for (int k = 0; k < paperVertices.Length; k++)
					{
						paperVertices[k] = matrix4x.MultiplyPoint3x4(paperVertices[k]);
					}
				}
			}
		}
		previousTime = -1f;
	}

	public void Update(AudienceSeat currentSeat, float weight, float elapsed, float penLift = 0f)
	{
		RestoreArm();
		IsWriting = false;
		seat = currentSeat;
		if (!seat || !seat.laptopAnchor || !seat.HasNotebook)
		{
			Hide();
			return;
		}
		notebook.SetActive(value: true);
		bool flag = UsesLap(seat);
		bool flag2 = notebookVariant != seat.NotebookVariant;
		bool flag3 = pencil != seat.UsesPencil || instrumentVariant != seat.InstrumentVariant;
		if (flag2)
		{
			SetNotebookModel(seat.NotebookVariant);
		}
		if (flag3)
		{
			if ((bool)restingPen)
			{
				DestroyProp(restingPen);
			}
			if ((bool)writingPen)
			{
				DestroyProp(writingPen);
			}
			pencil = seat.UsesPencil;
			instrumentVariant = seat.InstrumentVariant;
			restingPen = MakeInstrument("Desk pen");
			writingPen = MakeInstrument("Hand pen");
		}
		if ((flag2 | flag3) || restsOnLap != flag)
		{
			Vector3 point = (flag ? new Vector3(paperBounds.center.x + paperBounds.extents.x * 0.42f, 0f, paperBounds.center.z - 0.07f) : new Vector3(0.15f, 0.006f, -0.065f));
			if (flag)
			{
				point.y = PlaceOnPaper(ref point) + 0.006f;
			}
			restingPen.transform.localPosition = point;
			restingPen.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
		}
		restsOnLap = flag;
		Transform laptopAnchor = seat.laptopAnchor;
		if (flag)
		{
			PlaceNotebookOnLap();
		}
		else
		{
			PlaceNotebookOnDesk();
		}
		Transform transform = notebook.transform;
		bool flag4 = weight > 0.08f && (bool)hand && (bool)index && (bool)thumb;
		writingPen.SetActive(flag4);
		restingPen.SetActive(!flag4);
		if (!flag4)
		{
			previousTime = -1f;
			return;
		}
		Quaternion rotation = hand.rotation;
		Vector3 vector = Quaternion.Inverse(rotation) * (GripPosition() - hand.position);
		Quaternion value = (supportHand ? supportHand.rotation : Quaternion.identity);
		float num = Mathf.Clamp01(weight);
		Vector3 vector2 = Vector3.ProjectOnPlane(notebook.transform.position - seat.transform.position, Vector3.up);
		writingArm.HangElbow(Vector3.zero, 0f);
		supportArm.HangElbow(Vector3.zero, 0f);
		if (flag && (bool)spine)
		{
			Vector3 normalized = Vector3.ProjectOnPlane(seat.transform.forward, Vector3.up).normalized;
			Vector3 vector3 = Vector3.Cross(Vector3.up, normalized);
			spinePose = spine.localRotation;
			if ((bool)neck)
			{
				neckPose = neck.localRotation;
			}
			spine.rotation = Quaternion.AngleAxis(-8f * num, vector3) * spine.rotation;
			leaned = true;
			Vector3 vector4 = Vector3.down * 0.8f - normalized * 0.25f;
			writingArm.HangElbow(vector4 + vector3 * 0.55f, 0.65f * num);
			supportArm.HangElbow(vector4 - vector3 * 0.55f, 0.65f * num);
		}
		if (!flag && (bool)spine && vector2.sqrMagnitude > 0.0001f)
		{
			float num2 = Mathf.Clamp((vector2.magnitude - 0.5f) / 0.4f * 57.29578f, 0f, 28f) * num;
			if (num2 > 0.05f)
			{
				Vector3 axis = Vector3.Cross(Vector3.up, vector2.normalized);
				spinePose = spine.localRotation;
				if ((bool)neck)
				{
					neckPose = neck.localRotation;
				}
				spine.rotation = Quaternion.AngleAxis(num2, axis) * spine.rotation;
				if ((bool)neck)
				{
					neck.rotation = Quaternion.AngleAxis((0f - num2) * 0.35f, axis) * neck.rotation;
				}
				leaned = true;
			}
		}
		Vector3 normalized2 = (transform.up * 0.55f + transform.right * 0.38f - transform.forward * 0.65f).normalized;
		float num3 = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.52f, weight));
		Quaternion quaternion = Quaternion.Slerp(hand.rotation, rotation, num3);
		Vector3 vector5 = quaternion * vector - normalized2 * 0.033f;
		Vector3 vector6 = hand.position + vector5;
		Vector3 vector7 = seat.transform.position + seat.transform.forward * 0.52f + seat.transform.right * 0.145f;
		Vector3 point2 = (flag ? (paperBounds.center + LapWritingSpot + transform.InverseTransformVector(vector6 - vector7)) : transform.InverseTransformPoint(vector6));
		Vector3 vector8 = paperBounds.extents * 0.28f;
		point2.x = Mathf.Clamp(point2.x, paperBounds.min.x + vector8.x, paperBounds.max.x - vector8.x);
		point2.z = Mathf.Clamp(point2.z, paperBounds.min.z + vector8.z, paperBounds.max.z - vector8.z);
		point2.y = PlaceOnPaper(ref point2) + 0.0005f + penLift;
		Vector3 vector9 = notebook.transform.TransformPoint(point2);
		if (flag && (bool)middleKnuckle)
		{
			Vector3 vector10 = Quaternion.Inverse(hand.rotation) * (middleKnuckle.position - hand.position);
			Quaternion quaternion2 = quaternion;
			for (int i = 0; i < 4; i++)
			{
				Vector3 vector11 = writingArm.ForearmDirectionAt(vector9 - vector5);
				if (vector11 == Vector3.zero)
				{
					break;
				}
				Vector3 fromDirection = quaternion2 * vector10;
				Vector3 toDirection = Vector3.RotateTowards(vector11, fromDirection.normalized, 0.38397244f, 0f);
				Quaternion b = Quaternion.FromToRotation(fromDirection, toDirection);
				quaternion = Quaternion.Slerp(Quaternion.identity, b, num3) * quaternion2;
				vector5 = quaternion * vector - normalized2 * 0.033f;
			}
			vector6 = hand.position + vector5;
		}
		for (int j = 0; j < 3; j++)
		{
			Vector3 vector12 = writingArm.ReachOnPlane(vector9 - vector5, transform.up) + vector5;
			if ((vector12 - vector9).sqrMagnitude < 1E-08f)
			{
				break;
			}
			Vector3 point3 = notebook.transform.InverseTransformPoint(vector12);
			if (Mathf.Abs(point3.x - paperBounds.center.x) > paperBounds.extents.x || Mathf.Abs(point3.z - paperBounds.center.z) > paperBounds.extents.z)
			{
				break;
			}
			point3.y = PlaceOnPaper(ref point3) + 0.0005f + penLift;
			vector9 = notebook.transform.TransformPoint(point3);
		}
		writingArm.Move((vector9 - vector6) * num3, 1f, quaternion);
		if (flag && (bool)supportHand)
		{
			Vector3 point4 = new Vector3(paperBounds.min.x + 0.025f, 0f, paperBounds.center.z - 0.04f);
			point4.y = PlaceOnPaper(ref point4) + 0.028f;
			supportArm.Move(transform.TransformPoint(point4) - supportHand.position, num3, value);
		}
		else if ((bool)supportHand)
		{
			supportArm.Move(laptopAnchor.up * (Vector3.Dot(laptopAnchor.position - supportHand.position, laptopAnchor.up) + 0.03f), num, value);
		}
		writingPen.transform.SetPositionAndRotation(GripPosition() - normalized2 * 0.033f, Quaternion.FromToRotation(Vector3.up, normalized2));
		Vector3 vector13 = notebook.transform.InverseTransformPoint(writingPen.transform.position);
		float num4 = elapsed - previousTime;
		Vector3 vector14 = vector13 - previousTip;
		vector14.y = 0f;
		IsWriting = weight > 0.55f && penLift < 0.0015f && previousTime >= 0f && num4 > 0.0001f && num4 < 0.15f && Mathf.Abs(vector13.y - PaperHeight(vector13)) < 0.003f && vector14.sqrMagnitude > 4E-06f * num4 * num4;
		previousTip = vector13;
		previousTime = elapsed;
	}

	private float PlaceOnPaper(ref Vector3 point)
	{
		float num = PaperHeight(point);
		if (!float.IsNegativeInfinity(num))
		{
			return num;
		}
		Vector3 vector = point;
		vector.x += ((point.x < paperBounds.center.x) ? (-0.005f) : 0.005f);
		num = PaperHeight(vector);
		if (float.IsNegativeInfinity(num))
		{
			return paperBounds.max.y;
		}
		point = vector;
		return num;
	}

	private float PaperHeight(Vector3 point)
	{
		if (paperTriangles == null)
		{
			return paperBounds.max.y;
		}
		float num = float.NegativeInfinity;
		for (int i = 0; i < paperTriangles.Length; i += 3)
		{
			Vector3 vector = paperVertices[paperTriangles[i]];
			Vector3 vector2 = paperVertices[paperTriangles[i + 1]] - vector;
			Vector3 vector3 = paperVertices[paperTriangles[i + 2]] - vector;
			Vector3 vector4 = point - vector;
			float num2 = vector2.x * vector3.z - vector2.z * vector3.x;
			if (!(Mathf.Abs(num2) < 1E-09f))
			{
				float num3 = (vector4.x * vector3.z - vector4.z * vector3.x) / num2;
				float num4 = (vector2.x * vector4.z - vector2.z * vector4.x) / num2;
				if (!(num3 < -0.0001f) && !(num4 < -0.0001f) && !(num3 + num4 > 1.0001f))
				{
					num = Mathf.Max(num, vector.y + vector2.y * num3 + vector3.y * num4);
				}
			}
		}
		return num;
	}

	public void RestoreArm()
	{
		writingArm.Restore();
		supportArm?.Restore();
		if (leaned)
		{
			if ((bool)spine)
			{
				spine.localRotation = spinePose;
			}
			if ((bool)neck)
			{
				neck.localRotation = neckPose;
			}
			leaned = false;
		}
	}

	private static Vector3 Tip(Transform bone)
	{
		return bone.TransformPoint(bone.localPosition * 0.8f);
	}

	private Vector3 GripPosition()
	{
		return (Tip(thumb) + Tip(index)) * 0.5f;
	}

	public void Hide()
	{
		RestoreArm();
		notebook.SetActive(value: false);
		IsWriting = false;
		previousTime = -1f;
	}

	public void Dispose()
	{
		RestoreArm();
		if ((bool)notebook)
		{
			notebook.SetActive(value: false);
			DestroyProp(notebook);
		}
	}

	private static void DestroyProp(GameObject prop)
	{
		prop.SetActive(value: false);
		if (Application.isPlaying)
		{
			Object.Destroy(prop);
		}
		else
		{
			Object.DestroyImmediate(prop);
		}
	}

	private GameObject MakeInstrument(string name)
	{
		GameObject gameObject = Resources.Load<GameObject>(pencil ? "AudienceProps/WritingPencils" : "AudienceProps/WritingPens");
		GameObject gameObject2 = (((bool)gameObject && instrumentVariant >= 0 && instrumentVariant < gameObject.transform.childCount) ? gameObject.transform.GetChild(instrumentVariant).gameObject : Resources.Load<GameObject>(pencil ? "AudienceProps/Pencil" : "AudienceProps/Pen"));
		GameObject gameObject3 = (gameObject2 ? Object.Instantiate(gameObject2, notebook.transform, worldPositionStays: false) : MakePen(notebook.transform, name));
		gameObject3.name = name;
		LimitInstrumentWidth(gameObject3.transform, pencil ? 0.009f : 0.011f);
		return gameObject3;
	}

	private static void LimitInstrumentWidth(Transform instrument, float maximum)
	{
		Bounds bounds = new Bounds(Vector3.zero, Vector3.zero);
		MeshFilter[] componentsInChildren = instrument.GetComponentsInChildren<MeshFilter>(includeInactive: true);
		foreach (MeshFilter meshFilter in componentsInChildren)
		{
			if ((bool)meshFilter.sharedMesh)
			{
				Bounds bounds2 = meshFilter.sharedMesh.bounds;
				Matrix4x4 matrix4x = instrument.worldToLocalMatrix * meshFilter.transform.localToWorldMatrix;
				for (int j = 0; j < 8; j++)
				{
					Vector3 b = new Vector3(((j & 1) != 0) ? 1 : (-1), ((j & 2) != 0) ? 1 : (-1), ((j & 4) != 0) ? 1 : (-1));
					bounds.Encapsulate(matrix4x.MultiplyPoint3x4(bounds2.center + Vector3.Scale(bounds2.extents, b)));
				}
			}
		}
		float num = Mathf.Max(bounds.size.x, bounds.size.z);
		if (!(num <= maximum))
		{
			float num2 = maximum / num;
			instrument.localScale = Vector3.Scale(instrument.localScale, new Vector3(num2, 1f, num2));
		}
	}

	private static GameObject MakePen(Transform parent, string name)
	{
		GameObject gameObject = new GameObject(name);
		gameObject.transform.SetParent(parent, worldPositionStays: false);
		AddShape(gameObject.transform, PrimitiveType.Cylinder, "Ballpoint tip", new Vector3(0f, 0.008f, 0f), new Vector3(0.0045f, 0.008f, 0.0045f), new Color(0.62f, 0.65f, 0.65f));
		AddShape(gameObject.transform, PrimitiveType.Cylinder, "Blue barrel", new Vector3(0f, 0.073f, 0f), new Vector3(0.008f, 0.057f, 0.008f), new Color(0.07f, 0.22f, 0.33f));
		AddShape(gameObject.transform, PrimitiveType.Cylinder, "Pen cap", new Vector3(0f, 0.132f, 0f), new Vector3(0.009f, 0.007f, 0.009f), new Color(0.09f, 0.11f, 0.13f));
		return gameObject;
	}

	private static void AddShape(Transform parent, PrimitiveType shape, string name, Vector3 position, Vector3 scale, Color color)
	{
		GameObject gameObject = GameObject.CreatePrimitive(shape);
		gameObject.name = name;
		gameObject.transform.SetParent(parent, worldPositionStays: false);
		gameObject.transform.localPosition = position;
		gameObject.transform.localScale = scale;
		Collider component = gameObject.GetComponent<Collider>();
		component.enabled = false;
		Renderer component2 = gameObject.GetComponent<Renderer>();
		MaterialPropertyBlock materialPropertyBlock = new MaterialPropertyBlock();
		materialPropertyBlock.SetColor("_BaseColor", color);
		materialPropertyBlock.SetColor("_Color", color);
		component2.SetPropertyBlock(materialPropertyBlock);
	}
}
