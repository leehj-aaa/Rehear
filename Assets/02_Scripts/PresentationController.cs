using CurvedUI.Core.Integrations;
using CurvedUI;
using LeTai.Asset.TranslucentImage;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Threading;
using System;
using TMPro;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.UI;
using UnityEngine.XR;
using UnityEngine;

public class PresentationController : MonoBehaviour
{
	private const string ShowSessionReadyKey = "ShowSessionReadyOnLoad";

	[Header("기존 발표 UI")]
	public TextMeshProUGUI timerText;

	[Header("뒤쪽 상단 문구 크기")]
	[Tooltip("발표 시작 전 문구의 최대 글자 크기입니다. 공간이 부족하면 자동으로 줄어듭니다.")]
	[SerializeField]
	[Min(1f)]
	private float startPromptFontSize = 220f;

	[SerializeField]
	[Min(1f)]
	private float timerFontSize = 400f;

	public Button qaButton;

	public GameObject pausePanel;

	public GameObject scriptPanel;

	public Button startPresentationButton;

	public Button endPresentationButton;

	[Header("발표 시작 오류 UI")]
	[Tooltip("이미 사용했거나 사용할 수 없는 PIN으로 발표 시작을 요청했을 때 표시할 패널입니다.")]
	[SerializeField]
	private GameObject usedPinErrorPanel;

	[SerializeField]
	private TextMeshProUGUI scriptButtonText;

	public QuestionAnswerManager qaManager;

	[Header("EVC 서버 연동")]
	[SerializeField]
	private bool useEvcPipeline;

	[SerializeField]
	private PresentationFlowController flowController;

	[SerializeField]
	private PresentationManager presentationManager;

	[Header("Timer Warning")]
	[SerializeField]
	[Min(0f)]
	private float warningStartSeconds = 30f;

	[SerializeField]
	[FormerlySerializedAs("sessionAudioSource")]
	private AudioSource timerAudioSource;

	[SerializeField]
	private AudioClip timeWarningClip;

	[SerializeField]
	private AudioClip timeUpClip;

	[SerializeField]
	[Range(0f, 1f)]
	private float warningSoundVolume = 0.35f;

	[SerializeField]
	[Range(0f, 1f)]
	private float timeUpSoundVolume = 0.3f;

	[Header("EVC 자동 음성 전송")]
	[SerializeField]
	[Min(3f)]
	private float evcSegmentIntervalSeconds = 8f;

	private float nextEvcSegmentTime;

	[SerializeField]
	private Color warningColor = new Color(0.72f, 0f, 0f, 1f);

	private Color normalTimerColor = Color.white;

	private float timeRemaining = 60f;

	private bool isRunning;

	private bool hasStarted;

	private bool hasEnded;

	private bool isStarting;

	private bool isPaused;

	private bool wasRunningBeforePause;

	private bool isTimerFinished;

	private bool isQAPhaseStarted;

	private bool isGeneratingQuestions;

	private CancellationTokenSource lifetimeCancellation;

	public PresentationSessionReady sessionReady;

	private GameObject actionConfirmation;

	private Action confirmedAction;

	private bool actionConfirmed;

	private string startError;

	private GameObject startErrorPanel;

	private bool warningAnnounced;

	private int experimentRound;

	private StudyRecorder study;

	private ScriptScroller testScriptScroller;

	private double nextHeadSample;

	private bool missingHeadTracking;

	private TMP_Text lastTimerText;

	private string lastTimerPrefix;

	private int lastTimerSecond = -1;

	private readonly List<Material> modalMaterials = new List<Material>();

	private Button pauseFinishButton;

	private Material pauseFinishMaterial;

	private Material pauseRestartMaterial;

	private Material podiumEndMaterial;

	private float EvcSegmentInterval => (flowController != null && flowController.UsesSpeechPauseSegmentation) ? Mathf.Min(evcSegmentIntervalSeconds, flowController.LocalMaxSegmentSeconds) : evcSegmentIntervalSeconds;

	public bool IsPaused => isPaused;

	private bool IsFinalStudyRound => study != null && experimentRound == 2;

	internal bool CanUseScript => (bool)testScriptScroller || (!AudienceExperiment.IsStudyRound(gameObject.scene.name) && study == null);

	private string StartPrompt
	{
		get
		{
			string result;
			if (experimentRound == 1)
			{
				result = "1회차 발표 시작하기";
			}
			else
			{
				result = ((experimentRound == 2) ? "2회차 발표 시작하기" : "발표 시작하기");
			}
			return result;
		}
	}

	public bool IsConfirmingSession => ((bool)sessionReady && sessionReady.IsOpen) || ((bool)actionConfirmation && actionConfirmation.activeSelf) || ((bool)startErrorPanel && startErrorPanel.activeSelf);

	private bool StudyTimeLimitReached => study != null && (isTimerFinished || ((bool)flowController && flowController.Clock.ElapsedSeconds >= (double)study.DurationSeconds));

	public void SetSessionConfirmationVisible(bool visible)
	{
		RefreshSessionButtons();
	}

	private void Start()
	{
		experimentRound = AudienceExperiment.RoundFor(gameObject.scene.name);
		study = (AudienceExperiment.IsStudyRound(gameObject.scene.name) ? AudienceExperiment.Study : null);
		lifetimeCancellation = new CancellationTokenSource();
		if (!useEvcPipeline)
		{
			flowController = null;
		}
		else if (flowController == null)
		{
			flowController = UnityEngine.Object.FindFirstObjectByType<PresentationFlowController>();
		}
		if (presentationManager == null)
		{
			presentationManager = UnityEngine.Object.FindFirstObjectByType<PresentationManager>();
		}
		if (presentationManager != null)
		{
			presentationManager.SlideChanged += OnSlideChanged;
		}
		if (study != null)
		{
			timeRemaining = study.DurationSeconds;
			if ((bool)sessionReady)
			{
				sessionReady.gameObject.SetActive(value: false);
			}
		}
		else if (RuntimeSessionData.IsLoaded && RuntimeSessionData.DurationSeconds > 0)
		{
			timeRemaining = RuntimeSessionData.DurationSeconds;
			Debug.Log("[발표 타이머] Firebase 발표 시간 적용: " + RuntimeSessionData.DurationLabel);
		}
		else
		{
			timeRemaining = 60f;
			Debug.LogWarning("[발표 타이머] 세션 시간이 없어 기본 1분을 사용합니다.");
		}
		if (timerText != null)
		{
			UpdateTimerDisplay();
		}
		StudyRecorder studyRecorder = study;
		if (studyRecorder != null && studyRecorder.IsTest && study.Subtopic == "test_personalized_recommendations")
		{
			if (!OpenBundledTestScript(AudienceExperiment.StudySlides.Length))
			{
				Debug.LogWarning("[Study] Could not open the bundled test script on the presentation podium.", this);
			}
		}
		else
		{
			SetScriptPanelVisible(visible: false);
		}
		if (!CanUseScript)
		{
			PodiumScriptToggle podiumScriptToggle = UnityEngine.Object.FindFirstObjectByType<PodiumScriptToggle>(FindObjectsInactive.Include);
			if ((bool)podiumScriptToggle && podiumScriptToggle.gameObject.scene == gameObject.scene)
			{
				podiumScriptToggle.HideForStudy();
			}
		}
		ConfigureButtonHover(startPresentationButton);
		ConfigureButtonHover(endPresentationButton ? endPresentationButton : qaButton);
		if ((bool)pausePanel)
		{
			Button[] componentsInChildren = pausePanel.GetComponentsInChildren<Button>(includeInactive: true);
			foreach (Button button in componentsInChildren)
			{
				ConfigureButtonHover(button);
			}
		}
		if (pausePanel != null)
		{
			pausePanel.SetActive(value: false);
		}
		if (usedPinErrorPanel != null)
		{
			usedPinErrorPanel.SetActive(value: false);
		}
		if ((bool)endPresentationButton)
		{
			if ((bool)qaButton && qaButton != endPresentationButton)
			{
				qaButton.gameObject.SetActive(value: false);
			}
			qaButton = endPresentationButton;
		}
		qaManager?.Prepare(qaButton);
		if (qaButton != null)
		{
			qaButton.gameObject.SetActive(value: false);
		}
		if (study == null && (bool)sessionReady && RuntimeSessionData.IsLoaded)
		{
			sessionReady.gameObject.SetActive(value: true);
		}
		SlideLaserPointer laser = (presentationManager ? presentationManager.GetSlideLaser() : null);
		TutorialManager tutorialManager = UnityEngine.Object.FindFirstObjectByType<TutorialManager>();
		if ((bool)laser && (!tutorialManager || tutorialManager.gameObject.scene != gameObject.scene))
		{
			laser.AllowDirectWallAim = true;
			laser.AllowAim = () => (bool)this && isActiveAndEnabled && hasStarted && !hasEnded && !isPaused && !isQAPhaseStarted && (!qaManager || !qaManager.IsQAPhaseActive);
			if (study != null)
			{
				laser.AimStatus = (string reason) =>
				{
					study.Record(new StudyEvent
					{
						event_type = "controller_laser",
						reason = reason,
						source = laser.HeldButtons,
						time_sec = (flowController?.Clock.ElapsedSeconds ?? 0.0)
					});
				};
			}
		}
		RehearUIReticle.InstallPresentationRays(gameObject.scene, showAimGuide: false, laser);
		XRPointerVisibility.SetVisible(visible: true);
		RefreshSessionButtons();
	}

	private bool OpenBundledTestScript(int slideCount)
	{
		TextAsset textAsset = Resources.Load<TextAsset>("Study/ReHear-Test-Script");
		if (!textAsset || !scriptPanel)
		{
			return false;
		}
		GameObject[] rootGameObjects = base.gameObject.scene.GetRootGameObjects();
		foreach (GameObject gameObject in rootGameObjects)
		{
			ScriptScroller[] componentsInChildren = gameObject.GetComponentsInChildren<ScriptScroller>(includeInactive: true);
			foreach (ScriptScroller scriptScroller in componentsInChildren)
			{
				if ((bool)scriptScroller.ScriptText && scriptScroller.ScriptText.transform.IsChildOf(scriptPanel.transform) && scriptScroller.SetTestScript(textAsset.text, slideCount))
				{
					testScriptScroller = scriptScroller;
					SetScriptPanelVisible(visible: true);
					scriptScroller.ShowTestSlide(presentationManager ? presentationManager.CurrentSlideIndex : 0);
					return scriptPanel.activeInHierarchy && scriptScroller.ScriptText.isActiveAndEnabled;
				}
			}
		}
		return false;
	}

	private static void ConfigureButtonHover(Button button, Color? restingFace = null)
	{
		if ((bool)button && (bool)button.targetGraphic)
		{
			button.targetGraphic.raycastTarget = true;
			Vector4 raycastPadding = button.targetGraphic.raycastPadding;
			button.targetGraphic.raycastPadding = new Vector4(Mathf.Min(-5f, raycastPadding.x), Mathf.Min(-5f, raycastPadding.y), Mathf.Min(-5f, raycastPadding.z), Mathf.Min(-5f, raycastPadding.w));
			ColorBlock colors = button.colors;
			Color color = restingFace ?? (button.targetGraphic.color * colors.normalColor * colors.colorMultiplier);
			button.targetGraphic.color = Color.white;
			Color normalColor = (colors.selectedColor = color);
			colors.normalColor = normalColor;
			colors.disabledColor = new Color(color.r * 0.65f, color.g * 0.65f, color.b * 0.65f, color.a * 0.65f);
			colors.highlightedColor = new Color(0.16f, 0.58f, 1f, 1f);
			colors.pressedColor = new Color(0.08f, 0.32f, 0.78f, 1f);
			colors.colorMultiplier = 1f;
			colors.fadeDuration = 0.08f;
			button.transition = Selectable.Transition.ColorTint;
			button.colors = colors;
		}
	}

	private void RefreshSessionButtons()
	{
		if (!hasStarted)
		{
			UpdateTimerDisplay();
		}
		if ((bool)startPresentationButton)
		{
			RawImage rawImage = (presentationManager ? presentationManager.deskScreen : null);
			if ((bool)rawImage)
			{
				PositionPodiumButtons(rawImage.rectTransform);
			}
			startPresentationButton.gameObject.SetActive(!hasStarted && startError == null);
			startPresentationButton.interactable = !isStarting && !isPaused && !IsConfirmingSession && (!usedPinErrorPanel || !usedPinErrorPanel.activeSelf);
			TMP_Text componentInChildren = startPresentationButton.GetComponentInChildren<TMP_Text>(includeInactive: true);
			if ((bool)componentInChildren)
			{
				componentInChildren.text = (isStarting ? "발표 준비 중…" : StartPrompt);
			}
			RefreshStartError(componentInChildren);
		}
		RefreshPauseFinishAction();
		if (!endPresentationButton)
		{
			return;
		}
		ConfigurePodiumQaButton();
		bool flag = hasStarted && (!IsFinalStudyRound || StudyTimeLimitReached);
		endPresentationButton.gameObject.SetActive((study != null) ? flag : (hasStarted && (!hasEnded || qaButton == endPresentationButton)));
		if (!hasEnded || study != null)
		{
			endPresentationButton.interactable = !hasEnded && !isStarting && !isPaused && !IsConfirmingSession;
			TMP_Text componentInChildren2 = endPresentationButton.GetComponentInChildren<TMP_Text>(includeInactive: true);
			if ((bool)componentInChildren2)
			{
				componentInChildren2.text = ((study != null && hasEnded) ? "기록 저장 중…" : "발표 종료하기");
			}
		}
	}

	private void RefreshStartError(TMP_Text unused)
	{
		if (startError == null || isStarting || hasStarted)
		{
			if ((bool)startErrorPanel)
			{
				startErrorPanel.SetActive(value: false);
			}
		}
		else
		{
			if (!pausePanel)
			{
				return;
			}
			if (!startErrorPanel)
			{
				startErrorPanel = UnityEngine.Object.Instantiate(pausePanel, pausePanel.transform.parent);
				RegisterModalGlass(startErrorPanel);
				ResizeModalGlass(startErrorPanel, 300f);
				Transform[] componentsInChildren = startErrorPanel.GetComponentsInChildren<Transform>(includeInactive: true);
				foreach (Transform transform in componentsInChildren)
				{
					if (transform.name == "Resume helper glass")
					{
						transform.gameObject.SetActive(value: false);
					}
				}
				startErrorPanel.name = "Connection error UI";
				Button[] componentsInChildren2 = startErrorPanel.GetComponentsInChildren<Button>(includeInactive: true);
				TMP_Text tMP_Text = null;
				TMP_Text tMP_Text2 = null;
				TMP_Text[] componentsInChildren3 = startErrorPanel.GetComponentsInChildren<TMP_Text>(includeInactive: true);
				foreach (TMP_Text tMP_Text3 in componentsInChildren3)
				{
					if (!tMP_Text3.GetComponentInParent<Button>())
					{
						if (RehearUiLocalization.Source(tMP_Text3).Contains("일시정지"))
						{
							tMP_Text = tMP_Text3;
						}
						else if (tMP_Text3.name == "Hint" && tMP_Text3.transform.parent.name == "Pause glass")
						{
							tMP_Text2 = tMP_Text3;
						}
						else
						{
							tMP_Text3.text = "";
						}
					}
				}
				if ((bool)tMP_Text)
				{
					tMP_Text.text = "시작 실패";
					PlaceConnectionElement(tMP_Text.rectTransform, -40f, 465f, 54f);
					tMP_Text.fontSize = 36f;
				}
				if ((bool)tMP_Text2)
				{
					tMP_Text2.text = startError;
					PlaceConnectionElement(tMP_Text2.rectTransform, -114f, 449f, 44f);
					tMP_Text2.fontSize = 24f;
					tMP_Text2.color = new Color32(29, 36, 48, byte.MaxValue);
				}
				Image[] componentsInChildren4 = startErrorPanel.GetComponentsInChildren<Image>(includeInactive: true);
				foreach (Image image in componentsInChildren4)
				{
					if (image.name == "pause-large")
					{
						image.gameObject.SetActive(value: false);
					}
				}
				for (int l = 0; l < componentsInChildren2.Length; l++)
				{
					Button button = componentsInChildren2[l];
					ConfigureButtonHover(button);
					button.onClick = new Button.ButtonClickedEvent();
					button.gameObject.SetActive(l == 0);
					if (l != 0)
					{
						continue;
					}
					button.interactable = true;
					PlaceConnectionElement((RectTransform)button.transform, -200f, 449f, 56f);
					Material material = new Material(button.targetGraphic.material);
					modalMaterials.Add(material);
					material.SetVector("_PanelSize", new Vector4(449f, 56f, 0f, 0f));
					material.SetFloat("_UseBlur", 0f);
					material.SetFloat("_FillAlphaOffset", 0f);
					material.SetFloat("_BorderWidth", 0f);
					button.targetGraphic.material = material;
					button.targetGraphic.color = new Color32(0, 51, byte.MaxValue, byte.MaxValue);
					TMP_Text componentInChildren = button.GetComponentInChildren<TMP_Text>(includeInactive: true);
					if ((bool)componentInChildren)
					{
						componentInChildren.text = "다시 시도";
						CenterModalLabel(componentInChildren);
					}
					Image[] componentsInChildren5 = button.GetComponentsInChildren<Image>(includeInactive: true);
					foreach (Image image2 in componentsInChildren5)
					{
						if (image2 != button.targetGraphic)
						{
							image2.gameObject.SetActive(value: false);
						}
					}
					button.onClick.AddListener(() =>
					{
						startErrorPanel.SetActive(value: false);
						GlobalButtonSound.Instance?.PlayClickSound(button.transform);
						BeginPresentation();
					});
				}
			}
			TMP_Text[] componentsInChildren6 = startErrorPanel.GetComponentsInChildren<TMP_Text>(includeInactive: true);
			foreach (TMP_Text tMP_Text4 in componentsInChildren6)
			{
				if (tMP_Text4.name == "Hint" && tMP_Text4.transform.parent.name == "Pause glass")
				{
					tMP_Text4.text = startError;
				}
			}
			startErrorPanel.SetActive(value: true);
			RefreshModalGeometry(startErrorPanel);
			startErrorPanel.transform.SetAsLastSibling();
		}
	}

	private static void PlaceConnectionElement(RectTransform rect, float top, float width, float height)
	{
		Vector2 anchorMin = (rect.anchorMax = new Vector2(0.5f, 1f));
		rect.anchorMin = anchorMin;
		rect.pivot = new Vector2(0.5f, 1f);
		rect.anchoredPosition = new Vector2(0f, top);
		rect.sizeDelta = new Vector2(width, height);
	}

	private static string DescribeStartFailure(Exception exception)
	{
		if (exception is EvcApiException ex)
		{
			if (ex.ErrorCode == "local_recording_not_ready")
			{
				return "PC의 로컬 AI 서버를 켤 수 없습니다.";
			}
			if (ex.ErrorCode == "invalid_study_audience_profiles")
			{
				return "실험용 10인 청중 서버 설정을 확인해 주세요.";
			}
			if (ex.ErrorCode == "study_slide_count_mismatch")
			{
				return "평가 서버의 PDF 쪽수가 발표 자료와 다릅니다.";
			}
			return ex.Kind switch
			{
				EvcErrorKind.Network => "연결을 확인해주세요.", 
				EvcErrorKind.Timeout => "응답이 늦어요.", 
				EvcErrorKind.Unauthorized => "세션 인증을 확인해주세요.", 
				_ => "잠시 후 다시 시도해주세요.", 
			};
		}
		if (exception.Message.Contains("마이크"))
		{
			return "마이크 권한을 확인해주세요.";
		}
		return "발표 설정을 확인해주세요.";
	}

	public async void BeginPresentation()
	{
		if (hasStarted || isStarting || isPaused || IsConfirmingSession || lifetimeCancellation == null)
		{
			return;
		}
		isStarting = true;
		startError = null;
		RefreshSessionButtons();
		if (flowController == null)
		{
			hasStarted = (isRunning = true);
			SetScriptPanelVisible(visible: true);
			isStarting = false;
			RefreshSessionButtons();
			return;
		}
		isRunning = false;
		if (presentationManager != null && presentationManager.RequiresRuntimeSlides && !presentationManager.RuntimeSlidesReady)
		{
			startError = presentationManager.RuntimeSlidesError ?? "발표 자료를 불러오는 중입니다.";
			presentationManager.RetryRuntimeSlides();
			isStarting = false;
			RefreshSessionButtons();
			return;
		}
		try
		{
			await flowController.StartPresentationAsync();
			isRunning = flowController.State == PresentationFlowState.Running;
			if (isRunning)
			{
				hasStarted = true;
				XRPointerVisibility.SetVisible(visible: false);
				SetScriptPanelVisible(visible: true);
				nextEvcSegmentTime = Time.unscaledTime + EvcSegmentInterval;
				Debug.Log("[EVC] 발표 서버 세션 시작 완료");
			}
		}
		catch (Exception ex)
		{
			Exception exception = ex;
			isRunning = false;
			startError = DescribeStartFailure(exception);
			if (exception is EvcApiException apiException)
			{
				Debug.LogError("[EVC] 발표 서버 세션 시작 실패\nHTTP 상태: " + apiException.HttpStatus + "\n오류 종류: " + apiException.Kind.ToString() + "\n오류 코드: " + apiException.ErrorCode + "\n메시지: " + apiException.Message);
				if (string.Equals(apiException.ErrorCode, "pre_session_unavailable", StringComparison.OrdinalIgnoreCase))
				{
					ShowUsedPinErrorPanel();
				}
			}
			else
			{
				Debug.LogError("[EVC] 발표 서버 세션 시작 실패\n예외 타입: " + exception.GetType().Name + "\n메시지: " + exception.Message);
			}
		}
		finally
		{
			isStarting = false;
			if (!hasStarted && startError == null)
			{
				startError = "잠시 후 다시 시도해주세요.";
			}
			if ((bool)this)
			{
				RefreshSessionButtons();
			}
		}
	}

	private void ShowUsedPinErrorPanel()
	{
		if (usedPinErrorPanel == null)
		{
			Debug.LogWarning("[EVC] Used PIN Error Panel이 연결되지 않아 오류 안내를 표시할 수 없습니다.");
			return;
		}
		usedPinErrorPanel.SetActive(value: true);
		usedPinErrorPanel.transform.SetAsLastSibling();
		XRPointerVisibility.SetVisible(visible: true);
		RefreshSessionButtons();
	}

	public void ReturnToPinFromUsedPinError()
	{
		flowController?.StopFlow();
		RuntimeSessionData.Clear();
		PresentationSessionContext.Current.ClearAll();
		SceneManager.LoadScene("Scene_00");
	}

	public async void EndPresentation()
	{
		if (!hasStarted || isStarting || isPaused || IsConfirmingSession)
		{
			return;
		}
		if (study != null)
		{
			double elapsed = flowController.Clock.ElapsedSeconds;
			if (isTimerFinished || elapsed >= (double)study.DurationSeconds)
			{
				ReachStudyTimeLimit(elapsed);
				FinishStudyRound("time_limit");
			}
			else if (!IsFinalStudyRound && ConfirmAction("발표를 마칠까요?", "계속 발표", "발표 끝내기", EndPresentation))
			{
				FinishStudyRound("ended_early");
			}
			return;
		}
		bool hasQuestions = RuntimeSessionData.QaCount > 0;
		if (!hasEnded && !ConfirmAction(hasQuestions ? "Q&A로 넘어갈까요?" : "발표를 마칠까요?", "계속 발표", hasQuestions ? "Q&A 시작" : "발표 마치기", EndPresentation))
		{
			return;
		}
		if (hasEnded)
		{
			OnActionButtonClick();
			return;
		}
		isStarting = true;
		hasEnded = true;
		isRunning = false;
		isPaused = false;
		qaManager?.SetPaused(paused: false);
		XRPointerVisibility.SetVisible(visible: true);
		SetScriptPanelVisible(visible: false);
		StopTimerAudio();
		if ((bool)pausePanel)
		{
			pausePanel.SetActive(value: false);
		}
		RefreshSessionButtons();
		if ((bool)qaButton)
		{
			qaButton.interactable = false;
			TMP_Text label = qaButton.GetComponentInChildren<TMP_Text>(includeInactive: true);
			if ((bool)label)
			{
				label.text = "발표 종료 중…";
			}
		}
		try
		{
			CancellationToken cancellationToken = lifetimeCancellation.Token;
			Task capture = flowController?.PauseAsync(presentationManager ? presentationManager.CurrentSlideIndex : 0, cancellationToken) ?? Task.CompletedTask;
			flowController?.FinishStudyAudience();
			await Task.WhenAll(capture, PlayClosingApplauseAsync(cancellationToken));
		}
		catch (OperationCanceledException)
		{
			return;
		}
		catch (Exception ex2)
		{
			Exception exception = ex2;
			Debug.LogWarning("발표 종료 처리: " + exception.Message);
		}
		finally
		{
			isStarting = false;
		}
		if ((bool)this)
		{
			if ((bool)qaButton)
			{
				qaButton.gameObject.SetActive(value: true);
			}
			if (RuntimeSessionData.QaCount <= 0)
			{
				isQAPhaseStarted = true;
				flowController?.PrepareFinishWithoutQuestions();
				qaManager?.PrepareFinishWithoutQuestions(qaButton);
				qaManager?.OnActionButtonClick();
			}
			else
			{
				OnActionButtonClick();
			}
		}
	}

	public async void OnActionButtonClick()
	{
		if (!hasEnded || study != null)
		{
			EndPresentation();
		}
		else
		{
			if (!hasStarted || isPaused || isStarting || isGeneratingQuestions)
			{
				return;
			}
			hasEnded = true;
			isRunning = false;
			RefreshSessionButtons();
			if (!isQAPhaseStarted && flowController != null && (flowController.State == PresentationFlowState.Running || flowController.State == PresentationFlowState.Paused || flowController.CanRetryQuestions))
			{
				isGeneratingQuestions = true;
				isRunning = false;
				StopTimerAudio();
				qaManager?.ShowGenerating();
				try
				{
					int slideIndex = ((presentationManager != null) ? presentationManager.CurrentSlideIndex : 0);
					IReadOnlyList<GeneratedQuestion> questions = await flowController.EndPresentationAndLoadQuestionsAsync(slideIndex, lifetimeCancellation.Token);
					qaManager?.SetGeneratedQuestions(questions);
					isQAPhaseStarted = true;
					StartQA();
					Debug.Log("[EVC] 서버 질문 적용 완료: " + questions.Count + "개");
					return;
				}
				catch (OperationCanceledException)
				{
					return;
				}
				catch (Exception ex2)
				{
					Exception exception = ex2;
					Debug.LogError("[EVC] 질문 생성 실패: " + exception.Message);
					qaManager?.ShowGenerationFailed("질문을 불러오지 못했습니다.",
						flowController.CanRetryQuestions, flowController.CanFinishWithoutQuestions ? (Action)FinishUnavailableQuestions : null);
					return;
				}
				finally
				{
					isGeneratingQuestions = false;
				}
			}
			if (!isQAPhaseStarted && flowController != null)
			{
				qaManager?.ShowGenerationFailed("AI 세션을 복구할 수 없습니다. 발표를 다시 시작해주세요.");
				return;
			}
			if (!isQAPhaseStarted)
			{
				isQAPhaseStarted = true;
			}
			StopTimerAudio();
			qaManager?.OnActionButtonClick();
		}
	}

	private void Update()
	{
		if (study?.WriteError != null)
		{
			AudienceExperiment.AbortStudy("log_write_failed");
			flowController?.StopFlow();
			SceneManager.LoadScene("Scene_Study");
			enabled = false;
			return;
		}
		Keyboard current = Keyboard.current;
		if (current != null)
		{
			if (study == null && current.sKey.wasPressedThisFrame)
			{
				SkipPresentation();
			}
			if (current.qKey.wasPressedThisFrame && qaButton != null && qaButton.gameObject.activeInHierarchy)
			{
				OnActionButtonClick();
			}
		}
		if (study == null)
		{
			UpdateTimerWarning();
		}
		if (qaManager != null && qaManager.IsQAPhaseActive)
		{
			UpdateTimerDisplay();
		}
		else
		{
			if (!isRunning || isQAPhaseStarted)
			{
				return;
			}
			if (study != null)
			{
				PresentationFlowController presentationFlowController = flowController;
				if ((object)presentationFlowController != null && presentationFlowController.State == PresentationFlowState.Running)
				{
					SampleHeadDirection(flowController.Clock.ElapsedSeconds);
				}
			}
			if (flowController != null && flowController.State == PresentationFlowState.Running)
			{
				bool hasPredictedSpeechBoundary = flowController.HasPredictedSpeechBoundary;
				if (hasPredictedSpeechBoundary || (Time.unscaledTime >= nextEvcSegmentTime && flowController.CanFlushPeriodicSegment) || flowController.HasSpeechPause)
				{
					nextEvcSegmentTime = Time.unscaledTime + EvcSegmentInterval;
					FlushPeriodicEvcSegment(hasPredictedSpeechBoundary);
				}
			}
			if (study != null)
			{
				return;
			}
			if (!isTimerFinished)
			{
				timeRemaining -= Time.deltaTime;
				UpdateTimerDisplay();
				UpdateTimerAudio();
				if (timeRemaining <= 0f)
				{
					FinishTimer();
				}
			}
			else
			{
				timeRemaining += Time.deltaTime;
				UpdateTimerDisplay();
			}
		}
	}

	private void LateUpdate()
	{
		if (study != null && isRunning && (bool)flowController && flowController.State == PresentationFlowState.Running)
		{
			double elapsedSeconds = flowController.Clock.ElapsedSeconds;
			if (elapsedSeconds >= (double)study.DurationSeconds)
			{
				ReachStudyTimeLimit(elapsedSeconds);
			}
			timeRemaining = Mathf.Max(0f, (float)(isTimerFinished ? (elapsedSeconds - (double)study.DurationSeconds) : ((double)study.DurationSeconds - elapsedSeconds)));
			UpdateTimerDisplay();
			UpdateTimerWarning();
			if (!isTimerFinished)
			{
				UpdateTimerAudio();
			}
		}
	}

	private void SampleHeadDirection(double elapsed)
	{
		if (elapsed < nextHeadSample)
		{
			return;
		}
		nextHeadSample = elapsed + 0.5;
		if (!InputDevices.GetDeviceAtXRNode(XRNode.Head).TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out var value))
		{
			if (!missingHeadTracking)
			{
				study.Record(new StudyEvent
				{
					event_type = "head_tracking_unavailable",
					time_sec = elapsed
				});
			}
			missingHeadTracking = true;
		}
		else
		{
			missingHeadTracking = false;
			Vector3 vector = value * Vector3.forward;
			study.Record(new StudyEvent
			{
				event_type = "head_direction",
				time_sec = elapsed,
				slide_index = (presentationManager ? presentationManager.CurrentSlideIndex : 0),
				source = (flowController ? flowController.CurrentPresenterGaze.ToString() : null),
				head_yaw_deg = Mathf.Atan2(vector.x, vector.z) * 57.29578f,
				head_pitch_deg = Mathf.Asin(Mathf.Clamp(vector.y, -1f, 1f)) * 57.29578f
			});
		}
	}

	private void ReachStudyTimeLimit(double elapsed)
	{
		if (!isTimerFinished)
		{
			isTimerFinished = true;
			timeRemaining = Mathf.Max(0f, (float)(elapsed - (double)study.DurationSeconds));
			study.Record(new StudyEvent
			{
				event_type = "round_time_limit_reached",
				time_sec = elapsed
			});
			UpdateTimerDisplay();
			XRPointerVisibility.SetVisible(visible: true);
			RefreshSessionButtons();
			StopWarningSound();
			PlayTimeUpSound();
		}
	}

	private Task CaptureEndOfStudyRound()
	{
		return flowController.FinishStudyRoundAsync(presentationManager ? presentationManager.CurrentSlideIndex : 0, lifetimeCancellation.Token);
	}

	private async void FinishStudyRound(string reason)
	{
		if (hasEnded)
		{
			return;
		}
		double elapsed = flowController.Clock.ElapsedSeconds;
		study.Record(new StudyEvent
		{
			event_type = "finish_button_pressed",
			time_sec = elapsed,
			reason = reason
		});
		hasEnded = (isStarting = true);
		isRunning = false;
		StopTimerAudio();
		RefreshSessionButtons();
		try
		{
			Task capture = CaptureEndOfStudyRound();
			Task announcement = PlayStudyClosingAudioAsync(IsFinalStudyRound ? "Study/Audio/FinalRoundSurvey" : "Study/Audio/FirstRoundSurvey");
			await Task.WhenAll(capture, announcement);
			if (!this || AudienceExperiment.Aborted)
			{
				return;
			}
			UnityEngine.Object.FindFirstObjectByType<PresentationAudienceBindings>()?.CloseStudyPlayback("round_ended");
			AudienceExperiment.CompleteStudyRound(elapsed, reason);
			if (IsFinalStudyRound && study.WriteError == null)
			{
				AudienceExperiment.FinishStudy(surveyHandoffConfirmed: false);
				if (study.WriteError == null)
				{
					if (StudyPdfImport.CanChooseFile)
					{
						try
						{
							await StudyLauncher.ExportStudyCsvAsync(study);
						}
						catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is Win32Exception)
						{
							Debug.LogWarning("[Study CSV] 원본 로그 저장 완료. CSV 생성 실패: " + ex.Message);
						}
					}
					Debug.Log("[Study] Logs saved: " + study.Folder);
#if UNITY_EDITOR
					if (this) EditorApplication.isPlaying = false;
					return;
#endif
				}
			}
			if (study.WriteError != null)
			{
				AudienceExperiment.AbortStudy("log_write_failed");
			}
			if ((bool)this)
			{
				SceneManager.LoadScene("Scene_Study");
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex3)
		{
			if ((bool)this)
			{
				study.Record(new StudyEvent
				{
					event_type = "technical_error",
					source = "round_finish",
					technical_error_code = ex3.GetType().Name,
					time_sec = elapsed
				});
				AudienceExperiment.AbortStudy("round_finish_failed");
				SceneManager.LoadScene("Scene_Study");
			}
		}
	}

	private Task PlayClosingApplauseAsync(CancellationToken cancellationToken)
	{
		PresentationAudienceBindings presentationAudienceBindings = UnityEngine.Object.FindFirstObjectByType<PresentationAudienceBindings>();
		return ((bool)presentationAudienceBindings && presentationAudienceBindings.gameObject.scene == gameObject.scene) ? presentationAudienceBindings.PlayClosingApplauseAsync(cancellationToken) : Task.CompletedTask;
	}

	private async Task PlayStudyClosingAudioAsync(string resourcePath)
	{
		CancellationToken cancellationToken = lifetimeCancellation.Token;
		try
		{
			await PlayClosingApplauseAsync(cancellationToken);
			if ((bool)this && !AudienceExperiment.Aborted)
			{
				await PlayStudySurveyAnnouncement(resourcePath);
			}
		}
		catch (Exception ex) when (!(ex is OperationCanceledException))
		{
			study?.Record(new StudyEvent
			{
				event_type = "technical_error",
				source = "round_announcement",
				technical_error_code = ex.GetType().Name,
				time_sec = flowController.Clock.ElapsedSeconds
			});
		}
	}

	private async Task PlayStudySurveyAnnouncement(string resourcePath)
	{
		if (RehearUiLocalization.Language == "zh")
		{
			resourcePath = resourcePath.Replace("Study/Audio/", "Study/Audio/zh-CN/");
		}
		AudioClip announcement = Resources.Load<AudioClip>(resourcePath);
		if ((bool)announcement && (bool)timerAudioSource)
		{
			timerAudioSource.spatialBlend = 0f;
			timerAudioSource.clip = announcement;
			timerAudioSource.volume = 0.85f;
			timerAudioSource.Play();
			CancellationToken cancellationToken = lifetimeCancellation.Token;
			double stopAt = Time.realtimeSinceStartupAsDouble + (double)announcement.length + 0.5;
			while ((bool)timerAudioSource && timerAudioSource.isPlaying && Time.realtimeSinceStartupAsDouble < stopAt)
			{
				await Awaitable.NextFrameAsync(cancellationToken);
			}
		}
	}

	private async void FlushPeriodicEvcSegment(bool predictedBoundary)
	{
		int slideIndex = ((presentationManager != null) ? presentationManager.CurrentSlideIndex : 0);
		try
		{
			await flowController.FlushSegmentAsync(predictedBoundary ? "utterance_boundary" : null, slideIndex, lifetimeCancellation.Token, predictedBoundary);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			Debug.LogWarning("[EVC] 발표 음성 주기 전송 실패: " + ex2.Message);
		}
	}

	private void UpdateTimerDisplay()
	{
		if (timerText != null)
		{
			bool flag = qaManager != null && qaManager.IsQAPhaseActive;
			string text;
			if (hasStarted)
			{
				if (flag)
				{
					text = "Q&A";
				}
				else
				{
					text = (isTimerFinished ? "+" : string.Empty);
				}
			}
			else
			{
				text = StartPrompt;
			}
			bool flag2 = hasStarted && !flag;
			int num = (flag2 ? Mathf.FloorToInt(Mathf.Abs(timeRemaining)) : (-1));
			if (lastTimerText != timerText || text != lastTimerPrefix || num != lastTimerSecond)
			{
				lastTimerText = timerText;
				lastTimerPrefix = text;
				lastTimerSecond = num;
				timerText.enableAutoSizing = true;
				timerText.fontSizeMax = (hasStarted ? timerFontSize : startPromptFontSize);
				timerText.text = (flag2 ? $"{text}{num / 60:00}:{num % 60:00}" : text);
			}
			UpdateTimerWarning();
		}
	}

	private void FinishTimer()
	{
		timeRemaining = 0f;
		isTimerFinished = true;
		StopWarningSound();
		PlayTimeUpSound();
		if (qaButton != null)
		{
			qaButton.gameObject.SetActive(value: true);
		}
		XRPointerVisibility.SetVisible(visible: true);
	}

	public void TogglePause()
	{
		if (IsPaused)
		{
			ResumeGame();
		}
		else
		{
			PauseGame();
		}
	}

	public async void PauseGame()
	{
		if (!hasStarted || isStarting || isPaused || IsConfirmingSession || (study != null && isTimerFinished))
		{
			return;
		}
		wasRunningBeforePause = isRunning;
		isPaused = true;
		qaManager?.SetPaused(paused: true);
		isRunning = false;
		RefreshSessionButtons();
		if (pausePanel != null)
		{
			pausePanel.SetActive(value: true);
			pausePanel.transform.SetAsLastSibling();
		}
		XRPointerVisibility.SetVisible(visible: true);
		timerAudioSource?.Pause();
		if (flowController == null || !hasStarted || hasEnded)
		{
			return;
		}
		try
		{
			int slideIndex = ((presentationManager != null) ? presentationManager.CurrentSlideIndex : 0);
			await flowController.PauseAsync(slideIndex, lifetimeCancellation.Token);
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2)
		{
			Debug.LogWarning("[EVC] 일시정지 음성 전송 실패: " + ex2.Message);
		}
	}

	public async void ResumeGame()
	{
		if (isStarting || !isPaused || IsConfirmingSession)
		{
			return;
		}
		if (flowController != null && hasStarted && !hasEnded)
		{
			try
			{
				await flowController.ResumeAsync(lifetimeCancellation.Token);
			}
			catch (OperationCanceledException)
			{
				return;
			}
			catch (Exception ex2)
			{
				Exception exception = ex2;
				Debug.LogWarning("[EVC] 발표 재개 실패: " + exception.Message);
				ShowResumeError();
				return;
			}
			if (flowController.State != PresentationFlowState.Running)
			{
				ShowResumeError();
				return;
			}
			if (flowController.UsesSpeechPauseSegmentation)
			{
				nextEvcSegmentTime = Time.unscaledTime + EvcSegmentInterval;
			}
		}
		isRunning = wasRunningBeforePause && !hasEnded;
		isPaused = false;
		qaManager?.SetPaused(paused: false);
		RefreshSessionButtons();
		if (pausePanel != null)
		{
			pausePanel.SetActive(value: false);
		}
		XRPointerVisibility.SetVisible(!isRunning || isTimerFinished || isQAPhaseStarted);
		timerAudioSource?.UnPause();
	}

	private bool ConfirmAction(string title, string cancelLabel, string confirmLabel, Action action, Action onCancel = null)
	{
		if (actionConfirmed)
		{
			actionConfirmed = false;
			return true;
		}
		if (IsConfirmingSession || !pausePanel)
		{
			return false;
		}
		if ((bool)actionConfirmation)
		{
			if (Application.isPlaying)
			{
				UnityEngine.Object.Destroy(actionConfirmation);
			}
			else
			{
				UnityEngine.Object.DestroyImmediate(actionConfirmation);
			}
		}
		actionConfirmation = UnityEngine.Object.Instantiate(pausePanel, pausePanel.transform.parent);
		ResizeModalGlass(actionConfirmation, 320f);
		RegisterModalGlass(actionConfirmation);
		actionConfirmation.name = "Action confirmation";
		Transform[] componentsInChildren = actionConfirmation.GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform in componentsInChildren)
		{
			if (transform.name == "Resume helper glass" || transform.name == "pause-large")
			{
				transform.gameObject.SetActive(value: false);
			}
		}
		Button[] componentsInChildren2 = actionConfirmation.GetComponentsInChildren<Button>(includeInactive: true);
		if (componentsInChildren2.Length < 2)
		{
			UnityEngine.Object.Destroy(actionConfirmation);
			Debug.LogError("Confirmation requires two pause-panel buttons.");
			return false;
		}
		TMP_Text[] componentsInChildren3 = actionConfirmation.GetComponentsInChildren<TMP_Text>(includeInactive: true);
		foreach (TMP_Text tMP_Text in componentsInChildren3)
		{
			if (!tMP_Text.GetComponentInParent<Button>())
			{
				tMP_Text.text = (RehearUiLocalization.Source(tMP_Text).Contains("일시정지") ? title : "");
				if (tMP_Text.text == title)
				{
					PlaceConnectionElement(tMP_Text.rectTransform, -44f, 465f, 60f);
					tMP_Text.fontSize = 34f;
				}
			}
		}
		for (int k = 0; k < componentsInChildren2.Length; k++)
		{
			Button button = componentsInChildren2[k];
			button.onClick = new Button.ButtonClickedEvent();
			button.gameObject.SetActive(k < 2);
			if (k >= 2)
			{
				continue;
			}
			PlaceConnectionElement((RectTransform)button.transform, (k == 0) ? (-128f) : (-208f), 449f, 60f);
			button.interactable = true;
			TMP_Text componentInChildren = button.GetComponentInChildren<TMP_Text>(includeInactive: true);
			if ((bool)componentInChildren)
			{
				componentInChildren.text = ((k == 0) ? cancelLabel : confirmLabel);
			}
			if ((bool)componentInChildren)
			{
				CenterModalLabel(componentInChildren);
			}
			Material material = new Material(button.targetGraphic.material);
			modalMaterials.Add(material);
			material.SetVector("_PanelSize", new Vector4(449f, 60f, 0f, 0f));
			material.SetFloat("_UseBlur", 0f);
			material.SetFloat("_FillAlphaOffset", 0f);
			material.SetFloat("_BorderWidth", 0f);
			material.SetColor("_BorderColor", Color.white);
			button.targetGraphic.material = material;
			button.targetGraphic.color = ((k == 0) ? new Color32(0, 51, byte.MaxValue, byte.MaxValue) : new Color32(92, 96, 105, byte.MaxValue));
			Color white = Color.white;
			if ((bool)componentInChildren)
			{
				componentInChildren.color = white;
			}
			Image[] componentsInChildren4 = button.GetComponentsInChildren<Image>(includeInactive: true);
			foreach (Image image in componentsInChildren4)
			{
				if (image != button.targetGraphic)
				{
					image.gameObject.SetActive(value: false);
				}
			}
			ConfigureButtonHover(button);
			button.onClick.AddListener(() =>
			{
				GlobalButtonSound.Instance?.PlayClickSound(button.transform);
			});
		}
		confirmedAction = action;
		componentsInChildren2[0].onClick.AddListener(() =>
		{
			CancelActionConfirmation();
			onCancel?.Invoke();
		});
		componentsInChildren2[1].onClick.AddListener(() =>
		{
			Action action2 = confirmedAction;
			CancelActionConfirmation();
			actionConfirmed = true;
			action2?.Invoke();
			actionConfirmed = false;
		});
		if (pausePanel.activeSelf)
		{
			pausePanel.SetActive(value: false);
		}
		actionConfirmation.SetActive(value: true);
		RefreshModalGeometry(actionConfirmation);
		actionConfirmation.transform.SetAsLastSibling();
		RefreshSessionButtons();
		return false;
	}

	private static void CenterModalLabel(TMP_Text label)
	{
		label.rectTransform.anchorMin = Vector2.zero;
		label.rectTransform.anchorMax = Vector2.one;
		RectTransform rectTransform = label.rectTransform;
		Vector2 offsetMin = (label.rectTransform.offsetMax = Vector2.zero);
		rectTransform.offsetMin = offsetMin;
		label.alignment = TextAlignmentOptions.Center;
		label.color = Color.white;
	}

	private static void RefreshModalGeometry(GameObject panel)
	{
		RectTransform[] componentsInChildren = panel.GetComponentsInChildren<RectTransform>(includeInactive: true);
		foreach (RectTransform rectTransform in componentsInChildren)
		{
			rectTransform.ForceUpdateRectTransforms();
		}
		Graphic[] componentsInChildren2 = panel.GetComponentsInChildren<Graphic>(includeInactive: true);
		foreach (Graphic graphic in componentsInChildren2)
		{
			graphic.SetAllDirty();
		}
		TMP_Text[] componentsInChildren3 = panel.GetComponentsInChildren<TMP_Text>(includeInactive: true);
		foreach (TMP_Text tMP_Text in componentsInChildren3)
		{
			tMP_Text.ForceMeshUpdate(ignoreActiveState: true, forceTextReparsing: true);
		}
		CurvedUIVertexEffect[] componentsInChildren4 = panel.GetComponentsInChildren<CurvedUIVertexEffect>(includeInactive: true);
		foreach (CurvedUIVertexEffect curvedUIVertexEffect in componentsInChildren4)
		{
			curvedUIVertexEffect.SetDirty();
		}
		CurvedUITMP[] componentsInChildren5 = panel.GetComponentsInChildren<CurvedUITMP>(includeInactive: true);
		foreach (CurvedUITMP curvedUITMP in componentsInChildren5)
		{
			curvedUITMP.Dirty = true;
		}
		Canvas.ForceUpdateCanvases();
		Graphic[] componentsInChildren6 = panel.GetComponentsInChildren<Graphic>();
		foreach (Graphic graphic2 in componentsInChildren6)
		{
			graphic2.canvasRenderer.cull = false;
			graphic2.canvasRenderer.Clear();
			graphic2.SetAllDirty();
			graphic2.Rebuild(CanvasUpdate.PreRender);
		}
#if UNITY_EDITOR
		EditorApplication.QueuePlayerLoopUpdate();
		SceneView.RepaintAll();
#endif
	}

	private void RefreshPauseFinishAction()
	{
		if (!pausePanel)
		{
			return;
		}
		if (!pauseFinishButton)
		{
			Button[] componentsInChildren = pausePanel.GetComponentsInChildren<Button>(includeInactive: true);
			foreach (Button button in componentsInChildren)
			{
				if (button.name == "Stop")
				{
					pauseFinishButton = button;
					break;
				}
			}
			if (!pauseFinishButton)
			{
				return;
			}
			pauseFinishButton.onClick = new Button.ButtonClickedEvent();
			pauseFinishButton.onClick.AddListener(StopSession);
		}
		TMP_Text componentInChildren = pauseFinishButton.GetComponentInChildren<TMP_Text>(includeInactive: true);
		if ((bool)componentInChildren)
		{
			componentInChildren.text = "세션 종료";
			CenterModalLabel(componentInChildren);
		}
		Image[] componentsInChildren2 = pauseFinishButton.GetComponentsInChildren<Image>(includeInactive: true);
		foreach (Image image in componentsInChildren2)
		{
			if (image != pauseFinishButton.targetGraphic)
			{
				image.gameObject.SetActive(value: false);
			}
		}
		if ((bool)pauseFinishButton.targetGraphic)
		{
			if (!pauseFinishMaterial)
			{
				pauseFinishMaterial = new Material(endPresentationButton ? endPresentationButton.targetGraphic.material : pauseFinishButton.targetGraphic.material);
				modalMaterials.Add(pauseFinishMaterial);
				Vector2 size = ((RectTransform)pauseFinishButton.transform).rect.size;
				pauseFinishMaterial.SetVector("_PanelSize", new Vector4(size.x, size.y, 0f, 0f));
				pauseFinishMaterial.SetFloat("_Radius", size.y * 0.5f);
				pauseFinishMaterial.SetFloat("_UseBlur", 0f);
				pauseFinishMaterial.SetFloat("_BorderWidth", 0f);
				pauseFinishMaterial.SetFloat("_FillAlphaOffset", 0f);
			}
			pauseFinishButton.targetGraphic.material = pauseFinishMaterial;
			ConfigureButtonHover(pauseFinishButton, new Color32(92, 96, 105, byte.MaxValue));
			if (pauseFinishButton.targetGraphic is Image image2)
			{
				image2.sprite = null;
				image2.type = Image.Type.Simple;
			}
		}
		RectTransform rectTransform = (RectTransform)pauseFinishButton.transform;
		rectTransform.anchoredPosition = new Vector2(rectTransform.anchoredPosition.x, -351f);
		Button[] componentsInChildren3 = pausePanel.GetComponentsInChildren<Button>(includeInactive: true);
		foreach (Button button2 in componentsInChildren3)
		{
			if (button2.name != "Restart" || !button2.targetGraphic)
			{
				continue;
			}
			if (experimentRound > 0)
			{
				button2.gameObject.SetActive(value: false);
				continue;
			}
			if (!pauseRestartMaterial)
			{
				pauseRestartMaterial = new Material(pauseFinishMaterial);
				modalMaterials.Add(pauseRestartMaterial);
				Vector2 size2 = ((RectTransform)button2.transform).rect.size;
				pauseRestartMaterial.SetVector("_PanelSize", new Vector4(size2.x, size2.y, 0f, 0f));
				pauseRestartMaterial.SetFloat("_FillAlphaOffset", 1f);
				pauseRestartMaterial.SetFloat("_BorderWidth", 2f);
				pauseRestartMaterial.SetColor("_BorderColor", ((Color)new Color32(53, 56, 65, byte.MaxValue)).linear);
			}
			button2.targetGraphic.material = pauseRestartMaterial;
			button2.targetGraphic.color = Color.white;
			if (button2.targetGraphic is Image image3)
			{
				image3.sprite = null;
				image3.type = Image.Type.Simple;
			}
			TMP_Text[] componentsInChildren4 = button2.GetComponentsInChildren<TMP_Text>(includeInactive: true);
			foreach (TMP_Text tMP_Text in componentsInChildren4)
			{
				tMP_Text.color = new Color32(53, 56, 65, byte.MaxValue);
			}
			Image[] componentsInChildren5 = button2.GetComponentsInChildren<Image>(includeInactive: true);
			foreach (Image image4 in componentsInChildren5)
			{
				if (image4 != button2.targetGraphic)
				{
					image4.color = new Color32(53, 56, 65, byte.MaxValue);
				}
			}
		}
		TMP_Text[] componentsInChildren6 = pausePanel.GetComponentsInChildren<TMP_Text>(includeInactive: true);
		foreach (TMP_Text tMP_Text2 in componentsInChildren6)
		{
			if (!tMP_Text2.GetComponentInParent<Button>() && RehearUiLocalization.Source(tMP_Text2).StartsWith("그립 버튼"))
			{
				tMP_Text2.text = "그립 버튼으로 계속 발표";
			}
		}
		Transform[] componentsInChildren7 = pausePanel.GetComponentsInChildren<Transform>(includeInactive: true);
		foreach (Transform transform in componentsInChildren7)
		{
			if (transform.name == "Resume helper glass")
			{
				transform.gameObject.SetActive(value: false);
			}
		}
		pauseFinishButton.interactable = !isStarting && !IsConfirmingSession;
	}

	public void FinishPresentationOrSession()
	{
		StopSession();
	}

	private void ConfigurePodiumQaButton()
	{
		PodiumScriptToggle podiumScriptToggle = UnityEngine.Object.FindFirstObjectByType<PodiumScriptToggle>(FindObjectsInactive.Include);
		if (!podiumScriptToggle || !podiumScriptToggle.label)
		{
			return;
		}
		Button componentInParent = podiumScriptToggle.label.GetComponentInParent<Button>(includeInactive: true);
		if (!componentInParent || !presentationManager || !presentationManager.deskScreen)
		{
			return;
		}
		RectTransform rectTransform = (RectTransform)componentInParent.transform;
		RectTransform rectTransform2 = (RectTransform)endPresentationButton.transform;
		if (rectTransform2.parent != rectTransform.parent)
		{
			rectTransform2.SetParent(rectTransform.parent, worldPositionStays: false);
		}
		rectTransform2.localScale = rectTransform.localScale;
		Vector2 vector = (rectTransform2.sizeDelta = new Vector2(250f, 96f));
		PlacePodiumEndButton(rectTransform2, presentationManager.deskScreen.rectTransform);
		Transform transform = rectTransform.Find("Action dock extension");
		if ((bool)transform)
		{
			transform.gameObject.SetActive(value: false);
		}
		Canvas canvas = rectTransform2.GetComponent<Canvas>();
		if (!canvas)
		{
			canvas = rectTransform2.gameObject.AddComponent<Canvas>();
		}
		canvas.renderMode = RenderMode.WorldSpace;
		canvas.worldCamera = rectTransform.GetComponent<Canvas>().worldCamera;
		CurvedUISettings component = rectTransform2.GetComponent<CurvedUISettings>();
		if (!component)
		{
			component = rectTransform2.gameObject.AddComponent<CurvedUISettings>();
			component.Angle = 1;
			CurvedUISettings curvedUISettings = component;
			bool interactable = (component.BlocksRaycasts = true);
			curvedUISettings.Interactable = interactable;
			rectTransform2.gameObject.AddComponent<CurvedUIRaycaster>();
			component.AddEffectToChildren();
		}
		TMP_Text componentInChildren = endPresentationButton.GetComponentInChildren<TMP_Text>(includeInactive: true);
		if ((bool)componentInChildren)
		{
			componentInChildren.font = podiumScriptToggle.label.font;
			componentInChildren.fontSharedMaterial = podiumScriptToggle.label.fontSharedMaterial;
			componentInChildren.fontStyle = podiumScriptToggle.label.fontStyle;
			componentInChildren.fontWeight = podiumScriptToggle.label.fontWeight;
			componentInChildren.fontSize = Mathf.Max(27f, podiumScriptToggle.label.fontSize);
			componentInChildren.enableAutoSizing = false;
			float fontSizeMin = (componentInChildren.fontSizeMax = componentInChildren.fontSize);
			componentInChildren.fontSizeMin = fontSizeMin;
			componentInChildren.textWrappingMode = TextWrappingModes.NoWrap;
			CenterModalLabel(componentInChildren);
		}
		if ((bool)endPresentationButton.targetGraphic)
		{
			if (endPresentationButton.targetGraphic is Image image)
			{
				image.sprite = null;
				image.type = Image.Type.Simple;
				image.pixelsPerUnitMultiplier = 1f;
			}
			ConfigureButtonHover(endPresentationButton, new Color32(92, 96, 105, byte.MaxValue));
			CurvedUIRaycaster.WidenButtonHitArea(endPresentationButton);
			if (!podiumEndMaterial)
			{
				podiumEndMaterial = new Material(podiumScriptToggle.background ? podiumScriptToggle.background.material : componentInParent.targetGraphic.material);
				modalMaterials.Add(podiumEndMaterial);
				podiumEndMaterial.SetVector("_PanelSize", new Vector4(vector.x, vector.y, 0f, 0f));
				podiumEndMaterial.SetFloat("_Radius", vector.y * 0.5f);
				podiumEndMaterial.SetFloat("_UseBlur", 0f);
				podiumEndMaterial.SetFloat("_BorderWidth", 0f);
				podiumEndMaterial.SetFloat("_FillAlphaOffset", 0f);
			}
			endPresentationButton.targetGraphic.material = podiumEndMaterial;
		}
		Transform transform2 = rectTransform2.Find("Finish action mount");
		if ((bool)transform2)
		{
			transform2.gameObject.SetActive(value: false);
		}
	}

	private void PositionPodiumButtons(RectTransform slide)
	{
		if ((bool)startPresentationButton && startPresentationButton.transform.parent is RectTransform rectTransform && rectTransform.parent == slide.parent && rectTransform.name == "Presentation Controls")
		{
			PlacePodiumStartButton(rectTransform, slide);
		}
		if ((bool)podiumEndMaterial && (bool)endPresentationButton && endPresentationButton.transform is RectTransform button)
		{
			PlacePodiumEndButton(button, slide);
		}
	}

	public static void PlacePodiumStartButton(RectTransform controls, RectTransform slide)
	{
		PlacePodiumButton(controls, slide, 0.032f);
	}

	public static void PlacePodiumEndButton(RectTransform button, RectTransform slide)
	{
		PlacePodiumButton(button, slide, 0.06f);
	}

	private static void PlacePodiumButton(RectTransform button, RectTransform slide, float gapAboveSlideMetres)
	{
		button.rotation = slide.rotation;
		Vector3 vector = slide.TransformPoint(new Vector3(slide.rect.center.x, slide.rect.yMax, 0f));
		Vector3 vector2 = button.TransformPoint(new Vector3(button.rect.center.x, button.rect.yMin, 0f));
		button.position += vector - vector2 + slide.up * gapAboveSlideMetres;
	}

	private void ResizeModalGlass(GameObject panel, float height)
	{
		Image[] componentsInChildren = panel.GetComponentsInChildren<Image>(includeInactive: true);
		foreach (Image image in componentsInChildren)
		{
			if (!(image.name != "Pause glass"))
			{
				RectTransform rectTransform = image.rectTransform;
				rectTransform.anchoredPosition -= Vector2.up * (rectTransform.rect.height - height) * 0.5f;
				rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
				Material material = new Material(image.material);
				modalMaterials.Add(material);
				material.SetVector("_PanelSize", new Vector4(rectTransform.rect.width, height, 0f, 0f));
				image.material = material;
				image.SetAllDirty();
				break;
			}
		}
	}

	private void RegisterModalGlass(GameObject panel)
	{
		TranslucentImage[] componentsInChildren = panel.GetComponentsInChildren<TranslucentImage>(includeInactive: true);
		foreach (TranslucentImage translucentImage in componentsInChildren)
		{
			if ((bool)translucentImage.source)
			{
				TutorialBlurCameraSync component = translucentImage.source.GetComponent<TutorialBlurCameraSync>();
				if ((bool)component)
				{
					component.RegisterPanels(panel);
				}
				break;
			}
		}
	}

	private void CancelActionConfirmation()
	{
		if ((bool)actionConfirmation)
		{
			actionConfirmation.SetActive(value: false);
		}
		confirmedAction = null;
		if (isPaused && (bool)pausePanel)
		{
			pausePanel.SetActive(value: true);
		}
		RefreshSessionButtons();
	}

	private void ShowResumeError()
	{
		if (!pausePanel)
		{
			return;
		}
		TMP_Text[] componentsInChildren = pausePanel.GetComponentsInChildren<TMP_Text>(includeInactive: true);
		foreach (TMP_Text tMP_Text in componentsInChildren)
		{
			if (!tMP_Text.GetComponentInParent<Button>() && (RehearUiLocalization.Source(tMP_Text).Contains("여기에서") || RehearUiLocalization.Source(tMP_Text).Contains("그립 버튼")))
			{
				tMP_Text.text = "연결 실패\n그립 버튼으로 다시 시도";
			}
		}
	}

	public void RestartSession()
	{
		if (experimentRound <= 0 && ConfirmAction("처음부터 다시 할까요?", "취소", "다시 시작", RestartSession))
		{
			flowController?.StopFlow();
			SceneManager.LoadScene(SceneManager.GetActiveScene().name);
		}
	}

	public void StopSession()
	{
		if (ConfirmAction("세션을 종료할까요?", "취소", "세션 종료", StopSession))
		{
			if (study != null)
			{
				UnityEngine.Object.FindFirstObjectByType<PresentationAudienceBindings>()?.CloseStudyPlayback("study_aborted");
			}
			flowController?.StopFlow();
			if (study != null)
			{
				AudienceExperiment.AbortStudy("operator_abort");
				SceneManager.LoadScene("Scene_Study");
				return;
			}
			AudienceExperiment.Clear();
			PlayerPrefs.SetInt("ShowSessionReadyOnLoad", 1);
			PlayerPrefs.Save();
			SceneManager.LoadScene("Scene_00");
		}
	}

	public void FinishUnavailableQuestions()
	{
		if (isGeneratingQuestions || flowController == null || !flowController.CanFinishWithoutQuestions)
			return;
		isQAPhaseStarted = true;
		flowController.PrepareFinishWithoutQuestions();
		qaManager?.PrepareFinishWithoutQuestions(qaButton, "question_generation_unavailable");
		qaManager?.OnActionButtonClick();
	}

	public void StartQA()
	{
		StopTimerAudio();
		XRPointerVisibility.SetVisible(visible: true);
		SetScriptPanelVisible(visible: false);
		qaManager?.StartQAPhase(qaButton);
		UpdateTimerDisplay();
	}

	public void CloseScriptPanel()
	{
		SetScriptPanelVisible(visible: false);
	}

	public void OpenScriptPanel()
	{
		if (scriptPanel != null)
		{
			SetScriptPanelVisible(!scriptPanel.activeSelf);
		}
	}

	private void SetScriptPanelVisible(bool visible)
	{
		visible &= CanUseScript;
		if (scriptPanel != null)
		{
			scriptPanel.SetActive(visible);
		}
		if (scriptButtonText == null)
		{
			GameObject gameObject = GameObject.Find("Btn_Script");
			if (gameObject != null)
			{
				scriptButtonText = gameObject.GetComponentInChildren<TextMeshProUGUI>(includeInactive: true);
			}
		}
		if (scriptButtonText != null)
		{
			scriptButtonText.text = (visible ? "대본 숨기기" : "대본 보기");
		}
	}

	private void UpdateTimerWarning()
	{
		if (timerText == null)
		{
			return;
		}
		if (!hasStarted || hasEnded || isQAPhaseStarted || (qaManager != null && qaManager.IsQAPhaseActive) || (!isTimerFinished && !(timeRemaining <= warningStartSeconds)))
		{
			timerText.color = normalTimerColor;
			return;
		}
		Color color = warningColor;
		if (isTimerFinished && Mathf.Repeat(Time.unscaledTime, 1f) >= 0.65f)
		{
			color.a = 0f;
		}
		timerText.color = color;
	}

	private void UpdateTimerAudio()
	{
		if (!warningAnnounced && !(timerAudioSource == null) && !(timeWarningClip == null) && !isTimerFinished && !(timeRemaining <= 0f) && !(timeRemaining > warningStartSeconds))
		{
			timerAudioSource.Stop();
			timerAudioSource.clip = null;
			timerAudioSource.loop = false;
			timerAudioSource.volume = 1f;
			PlayTimerEffect(timeWarningClip, warningSoundVolume);
			warningAnnounced = true;
		}
	}

	private void StopWarningSound()
	{
		if (!(timerAudioSource == null))
		{
			timerAudioSource.Stop();
			timerAudioSource.loop = false;
			timerAudioSource.clip = null;
		}
	}

	private void PlayTimeUpSound()
	{
		if (!(timerAudioSource == null) && !(timeUpClip == null))
		{
			PlayTimerEffect(timeUpClip, timeUpSoundVolume);
		}
	}

	private void PlayTimerEffect(AudioClip clip, float volume)
	{
		timerAudioSource.volume = 1f;
		timerAudioSource.spatialBlend = 1f;
		timerAudioSource.dopplerLevel = 0f;
		timerAudioSource.rolloffMode = AudioRolloffMode.Linear;
		timerAudioSource.minDistance = 2f;
		timerAudioSource.maxDistance = 12f;
		timerAudioSource.PlayOneShot(clip, volume);
	}

	private void StopTimerAudio()
	{
		if (timerAudioSource != null)
		{
			timerAudioSource.Stop();
			timerAudioSource.loop = false;
			timerAudioSource.clip = null;
		}
	}

	public void SkipPresentation()
	{
		timeRemaining = 10f;
	}

	private void OnSlideChanged(int slideIndex)
	{
		testScriptScroller?.ShowTestSlide(slideIndex);
		study?.Record(new StudyEvent
		{
			event_type = "slide_changed",
			slide_index = slideIndex,
			time_sec = (flowController?.Clock.ElapsedSeconds ?? 0.0)
		});
		flowController?.MarkSlideTransition(slideIndex);
	}

	private void OnDestroy()
	{
		if (study != null && AudienceExperiment.IsStudyRound(gameObject.scene.name))
		{
			AudienceExperiment.AbortStudy("presentation_unloaded");
		}
		foreach (Material modalMaterial in modalMaterials)
		{
			if ((bool)modalMaterial)
			{
				if (Application.isPlaying)
				{
					UnityEngine.Object.Destroy(modalMaterial);
				}
				else
				{
					UnityEngine.Object.DestroyImmediate(modalMaterial);
				}
			}
		}
		StopTimerAudio();
		if (presentationManager != null)
		{
			presentationManager.SlideChanged -= OnSlideChanged;
		}
		lifetimeCancellation?.Cancel();
		lifetimeCancellation?.Dispose();
	}
}
