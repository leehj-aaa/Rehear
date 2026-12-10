using TMPro;
using UnityEngine.UI;
using UnityEngine;

public sealed class TutorialControlGuideView : MonoBehaviour
{
	public TMP_Text title;

	public TMP_Text description;

	public Button continueButton;

	public TMP_Text continueLabel;

	private Vector2? guidePosition;

	public void Show(string heading, string body)
	{
		if (guidePosition.HasValue)
		{
			((RectTransform)title.transform.parent).anchoredPosition = guidePosition.Value;
		}
		title.text = heading;
		description.text = body;
		gameObject.SetActive(value: true);
		if ((bool)continueButton)
		{
			continueButton.gameObject.SetActive(value: false);
		}
	}

	public void ShowSpeechPractice(string heading, string body, bool allowManualContinue = false)
	{
		RectTransform rectTransform = (RectTransform)title.transform.parent;
		Vector2 valueOrDefault = guidePosition.GetValueOrDefault();
		if (!guidePosition.HasValue)
		{
			valueOrDefault = rectTransform.anchoredPosition;
			guidePosition = valueOrDefault;
		}
		Show(heading, body);
		rectTransform.anchoredPosition = guidePosition.Value + Vector2.down * 230f;
		if ((bool)continueLabel)
		{
			continueLabel.text = "말했어요";
		}
		if ((bool)continueButton)
		{
			continueButton.gameObject.SetActive(allowManualContinue);
		}
	}

	public void Hide()
	{
		gameObject.SetActive(value: false);
	}
}
