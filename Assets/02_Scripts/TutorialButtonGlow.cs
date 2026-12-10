using System.Collections.Generic;
using System;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class TutorialButtonGlow : MonoBehaviour, IPointerEnterHandler, IEventSystemHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
{
	public Image glowImage;

	[Min(0.5f)]
	public float pulsePeriod = 1.6f;

	[Range(0f, 1f)]
	public float minimumStrength = 0.35f;

	[Range(0f, 1f)]
	public float maximumStrength = 1f;

	private Material originalMaterial;

	private Material runtimeMaterial;

	private float startTime;

	private float resumeAt;

	private bool wasSuppressed;

	private Button button;

	private XRBaseInteractable xrInteractable;

	private AudioClip promptClip;

	private AudioSource promptSource;

	private float promptVolume;

	private bool applicationPaused;

	private float[] promptEnvelope;

	private const float EnvelopeStep = 0.01f;

	private readonly HashSet<int> hoveringPointers = new HashSet<int>();

	private readonly HashSet<int> pressedPointers = new HashSet<int>();

	private static readonly int Strength = Shader.PropertyToID("_GlowStrength");

	private static readonly int ButtonSize = Shader.PropertyToID("_ButtonSize");

	public static float EvaluatePulse(float elapsed, float period, float minimum, float maximum)
	{
		float t = 0.5f + 0.5f * Mathf.Cos(elapsed * MathF.PI * 2f / Mathf.Max(0.5f, period));
		return Mathf.Lerp(minimum, maximum, t);
	}

	private void OnEnable()
	{
		button = GetComponent<Button>();
		xrInteractable = GetComponent<XRBaseInteractable>();
		ResetInteraction();
		if (Application.isPlaying && (bool)glowImage && (bool)glowImage.material)
		{
			originalMaterial = glowImage.material;
			runtimeMaterial = new Material(originalMaterial)
			{
				name = originalMaterial.name + " (Runtime)"
			};
			glowImage.material = runtimeMaterial;
			startTime = Time.unscaledTime;
			EnsurePromptSource();
			Update();
		}
	}

	private void Update()
	{
		if (!runtimeMaterial)
		{
			return;
		}
		float num = EvaluateStrength(Time.unscaledTime);
		if ((bool)promptSource)
		{
			if (num <= 0f)
			{
				if (promptSource.isPlaying)
				{
					promptSource.Stop();
				}
			}
			else
			{
				if (!promptSource.isPlaying)
				{
					promptSource.Play();
				}
				num = SampleEnvelope(promptEnvelope, (float)promptSource.timeSamples / (float)promptClip.frequency) * maximumStrength;
			}
		}
		runtimeMaterial.SetFloat(Strength, num);
		Vector2 size = ((RectTransform)transform).rect.size;
		runtimeMaterial.SetVector(ButtonSize, new Vector4(size.x, size.y, 0f, 0f));
	}

	private float EvaluateStrength(float now)
	{
		bool flag = hoveringPointers.Count > 0 || pressedPointers.Count > 0 || ((bool)xrInteractable && xrInteractable.isActiveAndEnabled && (xrInteractable.isHovered || xrInteractable.isSelected));
		if ((applicationPaused | flag) || ((bool)button && (!button.isActiveAndEnabled || !button.IsInteractable())))
		{
			wasSuppressed = true;
			return 0f;
		}
		if (wasSuppressed)
		{
			resumeAt = Mathf.Max(resumeAt, now + 0.35f);
			startTime = resumeAt + pulsePeriod * 0.5f;
			wasSuppressed = false;
		}
		if (now < resumeAt)
		{
			return 0f;
		}
		return EvaluatePulse(now - startTime, pulsePeriod, minimumStrength, maximumStrength);
	}

	public void ConfigurePrompt(AudioClip clip, float volume)
	{
		if (clip != promptClip || promptEnvelope == null)
		{
			promptEnvelope = null;
			if ((bool)clip && clip.LoadAudioData())
			{
				float[] array = new float[clip.samples * clip.channels];
				if (clip.GetData(array, 0))
				{
					promptEnvelope = BuildEnvelope(array, clip.channels, clip.frequency);
				}
			}
		}
		promptClip = clip;
		promptVolume = Mathf.Clamp01(volume);
		EnsurePromptSource();
		Update();
	}

	public static float[] BuildEnvelope(float[] samples, int channels, int frequency)
	{
		int num = Mathf.Max(1, Mathf.RoundToInt((float)frequency * 0.01f)) * channels;
		float[] array = new float[Mathf.CeilToInt((float)samples.Length / (float)num)];
		float num2 = 0f;
		for (int i = 0; i < array.Length; i++)
		{
			int num3 = i * num;
			int num4 = Mathf.Min(samples.Length, num3 + num);
			double num5 = 0.0;
			for (int j = num3; j < num4; j++)
			{
				num5 += (double)(samples[j] * samples[j]);
			}
			array[i] = Mathf.Sqrt((float)(num5 / (double)(num4 - num3)));
			num2 = Mathf.Max(num2, array[i]);
		}
		if (num2 < 0.0001f)
		{
			return array;
		}
		for (int k = 0; k < array.Length; k++)
		{
			float t = Mathf.InverseLerp(0.035f, 1f, array[k] / num2);
			array[k] = Mathf.SmoothStep(0f, 1f, t);
		}
		return array;
	}

	public static float SampleEnvelope(float[] envelope, float seconds)
	{
		if (envelope == null || envelope.Length == 0)
		{
			return 0f;
		}
		float num = Mathf.Clamp(seconds / 0.01f, 0f, envelope.Length - 1);
		int num2 = Mathf.FloorToInt(num);
		return Mathf.Lerp(envelope[num2], envelope[Mathf.Min(num2 + 1, envelope.Length - 1)], num - (float)num2);
	}

	private void EnsurePromptSource()
	{
		if (!Application.isPlaying || !isActiveAndEnabled || !promptClip)
		{
			return;
		}
		if (!promptSource)
		{
			GameObject gameObject = new GameObject("Tutorial Prompt Audio (Runtime)");
			gameObject.transform.SetParent(transform, worldPositionStays: false);
			promptSource = gameObject.AddComponent<AudioSource>();
			promptSource.playOnAwake = false;
			promptSource.loop = true;
			promptSource.spatialBlend = 1f;
			promptSource.rolloffMode = AudioRolloffMode.Linear;
			promptSource.minDistance = 1.5f;
			promptSource.maxDistance = 8f;
			if (transform is RectTransform rectTransform)
			{
				gameObject.transform.position = rectTransform.TransformPoint(rectTransform.rect.center);
			}
			promptSource.spatialize = false;
			promptSource.dopplerLevel = 0f;
			promptSource.bypassReverbZones = true;
		}
		if (promptSource.clip != promptClip)
		{
			promptSource.Stop();
			promptSource.clip = promptClip;
		}
		promptSource.volume = promptVolume;
	}

	private void OnApplicationPause(bool paused)
	{
		applicationPaused = paused;
		Update();
	}

	public void NotifyAcceptedClick()
	{
		resumeAt = Time.unscaledTime + 0.45f;
		startTime = resumeAt + pulsePeriod * 0.5f;
		Update();
	}

	public void OnPointerEnter(PointerEventData eventData)
	{
		hoveringPointers.Add(eventData.pointerId);
		Update();
	}

	public void OnPointerExit(PointerEventData eventData)
	{
		hoveringPointers.Remove(eventData.pointerId);
		Update();
	}

	public void OnPointerDown(PointerEventData eventData)
	{
		if (eventData.button == PointerEventData.InputButton.Left)
		{
			pressedPointers.Add(eventData.pointerId);
			Update();
		}
	}

	public void OnPointerUp(PointerEventData eventData)
	{
		if (eventData.button == PointerEventData.InputButton.Left)
		{
			pressedPointers.Remove(eventData.pointerId);
			Update();
		}
	}

	private void ResetInteraction()
	{
		hoveringPointers.Clear();
		pressedPointers.Clear();
		resumeAt = 0f;
		wasSuppressed = false;
	}

	private void OnDisable()
	{
		ResetInteraction();
		if ((bool)promptSource)
		{
			promptSource.Stop();
			UnityEngine.Object.Destroy(promptSource.gameObject);
			promptSource = null;
		}
		if ((bool)glowImage && (bool)runtimeMaterial)
		{
			glowImage.material = originalMaterial;
		}
		if ((bool)runtimeMaterial)
		{
			UnityEngine.Object.Destroy(runtimeMaterial);
		}
		runtimeMaterial = null;
	}
}
