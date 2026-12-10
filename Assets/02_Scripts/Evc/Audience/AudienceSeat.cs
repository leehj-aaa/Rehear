using UnityEngine;

public sealed class AudienceSeat : MonoBehaviour
{
    public Renderer Tabletop { get; set; }
    public Plane Backrest { get; private set; }
    public Vector3 ChairForward { get; private set; }
    public float BackrestLow { get; private set; }
    public float BackrestHigh { get; private set; }
    public bool HasBackrest { get; private set; }
    [SerializeField] private int notebookVariant;
    [SerializeField] private int instrumentVariant;
    public int NotebookVariant => notebookVariant;
    public int InstrumentVariant => instrumentVariant;

    public void AssignNotebook(bool notebook, bool pencil, bool writes, int notebookModel, int instrumentModel)
    {
        AssignNotebook(notebook, pencil, writes);
        notebookVariant = notebookModel;
        instrumentVariant = instrumentModel;
    }

    public string row;
    public string side;
    public Transform laptopAnchor;
    public AudienceSeat conversationPartner;
    [SerializeField] private AudienceSeatAssignment occupant;
    [SerializeField] private bool hasLaptop;
    [SerializeField] private bool hasNotebook;
    [SerializeField] private bool usesPencil;
    [SerializeField] private bool takesNotes;
    public string SeatId => row + "_" + side;
    public AudienceSeatAssignment Occupant => occupant;
    public bool LaptopBlockedByLayout { get; set; }
    public bool CanHaveLaptop => laptopAnchor && !LaptopBlockedByLayout;
    public bool HasLaptop => hasLaptop && CanHaveLaptop;
    public bool HasNotebook => hasNotebook && !HasLaptop;
    public bool UsesPencil => usesPencil;
    /// <summary>Only one notebook owner per room writes; the others keep a closed notebook as a desk prop.</summary>
    public bool TakesNotes => takesNotes && HasNotebook;
    public void AssignNotebook(bool notebook, bool pencil, bool writes)
    {
        hasNotebook = notebook && !HasLaptop; usesPencil = pencil && hasNotebook; takesNotes = writes && hasNotebook;
    }
    public void Assign(AudienceSeatAssignment value, bool laptop)
    {
        occupant = value; hasLaptop = laptop && CanHaveLaptop;
        hasNotebook = false; usesPencil = false; takesNotes = false;
    }

    public void SetBackrest(Transform chair)
    {
        HasBackrest = false;
        if (!chair || !chair.TryGetComponent<Collider>(out var shape) || !shape.enabled) return;

        // The conference chair mesh faces local +X. Use its own collider so a nearby
        // armrest, another seat or the desk cannot be mistaken for the backrest.
        var bounds = shape.bounds;
        Vector3 forward = Vector3.ProjectOnPlane(chair.right, Vector3.up).normalized;
        if (Vector3.Dot(forward, transform.forward) < 0f) forward = -forward;
        float low = Mathf.Lerp(bounds.min.y, bounds.max.y, .60f);
        float high = Mathf.Lerp(bounds.min.y, bounds.max.y, .82f);
        float reach = bounds.extents.x + bounds.extents.z + .15f;
        var lowOrigin = new Vector3(chair.position.x, low, chair.position.z) + forward * reach;
        var highOrigin = new Vector3(chair.position.x, high, chair.position.z) + forward * reach;
        if (!shape.Raycast(new Ray(lowOrigin, -forward), out var lower, reach * 2f) ||
            !shape.Raycast(new Ray(highOrigin, -forward), out var upper, reach * 2f)) return;

        Vector3 side = Vector3.Cross(Vector3.up, forward);
        Vector3 normal = Vector3.Cross(upper.point - lower.point, side).normalized;
        if (Vector3.Dot(normal, forward) < 0f) normal = -normal;
        if (Vector3.Dot(normal, forward) < .5f) return;

        Backrest = new Plane(normal, lower.point);
        ChairForward = forward;
        BackrestLow = low;
        BackrestHigh = high;
        HasBackrest = true;
    }
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = row == "rear" ? Color.cyan : Color.green;
        Gizmos.DrawWireSphere(transform.position + Vector3.up * .5f, .12f);
        if (laptopAnchor) Gizmos.DrawWireCube(laptopAnchor.position, new Vector3(.32f,.03f,.23f));
#if UNITY_EDITOR
        UnityEditor.Handles.Label(transform.position + Vector3.up * .7f, SeatId + (occupant ? " / " + occupant.name : ""));
#endif
    }
}
