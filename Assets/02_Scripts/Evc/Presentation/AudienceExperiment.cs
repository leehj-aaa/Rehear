using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Transport;
using System.Threading.Tasks;
using Rehear.Evc.Data;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace Rehear.Evc.Presentation
{
	public static class AudienceExperiment
	{
		private const string RandomScene = "Scene_02_Presentation_Random";

		private static string firstScene;

		private static string secondScene;

		private static AsyncOperation tutorialPresentationLoad;

		private static string tutorialPresentationScene;

		private static bool studyDeckPreparationStarted;

		private static int round;

		private static int seed;

		private static int? testAppearanceSeed;

		private static string runId;

		private static ReportFeedback backchannelReport;

		public const string LauncherScene = "Scene_Study";

		public const string TutorialScene = "Scene_00_5_Tutorial";

		public const string BackchannelScene = "Scene_02_Presentation";

		private static Texture2D[][] studyDecks;

		private static BinaryFileDto[] studySlideFiles;

		private static string[] studyTopics;

		private static string[] studySpeechLanguages;

		public static bool IsComplete => round == 3;

		public static StudyRecorder Study { get; private set; }

		public static bool AwaitingTutorial => Study != null && Study.Round == 0 && !Aborted;

		public static bool AwaitingSurvey { get; private set; }

		public static bool Aborted { get; private set; }

		public static string StudyInterfaceLanguage
		{
			get
			{
				object obj = Study?.SpeechLanguage;
				if (obj == null)
				{
					string[] array = studySpeechLanguages;
					obj = ((array != null && array.Contains("zh-CN")) ? "zh-CN" : null);
				}
				return (string)obj;
			}
		}

		public static Texture2D[] StudySlides => studyDecks[round - 1];

		public static BinaryFileDto StudySlideFile
		{
			get
			{
				BinaryFileDto[] array = studySlideFiles;
				return (array != null) ? array[round - 1] : null;
			}
		}

		public static bool IsStudyRound(string scene)
		{
			return Study != null && !AwaitingTutorial && !AwaitingSurvey && !Aborted && RoundFor(scene) > 0;
		}

		public static Texture2D StudyTutorialSlide(int presentationNumber)
		{
			int num = presentationNumber - 1;
			if (!AwaitingTutorial || studyDecks == null || num < 0 || num >= studyDecks.Length)
			{
				return null;
			}
			Texture2D[] array = studyDecks[num];
			return (array != null && array.Length != 0) ? array[0] : null;
		}

		public static string BeginStudy(string participantId, StudyEvent settings, StudyTrace controlTrace, Texture2D[] deck1, Texture2D[] deck2, string topic1, string topic2, BinaryFileDto pdf1 = null, BinaryFileDto pdf2 = null, string speechLanguage1 = "ko-KR", string speechLanguage2 = "ko-KR", bool skipTutorial = true, IReadOnlyList<StudyTrace> controlPool = null)
		{
			bool flag = participantId == "000";
			using (flag ? null : StudyRecorder.LockAssignment())
			{
				bool flag2 = flag || StudyRecorder.AssignBackchannelFirst(StudyRecorder.Root, participantId);
				StudyTrace studyTrace = ((controlPool != null && controlPool.Count > 0) ? StudyRecorder.AssignControlTrace(StudyRecorder.Root, participantId, flag2, controlPool) : null);
				if (studyTrace != null)
				{
					controlTrace = studyTrace;
					settings.response_schedule_version = "pooled_linked_replay_v1";
				}
				string text = Begin("Scene_02_Presentation", flag2);
				if (flag)
				{
					testAppearanceSeed = seed;
				}
				if (controlTrace != null)
				{
					seed = controlTrace.audience_seed;
				}
				settings.event_type = "study_started";
				settings.visit_date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
				settings.condition_order = ((text == "Scene_02_Presentation_Random") ? "BA" : "AB");
				settings.audience_seed = seed;
				settings.source = controlTrace?.source_session_id ?? "pilot_random";
				settings.response_schedule_version = ((controlTrace == null) ? "pilot_random_v1" : (settings.response_schedule_version ?? "matched_replay_v1"));
				settings.system_build_version = Application.version + "/" + Application.buildGUID;
				Study = new StudyRecorder(participantId, settings, controlTrace);
				bool flag3 = UnityEngine.Random.Range(0, 2) == 0;
				studyDecks = ((!flag3) ? new Texture2D[2][] { deck1, deck2 } : new Texture2D[2][] { deck2, deck1 });
				studySlideFiles = ((!flag3) ? new BinaryFileDto[2] { pdf1, pdf2 } : new BinaryFileDto[2] { pdf2, pdf1 });
				studyTopics = ((!flag3) ? new string[2] { topic1, topic2 } : new string[2] { topic2, topic1 });
				studySpeechLanguages = ((!flag3) ? new string[2] { speechLanguage1, speechLanguage2 } : new string[2] { speechLanguage2, speechLanguage1 });
				bool flag4 = text != "Scene_02_Presentation_Random";
				settings.subtopic_A = studyTopics[(!flag4) ? 1u : 0u];
				settings.subtopic_B = studyTopics[flag4 ? 1 : 0];
				Study.Record(settings);
				Application.quitting += OnQuit;
				return (flag & skipTutorial) ? PrepareStudyRound() : "Scene_00_5_Tutorial";
			}
		}

		public static string CompleteStudyTutorial()
		{
			if (!AwaitingTutorial)
			{
				throw new InvalidOperationException("There is no pending study tutorial.");
			}
			Study.Record(new StudyEvent
			{
				event_type = "tutorial_completed"
			});
			return PrepareStudyRound();
		}

		public static void PrepareStudyDecksFromTutorial()
		{
#if UNITY_EDITOR
			if (!AwaitingTutorial || studyDeckPreparationStarted || studySlideFiles == null ||
			    !EvcEnvironmentConfig.UseLocalRecordingServer ||
			    !Uri.TryCreate(EvcEnvironmentConfig.LocalRecordingBaseUrl, UriKind.Absolute, out var localServer) ||
			    !localServer.IsLoopback)
				return;
			studyDeckPreparationStarted = true;
			_ = PrepareStudyDecksAsync(Study, studySlideFiles, localServer);
#endif
		}

		private static async Task PrepareStudyDecksAsync(StudyRecorder study, BinaryFileDto[] decks, Uri localServer)
		{
			for (int i = 0; i < decks.Length && ReferenceEquals(Study, study) && !Aborted; i++)
			{
				var deck = decks[i];
				if (deck?.IsValid != true || (i != 0 && ReferenceEquals(deck, decks[0]))) continue;
				try
				{
					await UnityWebRequestEvcApiClient.PrepareStudyDeckAsync(localServer, deck, System.Threading.CancellationToken.None);
					if (ReferenceEquals(Study, study) && !Aborted)
						study.Record(new StudyEvent { event_type = "study_deck_prepared", step = i + 1 });
				}
				catch (EvcApiException error)
				{
					Debug.LogWarning("[Study] Background slide preparation unavailable: " + error.ErrorCode);
				}
			}
		}

		public static void PreloadStudyPresentationFromTutorial()
		{
			if (!AwaitingTutorial || tutorialPresentationLoad != null || string.IsNullOrEmpty(firstScene) ||
			    !Application.CanStreamedLevelBeLoaded(firstScene))
			{
				return;
			}

			var operation = SceneManager.LoadSceneAsync(firstScene);
			if (operation == null)
			{
				return;
			}
			operation.allowSceneActivation = false;
			operation.priority = -1;
			tutorialPresentationScene = firstScene;
			tutorialPresentationLoad = operation;
		}

		public static string EnterStudyRound()
		{
			if (Study == null || Aborted || !AwaitingSurvey || round != 2)
			{
				throw new InvalidOperationException("The second study round requires the first round's survey handoff.");
			}
			return PrepareStudyRound();
		}

		public static void LoadStudySceneAsync(string scene)
		{
			if (!Application.CanStreamedLevelBeLoaded(scene))
			{
				throw new InvalidOperationException("Study scene is unavailable: " + scene);
			}
			ThreadPriority previousPriority = Application.backgroundLoadingPriority;
			double startedAt = Time.realtimeSinceStartupAsDouble;
			Application.backgroundLoadingPriority = ThreadPriority.High;
			try
			{
				AsyncOperation asyncOperation = tutorialPresentationScene == scene ? tutorialPresentationLoad : null;
				if (tutorialPresentationLoad != null)
				{
					// Unity cannot cancel a scene preload. Release its activation gate before making another request.
					tutorialPresentationLoad.allowSceneActivation = true;
					tutorialPresentationLoad = null;
					tutorialPresentationScene = null;
				}
				asyncOperation ??= SceneManager.LoadSceneAsync(scene);
				if (asyncOperation == null)
				{
					throw new InvalidOperationException("Unable to load the study scene: " + scene);
				}
				asyncOperation.completed += (AsyncOperation _) =>
				{
					Application.backgroundLoadingPriority = previousPriority;
					Debug.Log($"[Study] Scene {scene} loaded in {Time.realtimeSinceStartupAsDouble - startedAt:F2}s.");
				};
			}
			catch
			{
				Application.backgroundLoadingPriority = previousPriority;
				throw;
			}
		}

		private static string PrepareStudyRound()
		{
			string text = studyTopics[round - 1];
			PresentationDataDto data = new PresentationDataDto
			{
				presentation_title = text,
				page_1 = new PresentationPage1Dto
				{
					duration_minutes = Mathf.CeilToInt((float)Study.DurationSeconds / 60f),
					environment_type = "conference",
					qa_count = 0
				},
				page_2 = new PresentationPage2Dto(),
				page_3 = new PresentationPage3Dto
				{
					audience_scale = 10,
					audience_expertise = "middle",
					audience_interest = "middle"
				}
			};
			PresentationValidationResult presentationValidationResult = PresentationSessionContext.Current.BeginPresentation(data, localStudy: true);
			if (!presentationValidationResult.IsValid)
			{
				throw new InvalidOperationException(string.Join(" ", presentationValidationResult.Errors));
			}
			string text2 = ((round == 1) ? firstScene : secondScene);
			if (AwaitingSurvey)
			{
				Study.Record(new StudyEvent
				{
					event_type = "survey_handoff_confirmed"
				});
			}
			AwaitingSurvey = false;
			Study.StartRound(round, (text2 == "Scene_02_Presentation_Random") ? "B" : "A", text, studySpeechLanguages[round - 1]);
			Study.Record(new StudyEvent
			{
				event_type = "round_assigned",
				deck_name = text,
				speech_language = Study.SpeechLanguage,
				slide_names = StudySlides.Select((Texture2D slide) => slide.name).ToArray(),
				slide_count = StudySlides.Length,
				slide_context_status = ((StudySlideFile == null) ? "no_pdf" : "pdf_selected"),
				task_duration_sec = Study.DurationSeconds
			});
			return text2;
		}

		public static void CompleteStudyRound(double elapsed, string reason)
		{
			Study.Record(new StudyEvent
			{
				event_type = "round_ended",
				time_sec = elapsed,
				reason = reason
			});
			if (Study.Condition == "A" && reason == "time_limit")
			{
				Study.SaveTrace(elapsed);
			}
			round++;
			AwaitingSurvey = true;
			PresentationSessionContext.Current.ClearEvcSession();
		}

		public static void FinishStudy(bool surveyHandoffConfirmed = true)
		{
			if (Study != null && IsComplete && AwaitingSurvey)
			{
				if (surveyHandoffConfirmed)
				{
					Study.Record(new StudyEvent
					{
						event_type = "survey_handoff_confirmed"
					});
				}
				Study.Record(new StudyEvent
				{
					event_type = "study_ended",
					status = "completed"
				});
				AwaitingSurvey = false;
				Study.Dispose();
			}
		}

		public static void AbortStudy(string reason)
		{
			if (Study != null && !Aborted && (!IsComplete || AwaitingSurvey))
			{
				Study.Record(new StudyEvent
				{
					event_type = "study_ended",
					status = "aborted",
					reason = reason
				});
				Study.Dispose();
				Aborted = true;
			}
		}

		private static void OnQuit()
		{
			AbortStudy("application_quit");
		}

		public static string Begin(string backchannelScene)
		{
			return Begin(backchannelScene, null);
		}

		private static string Begin(string backchannelScene, bool? firstIsA)
		{
			Clear();
			RuntimeReportData.Clear();
			bool flag = firstIsA ?? (UnityEngine.Random.Range(0, 2) == 0);
			firstScene = (flag ? backchannelScene : "Scene_02_Presentation_Random");
			secondScene = (flag ? "Scene_02_Presentation_Random" : backchannelScene);
			round = 1;
			seed = UnityEngine.Random.Range(0, int.MaxValue);
			runId = Guid.NewGuid().ToString("N");
			Debug.Log(string.Format("[Audience experiment] run={0} order={1} seed={2}", runId, flag ? "AB" : "BA", seed));
			return firstScene;
		}

		public static int RoundFor(string sceneName)
		{
			return ((round == 1 && sceneName == firstScene) || (round == 2 && sceneName == secondScene)) ? round : 0;
		}

		public static int? SeedFor(string sceneName)
		{
			return (RoundFor(sceneName) > 0) ? new int?(seed) : ((int?)null);
		}

		public static int? TestAppearanceSeedFor(string sceneName)
		{
			return (RoundFor(sceneName) > 0) ? testAppearanceSeed : ((int?)null);
		}

		public static bool TryCompleteRound(string sceneName, ReportFeedback report, out string nextScene)
		{
			nextScene = null;
			if (RoundFor(sceneName) == 0)
			{
				return false;
			}
			bool flag = sceneName == "Scene_02_Presentation_Random";
			if (!flag)
			{
				backchannelReport = report;
			}
			Debug.Log(string.Format("[Audience experiment] run={0} round={1} condition={2} completed", runId, round, flag ? "B" : "A"));
			if (round == 1)
			{
				nextScene = secondScene;
				PresentationSessionContext.Current.ClearEvcSession();
			}
			else
			{
				RuntimeReportData.Set(backchannelReport);
				backchannelReport = null;
			}
			round++;
			return true;
		}

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		public static void Clear()
		{
			AbortStudy("study_reset");
			if (tutorialPresentationLoad != null)
			{
				tutorialPresentationLoad.allowSceneActivation = true;
				tutorialPresentationLoad = null;
				tutorialPresentationScene = null;
			}
			Application.quitting -= OnQuit;
			Study = null;
			studyDecks = null;
			studySlideFiles = null;
			studyDeckPreparationStarted = false;
			studyTopics = null;
			studySpeechLanguages = null;
			Aborted = (AwaitingSurvey = false);
			firstScene = (secondScene = (runId = null));
			backchannelReport = null;
			round = (seed = 0);
			testAppearanceSeed = null;
		}
	}
}
