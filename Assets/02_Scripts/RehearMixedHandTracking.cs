using System.Runtime.InteropServices;
using System;
#if UNITY_EDITOR
using UnityEditor.XR.OpenXR.Features;
using UnityEditor;
#endif
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR;
using UnityEngine;

#if UNITY_EDITOR
[OpenXRFeature(UiName = "Re:hear Simultaneous Hands and Controllers", BuildTargetGroups = new BuildTargetGroup[]
{
	BuildTargetGroup.Standalone,
	BuildTargetGroup.Android
}, Company = "Re:hear", Desc = "Track the presenter's bare left hand while using a right-hand controller.", OpenxrExtensionStrings = "XR_META_simultaneous_hands_and_controllers", Version = "1.0.0", FeatureId = "com.rehear.openxr.mixed-hand-tracking")]
#endif
public sealed class RehearMixedHandTracking : OpenXRFeature
{
	private struct ResumeInfo
	{
		public int type;

		public IntPtr next;
	}

	[UnmanagedFunctionPointer(CallingConvention.Winapi)]
	private delegate int GetProcAddress(ulong instance, [MarshalAs(UnmanagedType.LPStr)] string name, out IntPtr function);

	[UnmanagedFunctionPointer(CallingConvention.Winapi)]
	private delegate int ResumeTracking(ulong session, ref ResumeInfo info);

	private const string Extension = "XR_META_simultaneous_hands_and_controllers";

	private const int ResumeInfoType = 1000532002;

	private ResumeTracking resumeTracking;

	protected override bool OnInstanceCreate(ulong instance)
	{
		resumeTracking = null;
		if (!OpenXRRuntime.IsExtensionEnabled("XR_META_simultaneous_hands_and_controllers") || OpenXRFeature.xrGetInstanceProcAddr == IntPtr.Zero)
		{
			Debug.LogWarning("[Re:hear XR] This runtime does not expose simultaneous hands and controllers.");
			return true;
		}
		GetProcAddress delegateForFunctionPointer = Marshal.GetDelegateForFunctionPointer<GetProcAddress>(OpenXRFeature.xrGetInstanceProcAddr);
		int num = delegateForFunctionPointer(instance, "xrResumeSimultaneousHandsAndControllersTrackingMETA", out var function);
		if (num >= 0 && function != IntPtr.Zero)
		{
			resumeTracking = Marshal.GetDelegateForFunctionPointer<ResumeTracking>(function);
		}
		else
		{
			Debug.LogWarning($"[Re:hear XR] Could not resolve simultaneous tracking ({num}).");
		}
		return true;
	}

	protected override void OnSessionBegin(ulong session)
	{
		if (resumeTracking != null)
		{
			ResumeInfo info = new ResumeInfo
			{
				type = 1000532002
			};
			int num = resumeTracking(session, ref info);
			if (num < 0)
			{
				Debug.LogWarning($"[Re:hear XR] Simultaneous tracking could not start ({num}).");
			}
			else
			{
				Debug.Log("[Re:hear XR] Simultaneous hand and controller tracking started.");
			}
		}
	}

	protected override void OnInstanceDestroy(ulong instance)
	{
		resumeTracking = null;
	}
}

