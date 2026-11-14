using UnityEngine;
using Rehear.Evc.Contracts;
using Rehear.Evc.Data;
using System;
using System.Linq;
using Random = UnityEngine.Random;

namespace Rehear.Evc.Presentation
{
    public static class AudienceExperiment
    {
        private const string RandomScene = "Scene_02_Presentation_Random";
        private static string firstScene;
        private static string secondScene;
        private static int round;
        private static int seed;
        private static string runId;
        private static ReportFeedback backchannelReport;

        public static bool IsComplete => round == 3;
        public const string LauncherScene = "Scene_Study";
        public const string TutorialScene = "Scene_00_5_Tutorial";
        public const string BackchannelScene = "Scene_02_Presentation";
        public static StudyRecorder Study { get; private set; }
        public static bool AwaitingTutorial => Study != null && Study.Round == 0 && !Aborted;
        public static bool AwaitingSurvey { get; private set; }
        public static bool Aborted { get; private set; }
        private static Texture2D[][] studyDecks;
        private static BinaryFileDto[] studySlideFiles;
        private static string[] studyTopics;

        public static bool IsStudyRound(string scene) =>
            Study != null && !AwaitingTutorial && !AwaitingSurvey && !Aborted && RoundFor(scene) > 0;

        public static Texture2D[] StudySlides => studyDecks[round - 1];
        public static BinaryFileDto StudySlideFile => studySlideFiles?[round - 1];

        public static string BeginStudy(string participantId, StudyEvent settings, StudyTrace controlTrace,
            Texture2D[] deck1, Texture2D[] deck2, string topic1, string topic2,
            BinaryFileDto pdf1 = null, BinaryFileDto pdf2 = null)
        {
            bool isTest = participantId == StudyRecorder.TestParticipantId;
            using var assignment = isTest ? null : StudyRecorder.LockAssignment();
            bool firstIsA = isTest || StudyRecorder.AssignBackchannelFirst(StudyRecorder.Root, participantId);
            var scene = Begin(BackchannelScene, firstIsA);
            if (controlTrace != null) seed = controlTrace.audience_seed;
            settings.event_type = "study_started";
            settings.visit_date = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            settings.condition_order = scene == RandomScene ? "BA" : "AB";
            settings.audience_seed = seed;
            settings.source = controlTrace?.source_session_id ?? "pilot_random";
            settings.response_schedule_version = controlTrace == null ? "pilot_random_v1" : "matched_replay_v1";
            settings.system_build_version = Application.version + "/" + Application.buildGUID;
            Study = new StudyRecorder(participantId, settings, controlTrace);
            bool swap = Random.Range(0, 2) == 0;
            studyDecks = swap ? new[] { deck2, deck1 } : new[] { deck1, deck2 };
            studySlideFiles = swap ? new[] { pdf2, pdf1 } : new[] { pdf1, pdf2 };
            studyTopics = swap ? new[] { topic2, topic1 } : new[] { topic1, topic2 };
            bool backchannelFirst = scene != RandomScene;
            settings.subtopic_A = studyTopics[backchannelFirst ? 0 : 1];
            settings.subtopic_B = studyTopics[backchannelFirst ? 1 : 0];
            Study.Record(settings);
            Application.quitting += OnQuit;
            return isTest ? PrepareStudyRound() : TutorialScene;
        }

        public static string CompleteStudyTutorial()
        {
            if (!AwaitingTutorial)
                throw new InvalidOperationException("There is no pending study tutorial.");

            Study.Record(new StudyEvent { event_type = "tutorial_completed" });
            return PrepareStudyRound();
        }

        public static string EnterStudyRound()
        {
            if (Study == null || Aborted || !AwaitingSurvey || round != 2)
                throw new InvalidOperationException("The second study round requires the first round's survey handoff.");

            return PrepareStudyRound();
        }

        private static string PrepareStudyRound()
        {
            var topic = studyTopics[round - 1];
            var presentation = new PresentationDataDto
            {
                presentation_title = topic,
                page_1 = new PresentationPage1Dto
                {
                    duration_minutes = Mathf.CeilToInt(Study.DurationSeconds / 60f),
                    environment_type = "conference",
                    qa_count = 0
                },
                page_2 = new PresentationPage2Dto(),
                page_3 = new PresentationPage3Dto
                {
                    audience_scale = EvcContractRules.StudyAudienceCount, audience_expertise = "middle", audience_interest = "middle"
                }
            };
            var validation = PresentationSessionContext.Current.BeginPresentation(presentation, localStudy: true);
            if (!validation.IsValid) throw new InvalidOperationException(string.Join(" ", validation.Errors));
            var scene = round == 1 ? firstScene : secondScene;
            if (AwaitingSurvey) Study.Record(new StudyEvent { event_type = "survey_handoff_confirmed" });
            AwaitingSurvey = false;
            Study.StartRound(round, scene == RandomScene ? "B" : "A", topic);
            Study.Record(new StudyEvent
            {
                event_type = "round_assigned", deck_name = topic,
                slide_names = StudySlides.Select(slide => slide.name).ToArray(),
                slide_count = StudySlides.Length,
                slide_context_status = StudySlideFile == null ? "no_pdf" : "pdf_selected",
                task_duration_sec = Study.DurationSeconds
            });
            return scene;
        }

        public static void CompleteStudyRound(double elapsed, string reason)
        {
            Study.Record(new StudyEvent { event_type = "round_ended", time_sec = elapsed, reason = reason });
            if (Study.Condition == "A" && reason == "time_limit") Study.SaveTrace(elapsed);
            round++;
            AwaitingSurvey = true;
            PresentationSessionContext.Current.ClearEvcSession();
        }

        public static void FinishStudy(bool surveyHandoffConfirmed = true)
        {
            if (Study == null || !IsComplete || !AwaitingSurvey) return;
            if (surveyHandoffConfirmed) Study.Record(new StudyEvent { event_type = "survey_handoff_confirmed" });
            Study.Record(new StudyEvent { event_type = "study_ended", status = "completed" });
            AwaitingSurvey = false;
            Study.Dispose();
        }

        public static void AbortStudy(string reason)
        {
            if (Study == null || Aborted || (IsComplete && !AwaitingSurvey)) return;
            Study.Record(new StudyEvent { event_type = "study_ended", status = "aborted", reason = reason });
            Study.Dispose();
            Aborted = true;
        }

        private static void OnQuit() => AbortStudy("application_quit");

        public static string Begin(string backchannelScene) => Begin(backchannelScene, null);

        private static string Begin(string backchannelScene, bool? firstIsA)
        {
            Clear();
            RuntimeReportData.Clear();
            bool backchannelFirst = firstIsA ?? (Random.Range(0, 2) == 0);
            firstScene = backchannelFirst ? backchannelScene : RandomScene;
            secondScene = backchannelFirst ? RandomScene : backchannelScene;
            round = 1;
            seed = Random.Range(0, int.MaxValue);
            runId = System.Guid.NewGuid().ToString("N");
            Debug.Log($"[Audience experiment] run={runId} order={(backchannelFirst ? "AB" : "BA")} seed={seed}");
            return firstScene;
        }

        public static int RoundFor(string sceneName) =>
            (round == 1 && sceneName == firstScene) || (round == 2 && sceneName == secondScene) ? round : 0;

        public static int? SeedFor(string sceneName) => RoundFor(sceneName) > 0 ? seed : null;

        public static bool TryCompleteRound(string sceneName, ReportFeedback report, out string nextScene)
        {
            nextScene = null;
            if (RoundFor(sceneName) == 0)
                return false;

            bool random = sceneName == RandomScene;
            if (!random)
                backchannelReport = report;

            Debug.Log($"[Audience experiment] run={runId} round={round} condition={(random ? "B" : "A")} completed");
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
            Application.quitting -= OnQuit;
            Study = null;
            studyDecks = null;
            studySlideFiles = null;
            studyTopics = null;
            Aborted = AwaitingSurvey = false;
            firstScene = secondScene = runId = null;
            backchannelReport = null;
            round = seed = 0;
        }
    }
}
