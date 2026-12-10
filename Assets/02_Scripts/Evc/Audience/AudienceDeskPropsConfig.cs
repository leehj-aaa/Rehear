using System;
using UnityEngine;

[Serializable]
public sealed class AudienceDeskPropsConfig
{
	public const int NotebookModelCount = 5;

	public const int PensPerType = 5;

	public float notebookRatio = 0.3f;

	public float penProbability = 0.5f;

	public static AudienceDeskPropsConfig Load()
	{
		TextAsset textAsset = Resources.Load<TextAsset>("Study/AudienceDeskProps");
		return textAsset ? JsonUtility.FromJson<AudienceDeskPropsConfig>(textAsset.text) : new AudienceDeskPropsConfig();
	}
}
