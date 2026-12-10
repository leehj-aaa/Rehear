using CurvedUI.Core;
using CurvedUI;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors.Visuals;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine;

[RequireComponent(typeof(NearFarInteractor))]
public sealed class RehearUIReticle : MonoBehaviour
{
	[SerializeField]
	private GameObject reticlePrefab;

	private NearFarInteractor interactor;

	private GameObject reticle;

	private readonly RaycastHit[] hits = new RaycastHit[32];

	private Vector3 velocity;

	private CurveVisualController curveVisual;

	private LineRenderer originalLine;

	private LineRenderer uiLine;

	private bool usingUIRay;

	private bool showAimGuide;

	private Material pointerMaterial;

	private XRInteractionGroup controllerGroup;

	private SlideLaserPointer slideLaser;

	internal static void InstallPresentationRays(Scene scene, bool showAimGuide = false, SlideLaserPointer laser = null)
	{
		NearFarInteractor[] array = Object.FindObjectsByType<NearFarInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None);
		foreach (NearFarInteractor nearFarInteractor in array)
		{
			if (!(nearFarInteractor.gameObject.scene != scene) && (bool)nearFarInteractor.GetComponentInChildren<CurveVisualController>(includeInactive: true))
			{
				if (!nearFarInteractor.TryGetComponent<RehearUIReticle>(out var component))
				{
					component = nearFarInteractor.gameObject.AddComponent<RehearUIReticle>();
				}
				if (showAimGuide)
				{
					component.showAimGuide = true;
				}
				if ((bool)laser)
				{
					component.slideLaser = laser;
				}
			}
		}
	}

	private void ConfigureUIRenderer(Renderer renderer)
	{
		if (!pointerMaterial)
		{
			Shader shader = Resources.Load<Shader>("RehearUIPointerOverlay");
			if ((bool)shader)
			{
				pointerMaterial = new Material(shader);
			}
		}
		renderer.gameObject.layer = LayerMask.NameToLayer("UI");
		renderer.sortingOrder = 32700;
		if ((bool)pointerMaterial)
		{
			renderer.sharedMaterial = pointerMaterial;
		}
	}

	private void Awake()
	{
		interactor = GetComponent<NearFarInteractor>();
		controllerGroup = GetComponentInParent<XRInteractionGroup>();
		curveVisual = GetComponentInChildren<CurveVisualController>(includeInactive: true);
		if ((bool)curveVisual)
		{
			originalLine = curveVisual.GetComponent<LineRenderer>();
		}
	}

	private bool OwnsPointer(Transform pointer, Transform origin)
	{
		return (bool)pointer && (pointer == origin || (controllerGroup ? pointer.IsChildOf(controllerGroup.transform) : (Vector3.Distance(pointer.position, origin.position) < 0.1f)));
	}

	private void LateUpdate()
	{
		if (!originalLine && !reticlePrefab)
		{
			return;
		}
		if ((bool)reticlePrefab && !reticle)
		{
			reticle = Object.Instantiate(reticlePrefab);
			Renderer[] componentsInChildren = reticle.GetComponentsInChildren<Renderer>(includeInactive: true);
			foreach (Renderer renderer in componentsInChildren)
			{
				ConfigureUIRenderer(renderer);
			}
			reticle.SetActive(value: false);
		}
		Transform transform = ((interactor.farInteractionCaster != null) ? interactor.curveOrigin : null);
		CurvedUIInputModule curvedUIInputModule = (EventSystem.current ? (EventSystem.current.currentInputModule as CurvedUIInputModule) : null);
		if (!transform || (!curvedUIInputModule && interactor.disableVisualsWhenBlockedInGroup && interactor.IsBlockedByInteractionWithinGroup()))
		{
			if ((bool)reticle)
			{
				reticle.SetActive(value: false);
			}
			UseUIRay(value: false);
			return;
		}
		bool flag;
		Vector3 endPoint;
		Vector3 endNormal;
		if ((bool)curvedUIInputModule)
		{
			flag = UpdateCurvedUIRay(curvedUIInputModule, transform, out endPoint, out endNormal);
		}
		else
		{
			UseUIRay(value: false);
			flag = interactor.TryGetCurveEndPoint(out endPoint) == EndPointType.UI;
			interactor.TryGetCurveEndNormal(out endNormal);
		}
		if (!reticle)
		{
			return;
		}
		bool activeSelf = reticle.activeSelf;
		reticle.SetActive(flag);
		if (!flag)
		{
			velocity = Vector3.zero;
			return;
		}
		if (endNormal.sqrMagnitude < 0.001f)
		{
			endNormal = -transform.forward;
		}
		endNormal.Normalize();
		if (Vector3.Dot(endNormal, transform.forward) > 0f)
		{
			endNormal = -endNormal;
		}
		Vector3 vector = (usingUIRay ? endPoint : (endPoint + endNormal * 0.005f));
		if (!usingUIRay & activeSelf)
		{
			vector = Vector3.SmoothDamp(reticle.transform.position, vector, ref velocity, 0.025f, float.PositiveInfinity, Time.unscaledDeltaTime);
		}
		else
		{
			velocity = Vector3.zero;
		}
		reticle.transform.SetPositionAndRotation(vector, Quaternion.FromToRotation(Vector3.up, endNormal));
	}

	private bool UpdateCurvedUIRay(CurvedUIInputModule curved, Transform origin, out Vector3 point, out Vector3 normal)
	{
		point = (normal = Vector3.zero);
		Transform pointerTransform = curved.PointerTransform;
		if (!OwnsPointer(pointerTransform, origin))
		{
			UseUIRay(value: false);
			return false;
		}
		RaycastResult currentRaycast = curved.CurrentRaycast;
		bool flag = CurvedUIInputModule.ActiveControlMethod == ControlMethod.UNITY_XR;
		Ray ray = (flag ? curved.CurrentPointerRay : curved.GetEventRay());
		bool flag2 = flag && curved.UsedHand != Hand.Left && (bool)slideLaser && slideLaser.HasHit;
		bool flag3 = flag2;
		if (flag2)
		{
			point = slideLaser.AimPoint;
		}
		else if ((currentRaycast.isValid && currentRaycast.module is CurvedUIRaycaster) & flag)
		{
			point = currentRaycast.worldPosition;
			normal = currentRaycast.worldNormal;
			flag3 = true;
		}
		else if (currentRaycast.isValid && currentRaycast.module is GraphicRaycaster)
		{
			int num = Physics.RaycastNonAlloc(ray, hits, 20f, curved.RaycastLayerMask, QueryTriggerInteraction.Ignore);
			float num2 = float.PositiveInfinity;
			for (int i = 0; i < num; i++)
			{
				if (hits[i].transform.IsChildOf(currentRaycast.module.transform) && !(hits[i].distance >= num2))
				{
					num2 = hits[i].distance;
					point = hits[i].point;
					normal = hits[i].normal;
					flag3 = true;
				}
			}
			if (!flag3 && currentRaycast.gameObject.transform is RectTransform rectTransform && new Plane(rectTransform.forward, rectTransform.position).Raycast(ray, out var enter) && enter <= 20f)
			{
				point = ray.GetPoint(enter);
				normal = rectTransform.forward;
				flag3 = true;
			}
		}
		Selectable selectable = ((!flag2 & flag3) ? currentRaycast.gameObject.GetComponentInParent<Selectable>() : null);
		bool flag4 = (bool)selectable && selectable.isActiveAndEnabled && selectable.IsInteractable();
		bool flag5 = (bool)originalLine && originalLine.gameObject.activeInHierarchy;
		bool flag6 = (bool)slideLaser && slideLaser.IsHeld && curved.UsedHand != Hand.Left;
		bool flag7 = (((showAimGuide & flag5) | flag6) & flag) && ray.direction != Vector3.zero;
		bool flag8 = (bool)originalLine && ((flag2 | flag7) || (flag3 && (flag5 | flag4)));
		UseUIRay(flag8);
		if (flag8 && (bool)uiLine)
		{
			Vector3 position = point;
			if (!flag3)
			{
				float num3 = curveVisual.maxVisualCurveDistance;
				if (Physics.Raycast(ray, out var hitInfo, num3, curved.RaycastLayerMask, QueryTriggerInteraction.Ignore))
				{
					num3 = hitInfo.distance;
				}
				position = ray.GetPoint(num3);
			}
			uiLine.SetPosition(0, ray.origin);
			uiLine.SetPosition(1, position);
			uiLine.enabled = true;
		}
		return flag3 && !flag2;
	}

	private void UseUIRay(bool value)
	{
		if (value && !uiLine && (bool)originalLine)
		{
			uiLine = new GameObject("UI Pointer Ray").AddComponent<LineRenderer>();
			uiLine.sharedMaterial = originalLine.sharedMaterial;
			ConfigureUIRenderer(uiLine);
			uiLine.useWorldSpace = true;
			uiLine.positionCount = 2;
			uiLine.startWidth = 0.004f;
			uiLine.endWidth = 0.006f;
			uiLine.shadowCastingMode = ShadowCastingMode.Off;
			uiLine.receiveShadows = false;
		}
		if (usingUIRay != value)
		{
			usingUIRay = value;
			if ((bool)curveVisual)
			{
				curveVisual.enabled = !value;
			}
			if ((bool)originalLine)
			{
				originalLine.enabled = !value;
			}
			if (!value && (bool)uiLine)
			{
				uiLine.enabled = false;
			}
		}
	}

	private void OnDisable()
	{
		if ((bool)reticle)
		{
			reticle.SetActive(value: false);
		}
		UseUIRay(value: false);
	}

	private void OnDestroy()
	{
		if ((bool)reticle)
		{
			Object.Destroy(reticle);
		}
		if ((bool)uiLine)
		{
			Object.Destroy(uiLine.gameObject);
		}
		if ((bool)pointerMaterial)
		{
			Object.Destroy(pointerMaterial);
		}
	}
}
