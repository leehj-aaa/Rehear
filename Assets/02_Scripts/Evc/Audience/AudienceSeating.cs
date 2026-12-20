using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System.Linq;
using System;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine;

[DefaultExecutionOrder(-200)]
public sealed class AudienceSeating : MonoBehaviour
{
	public AudienceAgent[] members;

	public GameObject[] audiencePrefabs;

	public AudienceActionRegistry[] actionRegistries;

	public float[] seatedHeightOffsets;

	public AudienceSeat[] seats;

	public GameObject[] laptops;

	public GameObject[] laptopPrefabs = Array.Empty<GameObject>();

	[Range(0f, 10f)]
	public int initialLaptopCount = 2;

	public bool scaleLaptopCountWithAudience = true;

	private System.Random laptopRandom;

	private int deskPropsSeed;

	private readonly List<GameObject> laptopPool = new List<GameObject>();

	private readonly Dictionary<AudienceAgent, float> heightOffsets = new Dictionary<AudienceAgent, float>();

	private static readonly string[] StudySeatOrder = new string[10] { "front_left", "front_right", "middle_left", "middle_right", "rear_left", "rear_right", "extra_1_left", "extra_1_right", "extra_2_left", "extra_2_right" };

	private static readonly HashSet<string> StudyLaptopSeats = new HashSet<string>(StringComparer.Ordinal) { "front_left", "rear_right", "extra_1_left", "extra_2_left" };

	private bool initialized;

	public int InitialLaptopTarget => scaleLaptopCountWithAudience ? Mathf.RoundToInt((float)(seats?.Length ?? 0) * 0.4f) : initialLaptopCount;

	public IReadOnlyList<GameObject> SpawnedLaptops => laptopPool;

#if UNITY_EDITOR
	public void RefreshEditorPreview(AudienceSeat[] activeSeats, GameObject[] prefabPool, int seed)
	{
		if (Application.isPlaying)
		{
			return;
		}
		Undo.RecordObject(this, "Preview seated audience");
		Transform[] array = transform.Cast<Transform>().ToArray();
		foreach (Transform child in array)
		{
			if ((laptopPrefabs ?? Array.Empty<GameObject>()).Any((GameObject p) => (bool)p && child.name == p.name))
			{
				Undo.DestroyObjectImmediate(child.gameObject);
			}
		}
		laptopPool.Clear();
		heightOffsets.Clear();
		initialized = false;
		laptopRandom = null;
		ConfigureLayout(activeSeats, prefabPool);
		Initialize(seed);
		AudienceAgent[] array2 = members;
		foreach (AudienceAgent audienceAgent in array2)
		{
			audienceAgent.gameObject.SendMessage("SampleEditorSeatedPose", SendMessageOptions.DontRequireReceiver);
		}
		EditorUtility.SetDirty(this);
	}

#endif

	private GameObject SpawnPrefab(GameObject prefab)
	{
#if UNITY_EDITOR
		if (!Application.isPlaying)
		{
			GameObject gameObject = (GameObject)PrefabUtility.InstantiatePrefab(prefab, transform);
			Undo.RegisterCreatedObjectUndo(gameObject, "Place audience preview");
			return gameObject;
		}
#endif
		return UnityEngine.Object.Instantiate(prefab, transform);
	}

	public void ConfigureLayout(AudienceSeat[] activeSeats, GameObject[] prefabPool)
	{
		if (initialized)
		{
			throw new InvalidOperationException("Choose the room capacity before initializing the audience.");
		}
		seats = activeSeats;
		audiencePrefabs = prefabPool.Take(activeSeats.Length).ToArray();
	}

	private void Awake()
	{
		string text = gameObject.scene.name;
		Initialize(AudienceExperiment.SeedFor(text) ?? Environment.TickCount, AudienceExperiment.TestAppearanceSeedFor(text), AudienceExperiment.IsStudyRound(text));
	}

	public void Initialize(int seed, int? appearanceSeed = null, bool useStudyLayout = false)
	{
		if (initialized && laptopRandom != null)
		{
			return;
		}
		int num = seats?.Length ?? 0;
		if (num < 4 || num > 10)
		{
			throw new InvalidOperationException("Configure four to ten audience seats.");
		}
		if (audiencePrefabs != null && audiencePrefabs.Length == num)
		{
			AudienceAgent[] componentsInChildren = GetComponentsInChildren<AudienceAgent>(includeInactive: true);
			members = new AudienceAgent[num];
			int i;
			for (i = 0; i < num; i++)
			{
				AudienceAgent audienceAgent = Array.Find(componentsInChildren, (AudienceAgent a) => a.gameObject.name == audiencePrefabs[i].name);
				GameObject gameObject = (audienceAgent ? audienceAgent.gameObject : SpawnPrefab(audiencePrefabs[i]));
				gameObject.name = audiencePrefabs[i].name;
				AudienceAgent audienceAgent2 = gameObject.GetComponent<AudienceAgent>();
				if (!audienceAgent2)
				{
					audienceAgent2 = gameObject.AddComponent<AudienceAgent>();
				}
				audienceAgent2.Configure("audience_" + (i + 1).ToString("00"), (actionRegistries != null && i < actionRegistries.Length) ? actionRegistries[i] : audienceAgent2.ActionRegistry);
				members[i] = audienceAgent2;
			}
			AudienceAgent[] componentsInChildren2 = GetComponentsInChildren<AudienceAgent>(includeInactive: true);
			foreach (AudienceAgent audienceAgent3 in componentsInChildren2)
			{
				audienceAgent3.gameObject.SetActive(members.Contains(audienceAgent3));
			}
		}
		if (members == null || members.Length != num || members.Any((AudienceAgent m) => !m) || seats.Any((AudienceSeat s) => !s) || seats.Select((AudienceSeat s) => s.SeatId).Distinct().Count() != num)
		{
			throw new InvalidOperationException("Unique audience seats and members must be configured.");
		}
		initialized = true;
		laptopRandom = new System.Random(seed ^ 0x4C4150);
		deskPropsSeed = seed;
		if (laptopPrefabs != null && laptopPrefabs.Length != 0)
		{
			if (laptopPrefabs.Any((GameObject p) => !p))
			{
				throw new InvalidOperationException("Missing laptop prefab.");
			}
			GameObject[] array = laptops ?? Array.Empty<GameObject>();
			foreach (GameObject gameObject2 in array)
			{
				if ((bool)gameObject2)
				{
					gameObject2.SetActive(value: false);
				}
			}
			foreach (Transform child in transform)
			{
				if (laptopPrefabs.Any((GameObject p) => child.name == p.name))
				{
					child.gameObject.SetActive(value: false);
				}
			}
			for (int num4 = 0; num4 < Mathf.Clamp(InitialLaptopTarget, 0, num); num4++)
			{
				laptopPool.Add(CreateLaptop());
			}
		}
		else
		{
			laptopPool.AddRange((laptops ?? Array.Empty<GameObject>()).Where((GameObject l) => l));
		}
		float num5 = seats.Min((AudienceSeat s) => s.transform.position.y);
		for (int num6 = 0; num6 < members.Length; num6++)
		{
			heightOffsets[members[num6]] = ((seatedHeightOffsets != null && num6 < seatedHeightOffsets.Length) ? seatedHeightOffsets[num6] : (members[num6].transform.position.y - num5));
		}
		AudienceAgent[] order = members.ToArray();
		System.Random random = new System.Random(seed);
		Shuffle(order, random);
		if (appearanceSeed.HasValue)
		{
			int valueOrDefault = appearanceSeed.GetValueOrDefault();
			if (valueOrDefault != seed)
			{
				Shuffle(order, new System.Random(valueOrDefault));
			}
		}
		string[] array2 = members.Select((AudienceAgent m) => m.AgentId).OrderBy((string id) => id, StringComparer.Ordinal).ToArray();
		if (array2.Any(string.IsNullOrWhiteSpace) || array2.Distinct().Count() != num)
		{
			throw new InvalidOperationException("Unique audience IDs are required.");
		}
		for (int num7 = 0; num7 < order.Length; num7++)
		{
			order[num7].Configure(array2[num7], order[num7].ActionRegistry);
		}
		if (useStudyLayout && num == StudySeatOrder.Length && seats.All((AudienceSeat seat) => Array.IndexOf(StudySeatOrder, seat.SeatId) >= 0))
		{
			AudienceAgent[] order2 = seats.Select((AudienceSeat seat) => order[Array.IndexOf(StudySeatOrder, seat.SeatId)]).ToArray();
			Apply(order2, seats.Select((AudienceSeat seat) => seat.CanHaveLaptop && StudyLaptopSeats.Contains(seat.SeatId)).ToArray());
		}
		else
		{
			int[] array3 = (from num9 in Enumerable.Range(0, num)
				where seats[num9].CanHaveLaptop
				select num9).ToArray();
			Shuffle(array3, random);
			HashSet<int> equipped = new HashSet<int>(array3.Take(laptopPool.Count));
			Apply(order, (from item in Enumerable.Range(0, num)
				select equipped.Contains(item)).ToArray());
		}
		AudienceReactionCoordinator[] array4 = UnityEngine.Object.FindObjectsByType<AudienceReactionCoordinator>(FindObjectsSortMode.None);
		foreach (AudienceReactionCoordinator audienceReactionCoordinator in array4)
		{
			if (audienceReactionCoordinator.gameObject.scene == base.gameObject.scene)
			{
				audienceReactionCoordinator.ConfigureAgents(members);
			}
		}
	}

	private static void Shuffle<T>(T[] items, System.Random random)
	{
		for (int num = items.Length - 1; num > 0; num--)
		{
			int num2 = random.Next(num + 1);
			int num3 = num;
			int num4 = num2;
			T val = items[num2];
			T val2 = items[num];
			items[num3] = val;
			items[num4] = val2;
		}
	}

	public AudiencePlacement[] GetScenePlacements()
	{
		return seats.Select((AudienceSeat seat) => new AudiencePlacement
		{
			agent_id = seat.Occupant.GetComponent<AudienceAgent>().AgentId,
			seat_id = seat.SeatId,
			character_name = seat.Occupant.GetComponent<AudienceAgent>().name,
			conversation_partner_id = seat.conversationPartner && seat.conversationPartner.Occupant
				? seat.conversationPartner.Occupant.GetComponent<AudienceAgent>().AgentId : "",
			row = seat.row,
			seat = seat.side,
			has_laptop = seat.HasLaptop
		}).ToArray();
	}

	public void ApplyServerProfiles(AudienceDto[] audiences, bool retainLoadedSeats = false, bool requirePhysicalIdentity = false)
	{
		if (audiences == null || audiences.All((AudienceDto audienceDto) => audienceDto?.profile == null))
		{
			if (requirePhysicalIdentity) throw new InvalidOperationException("서버 청중 좌석 정보가 없습니다.");
			return;
		}
		if (retainLoadedSeats)
		{
			foreach (AudienceDto audience in audiences)
			{
				AudienceAgent audienceAgent = members.SingleOrDefault((AudienceAgent member) => member.AgentId == audience?.AgentId);
				if (requirePhysicalIdentity && (!audienceAgent || audience?.profile == null))
					throw new InvalidOperationException("서버 청중 ID를 scene에서 찾지 못했습니다.");
				if ((bool)audienceAgent && audience?.profile != null)
				{
					AudienceSeat audienceSeat = audienceAgent.GetComponent<AudienceSeatAssignment>()?.Seat;
					bool seatMatches = audienceSeat && audienceSeat.HasLaptop == audience.profile.has_laptop;
					if (requirePhysicalIdentity)
					{
						var partner = audienceSeat && audienceSeat.conversationPartner && audienceSeat.conversationPartner.Occupant
							? audienceSeat.conversationPartner.Occupant.GetComponent<AudienceAgent>().AgentId : "";
						seatMatches = seatMatches && audienceSeat.SeatId == audience.profile.seat_id &&
							partner == (audience.profile.conversation_partner_id ?? "");
						if (!seatMatches) throw new InvalidOperationException("서버와 실제 청중 좌석 정보가 일치하지 않습니다: " + audience.AgentId);
					}
					else if (!seatMatches || (string.IsNullOrEmpty(audience.profile.seat_id)
						? audienceSeat.row != audience.profile.row || audienceSeat.side != audience.profile.seat
						: audienceSeat.SeatId != audience.profile.seat_id))
					{
						Debug.LogWarning("[EVC] Server seating did not match the loaded seat for " + audience.AgentId);
					}
					ApplyCriticalBias(audienceAgent, audience.profile.critical_bias);
				}
			}
			return;
		}
		AudienceAgent[] order = new AudienceAgent[seats.Length];
		bool[] array = new bool[seats.Length];
		float[] array2 = new float[seats.Length];
		foreach (AudienceDto a in audiences)
		{
			if (a?.profile == null)
			{
				throw new InvalidOperationException("Incomplete audience seating profiles.");
			}
			int num3 = Array.FindIndex(seats, (AudienceSeat s) => s.row == a.profile.row && s.side == a.profile.seat);
			AudienceAgent audienceAgent2 = members.SingleOrDefault((AudienceAgent m) => m.AgentId == a.AgentId);
			if (num3 < 0 || (bool)order[num3] || !audienceAgent2 || order.Contains(audienceAgent2))
			{
				throw new InvalidOperationException("Invalid or duplicate audience seat.");
			}
			order[num3] = audienceAgent2;
			array[num3] = seats[num3].CanHaveLaptop && a.profile.has_laptop;
			array2[num3] = a.profile.critical_bias;
		}
		if (audiences.Length != seats.Length && (seats.Length <= 6 || audiences.Length != 6))
		{
			throw new InvalidOperationException("Missing audience seat assignment.");
		}
		List<AudienceAgent> list = members.Where((AudienceAgent m) => !order.Contains(m)).ToList();
		for (int num4 = 0; num4 < order.Length; num4++)
		{
			if (!order[num4])
			{
				AudienceAgent audienceAgent3 = (seats[num4].Occupant ? seats[num4].Occupant.GetComponent<AudienceAgent>() : null);
				AudienceAgent audienceAgent4 = (((bool)audienceAgent3 && list.Contains(audienceAgent3)) ? audienceAgent3 : list.First());
				order[num4] = audienceAgent4;
				list.Remove(audienceAgent4);
				array[num4] = seats[num4].HasLaptop;
			}
		}
		Apply(order, array);
		for (int num5 = 0; num5 < order.Length; num5++)
		{
			ApplyCriticalBias(order[num5], array2[num5]);
		}
	}

	private static void ApplyCriticalBias(AudienceAgent actor, float bias)
	{
		MonoBehaviour[] componentsInChildren = actor.GetComponentsInChildren<MonoBehaviour>(includeInactive: true);
		foreach (MonoBehaviour monoBehaviour in componentsInChildren)
		{
			if (monoBehaviour is IAudienceEvaluationProfileReceiver audienceEvaluationProfileReceiver)
			{
				audienceEvaluationProfileReceiver.ApplyCriticalBias(bias);
			}
		}
	}

	private void Apply(AudienceAgent[] order, bool[] equipped)
	{
		AudienceDeskPropsConfig audienceDeskPropsConfig = AudienceDeskPropsConfig.Load();
		List<string> list = (from a in order.Where((AudienceAgent a, int i) => !equipped[i] && (bool)seats[i].laptopAnchor)
			select a.AgentId).OrderBy((string id) => id, StringComparer.Ordinal).Take(Mathf.RoundToInt((float)order.Length * Mathf.Clamp01(audienceDeskPropsConfig.notebookRatio))).ToList();
		System.Random random = new System.Random(deskPropsSeed ^ 0x4E4F5445);
		int[] array = Enumerable.Range(0, 5).ToArray();
		int[] array2 = Enumerable.Range(0, 5).ToArray();
		int[] array3 = (int[])array2.Clone();
		Shuffle(array, random);
		Shuffle(array2, random);
		Shuffle(array3, random);
		Dictionary<string, (int, bool, int)> dictionary = new Dictionary<string, (int, bool, int)>(StringComparer.Ordinal);
		int num = 0;
		int num2 = 0;
		for (int num3 = 0; num3 < list.Count; num3++)
		{
			bool flag = random.NextDouble() >= (double)Mathf.Clamp01(audienceDeskPropsConfig.penProbability);
			bool flag2 = num == array2.Length || (flag && num2 < array3.Length);
			int item = (flag2 ? array3[num2++] : array2[num++]);
			int item2 = array[num3 % array.Length] + num3 / array.Length * array.Length;
			dictionary.Add(list[num3], (item2, flag2, item));
		}
		int num4 = equipped.Count((bool v) => v);
		if (laptopPrefabs != null && laptopPrefabs.Length != 0 && num4 > laptopPrefabs.Distinct().Count())
		{
			throw new InvalidOperationException("Not enough distinct laptop models for this assignment.");
		}
		if (num4 > 0 && laptopPool.Count == 0 && (laptopPrefabs == null || laptopPrefabs.Length == 0))
		{
			throw new InvalidOperationException("No laptop model configured.");
		}
		while (laptopPool.Count < num4)
		{
			laptopPool.Add(CreateLaptop());
		}
		foreach (GameObject item3 in laptopPool)
		{
			item3.SetActive(value: false);
		}
		int num5 = 0;
		for (int num6 = 0; num6 < seats.Length; num6++)
		{
			AudienceSeat audienceSeat = seats[num6];
			AudienceAgent audienceAgent = order[num6];
			AudienceSeatAssignment audienceSeatAssignment = audienceAgent.GetComponent<AudienceSeatAssignment>();
			if (!audienceSeatAssignment)
			{
				audienceSeatAssignment = audienceAgent.gameObject.AddComponent<AudienceSeatAssignment>();
			}
			audienceSeatAssignment.Assign(audienceSeat);
			audienceSeat.Assign(audienceSeatAssignment, equipped[num6]);
			if (dictionary.TryGetValue(audienceAgent.AgentId, out var value))
			{
				audienceSeat.AssignNotebook(notebook: true, value.Item2, writes: true, value.Item1, value.Item3);
			}
			AudienceSeatedPose component = audienceAgent.GetComponent<AudienceSeatedPose>();
			Quaternion quaternion = audienceSeat.transform.rotation * (component ? component.facingCorrection : Quaternion.identity);
			Vector3 position = audienceSeat.transform.position;
			if ((bool)component)
			{
				position -= quaternion * Vector3.Scale(component.localHip, audienceAgent.transform.localScale);
			}
			else
			{
				position.y += heightOffsets[audienceAgent];
			}
			audienceAgent.transform.SetPositionAndRotation(position, quaternion);
			audienceAgent.GetComponent<IAudienceSeatPropReceiver>()?.ApplyPropPoses();
			if (equipped[num6])
			{
				GameObject gameObject = laptopPool[num5++];
				gameObject.transform.SetPositionAndRotation(audienceSeat.laptopAnchor.position, audienceSeat.laptopAnchor.rotation);
				gameObject.SetActive(value: true);
			}
		}
	}

	private GameObject CreateLaptop()
	{
		GameObject prefab = ((laptopPrefabs != null && laptopPrefabs.Length != 0) ? laptopPrefabs.FirstOrDefault((GameObject p) => !laptopPool.Any((GameObject l) => l.name == p.name)) : laptopPool[0]);
		if (!prefab)
		{
			throw new InvalidOperationException("Every configured laptop model is already assigned.");
		}
		// Scene preview copies can retain renderer and transform overrides.
		// Use the original prefab for the runtime pool.
		GameObject gameObject = SpawnPrefab(prefab);
		gameObject.name = prefab.name;
		gameObject.SetActive(value: false);
		return gameObject;
	}
}
