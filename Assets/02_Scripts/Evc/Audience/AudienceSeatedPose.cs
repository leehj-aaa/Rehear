using UnityEngine;

public sealed class AudienceSeatedPose : MonoBehaviour
{
	public Vector3 localHip;

	[Min(0f)]
	public float lapNotebookClearance;

	public Quaternion facingCorrection = Quaternion.identity;
}
