using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using System.Collections.Generic;
using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System;
using UnityEngine.UIElements;
using UnityEngine;

public sealed class StudyLauncher : MonoBehaviour
{
	private const string LinkedReactionPolicyVersion = "jev-content-backchannel-v113";

	private const string TestDeckDisplayName = "ReHear-Test-Slides.pdf";

	internal const string TestScriptTopic = "test_personalized_recommendations";

	private const string KoreanSpeech = "한국어";

	private const string EnglishSpeech = "English (US)";

	private const string ChineseSpeech = "중국어 (표준어)";

	[SerializeField]
	private Texture2D[] deck1;

	[SerializeField]
	private Texture2D[] deck2;

	[SerializeField]
	private string subtopic1 = "local_deck_1";

	[SerializeField]
	private string subtopic2 = "local_deck_2";

	[SerializeField]
	[Min(10f)]
	private int taskDurationSeconds = 180;

	[SerializeField]
	private string frameworkVersion = "pilot";

	[SerializeField]
	private string mappingRuleVersion = "pilot";

	[SerializeField]
	private string animationSetVersion = "pilot";

	[SerializeField]
	private string studyLocation = "lab";

	[SerializeField]
	private string headsetModel = "Meta Quest 3";

	[SerializeField]
	private TextAsset fixedControlTrace;

	[SerializeField]
	private EvcEnvironmentConfig evcEnvironment;

	[SerializeField]
	private AudioClip clickSound;

	private static readonly Texture2D[][] importedDecks = new Texture2D[2][];

	private static readonly string[] importedFiles = new string[2];

	private static readonly byte[][] importedPdfs = new byte[2][];

	private Texture2D[] testDeck;

	private string participant = "";

	private string suggestedParticipantId;

	private string error;

	private bool consent;

	private bool leaving;

	private bool importing;

	private bool exportingStatistics;

	private bool statisticsExportFailed;

	private string statisticsStatus;

	private PanelSettings panelSettings;

	private VisualElement card;

	private readonly Button[] pdfButtons = new Button[2];

	private readonly Label[] pdfTitles = new Label[2];

	private readonly Label[] pdfStatuses = new Label[2];

	private readonly DropdownField[] speechLanguages = new DropdownField[2];

	private Label registrationStatus;

	private Button startButton;

	private bool checkingServer;

	private bool IsTest => participant.Trim() == "000";

	private Texture2D[] ActiveDeck1 => importedDecks[0] ?? (IsTest ? testDeck : deck1);

	private Texture2D[] ActiveDeck2 => importedDecks[1] ?? (IsTest ? ActiveDeck1 : deck2);

	public static string ExportScriptPath => Path.Combine(Application.streamingAssetsPath, "Study", "export_logs.py");

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
	private static void ResetImports()
	{
		Array.Clear(importedDecks, 0, importedDecks.Length);
		Array.Clear(importedFiles, 0, importedFiles.Length);
		Array.Clear(importedPdfs, 0, importedPdfs.Length);
	}

	private void Awake()
	{
		if (!UnityEngine.Object.FindFirstObjectByType<AudioListener>())
		{
			base.gameObject.AddComponent<AudioListener>();
		}
		GlobalButtonSound.EnsureInitialized(clickSound);
		panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
		panelSettings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("Study/StudyTheme");
		GameObject gameObject = new GameObject("Study Controls");
		gameObject.SetActive(value: false);
		gameObject.transform.SetParent(transform, worldPositionStays: false);
		UIDocument uIDocument = gameObject.AddComponent<UIDocument>();
		uIDocument.panelSettings = panelSettings;
		gameObject.SetActive(value: true);
		VisualElement rootVisualElement = uIDocument.rootVisualElement;
		rootVisualElement.styleSheets.Add(Resources.Load<StyleSheet>("Study/StudyLauncher"));
		rootVisualElement.AddToClassList("study-ui");
		rootVisualElement.RegisterCallback((GeometryChangedEvent evt) =>
		{
			float num = evt.newRect.height * panelSettings.scale;
			float num2 = Mathf.Clamp(num / 640f, 0.65f, 1f);
			if (Mathf.Abs(num2 - panelSettings.scale) > 0.01f)
			{
				panelSettings.scale = num2;
			}
		});
		ScrollView scrollView = new ScrollView();
		scrollView.AddToClassList("study-scroll");
		rootVisualElement.Add(scrollView);
		card = new VisualElement();
		card.AddToClassList("study-card");
		scrollView.Add(card);
		if (AudienceExperiment.Study == null)
		{
			SuggestParticipantId();
		}
		BuildView();
	}

	private void BuildView()
	{
		card.Clear();
		VisualElement visualElement = new VisualElement
		{
			pickingMode = PickingMode.Ignore
		};
		visualElement.AddToClassList("study-glow");
		card.Add(visualElement);
		AddLabel(card, "연구 진행자 윤보라", "study-byline");
		StudyRecorder study = AudienceExperiment.Study;
		if (study == null || AudienceExperiment.IsComplete || AudienceExperiment.Aborted || study.WriteError != null)
		{
			PresentationManager.ReleaseStudySlides();
		}
		if (study == null)
		{
			BuildRegistration();
			return;
		}
		AddLabel(card, study.IsTest ? "테스트 모드 · 000" : ("참가자 연구 ID · " + study.ParticipantId), "study-description");
		if (AudienceExperiment.AwaitingSurvey && !AudienceExperiment.Aborted && study.WriteError == null)
		{
			AddLabel(card, $"{study.Round}회차 발표 완료", "study-title");
			AddLabel(card, "참가자가 사후설문을 마치면 다음 단계로 진행해 주세요.", "study-description");
			if (AudienceExperiment.IsComplete)
			{
				AddPrimary("2회차 설문 완료 · 실험 종료", () =>
				{
					AudienceExperiment.FinishStudy();
					if (!study.IsTest && StudyPdfImport.CanChooseFile && study.WriteError == null)
					{
						ExportStatistics();
					}
					else
					{
						BuildView();
					}
				});
			}
			else
			{
				AddPrimary("1회차 설문 완료 · 2회차 시작", () =>
				{
					if (!leaving)
					{
						leaving = true;
						AudienceExperiment.LoadStudySceneAsync(AudienceExperiment.EnterStudyRound());
					}
				});
			}
			AddButton("실험 중단", () =>
			{
				AudienceExperiment.AbortStudy("operator_abort");
				BuildView();
			});
			return;
		}
		AddLabel(card, (AudienceExperiment.Aborted || study.WriteError != null) ? "실험 중단" : "실험 완료", "study-title");
		AddLabel(card, "기록 위치", "study-section");
		TextField textField = new TextField
		{
			value = study.Folder,
			isReadOnly = true
		};
		textField.AddToClassList("study-field");
		card.Add(textField);
		if (study.WriteError != null)
		{
			AddLabel(card, "로그 저장 오류 · " + study.WriteError, "study-status");
		}
		if (statisticsStatus != null)
		{
			AddLabel(card, statisticsStatus, "study-status");
		}
		if (statisticsExportFailed)
		{
			AddButton("통계용 CSV 다시 생성", ExportStatistics);
		}
		else if (statisticsStatus != null && !exportingStatistics)
		{
			AddButton("통계 폴더 열기", () =>
			{
				Application.OpenURL(new Uri(StatisticsFolder(study)).AbsoluteUri);
			});
		}
		AddPrimary("새 참가자 등록", () =>
		{
			consent = false;
			error = null;
			statisticsStatus = null;
			statisticsExportFailed = false;
			AudienceExperiment.Clear();
			SuggestParticipantId();
			BuildView();
		}).SetEnabled(!exportingStatistics);
	}

	private static string StatisticsFolder(StudyRecorder study)
	{
		return Path.Combine(Path.GetDirectoryName(study.Folder), "통계");
	}

	internal static Task ExportStudyCsvAsync(StudyRecorder study)
	{
		return study.IsTest ? Task.Run(() =>
		{
			StudyPdfImport.RunPython(ExportScriptPath, study.Folder, "--out", Path.Combine(study.Folder, "CSV"), "--include-test");
		}) : Task.Run(() =>
		{
			StudyPdfImport.RunPython(ExportScriptPath, Path.GetDirectoryName(study.Folder), "--out", StatisticsFolder(study), "--session", study.Folder);
		});
	}

	private void SuggestParticipantId()
	{
		try
		{
			participant = (suggestedParticipantId = StudyRecorder.NextParticipantId());
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			participant = "";
			suggestedParticipantId = null;
			error = "연구 ID를 확인하지 못했습니다. 로그 저장 폴더를 확인해 주세요.";
			Debug.LogWarning("[Study] " + ex.GetType().Name);
		}
	}

	private async void ExportStatistics()
	{
		if (exportingStatistics)
		{
			return;
		}
		StudyRecorder study = AudienceExperiment.Study;
		exportingStatistics = true;
		statisticsExportFailed = false;
		statisticsStatus = "통계용 CSV 생성 중…";
		BuildView();
		try
		{
			await ExportStudyCsvAsync(study);
			statisticsStatus = "회차별 CSV와 A/B 비교용 CSV를 저장했습니다.";
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is Win32Exception)
		{
			statisticsExportFailed = true;
			statisticsStatus = "원본 로그는 저장되었습니다. CSV를 열어 둔 프로그램이나 Python 설정을 확인한 뒤 다시 시도해 주세요.";
			Debug.LogWarning("[Study CSV] " + ex.Message);
		}
		finally
		{
			exportingStatistics = false;
			if ((bool)this)
			{
				BuildView();
			}
		}
	}

	private void BuildRegistration()
	{
		AddLabel(card, "VR 발표 실험", "study-title");
		AddLabel(card, "연구 ID는 자동 발급됩니다. 테스트하려면 연구 ID에 000을 입력해 주세요.", "study-description");
		AddLabel(card, "발표 자료", "study-section");
		VisualElement visualElement = new VisualElement();
		visualElement.AddToClassList("study-decks");
		card.Add(visualElement);
		AddDeck(visualElement, 0);
		AddDeck(visualElement, 1);
		AddLabel(card, "참가자 연구 ID", "study-section");
		TextField textField = new TextField
		{
			value = participant,
			maxLength = 32
		};
		textField.textEdition.placeholder = "연구 ID 또는 테스트 코드 000";
		textField.AddToClassList("study-field");
		textField.RegisterValueChangedCallback((ChangeEvent<string> evt) =>
		{
			participant = evt.newValue;
			error = null;
			RefreshRegistration();
		});
		card.Add(textField);
		Toggle toggle = new Toggle
		{
			text = "발표 음성 처리에 대한 참가자 동의를 확인했습니다.",
			value = consent
		};
		toggle.AddToClassList("study-consent");
		toggle.RegisterValueChangedCallback((ChangeEvent<bool> evt) =>
		{
			consent = evt.newValue;
			RefreshRegistration();
		});
		card.Add(toggle);
		registrationStatus = AddLabel(card, "", "study-status");
		startButton = AddPrimary("실험 시작", () =>
		{
			StartStudy();
			if (!leaving)
			{
				if (AudienceExperiment.Study != null)
				{
					BuildView();
				}
				else
				{
					RefreshRegistration();
				}
			}
		});
		RefreshRegistration();
	}

	private IEnumerator OpenStudyScene(string scene, Texture2D[] firstDeck, Texture2D[] secondDeck)
	{
		startButton.SetEnabled(value: false);
		Button[] array = pdfButtons;
		foreach (Button button in array)
		{
			button.SetEnabled(value: false);
		}
		DropdownField[] array2 = speechLanguages;
		foreach (DropdownField dropdown in array2)
		{
			dropdown.SetEnabled(value: false);
		}
		registrationStatus.text = "발표 자료를 미리 불러오는 중…";
		registrationStatus.style.display = DisplayStyle.Flex;
		yield return PresentationManager.PreloadStudySlides(firstDeck, secondDeck);
		registrationStatus.text = ((scene == "Scene_00_5_Tutorial") ? "튜토리얼을 불러오는 중…" : "연동형 발표를 불러오는 중…");
		registrationStatus.style.display = DisplayStyle.Flex;
		yield return null;
		try
		{
			AudienceExperiment.LoadStudySceneAsync(scene);
		}
		catch (InvalidOperationException ex)
		{
			PresentationManager.ReleaseStudySlides();
			AudienceExperiment.AbortStudy("scene_load_failed");
			AudienceExperiment.Clear();
			leaving = false;
			error = "실험 화면을 불러오지 못했습니다. 다시 시작해 주세요.";
			Debug.LogWarning("[Study] " + ex.Message);
			RefreshRegistration();
		}
	}

	private void AddDeck(VisualElement parent, int slot)
	{
		VisualElement visualElement = new VisualElement();
		visualElement.AddToClassList("study-deck-column");
		parent.Add(visualElement);
		Button button = CreateButton(() =>
		{
			ImportDeck(slot);
		});
		button.tooltip = $"발표 자료 {slot + 1} PDF 선택";
		button.AddToClassList("study-deck");
		VisualElement visualElement2 = new VisualElement
		{
			pickingMode = PickingMode.Ignore
		};
		visualElement2.AddToClassList("study-upload-icon");
		button.Add(visualElement2);
		pdfTitles[slot] = AddLabel(button, $"PDF {slot + 1} 선택", "study-deck-title");
		pdfStatuses[slot] = AddLabel(button, "", "study-deck-status");
		pdfButtons[slot] = button;
		visualElement.Add(button);
		DropdownField dropdownField = new DropdownField("발표 언어", new List<string> { "선택해 주세요", "한국어", "English (US)", "중국어 (표준어)" }, 0)
		{
			name = $"deck-{slot + 1}-speech-language"
		};
		dropdownField.AddToClassList("study-deck-language");
		dropdownField.RegisterValueChangedCallback((ChangeEvent<string> _) =>
		{
			error = null;
			RefreshRegistration();
		});
		speechLanguages[slot] = dropdownField;
		visualElement.Add(dropdownField);
	}

	private string SpeechLanguageForDeck(int slot)
	{
		string value = speechLanguages[slot].value;
		if (1 == 0)
		{
		}
		string result = value switch
		{
			"한국어" => "ko-KR", 
			"English (US)" => "en-US", 
			"중국어 (표준어)" => "zh-CN", 
			_ => null, 
		};
		if (1 == 0)
		{
		}
		return result;
	}

	private void RefreshRegistration()
	{
		if (leaving)
		{
			return;
		}
		bool isTest = IsTest;
		if (isTest && testDeck == null)
		{
			testDeck = Resources.LoadAll<Texture2D>("Study/Rehearsal").OrderBy((Texture2D slide) => slide.name, StringComparer.Ordinal).ToArray();
		}
		RefreshDeck(0, ActiveDeck1);
		RefreshDeck(1, ActiveDeck2);
		Texture2D[] activeDeck = ActiveDeck1;
		int num;
		if (activeDeck != null && activeDeck.Length != 0)
		{
			Texture2D[] activeDeck2 = ActiveDeck2;
			num = ((activeDeck2 != null && activeDeck2.Length != 0) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		bool flag2 = SpeechLanguageForDeck(0) != null && SpeechLanguageForDeck(1) != null;
		startButton.Q<Label>(null, "study-primary-title").text = (isTest ? "테스트 시작" : "실험 시작");
		startButton.SetEnabled(((!importing && !checkingServer) & flag & flag2) && !string.IsNullOrWhiteSpace(participant) && consent);
		string text = error;
		if (checkingServer)
		{
			text = "실험 서버를 확인하는 중…";
		}
		if (importing)
		{
			text = "PDF 페이지를 불러오는 중…";
		}
		if (((text == null) & flag) && !flag2)
		{
			text = "자료 1과 자료 2의 발표 언어를 각각 선택해 주세요.";
		}
		if ((text == null) & isTest)
		{
			text = (flag ? "연동형 발표를 바로 시작합니다." : "테스트 발표에 사용할 PDF를 선택하세요.");
		}
		if (text == null && !StudyPdfImport.CanChooseFile && !flag)
		{
			text = "발표 자료는 Unity에서 미리 등록할 수 있습니다.";
		}
		registrationStatus.text = text ?? "";
		registrationStatus.style.display = ((text == null) ? DisplayStyle.None : DisplayStyle.Flex);
	}

	private void RefreshDeck(int slot, Texture2D[] slides)
	{
		bool isTest = IsTest;
		object obj = importedFiles[slot];
		if (obj == null)
		{
			if (!isTest)
			{
				obj = null;
			}
			else
			{
				obj = importedFiles[0];
				if (obj == null)
				{
					Texture2D[] array = testDeck;
					obj = ((array != null && array.Length != 0) ? "ReHear-Test-Slides.pdf" : null);
				}
			}
		}
		string text = (string)obj;
		pdfTitles[slot].text = (isTest ? $"테스트 PDF {slot + 1}" : $"PDF {slot + 1} 선택");
		pdfStatuses[slot].text = ((slides != null && slides.Length != 0) ? string.Format("{0} ({1}쪽)", text ?? "미리 등록된 자료", slides.Length) : "선택된 파일 없음");
		pdfButtons[slot].EnableInClassList("study-deck--test", isTest);
		pdfButtons[slot].SetEnabled(!importing && !checkingServer && StudyPdfImport.CanChooseFile);
		speechLanguages[slot].SetEnabled(!importing && !checkingServer);
	}

	private static Label AddLabel(VisualElement parent, string text, string className)
	{
		Label label = new Label(text)
		{
			pickingMode = PickingMode.Ignore
		};
		label.AddToClassList(className);
		parent.Add(label);
		return label;
	}

	private Button AddPrimary(string title, Action action)
	{
		Button button = CreateButton(action);
		button.AddToClassList("study-primary");
		AddLabel(button, title, "study-primary-title");
		VisualElement visualElement = new VisualElement
		{
			pickingMode = PickingMode.Ignore
		};
		visualElement.AddToClassList("study-arrow");
		button.Add(visualElement);
		card.Add(button);
		return button;
	}

	private void AddButton(string title, Action action)
	{
		Button button = CreateButton(action);
		button.text = title;
		button.AddToClassList("study-secondary");
		card.Add(button);
	}

	private static Button CreateButton(Action action)
	{
		return new Button(() =>
		{
			GlobalButtonSound.Instance?.PlayClickSound();
			action();
		});
	}

	private async void ImportDeck(int slot)
	{
		await ImportDeckAsync(slot);
	}

	private async Task ImportDeckAsync(int slot, string suppliedPath = null)
	{
		string staging = null;
		Texture2D[] slides = null;
		importing = true;
		try
		{
			string path = suppliedPath ?? StudyPdfImport.ChooseFile($"발표 자료 {slot + 1} PDF 선택");
			if (string.IsNullOrEmpty(path))
			{
				return;
			}
			error = null;
			RefreshRegistration();
			staging = Path.Combine(Path.GetTempPath(), "rehear-study-pdf-" + Guid.NewGuid().ToString("N"));
			var (pdf, pages) = await Task.Run(() =>
			{
				Directory.CreateDirectory(staging);
				byte[] array = File.ReadAllBytes(path);
				string text = Path.Combine(staging, "deck.pdf");
				File.WriteAllBytes(text, array);
				return (bytes: array, StudyPdfImport.Render(text, staging));
			});
			if (!this)
			{
				return;
			}
			slides = new Texture2D[pages.Length];
			for (int i = 0; i < pages.Length; i++)
			{
				byte[] imageData = await File.ReadAllBytesAsync(pages[i], destroyCancellationToken);
				if (!this)
				{
					return;
				}
				slides[i] = new Texture2D(2, 2, TextureFormat.RGB24, pages.Length <= 16)
				{
					filterMode = FilterMode.Trilinear,
					anisoLevel = 8,
					wrapMode = TextureWrapMode.Clamp
				};
				slides[i].name = Path.GetFileNameWithoutExtension(pages[i]);
				if (!slides[i].LoadImage(imageData, markNonReadable: true))
				{
					throw new InvalidOperationException("Unity could not load a rendered page.");
				}
				await Awaitable.NextFrameAsync(destroyCancellationToken);
			}
			DestroySlides(importedDecks[slot]);
			importedDecks[slot] = slides;
			importedFiles[slot] = Path.GetFileName(path);
			importedPdfs[slot] = pdf;
			slides = null;
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is ArgumentException || ex2 is InvalidOperationException || ex2 is Win32Exception)
		{
			error = "PDF를 불러오지 못했습니다. 잠금이 없는 1~100쪽 PDF인지, Python·PyMuPDF가 설치되어 있는지 확인해 주세요.";
			Debug.LogWarning("[Study PDF] " + ex2.Message);
		}
		finally
		{
			DestroySlides(slides);
			importing = false;
			if ((bool)this)
			{
				RefreshRegistration();
			}
			if (staging != null && Directory.Exists(staging))
			{
				try
				{
					Directory.Delete(staging, recursive: true);
				}
				catch (IOException ex3)
				{
					IOException exception = ex3;
					Debug.LogWarning("[Study PDF] " + exception.Message);
				}
				catch (UnauthorizedAccessException ex4)
				{
					UnauthorizedAccessException exception2 = ex4;
					Debug.LogWarning("[Study PDF] " + exception2.Message);
				}
			}
		}
	}

	private static void DestroySlides(Texture2D[] slides)
	{
		if (slides == null)
		{
			return;
		}
		foreach (Texture2D texture2D in slides)
		{
			if ((bool)texture2D)
			{
				UnityEngine.Object.Destroy(texture2D);
			}
		}
	}

	private void OnDestroy()
	{
		if ((bool)panelSettings)
		{
			UnityEngine.Object.Destroy(panelSettings);
		}
	}

	private async void StartStudy()
	{
		if (leaving || importing || checkingServer)
		{
			return;
		}
		bool isTest = IsTest;
		if (!isTest && !Application.CanStreamedLevelBeLoaded("Scene_00_5_Tutorial"))
		{
			error = "튜토리얼을 불러올 수 없습니다. 빌드의 씬 설정을 확인해 주세요.";
			return;
		}
		if (isTest && !Application.CanStreamedLevelBeLoaded("Scene_02_Presentation"))
		{
			error = "연동형 발표를 불러올 수 없습니다. 빌드의 씬 설정을 확인해 주세요.";
			return;
		}
		string id = participant.Trim();
		if (!Regex.IsMatch(id, "\\A[A-Za-z0-9][A-Za-z0-9_-]{0,31}\\z") || !consent)
		{
			error = "영문·숫자·하이픈·밑줄로 된 연구 ID와 음성 처리 동의 확인이 필요합니다.";
			return;
		}
		Texture2D[] firstDeck = ActiveDeck1;
		Texture2D[] secondDeck = ActiveDeck2;
		string firstLanguage = SpeechLanguageForDeck(0);
		string secondLanguage = SpeechLanguageForDeck(1);
		if (firstLanguage == null || secondLanguage == null)
		{
			error = "자료 1과 자료 2의 발표 언어를 각각 선택해 주세요.";
			return;
		}
		string firstTopic;
		if (isTest)
		{
			firstTopic = ((firstDeck == testDeck) ? "test_personalized_recommendations" : "test_local_deck_1");
		}
		else
		{
			firstTopic = subtopic1;
		}
		string secondTopic;
		if (isTest)
		{
			secondTopic = ((secondDeck == testDeck) ? "test_personalized_recommendations" : "test_local_deck_2");
		}
		else
		{
			secondTopic = subtopic2;
		}
		if (firstDeck == null || firstDeck.Length == 0 || firstDeck.Any((Texture2D slide) => !slide) || secondDeck == null || secondDeck.Length == 0 || secondDeck.Any((Texture2D slide) => !slide) || string.IsNullOrWhiteSpace(firstTopic) || firstTopic.Length > 200 || string.IsNullOrWhiteSpace(secondTopic) || secondTopic.Length > 200 || taskDurationSeconds < 10 || string.IsNullOrWhiteSpace(frameworkVersion) || string.IsNullOrWhiteSpace(mappingRuleVersion) || string.IsNullOrWhiteSpace(animationSetVersion))
		{
			error = "Unity에서 슬라이드, 발표 시간, 자료 ID 및 연구 버전 설정을 확인해 주세요.";
			return;
		}
		try
		{
			StudyTrace trace = (fixedControlTrace ? JsonUtility.FromJson<StudyTrace>(fixedControlTrace.text) : null);
			if (!IsValidControlTrace(trace))
			{
				error = "비연동형 공통 재생 기록과 발표 시간을 확인해 주세요.";
				return;
			}
			StudyEvent settings = new StudyEvent
			{
				task_duration_sec = taskDurationSeconds,
				location = studyLocation,
				device_model = headsetModel,
				framework_version = frameworkVersion,
				mapping_rule_version = mappingRuleVersion,
				animation_set_version = animationSetVersion,
				recording_consent = consent,
				response_schedule_version = trace.mapping_rule_version
			};
			string testPdfPath = Path.Combine(Application.streamingAssetsPath, "Study", "ReHear-Test-Slides.pdf");
			byte[] testPdf = ((isTest && File.Exists(testPdfPath)) ? File.ReadAllBytes(testPdfPath) : null);
			if (EvcEnvironmentConfig.UseLocalRecordingServer && EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync != null)
			{
				checkingServer = true;
				RefreshRegistration();
				await EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync(destroyCancellationToken);
				if (!this || !isActiveAndEnabled)
				{
					return;
				}
			}
			string scene = AudienceExperiment.BeginStudy((id == suggestedParticipantId) ? null : id, settings, trace, firstDeck, secondDeck, firstTopic, secondTopic, CreateSlideFile(importedPdfs[0] ?? testPdf), CreateSlideFile(importedPdfs[1] ?? (isTest ? (importedPdfs[0] ?? testPdf) : null)), firstLanguage, secondLanguage, isTest, LoadControlTracePool());
			Debug.Log("[Study] Comparison round replays " + AudienceExperiment.Study.ControlTrace?.source_session_id);
			if (AudienceExperiment.Study.WriteError != null)
			{
				AudienceExperiment.AbortStudy("log_write_failed");
				return;
			}
			leaving = true;
			StartCoroutine(OpenStudyScene(scene, firstDeck, secondDeck));
		}
		catch (OperationCanceledException)
		{
		}
		catch (EvcApiException ex2)
		{
			EvcApiException exception = ex2;
			error = "실험 시작 전 서버 점검에 실패했습니다. " + exception.Message;
			Debug.LogWarning("[Study] Preflight failed: " + exception.Message);
		}
		catch (Exception ex3) when (ex3 is IOException || ex3 is UnauthorizedAccessException || ex3 is ArgumentException || ex3 is InvalidOperationException)
		{
			leaving = false;
			AudienceExperiment.Clear();
			error = "실험을 시작하지 못했습니다. 자료와 로그 저장 폴더를 확인해 주세요.";
			Debug.LogWarning("[Study] " + ex3.GetType().Name);
		}
		finally
		{
			checkingServer = false;
			if ((bool)this && !leaving && startButton != null)
			{
				RefreshRegistration();
			}
		}
	}

	private static BinaryFileDto CreateSlideFile(byte[] bytes)
	{
		return (bytes == null) ? null : new BinaryFileDto
		{
			bytes = bytes,
			file_name = "study-slides.pdf",
			mime_type = "application/pdf"
		};
	}

	private List<StudyTrace> LoadControlTracePool()
	{
		List<StudyTrace> list = new List<StudyTrace>();
		string path = Path.Combine(StudyRecorder.Root, "_control-traces");
		if (!Directory.Exists(path))
		{
			return list;
		}
		foreach (string item in Directory.GetFiles(path, "*.json").OrderBy((string result) => result, StringComparer.Ordinal))
		{
			StudyTrace trace = null;
			try
			{
				trace = JsonUtility.FromJson<StudyTrace>(File.ReadAllText(item));
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
			{
			}
			if (IsValidControlTrace(trace) && trace.mapping_rule_version == mappingRuleVersion && trace.animation_set_version == animationSetVersion && trace.reaction_policy_version == "jev-content-backchannel-v113" && list.All((StudyTrace item) => item.source_session_id != trace.source_session_id))
			{
				list.Add(trace);
			}
			else
			{
				Debug.LogWarning("[Study] Comparison recording not used: " + Path.GetFileName(item));
			}
		}
		return list;
	}

	private bool IsValidControlTrace(StudyTrace trace)
	{
		int result;
		if (trace != null && !string.IsNullOrWhiteSpace(trace.source_session_id) && trace.task_duration_sec == taskDurationSeconds && trace.audience_seed >= 0)
		{
			StudyTraceOpportunity[] opportunities = trace.opportunities;
			if (opportunities != null && opportunities.Length != 0 && trace.opportunities.Any((StudyTraceOpportunity item) => item != null && item.commands?.Length > 0))
			{
				result = (trace.opportunities.Select((StudyTraceOpportunity item, int i) => item != null && item.time_sec >= 0f && item.time_sec <= (float)taskDurationSeconds && (i == 0 || (trace.opportunities[i - 1] != null && trace.opportunities[i - 1].time_sec <= item.time_sec)) && (item.commands == null || item.commands.All((UnityCommandDto command) => command != null && command.action_id != "gaze_head.speech_pause_nod"))).All((bool valid) => valid) ? 1 : 0);
				goto IL_00e7;
			}
		}
		result = 0;
		goto IL_00e7;
		IL_00e7:
		return (byte)result != 0;
	}
}
