using System.Collections.Generic;
using System;
using UnityEngine.Rendering;
using UnityEngine.XR;
using UnityEngine;

public sealed class Quest3TutorialControllerVisual : MonoBehaviour
{
	public enum Cue
	{
		Hidden,
		Idle,
		Trigger,
		StickHorizontal,
		StickVertical,
		Grip,
		LaserButtonB
	}

	private static readonly int TriggerParameter = Animator.StringToHash("Trigger");

	private static readonly int GripParameter = Animator.StringToHash("Grip");

	private static readonly int JoyXParameter = Animator.StringToHash("Joy X");

	private static readonly int JoyYParameter = Animator.StringToHash("Joy Y");

	[SerializeField]
	private GameObject controllerModelPrefab;

	[SerializeField]
	private RuntimeAnimatorController controllerAnimator;

	[Header("Tracked right hand grip pose, not camera or ray aim")]
	[SerializeField]
	private Transform rightHandTarget;

	[SerializeField]
	private Renderer[] originalControllerRenderers;

	[SerializeField]
	private Vector3 gripPoseOffset;

	[SerializeField]
	private Vector3 gripPoseEuler;

	[Header("Button highlights")]
	[SerializeField]
	private Mesh triggerHighlight;

	[SerializeField]
	private Mesh stickHighlight;

	[SerializeField]
	private Mesh gripHighlight;

	[SerializeField]
	private Material highlightMaterial;

	[SerializeField]
	[Min(0.2f)]
	private float cycleDuration = 1.35f;

	private Transform visualRoot;

	private Animator animator;

	private SkinnedMeshRenderer bodySurface;

	private Mesh runtimeSurfaceMesh;

	private Material originalSurfaceMaterial;

	private Material runtimeHighlight;

	private bool[] previousForceOff;

	private bool suppressingOriginal;

	private Cue currentCue = Cue.Hidden;

	private float cueStartedAt;

	private bool pulsePaused;

	private bool untrackedEditorPreview;

	private void Awake()
	{
		BuildVisual();
		ApplyVisibility();
	}

	private void OnEnable()
	{
		ApplyVisibility();
	}

	private void OnDisable()
	{
		if ((bool)visualRoot)
		{
			visualRoot.gameObject.SetActive(value: false);
		}
		RestoreOriginal();
	}

	private void OnDestroy()
	{
		RestoreOriginal();
		if ((bool)visualRoot)
		{
			UnityEngine.Object.Destroy(visualRoot.gameObject);
		}
		if ((bool)runtimeHighlight)
		{
			UnityEngine.Object.Destroy(runtimeHighlight);
		}
		if ((bool)runtimeSurfaceMesh)
		{
			UnityEngine.Object.Destroy(runtimeSurfaceMesh);
		}
	}

	private void LateUpdate()
	{
		ApplyVisibility();
		if ((bool)visualRoot && visualRoot.gameObject.activeSelf)
		{
			AnimateCue(Mathf.Repeat((Time.unscaledTime - cueStartedAt) / Mathf.Max(0.2f, cycleDuration), 1f));
		}
	}

	public void Show(Cue cue)
	{
		if (!visualRoot)
		{
			BuildVisual();
		}
		currentCue = cue;
		pulsePaused = false;
		cueStartedAt = Time.unscaledTime;
		if ((bool)bodySurface)
		{
			int num;
			switch (cue)
			{
			default:
				num = -1;
				break;
			case Cue.LaserButtonB:
				num = 4;
				break;
			case Cue.StickHorizontal:
			case Cue.StickVertical:
				num = 2;
				break;
			case Cue.Grip:
				num = 3;
				break;
			case Cue.Trigger:
				num = 1;
				break;
			}
			int num2 = num;
			Material[] array = new Material[runtimeSurfaceMesh.subMeshCount];
			for (int i = 0; i < array.Length; i++)
			{
				array[i] = ((i == num2) ? runtimeHighlight : originalSurfaceMaterial);
			}
			bodySurface.sharedMaterials = array;
		}
		ApplyVisibility();
		if ((bool)animator && animator.isActiveAndEnabled && (bool)animator.runtimeAnimatorController)
		{
			if (!animator.isInitialized)
			{
				animator.Rebind();
				animator.Update(0f);
			}
			ResetAnimatorParameters();
		}
		RefreshUntrackedEditorPreview();
	}

	public void SetPulsePaused(bool paused)
	{
		if (pulsePaused != paused)
		{
			pulsePaused = paused;
			if (!paused)
			{
				cueStartedAt = Time.unscaledTime;
			}
			if (paused)
			{
				ResetAnimatorParameters();
			}
			if ((bool)visualRoot && visualRoot.gameObject.activeSelf)
			{
				AnimateCue(0f);
			}
		}
	}

	private void BuildVisual()
	{
		if ((bool)visualRoot || !controllerModelPrefab || !rightHandTarget)
		{
			return;
		}
		visualRoot = new GameObject("Right Hand Tutorial Overlay").transform;
		visualRoot.SetParent(rightHandTarget, worldPositionStays: false);
		visualRoot.SetLocalPositionAndRotation(gripPoseOffset, Quaternion.Euler(gripPoseEuler));
		GameObject gameObject = UnityEngine.Object.Instantiate(controllerModelPrefab, visualRoot);
		gameObject.name = "Meta Quest Touch Plus Right Demonstration";
		gameObject.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
		gameObject.transform.localScale = controllerModelPrefab.transform.localScale;
		animator = gameObject.GetComponentInChildren<Animator>(includeInactive: true);
		if ((bool)animator)
		{
			animator.runtimeAnimatorController = controllerAnimator;
			animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
			animator.updateMode = AnimatorUpdateMode.UnscaledTime;
			if (animator.isActiveAndEnabled && (bool)animator.runtimeAnimatorController)
			{
				animator.Rebind();
				animator.Update(0f);
			}
		}
		Renderer[] componentsInChildren = gameObject.GetComponentsInChildren<Renderer>(includeInactive: true);
		foreach (Renderer renderer in componentsInChildren)
		{
			renderer.shadowCastingMode = ShadowCastingMode.Off;
			renderer.receiveShadows = false;
			if (renderer.name.Contains("batteryIndicator"))
			{
				renderer.gameObject.SetActive(value: false);
			}
		}
		SkinnedMeshRenderer skinnedMeshRenderer = gameObject.transform.Find("oculus_controller_r_MeshX")?.GetComponent<SkinnedMeshRenderer>();
		if (!skinnedMeshRenderer || !triggerHighlight || !stickHighlight || !gripHighlight)
		{
			return;
		}
		bodySurface = skinnedMeshRenderer;
		originalSurfaceMaterial = skinnedMeshRenderer.sharedMaterial;
		HashSet<(int, int, int)> hashSet = new HashSet<(int, int, int)>();
		int[][] array = new int[4][]
		{
			triggerHighlight.triangles,
			stickHighlight.triangles,
			gripHighlight.triangles,
			GetButtonTriangles(skinnedMeshRenderer, "b_button_b")
		};
		int[][] array2 = array;
		foreach (int[] array3 in array2)
		{
			for (int k = 0; k < array3.Length; k += 3)
			{
				hashSet.Add((array3[k], array3[k + 1], array3[k + 2]));
			}
		}
		List<int> list = new List<int>();
		Mesh sharedMesh = skinnedMeshRenderer.sharedMesh;
		int[] triangles = sharedMesh.triangles;
		for (int l = 0; l < triangles.Length; l += 3)
		{
			if (!hashSet.Contains((triangles[l], triangles[l + 1], triangles[l + 2])))
			{
				list.Add(triangles[l]);
				list.Add(triangles[l + 1]);
				list.Add(triangles[l + 2]);
			}
		}
		runtimeSurfaceMesh = UnityEngine.Object.Instantiate(sharedMesh);
		runtimeSurfaceMesh.name = "Controller Native Button Surfaces";
		runtimeSurfaceMesh.subMeshCount = array.Length + 1;
		runtimeSurfaceMesh.SetTriangles(list, 0);
		for (int m = 0; m < array.Length; m++)
		{
			runtimeSurfaceMesh.SetTriangles(array[m], m + 1);
		}
		skinnedMeshRenderer.sharedMesh = runtimeSurfaceMesh;
		skinnedMeshRenderer.updateWhenOffscreen = true;
		runtimeHighlight = new Material(highlightMaterial)
		{
			name = "Controller Blue Emissive Button"
		};
		if (originalSurfaceMaterial.HasProperty("_BaseMap"))
		{
			runtimeHighlight.SetTexture("_BaseMap", originalSurfaceMaterial.GetTexture("_BaseMap"));
			runtimeHighlight.SetTextureScale("_BaseMap", originalSurfaceMaterial.GetTextureScale("_BaseMap"));
			runtimeHighlight.SetTextureOffset("_BaseMap", originalSurfaceMaterial.GetTextureOffset("_BaseMap"));
		}
		runtimeHighlight.SetFloat("_Smoothness", 0.32f);
		runtimeHighlight.SetColor("_BaseColor", new Color(0.025f, 0.1f, 0.32f));
		runtimeHighlight.SetColor("_EmissionColor", new Color(0.005f, 0.2f, 1f) * 1.2f);
		skinnedMeshRenderer.sharedMaterials = Array.ConvertAll(new int[array.Length + 1], (int _) => originalSurfaceMaterial);
	}

	private static int[] GetButtonTriangles(SkinnedMeshRenderer body, string boneName)
	{
		int bone = Array.FindIndex(body.bones, (Transform transform) => (bool)transform && transform.name == boneName);
		if (bone < 0)
		{
			return Array.Empty<int>();
		}
		Mesh sharedMesh = body.sharedMesh;
		BoneWeight[] weights = sharedMesh.boneWeights;
		int[] triangles = sharedMesh.triangles;
		List<int> list = new List<int>();
		for (int num = 0; num < triangles.Length; num += 3)
		{
			if (Belongs(triangles[num]) && Belongs(triangles[num + 1]) && Belongs(triangles[num + 2]))
			{
				list.Add(triangles[num]);
				list.Add(triangles[num + 1]);
				list.Add(triangles[num + 2]);
			}
		}
		return list.ToArray();
		bool Belongs(int vertex)
		{
			BoneWeight boneWeight = weights[vertex];
			return ((boneWeight.boneIndex0 == bone) ? boneWeight.weight0 : 0f) + ((boneWeight.boneIndex1 == bone) ? boneWeight.weight1 : 0f) + ((boneWeight.boneIndex2 == bone) ? boneWeight.weight2 : 0f) + ((boneWeight.boneIndex3 == bone) ? boneWeight.weight3 : 0f) > 0.5f;
		}
	}

	private void AnimateCue(float phase)
	{
		float num = (pulsePaused ? 0.65f : TutorialPulse(phase));
		float value = (pulsePaused ? 0f : num);
		if ((bool)animator && animator.isActiveAndEnabled && animator.isInitialized)
		{
			switch (currentCue)
			{
			case Cue.Trigger:
				animator.SetFloat(TriggerParameter, value);
				break;
			case Cue.Grip:
				animator.SetFloat(GripParameter, value);
				break;
			case Cue.StickHorizontal:
				animator.SetFloat(JoyXParameter, pulsePaused ? 0f : Mathf.Sin(phase * MathF.PI * 2f));
				break;
			case Cue.StickVertical:
				animator.SetFloat(JoyYParameter, pulsePaused ? 0f : Mathf.Sin(phase * MathF.PI * 2f));
				break;
			}
		}
		if ((bool)runtimeHighlight)
		{
			runtimeHighlight.SetColor("_BaseColor", Color.Lerp(new Color(0.025f, 0.1f, 0.32f), new Color(0.04f, 0.18f, 0.48f), num));
			runtimeHighlight.SetColor("_EmissionColor", new Color(0.005f, 0.2f, 1f) * Mathf.Lerp(1.2f, 3.2f, num));
		}
	}

	private static float TutorialPulse(float phase)
	{
		if (phase < 0.15f || phase > 0.85f)
		{
			return 0f;
		}
		return Mathf.SmoothStep(0f, 1f, (phase <= 0.5f) ? Mathf.InverseLerp(0.15f, 0.5f, phase) : Mathf.InverseLerp(0.85f, 0.5f, phase));
	}

	private void ResetAnimatorParameters()
	{
		if ((bool)animator && animator.isActiveAndEnabled && animator.isInitialized)
		{
			animator.SetFloat(TriggerParameter, 0f);
			animator.SetFloat(GripParameter, 0f);
			animator.SetFloat(JoyXParameter, 0f);
			animator.SetFloat(JoyYParameter, 0f);
		}
	}

	private void ApplyVisibility()
	{
		bool flag = true;
		if (XRSettings.enabled)
		{
			InputDevice deviceAtXRNode = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
			bool value = default;
			flag = (deviceAtXRNode.isValid && deviceAtXRNode.TryGetFeatureValue(CommonUsages.isTracked, out value)) & value;
		}
		bool flag2 = (isActiveAndEnabled && currentCue != Cue.Hidden && (bool)rightHandTarget && rightHandTarget.gameObject.activeInHierarchy) & flag;
		if (untrackedEditorPreview)
		{
			flag2 = currentCue != Cue.Hidden && (bool)rightHandTarget;
		}
		if ((bool)visualRoot)
		{
			visualRoot.gameObject.SetActive(flag2);
		}
		if (flag2 && (bool)visualRoot && !suppressingOriginal)
		{
			previousForceOff = new bool[originalControllerRenderers?.Length ?? 0];
			for (int i = 0; i < previousForceOff.Length; i++)
			{
				Renderer renderer = originalControllerRenderers[i];
				if ((bool)renderer)
				{
					previousForceOff[i] = renderer.forceRenderingOff;
					renderer.forceRenderingOff = true;
				}
			}
			suppressingOriginal = true;
		}
		else if (!flag2)
		{
			RestoreOriginal();
		}
	}

	private void RestoreOriginal()
	{
		if (!suppressingOriginal)
		{
			return;
		}
		for (int i = 0; i < previousForceOff.Length; i++)
		{
			if ((bool)originalControllerRenderers[i])
			{
				originalControllerRenderers[i].forceRenderingOff = previousForceOff[i];
			}
		}
		suppressingOriginal = false;
	}

	public void RefreshUntrackedEditorPreview()
	{
		if (!Application.isPlaying || !rightHandTarget)
		{
			return;
		}
		bool flag = currentCue != Cue.Hidden && !XRSettings.enabled && !XRSettings.isDeviceActive && !rightHandTarget.gameObject.activeInHierarchy;
		if (!visualRoot)
		{
			BuildVisual();
		}
		if (!visualRoot)
		{
			return;
		}
		untrackedEditorPreview = flag;
		if (flag)
		{
			if ((bool)visualRoot.parent)
			{
				visualRoot.SetParent(null, worldPositionStays: false);
			}
			visualRoot.SetPositionAndRotation(rightHandTarget.TransformPoint(gripPoseOffset), rightHandTarget.rotation * Quaternion.Euler(gripPoseEuler));
			visualRoot.localScale = rightHandTarget.lossyScale;
		}
		else if (visualRoot.parent != rightHandTarget)
		{
			visualRoot.SetParent(rightHandTarget, worldPositionStays: false);
			visualRoot.SetLocalPositionAndRotation(gripPoseOffset, Quaternion.Euler(gripPoseEuler));
			visualRoot.localScale = Vector3.one;
		}
		ApplyVisibility();
		if (flag && visualRoot.gameObject.activeSelf)
		{
			AnimateCue(Mathf.Repeat((Time.unscaledTime - cueStartedAt) / Mathf.Max(0.2f, cycleDuration), 1f));
		}
	}

	public void PreviewInScene(Cue cue)
	{
		if (Application.isPlaying)
		{
			return;
		}
		BuildVisual();
		if ((bool)visualRoot)
		{
			Transform[] componentsInChildren = visualRoot.GetComponentsInChildren<Transform>(includeInactive: true);
			foreach (Transform transform in componentsInChildren)
			{
				transform.gameObject.hideFlags = HideFlags.HideAndDontSave;
			}
			Show(cue);
		}
	}

	public void UpdateScenePreview(float phase, float delta)
	{
		if (!Application.isPlaying && (bool)visualRoot)
		{
			ApplyVisibility();
			AnimateCue(phase);
			if ((bool)animator && animator.isActiveAndEnabled)
			{
				animator.Update(delta);
			}
		}
	}

	public void EndScenePreview()
	{
		if (!Application.isPlaying)
		{
			RestoreOriginal();
			if ((bool)visualRoot)
			{
				UnityEngine.Object.DestroyImmediate(visualRoot.gameObject);
			}
			if ((bool)runtimeHighlight)
			{
				UnityEngine.Object.DestroyImmediate(runtimeHighlight);
			}
			if ((bool)runtimeSurfaceMesh)
			{
				UnityEngine.Object.DestroyImmediate(runtimeSurfaceMesh);
			}
			visualRoot = null;
			runtimeHighlight = null;
			runtimeSurfaceMesh = null;
			bodySurface = null;
			animator = null;
			currentCue = Cue.Hidden;
		}
	}
}
