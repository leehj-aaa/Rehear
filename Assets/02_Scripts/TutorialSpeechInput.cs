using System;
using UnityEngine;

internal sealed class TutorialSpeechInput : IDisposable
{
	private const float VoiceRms = 0.006f;

	private const float MinimumSpeechSeconds = 0.36f;

	private const float EndSilenceSeconds = 0.5f;

	private string device;

	private AudioClip clip;

	private float[] samples;

	private int frameSize;

	private int readPosition;

	private float voicedSeconds;

	private float quietSeconds;

	public bool IsRecording => (bool)clip && Microphone.IsRecording(device);

	public bool TryStart()
	{
		string[] devices = Microphone.devices;
		if (devices.Length == 0 || Microphone.IsRecording(devices[0]))
		{
			return false;
		}
		device = devices[0];
		clip = Microphone.Start(device, loop: true, 2, 16000);
		if (!clip)
		{
			return false;
		}
		frameSize = Mathf.Max(1, clip.frequency / 50);
		samples = new float[frameSize * clip.channels];
		return true;
	}

	public void BeginUtterance()
	{
		readPosition = Mathf.Max(0, Microphone.GetPosition(device));
		voicedSeconds = (quietSeconds = 0f);
	}

	public bool HeardUtterance()
	{
		int position = Microphone.GetPosition(device);
		if (position < 0)
		{
			return false;
		}
		int num = (position - readPosition + clip.samples) % clip.samples;
		while (num >= frameSize)
		{
			if (!clip.GetData(samples, readPosition))
			{
				return false;
			}
			readPosition = (readPosition + frameSize) % clip.samples;
			num -= frameSize;
			float num2 = 0f;
			float[] array = samples;
			foreach (float num3 in array)
			{
				num2 += num3 * num3;
			}
			if (ObserveFrame(num2 / (float)samples.Length >= 3.6E-05f, (float)frameSize / (float)clip.frequency))
			{
				return true;
			}
		}
		return false;
	}

	private bool ObserveFrame(bool voiced, float seconds)
	{
		if (voiced)
		{
			voicedSeconds += seconds;
			quietSeconds = 0f;
		}
		else if ((quietSeconds += seconds) >= 0.5f)
		{
			if (voicedSeconds >= 0.36f)
			{
				return true;
			}
			voicedSeconds = 0f;
		}
		return false;
	}

	public void Dispose()
	{
		if ((bool)clip)
		{
			Microphone.End(device);
			UnityEngine.Object.Destroy(clip);
			clip = null;
		}
	}
}
