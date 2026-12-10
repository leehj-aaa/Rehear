using CurvedUI.Core;
using System;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.XR;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR;
using UnityEngine;

[DefaultExecutionOrder(-25)]
internal sealed class SlideLaserPointer : MonoBehaviour
{
	private const float MaxReach = 12f;

	private const float DeskDotDiameter = 0.016f;

	private const float WallDotDiameter = 0.07f;

	private const double AimReacquireSeconds = 0.15;
	private const double EdgeMissHoldSeconds = .12;
	private const float SlideEdgeTolerance = .02f;

	private PresentationManager presentation;

	private Texture2D dotTexture;

	private RectTransform deskDot;

	private RectTransform wallDot;

	private CurvedUIInputModule input;

	private InputDevice controller;

	private XRInputModalityManager modality;

	private NearFarInteractor rightRay;

	private string lastAimStatus;

	private Texture pointedSlide;

	private double lastHitAt = double.NegativeInfinity;

	private Vector2 wallFocus;

	private Vector3 aimPoint;

	private Vector3 wallPoint;

	private Func<bool> allowAim;

	internal Func<bool> AllowAim
	{
		set
		{
			allowAim = value;
		}
	}

	internal bool HasHit { get; private set; }

	internal int AimSequence { get; private set; }

	internal Vector3 AimPoint => aimPoint;

	internal bool IsHeld { get; private set; }

	internal string HeldButtons { get; private set; }

	internal bool AllowDirectWallAim { get; set; }

	internal Action<string> AimStatus { private get; set; }

	internal event Action<Vector2> WallFocusUpdated;

	internal void Configure(PresentationManager owner)
	{
		presentation = owner;
	}

	internal bool TryGetWallFocus(out Vector2 focus, out Vector3 worldPoint)
	{
		focus = wallFocus;
		worldPoint = wallPoint;
		return HasHit && isActiveAndEnabled && (allowAim?.Invoke() ?? false);
	}

	private void LateUpdate()
	{
		if ((bool)presentation && presentation.isActiveAndEnabled)
		{
			Func<bool> func = allowAim;
			if (func != null && func())
			{
				if (!controller.isValid)
				{
					controller = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
				}
				var (primaryHeld, secondaryHeld) = ReadButtons();
				SetHeldButtons(primaryHeld, secondaryHeld);
				Ray ray;
				if (!IsHeld)
				{
					Release();
				}
				else if (!TryGetControllerRay(out ray))
				{
					Hide();
					PublishStatus("held_without_right_controller_pose");
				}
				else
				{
					UpdateHeldAim(primaryHeld, secondaryHeld, ray, input ? input.CurrentRaycast : default(RaycastResult));
				}
				return;
			}
		}
		Release();
	}

	private (bool primary, bool secondary) ReadButtons()
	{
		XRController rightHand = XRController.rightHand;
		bool value;
		bool value2;
		return (primary: (rightHand != null && rightHand.TryGetChildControl<ButtonControl>("primaryButton")?.isPressed == true) || (controller.TryGetFeatureValue(CommonUsages.primaryButton, out value) & value) || OVRInput.Get(OVRInput.RawButton.A, OVRInput.Controller.RTouch), secondary: (rightHand != null && rightHand.TryGetChildControl<ButtonControl>("secondaryButton")?.isPressed == true) || (controller.TryGetFeatureValue(CommonUsages.secondaryButton, out value2) & value2) || OVRInput.Get(OVRInput.RawButton.B, OVRInput.Controller.RTouch));
	}

	private void SetHeldButtons(bool primaryHeld, bool secondaryHeld)
	{
		IsHeld = primaryHeld | secondaryHeld;
		string text;
		if (primaryHeld)
		{
			text = (secondaryHeld ? "A+B" : "A");
		}
		else
		{
			text = (secondaryHeld ? "B" : null);
		}
		if (text != HeldButtons)
		{
			lastAimStatus = null;
		}
		HeldButtons = text;
	}

	private void UpdateHeldAim(bool primaryHeld, bool secondaryHeld, Ray ray, RaycastResult uiHit)
	{
		SetHeldButtons(primaryHeld, secondaryHeld);
		if (IsHeld)
		{
			UpdateAim(ray, uiHit);
		}
		else
		{
			Release();
		}
	}

	private void UpdateAim(Ray ray, RaycastResult uiHit)
	{
		RawImage deskScreen = presentation.deskScreen;
		RawImage slideScreen = presentation.slideScreen;
		if (!IsVisible(deskScreen) || !IsVisible(slideScreen) || !presentation.DisplaysSameSlide())
		{
			Hide();
			PublishStatus("slide_not_ready");
			return;
		}
		RawImage rawImage;
		Vector2 mapped;
		if (TryIntersect(deskScreen.rectTransform, ray, out var focus, out var distance))
		{
			rawImage = deskScreen;
			if (!TryMapFocus(deskScreen.uvRect, slideScreen.uvRect, focus, out mapped))
			{
				Hide();
				PublishStatus("outside_slide_content");
				return;
			}
		}
		else
		{
			if (!AllowDirectWallAim || !TryIntersect(slideScreen.rectTransform, ray, out mapped, out distance) || !TryMapFocus(slideScreen.uvRect, deskScreen.uvRect, mapped, out focus))
			{
				if (HasHit && pointedSlide == deskScreen.texture &&
					Time.unscaledTimeAsDouble - lastHitAt <= EdgeMissHoldSeconds &&
					!HasCloserUI(uiHit, deskScreen, Vector3.Distance(ray.origin, aimPoint)))
					return;
				Hide();
				PublishStatus("outside_slide");
				return;
			}
			rawImage = slideScreen;
		}
		if (HasCloserUI(uiHit, rawImage, distance))
		{
			Hide();
			PublishStatus("blocked_by_control");
			return;
		}
		double unscaledTimeAsDouble = Time.unscaledTimeAsDouble;
		if (pointedSlide != deskScreen.texture || (!HasHit && unscaledTimeAsDouble - lastHitAt > AimReacquireSeconds))
		{
			AimSequence++;
		}
		lastHitAt = unscaledTimeAsDouble;
		HasHit = true;
		pointedSlide = deskScreen.texture;
		aimPoint = ray.GetPoint(distance);
		wallFocus = mapped;
		wallPoint = slideScreen.rectTransform.TransformPoint(LocalPoint(slideScreen.rectTransform, wallFocus));
		if (!dotTexture)
		{
			dotTexture = CreateDotTexture();
		}
		if (!deskDot || deskDot.parent != deskScreen.transform)
		{
			deskDot = ReplaceDot(deskDot, deskScreen);
		}
		if (!wallDot || wallDot.parent != slideScreen.transform)
		{
			wallDot = ReplaceDot(wallDot, slideScreen);
		}
		PlaceDot(deskDot, deskScreen.rectTransform, focus, 0.016f);
		PlaceDot(wallDot, slideScreen.rectTransform, wallFocus, 0.07f);
		PublishStatus((rawImage == deskScreen) ? "visible_from_front" : "visible_on_wall");
		WallFocusUpdated?.Invoke(wallFocus);
	}

	private bool TryGetControllerRay(out Ray ray)
	{
		ray = default;
		if (controller.TryGetFeatureValue(CommonUsages.isTracked, out var value) && !value)
		{
			return false;
		}
		input = (EventSystem.current ? (EventSystem.current.currentInputModule as CurvedUIInputModule) : null);
		if ((bool)input && input.gameObject.scene == gameObject.scene && CurvedUIInputModule.ActiveControlMethod == ControlMethod.UNITY_XR && input.UsedHand != CurvedUI.Core.Hand.Left)
		{
			Transform pointerTransform = input.PointerTransform;
			if ((object)pointerTransform != null && pointerTransform.gameObject.activeInHierarchy)
			{
				ray = new Ray(pointerTransform.position, pointerTransform.forward);
				return true;
			}
		}
		input = null;
		if (!modality)
		{
			modality = UnityEngine.Object.FindFirstObjectByType<XRInputModalityManager>();
		}
		if (!modality || modality.gameObject.scene != gameObject.scene || !modality.rightController || !modality.rightController.activeInHierarchy)
		{
			return false;
		}
		if (!rightRay)
		{
			rightRay = modality.rightController.GetComponentInChildren<NearFarInteractor>(includeInactive: true);
		}
		Transform transform = (((bool)rightRay && rightRay.farInteractionCaster != null) ? rightRay.curveOrigin : modality.rightController.transform);
		if (!transform || !transform.gameObject.activeInHierarchy)
		{
			return false;
		}
		ray = new Ray(transform.position, transform.forward);
		return true;
	}

	private void PublishStatus(string status)
	{
		if (IsHeld && !(lastAimStatus == status))
		{
			lastAimStatus = status;
			AimStatus?.Invoke(status);
		}
	}

	private void Release()
	{
		SetHeldButtons(primaryHeld: false, secondaryHeld: false);
		lastAimStatus = null;
		lastHitAt = double.NegativeInfinity;
		Hide();
	}

	private static bool IsVisible(RawImage screen)
	{
		return (bool)screen && screen.isActiveAndEnabled && (bool)screen.canvas && screen.canvas.isActiveAndEnabled && (bool)screen.texture;
	}

	private static bool HasCloserUI(RaycastResult result, RawImage desk, float slideDistance)
	{
		if (!result.isValid || result.gameObject == desk.gameObject)
		{
			return false;
		}
		Selectable componentInParent = result.gameObject.GetComponentInParent<Selectable>();
		return (bool)componentInParent && componentInParent.isActiveAndEnabled && componentInParent.IsInteractable() && result.distance <= slideDistance;
	}

	internal static bool TryIntersect(RectTransform surface, Ray ray, out Vector2 focus, out float distance)
	{
		focus = default;
		if (!new Plane(surface.forward, surface.position).Raycast(ray, out distance) || distance > MaxReach)
		{
			return false;
		}
		Rect rect = surface.rect;
		Vector2 point = surface.InverseTransformPoint(ray.GetPoint(distance));
		if (rect.width <= 0f || rect.height <= 0f)
			return false;
		var normalized = new Vector2((point.x - rect.xMin) / rect.width, (point.y - rect.yMin) / rect.height);
		if (normalized.x < -SlideEdgeTolerance || normalized.x > 1f + SlideEdgeTolerance ||
			normalized.y < -SlideEdgeTolerance || normalized.y > 1f + SlideEdgeTolerance)
			return false;

		focus = new Vector2(Mathf.Clamp01(normalized.x), Mathf.Clamp01(normalized.y));
		return true;
	}

	internal static bool TryMapFocus(Rect source, Rect destination, Vector2 focus, out Vector2 mapped)
	{
		mapped = default;
		if (Mathf.Approximately(destination.width, 0f) || Mathf.Approximately(destination.height, 0f))
		{
			return false;
		}
		Vector2 vector = source.position + Vector2.Scale(source.size, focus);
		if (vector.x < 0f || vector.x > 1f || vector.y < 0f || vector.y > 1f)
		{
			return false;
		}
		mapped = new Vector2((vector.x - destination.x) / destination.width, (vector.y - destination.y) / destination.height);
		return mapped.x >= 0f && mapped.x <= 1f && mapped.y >= 0f && mapped.y <= 1f;
	}

	private static Vector3 LocalPoint(RectTransform surface, Vector2 focus)
	{
		return Rect.NormalizedToPoint(surface.rect, focus);
	}

	private RectTransform ReplaceDot(RectTransform previous, RawImage surface)
	{
		if ((bool)previous)
		{
			UnityEngine.Object.Destroy(previous.gameObject);
		}
		GameObject gameObject = new GameObject("Slide Laser Dot", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
		gameObject.layer = surface.gameObject.layer;
		RawImage component = gameObject.GetComponent<RawImage>();
		component.texture = dotTexture;
		component.raycastTarget = false;
		component.rectTransform.SetParent(surface.rectTransform, worldPositionStays: false);
		return component.rectTransform;
	}

	private static void PlaceDot(RectTransform dot, RectTransform surface, Vector2 focus, float diameter)
	{
		Vector3 lossyScale = surface.lossyScale;
		dot.sizeDelta = new Vector2(diameter / Mathf.Abs(lossyScale.x), diameter / Mathf.Abs(lossyScale.y));
		dot.localPosition = LocalPoint(surface, focus);
		if (!dot.gameObject.activeSelf)
		{
			dot.gameObject.SetActive(value: true);
		}
	}

	private static Texture2D CreateDotTexture()
	{
		Color32[] array = new Color32[1024];
		for (int i = 0; i < 32; i++)
		{
			for (int j = 0; j < 32; j++)
			{
				float magnitude = new Vector2(((float)j + 0.5f) * 2f / 32f - 1f, ((float)i + 0.5f) * 2f / 32f - 1f).magnitude;
				float a = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.28f, 1f, magnitude));
				float num = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.38f, magnitude));
				array[i * 32 + j] = new Color(1f, 0.035f + 0.82f * num, 0.02f + 0.82f * num, a);
			}
		}
		Texture2D texture2D = new Texture2D(32, 32, TextureFormat.RGBA32, mipChain: false)
		{
			wrapMode = TextureWrapMode.Clamp
		};
		texture2D.SetPixels32(array);
		texture2D.Apply(updateMipmaps: false, makeNoLongerReadable: true);
		return texture2D;
	}

	private void Hide()
	{
		if (HasHit)
		{
			HasHit = false;
			if ((bool)deskDot)
			{
				deskDot.gameObject.SetActive(value: false);
			}
			if ((bool)wallDot)
			{
				wallDot.gameObject.SetActive(value: false);
			}
		}
	}

	private void OnDisable()
	{
		Release();
	}

	private void OnDestroy()
	{
		if ((bool)deskDot)
		{
			UnityEngine.Object.Destroy(deskDot.gameObject);
		}
		if ((bool)wallDot)
		{
			UnityEngine.Object.Destroy(wallDot.gameObject);
		}
		if ((bool)dotTexture)
		{
			UnityEngine.Object.Destroy(dotTexture);
		}
	}
}
