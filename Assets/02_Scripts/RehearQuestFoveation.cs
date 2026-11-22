using System.Collections.Generic;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR;
using UnityEngine;

internal static class RehearQuestFoveation
{
	private const float FixedFoveationLevel = 0.5f;

	private static readonly List<XRDisplaySubsystem> Displays = new List<XRDisplaySubsystem>();

	private static float initializationDeadline;

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
	private static void Configure()
	{
		if (Application.platform == RuntimePlatform.Android)
		{
			initializationDeadline = Time.realtimeSinceStartup + 12f;
			Application.onBeforeRender -= ApplyToDisplay;
			Application.onBeforeRender += ApplyToDisplay;
		}
	}

	private static void ApplyToDisplay()
	{
		OpenXRSettings instance = OpenXRSettings.Instance;
		if (Time.realtimeSinceStartup >= initializationDeadline)
		{
			Application.onBeforeRender -= ApplyToDisplay;
		}
		else
		{
			if (!instance)
			{
				return;
			}
			FoveatedRenderingFeature feature = instance.GetFeature<FoveatedRenderingFeature>();
			if ((object)feature != null && feature.enabled)
			{
				SubsystemManager.GetSubsystems(Displays);
				{
					foreach (XRDisplaySubsystem display in Displays)
					{
						if (!display.running)
						{
							continue;
						}
						display.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.None;
						display.foveatedRenderingLevel = 0.5f;
						Application.onBeforeRender -= ApplyToDisplay;
						break;
					}
					return;
				}
			}
			Application.onBeforeRender -= ApplyToDisplay;
		}
	}
}
