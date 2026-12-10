using System;
using UnityEngine.InputSystem;
using UnityEngine.XR.Interaction.Toolkit.Inputs;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Samples.StarterAssets;
using UnityEngine;

namespace CurvedUI.Core.ControlMethods
{
	[Serializable]
	public class UnityXRControlMethod : CurvedUIControlMethod
	{
		public ControllerInputActionManager rightController;

		public ControllerInputActionManager leftController;

		public InputActionReference rightClickActionReference;

		public InputActionReference leftClickActionReference;

		private NearFarInteractor rightRay;

		private NearFarInteractor leftRay;

		public override string scriptingDefineSymbol => "CURVEDUI_UNITY_XR";

		public override string[] requiredAssetsNames => new string[3] { "Input System package v1.11.0 or later", "Unity XR Interaction Toolkit v3.0.3 or later", "Unity XR Interaction Toolkit Starter Assets" };

		public override void Initialize(bool isPlayMode)
		{
			if (rightController == null || leftController == null)
			{
				FindControllerReferences();
			}
			rightRay = (rightController ? rightController.GetComponentInChildren<NearFarInteractor>(includeInactive: true) : null);
			leftRay = (leftController ? leftController.GetComponentInChildren<NearFarInteractor>(includeInactive: true) : null);
			if (isPlayMode && (rightController == null || leftController == null))
			{
				Debug.LogError("CURVEDUI: Unity XR Control Method is missing controller references. Please assign them in the inspector.");
			}
		}

		public override ControlArgs Process(Hand usedHand, Camera mainEventCamera)
		{
			return new ControlArgs
			{
				Ray = GetEventRay(usedHand, mainEventCamera),
				ButtonState = GetXrControllerButtonState(usedHand)
			};
		}

		public override Transform GetPointerTransform(Hand usedHand)
		{
			NearFarInteractor nearFarInteractor = ((usedHand == Hand.Left) ? leftRay : rightRay);
			ControllerInputActionManager controllerInputActionManager = ((usedHand == Hand.Left) ? leftController : rightController);
			Transform result;
			if ((bool)nearFarInteractor && nearFarInteractor.farInteractionCaster != null)
			{
				result = nearFarInteractor.curveOrigin;
			}
			else
			{
				result = (controllerInputActionManager ? controllerInputActionManager.transform : null);
			}
			return result;
		}

		public override Ray GetEventRay(Hand usedHand, Camera eventCam = null)
		{
			return GetPointerTransform(usedHand)?.ToRay() ?? default(Ray);
		}

		public bool GetXrControllerButtonState(Hand usedHand)
		{
			InputActionReference inputActionReference = ((usedHand == Hand.Left) ? leftClickActionReference : rightClickActionReference);
			return (bool)inputActionReference && inputActionReference.action != null && inputActionReference.action.IsPressed();
		}

		private void FindControllerReferences()
		{
			XRInputModalityManager xRInputModalityManager = UnityEngine.Object.FindFirstObjectByType<XRInputModalityManager>();
			if ((object)xRInputModalityManager == null)
			{
				return;
			}
			if (rightController == null)
			{
				GameObject gameObject = xRInputModalityManager.rightController;
				if ((object)gameObject != null)
				{
					rightController = gameObject.GetComponent<ControllerInputActionManager>();
				}
			}
			if (leftController == null)
			{
				GameObject gameObject2 = xRInputModalityManager.leftController;
				if ((object)gameObject2 != null)
				{
					leftController = gameObject2.GetComponent<ControllerInputActionManager>();
				}
			}
		}
	}
}
