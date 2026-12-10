using CurvedUI;
using System;
using TMPro;
using UnityEngine;

public class ScriptScroller : MonoBehaviour
{
	[SerializeField]
	private TMP_Text scriptText;

	[SerializeField]
	private TMP_Text pageIndicatorText;

	[Header("Optional page direction hints")]
	[SerializeField]
	private GameObject previousPageHint;

	[SerializeField]
	private GameObject nextPageHint;

	[Header("Firebase 대본")]
	[SerializeField]
	private bool useRuntimeSessionScript = true;

	private int currentPage = 1;

	private int pageCount = 1;

	private string[] testPages;

	public int CurrentPage => currentPage;

	public int PageCount => pageCount;

	public TMP_Text ScriptText => scriptText;

	public bool IsAtPageBoundary(bool next)
	{
		return CanChangePage() && (next ? (currentPage >= pageCount) : (currentPage <= 1));
	}

	internal bool SetTestScript(string source, int slideCount)
	{
		if (scriptText == null || string.IsNullOrWhiteSpace(source))
		{
			return false;
		}
		string[] array = source.Replace("\r\n", "\n").Split(new string[1] { "\n---\n" }, StringSplitOptions.None);
		if (array.Length != slideCount || Array.Exists(array, string.IsNullOrWhiteSpace))
		{
			return false;
		}
		testPages = array;
		ShowTestSlide(0);
		return true;
	}

	internal void ShowTestSlide(int index)
	{
		if (testPages != null && index >= 0 && index < testPages.Length)
		{
			scriptText.text = testPages[index].Trim();
			ResetToFirstPage();
		}
	}

	private void Start()
	{
		ApplyRuntimeSessionScript();
		RefreshPagination();
	}

	private void ApplyRuntimeSessionScript()
	{
		if (testPages == null && useRuntimeSessionScript && !(scriptText == null))
		{
			string presentationScript = RuntimeSessionData.PresentationScript;
			if (string.IsNullOrWhiteSpace(presentationScript))
			{
				Debug.Log("[대본] Firebase 대본이 없어 기본 대본을 사용합니다.");
				return;
			}
			scriptText.text = presentationScript;
			Debug.Log("[대본] Firebase 대본 적용 완료\n글자 수: " + presentationScript.Length);
		}
	}

	public void RefreshPagination()
	{
		if (scriptText == null)
		{
			UpdateDirectionHints();
			return;
		}
		TMP_Settings.useModernHangulLineBreakingRules = true;
		scriptText.textWrappingMode = TextWrappingModes.Normal;
		RectTransform rectTransform = scriptText.rectTransform;
		rectTransform.anchorMin = Vector2.zero;
		rectTransform.anchorMax = Vector2.one;
		rectTransform.offsetMin = Vector2.zero;
		rectTransform.offsetMax = Vector2.zero;
		float num = scriptText.fontSize * 0.85f;
		scriptText.margin = new Vector4(num, scriptText.fontSize * 0.5f, num, scriptText.fontSize * 2f);
		EnsurePageIndicator();
		EnsureDirectionCaption(previousPageHint, "대본", scriptText.font);
		EnsureDirectionCaption(nextPageHint, "대본", scriptText.font);
		scriptText.overflowMode = TextOverflowModes.Page;
		scriptText.pageToDisplay = 1;
		Canvas.ForceUpdateCanvases();
		scriptText.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);
		pageCount = Mathf.Max(1, scriptText.textInfo.pageCount);
		currentPage = Mathf.Clamp(currentPage, 1, pageCount);
		ApplyPage();
	}

	private void EnsurePageIndicator()
	{
		if (!pageIndicatorText)
		{
			GameObject gameObject = new GameObject("Script page indicator", typeof(RectTransform), typeof(TextMeshProUGUI));
			gameObject.layer = scriptText.gameObject.layer;
			gameObject.transform.SetParent(scriptText.transform, worldPositionStays: false);
			pageIndicatorText = gameObject.GetComponent<TMP_Text>();
			PresentationController presentationController = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
			TMP_Text tMP_Text = (((bool)presentationController && (bool)presentationController.timerText) ? presentationController.timerText : scriptText);
			pageIndicatorText.font = tMP_Text.font;
			pageIndicatorText.fontSharedMaterial = tMP_Text.fontSharedMaterial;
			pageIndicatorText.fontSize = scriptText.fontSize * 0.65f;
			pageIndicatorText.color = new Color(1f, 1f, 1f, 0.8f);
			pageIndicatorText.alignment = TextAlignmentOptions.Center;
			pageIndicatorText.raycastTarget = false;
			RectTransform rectTransform = pageIndicatorText.rectTransform;
			Vector2 anchorMin = (rectTransform.anchorMax = new Vector2(0.5f, 0f));
			rectTransform.anchorMin = anchorMin;
			rectTransform.pivot = new Vector2(0.5f, 0f);
			rectTransform.anchoredPosition = new Vector2(0f, scriptText.fontSize * 0.2f);
			rectTransform.sizeDelta = new Vector2(scriptText.rectTransform.rect.width, scriptText.fontSize * 1.3f);
			scriptText.GetComponentInParent<CurvedUISettings>()?.AddEffectToChildren();
		}
	}

	public static void EnsureDirectionCaption(GameObject hint, string caption, TMP_FontAsset font)
	{
		if (!hint)
		{
			return;
		}
		RectTransform rectTransform = hint.transform as RectTransform;
		if ((bool)rectTransform)
		{
			float height = rectTransform.rect.height;
			Transform transform = rectTransform.Find("Direction caption");
			if ((bool)transform)
			{
				PlaceDirectionCaption((RectTransform)transform, rectTransform, height);
				return;
			}
			GameObject gameObject = new GameObject("Direction caption", typeof(RectTransform), typeof(TextMeshProUGUI));
			gameObject.layer = hint.layer;
			gameObject.transform.SetParent(rectTransform, worldPositionStays: false);
			TMP_Text component = gameObject.GetComponent<TMP_Text>();
			component.font = font;
			component.text = caption;
			component.fontSize = height * 0.24f;
			component.color = Color.white;
			component.alignment = TextAlignmentOptions.Center;
			component.raycastTarget = false;
			RectTransform rectTransform2 = component.rectTransform;
			PlaceDirectionCaption(rectTransform2, rectTransform, height);
			rectTransform2.sizeDelta = new Vector2(height * 2.5f, height * 0.5f);
			hint.GetComponentInParent<CurvedUISettings>()?.AddEffectToChildren();
		}
	}

	private static void PlaceDirectionCaption(RectTransform rect, RectTransform arrow, float size)
	{
		Vector2 anchorMin = (rect.anchorMax = new Vector2(0.5f, 0.5f));
		rect.anchorMin = anchorMin;
		rect.localRotation = Quaternion.Inverse(arrow.localRotation);
		rect.anchoredPosition = Quaternion.Inverse(arrow.localRotation) * new Vector3(0f, (0f - size) * 0.85f, 0f);
	}

	public void NextPage()
	{
		TryNextPage();
	}

	public void PreviousPage()
	{
		TryPreviousPage();
	}

	public bool TryNextPage()
	{
		if (!CanChangePage() || currentPage >= pageCount)
		{
			return false;
		}
		currentPage++;
		ShowPagePress(nextPageHint);
		ApplyPage();
		return true;
	}

	public bool TryPreviousPage()
	{
		if (!CanChangePage() || currentPage <= 1)
		{
			return false;
		}
		currentPage--;
		ShowPagePress(previousPageHint);
		ApplyPage();
		return true;
	}

	public void ResetToFirstPage()
	{
		currentPage = 1;
		RefreshPagination();
	}

	private bool CanChangePage()
	{
		return scriptText != null && !string.IsNullOrWhiteSpace(scriptText.text) && scriptText.gameObject.activeInHierarchy;
	}

	private static void ShowPagePress(GameObject hint)
	{
		if (Application.isPlaying && hint != null)
		{
			hint.GetComponent<TutorialDirectionArrow>()?.ShowPressedFeedback();
		}
	}

	private void ApplyPage()
	{
		if (scriptText != null)
		{
			scriptText.pageToDisplay = currentPage;
		}
		if (pageIndicatorText != null)
		{
			pageIndicatorText.text = currentPage + " / " + pageCount;
		}
		UpdateDirectionHints();
	}

	private void UpdateDirectionHints()
	{
		bool flag = scriptText != null && !string.IsNullOrWhiteSpace(scriptText.text);
		if (previousPageHint != null)
		{
			previousPageHint.SetActive(flag && currentPage > 1);
		}
		if (nextPageHint != null)
		{
			nextPageHint.SetActive(flag && currentPage < pageCount);
		}
	}
}
