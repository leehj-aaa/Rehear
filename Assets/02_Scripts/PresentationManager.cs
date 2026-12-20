using CurvedUI.Core;
using CurvedUI;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System.Collections;
using System;
using TMPro;
using UnityEngine.Networking;
using UnityEngine.UI;
using UnityEngine;

public class PresentationManager : MonoBehaviour
{
	private const int RearSlideLongEdge = 2048;

	private static readonly Dictionary<Texture2D, RenderTexture> preparedRearSlides = new Dictionary<Texture2D, RenderTexture>();

	[Header("화면")]
	public RawImage deskScreen;

	public RawImage slideScreen;

	[Header("Optional slide direction feedback")]
	[SerializeField]
	private TutorialDirectionArrow previousSlideHint;

	[SerializeField]
	private TutorialDirectionArrow nextSlideHint;

	[Header("기본 발표자료")]
	public Texture2D[] slides;

	[Header("Firebase 자료")]
	[SerializeField]
	private bool useRuntimeSessionSlides = true;

	[SerializeField]
	[Min(5f)]
	private int downloadTimeoutSeconds = 20;

	private int currentIndex;

	private TutorialManager tutorial;

	private PresentationController presentationController;

	private SlideLaserPointer slideLaser;

	private RenderTexture rearSlide;

	private Texture2D rearSlideSource;

	private readonly List<Texture2D> downloadedSlides = new List<Texture2D>();

	public int CurrentSlideIndex => currentIndex;

	public bool RequiresRuntimeSlides => RuntimeSessionData.IsLoaded &&
		PresentationSessionContext.Current.Presentation?.is_demo_fallback == false &&
		!AudienceExperiment.IsStudyRound(gameObject.scene.name);
	public bool RuntimeSlidesReady { get; private set; }
	public string RuntimeSlidesError { get; private set; }

	public void RetryRuntimeSlides()
	{
		if (RuntimeSlidesError == null) return;
		RuntimeSlidesError = null;
		StartCoroutine(LoadRuntimeSessionSlides());
	}

	public event Action<int> SlideChanged;

	internal static IEnumerator PreloadStudySlides(Texture2D[] first, Texture2D[] second)
	{
		ReleaseStudySlides();
		Texture2D[][] array = new Texture2D[2][] { first, second };
		foreach (Texture2D[] deck in array)
		{
			if (deck == null || deck.Length == 0 || !deck[0])
			{
				continue;
			}
			Texture2D page = deck[0];
			if (Mathf.Max(page.width, page.height) > 2048 && !preparedRearSlides.ContainsKey(page))
			{
				RenderTexture copy = CreateRearSlide(RearSlideSize(page));
				preparedRearSlides.Add(page, copy);
				if (copy.Create())
				{
					BlitSlide(page, copy);
				}
				yield return null;
			}
		}
	}

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
	internal static void ReleaseStudySlides()
	{
		foreach (RenderTexture value in preparedRearSlides.Values)
		{
			if ((bool)value)
			{
				value.Release();
				if (Application.isPlaying)
				{
					UnityEngine.Object.Destroy(value);
				}
				else
				{
					UnityEngine.Object.DestroyImmediate(value);
				}
			}
		}
		preparedRearSlides.Clear();
	}

	internal SlideLaserPointer GetSlideLaser()
	{
		if (!deskScreen || !slideScreen)
		{
			return null;
		}
		if (!slideLaser)
		{
			slideLaser = gameObject.AddComponent<SlideLaserPointer>();
			slideLaser.Configure(this);
		}
		return slideLaser;
	}

	private void Start()
	{
		PodiumScriptToggle podiumScriptToggle = UnityEngine.Object.FindFirstObjectByType<PodiumScriptToggle>();
		TMP_FontAsset font = (((bool)podiumScriptToggle && (bool)podiumScriptToggle.label) ? podiumScriptToggle.label.font : TMP_Settings.defaultFontAsset);
		if ((bool)previousSlideHint)
		{
			ScriptScroller.EnsureDirectionCaption(previousSlideHint.gameObject, "슬라이드", font);
		}
		if ((bool)nextSlideHint)
		{
			ScriptScroller.EnsureDirectionCaption(nextSlideHint.gameObject, "슬라이드", font);
		}
		ConfigureSlideArrowInput();
		currentIndex = 0;
		bool flag = AudienceExperiment.IsStudyRound(gameObject.scene.name);
		if (flag)
		{
			slides = AudienceExperiment.StudySlides;
		}
		UpdateDisplay();
		if (!flag && useRuntimeSessionSlides)
		{
			StartCoroutine(LoadRuntimeSessionSlides());
		}
	}

	private void ConfigureSlideArrowInput()
	{
		if (!deskScreen || (!previousSlideHint && !nextSlideHint))
		{
			return;
		}
		tutorial = UnityEngine.Object.FindFirstObjectByType<TutorialManager>();
		presentationController = UnityEngine.Object.FindFirstObjectByType<PresentationController>();
		ConfigureSlideArrow(previousSlideHint, next: false);
		ConfigureSlideArrow(nextSlideHint, next: true);
		CurvedUIInputModule curvedUIInputModule = UnityEngine.Object.FindFirstObjectByType<CurvedUIInputModule>();
		if (!curvedUIInputModule || curvedUIInputModule.gameObject.scene != gameObject.scene)
		{
			return;
		}
		Canvas canvas = deskScreen.canvas;
		if ((bool)canvas && !canvas.TryGetComponent<CurvedUIRaycaster>(out var _))
		{
			if (!canvas.TryGetComponent<CurvedUISettings>(out var component2))
			{
				component2 = canvas.gameObject.AddComponent<CurvedUISettings>();
			}
			component2.Angle = 1;
			CurvedUISettings curvedUISettings = component2;
			bool interactable = (component2.BlocksRaycasts = true);
			curvedUISettings.Interactable = interactable;
			canvas.gameObject.AddComponent<CurvedUIRaycaster>();
			deskScreen.raycastTarget = false;
		}
	}

	private void ConfigureSlideArrow(TutorialDirectionArrow hint, bool next)
	{
		if ((bool)hint)
		{
			if (!hint.TryGetComponent<Button>(out var component))
			{
				component = hint.gameObject.AddComponent<Button>();
			}
			hint.raycastTarget = true;
			component.targetGraphic = hint;
			component.transition = Selectable.Transition.None;
			component.navigation = new Navigation
			{
				mode = Navigation.Mode.None
			};
			component.onClick.AddListener(() =>
			{
				OnSlideArrowClicked(next);
			});
		}
	}

	private void OnSlideArrowClicked(bool next)
	{
		if (!isActiveAndEnabled || !deskScreen || !deskScreen.isActiveAndEnabled)
		{
			return;
		}
		if ((bool)tutorial && tutorial.gameObject.scene == gameObject.scene)
		{
			tutorial.OnSlideArrowClicked(next);
		}
		else if (!presentationController || (!presentationController.IsPaused && !presentationController.IsConfirmingSession))
		{
			if (next)
			{
				TryNextSlide();
			}
			else
			{
				TryPrevSlide();
			}
		}
	}

	private IEnumerator LoadRuntimeSessionSlides()
	{
		string[] urls = RuntimeSessionData.SlideImageUrls;
		if (urls == null || urls.Length == 0)
		{
			RuntimeSlidesError = "발표 슬라이드가 없습니다. 웹에서 자료를 확인해 주세요.";
			Debug.LogWarning(RuntimeSlidesError);
			yield break;
		}
		List<Texture2D> loadedTextures = new List<Texture2D>();
		for (int index = 0; index < urls.Length; index++)
		{
			string url = urls[index];
			if (string.IsNullOrWhiteSpace(url))
			{
				DestroyTextures(loadedTextures);
				RuntimeSlidesError = "슬라이드 주소가 비어 있습니다. 웹에서 자료를 확인해 주세요.";
				Debug.LogWarning(RuntimeSlidesError);
				yield break;
			}
			using UnityWebRequest request = UnityWebRequestTexture.GetTexture(url, nonReadable: true);
			request.timeout = downloadTimeoutSeconds;
			yield return request.SendWebRequest();
			if (request.result != UnityWebRequest.Result.Success)
			{
				RuntimeSlidesError = "슬라이드 다운로드를 실패했습니다. 연결 확인 후 다시 시작해 주세요.";
				Debug.LogWarning(RuntimeSlidesError + " (" + (index + 1) + ")");
				DestroyTextures(loadedTextures);
				yield break;
			}
			Texture2D texture = DownloadHandlerTexture.GetContent(request);
			if (texture == null)
			{
				DestroyTextures(loadedTextures);
				RuntimeSlidesError = "다운로드한 슬라이드를 읽지 못했습니다. 웹에서 자료를 확인해 주세요.";
				Debug.LogWarning(RuntimeSlidesError);
				yield break;
			}
			texture.name = "FirebaseSlide_" + (index + 1);
			loadedTextures.Add(texture);
		}
		if (loadedTextures.Count != 0)
		{
			downloadedSlides.AddRange(loadedTextures);
			slides = downloadedSlides.ToArray();
			RuntimeSlidesReady = true;
			currentIndex = 0;
			UpdateDisplay();
			Debug.Log("[발표자료] Firebase 이미지 적용 완료\n슬라이드 수: " + slides.Length);
		}
	}

	public bool IsAtSlideBoundary(bool next)
	{
		return HasCurrentSlide() && (next ? (currentIndex >= slides.Length - 1) : (currentIndex <= 0));
	}

	private bool HasCurrentSlide()
	{
		return slides != null && currentIndex >= 0 && currentIndex < slides.Length && (bool)slides[currentIndex];
	}

	public void NextSlide()
	{
		TryNextSlide();
	}

	public void PrevSlide()
	{
		TryPrevSlide();
	}

	public bool TryNextSlide()
	{
		RefreshSlideDirectionHints();
		if (!HasCurrentSlide())
		{
			return false;
		}
		if (currentIndex >= slides.Length - 1 || !slides[currentIndex + 1])
		{
			return false;
		}
		nextSlideHint?.ShowPressedFeedback();
		currentIndex++;
		UpdateDisplay();
		SlideChanged?.Invoke(currentIndex);
		return true;
	}

	public bool TryPrevSlide()
	{
		RefreshSlideDirectionHints();
		if (!HasCurrentSlide())
		{
			return false;
		}
		if (currentIndex <= 0 || !slides[currentIndex - 1])
		{
			return false;
		}
		previousSlideHint?.ShowPressedFeedback();
		currentIndex--;
		UpdateDisplay();
		SlideChanged?.Invoke(currentIndex);
		return true;
	}

	internal void ShowPracticeSlide(Texture2D slide)
	{
		slides = new Texture2D[1] { slide };
		currentIndex = 0;
		UpdateDisplay();
	}

	private void UpdateDisplay()
	{
		if (slides == null || slides.Length == 0)
		{
			RefreshSlideDirectionHints();
			return;
		}
		currentIndex = Mathf.Clamp(currentIndex, 0, slides.Length - 1);
		Texture2D texture2D = slides[currentIndex];
		if ((bool)deskScreen)
		{
			deskScreen.texture = texture2D;
			FitDeskSlide(texture2D);
		}
		if (slideScreen != null && slideScreen != deskScreen)
		{
			slideScreen.texture = GetRearSlide(texture2D);
		}
		RefreshSlideDirectionHints();
	}

	private void FitDeskSlide(Texture2D slide)
	{
		RectTransform rectTransform = deskScreen.rectTransform;
		Vector2 screen = new Vector2(rectTransform.TransformVector(Vector3.right * rectTransform.rect.width).magnitude, rectTransform.TransformVector(Vector3.up * rectTransform.rect.height).magnitude);
		Vector2 image = (slide ? new Vector2(slide.width, slide.height) : Vector2.zero);
		deskScreen.uvRect = (deskScreen.material.HasProperty("_ContrastStrength") ? FitSlideUV(screen, image) : new Rect(0f, 0f, 1f, 1f));
	}

	internal static Rect FitSlideUV(Vector2 screen, Vector2 image)
	{
		if (screen.x <= 0f || screen.y <= 0f || image.x <= 0f || image.y <= 0f)
		{
			return new Rect(0f, 0f, 1f, 1f);
		}
		float num = image.x / image.y / (screen.x / screen.y);
		float num2 = Mathf.Max(1f, 1f / num);
		float num3 = Mathf.Max(1f, num);
		return new Rect((1f - num2) * 0.5f, (1f - num3) * 0.5f, num2, num3);
	}

	internal bool DisplaysSameSlide()
	{
		Texture texture = deskScreen.texture;
		Texture texture2 = slideScreen.texture;
		if (texture == texture2)
		{
			return true;
		}
		if (!(texture is Texture2D texture2D) || !(texture2 is RenderTexture renderTexture) || !renderTexture.IsCreated())
		{
			return false;
		}
		RenderTexture value;
		return (renderTexture == rearSlide && texture2D == rearSlideSource) || (preparedRearSlides.TryGetValue(texture2D, out value) && renderTexture == value);
	}

	private Texture GetRearSlide(Texture2D source)
	{
		if (!source)
		{
			return null;
		}
		if (preparedRearSlides.TryGetValue(source, out var value) && (bool)value && value.IsCreated())
		{
			return value;
		}
		int num = Mathf.Max(source.width, source.height);
		if (num <= 2048)
		{
			return source;
		}
		Vector2Int size = RearSlideSize(source);
		if (!rearSlide)
		{
			rearSlide = CreateRearSlide(size);
		}
		else if (rearSlide.width != size.x || rearSlide.height != size.y)
		{
			rearSlide.Release();
			rearSlide.width = size.x;
			rearSlide.height = size.y;
		}
		if (rearSlideSource == source && rearSlide.IsCreated())
		{
			return rearSlide;
		}
		if (!rearSlide.IsCreated() && !rearSlide.Create())
		{
			return source;
		}
		BlitSlide(source, rearSlide);
		rearSlideSource = source;
		return rearSlide;
	}

	private static Vector2Int RearSlideSize(Texture2D source)
	{
		float num = 2048f / (float)Mathf.Max(source.width, source.height);
		return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt((float)source.width * num)), Mathf.Max(1, Mathf.RoundToInt((float)source.height * num)));
	}

	private static RenderTexture CreateRearSlide(Vector2Int size)
	{
		return new RenderTexture(size.x, size.y, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
		{
			name = "Rear slide",
			filterMode = FilterMode.Bilinear,
			wrapMode = TextureWrapMode.Clamp
		};
	}

	private static void BlitSlide(Texture2D source, RenderTexture target)
	{
		RenderTexture active = RenderTexture.active;
		bool sRGBWrite = GL.sRGBWrite;
		try
		{
			GL.sRGBWrite = target.sRGB;
			Graphics.Blit(source, target);
		}
		finally
		{
			GL.sRGBWrite = sRGBWrite;
			RenderTexture.active = active;
		}
	}

	private void LateUpdate()
	{
		if ((bool)slideScreen && slideScreen.texture is RenderTexture renderTexture && (bool)renderTexture && !renderTexture.IsCreated() && HasCurrentSlide())
		{
			UpdateDisplay();
		}
		else
		{
			RefreshSlideDirectionHints();
		}
	}

	public void RefreshSlideDirectionHints()
	{
		bool flag = HasCurrentSlide();
		SetHintVisible(previousSlideHint, flag && currentIndex > 0 && (bool)slides[currentIndex - 1]);
		SetHintVisible(nextSlideHint, flag && currentIndex < slides.Length - 1 && (bool)slides[currentIndex + 1]);
	}

	private static void SetHintVisible(TutorialDirectionArrow hint, bool visible)
	{
		if ((bool)hint && hint.gameObject.activeSelf != visible)
		{
			hint.gameObject.SetActive(visible);
		}
	}

	private void DestroyTextures(List<Texture2D> textures)
	{
		foreach (Texture2D texture in textures)
		{
			if (texture != null)
			{
				UnityEngine.Object.Destroy(texture);
			}
		}
		textures.Clear();
	}

	private void OnDestroy()
	{
		if ((bool)rearSlide)
		{
			rearSlide.Release();
			if (Application.isPlaying)
			{
				UnityEngine.Object.Destroy(rearSlide);
			}
			else
			{
				UnityEngine.Object.DestroyImmediate(rearSlide);
			}
		}
		DestroyTextures(downloadedSlides);
	}
}
