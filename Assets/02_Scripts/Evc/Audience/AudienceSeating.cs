using System;
using System.Collections.Generic;
using System.Linq;
using Rehear.Evc.Audience;
using Rehear.Evc.Contracts;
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
    [Range(0, 10)] public int initialLaptopCount = 2;
    private System.Random laptopRandom;
    private readonly List<GameObject> laptopPool = new List<GameObject>();
    public IReadOnlyList<GameObject> SpawnedLaptops => laptopPool;
    private readonly Dictionary<AudienceAgent, float> heightOffsets = new Dictionary<AudienceAgent, float>();
    public bool scaleLaptopCountWithAudience;
    public int InitialLaptopTarget => scaleLaptopCountWithAudience ? Mathf.RoundToInt(members.Length * .4f) : initialLaptopCount;
    public event Action<int> AudienceCountChanged;
    private bool roomManagesChairs;
    private int initialAudienceCount = 6;
    private bool initialized;

    public void ConfigureLayout(AudienceSeat[] seatPool, GameObject[] prefabPool, int? count = null)
    {
        if (initialized) throw new InvalidOperationException("Configure the room before audience initialization.");
        seats = seatPool;
        audiencePrefabs = prefabPool;
        initialAudienceCount = count ?? seatPool.Length;
        roomManagesChairs = true;
    }

#if UNITY_EDITOR
    public void RefreshEditorPreview(AudienceSeat[] activeSeats, GameObject[] prefabPool, int seed)
    {
        if (Application.isPlaying) return;
        foreach (var laptop in laptopPool) if (laptop) UnityEditor.Undo.DestroyObjectImmediate(laptop);
        laptopPool.Clear(); heightOffsets.Clear(); initialized = false;
        ConfigureLayout(activeSeats, prefabPool);
        Initialize(seed);
        foreach (var actor in members) actor.gameObject.SendMessage("SampleEditorSeatedPose", SendMessageOptions.DontRequireReceiver);
    }
#endif

    private void Awake() => Initialize(Environment.TickCount);
    public void Initialize(int seed)
    {
        if (initialized) return;
        if (seats == null || seats.Length < 1 || seats.Length > 10 || seats.Any(s => !s) ||
            seats.Select(s => s.SeatId).Distinct().Count() != seats.Length)
            throw new InvalidOperationException("Configure 1–10 unique audience seats.");
        if (audiencePrefabs != null && audiencePrefabs.Length > 0)
        {
            if (audiencePrefabs.Any(p => !p)) throw new InvalidOperationException("Missing audience prefab.");
            var existing = GetComponentsInChildren<AudienceAgent>(true).ToList();
            members = new AudienceAgent[seats.Length];
            for (int i = 0; i < members.Length; i++)
            {
                int visual = i % audiencePrefabs.Length;
                var previous = existing.FirstOrDefault(a => a.name == audiencePrefabs[visual].name);
                if (previous) existing.Remove(previous);
                var instance = previous ? previous.gameObject : Instantiate(audiencePrefabs[visual], transform);
                instance.name = audiencePrefabs[visual].name;
                var agent = instance.GetComponent<AudienceAgent>();
                if (!agent) agent = instance.AddComponent<AudienceAgent>();
                agent.Configure("audience_" + (i + 1).ToString("00"),
                    actionRegistries != null && visual < actionRegistries.Length ? actionRegistries[visual] : agent.ActionRegistry);
                members[i] = agent;
            }
            foreach (var unused in existing) unused.gameObject.SetActive(false);
        }
        if (members == null || members.Length != seats.Length || members.Any(m => !m))
            throw new InvalidOperationException("Each seat requires an audience member.");
        allMembers = members.ToArray();
        laptopRandom = new System.Random(seed ^ 0x4c4150);
        if (laptopPrefabs != null && laptopPrefabs.Length > 0)
        {
            if (laptopPrefabs.Any(p => !p)) throw new InvalidOperationException("Missing laptop prefab.");
            foreach (var legacy in laptops ?? Array.Empty<GameObject>()) if (legacy) legacy.SetActive(false);
            laptopPool.AddRange(transform.Cast<Transform>()
                .Where(t => laptopPrefabs.Any(p => p.name == t.name)).Select(t => t.gameObject));
            while (laptopPool.Count < Mathf.Clamp(initialLaptopCount, 0, seats.Length)) laptopPool.Add(CreateLaptop());
        }
        else laptopPool.AddRange((laptops ?? Array.Empty<GameObject>()).Where(l => l));
        float floor = seats.Min(s => s.transform.position.y);
        for (int i = 0; i < allMembers.Length; i++)
            heightOffsets[allMembers[i]] = seatedHeightOffsets != null && seatedHeightOffsets.Length > 0
                ? seatedHeightOffsets[i % seatedHeightOffsets.Length] : allMembers[i].transform.position.y - floor;
        initialized = true;
        SetAudienceCount(Math.Min(initialAudienceCount, seats.Length));
    }

    private AudienceAgent[] allMembers;
    public IReadOnlyList<AudienceAgent> AllMembers => allMembers;

    public void SetAudienceCount(int count)
    {
        if (count < 1 || count > seats.Length || count > 10)
            throw new ArgumentOutOfRangeException(nameof(count), "Audience count must fit 1–10 configured seats.");
        members = allMembers.Take(count).ToArray();
        var equipped = new bool[count];
        AudienceCountChanged?.Invoke(count);
        int remaining = InitialLaptopTarget;
        while (laptopPool.Count < remaining && laptopPrefabs != null && laptopPrefabs.Length > 0) laptopPool.Add(CreateLaptop());
        for (int i = 0; i < count; i++)
            if (seats[i].supportsLaptop && seats[i].laptopAnchor && remaining > 0 && laptopPool.Count > 0)
            { equipped[i] = true; remaining--; }
        Apply(members, equipped);
        RefreshCoordinators();
    }

    public void ApplyServerProfiles(AudienceDto[] audiences)
    {
        var errors = EvcContractRules.ValidateAudienceSet(audiences);
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(" ", errors));
        if (audiences.Length > seats.Length) throw new InvalidOperationException("Not enough configured seats.");
        // Response order identifies participants; the authored Seats array owns placement.
        var equipped = new bool[audiences.Length];
        for (int i = 0; i < audiences.Length; i++)
            equipped[i] = seats[i].supportsLaptop && seats[i].laptopAnchor &&
                (audiences[i].profile?.has_laptop ?? (i < (scaleLaptopCountWithAudience ? Mathf.RoundToInt(audiences.Length * .4f) : initialLaptopCount)));
        if (equipped.Any(v => v) && laptopPool.Count == 0 && (laptopPrefabs == null || laptopPrefabs.Length == 0))
            throw new InvalidOperationException("No laptop model configured.");
        foreach (var coordinator in FindObjectsByType<AudienceReactionCoordinator>(FindObjectsSortMode.None))
            if (coordinator.gameObject.scene == gameObject.scene) coordinator.CancelAll();
        members = allMembers.Take(audiences.Length).ToArray();
        for (int i = 0; i < members.Length; i++) members[i].Configure(audiences[i].AgentId, members[i].ActionRegistry);
        AudienceCountChanged?.Invoke(members.Length);
        Apply(members, equipped);
        RefreshCoordinators();
    }

    private void RefreshCoordinators()
    {
        foreach (var coordinator in FindObjectsByType<AudienceReactionCoordinator>(FindObjectsSortMode.None))
            if (coordinator.gameObject.scene == gameObject.scene) coordinator.ConfigureAgents(members);
    }

    private void Apply(AudienceAgent[] order, bool[] equipped)
    {
        int needed=equipped.Count(v=>v);
        if(needed>0 && laptopPool.Count==0 && (laptopPrefabs == null || laptopPrefabs.Length == 0)) throw new InvalidOperationException("No laptop model configured.");
        while(laptopPool.Count<needed) laptopPool.Add(CreateLaptop());
        foreach(var laptop in laptopPool) laptop.SetActive(false);
        int laptopIndex=0;
        foreach (var actor in allMembers) actor.gameObject.SetActive(false);
        foreach (var seat in seats) { seat.Assign(null, false); if (!roomManagesChairs && seat.chairRoot) seat.chairRoot.SetActive(false); }
        for(int i=0;i<order.Length;i++)
        {
            var seat=seats[i]; var actor=order[i];
            actor.gameObject.SetActive(true);
            if (!roomManagesChairs && seat.chairRoot) seat.chairRoot.SetActive(true);
            var assignment=actor.GetComponent<AudienceSeatAssignment>();
            if(!assignment) assignment=actor.gameObject.AddComponent<AudienceSeatAssignment>();
            assignment.Assign(seat); seat.Assign(assignment,equipped[i]);
            var pose=actor.GetComponent<AudienceSeatedPose>();
            var rotation=seat.transform.rotation * (pose ? pose.facingCorrection : Quaternion.identity);
            var position=seat.transform.position;
            if(pose) position-=rotation * Vector3.Scale(pose.localHip,actor.transform.localScale);
            else position.y+=heightOffsets[actor];
            actor.transform.SetPositionAndRotation(position,rotation);
            if(equipped[i])
            {
                var laptop=laptopPool[laptopIndex++];
                laptop.transform.SetPositionAndRotation(seat.laptopAnchor.position,seat.laptopAnchor.rotation);
                laptop.SetActive(true);
            }
        }
    }

    private GameObject CreateLaptop()
    {
        var prefab = laptopPrefabs != null && laptopPrefabs.Length > 0
            ? laptopPrefabs[laptopPool.Count % laptopPrefabs.Length]
            : laptopPool[0];
        var instance = Instantiate(prefab, transform);
        instance.name = prefab.name;
        instance.SetActive(false);
        return instance;
    }
}
