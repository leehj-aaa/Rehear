using System.Collections.Generic;
using System;
using UnityEngine;

[DefaultExecutionOrder(10000)]
public sealed class AudienceQuestionSpeaker : MonoBehaviour
{
	private sealed class MouthShape
	{
		public SkinnedMeshRenderer mesh;

		public int index;

		public string name;

		public float original;

		public float weight;
	}

	private AudioSource voice;

	private OVRLipSyncContext lipsync;

	private bool driving;

	private bool drivingVisemes;

	private bool measureVoice;

	private bool measureStereo;

	private float[] voiceSamples;

	private float[] listenerSamples;

	private readonly List<MouthShape> shapes = new List<MouthShape>();

	private bool speechPaused;

	public AudioSource Voice => voice;

	internal float OutputPeak { get; private set; }

	internal float ListenerPeak { get; private set; }

	public bool IsSpeaking => driving && (speechPaused || ((bool)voice && voice.isPlaying));

	public void SetPaused(bool paused)
	{
		if (driving && speechPaused != paused)
		{
			speechPaused = paused;
			if (paused)
			{
				voice.Pause();
			}
			else
			{
				voice.UnPause();
			}
		}
	}

	private void Initialize()
	{
		if ((bool)voice)
		{
			return;
		}
		Transform parent = base.transform;
		Transform[] componentsInChildren = GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform in componentsInChildren)
		{
			if (transform.name.Equals("head", StringComparison.OrdinalIgnoreCase))
			{
				parent = transform;
				break;
			}
		}
		GameObject gameObject = new GameObject("Question Voice");
		gameObject.SetActive(value: false);
		gameObject.transform.SetParent(parent, worldPositionStays: false);
		voice = gameObject.AddComponent<AudioSource>();
		voice.playOnAwake = false;
		voice.loop = false;
		voice.spatialBlend = 1f;
		voice.spread = 0f;
		voice.dopplerLevel = 0f;
		voice.rolloffMode = AudioRolloffMode.Linear;
		voice.minDistance = 2.5f;
		voice.maxDistance = 14f;
		voice.bypassReverbZones = true;
		lipsync = gameObject.AddComponent<OVRLipSyncContext>();
		lipsync.audioSource = voice;
		lipsync.audioLoopback = true;
		lipsync.enableAcceleration = false;
		gameObject.SetActive(value: true);
		SkinnedMeshRenderer[] componentsInChildren2 = GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true);
		foreach (SkinnedMeshRenderer skinnedMeshRenderer in componentsInChildren2)
		{
			if (!skinnedMeshRenderer.sharedMesh)
			{
				continue;
			}
			for (int k = 0; k < skinnedMeshRenderer.sharedMesh.blendShapeCount; k++)
			{
				string text = skinnedMeshRenderer.sharedMesh.GetBlendShapeName(k).ToLowerInvariant();
				string[] array = new string[6] { "jawopen", "mouthfunnel", "mouthpucker", "mouthclose", "mouthstretchleft", "mouthstretchright" };
				foreach (string value in array)
				{
					if (text.EndsWith(value, StringComparison.Ordinal))
					{
						shapes.Add(new MouthShape
						{
							mesh = skinnedMeshRenderer,
							index = k,
							name = value
						});
					}
				}
			}
		}
	}

	public bool Play(AudioClip clip)
	{
		return Play(clip, liveReply: false);
	}

	internal bool PlayLiveReply(AudioClip clip)
	{
		return Play(clip, liveReply: true);
	}

	internal void PrepareLiveReply()
	{
		Initialize();
	}

	private bool Play(AudioClip clip, bool liveReply)
	{
		if (!clip || !isActiveAndEnabled)
		{
			return false;
		}
		Initialize();
		StopSpeech();
		drivingVisemes = lipsync.Context != 0 && shapes.Count > 0;
		if (!liveReply && !drivingVisemes)
		{
			return false;
		}
		if (drivingVisemes)
		{
			foreach (MouthShape shape in shapes)
			{
				shape.original = shape.mesh.GetBlendShapeWeight(shape.index);
				shape.weight = 0f;
			}
			lipsync.ResetContext();
		}
		lipsync.audioLoopback = true;
		lipsync.skipAudioSource = liveReply;
		measureVoice = liveReply;
		OutputPeak = 0f;
		ListenerPeak = 0f;
		if (measureVoice)
		{
			measureStereo = AudioSettings.GetConfiguration().speakerMode == AudioSpeakerMode.Stereo;
			AudioSettings.GetDSPBufferSize(out var bufferLength, out var _);
			if (bufferLength > 0)
			{
				float[] array = voiceSamples;
				if (array == null || array.Length != bufferLength)
				{
					voiceSamples = new float[bufferLength];
					listenerSamples = new float[bufferLength];
				}
			}
		}
		voice.volume = 1f;
		voice.mute = false;
		voice.spatialBlend = (liveReply ? 0.7f : 1f);
		voice.priority = (liveReply ? 24 : 128);
		voice.minDistance = (liveReply ? 8f : 2.5f);
		voice.maxDistance = (liveReply ? 24f : 14f);
		driving = true;
		voice.clip = clip;
		voice.Play();
		return true;
	}

	private void LateUpdate()
	{
		if (!driving || speechPaused || AudioListener.pause)
		{
			return;
		}
		if (!IsSpeaking)
		{
			StopSpeech();
			return;
		}
		if (measureVoice && voiceSamples != null)
		{
			voice.GetOutputData(voiceSamples, 0);
			float[] array = voiceSamples;
			foreach (float f in array)
			{
				OutputPeak = Mathf.Max(OutputPeak, Mathf.Abs(f));
			}
			if (AudioListener.volume > 0.001f)
			{
				MeasureListenerChannel(0);
				if (measureStereo)
				{
					MeasureListenerChannel(1);
				}
			}
			if (drivingVisemes)
			{
				lipsync.ProcessAudioSamplesRaw(voiceSamples, 1);
			}
		}
		if (!drivingVisemes)
		{
			return;
		}
		lock (lipsync)
		{
			ApplyVisemes(lipsync.GetCurrentPhonemeFrame().Visemes, Time.unscaledDeltaTime);
		}
	}

	private void MeasureListenerChannel(int channel)
	{
		AudioListener.GetOutputData(listenerSamples, channel);
		float[] array = listenerSamples;
		foreach (float f in array)
		{
			ListenerPeak = Mathf.Max(ListenerPeak, Mathf.Abs(f));
		}
	}

	private void ApplyVisemes(float[] v, float delta)
	{
		foreach (MouthShape shape in shapes)
		{
			float num = 0f;
			shape.weight = Mathf.Lerp(b: shape.name switch
			{
				"jawopen" => Mathf.Max(v[10], v[11] * 0.5f, v[12] * 0.4f, v[13] * 0.6f, v[14] * 0.4f), 
				"mouthfunnel" => v[13], 
				"mouthpucker" => v[14], 
				"mouthclose" => v[1], 
				_ => Mathf.Max(v[6], v[7], v[11], v[12]) * 0.45f, 
			} * 100f, a: shape.weight, t: 1f - Mathf.Exp(-20f * delta));
			shape.mesh.SetBlendShapeWeight(shape.index, Mathf.Clamp(shape.original + shape.weight, 0f, 100f));
		}
	}

	public void StopSpeech()
	{
		if ((bool)voice)
		{
			voice.Stop();
		}
		if (drivingVisemes)
		{
			foreach (MouthShape shape in shapes)
			{
				if ((bool)shape.mesh)
				{
					shape.mesh.SetBlendShapeWeight(shape.index, shape.original);
				}
			}
		}
		driving = (drivingVisemes = false);
		speechPaused = false;
	}

	private void OnDisable()
	{
		StopSpeech();
	}
}
