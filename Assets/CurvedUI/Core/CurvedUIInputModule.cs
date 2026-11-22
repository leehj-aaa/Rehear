using CurvedUI.Core.ControlMethods;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine;

namespace CurvedUI.Core
{
	[ExecuteInEditMode]
	public class CurvedUIInputModule : BaseInputModule
	{
		[SerializeField]
		private ControlMethod controlMethod;

		[SerializeField]
		private Hand usedHand = Hand.Right;

		[SerializeField]
		private Camera mainEventCamera;

		[SerializeField]
		private LayerMask raycastLayerMask = 32;

		[SerializeField]
		private Transform pointerTransformOverride;

		private const bool DisableOtherInputModulesOnStart = true;

		[SerializeField]
		private MouseControlMethod mouseControlMethod = new MouseControlMethod();

		[SerializeField]
		private GazeControlMethod gazeControlMethod = new GazeControlMethod();

		[SerializeField]
		private UnityXRControlMethod unityXRControlMethod = new UnityXRControlMethod();

		[SerializeField]
		private MetaXRControlMethod metaXRControlMethod = new MetaXRControlMethod();

		[SerializeField]
		private SteamVRControlMethod steamVRControlMethod = new SteamVRControlMethod();

		[SerializeField]
		private CustomRayControlMethod customRayControlMethod = new CustomRayControlMethod();

		private Dictionary<ControlMethod, CurvedUIControlMethod> _controlMethodsDict;

		private static CurvedUIInputModule _instance;

		private GameObject _currentPointedAt;

		private bool _pressedDown;

		private bool _pressedLastFrame;

		private Vector2 _lastEventDataPosition;

		private PointerInputModule.MouseButtonEventData _storedData;

		private Vector3 _lastPressedButtonHit;

		private float _lastPressedButtonHitTime;

		public RaycastResult CurrentRaycast => _storedData?.buttonData.pointerCurrentRaycast ?? default(RaycastResult);

		public Ray CurrentPointerRay { get; private set; }

		public static CurvedUIInputModule Instance
		{
			get
			{
				if (_instance == null)
				{
					_instance = EnableInputModule<CurvedUIInputModule>();
				}
				return _instance;
			}
			private set
			{
				_instance = value;
			}
		}

		public static bool CanInstanceBeAccessed => Instance != null;

		public static ControlMethod ActiveControlMethod
		{
			get
			{
				return Instance.controlMethod;
			}
			set
			{
				Instance.controlMethod = value;
			}
		}

		public LayerMask RaycastLayerMask
		{
			get
			{
				return raycastLayerMask;
			}
			set
			{
				raycastLayerMask = value;
			}
		}

		public Hand UsedHand
		{
			get
			{
				return usedHand;
			}
			set
			{
				usedHand = value;
			}
		}

		public Transform PointerTransform => (pointerTransformOverride != null) ? pointerTransformOverride : GetActiveControlMethodSettings().GetPointerTransform(usedHand);

		public Transform PointerTransformOverride
		{
			get
			{
				return _instance.pointerTransformOverride;
			}
			set
			{
				_instance.pointerTransformOverride = value;
			}
		}

		public Vector3 PointerDirection => PointerTransform.forward;

		public Vector3 PointerOrigin => PointerTransform.position;

		public GameObject CurrentPointedAt => _currentPointedAt;

		public Camera EventCamera
		{
			get
			{
				return mainEventCamera;
			}
			private set
			{
				mainEventCamera = value;
				if (mainEventCamera != null)
				{
					mainEventCamera.AddComponentIfMissing<CurvedUIPhysicsRaycaster>();
				}
			}
		}

		public static Vector2 MousePosition => MouseControlMethod.MousePosition;

		public static bool LeftMouseButton => MouseControlMethod.MouseLeftButtonIsPressed;

		public static Ray CustomRay
		{
			get
			{
				return Instance.customRayControlMethod.CustomControllerRay;
			}
			set
			{
				Instance.customRayControlMethod.CustomControllerRay = value;
			}
		}

		public static bool CustomRayButtonState
		{
			get
			{
				return Instance.customRayControlMethod.CustomControllerButtonState;
			}
			set
			{
				Instance.customRayControlMethod.CustomControllerButtonState = value;
			}
		}

		private Dictionary<ControlMethod, CurvedUIControlMethod> GetControlMethodsDict()
		{
			Dictionary<ControlMethod, CurvedUIControlMethod> dictionary = _controlMethodsDict;
			if (dictionary == null)
			{
				Dictionary<ControlMethod, CurvedUIControlMethod> dictionary2 = new Dictionary<ControlMethod, CurvedUIControlMethod>
				{
					{
						ControlMethod.MOUSE,
						mouseControlMethod
					},
					{
						ControlMethod.GAZE,
						gazeControlMethod
					},
					{
						ControlMethod.UNITY_XR,
						unityXRControlMethod
					},
					{
						ControlMethod.META_XR,
						metaXRControlMethod
					},
					{
						ControlMethod.STEAM_VR,
						steamVRControlMethod
					},
					{
						ControlMethod.CUSTOM_RAY,
						customRayControlMethod
					}
				};
				Dictionary<ControlMethod, CurvedUIControlMethod> dictionary3 = dictionary2;
				_controlMethodsDict = dictionary2;
				dictionary = dictionary3;
			}
			return dictionary;
		}

		protected override void Awake()
		{
			if (Application.isPlaying)
			{
				Instance = this;
				base.Awake();
				EventCamera = ((mainEventCamera == null) ? Camera.main : EventCamera);
			}
		}

		protected override void OnEnable()
		{
			GetActiveControlMethodSettings().Initialize(Application.isPlaying);
			base.OnEnable();
		}

		protected void Update()
		{
			if (mainEventCamera == null && Application.isPlaying)
			{
				EventCamera = Camera.main;
			}
			if (Time.frameCount % 120 == 0 && EventSystem.current != null && EventSystem.current.gameObject != gameObject)
			{
				Debug.LogError("CURVEDUI: Second EventSystem component detected. This can make UI unusable. Make sure there is only one EventSystem component on the scene. Click on this message to have the extra one selected.", EventSystem.current.gameObject);
			}
		}

		private PointerEventData.FramePressState GetFramePressedState()
		{
			if (_pressedDown && !_pressedLastFrame)
			{
				return PointerEventData.FramePressState.Pressed;
			}
			if (!_pressedDown && _pressedLastFrame)
			{
				return PointerEventData.FramePressState.Released;
			}
			return PointerEventData.FramePressState.NotChanged;
		}

		public override void Process()
		{
			PointerInputModule.MouseButtonEventData eventData = GetEventData();
			if (controlMethod == ControlMethod.UNITY_XR)
			{
				CurrentPointerRay = GetEventRay();
			}
			eventSystem.RaycastAll(eventData.buttonData, m_RaycastResultCache);
			RaycastResult pointerCurrentRaycast = ResolveRaycast(m_RaycastResultCache);
			eventData.buttonData.pointerCurrentRaycast = pointerCurrentRaycast;
			eventData.buttonData.delta = Vector2.zero;
			if (pointerCurrentRaycast.isValid)
			{
				if (controlMethod == ControlMethod.UNITY_XR && pointerCurrentRaycast.module is CurvedUIRaycaster)
				{
					eventData.buttonData.position = pointerCurrentRaycast.screenPosition;
				}
				eventData.buttonData.delta = eventData.buttonData.position - _lastEventDataPosition;
				_lastEventDataPosition = eventData.buttonData.position;
			}
			ProcessMove(eventData.buttonData, eventData.buttonData.pointerCurrentRaycast.gameObject);
			ProcessButton(eventData, eventData.buttonData);
			ProcessDrag(eventData, eventData.buttonData);
			ProcessScroll(eventData, eventData.buttonData);
			_pressedLastFrame = _pressedDown;
		}

		private RaycastResult ResolveRaycast(List<RaycastResult> results)
		{
			RaycastResult raycastResult = BaseInputModule.FindFirstRaycast(results);
			if (controlMethod != ControlMethod.UNITY_XR || !(raycastResult.module is CurvedUIRaycaster) || !raycastResult.gameObject.TryGetComponent<Graphic>(out var component) || component.raycastPadding == Vector4.zero)
			{
				return raycastResult;
			}
			BaseRaycaster module = raycastResult.module;
			float num = DistanceToGraphic(raycastResult, component);
			foreach (RaycastResult result in results)
			{
				if (num <= 0f)
				{
					break;
				}
				if (!(result.module != module) && (bool)result.gameObject && result.gameObject.TryGetComponent<Graphic>(out var component2) && result.gameObject.TryGetComponent<Button>(out var component3) && component3.IsInteractable())
				{
					float num2 = DistanceToGraphic(result, component2);
					if (!(num2 >= num))
					{
						raycastResult = result;
						num = num2;
					}
				}
			}
			return raycastResult;
		}

		private static float DistanceToGraphic(RaycastResult hit, Graphic graphic)
		{
			RectTransform rectTransform = graphic.rectTransform;
			if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, hit.screenPosition, hit.module.eventCamera, out var localPoint))
			{
				return float.PositiveInfinity;
			}
			Rect rect = rectTransform.rect;
			Vector2 vector = new Vector2(Mathf.Clamp(localPoint.x, rect.xMin, rect.xMax), Mathf.Clamp(localPoint.y, rect.yMin, rect.yMax));
			return rectTransform.TransformVector(localPoint - vector).sqrMagnitude;
		}

		private PointerInputModule.MouseButtonEventData GetEventData()
		{
			CurvedUIControlMethod.ControlArgs controlArgs = GetActiveControlMethodSettings().Process(usedHand, mainEventCamera);
			if (controlArgs != null)
			{
				_pressedDown = controlArgs.ButtonState;
			}
			if (_storedData == null)
			{
				_storedData = new PointerInputModule.MouseButtonEventData
				{
					buttonData = new PointerEventData(EventSystem.current)
					{
						button = PointerEventData.InputButton.Left
					}
				};
			}
			_storedData.buttonData.Reset();
			_storedData.buttonData.useDragThreshold = true;
			_storedData.buttonData.position = MousePosition;
			_storedData.buttonState = GetFramePressedState();
			if (_storedData.buttonState == PointerEventData.FramePressState.Pressed)
			{
				_storedData.buttonData.pressPosition = _storedData.buttonData.position;
			}
			_currentPointedAt = _storedData.buttonData.pointerCurrentRaycast.gameObject;
			return _storedData;
		}

		private void ProcessMove(PointerEventData eventData, GameObject currentRaycastTarget)
		{
			if (currentRaycastTarget == null || eventData.pointerEnter == null)
			{
				foreach (GameObject item in eventData.hovered)
				{
					ExecuteEvents.Execute(item, eventData, ExecuteEvents.pointerExitHandler);
				}
				eventData.hovered.Clear();
				if (currentRaycastTarget == null)
				{
					eventData.pointerEnter = null;
					return;
				}
			}
			if (eventData.pointerEnter == currentRaycastTarget && (bool)currentRaycastTarget)
			{
				return;
			}
			Transform transform = BaseInputModule.FindCommonRoot(eventData.pointerEnter, currentRaycastTarget)?.transform;
			if (eventData.pointerEnter != null)
			{
				Transform parent = eventData.pointerEnter.transform;
				while (parent != null && parent != transform)
				{
					ExecuteEvents.Execute(parent.gameObject, eventData, ExecuteEvents.pointerExitHandler);
					eventData.hovered.Remove(parent.gameObject);
					parent = parent.parent;
				}
			}
			eventData.pointerEnter = currentRaycastTarget;
			if (currentRaycastTarget != null)
			{
				Transform parent2 = currentRaycastTarget.transform;
				while (parent2 != null && parent2 != transform)
				{
					ExecuteEvents.Execute(parent2.gameObject, eventData, ExecuteEvents.pointerEnterHandler);
					eventData.hovered.Add(parent2.gameObject);
					parent2 = parent2.parent;
				}
			}
		}

		private void ProcessButton(PointerInputModule.MouseButtonEventData button, PointerEventData eventData)
		{
			GameObject gameObject = eventData.pointerCurrentRaycast.gameObject;
			if (button.buttonState == PointerEventData.FramePressState.Pressed)
			{
				_lastPressedButtonHitTime = float.NegativeInfinity;
				eventData.delta = Vector2.zero;
				eventData.dragging = false;
				eventData.pressPosition = eventData.position;
				eventData.pointerPressRaycast = eventData.pointerCurrentRaycast;
				eventData.eligibleForClick = true;
				GameObject eventHandler = ExecuteEvents.GetEventHandler<ISelectHandler>(gameObject);
				if (eventHandler != null && eventHandler != eventSystem.currentSelectedGameObject)
				{
					eventSystem.SetSelectedGameObject(null, eventData);
				}
				GameObject gameObject2 = ExecuteEvents.ExecuteHierarchy(gameObject, eventData, ExecuteEvents.pointerDownHandler);
				if (gameObject2 == eventData.lastPress && Time.unscaledTime - eventData.clickTime < 0.28f)
				{
					eventData.clickCount++;
				}
				else
				{
					eventData.clickCount = 1;
				}
				eventData.clickTime = Time.unscaledTime;
				if (gameObject2 == null)
				{
					gameObject2 = ExecuteEvents.GetEventHandler<IPointerClickHandler>(gameObject);
				}
				eventData.pointerPress = gameObject2;
				eventData.rawPointerPress = gameObject;
				eventData.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(gameObject);
				if (eventData.pointerDrag != null)
				{
					ExecuteEvents.Execute(eventData.pointerDrag, eventData, ExecuteEvents.initializePotentialDrag);
				}
			}
			GameObject gameObject3 = (eventData.pointerPress ? ExecuteEvents.GetEventHandler<IPointerClickHandler>(gameObject) : null);
			if (controlMethod == ControlMethod.UNITY_XR && (bool)eventData.pointerPress && eventData.pointerPress == gameObject3 && eventData.pointerCurrentRaycast.module is CurvedUIRaycaster)
			{
				_lastPressedButtonHit = eventData.pointerCurrentRaycast.worldPosition;
				_lastPressedButtonHitTime = Time.unscaledTime;
			}
			if (button.buttonState == PointerEventData.FramePressState.Released)
			{
				ExecuteEvents.Execute(eventData.pointerPress, eventData, ExecuteEvents.pointerUpHandler);
				if (eventData.eligibleForClick && (eventData.pointerPress == gameObject3 || CanReleaseNearPressedButton(eventData, gameObject3)))
				{
					ExecuteEvents.Execute(eventData.pointerPress, eventData, ExecuteEvents.pointerClickHandler);
				}
				else if (eventData.dragging && eventData.pointerDrag != null)
				{
					ExecuteEvents.ExecuteHierarchy(gameObject, eventData, ExecuteEvents.dropHandler);
				}
				eventData.eligibleForClick = false;
				eventData.pointerPress = null;
				eventData.rawPointerPress = null;
				if (eventData.dragging && eventData.pointerDrag != null)
				{
					ExecuteEvents.Execute(eventData.pointerDrag, eventData, ExecuteEvents.endDragHandler);
				}
				eventData.dragging = false;
				eventData.pointerDrag = null;
			}
		}

		private bool CanReleaseNearPressedButton(PointerEventData data, GameObject releaseHandler)
		{
			if (controlMethod != ControlMethod.UNITY_XR || (bool)releaseHandler || data.dragging || (bool)data.pointerDrag || !data.pointerPress || Time.unscaledTime - _lastPressedButtonHitTime > 0.18f || !data.pointerPress.TryGetComponent<Button>(out var component) || !component.isActiveAndEnabled || !component.IsInteractable())
			{
				return false;
			}
			Ray eventRay = GetEventRay();
			Vector3 rhs = _lastPressedButtonHit - eventRay.origin;
			return Vector3.Dot(eventRay.direction, rhs) > 0f && Vector3.Cross(eventRay.direction, rhs).sqrMagnitude <= 0.000225f;
		}

		private void ProcessDrag(PointerInputModule.MouseButtonEventData button, PointerEventData eventData)
		{
			if (eventData.pointerDrag == null || !eventData.IsPointerMoving())
			{
				return;
			}
			if (!eventData.dragging && (!eventData.useDragThreshold || (double)(eventData.pressPosition - eventData.position).sqrMagnitude >= (double)eventSystem.pixelDragThreshold * (double)eventSystem.pixelDragThreshold))
			{
				ExecuteEvents.Execute(eventData.pointerDrag, eventData, ExecuteEvents.beginDragHandler);
				eventData.dragging = true;
			}
			if (eventData.dragging)
			{
				if (eventData.pointerPress != eventData.pointerDrag)
				{
					ExecuteEvents.Execute(eventData.pointerPress, eventData, ExecuteEvents.pointerUpHandler);
					eventData.eligibleForClick = false;
					eventData.pointerPress = null;
					eventData.rawPointerPress = null;
				}
				ExecuteEvents.Execute(eventData.pointerDrag, eventData, ExecuteEvents.dragHandler);
			}
		}

		private static void ProcessScroll(PointerInputModule.MouseButtonEventData button, PointerEventData eventData)
		{
			if (!Mathf.Approximately(eventData.scrollDelta.sqrMagnitude, 0f))
			{
				GameObject eventHandler = ExecuteEvents.GetEventHandler<IScrollHandler>(eventData.pointerEnter);
				ExecuteEvents.ExecuteHierarchy(eventHandler, eventData, ExecuteEvents.scrollHandler);
			}
		}

		private static T EnableInputModule<T>() where T : BaseInputModule
		{
			EventSystem eventSystem = Object.FindFirstObjectByType<EventSystem>(FindObjectsInactive.Include);
			if ((object)eventSystem == null)
			{
				Debug.LogError("CurvedUI: Your EventSystem component is missing from the scene! Unity Canvas will not track interactions without it.");
				return null;
			}
			T val = null;
			BaseInputModule[] components = eventSystem.GetComponents<BaseInputModule>();
			foreach (BaseInputModule baseInputModule in components)
			{
				if (baseInputModule is T val2)
				{
					val2.enabled = true;
					val = val2;
				}
				else
				{
					bool flag = true;
					baseInputModule.enabled = false;
				}
			}
			if (val == null)
			{
				val = eventSystem.gameObject.AddComponent<T>();
			}
			return val;
		}

		public CurvedUIControlMethod GetActiveControlMethodSettings()
		{
			return GetControlMethodsDict().GetValueOrDefault(controlMethod, mouseControlMethod);
		}

		public T GetControlMethodSettings<T>() where T : CurvedUIControlMethod
		{
			return GetControlMethodsDict().Values.OfType<T>().FirstOrDefault((T _) => true);
		}

		public Ray GetEventRay(Camera eventCam = null)
		{
			if ((bool)pointerTransformOverride)
			{
				return new Ray(PointerOrigin, PointerDirection);
			}
			if (eventCam == null)
			{
				eventCam = mainEventCamera;
			}
			return GetActiveControlMethodSettings().GetEventRay(usedHand, eventCam);
		}
	}
}
