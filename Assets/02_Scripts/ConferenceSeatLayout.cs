using System.Linq;
using System;
using Rehear.Evc.Presentation;
using UnityEngine;

[DefaultExecutionOrder(-300)]
public sealed class ConferenceSeatLayout : MonoBehaviour
{
	public const int MinimumSeats = 4;

	public const int MaximumSeats = 10;

	[SerializeField]
	[Range(MinimumSeats, MaximumSeats)]
	private int seatCount = 6;

	[SerializeField]
	[Min(0.6f)]
	private float chairSpacing = 0.85f;

	[SerializeField]
	[Min(0.25f)]
	private float tableEndMargin = 0.5f;

	[SerializeField]
	[Min(0f)]
	private float rearwardOffset = 1f;

	[SerializeField]
	[Min(0f)]
	private float rightFrontSpread = 0.09f;

	[SerializeField]
	private Transform table;

	[SerializeField]
	private Transform[] chairs = Array.Empty<Transform>();

	[SerializeField]
	private AudienceSeat[] seatPool = Array.Empty<AudienceSeat>();

	[SerializeField]
	private Transform[] existingActors = Array.Empty<Transform>();

	[SerializeField]
	private AudienceSeating audienceSeating;

	[SerializeField]
	private GameObject[] audiencePrefabPool = Array.Empty<GameObject>();

	[SerializeField]
	[HideInInspector]
	private Vector3[] originalChairs;

	[SerializeField]
	[HideInInspector]
	private Vector3[] originalSeats;

	[SerializeField]
	[HideInInspector]
	private Vector3[] actorOffsets;

	[SerializeField]
	[HideInInspector]
	private Vector3[] laptopOffsets;

	[SerializeField]
	[HideInInspector]
	private Quaternion[] chairRotations;

	[SerializeField]
	[HideInInspector]
	private Quaternion[] seatRotations;

	[SerializeField]
	[HideInInspector]
	private Quaternion[] actorRotations;

	[SerializeField]
	[HideInInspector]
	private Vector3 originalTableScale;

	[SerializeField]
	[HideInInspector]
	private Vector3 tableCenter;

	[SerializeField]
	[HideInInspector]
	private Vector3 fixedTableCenter;

	[SerializeField]
	[HideInInspector]
	private float originalLength;

	[SerializeField]
	[HideInInspector]
	private int lengthAxis;

	private static readonly int[] FourSeats = { 0, 1, 4, 5 };
	private static readonly int[] FiveSeats = { 0, 1, 2, 4, 5 };

	public int SeatCount => seatCount;

	public int ChairCapacity => ((seatCount + 1) / 2) * 2;

	public Transform Table => table;

	public Transform[] Chairs => chairs;

	public AudienceSeat[] SeatPool => seatPool;

	public GameObject[] AudiencePrefabPool => audiencePrefabPool;

	public float TableLength => originalLength * Mathf.Abs(table.localScale[lengthAxis] / originalTableScale[lengthAxis]);

	public AudienceSeat[] ActiveSeats => SeatIndices(seatCount).Select(index => seatPool[index]).ToArray();

	public event Action<int> LayoutChanged;

	private void Awake()
	{
		if (chairs.Length == 10)
		{
			int count = RuntimeSessionData.IsLoaded && !AudienceExperiment.IsStudyRound(gameObject.scene.name)
				? RuntimeSessionData.AudienceScale : seatCount;
			SetSeatCount(count);
			if ((bool)audienceSeating)
			{
				audienceSeating.ConfigureLayout(ActiveSeats, audiencePrefabPool);
			}
		}
	}

	public void ConfigureAudience(AudienceSeating seating, GameObject[] prefabs)
	{
		if (prefabs.Length != 10 || prefabs.Any((GameObject p) => !p))
		{
			throw new ArgumentException("Ten audience prefabs are required.");
		}
		audienceSeating = seating;
		audiencePrefabPool = prefabs;
	}

	public void Configure(Transform tableTransform, Transform[] chairPool, AudienceSeat[] anchors, Transform[] actors)
	{
		if (!tableTransform || chairPool.Length != 10 || anchors.Length != 10 || chairPool.Any((Transform c) => !c) || anchors.Any((AudienceSeat s) => !s))
		{
			throw new ArgumentException("A table and ten valid chairs and anchors are required.");
		}
		table = tableTransform;
		chairs = chairPool;
		seatPool = anchors;
		existingActors = actors;
		originalTableScale = table.localScale;
		Bounds bounds = table.GetComponent<Renderer>().bounds;
		fixedTableCenter = bounds.center;
		tableCenter = table.InverseTransformPoint(bounds.center);
		Bounds bounds2 = table.GetComponent<MeshFilter>().sharedMesh.bounds;
		lengthAxis = ((!(Mathf.Abs(bounds2.size.x * table.lossyScale.x) >= Mathf.Abs(bounds2.size.z * table.lossyScale.z))) ? 2 : 0);
		originalLength = bounds2.size[lengthAxis] * Mathf.Abs(table.lossyScale[lengthAxis]);
		originalChairs = chairs.Select((Transform c) => c.position).ToArray();
		chairRotations = chairs.Select((Transform c) => c.rotation).ToArray();
		originalSeats = seatPool.Select((AudienceSeat s) => s.transform.position).ToArray();
		seatRotations = seatPool.Select((AudienceSeat s) => s.transform.rotation).ToArray();
		CaptureLaptopOffsets();
		actorOffsets = new Vector3[6];
		actorRotations = new Quaternion[6];
		for (int num = 0; num < 6; num++)
		{
			if (num < actors.Length && (bool)actors[num])
			{
				actorOffsets[num] = Quaternion.Inverse(seatRotations[num]) * (actors[num].position - originalSeats[num]);
				actorRotations[num] = Quaternion.Inverse(seatRotations[num]) * actors[num].rotation;
			}
		}
	}

	public void SetSeatCount(int count)
	{
		if (count < MinimumSeats || count > MaximumSeats)
		{
			throw new ArgumentOutOfRangeException(nameof(count), "Choose 4–10 seats.");
		}
		if (!table || chairs.Length != 10 || seatPool.Length != 10 || chairs.Any((Transform c) => !c) || seatPool.Any((AudienceSeat s) => !s))
		{
			throw new InvalidOperationException("Create the conference seat pool in the editor first.");
		}
		seatCount = count;
		AudienceSeatAssignment[] array = ((!Application.isPlaying && (bool)audienceSeating) ? (from a in audienceSeating.GetComponentsInChildren<AudienceSeatAssignment>(includeInactive: true)
			where (bool)a.Seat && seatPool.Contains(a.Seat)
			select a).ToArray() : Array.Empty<AudienceSeatAssignment>());
		Vector3[] array2 = array.Select((AudienceSeatAssignment a) => a.Seat.transform.position).ToArray();
		if (laptopOffsets == null || laptopOffsets.Length != 10)
		{
			CaptureLaptopOffsets();
		}
		int num = (count + 1) / 2;
		float requiredLength = (num - 1) * chairSpacing + 2f * tableEndMargin;
		float num2 = count == MinimumSeats ? requiredLength :
			count <= 6 ? originalLength : Mathf.Max(originalLength, requiredLength);
		Vector3 localScale = originalTableScale;
		localScale[lengthAxis] *= num2 / originalLength;
		table.localScale = localScale;
		Vector3 vector = Vector3.left * rearwardOffset;
		Vector3 vector2 = fixedTableCenter + vector;
		Vector3 vector3 = table.TransformPoint(tableCenter);
		table.position += vector2 - vector3;
		Vector3 vector4 = table.TransformPoint(tableCenter);
		Vector3 vector5 = ((lengthAxis == 0) ? table.right : table.forward);
		vector5.y = 0f;
		vector5.Normalize();
		Vector3 vector6 = Vector3.Cross(Vector3.up, vector5);
		int[] array3 = SideOrder(ChairCapacity, left: true);
		int[] array4 = SideOrder(ChairCapacity, left: false);
		int[] activeIndices = SeatIndices(count);
		int[] chairIndices = SeatIndices(ChairCapacity);
		int[] source = array4.Where(activeIndices.Contains).Take(3).ToArray();
		Renderer component = table.GetComponent<Renderer>();
		var tableExtents = table.GetComponent<MeshFilter>().sharedMesh.bounds.extents;
		float tableHalfWidth = Mathf.Abs(Vector3.Dot(table.TransformVector(Vector3.right * tableExtents.x), vector6))
			+ Mathf.Abs(Vector3.Dot(table.TransformVector(Vector3.up * tableExtents.y), vector6))
			+ Mathf.Abs(Vector3.Dot(table.TransformVector(Vector3.forward * tableExtents.z), vector6));
		for (int num3 = 0; num3 < 10; num3++)
		{
			seatPool[num3].LaptopBlockedByLayout = source.Contains(num3);
			seatPool[num3].conversationPartner = null;
			seatPool[num3].Tabletop = component;
			bool flag = activeIndices.Contains(num3);
			bool hasChair = chairIndices.Contains(num3);
			chairs[num3].gameObject.SetActive(hasChair);
			seatPool[num3].gameObject.SetActive(flag);
			if (!flag)
			{
				seatPool[num3].Assign(null, laptop: false);
			}
			if (!hasChair)
			{
				continue;
			}
			if (ChairCapacity == 6)
			{
				chairs[num3].SetPositionAndRotation(originalChairs[num3] + vector, chairRotations[num3]);
				seatPool[num3].transform.SetPositionAndRotation(originalSeats[num3] + vector, seatRotations[num3]);
			}
			else
			{
				bool flag2 = num3 == 2 || num3 == 3;
				bool flag3 = Array.IndexOf(array3, num3) >= 0;
				int[] array5 = (flag3 ? array3 : array4).Where((int index) => index != 2 && index != 3).ToArray();
				int num4 = Array.IndexOf(array5, num3);
				int num5 = ((num3 < 6) ? num3 : ((!flag3) ? 5 : 0));
				if (flag2)
				{
					num5 = num3;
				}
				float num6 = Vector3.Dot(originalChairs[num5] - vector2, vector6);
				float num7 = ((float)num4 - (float)(array5.Length - 1) * 0.5f) * chairSpacing;
				float num8 = ((Vector3.Dot(originalChairs[2] - originalChairs[0], vector5) >= 0f) ? 1 : (-1));
				if (flag2)
				{
					num7 = num2 * 0.5f + 0.45f;
				}
				Vector3 vector7 = vector4 + vector6 * num6 + vector5 * (num7 * num8);
				vector7.y = originalChairs[num5].y;
				Quaternion quaternion = seatRotations[num5];
				Quaternion quaternion2 = quaternion * Quaternion.Inverse(seatRotations[num5]) * chairRotations[num5];
				chairs[num3].SetPositionAndRotation(vector7, quaternion2);
				Vector3 vector8 = Quaternion.Inverse(chairRotations[num5]) * (originalSeats[num5] - originalChairs[num5]);
				seatPool[num3].transform.SetPositionAndRotation(vector7 + quaternion2 * vector8, quaternion);
				if (!flag2 && array5.Length > 1)
				{
					float num9 = (flag3 ? 0f : rightFrontSpread);
					float num10 = num9 * (1f - (float)num4 / (float)(array5.Length - 1));
					Vector3 vector9 = Vector3.forward * num10;
					Transform transform = seatPool[num3].transform;
					chairs[num3].position += vector9;
					transform.position += vector9;
					if ((bool)seatPool[num3].laptopAnchor)
					{
						seatPool[num3].laptopAnchor.position = transform.TransformPoint(laptopOffsets[num3]) - vector9;
					}
				}
			}
			if (ChairCapacity == 6 && (bool)seatPool[num3].laptopAnchor)
			{
				seatPool[num3].laptopAnchor.position = seatPool[num3].transform.TransformPoint(laptopOffsets[num3]);
			}
			if (num3 != 2 && num3 != 3)
			{
				float side = Array.IndexOf(array3, num3) >= 0
					? Mathf.Sign(Vector3.Dot(originalChairs[0] - fixedTableCenter, vector6))
					: Mathf.Sign(Vector3.Dot(originalChairs[5] - fixedTableCenter, vector6));
				Vector3 outward = vector6 * side;
				float seatDistance = Vector3.Dot(seatPool[num3].transform.position - vector4, outward);
				const float pelvisClearance = 0.18f;
				if (seatDistance < tableHalfWidth + pelvisClearance)
				{
					var correction = outward * (tableHalfWidth + pelvisClearance - seatDistance);
					chairs[num3].position += correction;
					var anchor = seatPool[num3].laptopAnchor;
					var laptopPosition = anchor ? anchor.position : Vector3.zero;
					seatPool[num3].transform.position += correction;
					if (anchor) anchor.position = laptopPosition;
				}
			}
		}
		for (int num11 = 0; num11 < array.Length; num11++)
		{
			array[num11].transform.position += array[num11].Seat.transform.position - array2[num11];
		}
		Physics.SyncTransforms();
		foreach (int index in activeIndices)
		{
			seatPool[index].SetBackrest(chairs[index]);
		}
		if (activeIndices.Contains(2) && activeIndices.Contains(3))
		{
			seatPool[2].conversationPartner = seatPool[3];
			seatPool[3].conversationPartner = seatPool[2];
		}
		LayoutChanged?.Invoke(count);
	}

	private void CaptureLaptopOffsets()
	{
		laptopOffsets = seatPool.Select((AudienceSeat seat) => seat.laptopAnchor ? seat.transform.InverseTransformPoint(seat.laptopAnchor.position) : Vector3.zero).ToArray();
	}

	private static int[] SeatIndices(int count) => count switch
	{
		4 => FourSeats,
		5 => FiveSeats,
		_ => Enumerable.Range(0, count).ToArray()
	};

	public static int[] SideOrder(int count, bool left)
	{
		if (count < MinimumSeats || count > MaximumSeats)
		{
			throw new ArgumentOutOfRangeException("count");
		}
		return ((!left) ? new int[5] { 5, 7, 4, 9, 3 } : new int[5] { 0, 6, 1, 8, 2 }).Where(SeatIndices(count).Contains).ToArray();
	}
}
