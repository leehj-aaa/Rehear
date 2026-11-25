using Rehear.Evc.Audio;
using Rehear.Evc.Presentation;
using System.Collections;
using System.Threading.Tasks;
using System.Threading;
using System;
using TMPro;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.UI;
using UnityEngine;

public class TutorialManager : MonoBehaviour
{
	private enum TutorialStep
	{
		ControllerGuide,
		PracticeIntro,
		TriggerPractice,
		SlidePractice,
		RearSlidePractice,
		ScriptPractice,
		PausePractice,
		PauseResumePractice,
		Complete,
		LaserPractice,
		ConfirmRearLaser,
		SpeechPractice
	}

	[Header("Common UI")]
	[SerializeField]
	private Image stageImage;

	[SerializeField]
	private TutorialFigmaView figmaView;

	[SerializeField]
	private Image progressImage;

	[SerializeField]
	private Button primaryButton;

	[SerializeField]
	private TMP_Text primaryButtonText;

	[SerializeField]
	private Button secondaryButton;

	[SerializeField]
	private TMP_Text secondaryButtonText;

	[Header("Stage Sprites")]
	[SerializeField]
	private Sprite controllerGuideSprite;

	[SerializeField]
	private Sprite tutorial1Sprite;

	[SerializeField]
	private Sprite tutorial2Sprite;

	[SerializeField]
	private Sprite tutorial3Sprite;

	[SerializeField]
	private Sprite tutorial3RearSprite;

	[SerializeField]
	private Sprite tutorial4Sprite;

	[SerializeField]
	private Sprite tutorial5Sprite;

	[SerializeField]
	private Sprite tutorial6Sprite;

	[Header("Tutorial TTS")]
	[SerializeField]
	private AudioSource tutorialTtsAudioSource;

	[SerializeField]
	private AudioClip controllerGuideTts;

	[SerializeField]
	private AudioClip tutorial1Tts;

	[SerializeField]
	private AudioClip tutorial2Tts;

	[SerializeField]
	private AudioClip tutorial3Tts;

	[SerializeField]
	private AudioClip tutorial3RearTts;

	[SerializeField]
	private AudioClip laserPracticeTts;

	[SerializeField]
	private AudioClip rearLaserConfirmationTts;

	[SerializeField]
	private AudioClip tutorial4Tts;

	[SerializeField]
	private AudioClip tutorial5Tts;

	[SerializeField]
	private AudioClip tutorial5_1Tts;

	[SerializeField]
	private AudioClip tutorial6Tts;

	[Header("Progress Sprites")]
	[SerializeField]
	private Sprite progress0Sprite;

	[SerializeField]
	private Sprite progress1Sprite;

	[SerializeField]
	private Sprite progress2Sprite;

	[SerializeField]
	private Sprite progress3Sprite;

	[SerializeField]
	private Sprite progress4Sprite;

	[Header("Practice Objects")]
	[SerializeField]
	private GameObject tutorial5_1Object;

	[SerializeField]
	private GameObject timerStopPanel;

	[SerializeField]
	private GameObject scriptPanel;

	[SerializeField]
	private PresentationManager presentationManager;

	[SerializeField]
	private ScriptScroller scriptScroller;

	[SerializeField]
	private GameObject practiceAudience;

	[Header("Quest 3 Controller Tutorial")]
	[SerializeField]
	private Quest3TutorialControllerVisual controllerVisual;

	[SerializeField]
	private TutorialControlGuideView controlGuide;

	[SerializeField]
	[Min(1.35f)]
	private float demonstrationDuration = 1.35f;

	[Header("Practice Feedback Sound")]
	[SerializeField]
	private AudioSource practiceAudioSource;

	[SerializeField]
	private AudioClip stickInputSound;

	[SerializeField]
	private AudioClip gripInputSound;

	[SerializeField]
	private AudioClip stepSuccessSound;

	[SerializeField]
	private AudioClip speechApplauseSound;

	[SerializeField]
	private AudioClip triggerPromptSound;

	[SerializeField]
	private AudioClip triggerInputSound;

	[SerializeField]
	private AudioClip scriptBoundarySound;

	[SerializeField]
	private AudioClip slideBoundarySound;

	[SerializeField]
	private TMP_Text scriptRemainingText;

	[SerializeField]
	[Range(0f, 1f)]
	private float triggerPromptVolume = 0.35f;

	[SerializeField]
	[Range(0f, 1f)]
	private float inputSoundVolume = 0.7f;

	[SerializeField]
	[Range(0f, 1f)]
	private float successSoundVolume = 0.8f;

	[Header("Rear View Detection")]
	[SerializeField]
	private Transform xrCamera;

	[SerializeField]
	private Transform rearSlideTarget;

	[SerializeField]
	[Range(10f, 90f)]
	private float rearFacingAngle = 45f;

	[Header("Input")]
	[SerializeField]
	[Range(0.5f, 0.95f)]
	private float pressThreshold = 0.7f;

	[SerializeField]
	[Range(0.05f, 0.5f)]
	private float releaseThreshold = 0.3f;

	[SerializeField]
	private int requiredPracticeCount = 3;

	[Header("Scenes")]
	[FormerlySerializedAs("pinSceneName")]
	[SerializeField]
	private string presentationSceneName = "Scene_02_Presentation";

	[SerializeField]
	private bool runAudienceExperiment;

	private TutorialStep currentStep;

	private InputAction stickAction;

	private InputAction gripAction;

	private bool stickLatched;

	private int practiceCount;

	private bool scriptCompletionPending;

	private bool slideCompletionPending;

	private float slideCompletionAt;

	private float scriptCompletionAt;

	private float lastButtonTime = -10f;

	private Transform tutorialRig;

	private Vector3 authoredRigPosition;

	private float authoredRigYaw;

	private bool demonstrating;

	private float demonstrationReadyAt;

	private InputAction triggerAction;

	private SlideLaserPointer slideLaser;

	private float laserPracticeHeld;

	private Vector2? rearLaserStart;

	private bool rearLaserMoved;

	private bool enteringPresentation;

	private Coroutine speechPractice;

	private CancellationTokenSource speechPermission;

	private TutorialSpeechInput speechInput;

	private AudienceAnimationPlayer[] practiceAudiencePlayers;

	private AudioSource speechApplauseSource;

	private bool speechContinueAvailable;

	private bool speechContinuePressed;

	private void Awake()
	{
		FindAndRememberTutorialRig();
		if ((bool)practiceAudioSource)
		{
			practiceAudioSource.spatialBlend = 1f;
			practiceAudioSource.dopplerLevel = 0f;
		}
		if ((bool)tutorialTtsAudioSource)
		{
			tutorialTtsAudioSource.spatialBlend = 0f;
		}
		if (RehearUiLocalization.Language == "zh")
		{
			controllerGuideTts = TutorialNarration("ControllerGuide");
			tutorial1Tts = TutorialNarration("PracticeIntro");
			tutorial2Tts = TutorialNarration("Trigger");
			tutorial3Tts = TutorialNarration("FrontSlides");
			tutorial3RearTts = TutorialNarration("RearSlides");
			laserPracticeTts = TutorialNarration("Laser");
			rearLaserConfirmationTts = TutorialNarration("RearLaser");
			tutorial4Tts = TutorialNarration("Script");
			tutorial5Tts = TutorialNarration("Pause");
			tutorial5_1Tts = TutorialNarration("Resume");
			tutorial6Tts = TutorialNarration("Complete");
		}
		else
		{
			if (!laserPracticeTts) laserPracticeTts = TutorialNarration("Laser");
			if (!rearLaserConfirmationTts) rearLaserConfirmationTts = TutorialNarration("RearLaser");
		}
		stickAction = new InputAction("Tutorial Stick", InputActionType.Value, null, null, null, "Vector2");
		stickAction.AddBinding("<XRController>{RightHand}/primary2DAxis");
		stickAction.AddBinding("<Gamepad>/rightStick");
		stickAction.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow")
			.With("Left", "<Keyboard>/leftArrow")
			.With("Right", "<Keyboard>/rightArrow");
		gripAction = new InputAction("Tutorial Grip", InputActionType.Button);
		gripAction.AddBinding("<XRController>{RightHand}/gripButton");
		gripAction.AddBinding("<Keyboard>/p");
		gripAction.performed += OnGripPerformed;
		triggerAction = new InputAction("Tutorial Trigger Release", InputActionType.Button, "<XRController>{RightHand}/triggerButton");
	}

	private void Start()
	{
		Time.timeScale = 1f;
		slideLaser = (presentationManager ? presentationManager.GetSlideLaser() : null);
		if ((bool)slideLaser)
		{
			slideLaser.AllowAim = () => (bool)this && isActiveAndEnabled && (currentStep == TutorialStep.LaserPractice || currentStep == TutorialStep.ConfirmRearLaser);
		}
		RehearUIReticle.InstallPresentationRays(gameObject.scene, showAimGuide: true, slideLaser);
		StartCoroutine(StabilizeTutorialRig());
		if (timerStopPanel != null)
		{
			timerStopPanel.SetActive(value: false);
		}
		if (tutorial5_1Object != null)
		{
			tutorial5_1Object.SetActive(value: false);
		}
		if (scriptPanel != null)
		{
			scriptPanel.SetActive(value: false);
		}
		ShowControllerGuide();
		if (speechApplauseSound && speechApplauseSound.loadState == AudioDataLoadState.Unloaded)
			speechApplauseSound.LoadAudioData();
		AudienceExperiment.PrepareStudyDecksFromTutorial();
	}

	private void FindAndRememberTutorialRig()
	{
		if (xrCamera == null && Camera.main != null)
		{
			xrCamera = Camera.main.transform;
		}
		Transform parent = xrCamera;
		while (parent != null)
		{
			if (parent.name.Contains("XR Origin"))
			{
				tutorialRig = parent;
				break;
			}
			parent = parent.parent;
		}
		if (tutorialRig == null)
		{
			return;
		}
		authoredRigPosition = tutorialRig.position;
		authoredRigYaw = tutorialRig.eulerAngles.y;
		CharacterController component = tutorialRig.GetComponent<CharacterController>();
		if (component != null)
		{
			component.enabled = false;
		}
		MonoBehaviour[] componentsInChildren = tutorialRig.GetComponentsInChildren<MonoBehaviour>(includeInactive: true);
		foreach (MonoBehaviour monoBehaviour in componentsInChildren)
		{
			if (!(monoBehaviour == null))
			{
				string text = monoBehaviour.GetType().Name;
				if (text.Contains("MoveProvider") || text.Contains("CharacterControllerDriver") || text.Contains("GravityProvider"))
				{
					monoBehaviour.enabled = false;
				}
			}
		}
	}

	private IEnumerator StabilizeTutorialRig()
	{
		yield return null;
		yield return null;
		yield return null;
		if (!(tutorialRig == null) && !(xrCamera == null))
		{
			float yawDelta = Mathf.DeltaAngle(xrCamera.eulerAngles.y, authoredRigYaw);
			tutorialRig.RotateAround(xrCamera.position, Vector3.up, yawDelta);
			Vector3 planarOffset = xrCamera.position - tutorialRig.position;
			planarOffset.y = 0f;
			tutorialRig.position = new Vector3(authoredRigPosition.x - planarOffset.x, authoredRigPosition.y, authoredRigPosition.z - planarOffset.z);
			Debug.Log("[튜토리얼] 플레이어 시작 위치와 방향을 자동 보정했습니다.");
		}
	}

	private void OnEnable()
	{
		stickAction?.Enable();
		gripAction?.Enable();
		triggerAction?.Enable();
	}

	private void OnDisable()
	{
		if (speechPractice != null)
		{
			StopCoroutine(speechPractice);
		}
		speechPractice = null;
		StopSpeechInput();
		StopPracticeApplause();
		stickAction?.Disable();
		gripAction?.Disable();
		triggerAction?.Disable();
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
	}

	private void OnDestroy()
	{
		if (gripAction != null)
		{
			gripAction.performed -= OnGripPerformed;
		}
		stickAction?.Dispose();
		gripAction?.Dispose();
		triggerAction?.Dispose();
	}

	private void PlayTutorialTts(AudioClip clip)
	{
		if (tutorialTtsAudioSource && clip && (tutorialTtsAudioSource.clip != clip || !tutorialTtsAudioSource.isPlaying))
		{
			tutorialTtsAudioSource.Stop();
			tutorialTtsAudioSource.clip = clip;
			tutorialTtsAudioSource.Play();
		}
	}

	private static AudioClip TutorialNarration(string key)
	{
		string language = RehearUiLocalization.Language == "zh" ? "zh-CN" : "ko-KR";
		return Resources.Load<AudioClip>($"Study/Audio/{language}/{key}");
	}

	private void Update()
	{
		if (currentStep == TutorialStep.LaserPractice)
		{
			UpdateLaserPractice(Time.unscaledDeltaTime);
		}
		else if (currentStep == TutorialStep.ConfirmRearLaser)
		{
			UpdateRearLaserConfirmation();
		}
		else
		{
			if (ProcessDemonstration(Time.unscaledTime) || ProcessSlideCompletion(Time.unscaledTime) || ProcessScriptCompletion(Time.unscaledTime))
			{
				return;
			}
			if (currentStep != TutorialStep.SlidePractice && currentStep != TutorialStep.RearSlidePractice && currentStep != TutorialStep.ScriptPractice)
			{
				stickLatched = false;
				return;
			}
			if (currentStep == TutorialStep.RearSlidePractice && !IsLookingAtRearSlide())
			{
				stickLatched = true;
				return;
			}
			Vector2 vector = stickAction.ReadValue<Vector2>();
			float num = Mathf.Max(Mathf.Abs(vector.x), Mathf.Abs(vector.y));
			if (stickLatched)
			{
				if (num <= releaseThreshold)
				{
					stickLatched = false;
				}
			}
			else
			{
				if (num < pressThreshold)
				{
					return;
				}
				if (currentStep == TutorialStep.SlidePractice || currentStep == TutorialStep.RearSlidePractice)
				{
					if (!(Mathf.Abs(vector.x) <= Mathf.Abs(vector.y)))
					{
						stickLatched = true;
						HandleSlidePracticeInput(vector.x);
					}
				}
				else if (!(Mathf.Abs(vector.y) <= Mathf.Abs(vector.x)))
				{
					stickLatched = true;
					HandleScriptPracticeInput(vector.y);
				}
			}
		}
	}

	internal void OnSlideArrowClicked(bool next)
	{
		if (isActiveAndEnabled && currentStep == TutorialStep.SlidePractice)
		{
			HandleSlidePracticeInput(next ? 1f : (-1f));
		}
	}

	private bool HandleSlidePracticeInput(float direction)
	{
		if (demonstrating || slideCompletionPending || !presentationManager || direction == 0f)
		{
			return false;
		}
		RawImage rawImage = ((currentStep == TutorialStep.RearSlidePractice) ? presentationManager.slideScreen : presentationManager.deskScreen);
		if (!rawImage || !rawImage.isActiveAndEnabled)
		{
			return false;
		}
		if (!((direction > 0f) ? presentationManager.TryNextSlide() : presentationManager.TryPrevSlide()))
		{
			if (presentationManager.IsAtSlideBoundary(direction > 0f))
			{
				PlayPracticeSound(slideBoundarySound, 0.35f, rawImage.transform);
			}
			return false;
		}
		PlayPracticeSound(stickInputSound, inputSoundVolume, rawImage.transform);
		practiceCount++;
		if (practiceCount >= requiredPracticeCount)
		{
			slideCompletionPending = true;
			slideCompletionAt = Time.unscaledTime + 0.2f;
		}
		return true;
	}

	private bool ProcessSlideCompletion(float now)
	{
		if (!slideCompletionPending)
		{
			return false;
		}
		if (now >= slideCompletionAt)
		{
			slideCompletionPending = false;
			if (currentStep == TutorialStep.SlidePractice)
			{
				BeginDemonstration(TutorialStep.RearSlidePractice);
			}
			else if (currentStep == TutorialStep.RearSlidePractice)
			{
				ShowLaserPractice();
			}
		}
		return true;
	}

	private void ShowLaserPractice()
	{
		if (!slideLaser || !controlGuide)
		{
			BeginDemonstration(TutorialStep.PausePractice);
			return;
		}
		currentStep = TutorialStep.LaserPractice;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.LaserButtonB);
		laserPracticeHeld = 0f;
		rearLaserStart = null;
		rearLaserMoved = false;
		figmaView?.Show(-1);
		if ((bool)stageImage)
		{
			stageImage.gameObject.SetActive(value: false);
		}
		if ((bool)progressImage)
		{
			progressImage.gameObject.SetActive(value: false);
		}
		if ((bool)tutorialTtsAudioSource)
		{
			tutorialTtsAudioSource.Stop();
		}
		controlGuide.Show("레이저 포인터 연습", "오른손 B 버튼을 누른 채 앞 슬라이드를 가리키세요.\n누르는 동안 뒤 벽면에 빨간 점이 보여요.");
		PlayTutorialTts(laserPracticeTts);
	}

	private void UpdateLaserPractice(float deltaTime)
	{
		if (laserPracticeHeld < 0.75f)
		{
			laserPracticeHeld = (((bool)slideLaser && slideLaser.HasHit) ? (laserPracticeHeld + deltaTime) : 0f);
		}
		if (laserPracticeHeld >= 0.75f)
		{
			currentStep = TutorialStep.ConfirmRearLaser;
			controlGuide.Show("뒤 벽면의 빨간 점을 확인하세요", "B 버튼을 누른 채 앞 슬라이드를 가리키고 뒤 벽면을 보세요.\n손목을 움직여 빨간 점이 따라오는지 확인하세요.");
			PlayTutorialTts(rearLaserConfirmationTts);
		}
	}

	private bool IsTutorialNarrationPlaying(AudioClip clip)
	{
		return (bool)clip && (bool)tutorialTtsAudioSource && tutorialTtsAudioSource.clip == clip && tutorialTtsAudioSource.isPlaying;
	}

	private void UpdateRearLaserConfirmation()
	{
		if (rearLaserMoved)
		{
			BeginDemonstration(TutorialStep.PausePractice);
			return;
		}
		if (!slideLaser || !IsLookingAtRearSlide() || !slideLaser.TryGetWallFocus(out var focus, out var worldPoint) || !xrCamera.TryGetComponent<Camera>(out var component))
		{
			rearLaserStart = null;
			return;
		}
		Vector3 vector = component.WorldToViewportPoint(worldPoint);
		if (vector.z <= 0f || vector.x < 0f || vector.x > 1f || vector.y < 0f || vector.y > 1f)
		{
			rearLaserStart = null;
			return;
		}
		Vector2 valueOrDefault = rearLaserStart.GetValueOrDefault();
		if (!rearLaserStart.HasValue)
		{
			valueOrDefault = focus;
			rearLaserStart = valueOrDefault;
		}
		rearLaserMoved = (focus - rearLaserStart.Value).sqrMagnitude >= 0.0144f;
	}

	private bool HandleScriptPracticeInput(float direction)
	{
		if (demonstrating || scriptCompletionPending || scriptScroller == null || direction == 0f)
		{
			return false;
		}
		if (!((direction < 0f) ? scriptScroller.TryNextPage() : scriptScroller.TryPreviousPage()))
		{
			if (scriptScroller.IsAtPageBoundary(direction < 0f))
			{
				PlayPracticeSound(scriptBoundarySound, 0.35f, scriptScroller.transform);
			}
			return false;
		}
		PlayPracticeSound(stickInputSound, inputSoundVolume, scriptScroller.transform);
		practiceCount++;
		UpdateScriptRemaining();
		if (practiceCount >= requiredPracticeCount)
		{
			scriptCompletionPending = true;
			scriptCompletionAt = Time.unscaledTime + 0.65f;
		}
		return true;
	}

	private void UpdateScriptRemaining()
	{
		if ((bool)scriptRemainingText)
		{
			int num = Mathf.Max(0, requiredPracticeCount - practiceCount);
			scriptRemainingText.text = ((num > 0) ? (num + "회 남음") : "완료!");
		}
	}

	private bool ProcessScriptCompletion(float now)
	{
		if (!scriptCompletionPending)
		{
			return false;
		}
		if (now >= scriptCompletionAt)
		{
			scriptCompletionPending = false;
			if ((bool)scriptPanel)
			{
				scriptPanel.SetActive(value: false);
			}
			ShowComplete();
		}
		return true;
	}

	public void OnPrimaryButtonPressed()
	{
		if (demonstrating || !AcceptButtonEvent())
		{
			return;
		}
		switch (currentStep)
		{
		case TutorialStep.ControllerGuide:
			if (!GlobalButtonSound.Instance)
			{
				PlayPracticeSound(triggerInputSound);
			}
			ShowPracticeIntro();
			break;
		case TutorialStep.PracticeIntro:
			BeginDemonstration(TutorialStep.TriggerPractice);
			break;
		case TutorialStep.TriggerPractice:
			PlayPracticeSound(triggerInputSound);
			CountTriggerPractice();
			break;
		case TutorialStep.Complete:
			LoadPresentationScene();
			break;
		case TutorialStep.SpeechPractice:
			if (speechContinueAvailable)
			{
				speechContinuePressed = true;
			}
			break;
		}
	}

	public void OnSecondaryButtonPressed()
	{
		if (!demonstrating && AcceptButtonEvent())
		{
			if (currentStep == TutorialStep.ControllerGuide)
			{
				LoadPresentationScene();
			}
			else if (currentStep == TutorialStep.Complete)
			{
				SceneManager.LoadScene(SceneManager.GetActiveScene().name);
			}
		}
	}

	private bool AcceptButtonEvent()
	{
		if (enteringPresentation || Time.unscaledTime - lastButtonTime < 0.15f)
		{
			return false;
		}
		lastButtonTime = Time.unscaledTime;
		return true;
	}

	private bool IsLookingAtRearSlide()
	{
		if (xrCamera == null || rearSlideTarget == null)
		{
			return false;
		}
		Vector3 forward = xrCamera.forward;
		Vector3 vector = rearSlideTarget.position - xrCamera.position;
		forward.y = 0f;
		vector.y = 0f;
		if (forward.sqrMagnitude < 0.001f || vector.sqrMagnitude < 0.001f)
		{
			return false;
		}
		float num = Vector3.Angle(forward.normalized, vector.normalized);
		return num <= rearFacingAngle;
	}

	private void CountTriggerPractice()
	{
		Button button = (((bool)figmaView && figmaView.HasStepButtons) ? figmaView.primaryButtons[2] : primaryButton);
		if ((bool)button)
		{
			button.GetComponent<TutorialButtonGlow>()?.NotifyAcceptedClick();
		}
		practiceCount++;
		if (practiceCount == 1)
		{
			SetPrimaryButton(visible: true, "한 번 더!");
		}
		else if (practiceCount == 2)
		{
			SetPrimaryButton(visible: true, "마지막으로!");
		}
		else if (practiceCount >= requiredPracticeCount)
		{
			BeginDemonstration(TutorialStep.SlidePractice);
		}
	}

	private void OnGripPerformed(InputAction.CallbackContext context)
	{
		if (demonstrating)
		{
			return;
		}
		if (currentStep == TutorialStep.PausePractice)
		{
			currentStep = TutorialStep.PauseResumePractice;
			figmaView?.Show((int)currentStep);
			if (stageImage != null)
			{
				stageImage.gameObject.SetActive(value: false);
			}
			if (progressImage != null)
			{
				progressImage.gameObject.SetActive(value: false);
			}
			if (timerStopPanel != null && figmaView == null)
			{
				timerStopPanel.SetActive(value: true);
				timerStopPanel.transform.SetAsLastSibling();
			}
			if (tutorial5_1Object != null && figmaView == null)
			{
				tutorial5_1Object.SetActive(value: true);
				tutorial5_1Object.transform.SetAsLastSibling();
			}
			controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
			PlayTutorialTts(tutorial5_1Tts);
		}
		else
		{
			if (currentStep != TutorialStep.PauseResumePractice)
			{
				return;
			}
			PlayPracticeSound(gripInputSound);
			if (timerStopPanel != null)
			{
				timerStopPanel.SetActive(value: false);
			}
			if (tutorial5_1Object != null)
			{
				tutorial5_1Object.SetActive(value: false);
			}
			if (AudienceExperiment.AwaitingTutorial)
			{
				if ((bool)controlGuide && (bool)presentationManager && (bool)AudienceExperiment.StudyTutorialSlide(1) && (bool)AudienceExperiment.StudyTutorialSlide(2))
				{
					speechPractice = StartCoroutine(PracticeStudySpeech());
				}
				else
				{
					ShowComplete();
				}
			}
			else if (!scriptScroller)
			{
				ShowComplete();
			}
			else
			{
				BeginDemonstration(TutorialStep.ScriptPractice);
			}
		}
	}

	private IEnumerator PracticeStudySpeech()
	{
		currentStep = TutorialStep.SpeechPractice;
		if ((bool)tutorialTtsAudioSource)
		{
			tutorialTtsAudioSource.Stop();
		}
		if ((bool)scriptPanel)
		{
			scriptPanel.SetActive(value: false);
		}
		if ((bool)stageImage)
		{
			stageImage.gameObject.SetActive(value: false);
		}
		if ((bool)progressImage)
		{
			progressImage.gameObject.SetActive(value: false);
		}
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		figmaView?.Show(-1);
		HideButtons();
		if ((bool)practiceAudience)
		{
			practiceAudience.SetActive(value: true);
			practiceAudiencePlayers = practiceAudience.GetComponentsInChildren<AudienceAnimationPlayer>();
		}
		presentationManager.ShowPracticeSlide(AudienceExperiment.StudyTutorialSlide(1));
		controlGuide.ShowSpeechPractice("발표 연습", "마이크를 확인하고 있어요.");
		speechPermission = new CancellationTokenSource();
		Task<bool> permission = AudioSegmentCapture.RequestMicrophonePermissionAsync(speechPermission.Token);
		float readyBy = Time.unscaledTime + 8f;
		while (!permission.IsCompleted && Time.unscaledTime < readyBy)
		{
			yield return null;
		}
		if (permission.Status == TaskStatus.RanToCompletion && permission.Result)
		{
			speechInput = new TutorialSpeechInput();
			if (!speechInput.TryStart())
			{
				StopSpeechInput();
			}
		}
		else
		{
			if (permission.IsFaulted)
			{
				Debug.LogWarning(permission.Exception.GetBaseException().Message);
			}
			StopSpeechInput();
		}
		yield return new WaitForSecondsRealtime(0.35f);
		for (int number = 1; number <= 2; number++)
		{
			string title = ((number == 1) ? "첫 번째 발표" : "두 번째 발표");
			string prompt = ((number == 1) ? "첫 번째 자료를 보며 연습으로 한마디 해보세요." : "두 번째 발표에 대해서도 한마디 해보세요.");
			string manualHint = "\n" + RehearUiLocalization.Translate("말한 뒤, 필요하면 ‘말했어요’를 눌러 주세요.");
			prompt = RehearUiLocalization.Translate(prompt);
			speechContinuePressed = false;
			TutorialManager tutorialManager = this;
			TutorialSpeechInput tutorialSpeechInput = speechInput;
			tutorialManager.speechContinueAvailable = tutorialSpeechInput == null || !tutorialSpeechInput.IsRecording;
			controlGuide.ShowSpeechPractice(title, speechContinueAvailable ? (prompt + manualHint) : prompt, speechContinueAvailable);
			AudioClip narration = TutorialNarration(number == 1 ? "SpeechFirst" : "SpeechSecond");
			PlayTutorialTts(narration);
			float offerButtonAt = Time.unscaledTime + 2f;
			bool listeningStarted = false;
			bool heardSpeech = false;
			while (!speechContinuePressed)
			{
				if (!listeningStarted && !IsTutorialNarrationPlaying(narration))
				{
					speechInput?.BeginUtterance();
					listeningStarted = true;
				}
				bool listening = speechInput?.IsRecording ?? false;
				if (listeningStarted && listening && speechInput.HeardUtterance())
				{
					heardSpeech = true;
					break;
				}
				if (!speechContinueAvailable && (!listening || Time.unscaledTime >= offerButtonAt))
				{
					speechContinueAvailable = true;
					controlGuide.ShowSpeechPractice(title, prompt + manualHint, allowManualContinue: true);
				}
				yield return null;
			}
			if (speechContinuePressed && IsTutorialNarrationPlaying(narration))
				tutorialTtsAudioSource.Stop();
			speechContinueAvailable = false;
			AudienceExperiment.Study?.Record(new StudyEvent
			{
				event_type = "tutorial_speech_practice_completed",
				step = number,
				source = (heardSpeech ? "microphone" : "manual")
			});
			if (number == 1)
			{
				AudienceExperiment.PreloadStudyPresentationFromTutorial();
			}
			else
			{
				StopSpeechInput();
			}
			controlGuide.Hide();
			yield return PlayPracticeApplause(number);
			if (number == 1)
			{
				presentationManager.ShowPracticeSlide(AudienceExperiment.StudyTutorialSlide(2));
			}
		}
		controlGuide.ShowSpeechPractice("연습 완료", "첫 번째 발표로 이동합니다.");
		speechPractice = null;
		currentStep = TutorialStep.Complete;
		LoadPresentationScene();
	}

	private IEnumerator PlayPracticeApplause(int step)
	{
		Vector3 center = Vector3.zero;
		int seatedListeners = 0;
		if (practiceAudiencePlayers != null)
		{
			for (int i = 0; i < practiceAudiencePlayers.Length; i++)
			{
				AudienceAnimationPlayer player = practiceAudiencePlayers[i];
				if (!player || !player.isActiveAndEnabled) continue;
				player.PlayClosingApplause(FeedbackAudienceApplause.VariationFor(practiceAudiencePlayers, i));
				center += player.transform.position;
				seatedListeners++;
			}
		}
		var study = AudienceExperiment.Study;
		float[] output = null;
		if (speechApplauseSound)
		{
			if (!speechApplauseSource)
			{
				var emitter = new GameObject("Tutorial Audience Applause");
				emitter.transform.SetParent(transform, worldPositionStays: false);
				speechApplauseSource = emitter.AddComponent<AudioSource>();
				speechApplauseSource.playOnAwake = false;
				speechApplauseSource.ignoreListenerPause = true;
				speechApplauseSource.priority = 16;
				speechApplauseSource.dopplerLevel = 0f;
				speechApplauseSource.minDistance = 3f;
				speechApplauseSource.maxDistance = 15f;
				speechApplauseSource.spread = 70f;
			}
			speechApplauseSource.transform.position = seatedListeners > 0
				? center / seatedListeners + Vector3.up * 1.1f
				: practiceAudience ? practiceAudience.transform.position : transform.position;
			speechApplauseSource.spatialBlend = seatedListeners > 0 ? .8f : 0f;
			speechApplauseSource.clip = speechApplauseSound;
			speechApplauseSource.volume = .014f;
			speechApplauseSource.Play();
			if (study != null) output = new float[256];
		}
		else
		{
			RecordPracticeApplause(study, step, "audio_no_output", 0f, "missing_audio_clip");
		}
		const float duration = 1.3f;
		float start = Time.unscaledTime;
		for (float elapsed = 0f; elapsed < duration; elapsed = Time.unscaledTime - start)
		{
			if (speechApplauseSource)
			{
				float envelope = Mathf.Min(elapsed / .2f, (duration - elapsed) / .5f);
				speechApplauseSource.volume = .09f * Mathf.SmoothStep(0f, 1f, envelope);
				if (output != null && speechApplauseSource.isPlaying && AudioListener.volume > .001f)
				{
					speechApplauseSource.GetOutputData(output, 0);
					float peak = 0f;
					foreach (float sample in output) peak = Mathf.Max(peak, Mathf.Abs(sample));
					if (peak >= .0001f)
					{
						RecordPracticeApplause(study, step, "audio_output", peak);
						output = null;
					}
				}
			}
			yield return null;
		}
		if (output != null)
			RecordPracticeApplause(study, step, "audio_no_output", 0f, AudioListener.volume <= .001f
				? "listener_muted" : speechApplauseSound.loadState != AudioDataLoadState.Loaded
					? "clip_data_not_loaded" : "no_signal_from_source");
		StopPracticeApplause();
		yield return new WaitForSecondsRealtime(0.1f);
	}

	private void RecordPracticeApplause(StudyRecorder study, int step, string eventType, float peak, string reason = null)
	{
		study?.Record(new StudyEvent
		{
			event_type = eventType, step = step, action_code = "tutorial_applause",
			source = speechApplauseSound ? speechApplauseSound.name : null,
			intensity = peak, reason = reason, presentation_success = reason == null
		});
	}

	private void StopPracticeApplause()
	{
		if ((bool)speechApplauseSource)
		{
			speechApplauseSource.Stop();
		}
		if (practiceAudiencePlayers == null)
		{
			return;
		}
		AudienceAnimationPlayer[] array = practiceAudiencePlayers;
		foreach (AudienceAnimationPlayer audienceAnimationPlayer in array)
		{
			if ((bool)audienceAnimationPlayer && audienceAnimationPlayer.IsApplauding)
			{
				audienceAnimationPlayer.StopAction();
			}
		}
	}

	private void StopSpeechInput()
	{
		speechPermission?.Cancel();
		speechPermission?.Dispose();
		speechPermission = null;
		speechInput?.Dispose();
		speechInput = null;
	}

	private void ShowControllerGuide()
	{
		currentStep = TutorialStep.ControllerGuide;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(controllerGuideSprite, showProgress: false, null, controllerGuideTts);
		SetPrimaryButton(visible: true, "튜토리얼 시작하기");
		SetSecondaryButton(!AudienceExperiment.AwaitingTutorial, "건너뛰기");
	}

	private void ShowPracticeIntro()
	{
		currentStep = TutorialStep.PracticeIntro;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(tutorial1Sprite, showProgress: false, null, tutorial1Tts);
		SetPrimaryButton(visible: true, "시작하기");
		SetSecondaryButton(visible: false, string.Empty);
	}

	private void PlayPracticeSound(AudioClip clip)
	{
		PlayPracticeSound(clip, inputSoundVolume);
	}

	private void PlayPracticeSound(AudioClip clip, float volume, Transform origin = null)
	{
		if ((bool)practiceAudioSource && (bool)clip)
		{
			if (!origin)
			{
				origin = (((bool)presentationManager && (bool)presentationManager.deskScreen) ? presentationManager.deskScreen.transform : transform);
			}
			practiceAudioSource.transform.position = ((origin is RectTransform rectTransform) ? rectTransform.TransformPoint(rectTransform.rect.center) : origin.position);
			practiceAudioSource.PlayOneShot(clip, volume);
		}
	}

	private void PlayStepSuccessSound()
	{
		PlayPracticeSound(stepSuccessSound, successSoundVolume);
	}

	private void ShowTriggerPractice()
	{
		currentStep = TutorialStep.TriggerPractice;
		practiceCount = 0;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(tutorial2Sprite, showProgress: true, progress0Sprite, tutorial2Tts);
		SetPrimaryButton(visible: true, "눌러보기");
		SetSecondaryButton(visible: false, string.Empty);
		Button button = (((bool)figmaView && figmaView.HasStepButtons) ? figmaView.primaryButtons[2] : primaryButton);
		TutorialButtonGlow tutorialButtonGlow = (button ? button.GetComponent<TutorialButtonGlow>() : null);
		if ((bool)tutorialButtonGlow)
		{
			tutorialButtonGlow.ConfigurePrompt(triggerPromptSound, triggerPromptVolume);
		}
		else
		{
			PlayPracticeSound(triggerPromptSound, triggerPromptVolume, button ? button.transform : null);
		}
	}

	private void ShowSlidePractice()
	{
		PlayStepSuccessSound();
		currentStep = TutorialStep.SlidePractice;
		practiceCount = 0;
		stickLatched = true;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(tutorial3Sprite, showProgress: true, progress1Sprite, tutorial3Tts);
		HideButtons();
	}

	private void ShowRearSlidePractice()
	{
		PlayStepSuccessSound();
		currentStep = TutorialStep.RearSlidePractice;
		practiceCount = 0;
		stickLatched = true;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(tutorial3RearSprite, showProgress: true, progress1Sprite, tutorial3RearTts);
		HideButtons();
	}

	private void ShowScriptPractice()
	{
		PlayStepSuccessSound();
		currentStep = TutorialStep.ScriptPractice;
		practiceCount = 0;
		scriptCompletionPending = false;
		UpdateScriptRemaining();
		stickLatched = true;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(tutorial4Sprite, showProgress: true, progress3Sprite, tutorial4Tts);
		HideButtons();
		if (scriptPanel != null)
		{
			scriptPanel.SetActive(value: true);
		}
		scriptScroller?.ResetToFirstPage();
	}

	private void ShowPausePractice()
	{
		PlayStepSuccessSound();
		currentStep = TutorialStep.PausePractice;
		practiceCount = 0;
		stickLatched = false;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		if (scriptPanel != null)
		{
			scriptPanel.SetActive(value: false);
		}
		SetStage(tutorial5Sprite, showProgress: true, progress3Sprite, tutorial5Tts);
		HideButtons();
	}

	private void ShowComplete()
	{
		PlayStepSuccessSound();
		currentStep = TutorialStep.Complete;
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		SetStage(tutorial6Sprite, showProgress: true, progress4Sprite, tutorial6Tts);
		SetPrimaryButton(visible: true, "세션 시작하기");
		SetSecondaryButton(visible: true, "처음으로 돌아가기");
	}

	private void BeginDemonstration(TutorialStep practice)
	{
		if (!controlGuide)
		{
			EnterPractice(practice);
			return;
		}
		currentStep = practice;
		practiceCount = 0;
		scriptCompletionPending = (slideCompletionPending = false);
		demonstrating = true;
		demonstrationReadyAt = Time.unscaledTime + demonstrationDuration;
		if (tutorialTtsAudioSource)
			tutorialTtsAudioSource.Stop();
		stickLatched = true;
		if ((bool)scriptPanel)
		{
			scriptPanel.SetActive(value: false);
		}
		if ((bool)stageImage)
		{
			stageImage.gameObject.SetActive(value: false);
		}
		if ((bool)progressImage)
		{
			progressImage.gameObject.SetActive(value: false);
		}
		HideButtons();
		figmaView?.Show(-1);
		Quest3TutorialControllerVisual.Cue cue = Quest3TutorialControllerVisual.Cue.Trigger;
		string heading = "검지로 트리거를 눌러요";
		string body = "오른손 컨트롤러 앞쪽의 파란 버튼을 확인해 주세요.\n버튼을 가리킨 뒤 검지로 트리거를 눌러 선택해요.";
		if (practice == TutorialStep.SlidePractice || practice == TutorialStep.RearSlidePractice)
		{
			cue = Quest3TutorialControllerVisual.Cue.StickHorizontal;
			heading = "조이스틱을 좌우로 움직여요";
			body = ((practice == TutorialStep.RearSlidePractice) ? "이번에는 뒤쪽 화면을 보며 슬라이드를 넘겨요.\n오른손 조이스틱을 좌우로 기울인 뒤 가운데로 놓아 주세요." : "오른손 조이스틱을 좌우로 기울여요.\n화살표를 가리키고 트리거로 눌러도 돼요.");
		}
		else
		{
			switch (practice)
			{
			case TutorialStep.ScriptPractice:
				cue = Quest3TutorialControllerVisual.Cue.StickVertical;
				heading = "조이스틱을 위아래로 움직여요";
				body = "오른손 조이스틱을 위·아래로 기울여 대본을 넘겨요.\n한 번 넘긴 뒤 가운데로 놓으면 다시 넘길 수 있어요.";
				break;
			case TutorialStep.PausePractice:
				cue = Quest3TutorialControllerVisual.Cue.Grip;
				heading = "중지로 그립을 눌러요";
				body = "오른손 컨트롤러 옆면의 파란 버튼을 확인해 주세요.\n그립을 쥐면 일시정지하고, 놓았다 다시 쥐면 재개해요.";
				break;
			}
		}
		controlGuide.Show(heading, body);
		controllerVisual?.Show(cue);
	}

	private bool ProcessDemonstration(float now)
	{
		return AdvanceDemonstration(now, triggerAction?.IsPressed() ?? false, gripAction?.IsPressed() ?? false, stickAction?.ReadValue<Vector2>() ?? Vector2.zero);
	}

	private bool AdvanceDemonstration(float now, bool triggerHeld, bool gripHeld, Vector2 stick)
	{
		if (!demonstrating)
		{
			return false;
		}
		bool waitingForRelease = currentStep switch
		{
			TutorialStep.TriggerPractice => triggerHeld,
			TutorialStep.PausePractice => gripHeld,
			TutorialStep.SlidePractice or TutorialStep.RearSlidePractice or TutorialStep.ScriptPractice =>
				stick.sqrMagnitude > releaseThreshold * releaseThreshold,
			_ => false
		};
		if (now < demonstrationReadyAt || waitingForRelease)
			return true;
		demonstrating = false;
		controlGuide?.Hide();
		controllerVisual?.Show(Quest3TutorialControllerVisual.Cue.Hidden);
		EnterPractice(currentStep);
		return true;
	}

	private void EnterPractice(TutorialStep practice)
	{
		switch (practice)
		{
		case TutorialStep.TriggerPractice:
			ShowTriggerPractice();
			break;
		case TutorialStep.SlidePractice:
			ShowSlidePractice();
			break;
		case TutorialStep.RearSlidePractice:
			ShowRearSlidePractice();
			break;
		case TutorialStep.ScriptPractice:
			ShowScriptPractice();
			break;
		case TutorialStep.PausePractice:
			ShowPausePractice();
			break;
		}
	}

	private void SetStage(Sprite sprite, bool showProgress, Sprite progressSprite, AudioClip ttsClip)
	{
		controlGuide?.Hide();
		figmaView?.Show((int)currentStep);
		if (stageImage != null)
		{
			stageImage.gameObject.SetActive(value: true);
			stageImage.sprite = sprite;
			if (figmaView != null)
			{
				stageImage.enabled = false;
			}
		}
		if (progressImage != null)
		{
			progressImage.gameObject.SetActive(showProgress && figmaView == null);
			if (showProgress)
			{
				progressImage.sprite = progressSprite;
			}
		}
		PlayTutorialTts(ttsClip);
	}

	private void HideButtons()
	{
		SetPrimaryButton(visible: false, string.Empty);
		SetSecondaryButton(visible: false, string.Empty);
	}

	private void SetPrimaryButton(bool visible, string label)
	{
		if (!figmaView || !figmaView.SetStepButton((int)currentStep, isPrimary: true, visible, label))
		{
			if (primaryButton != null)
			{
				primaryButton.gameObject.SetActive(visible);
			}
			if (primaryButtonText != null)
			{
				primaryButtonText.text = label;
			}
		}
	}

	private void SetSecondaryButton(bool visible, string label)
	{
		if (!figmaView || !figmaView.SetStepButton((int)currentStep, isPrimary: false, visible, label))
		{
			if (secondaryButton != null)
			{
				secondaryButton.gameObject.SetActive(visible);
			}
			if (secondaryButtonText != null)
			{
				secondaryButtonText.text = label;
			}
		}
	}

	private void LoadPresentationScene()
	{
		if (!enteringPresentation && (!AudienceExperiment.AwaitingTutorial || currentStep == TutorialStep.Complete))
		{
			enteringPresentation = true;
			Button button = (((bool)figmaView && figmaView.HasStepButtons) ? figmaView.primaryButtons[(int)currentStep] : primaryButton);
			TMP_Text tMP_Text = (button ? button.GetComponentInChildren<TMP_Text>(includeInactive: true) : primaryButtonText);
			string previousLabel = (tMP_Text ? tMP_Text.text : null);
			if ((bool)tMP_Text)
			{
				tMP_Text.text = "발표를 불러오는 중…";
			}
			SetSecondaryButton(visible: false, string.Empty);
			StartCoroutine(OpenPresentationScene(tMP_Text, previousLabel));
		}
	}

	private IEnumerator OpenPresentationScene(TMP_Text label, string previousLabel)
	{
		yield return null;
		PlayerPrefs.DeleteKey("ShowSessionReadyOnLoad");
		PlayerPrefs.Save();
		bool isStudy = AudienceExperiment.AwaitingTutorial;
		try
		{
			string scene;
			if (isStudy)
			{
				scene = AudienceExperiment.CompleteStudyTutorial();
			}
			else
			{
				scene = ((runAudienceExperiment && RuntimeSessionData.IsLoaded) ? AudienceExperiment.Begin(presentationSceneName) : presentationSceneName);
			}
			if (isStudy && AudienceExperiment.Study.WriteError != null)
			{
				AudienceExperiment.AbortStudy("log_write_failed");
				scene = "Scene_Study";
			}
			AudienceExperiment.LoadStudySceneAsync(scene);
		}
		catch (InvalidOperationException ex)
		{
			InvalidOperationException exception = ex;
			Debug.LogWarning("[Study] " + exception.Message);
			if (isStudy)
			{
				AudienceExperiment.AbortStudy("round_setup_or_scene_load_failed");
				AudienceExperiment.LoadStudySceneAsync("Scene_Study");
				yield break;
			}
			enteringPresentation = false;
			if ((bool)label)
			{
				label.text = previousLabel;
			}
			SetSecondaryButton(visible: true, (currentStep == TutorialStep.Complete) ? "처음으로 돌아가기" : "건너뛰기");
		}
	}
}
