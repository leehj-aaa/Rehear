using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using CurvedUI.Core;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;

// Use the same origin as the visible near/far ray, not its movable grab anchor.
[RequireComponent(typeof(NearFarInteractor))]
public sealed class RehearUIReticle : MonoBehaviour
{
    [SerializeField] GameObject reticlePrefab;
    NearFarInteractor interactor;
    GameObject reticle;
    readonly RaycastHit[] hits = new RaycastHit[32];
    Vector3 velocity;
    CurveVisualController curveVisual;
    LineRenderer originalLine;
    LineRenderer uiLine;
    bool usingUIRay;
    Material pointerMaterial;

    internal static void InstallPresentationRays(Scene scene)
    {
        foreach (var candidate in FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (candidate.gameObject.scene != scene || candidate.GetComponent<RehearUIReticle>() ||
                !candidate.GetComponentInChildren<CurveVisualController>(true)) continue;
            candidate.gameObject.AddComponent<RehearUIReticle>();
        }
    }

    void ConfigureUIRenderer(Renderer renderer)
    {
        if (!pointerMaterial)
        {
            var shader = Resources.Load<Shader>("RehearUIPointerOverlay");
            if (shader) pointerMaterial = new Material(shader);
        }
        renderer.gameObject.layer = LayerMask.NameToLayer("UI");
        renderer.sortingOrder = 32700;
        if (pointerMaterial) renderer.sharedMaterial = pointerMaterial;
    }

    void Awake()
    {
        interactor = GetComponent<NearFarInteractor>();
        curveVisual = GetComponentInChildren<CurveVisualController>(true);
        if (curveVisual) originalLine = curveVisual.GetComponent<LineRenderer>();
    }

    void LateUpdate()
    {
        if (!originalLine && !reticlePrefab) return;
        if (reticlePrefab && !reticle)
        {
            reticle = Instantiate(reticlePrefab);
            foreach (var renderer in reticle.GetComponentsInChildren<Renderer>(true))
                ConfigureUIRenderer(renderer);
            reticle.SetActive(false);
        }
        var origin = interactor.curveOrigin;
        var curved = EventSystem.current ? EventSystem.current.currentInputModule as CurvedUIInputModule : null;
        if (!origin || (!curved && interactor.disableVisualsWhenBlockedInGroup && interactor.IsBlockedByInteractionWithinGroup()))
        {
            if (reticle) reticle.SetActive(false);
            UseUIRay(false);
            return;
        }
        Vector3 point, normal;
        bool hit = false;
        point = normal = Vector3.zero;
        if (curved)
        {
            // CurvedUI owns hover. Use its active hand, ray and canvas consistently.
            var pointer = curved.PointerTransform;
            var controller = GetComponentInParent<UnityEngine.XR.Interaction.Toolkit.Interactors.XRInteractionGroup>();
            bool ownsPointer = pointer && (controller ? pointer.IsChildOf(controller.transform) :
                Vector3.Distance(pointer.position, origin.position) < 0.1f);
            var target = curved.CurrentRaycast;
            var ray = pointer ? curved.GetEventRay() : new Ray(origin.position, origin.forward);
            if (ownsPointer && target.isValid && target.module is GraphicRaycaster)
            {
                int count = Physics.RaycastNonAlloc(ray, hits, 20f, curved.RaycastLayerMask, QueryTriggerInteraction.Ignore);
                float closest = float.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    if (!hits[i].transform.IsChildOf(target.module.transform) || hits[i].distance >= closest) continue;
                    closest = hits[i].distance;
                    point = hits[i].point;
                    normal = hits[i].normal;
                    hit = true;
                }
                // Flat canvases can have a graphic hit without a physics collider.
                if (!hit && target.gameObject.transform is RectTransform rect)
                {
                    var plane = new Plane(rect.forward, rect.position);
                    if (plane.Raycast(ray, out float distance) && distance <= 20f)
                    {
                        point = ray.GetPoint(distance);
                        normal = rect.forward;
                        hit = true;
                    }
                }
            }
            var selectable = hit ? target.gameObject.GetComponentInParent<Selectable>() : null;
            bool targetsButton = selectable && selectable.isActiveAndEnabled && selectable.IsInteractable();
            // While presenting the usual line is hidden. Keep a visible path
            // to an available button without drawing over the room on a miss.
            bool showOverlay = originalLine && hit && (originalLine.gameObject.activeInHierarchy || targetsButton);
            UseUIRay(showOverlay);
            if (showOverlay && uiLine)
            {
                uiLine.enabled = true;
                uiLine.SetPosition(0, ray.origin);
                uiLine.SetPosition(1, point - ray.direction * .005f);
            }
        }
        else
        {
            UseUIRay(false);
            hit = interactor.TryGetCurveEndPoint(out point) == EndPointType.UI;
            interactor.TryGetCurveEndNormal(out normal);
        }
        if (!reticle) return;
        bool wasVisible = reticle.activeSelf;
        reticle.SetActive(hit);
        if (!hit) { velocity = Vector3.zero; return; }
        if (normal.sqrMagnitude < 0.001f) normal = -origin.forward;
        normal.Normalize();
        if (Vector3.Dot(normal, origin.forward) > 0f) normal = -normal;
        // Lift the ring slightly off the panel to prevent depth flicker.
        var position = point + normal * 0.005f;
        if (wasVisible) position = Vector3.SmoothDamp(reticle.transform.position, position, ref velocity, 0.025f,
            Mathf.Infinity, Time.unscaledDeltaTime);
        reticle.transform.SetPositionAndRotation(position,
            Quaternion.FromToRotation(Vector3.up, normal));
        if (usingUIRay && uiLine && uiLine.enabled) uiLine.SetPosition(1, position);
    }

    void UseUIRay(bool value)
    {
        if (value && !uiLine && originalLine)
        {
            uiLine = new GameObject("UI Pointer Ray").AddComponent<LineRenderer>();
            uiLine.sharedMaterial = originalLine.sharedMaterial;
            ConfigureUIRenderer(uiLine);
            uiLine.useWorldSpace = true;
            uiLine.positionCount = 2;
            uiLine.startWidth = .004f;
            uiLine.endWidth = .006f;
            uiLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            uiLine.receiveShadows = false;
        }
        if (usingUIRay == value) return;
        usingUIRay = value;
        if (curveVisual) curveVisual.enabled = !value;
        if (originalLine) originalLine.enabled = !value;
        if (!value && uiLine) uiLine.enabled = false;
    }

    void OnDisable() { if (reticle) reticle.SetActive(false); UseUIRay(false); }
    void OnDestroy() { if (reticle) Destroy(reticle); if (uiLine) Destroy(uiLine.gameObject); if (pointerMaterial) Destroy(pointerMaterial); }
}
