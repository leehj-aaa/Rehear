using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Presentation;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

public sealed class StudyLauncher : MonoBehaviour
{
    private const string TestDeckDisplayName = "추천 알고리즘.pdf";

    [SerializeField] private Texture2D[] deck1;
    [SerializeField] private Texture2D[] deck2;
    [SerializeField] private string subtopic1 = "local_deck_1";
    [SerializeField] private string subtopic2 = "local_deck_2";
    [SerializeField, Min(10)] private int taskDurationSeconds = 180;
    [SerializeField] private string frameworkVersion = "pilot";
    [SerializeField] private string mappingRuleVersion = "pilot";
    [SerializeField] private string animationSetVersion = "pilot";
    [SerializeField] private string studyLocation = "lab";
    [SerializeField] private string headsetModel = "Meta Quest 3";
    [SerializeField] private TextAsset[] controlTraces;
    [SerializeField] private bool requireMatchedControl;
    [SerializeField] private EvcEnvironmentConfig evcEnvironment;
    [SerializeField] private AudioClip clickSound;

    private static readonly Texture2D[][] importedDecks = new Texture2D[2][];
    private static readonly string[] importedFiles = new string[2];
    private static readonly byte[][] importedPdfs = new byte[2][];

    private Texture2D[] testDeck;
    private bool IsTest => participant.Trim() == StudyRecorder.TestParticipantId;
    private Texture2D[] ActiveDeck1 => importedDecks[0] ?? (IsTest ? testDeck : deck1);
    private Texture2D[] ActiveDeck2 => importedDecks[1] ?? (IsTest ? ActiveDeck1 : deck2);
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
    private Label registrationStatus;
    private Button startButton;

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
        if (!FindFirstObjectByType<AudioListener>()) gameObject.AddComponent<AudioListener>();
        GlobalButtonSound.EnsureInitialized(clickSound);
        panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
        panelSettings.themeStyleSheet = Resources.Load<ThemeStyleSheet>("Study/StudyTheme");

        var uiObject = new GameObject("Study Controls");
        uiObject.SetActive(false);
        uiObject.transform.SetParent(transform, false);
        var document = uiObject.AddComponent<UIDocument>();
        document.panelSettings = panelSettings;
        uiObject.SetActive(true);
        var root = document.rootVisualElement;
        root.styleSheets.Add(Resources.Load<StyleSheet>("Study/StudyLauncher"));
        root.AddToClassList("study-ui");
        root.RegisterCallback<GeometryChangedEvent>(evt =>
        {
            float availableHeight = evt.newRect.height * panelSettings.scale;
            float scale = Mathf.Clamp(availableHeight / 640f, 0.65f, 1f);
            if (Mathf.Abs(scale - panelSettings.scale) > 0.01f) panelSettings.scale = scale;
        });
        var scroll = new ScrollView();
        scroll.AddToClassList("study-scroll");
        root.Add(scroll);
        card = new VisualElement();
        card.AddToClassList("study-card");
        scroll.Add(card);
        if (AudienceExperiment.Study == null) SuggestParticipantId();
        BuildView();
    }

    private void BuildView()
    {
        card.Clear();
        var glow = new VisualElement { pickingMode = PickingMode.Ignore };
        glow.AddToClassList("study-glow");
        card.Add(glow);
        AddLabel(card, "연구 진행자 윤보라", "study-byline");
        var study = AudienceExperiment.Study;
        if (study == null)
        {
            BuildRegistration();
            return;
        }

        AddLabel(card, study.IsTest ? "테스트 모드 · 000" : $"참가자 연구 ID · {study.ParticipantId}", "study-description");
        if (AudienceExperiment.AwaitingSurvey && !AudienceExperiment.Aborted && study.WriteError == null)
        {
            AddLabel(card, $"{study.Round}회차 발표 완료", "study-title");
            AddLabel(card, "참가자가 사후설문을 마치면 다음 단계로 진행해 주세요.", "study-description");
            if (AudienceExperiment.IsComplete)
                AddPrimary("2회차 설문 완료 · 실험 종료", () =>
                {
                    AudienceExperiment.FinishStudy();
                    if (!study.IsTest && StudyPdfImport.CanChooseFile && study.WriteError == null) ExportStatistics();
                    else BuildView();
                });
            else
                AddPrimary("1회차 설문 완료 · 2회차 시작", () =>
                {
                    if (leaving) return;
                    leaving = true;
                    SceneManager.LoadScene(AudienceExperiment.EnterStudyRound());
                });
            AddButton("실험 중단", () =>
            {
                AudienceExperiment.AbortStudy("operator_abort");
                BuildView();
            });
        }
        else
        {
            AddLabel(card, AudienceExperiment.Aborted || study.WriteError != null ? "실험 중단" : "실험 완료", "study-title");
            AddLabel(card, "기록 위치", "study-section");
            var folder = new TextField { value = study.Folder, isReadOnly = true };
            folder.AddToClassList("study-field");
            card.Add(folder);
            if (study.WriteError != null) AddLabel(card, "로그 저장 오류 · " + study.WriteError, "study-status");
            if (statisticsStatus != null) AddLabel(card, statisticsStatus, "study-status");
            if (statisticsExportFailed) AddButton("통계용 CSV 다시 생성", ExportStatistics);
            else if (statisticsStatus != null && !exportingStatistics)
                AddButton("통계 폴더 열기", () => Application.OpenURL(new Uri(StatisticsFolder(study)).AbsoluteUri));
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
    }

    private static string StatisticsFolder(StudyRecorder study) =>
        Path.Combine(Path.GetDirectoryName(study.Folder), "통계");

    internal static Task ExportStudyCsvAsync(StudyRecorder study) =>
        study.IsTest
            ? Task.Run(() => StudyPdfImport.RunPython(ExportScriptPath, study.Folder,
                "--out", Path.Combine(study.Folder, "CSV"), "--include-test"))
            : Task.Run(() => StudyPdfImport.RunPython(ExportScriptPath, Path.GetDirectoryName(study.Folder),
                "--out", StatisticsFolder(study), "--session", study.Folder));

    private void SuggestParticipantId()
    {
        try
        {
            participant = suggestedParticipantId = StudyRecorder.NextParticipantId();
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
        {
            participant = "";
            suggestedParticipantId = null;
            error = "연구 ID를 확인하지 못했습니다. 로그 저장 폴더를 확인해 주세요.";
            Debug.LogWarning("[Study] " + exception.GetType().Name);
        }
    }

    private async void ExportStatistics()
    {
        if (exportingStatistics) return;
        var study = AudienceExperiment.Study;
        exportingStatistics = true;
        statisticsExportFailed = false;
        statisticsStatus = "통계용 CSV 생성 중…";
        BuildView();
        try
        {
            await ExportStudyCsvAsync(study);
            statisticsStatus = "회차별 CSV와 A/B 비교용 CSV를 저장했습니다.";
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is InvalidOperationException || exception is System.ComponentModel.Win32Exception)
        {
            statisticsExportFailed = true;
            statisticsStatus = "원본 로그는 저장되었습니다. CSV를 열어 둔 프로그램이나 Python 설정을 확인한 뒤 다시 시도해 주세요.";
            Debug.LogWarning("[Study CSV] " + exception.Message);
        }
        finally
        {
            exportingStatistics = false;
            if (this) BuildView();
        }
    }

    private void BuildRegistration()
    {
        AddLabel(card, "VR 발표 실험", "study-title");
        AddLabel(card, "연구 ID는 자동 발급됩니다. 테스트하려면 연구 ID에 000을 입력해 주세요.", "study-description");
        AddLabel(card, "발표 자료", "study-section");
        var decks = new VisualElement();
        decks.AddToClassList("study-decks");
        card.Add(decks);
        AddDeck(decks, 0);
        AddDeck(decks, 1);

        AddLabel(card, "참가자 연구 ID", "study-section");
        var field = new TextField { value = participant, maxLength = 32 };
        field.textEdition.placeholder = "연구 ID 또는 테스트 코드 000";
        field.AddToClassList("study-field");
        field.RegisterValueChangedCallback(evt =>
        {
            participant = evt.newValue;
            error = null;
            RefreshRegistration();
        });
        card.Add(field);

        var toggle = new Toggle { text = "발표 음성 처리에 대한 참가자 동의를 확인했습니다.", value = consent };
        toggle.AddToClassList("study-consent");
        toggle.RegisterValueChangedCallback(evt =>
        {
            consent = evt.newValue;
            RefreshRegistration();
        });
        card.Add(toggle);
        registrationStatus = AddLabel(card, "", "study-status");
        startButton = AddPrimary("실험 시작", () =>
        {
            StartStudy();
            if (leaving) return;
            if (AudienceExperiment.Study != null) BuildView();
            else RefreshRegistration();
        });
        RefreshRegistration();
    }

    private IEnumerator OpenStudyScene(AsyncOperation loading, bool isTest)
    {
        startButton.SetEnabled(false);
        foreach (var button in pdfButtons) button.SetEnabled(false);
        registrationStatus.text = isTest ? "연동형 발표를 불러오는 중…" : "튜토리얼을 불러오는 중…";
        registrationStatus.style.display = DisplayStyle.Flex;
        yield return null;
        loading.allowSceneActivation = true;
    }

    private void AddDeck(VisualElement parent, int slot)
    {
        var deck = CreateButton(() => ImportDeck(slot));
        deck.tooltip = $"발표 자료 {slot + 1} PDF 선택";
        deck.AddToClassList("study-deck");
        var icon = new VisualElement { pickingMode = PickingMode.Ignore };
        icon.AddToClassList("study-upload-icon");
        deck.Add(icon);
        pdfTitles[slot] = AddLabel(deck, $"PDF {slot + 1} 선택", "study-deck-title");
        pdfStatuses[slot] = AddLabel(deck, "", "study-deck-status");
        pdfButtons[slot] = deck;
        parent.Add(deck);
    }

    private void RefreshRegistration()
    {
        if (leaving) return;
        bool isTest = IsTest;
        if (isTest && testDeck == null)
            testDeck = Resources.LoadAll<Texture2D>("Study/TestDeck").OrderBy(slide => slide.name, StringComparer.Ordinal).ToArray();
        RefreshDeck(0, ActiveDeck1);
        RefreshDeck(1, ActiveDeck2);
        bool hasDecks = ActiveDeck1?.Length > 0 && ActiveDeck2?.Length > 0;
        startButton.Q<Label>(className: "study-primary-title").text = isTest ? "테스트 시작" : "실험 시작";
        startButton.SetEnabled(!importing && !checkingServer && hasDecks && !string.IsNullOrWhiteSpace(participant) && consent);
        string status = error;
        if (checkingServer) status = "실험 서버를 확인하는 중…";
        if (importing) status = "PDF 페이지를 불러오는 중…";
        if (status == null && isTest)
            status = hasDecks ? "테스트 PDF로 연동형 발표를 바로 시작합니다." : "테스트 발표에 사용할 PDF를 선택하세요.";
        if (status == null && !StudyPdfImport.CanChooseFile && !hasDecks)
            status = "발표 자료는 Unity에서 미리 등록할 수 있습니다.";
        registrationStatus.text = status ?? "";
        registrationStatus.style.display = status == null ? DisplayStyle.None : DisplayStyle.Flex;
    }

    private void RefreshDeck(int slot, Texture2D[] slides)
    {
        bool isTest = IsTest;
        string filename = importedFiles[slot] ?? (isTest
            ? importedFiles[0] ?? (testDeck?.Length > 0 ? TestDeckDisplayName : null)
            : null);
        pdfTitles[slot].text = isTest ? $"테스트 PDF {slot + 1}" : $"PDF {slot + 1} 선택";
        pdfStatuses[slot].text = slides?.Length > 0
            ? $"{filename ?? "미리 등록된 자료"} ({slides.Length}쪽)"
            : "선택된 파일 없음";
        pdfButtons[slot].EnableInClassList("study-deck--test", isTest);
        pdfButtons[slot].SetEnabled(!importing && !checkingServer && StudyPdfImport.CanChooseFile);
    }

    private static Label AddLabel(VisualElement parent, string text, string className)
    {
        var label = new Label(text) { pickingMode = PickingMode.Ignore };
        label.AddToClassList(className);
        parent.Add(label);
        return label;
    }

    private Button AddPrimary(string title, Action action)
    {
        var button = CreateButton(action);
        button.AddToClassList("study-primary");
        AddLabel(button, title, "study-primary-title");
        var arrow = new VisualElement { pickingMode = PickingMode.Ignore };
        arrow.AddToClassList("study-arrow");
        button.Add(arrow);
        card.Add(button);
        return button;
    }

    private void AddButton(string title, Action action)
    {
        var button = CreateButton(action);
        button.text = title;
        button.AddToClassList("study-secondary");
        card.Add(button);
    }

    private static Button CreateButton(Action action) => new Button(() =>
    {
        GlobalButtonSound.Instance?.PlayClickSound();
        action();
    });

    private async void ImportDeck(int slot)
    {
        string staging = null;
        Texture2D[] slides = null;
        importing = true;
        try
        {
            string path = StudyPdfImport.ChooseFile($"발표 자료 {slot + 1} PDF 선택");
            if (string.IsNullOrEmpty(path)) return;
            error = null;
            RefreshRegistration();
            staging = Path.Combine(Path.GetTempPath(), "rehear-study-pdf-" + Guid.NewGuid().ToString("N"));
            var (pdf, pages) = await Task.Run(() =>
            {
                Directory.CreateDirectory(staging);
                var bytes = File.ReadAllBytes(path);
                string snapshot = Path.Combine(staging, "deck.pdf");
                File.WriteAllBytes(snapshot, bytes);
                return (bytes, StudyPdfImport.Render(snapshot, staging));
            });
            if (!this) return;
            slides = new Texture2D[pages.Length];
            for (int i = 0; i < pages.Length; i++)
            {
                slides[i] = new Texture2D(2, 2, TextureFormat.RGB24, false);
                slides[i].name = Path.GetFileNameWithoutExtension(pages[i]);
                if (!slides[i].LoadImage(File.ReadAllBytes(pages[i]), markNonReadable: true))
                    throw new InvalidOperationException("Unity could not load a rendered page.");
            }
            DestroySlides(importedDecks[slot]);
            importedDecks[slot] = slides;
            importedFiles[slot] = Path.GetFileName(path);
            importedPdfs[slot] = pdf;
            slides = null;
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is ArgumentException || exception is InvalidOperationException ||
            exception is System.ComponentModel.Win32Exception)
        {
            error = "PDF를 불러오지 못했습니다. 잠금이 없는 1~100쪽 PDF인지, Python·PyMuPDF가 설치되어 있는지 확인해 주세요.";
            Debug.LogWarning("[Study PDF] " + exception.Message);
        }
        finally
        {
            DestroySlides(slides);
            importing = false;
            if (this) RefreshRegistration();
            if (staging != null && Directory.Exists(staging))
            {
                try { Directory.Delete(staging, recursive: true); }
                catch (IOException exception) { Debug.LogWarning("[Study PDF] " + exception.Message); }
                catch (UnauthorizedAccessException exception) { Debug.LogWarning("[Study PDF] " + exception.Message); }
            }
        }
    }

    private static void DestroySlides(Texture2D[] slides)
    {
        if (slides == null) return;
        foreach (var slide in slides)
            if (slide) Destroy(slide);
    }

    private void OnDestroy()
    {
        if (panelSettings) Destroy(panelSettings);
    }

    private bool checkingServer;

    private async void StartStudy()
    {
        if (leaving || importing || checkingServer) return;
        bool isTest = IsTest;
        string startScene = isTest ? AudienceExperiment.BackchannelScene : AudienceExperiment.TutorialScene;
        if (!Application.CanStreamedLevelBeLoaded(startScene))
        {
            error = isTest ? "연동형 발표를 불러올 수 없습니다. 빌드의 씬 설정을 확인해 주세요."
                : "튜토리얼을 불러올 수 없습니다. 빌드의 씬 설정을 확인해 주세요.";
            return;
        }
        string id = participant.Trim();
        if (!Regex.IsMatch(id, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,31}\z") || !consent)
        {
            error = "영문·숫자·하이픈·밑줄로 된 연구 ID와 음성 처리 동의 확인이 필요합니다.";
            return;
        }
        var firstDeck = ActiveDeck1;
        var secondDeck = ActiveDeck2;
        string firstTopic = isTest ? "test_recommendation_1" : subtopic1;
        string secondTopic = isTest ? "test_recommendation_2" : subtopic2;
        if (firstDeck == null || firstDeck.Length == 0 || firstDeck.Any(slide => !slide) ||
            secondDeck == null || secondDeck.Length == 0 || secondDeck.Any(slide => !slide) ||
            string.IsNullOrWhiteSpace(firstTopic) || firstTopic.Length > 200 ||
            string.IsNullOrWhiteSpace(secondTopic) || secondTopic.Length > 200 ||
            taskDurationSeconds < 10 || string.IsNullOrWhiteSpace(frameworkVersion) ||
            string.IsNullOrWhiteSpace(mappingRuleVersion) || string.IsNullOrWhiteSpace(animationSetVersion))
        {
            error = "Unity에서 슬라이드, 발표 시간, 자료 ID 및 연구 버전 설정을 확인해 주세요.";
            return;
        }
        try
        {
            var traces = (isTest ? Array.Empty<TextAsset>() : controlTraces ?? Array.Empty<TextAsset>()).Where(asset => asset)
                .Select(asset => JsonUtility.FromJson<StudyTrace>(asset.text)).ToArray();
            if (traces.Any(trace => !IsCompatible(trace)))
            {
                error = "B 회차에 사용할 파일럿 반응 기록과 버전·발표 시간을 확인해 주세요.";
                return;
            }
            if (!isTest && requireMatchedControl && traces.Length == 0)
            {
                traces = StudyRecorder.ReadCompletedCalibrationTraces(
                    evcEnvironment ? evcEnvironment.ServerBaseUrl : null).Where(IsCompatible).ToArray();
                if (traces.Length == 0)
                {
                    error = "호환되는 비연동형 재생 기록이 없습니다. 같은 버전의 000 리허설에서 연동형 발표를 제한 시간까지 완료해 주세요.";
                    return;
                }
            }
            var trace = traces.Length == 0 ? null : traces[UnityEngine.Random.Range(0, traces.Length)];
            var settings = new StudyEvent
            {
                task_duration_sec = taskDurationSeconds, location = studyLocation, device_model = headsetModel,
                framework_version = frameworkVersion, mapping_rule_version = mappingRuleVersion,
                animation_set_version = animationSetVersion, recording_consent = consent
            };
            string testPdfPath = Path.Combine(Application.streamingAssetsPath, "Study", "Recommendation Algorithms.pdf");
            byte[] testPdf = isTest && File.Exists(testPdfPath) ? File.ReadAllBytes(testPdfPath) : null;
#if UNITY_EDITOR
            // Check before assigning a participant or entering even the B-first tutorial.
            // Otherwise a stale AI server can remain unnoticed until round two.
            if (EvcEnvironmentConfig.UseLocalRecordingServer &&
                EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync != null)
            {
                checkingServer = true;
                RefreshRegistration();
                await EvcEnvironmentConfig.EnsureLocalRecordingReadyAsync(destroyCancellationToken);
                if (!this || !isActiveAndEnabled) return;
            }
#endif
            string scene = AudienceExperiment.BeginStudy(id == suggestedParticipantId ? null : id,
                settings, trace, firstDeck, secondDeck,
                firstTopic, secondTopic,
                CreateSlideFile(importedPdfs[0] ?? testPdf),
                CreateSlideFile(importedPdfs[1] ?? (isTest ? importedPdfs[0] ?? testPdf : null)));
            if (AudienceExperiment.Study.WriteError != null)
            {
                AudienceExperiment.AbortStudy("log_write_failed");
                return;
            }
            var loading = SceneManager.LoadSceneAsync(scene);
            if (loading == null) throw new InvalidOperationException("Unable to load the study scene.");
            loading.allowSceneActivation = false;
            leaving = true;
            StartCoroutine(OpenStudyScene(loading, isTest));
        }
        catch (OperationCanceledException) { }
        catch (EvcApiException exception)
        {
            error = "실험 시작 전 서버 점검에 실패했습니다. " + exception.Message;
            Debug.LogWarning("[Study] Preflight failed: " + exception.Message);
        }
        catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException ||
            exception is ArgumentException || exception is InvalidOperationException)
        {
            leaving = false;
            AudienceExperiment.Clear();
            error = "실험을 시작하지 못했습니다. 자료와 로그 저장 폴더를 확인해 주세요.";
            Debug.LogWarning("[Study] " + exception.GetType().Name);
        }
        finally
        {
            checkingServer = false;
            if (this && !leaving && startButton != null) RefreshRegistration();
        }
    }

    private static BinaryFileDto CreateSlideFile(byte[] bytes) => bytes == null ? null :
        new BinaryFileDto { bytes = bytes, file_name = "study-slides.pdf", mime_type = "application/pdf" };

    private bool IsCompatible(StudyTrace trace) =>
        trace != null && !string.IsNullOrWhiteSpace(trace.source_session_id) &&
        trace.framework_version == frameworkVersion && trace.mapping_rule_version == mappingRuleVersion &&
        trace.animation_set_version == animationSetVersion && trace.task_duration_sec == taskDurationSeconds &&
        trace.audience_seed >= 0 && trace.opportunities?.Length > 0 &&
        trace.opportunities.Any(item => item?.commands?.Length > 0) &&
        trace.opportunities.Select((item, i) => item != null && item.time_sec >= 0 &&
            item.time_sec <= taskDurationSeconds && (i == 0 || (trace.opportunities[i - 1] != null &&
            trace.opportunities[i - 1].time_sec <= item.time_sec)) &&
            (item.commands == null || item.commands.All(command => command != null &&
                command.action_id != "gaze_head.speech_pause_nod"))).All(valid => valid);
}
