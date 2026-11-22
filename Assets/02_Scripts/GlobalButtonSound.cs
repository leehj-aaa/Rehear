using System.Collections.Generic;
using System.Collections;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine;

public class GlobalButtonSound : MonoBehaviour
{
	[SerializeField]
	private AudioClip clickSound;

	[SerializeField]
	[Range(0f, 1f)]
	private float volume = 0.7f;

	private AudioSource audioSource;

	private readonly HashSet<int> registeredObjects = new HashSet<int>();

	private float lastPlayTime = -1f;

	private const float DuplicateBlockTime = 0.05f;

	public static GlobalButtonSound Instance { get; private set; }

	internal static void EnsureInitialized(AudioClip clip)
	{
		if (!Instance && (bool)clip)
		{
			new GameObject("Global Button Sound").AddComponent<GlobalButtonSound>().clickSound = clip;
		}
	}

	private void Awake()
	{
		if (Instance != null && Instance != this)
		{
			Object.Destroy(gameObject);
			return;
		}
		Instance = this;
		Object.DontDestroyOnLoad(gameObject);
		audioSource = gameObject.AddComponent<AudioSource>();
		audioSource.playOnAwake = false;
		audioSource.loop = false;
		audioSource.spatialBlend = 1f;
		audioSource.dopplerLevel = 0f;
		audioSource.rolloffMode = AudioRolloffMode.Linear;
		audioSource.minDistance = 1.5f;
		audioSource.maxDistance = 8f;
		SceneManager.sceneLoaded += OnSceneLoaded;
	}

	private void Start()
	{
		RegisterAllButtons();
	}

	private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
	{
		registeredObjects.Clear();
		StartCoroutine(RegisterAfterSceneLoaded());
	}

	private IEnumerator RegisterAfterSceneLoaded()
	{
		yield return null;
		RegisterAllButtons();
	}

	private void RegisterAllButtons()
	{
		Button[] array = Object.FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None);
		Button[] array2 = array;
		foreach (Button button in array2)
		{
			int instanceID = button.GetInstanceID();
			if (registeredObjects.Add(instanceID))
			{
				button.onClick.AddListener(() =>
				{
					PlayClickSound(button.transform);
				});
			}
		}
		XRSimpleInteractable[] array3 = Object.FindObjectsByType<XRSimpleInteractable>(FindObjectsInactive.Include, FindObjectsSortMode.None);
		XRSimpleInteractable[] array4 = array3;
		foreach (XRSimpleInteractable xrButton in array4)
		{
			int instanceID2 = xrButton.GetInstanceID();
			if (registeredObjects.Add(instanceID2))
			{
				xrButton.selectEntered.AddListener((SelectEnterEventArgs _) =>
				{
					PlayClickSound(xrButton.transform);
				});
			}
		}
	}

	public void PlayClickSound()
	{
		PlayClickSound(null);
	}

	public void PlayClickSound(Transform origin)
	{
		if ((bool)origin)
		{
			if (origin is RectTransform rectTransform)
			{
				Canvas componentInParent = rectTransform.GetComponentInParent<Canvas>();
				if ((object)componentInParent != null && componentInParent.renderMode != RenderMode.WorldSpace)
				{
					goto IL_0033;
				}
			}
			PlayClickAt((origin is RectTransform rectTransform2) ? rectTransform2.TransformPoint(rectTransform2.rect.center) : origin.position);
			return;
		}
		goto IL_0033;
		IL_0033:
		AudioListener audioListener = Object.FindFirstObjectByType<AudioListener>();
		if ((bool)audioListener)
		{
			PlayClickAt(audioListener.transform.position + audioListener.transform.forward);
		}
	}

	private void PlayClickAt(Vector3 position)
	{
		if (!(clickSound == null) && !(audioSource == null) && !(Time.unscaledTime - lastPlayTime < 0.05f))
		{
			lastPlayTime = Time.unscaledTime;
			audioSource.transform.position = position;
			audioSource.PlayOneShot(clickSound, volume);
		}
	}

	private void OnDestroy()
	{
		if (Instance == this)
		{
			SceneManager.sceneLoaded -= OnSceneLoaded;
		}
	}
}
