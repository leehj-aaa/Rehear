using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Self-paced controller demonstration, using the tutorial's authored glass/TMP style.</summary>
public sealed class TutorialControlGuideView : MonoBehaviour
{
    public TMP_Text title;
    public TMP_Text description;
    public Button continueButton;
    public TMP_Text continueLabel;

    public void Show(string heading, string body)
    {
        title.text = heading;
        description.text = body;
        gameObject.SetActive(true);
        if (continueButton) continueButton.gameObject.SetActive(false);
    }

    public void Hide() => gameObject.SetActive(false);
}
