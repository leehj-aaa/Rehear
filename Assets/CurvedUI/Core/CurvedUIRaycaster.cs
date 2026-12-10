using CurvedUI.Core.ControlMethods;
using CurvedUI.Core;
using System.Collections.Generic;
using System;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine;

namespace CurvedUI
{
	public class CurvedUIRaycaster : GraphicRaycaster
	{
		private readonly bool _overrideEventData = false;

		[SerializeField]
		private bool showDebug;

		private Canvas _myCanvas;

		private CurvedUISettings _mySettings;

		private Vector3 _cyllinderMidPoint;

		private List<GameObject> _objectsUnderPointer = new List<GameObject>();

		private Vector2 _lastCanvasPos = Vector2.zero;

		private GameObject _colliderContainer;

		private readonly List<Collider> _canvasColliders = new List<Collider>();

		private Vector3 _worldHitPoint;

		private Vector3 _worldHitNormal;

		private PointerEventData _lastFrameEventData;

		private PointerEventData _curEventData;

		private PointerEventData _eventDataToUse;

		private Ray _cachedRay;

		private Graphic _gph;

		private GazeControlMethod _cachedGazeSettings;

		private readonly List<GameObject> _selectablesUnderGaze = new List<GameObject>();

		private readonly List<GameObject> _selectablesUnderGazeLastFrame = new List<GameObject>();

		private float _objectsUnderGazeLastChangeTime;

		private bool _gazeClickExecuted;

		private bool _pointingAtCanvas;

		private bool _pointingAtCanvasLastFrame;

		private Image gazeProgressImage => _cachedGazeSettings.GazeTimedClickProgressImage;

		public bool pointingAtCanvas => _pointingAtCanvas;

		protected override void Awake()
		{
			base.Awake();
			_mySettings = GetComponentInParent<CurvedUISettings>();
			_cachedGazeSettings = CurvedUIInputModule.Instance.GetControlMethodSettings<GazeControlMethod>();
			if (!(_mySettings == null))
			{
				_myCanvas = _mySettings.GetComponent<Canvas>();
				_cyllinderMidPoint = new Vector3(0f, 0f, 0f - _mySettings.GetCyllinderRadiusInCanvasSpace());
				ignoreReversedGraphics = false;
			}
		}

		protected override void Start()
		{
			if (_mySettings == null)
			{
				return;
			}
			CheckEventCamera();
			CreateCollider();
			if (CurvedUIInputModule.ActiveControlMethod != ControlMethod.UNITY_XR)
			{
				return;
			}
			Button[] componentsInChildren = _myCanvas.GetComponentsInChildren<Button>(includeInactive: true);
			foreach (Button button in componentsInChildren)
			{
				if ((bool)button.targetGraphic && button.targetGraphic.canvas == _myCanvas)
				{
					WidenButtonHitArea(button);
				}
			}
		}

		public static void WidenButtonHitArea(Button button)
		{
			Graphic targetGraphic = button.targetGraphic;
			if ((bool)targetGraphic)
			{
				RectTransform rectTransform = targetGraphic.rectTransform;
				float a = Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) * 0.18f;
				Vector3 lossyScale = rectTransform.lossyScale;
				float num = Mathf.Min(a, 0.012f / Mathf.Max(1E-06f, Mathf.Abs(lossyScale.x)));
				float num2 = Mathf.Min(a, 0.012f / Mathf.Max(1E-06f, Mathf.Abs(lossyScale.y)));
				Vector4 raycastPadding = targetGraphic.raycastPadding;
				targetGraphic.raycastPadding = new Vector4(Mathf.Min(raycastPadding.x, 0f - num), Mathf.Min(raycastPadding.y, 0f - num2), Mathf.Min(raycastPadding.z, 0f - num), Mathf.Min(raycastPadding.w, 0f - num2));
			}
		}

		protected virtual void Update()
		{
			if (_mySettings == null)
			{
				return;
			}
			if (CurvedUIInputModule.ActiveControlMethod == ControlMethod.GAZE && _cachedGazeSettings.GazeUseTimedClick)
			{
				if (_pointingAtCanvas)
				{
					if (!_pointingAtCanvasLastFrame)
					{
						ResetGazeTimedClick();
					}
					ProcessGazeTimedClick();
					_selectablesUnderGazeLastFrame.Clear();
					_selectablesUnderGazeLastFrame.AddRange(_selectablesUnderGaze);
					_selectablesUnderGaze.Clear();
					_selectablesUnderGaze.AddRange(_objectsUnderPointer);
					_selectablesUnderGaze.RemoveAll((GameObject obj) => obj.GetComponent<Selectable>() == null || !obj.GetComponent<Selectable>().interactable);
					if ((bool)gazeProgressImage)
					{
						if (gazeProgressImage.type != Image.Type.Filled)
						{
							gazeProgressImage.type = Image.Type.Filled;
						}
						gazeProgressImage.fillAmount = (Time.time - _objectsUnderGazeLastChangeTime).RemapAndClamp(_cachedGazeSettings.GazeClickTimerDelay, _cachedGazeSettings.GazeClickTimer + _cachedGazeSettings.GazeClickTimerDelay, 0f, 1f);
					}
				}
				else if (!_pointingAtCanvas && _pointingAtCanvasLastFrame)
				{
					ResetGazeTimedClick();
					if ((bool)gazeProgressImage)
					{
						gazeProgressImage.fillAmount = 0f;
					}
				}
			}
			_pointingAtCanvasLastFrame = _pointingAtCanvas;
			_pointingAtCanvas = false;
		}

		private void ProcessGazeTimedClick()
		{
			if (_selectablesUnderGazeLastFrame.Count == 0 || _selectablesUnderGazeLastFrame.Count != _selectablesUnderGaze.Count)
			{
				ResetGazeTimedClick();
				return;
			}
			for (int i = 0; i < _selectablesUnderGazeLastFrame.Count && i < _selectablesUnderGaze.Count; i++)
			{
				if (_selectablesUnderGazeLastFrame[i].GetInstanceID() != _selectablesUnderGaze[i].GetInstanceID())
				{
					ResetGazeTimedClick();
					return;
				}
			}
			if (!_gazeClickExecuted && Time.time > _objectsUnderGazeLastChangeTime + _cachedGazeSettings.GazeClickTimer + _cachedGazeSettings.GazeClickTimerDelay)
			{
				Click();
				_gazeClickExecuted = true;
			}
		}

		private void ResetGazeTimedClick()
		{
			_objectsUnderGazeLastChangeTime = Time.time;
			_gazeClickExecuted = false;
		}

		public override void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList)
		{
			if (_mySettings == null)
			{
				base.Raycast(eventData, resultAppendList);
			}
			else
			{
				if (!_mySettings.Interactable || !CheckEventCamera())
				{
					return;
				}
				_cachedRay = CurvedUIInputModule.Instance.GetEventRay(_myCanvas.worldCamera);
				if (CurvedUIInputModule.ActiveControlMethod == ControlMethod.GAZE)
				{
					UpdateSelectedObjects(eventData);
				}
				if (_curEventData == null)
				{
					_curEventData = new PointerEventData(EventSystem.current);
				}
				if (!_overrideEventData)
				{
					_curEventData.pointerEnter = eventData.pointerEnter;
					_curEventData.rawPointerPress = eventData.rawPointerPress;
					_curEventData.pointerDrag = eventData.pointerDrag;
					_curEventData.pointerCurrentRaycast = eventData.pointerCurrentRaycast;
					_curEventData.pointerPressRaycast = eventData.pointerPressRaycast;
					_curEventData.hovered.Clear();
					_curEventData.hovered.AddRange(eventData.hovered);
					_curEventData.eligibleForClick = eventData.eligibleForClick;
					_curEventData.pointerId = eventData.pointerId;
					_curEventData.position = eventData.position;
					_curEventData.delta = eventData.delta;
					_curEventData.pressPosition = eventData.pressPosition;
					_curEventData.clickTime = eventData.clickTime;
					_curEventData.clickCount = eventData.clickCount;
					_curEventData.scrollDelta = eventData.scrollDelta;
					_curEventData.useDragThreshold = eventData.useDragThreshold;
					_curEventData.dragging = eventData.dragging;
					_curEventData.button = eventData.button;
				}
				bool flag = CurvedUIInputModule.ActiveControlMethod == ControlMethod.UNITY_XR;
				bool flag2 = flag && (!_mySettings.enabled || Mathf.Abs(_mySettings.Angle) <= 1);
				_eventDataToUse = (_overrideEventData ? eventData : _curEventData);
				if (flag2)
				{
					if (!_mySettings.BlocksRaycasts || (GetRaycastLayerMask().value & (1 << gameObject.layer)) == 0)
					{
						return;
					}
					Plane plane = new Plane(_myCanvas.transform.forward, _myCanvas.transform.position);
					if (!plane.Raycast(_cachedRay, out var enter))
					{
						return;
					}
					_worldHitPoint = _cachedRay.GetPoint(enter);
					_worldHitNormal = plane.normal;
					_eventDataToUse.position = _myCanvas.worldCamera.WorldToScreenPoint(_worldHitPoint);
				}
				else if (_mySettings.Angle != 0 && _mySettings.enabled)
				{
					Vector2 oCanvasPos = eventData.position;
					switch (_mySettings.Shape)
					{
					case CurvedUISettings.CurvedUIShape.CYLINDER:
						if (!RaycastToCyllinderCanvas(_cachedRay, out oCanvasPos))
						{
							return;
						}
						break;
					case CurvedUISettings.CurvedUIShape.CYLINDER_VERTICAL:
						if (!RaycastToCyllinderVerticalCanvas(_cachedRay, out oCanvasPos))
						{
							return;
						}
						break;
					case CurvedUISettings.CurvedUIShape.RING:
						if (!RaycastToRingCanvas(_cachedRay, out oCanvasPos))
						{
							return;
						}
						break;
					case CurvedUISettings.CurvedUIShape.SPHERE:
						if (!RaycastToSphereCanvas(_cachedRay, out oCanvasPos))
						{
							return;
						}
						break;
					}
					_pointingAtCanvas = true;
					if (_eventDataToUse.pressPosition == _eventDataToUse.position)
					{
						_eventDataToUse.pressPosition = oCanvasPos;
					}
					_eventDataToUse.position = oCanvasPos;
				}
				_objectsUnderPointer = eventData.hovered;
				_lastFrameEventData = eventData;
				int count = resultAppendList.Count;
				base.Raycast(_eventDataToUse, resultAppendList);
				if (flag)
				{
					float distance = Vector3.Distance(_cachedRay.origin, _worldHitPoint);
					for (int i = count; i < resultAppendList.Count; i++)
					{
						RaycastResult value = resultAppendList[i];
						value.worldPosition = _worldHitPoint;
						value.worldNormal = _worldHitNormal;
						value.distance = distance;
						resultAppendList[i] = value;
					}
				}
			}
		}

		private bool TryRaycastCanvas(Ray ray, out RaycastHit hit)
		{
			hit = default;
			if (!_mySettings.BlocksRaycasts)
			{
				return false;
			}
			float maxDistance = float.PositiveInfinity;
			int num = GetRaycastLayerMask();
			foreach (Collider canvasCollider in _canvasColliders)
			{
				if ((bool)canvasCollider && canvasCollider.enabled && (num & (1 << canvasCollider.gameObject.layer)) != 0 && canvasCollider.Raycast(ray, out var hitInfo, maxDistance))
				{
					hit = hitInfo;
					maxDistance = hitInfo.distance;
				}
			}
			if (!hit.collider)
			{
				return false;
			}
			_worldHitPoint = hit.point;
			_worldHitNormal = hit.normal;
			return true;
		}

		public virtual bool RaycastToCyllinderCanvas(Ray ray3D, out Vector2 oCanvasPos, bool outputInCanvasSpace = false)
		{
			if (showDebug)
			{
				Debug.DrawLine(ray3D.origin, ray3D.GetPoint(1000f), Color.red);
			}
			RaycastHit hit = default;
			if (TryRaycastCanvas(ray3D, out hit))
			{
				Vector3 vector = _myCanvas.transform.worldToLocalMatrix.MultiplyPoint3x4(hit.point);
				Vector3 normalized = (vector - _cyllinderMidPoint).normalized;
				float value = 0f - AngleSigned(normalized.ModifyY(0f), (_mySettings.Angle < 0) ? Vector3.back : Vector3.forward, Vector3.up);
				Vector2 size = _myCanvas.GetComponent<RectTransform>().rect.size;
				Vector2 vector2 = new Vector3(0f, 0f, 0f);
				vector2.x = value.Remap((float)(-_mySettings.Angle) / 2f, (float)_mySettings.Angle / 2f, (0f - size.x) / 2f, size.x / 2f);
				vector2.y = vector.y;
				if (outputInCanvasSpace)
				{
					oCanvasPos = vector2;
				}
				else
				{
					oCanvasPos = _myCanvas.worldCamera.WorldToScreenPoint(_myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(vector2));
				}
				if (showDebug)
				{
					Debug.DrawLine(hit.point, hit.point.ModifyY(hit.point.y + 10f), Color.green);
					Debug.DrawLine(hit.point, _myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(_cyllinderMidPoint), Color.yellow);
				}
				return true;
			}
			oCanvasPos = Vector2.zero;
			return false;
		}

		public virtual bool RaycastToCyllinderVerticalCanvas(Ray ray3D, out Vector2 oCanvasPos, bool outputInCanvasSpace = false)
		{
			if (showDebug)
			{
				Debug.DrawLine(ray3D.origin, ray3D.GetPoint(1000f), Color.red);
			}
			RaycastHit hit = default;
			if (TryRaycastCanvas(ray3D, out hit))
			{
				Vector3 vector = _myCanvas.transform.worldToLocalMatrix.MultiplyPoint3x4(hit.point);
				Vector3 normalized = (vector - _cyllinderMidPoint).normalized;
				float value = 0f - AngleSigned(normalized.ModifyX(0f), (_mySettings.Angle < 0) ? Vector3.back : Vector3.forward, Vector3.left);
				Vector2 size = _myCanvas.GetComponent<RectTransform>().rect.size;
				Vector2 vector2 = new Vector3(0f, 0f, 0f);
				vector2.y = value.Remap((float)(-_mySettings.Angle) / 2f, (float)_mySettings.Angle / 2f, (0f - size.y) / 2f, size.y / 2f);
				vector2.x = vector.x;
				if (outputInCanvasSpace)
				{
					oCanvasPos = vector2;
				}
				else
				{
					oCanvasPos = _myCanvas.worldCamera.WorldToScreenPoint(_myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(vector2));
				}
				if (showDebug)
				{
					Debug.DrawLine(hit.point, hit.point.ModifyY(hit.point.y + 10f), Color.green);
					Debug.DrawLine(hit.point, _myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(_cyllinderMidPoint), Color.yellow);
				}
				return true;
			}
			oCanvasPos = Vector2.zero;
			return false;
		}

		public virtual bool RaycastToRingCanvas(Ray ray3D, out Vector2 oCanvasPos, bool outputInCanvasSpace = false)
		{
			RaycastHit hit = default;
			if (TryRaycastCanvas(ray3D, out hit))
			{
				Vector3 trans = _myCanvas.transform.worldToLocalMatrix.MultiplyPoint3x4(hit.point);
				Vector3 normalized = trans.ModifyZ(0f).normalized;
				Vector2 size = _myCanvas.GetComponent<RectTransform>().rect.size;
				float num = 0f - AngleSigned(normalized.ModifyZ(0f), Vector3.up, Vector3.back);
				Vector2 vector = new Vector2(0f, 0f);
				if (showDebug)
				{
					Debug.Log("angle: " + num);
				}
				if (num < 0f)
				{
					vector.x = num.Remap(0f, -_mySettings.Angle, (0f - size.x) / 2f, size.x / 2f);
				}
				else
				{
					vector.x = num.Remap(360f, 360 - _mySettings.Angle, (0f - size.x) / 2f, size.x / 2f);
				}
				vector.y = trans.magnitude.Remap((float)_mySettings.RingExternalDiameter * 0.5f * (1f - _mySettings.RingFill), (float)_mySettings.RingExternalDiameter * 0.5f, (0f - size.y) * 0.5f * (float)((!_mySettings.RingFlipVertical) ? 1 : (-1)), size.y * 0.5f * (float)((!_mySettings.RingFlipVertical) ? 1 : (-1)));
				if (outputInCanvasSpace)
				{
					oCanvasPos = vector;
				}
				else
				{
					oCanvasPos = _myCanvas.worldCamera.WorldToScreenPoint(_myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(vector));
				}
				return true;
			}
			oCanvasPos = Vector2.zero;
			return false;
		}

		public virtual bool RaycastToSphereCanvas(Ray ray3D, out Vector2 oCanvasPos, bool outputInCanvasSpace = false)
		{
			RaycastHit hit = default;
			if (TryRaycastCanvas(ray3D, out hit))
			{
				Vector2 size = _myCanvas.GetComponent<RectTransform>().rect.size;
				float num = (_mySettings.PreserveAspect ? _mySettings.GetCyllinderRadiusInCanvasSpace() : (size.x / 2f));
				Vector3 vector = _myCanvas.transform.worldToLocalMatrix.MultiplyPoint3x4(hit.point);
				Vector3 vector2 = new Vector3(0f, 0f, _mySettings.PreserveAspect ? (0f - num) : 0f);
				Vector3 normalized = (vector - vector2).normalized;
				Vector3 vector3 = Vector3.Cross(normalized, normalized.ModifyY(0f)).normalized * ((normalized.y < 0f) ? 1 : (-1));
				float value = 0f - AngleSigned(normalized.ModifyY(0f), (_mySettings.Angle > 0) ? Vector3.forward : Vector3.back, (_mySettings.Angle > 0) ? Vector3.up : Vector3.down);
				float value2 = 0f - AngleSigned(normalized, normalized.ModifyY(0f), vector3);
				float num2 = (float)Mathf.Abs(_mySettings.Angle) * 0.5f;
				float num3 = Mathf.Abs(_mySettings.PreserveAspect ? (num2 * size.y / size.x) : ((float)_mySettings.VerticalAngle * 0.5f));
				Vector2 vector4 = new Vector2(value.Remap(0f - num2, num2, (0f - size.x) * 0.5f, size.x * 0.5f), value2.Remap(0f - num3, num3, (0f - size.y) * 0.5f, size.y * 0.5f));
				if (showDebug)
				{
					Debug.Log("h: " + value + " / v: " + value2 + " poc: " + vector4);
					Debug.DrawRay(_myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(vector2), _myCanvas.transform.localToWorldMatrix.MultiplyVector(normalized) * Mathf.Abs(num), Color.red);
					Debug.DrawRay(_myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(vector2), _myCanvas.transform.localToWorldMatrix.MultiplyVector(vector3) * 300f, Color.magenta);
				}
				if (outputInCanvasSpace)
				{
					oCanvasPos = vector4;
				}
				else
				{
					oCanvasPos = _myCanvas.worldCamera.WorldToScreenPoint(_myCanvas.transform.localToWorldMatrix.MultiplyPoint3x4(vector4));
				}
				return true;
			}
			oCanvasPos = Vector2.zero;
			return false;
		}

		protected void CreateCollider()
		{
			_canvasColliders.Clear();
			List<Collider> list = new List<Collider>();
			list.AddRange(GetComponents<Collider>());
			for (int i = 0; i < list.Count; i++)
			{
				UnityEngine.Object.Destroy(list[i]);
			}
			if (!_mySettings.BlocksRaycasts || (_mySettings.Shape == CurvedUISettings.CurvedUIShape.SPHERE && !_mySettings.PreserveAspect && _mySettings.VerticalAngle == 0))
			{
				return;
			}
			switch (_mySettings.Shape)
			{
			case CurvedUISettings.CurvedUIShape.CYLINDER:
				if (!_mySettings.UseMeshCollider || GetComponent<Rigidbody>() != null || GetComponentInParent<Rigidbody>() != null)
				{
					if (_colliderContainer != null)
					{
						UnityEngine.Object.Destroy(_colliderContainer);
					}
					_colliderContainer = CreateConvexCyllinderCollider();
				}
				else
				{
					SetupMeshColliderUsingMesh(CreateCyllinderColliderMesh());
				}
				break;
			case CurvedUISettings.CurvedUIShape.CYLINDER_VERTICAL:
				if (!_mySettings.UseMeshCollider || GetComponent<Rigidbody>() != null || GetComponentInParent<Rigidbody>() != null)
				{
					if (_colliderContainer != null)
					{
						UnityEngine.Object.Destroy(_colliderContainer);
					}
					_colliderContainer = CreateConvexCyllinderCollider(vertical: true);
				}
				else
				{
					SetupMeshColliderUsingMesh(CreateCyllinderColliderMesh(vertical: true));
				}
				break;
			case CurvedUISettings.CurvedUIShape.RING:
			{
				BoxCollider boxCollider = gameObject.AddComponent<BoxCollider>();
				boxCollider.size = new Vector3(_mySettings.RingExternalDiameter, _mySettings.RingExternalDiameter, 1f);
				_canvasColliders.Add(boxCollider);
				break;
			}
			case CurvedUISettings.CurvedUIShape.SPHERE:
				if (GetComponent<Rigidbody>() != null || GetComponentInParent<Rigidbody>() != null)
				{
					Debug.LogWarning("CurvedUI: Sphere shape canvases as children of rigidbodies do not support user input. Switch to Cyllinder shape or remove the rigidbody from parent.", gameObject);
				}
				SetupMeshColliderUsingMesh(CreateSphereColliderMesh());
				break;
			}
		}

		private void SetupMeshColliderUsingMesh(Mesh mesh)
		{
			MeshFilter meshFilter = this.AddComponentIfMissing<MeshFilter>();
			MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
			meshFilter.mesh = mesh;
			meshCollider.sharedMesh = mesh;
			_canvasColliders.Add(meshCollider);
		}

		private GameObject CreateConvexCyllinderCollider(bool vertical = false)
		{
			GameObject gameObject = new GameObject("_CurvedUIColliders");
			gameObject.layer = base.gameObject.layer;
			gameObject.transform.SetParent(transform);
			gameObject.transform.ResetTransform();
			Mesh mesh = new Mesh();
			Vector3[] array = new Vector3[4];
			(_myCanvas.transform as RectTransform).GetWorldCorners(array);
			mesh.vertices = array;
			Matrix4x4 worldToLocalMatrix = _myCanvas.transform.worldToLocalMatrix;
			if (vertical)
			{
				array[0] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[1]);
				array[1] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[2]);
				array[2] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[0]);
				array[3] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[3]);
			}
			else
			{
				array[0] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[1]);
				array[1] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[0]);
				array[2] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[2]);
				array[3] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[3]);
			}
			mesh.vertices = array;
			List<Vector3> list = new List<Vector3>();
			int num = Mathf.Max(8, Mathf.RoundToInt((float)(_mySettings.BaseCircleSegments * Mathf.Abs(_mySettings.Angle)) / 360f));
			for (int i = 0; i < num; i++)
			{
				list.Add(Vector3.Lerp(mesh.vertices[0], mesh.vertices[2], (float)i * 1f / (float)(num - 1)));
			}
			if (_mySettings.Angle != 0)
			{
				Rect rect = _myCanvas.GetComponent<RectTransform>().rect;
				float cyllinderRadiusInCanvasSpace = _mySettings.GetCyllinderRadiusInCanvasSpace();
				for (int j = 0; j < list.Count; j++)
				{
					Vector3 value = list[j];
					if (vertical)
					{
						float f = list[j].y / rect.size.y * (float)_mySettings.Angle * (MathF.PI / 180f);
						value.y = Mathf.Sin(f) * cyllinderRadiusInCanvasSpace;
						value.z += Mathf.Cos(f) * cyllinderRadiusInCanvasSpace - cyllinderRadiusInCanvasSpace;
						list[j] = value;
					}
					else
					{
						float f2 = list[j].x / rect.size.x * (float)_mySettings.Angle * (MathF.PI / 180f);
						value.x = Mathf.Sin(f2) * cyllinderRadiusInCanvasSpace;
						value.z += Mathf.Cos(f2) * cyllinderRadiusInCanvasSpace - cyllinderRadiusInCanvasSpace;
						list[j] = value;
					}
				}
			}
			float x = _mySettings.GetTesslationSize(modifiedByQuality: false).x / 10f;
			for (int k = 0; k < list.Count - 1; k++)
			{
				GameObject gameObject2 = new GameObject("Box collider");
				gameObject2.layer = base.gameObject.layer;
				gameObject2.transform.SetParent(gameObject.transform);
				gameObject2.transform.ResetTransform();
				_canvasColliders.Add(gameObject2.AddComponent<BoxCollider>());
				if (vertical)
				{
					gameObject2.transform.localPosition = new Vector3(0f, (list[k + 1].y + list[k].y) * 0.5f, (list[k + 1].z + list[k].z) * 0.5f);
					gameObject2.transform.localScale = new Vector3(x, Vector3.Distance(array[0], array[1]), Vector3.Distance(list[k + 1], list[k]));
					gameObject2.transform.localRotation = Quaternion.LookRotation(list[k + 1] - list[k], array[0] - array[1]);
				}
				else
				{
					gameObject2.transform.localPosition = new Vector3((list[k + 1].x + list[k].x) * 0.5f, 0f, (list[k + 1].z + list[k].z) * 0.5f);
					gameObject2.transform.localScale = new Vector3(x, Vector3.Distance(array[0], array[1]), Vector3.Distance(list[k + 1], list[k]));
					gameObject2.transform.localRotation = Quaternion.LookRotation(list[k + 1] - list[k], array[0] - array[1]);
				}
			}
			return gameObject;
		}

		private Mesh CreateCyllinderColliderMesh(bool vertical = false)
		{
			Mesh mesh = new Mesh();
			Vector3[] array = new Vector3[4];
			(_myCanvas.transform as RectTransform).GetWorldCorners(array);
			mesh.vertices = array;
			Matrix4x4 worldToLocalMatrix = _myCanvas.transform.worldToLocalMatrix;
			if (vertical)
			{
				array[0] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[1]);
				array[1] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[2]);
				array[2] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[0]);
				array[3] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[3]);
			}
			else
			{
				array[0] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[1]);
				array[1] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[0]);
				array[2] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[2]);
				array[3] = worldToLocalMatrix.MultiplyPoint3x4(mesh.vertices[3]);
			}
			mesh.vertices = array;
			List<Vector3> list = new List<Vector3>();
			int num = Mathf.Max(8, Mathf.RoundToInt((float)(_mySettings.BaseCircleSegments * Mathf.Abs(_mySettings.Angle)) / 360f));
			for (int i = 0; i < num; i++)
			{
				list.Add(Vector3.Lerp(mesh.vertices[0], mesh.vertices[2], (float)i * 1f / (float)(num - 1)));
				list.Add(Vector3.Lerp(mesh.vertices[1], mesh.vertices[3], (float)i * 1f / (float)(num - 1)));
			}
			if (_mySettings.Angle != 0)
			{
				Rect rect = _myCanvas.GetComponent<RectTransform>().rect;
				float cyllinderRadiusInCanvasSpace = _mySettings.GetCyllinderRadiusInCanvasSpace();
				for (int j = 0; j < list.Count; j++)
				{
					Vector3 value = list[j];
					if (vertical)
					{
						float f = list[j].y / rect.size.y * (float)_mySettings.Angle * (MathF.PI / 180f);
						value.y = Mathf.Sin(f) * cyllinderRadiusInCanvasSpace;
						value.z += Mathf.Cos(f) * cyllinderRadiusInCanvasSpace - cyllinderRadiusInCanvasSpace;
						list[j] = value;
					}
					else
					{
						float f2 = list[j].x / rect.size.x * (float)_mySettings.Angle * (MathF.PI / 180f);
						value.x = Mathf.Sin(f2) * cyllinderRadiusInCanvasSpace;
						value.z += Mathf.Cos(f2) * cyllinderRadiusInCanvasSpace - cyllinderRadiusInCanvasSpace;
						list[j] = value;
					}
				}
			}
			mesh.vertices = list.ToArray();
			List<int> list2 = new List<int>();
			for (int k = 0; k < list.Count / 2 - 1; k++)
			{
				if (vertical)
				{
					list2.Add(k * 2);
					list2.Add(k * 2 + 1);
					list2.Add(k * 2 + 2);
					list2.Add(k * 2 + 1);
					list2.Add(k * 2 + 3);
					list2.Add(k * 2 + 2);
				}
				else
				{
					list2.Add(k * 2 + 2);
					list2.Add(k * 2 + 1);
					list2.Add(k * 2);
					list2.Add(k * 2 + 2);
					list2.Add(k * 2 + 3);
					list2.Add(k * 2 + 1);
				}
			}
			mesh.triangles = list2.ToArray();
			return mesh;
		}

		private Mesh CreateSphereColliderMesh()
		{
			Mesh mesh = new Mesh();
			Vector3[] array = new Vector3[4];
			(_myCanvas.transform as RectTransform).GetWorldCorners(array);
			List<Vector3> list = new List<Vector3>(array);
			for (int i = 0; i < list.Count; i++)
			{
				list[i] = _mySettings.transform.worldToLocalMatrix.MultiplyPoint3x4(list[i]);
			}
			if (_mySettings.Angle != 0)
			{
				int count = list.Count;
				for (int j = 0; j < count; j += 4)
				{
					ModifyQuad(list, j, _mySettings.GetTesslationSize(modifiedByQuality: false));
				}
				list.RemoveRange(0, count);
				float num = _mySettings.VerticalAngle;
				float num2 = _mySettings.Angle;
				Vector2 size = (_myCanvas.transform as RectTransform).rect.size;
				float num3 = _mySettings.GetCyllinderRadiusInCanvasSpace();
				if (_mySettings.PreserveAspect)
				{
					num = (float)_mySettings.Angle * (size.y / size.x);
				}
				else
				{
					num3 = size.x / 2f;
				}
				for (int k = 0; k < list.Count; k++)
				{
					float num4 = (list[k].x / size.x).Remap(-0.5f, 0.5f, (180f - num2) / 2f - 90f, 180f - (180f - num2) / 2f - 90f);
					num4 *= MathF.PI / 180f;
					float num5 = (list[k].y / size.y).Remap(-0.5f, 0.5f, (180f - num) / 2f, 180f - (180f - num) / 2f);
					num5 *= MathF.PI / 180f;
					list[k] = new Vector3(Mathf.Sin(num5) * Mathf.Sin(num4) * num3, (0f - num3) * Mathf.Cos(num5), Mathf.Sin(num5) * Mathf.Cos(num4) * num3 + (_mySettings.PreserveAspect ? (0f - num3) : 0f));
				}
			}
			mesh.vertices = list.ToArray();
			List<int> list2 = new List<int>();
			for (int l = 0; l < list.Count; l += 4)
			{
				list2.Add(l);
				list2.Add(l + 1);
				list2.Add(l + 2);
				list2.Add(l + 3);
				list2.Add(l);
				list2.Add(l + 2);
			}
			mesh.triangles = list2.ToArray();
			return mesh;
		}

		private bool IsInLayerMask(int layer, LayerMask layermask)
		{
			return (int)layermask == ((int)layermask | (1 << layer));
		}

		private LayerMask GetRaycastLayerMask()
		{
			return CurvedUIInputModule.Instance.RaycastLayerMask;
		}

		private float AngleSigned(Vector3 v1, Vector3 v2, Vector3 n)
		{
			return Mathf.Atan2(Vector3.Dot(n, Vector3.Cross(v1, v2)), Vector3.Dot(v1, v2)) * 57.29578f;
		}

		private bool ShouldStartDrag(Vector2 pressPos, Vector2 currentPos, float threshold, bool useDragThreshold)
		{
			if (!useDragThreshold)
			{
				return true;
			}
			return (pressPos - currentPos).sqrMagnitude >= threshold * threshold;
		}

		protected virtual void ProcessMove(PointerEventData pointerEvent)
		{
			GameObject newEnterTarget = pointerEvent.pointerCurrentRaycast.gameObject;
			HandlePointerExitAndEnter(pointerEvent, newEnterTarget);
		}

		protected void UpdateSelectedObjects(PointerEventData eventData)
		{
			bool flag = false;
			foreach (GameObject item in eventData.hovered)
			{
				if (item == eventData.selectedObject)
				{
					flag = true;
					break;
				}
			}
			if (!flag)
			{
				eventData.selectedObject = null;
			}
			foreach (GameObject item2 in eventData.hovered)
			{
				if (item2 == null)
				{
					continue;
				}
				_gph = item2.GetComponent<Graphic>();
				if (!(item2.GetComponent<Selectable>() != null) || !(_gph != null) || _gph.depth == -1 || !_gph.raycastTarget)
				{
					continue;
				}
				if (eventData.selectedObject != item2)
				{
					eventData.selectedObject = item2;
				}
				break;
			}
			if (_mySettings.ControlMethod == ControlMethod.GAZE && eventData.IsPointerMoving() && eventData.pointerDrag != null && !eventData.dragging && ShouldStartDrag(eventData.pressPosition, eventData.position, EventSystem.current.pixelDragThreshold, eventData.useDragThreshold))
			{
				ExecuteEvents.Execute(eventData.pointerDrag, eventData, ExecuteEvents.beginDragHandler);
				eventData.dragging = true;
			}
		}

		public void HandlePointerExitAndEnter(PointerEventData currentPointerData, GameObject newEnterTarget)
		{
			if (newEnterTarget == null || currentPointerData.pointerEnter == null)
			{
				for (int i = 0; i < currentPointerData.hovered.Count; i++)
				{
					ExecuteEvents.Execute(currentPointerData.hovered[i], currentPointerData, ExecuteEvents.pointerExitHandler);
				}
				currentPointerData.hovered.Clear();
				if (newEnterTarget == null)
				{
					currentPointerData.pointerEnter = newEnterTarget;
					return;
				}
			}
			if (currentPointerData.pointerEnter == newEnterTarget && (bool)newEnterTarget)
			{
				return;
			}
			GameObject gameObject = FindCommonRoot(currentPointerData.pointerEnter, newEnterTarget);
			if (currentPointerData.pointerEnter != null)
			{
				Transform parent = currentPointerData.pointerEnter.transform;
				while (parent != null && (!(gameObject != null) || !(gameObject.transform == parent)))
				{
					ExecuteEvents.Execute(parent.gameObject, currentPointerData, ExecuteEvents.pointerExitHandler);
					currentPointerData.hovered.Remove(parent.gameObject);
					parent = parent.parent;
				}
			}
			currentPointerData.pointerEnter = newEnterTarget;
			if (newEnterTarget != null)
			{
				Transform parent2 = newEnterTarget.transform;
				while (parent2 != null && parent2.gameObject != gameObject)
				{
					ExecuteEvents.Execute(parent2.gameObject, currentPointerData, ExecuteEvents.pointerEnterHandler);
					currentPointerData.hovered.Add(parent2.gameObject);
					parent2 = parent2.parent;
				}
			}
		}

		private static GameObject FindCommonRoot(GameObject g1, GameObject g2)
		{
			if (g1 == null || g2 == null)
			{
				return null;
			}
			Transform parent = g1.transform;
			while (parent != null)
			{
				Transform parent2 = g2.transform;
				while (parent2 != null)
				{
					if (parent == parent2)
					{
						return parent.gameObject;
					}
					parent2 = parent2.parent;
				}
				parent = parent.parent;
			}
			return null;
		}

		private bool GetScreenSpacePointByRay(Ray ray, out Vector2 oPositionOnCanvas)
		{
			switch (_mySettings.Shape)
			{
			case CurvedUISettings.CurvedUIShape.CYLINDER:
				return RaycastToCyllinderCanvas(ray, out oPositionOnCanvas);
			case CurvedUISettings.CurvedUIShape.CYLINDER_VERTICAL:
				return RaycastToCyllinderVerticalCanvas(ray, out oPositionOnCanvas);
			case CurvedUISettings.CurvedUIShape.RING:
				return RaycastToRingCanvas(ray, out oPositionOnCanvas);
			case CurvedUISettings.CurvedUIShape.SPHERE:
				return RaycastToSphereCanvas(ray, out oPositionOnCanvas);
			default:
				oPositionOnCanvas = Vector2.zero;
				return false;
			}
		}

		private bool CheckEventCamera()
		{
			if (_myCanvas.worldCamera == null)
			{
				if ((bool)CurvedUIInputModule.Instance && (bool)CurvedUIInputModule.Instance.EventCamera)
				{
					_myCanvas.worldCamera = CurvedUIInputModule.Instance.EventCamera;
				}
				else if ((bool)Camera.main)
				{
					_myCanvas.worldCamera = Camera.main;
				}
			}
			if (_myCanvas.worldCamera == null)
			{
				Debug.LogWarning("CurvedUI: No WorldCamera assigned to Canvas '" + gameObject.name + "; to use for event processing!", _myCanvas.gameObject);
			}
			else if (!_myCanvas.worldCamera.gameObject.activeInHierarchy)
			{
				Debug.LogWarning("CurvedUI: Camera name assigned as this canvas's WorldCamera is disabled.", _myCanvas.gameObject);
			}
			return _myCanvas.worldCamera != null;
		}

		public void RebuildCollider()
		{
			_cyllinderMidPoint = new Vector3(0f, 0f, 0f - _mySettings.GetCyllinderRadiusInCanvasSpace());
			CreateCollider();
		}

		public List<GameObject> GetObjectsUnderPointer()
		{
			if (_objectsUnderPointer == null)
			{
				_objectsUnderPointer = new List<GameObject>();
			}
			return _objectsUnderPointer;
		}

		public List<GameObject> GetObjectsUnderScreenPos(Vector2 screenPos, Camera eventCamera = null)
		{
			if (eventCamera == null)
			{
				eventCamera = _myCanvas.worldCamera;
			}
			return GetObjectsHitByRay(eventCamera.ScreenPointToRay(screenPos));
		}

		public List<GameObject> GetObjectsHitByRay(Ray ray)
		{
			List<GameObject> list = new List<GameObject>();
			if (!GetScreenSpacePointByRay(ray, out var oPositionOnCanvas))
			{
				return list;
			}
			List<Graphic> list2 = new List<Graphic>();
			IList<Graphic> graphicsForCanvas = GraphicRegistry.GetGraphicsForCanvas(_myCanvas);
			for (int i = 0; i < graphicsForCanvas.Count; i++)
			{
				Graphic graphic = graphicsForCanvas[i];
				if (graphic.depth != -1 && graphic.raycastTarget && RectTransformUtility.RectangleContainsScreenPoint(graphic.rectTransform, oPositionOnCanvas, eventCamera) && graphic.Raycast(oPositionOnCanvas, eventCamera))
				{
					list2.Add(graphic);
				}
			}
			list2.Sort((Graphic g1, Graphic g2) => g2.depth.CompareTo(g1.depth));
			for (int num = 0; num < list2.Count; num++)
			{
				list.Add(list2[num].gameObject);
			}
			list2.Clear();
			return list;
		}

		public void Click()
		{
			for (int i = 0; i < GetObjectsUnderPointer().Count; i++)
			{
				if ((bool)GetObjectsUnderPointer()[i].GetComponent<Slider>())
				{
					Slider component = GetObjectsUnderPointer()[i].GetComponent<Slider>();
					RectTransformUtility.ScreenPointToLocalPointInRectangle(component.handleRect.parent as RectTransform, _lastFrameEventData.position, _myCanvas.worldCamera, out var localPoint);
					localPoint -= component.handleRect.parent.GetComponent<RectTransform>().rect.position;
					if (component.direction == Slider.Direction.LeftToRight || component.direction == Slider.Direction.RightToLeft)
					{
						component.normalizedValue = localPoint.x / (component.handleRect.parent as RectTransform).rect.width;
					}
					else
					{
						component.normalizedValue = localPoint.y / (component.handleRect.parent as RectTransform).rect.height;
					}
					GetObjectsUnderPointer()[i].GetComponent<Slider>().fillRect.GetComponent<Graphic>().SetAllDirty();
				}
				else
				{
					ExecuteEvents.Execute(GetObjectsUnderPointer()[i], _lastFrameEventData, ExecuteEvents.pointerDownHandler);
					ExecuteEvents.Execute(GetObjectsUnderPointer()[i], _lastFrameEventData, ExecuteEvents.pointerClickHandler);
					ExecuteEvents.Execute(GetObjectsUnderPointer()[i], _lastFrameEventData, ExecuteEvents.pointerUpHandler);
				}
			}
		}

		private void ModifyQuad(List<Vector3> verts, int vertexIndex, Vector2 requiredSize)
		{
			List<Vector3> list = new List<Vector3>();
			for (int i = 0; i < 4; i++)
			{
				list.Add(verts[vertexIndex + i]);
			}
			Vector3 vector = list[2] - list[1];
			Vector3 vector2 = list[1] - list[0];
			int num = Mathf.CeilToInt(vector.magnitude * (1f / Mathf.Max(1f, requiredSize.x)));
			int num2 = Mathf.CeilToInt(vector2.magnitude * (1f / Mathf.Max(1f, requiredSize.y)));
			float y = 0f;
			for (int j = 0; j < num2; j++)
			{
				float num3 = ((float)j + 1f) / (float)num2;
				float x = 0f;
				for (int k = 0; k < num; k++)
				{
					float num4 = ((float)k + 1f) / (float)num;
					verts.Add(TesselateQuad(list, x, y));
					verts.Add(TesselateQuad(list, x, num3));
					verts.Add(TesselateQuad(list, num4, num3));
					verts.Add(TesselateQuad(list, num4, y));
					x = num4;
				}
				y = num3;
			}
		}

		private Vector3 TesselateQuad(List<Vector3> quad, float x, float y)
		{
			Vector3 zero = Vector3.zero;
			List<float> list = new List<float>
			{
				(1f - x) * (1f - y),
				(1f - x) * y,
				x * y,
				x * (1f - y)
			};
			for (int i = 0; i < 4; i++)
			{
				zero += quad[i] * list[i];
			}
			return zero;
		}
	}
}
