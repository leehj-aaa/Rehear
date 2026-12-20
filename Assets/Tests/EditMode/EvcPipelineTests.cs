using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Rehear.Evc.Audience;
using Rehear.Evc.Audio;
using Rehear.Evc.Config;
using Rehear.Evc.Contracts;
using Rehear.Evc.Data;
using Rehear.Evc.Presentation;
using Rehear.Evc.Questions;
using Rehear.Evc.Report;
using Rehear.Evc.Session;
using Rehear.Evc.Transport;
using Rehear.Evc.Update;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace Rehear.Evc.Tests
{
    public sealed class EvcPipelineTests
    {
        [NUnit.Framework.Test]
        public void ObservedQuestionAndAnswerTimesSerializeWithoutEstimation()
        {
            var timing = Rehear.Evc.Audio.AzureQuestionSpeechClient.QuestionAnswerTiming.FromObserved(105, 117, 120, 138, 12);
            var copy = UnityEngine.JsonUtility.FromJson<Rehear.Evc.Audio.AzureQuestionSpeechClient.QuestionAnswerTiming>(UnityEngine.JsonUtility.ToJson(timing));
            NUnit.Framework.Assert.AreEqual(105d, copy.question_start_sec);
            NUnit.Framework.Assert.AreEqual(117d, copy.question_end_sec);
            NUnit.Framework.Assert.AreEqual(120d, copy.answer_start_sec);
            NUnit.Framework.Assert.AreEqual(138d, copy.answer_end_sec);
            NUnit.Framework.Assert.AreEqual(12d, copy.question_audio_duration_sec);
            NUnit.Framework.Assert.IsNull(Rehear.Evc.Audio.AzureQuestionSpeechClient.QuestionAnswerTiming.FromObserved(null, 117, 120, 138, 12));
            NUnit.Framework.Assert.Throws<System.InvalidOperationException>(() => Rehear.Evc.Audio.AzureQuestionSpeechClient.QuestionAnswerTiming.FromObserved(105, 117, 116, 138, 12));
        }

        [TestCase(0, 1, ",\"next_question\":null")]
        [TestCase(0, 1, "")]
        [TestCase(0, 1, ",\"next_question\":{}")]
        [TestCase(1, 2, ",\"next_question\":null")]
        public void AdaptiveAnswer_TerminalResponseEndsQa(int questionIndex, int total, string nextJson)
        {
            var response = AzureQuestionSpeechClient.ParseAnswerResponse(
                SavedAnswerJson(questionIndex, total, nextJson), questionIndex, "request-1");
            Assert.That(response.next_question, Is.Null);
            WithQuestionManager(questionIndex, (component, type) =>
            {
                type.GetMethod("ApplyAdaptiveAnswer", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(component, new object[] { response });
                Assert.That(type.GetField("questionCount", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(component), Is.EqualTo(total));
            });
        }

        [Test]
        public void AdaptiveAnswer_ValidFollowupIsRetained()
        {
            var response = AzureQuestionSpeechClient.ParseAnswerResponse(SavedAnswerJson(0, 2,
                ",\"next_question\":{\"id\":\"q2\",\"order\":2,\"question\":\"Follow-up?\"}"), 0, "request-1");
            WithQuestionManager(0, (component, type) =>
            {
                type.GetMethod("ApplyAdaptiveAnswer", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(component, new object[] { response });
                var questions = (string[])type.GetField("questionContents").GetValue(component);
                Assert.That(questions[1], Is.EqualTo("Follow-up?"));
            });
        }

        [TestCase(2, ",\"next_question\":null")]
        [TestCase(2, ",\"next_question\":{\"id\":\"q3\",\"order\":3,\"question\":\"Wrong order\"}")]
        [TestCase(2, ",\"next_question\":{\"id\":\"q2\",\"order\":2,\"question\":\"\"}")]
        [TestCase(1, ",\"next_question\":{\"id\":\"q2\",\"order\":2,\"question\":\"Contradictory\"}")]
        public void AdaptiveAnswer_InvalidFollowupCannotAdvance(int total, string nextJson)
        {
            var response = AzureQuestionSpeechClient.ParseAnswerResponse(
                SavedAnswerJson(0, total, nextJson), 0, "request-1");
            WithQuestionManager(0, (component, type) =>
            {
                var error = Assert.Throws<TargetInvocationException>(() =>
                    type.GetMethod("ApplyAdaptiveAnswer", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(component, new object[] { response }));
                Assert.That(error.InnerException, Is.TypeOf<InvalidOperationException>());
                Assert.That(((string[])type.GetField("questionContents").GetValue(component))[1], Is.EqualTo("Original"));
            });
        }

        [Test]
        public void AdaptiveAnswer_UnsavedAndMismatchedResultsDoNotAdvance()
        {
            const string unsaved = "{\"question_index\":0,\"request_id\":\"request-1\",\"saved\":false,\"transcript\":\"\"}";
            Assert.That(AzureQuestionSpeechClient.ParseAnswerResponse(unsaved, 0, "request-1"), Is.Null);
            Assert.Throws<InvalidOperationException>(() =>
                AzureQuestionSpeechClient.ParseAnswerResponse(SavedAnswerJson(0, 1, ""), 0, "different-request"));
        }

        private static string SavedAnswerJson(int questionIndex, int total, string nextJson)
        {
            return "{\"question_index\":" + questionIndex + ",\"request_id\":\"request-1\",\"saved\":true,\"transcript\":\"Answer\",\"total\":" + total + nextJson + "}";
        }

        private static void WithQuestionManager(int questionIndex, Action<Component, Type> assertion)
        {
            var type = Type.GetType("QuestionAnswerManager, Assembly-CSharp", throwOnError: true);
            var go = new GameObject("Adaptive QA regression");
            go.SetActive(false);
            try
            {
                var component = go.AddComponent(type);
                type.GetField("questionCount", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(component, 2);
                type.GetField("currentIdx", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(component, questionIndex);
                type.GetField("questionContents").SetValue(component, new[] { "First", "Original" });
                assertion(component, type);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void PlaybackPresets_ChangeOnlyOnsetOffsetAndIntensity()
        {
            var command = new UnityCommandDto
            {
                selected_variation_id = "RX_11.approving_nod", start_time = 10f, duration = 2f, intensity = 1f
            };
            var coordinator = typeof(AudienceReactionCoordinator);
            var intensity = (Func<float, float, float>)coordinator.GetMethod("PresetExpressionIntensity", BindingFlags.Static | BindingFlags.NonPublic).CreateDelegate(typeof(Func<float, float, float>));
            var delay = (Func<float, float>)coordinator.GetMethod("PresetResponseDelay", BindingFlags.Static | BindingFlags.NonPublic).CreateDelegate(typeof(Func<float, float>));
            var quieter = (UnityCommandDto)typeof(UnityCommandDto).GetMethod("WithIntensity", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(command, new object[] { intensity(command.intensity, .30f) });
            Assert.That(quieter.intensity, Is.EqualTo(.8f).Within(.0001f));
            Assert.That(quieter.selected_variation_id, Is.EqualTo(command.selected_variation_id));
            Assert.That(quieter.start_time, Is.EqualTo(command.start_time));
            Assert.That(quieter.duration, Is.EqualTo(command.duration));
            Assert.That(command.intensity, Is.EqualTo(1f));
            Assert.That(quieter.AuthoredIntensity, Is.EqualTo(command.intensity));
            Assert.That(intensity(1f, .70f), Is.EqualTo(1f));
            Assert.That(intensity(1f, 0f), Is.EqualTo(1f));
            Assert.That(delay(.40f), Is.EqualTo(.105f).Within(.0001f));
            Assert.That(delay(.75f), Is.Zero);
            Assert.That(delay(0f), Is.Zero);
        }

        [Test]
        public void VocalPresets_AssignEveryManuscriptProbabilityOncePerSeed()
        {
            var assign = (Func<int, float[]>)typeof(StudyRecorder)
                .GetMethod("AssignVocalProbabilities", BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate(typeof(Func<int, float[]>));
            float[] probabilities = assign(214);
            Assert.That(probabilities, Is.EqualTo(assign(214)));
            Assert.That(probabilities, Is.EquivalentTo(new[]
            {
                .071f, .119f, .163f, .206f, .249f, .293f, .340f, .390f, .447f, .520f
            }));
        }

        [Test]
        public void VocalPresets_ConsiderAnEligibleLinkedCueOnceAndPreserveReplay()
        {
            using var recorder = new StudyRecorder(StudyRecorder.TestParticipantId,
                new StudyEvent { audience_seed = 214, task_duration_sec = 60 }, null);
            try
            {
                recorder.StartRound(1, "A", "test topic");
                string first = recorder.BackchannelVocalPreferenceBlock("utterance-1", "audience_01", "approval", 8.0);
                Assert.That(first == null || first == "audience_vocal_preference", Is.True);
                Assert.That(recorder.BackchannelVocalPreferenceBlock("utterance-1", "audience_01", "second layer", 8.1),
                    Is.EqualTo("vocal_opportunity_already_considered"));
                recorder.BackchannelVocalPreferenceBlock("utterance-1", "audience_02", "approval", 8.4);

                recorder.StartRound(2, "B", "test topic");
                Assert.That(recorder.BackchannelVocalPreferenceBlock("replay-1", "audience_01", "approval", 8.0), Is.Null);
                Assert.That(recorder.BackchannelVocalPreferenceBlock("replay-1", "audience_01", "second layer", 8.1), Is.Null);

                recorder.Dispose();
                var decisions = File.ReadAllLines(Path.Combine(recorder.Folder, "events.jsonl"))
                    .Select(JsonUtility.FromJson<StudyEvent>)
                    .Where(entry => entry.event_type == "vocal_preference_decision").ToArray();
                Assert.That(decisions.Select(entry => entry.agent_id), Is.EqualTo(new[] { "audience_01", "audience_02" }));
                Assert.That(decisions.All(entry => entry.condition_type == "A"), Is.True);
            }
            finally
            {
                recorder.Dispose();
                File.Delete(Path.Combine(recorder.Folder, "events.jsonl"));
                Directory.Delete(recorder.Folder);
            }
        }

        [TestCase("speech_point_understood", "CT_01.comprehension_nod", .50f, -.20f, .40f, BackchannelVocalCue.FollowingComprehension)]
        [TestCase("speech_point_understood", "CT_01.stable_comprehension", .22f, -.01f, .08f, BackchannelVocalCue.FollowingComprehension)]
        [TestCase("working_through_explanation", "EM_02.curious_head_tilt", .13f, 0f, -.07f, BackchannelVocalCue.Confusion)]
        [TestCase("during_speech", "EM_02.curious_head_tilt", .13f, 0f, -.07f, BackchannelVocalCue.Silent)]
        [TestCase("speech_point_key_understood", "CT_01.comprehension_nod", .50f, -.20f, .40f, BackchannelVocalCue.KeyPointComprehension)]
        [TestCase("speech_point_key_follow", "CT_01.comprehension_nod", .007f, -.047f, -.208f, BackchannelVocalCue.KeyPointComprehension)]
        [TestCase("speech_point_key_follow", "CT_01.comprehension_nod", .007f, -.047f, -.30f, BackchannelVocalCue.Silent)]
        [TestCase("followed_explanation", "ACT_09.note_taking", .25f, 0f, .15f, BackchannelVocalCue.FollowingComprehension)]
        [TestCase("followed_explanation", "ACT_01.laptoptyping", .25f, 0f, .15f, BackchannelVocalCue.FollowingComprehension)]
        [TestCase("critical_recording", "ACT_09.note_taking", .25f, 0f, .15f, BackchannelVocalCue.Silent)]
        [TestCase("support_followup_acknowledged", "CT_01.comprehension_nod", .50f, -.20f, .40f, BackchannelVocalCue.Silent)]
        [TestCase("utterance_boundary", "CT_04.clarity_recovery_01", .50f, .05f, .40f, BackchannelVocalCue.Comprehension)]
        [TestCase("speech_point_understood", "CT_01.comprehension_nod", .50f, .10f, -.20f, BackchannelVocalCue.Silent)]
        [TestCase("critical_content", "EM_05.cold_monitoring", .45f, -.25f, .45f, BackchannelVocalCue.SkepticalHum)]
        [TestCase("critical_content", "EM_05.cold_monitoring", .45f, -.25f, -.35f, BackchannelVocalCue.Silent)]
        [TestCase("utterance_boundary", "CT_05.head_tilt_recheck", .40f, -.25f, -.35f, BackchannelVocalCue.Confusion)]
        [TestCase("slide_hard_to_follow", "ACT_11.confused_02", .40f, -.20f, -.35f, BackchannelVocalCue.RecheckHum)]
        [TestCase("slide_transition", "ACT_11.confused_02", .40f, -.20f, -.35f, BackchannelVocalCue.Silent)]
        [TestCase("sustained_quiet_disengagement", "EM_07.closed_posture_negative", -.30f, -.20f, .20f, BackchannelVocalCue.BoredSigh)]
        [TestCase("utterance_boundary", "EM_07.closed_posture_negative", -.30f, -.20f, .20f, BackchannelVocalCue.Silent)]
        public void BackchannelPlan_UsesStateAndPresentationContext(string trigger, string variation, float engagement,
            float valence, float comprehension, BackchannelVocalCue expected)
        {
            var command = new UnityCommandDto { agent_id = "audience_02", layer = "Body", selected_variation_id = variation };
            var response = new AudienceReactionResponse
            {
                commands = new[] { command },
                audiences = new[]
                {
                    new AudienceUpdateDto { agent_id = "audience_01", state = new EvcStateDto() },
                    new AudienceUpdateDto
                    {
                        agent_id = "audience_02",
                        previous_state = new EvcStateDto { C = .15f },
                        state = new EvcStateDto { E = engagement, V = valence, C = comprehension }
                    }
                },
                study_decision = new ReactionStudyDecision { intended_trigger = trigger }
            };

            AudienceReactionCoordinator.PlanBackchannel(response);

            Assert.That(command.backchannel_vocal, Is.EqualTo(expected));
            var replay = JsonUtility.FromJson<UnityCommandDto>(JsonUtility.ToJson(command));
            Assert.That(replay.backchannel_vocal, Is.EqualTo(expected));
        }

        [Test]
        public void BackchannelPlan_PreservesExplicitSilenceAndDistinguishesLaughterFromASmile()
        {
            var laugh = new UnityCommandDto { action_id = "body.laugh" };
            var silent = new UnityCommandDto { action_id = "face.humor_smile", backchannel_vocal = BackchannelVocalCue.Silent };
            var smile = new UnityCommandDto { action_id = "face.approving_smile" };
            AudienceReactionCoordinator.PlanBackchannel(new AudienceReactionResponse
            {
                commands = new[] { laugh, silent, smile },
                study_decision = new ReactionStudyDecision { intended_trigger = "deliberate_humor" }
            });

            Assert.That(laugh.backchannel_vocal, Is.EqualTo(BackchannelVocalCue.Laugh));
            Assert.That(silent.backchannel_vocal, Is.EqualTo(BackchannelVocalCue.Silent));
            Assert.That(smile.backchannel_vocal, Is.EqualTo(BackchannelVocalCue.Silent));
            Assert.That(JsonUtility.FromJson<UnityCommandDto>("{}").backchannel_vocal, Is.EqualTo(BackchannelVocalCue.Legacy));
        }

        [Test]
        public void PresenterGaze_UsesSustainedAwayAndKeepsSlidesNeutral()
        {
            var gaze = new PresenterGazeAssessment();
            for (int i = 0; i <= 60; i++)
            {
                var target = i < 10 ? PresenterGazeTarget.Audience : i < 20 ? PresenterGazeTarget.Slide :
                    i < 30 ? PresenterGazeTarget.Away : i < 40 ? PresenterGazeTarget.Slide : PresenterGazeTarget.Away;
                gaze.Observe(i / 10.0, target);
            }
            Assert.That(gaze.Score(0, 1), Is.EqualTo(.35f).Within(.0001));
            Assert.That(gaze.AudienceRatio(0, 1), Is.EqualTo(1f).Within(.0001));
            Assert.That(gaze.AudienceRatio(0, 2), Is.EqualTo(.5f).Within(.0001));
            Assert.That(gaze.AudienceRatio(1, 3), Is.Zero);
            Assert.That(gaze.Score(1, 3), Is.Zero);
            Assert.That(gaze.Score(4, 5), Is.Zero);
            Assert.That(gaze.Score(5, 6), Is.EqualTo(-.325f).Within(.0001));

            gaze.Observe(8, PresenterGazeTarget.Away);
            for (int i = 81; i <= 90; i++) gaze.Observe(i / 10.0, PresenterGazeTarget.Away);
            Assert.That(gaze.Score(6, 8), Is.Null);
            Assert.That(gaze.AudienceRatio(6, 8), Is.Null);
            Assert.That(gaze.Score(8, 9), Is.Zero);
            gaze.Reset();
            Assert.That(gaze.Score(0, 1), Is.Null);
        }

        [Test]
        public void PresenterGaze_UsesTheSpeechWindowWhenEarlierAudienceAttentionDiffers()
        {
            var afterSlides = new PresenterGazeAssessment();
            var afterAudience = new PresenterGazeAssessment();
            for (int i = 0; i <= 120; i++)
            {
                double time = i / 10.0;
                afterSlides.Observe(time, i < 100 ? PresenterGazeTarget.Slide : PresenterGazeTarget.Audience);
                afterAudience.Observe(time, PresenterGazeTarget.Audience);
            }
            Assert.That(afterSlides.Score(10, 12), Is.EqualTo(.35f).Within(.0001f));
            Assert.That(afterAudience.Score(10, 12), Is.EqualTo(.35f).Within(.0001f));
        }

        [Test]
        public void AudienceProfile_ReadsIndividualInterestAndKnowledgeFromServer()
        {
            var response = JsonUtility.FromJson<SmartStartResponse>(
                "{\"audiences\":[{\"agent_id\":\"audience_01\",\"profile\":{\"row\":\"rear\",\"seat\":\"left\",\"has_laptop\":true,\"topic_interest\":0.61,\"prior_knowledge\":0.38}}]}");
            Assert.That(response.audiences[0].profile.topic_interest, Is.EqualTo(.61f).Within(.0001f));
            Assert.That(response.audiences[0].profile.prior_knowledge, Is.EqualTo(.38f).Within(.0001f));
            Assert.That(response.audiences[0].profile.has_laptop, Is.True);
        }
        [TestCase(0f, "during_speech")]
        [TestCase(.3f, "utterance_boundary")]
        [TestCase(.8f, "silence_or_pause")]
        public void PeriodicAudio_UsesMeasuredPauseInsteadOfAlwaysBoundary(float trailingSilence, string expected)
        {
            var samples = new float[16000];
            for (int i = 0; i < (int)(16000 * (1 - trailingSilence)); i++) samples[i] = .05f;
            Assert.That(AudioSegmentCapture.ClassifyUtterancePosition(samples, 1, 16000, .002f), Is.EqualTo(expected));
        }

        [TestCase(.60f, .42f, true)]
        [TestCase(.70f, .32f, false)]
        [TestCase(1.02f, 0f, false)]
        [TestCase(.02f, .42f, false)]
        [TestCase(0f, .42f, false)]
        public void SpeechPause_RequiresBothRecentSpeechAndTrailingSilence(float speech, float silence, bool expected)
        {
            const int rate = 16000;
            var samples = new float[(int)(rate * 1.04f)];
            int speechEnd = samples.Length - Mathf.RoundToInt(rate * silence);
            int speechStart = speechEnd - Mathf.RoundToInt(rate * speech);
            for (int i = speechStart; i < speechEnd; i++) samples[i] = .05f;
            Assert.That(AudioSegmentCapture.EndsAtSpeechPause(samples, 1, rate, .002f), Is.EqualTo(expected));
        }
        private PresentationSessionContext context;

        [SetUp]
        public void SetUp()
        {
            context = PresentationSessionContext.Current;
            context.ClearAll();
            var validation = context.BeginPresentation(CreatePresentation());
            Assert.That(validation.IsValid, Is.True);
        }

        [TearDown]
        public void TearDown()
        {
            context.ClearAll();
        }

        [Test]
        public void PresentationValidation_AllowsPdfOnly()
        {
            var data = CreatePresentation();
            data.page_2.presentation_script_content = "";
            Assert.That(PresentationDataValidator.Validate(data).IsValid, Is.True);
        }

        [TestCase("ko", "ko-KR")]
        [TestCase("en", "en-US")]
        [TestCase("한국어", "ko-KR")]
        [TestCase("영어", "en-US")]
        public void PresentationLanguage_ResolvesLocale(string raw, string expected)
        {
            var data = CreatePresentation();
            data.page_1.used_language = raw;
            Assert.That(PresentationLanguage.Resolve(raw), Is.EqualTo(expected));
            Assert.That(PresentationDataValidator.Validate(data).IsValid, Is.True);
        }

        [Test]
        public void PresentationValidation_RequiresExplicitTitleAndPages()
        {
            var data = CreatePresentation();
            data.presentation_title = string.Empty;
            Assert.That(PresentationDataValidator.Validate(data).IsValid, Is.False);
        }

        [TestCase(0.5, 30)]
        [TestCase(1.5, 90)]
        [TestCase(2.5, 150)]
        [TestCase(5, 300)]
        public void PresentationTiming_PreservesExactSeconds(double minutes, int expected)
        {
            Assert.That(PresentationTiming.ResolveSeconds(minutes, 0), Is.EqualTo(expected));
            Assert.That(PresentationTiming.ResolveSeconds(minutes, expected), Is.EqualTo(expected));
            var data = CreatePresentation();
            data.page_1.duration_minutes = minutes;
            data.page_1.duration_seconds = expected;
            data.page_1.qa_count = 5;
            Assert.That(PresentationDataValidator.Validate(data).IsValid, Is.True);
        }

        [TestCase("12A4")]
        [TestCase("１２３４")]
        [TestCase("123")]
        [TestCase("12345")]
        public void PresentationValidation_RequiresFourAsciiDigits(string pin)
        {
            var data = CreatePresentation();
            data.pin = pin;
            Assert.That(PresentationDataValidator.Validate(data).IsValid, Is.False);
        }

        [Test]
        public void FirebaseValueMapper_MapsCompleteInputAndDefaultsQuestionCount()
        {
            var input = CreateFirebaseValue();
            var page1 = (Dictionary<string, object>)input["page_1"];
            page1.Remove("qa_count");

            var data = FirebasePresentationValueMapper.Map(input, "1234", out var errors);

            Assert.That(errors, Is.Empty);
            Assert.That(PresentationDataValidator.Validate(data).IsValid, Is.True);
            Assert.That(data.page_1.qa_count, Is.EqualTo(3));
            Assert.That(data.page_2.slide_image.image_urls, Is.EqualTo(new[]
            {
                "https://example.test/slide-1.png",
                "https://example.test/slide-2.png"
            }));
        }

        [Test]
        public void FirebaseValueMapper_ReportsMissingPageAndWrongTypes()
        {
            var input = CreateFirebaseValue();
            input.Remove("page_3");
            input["presentation_title"] = 123L;
            ((Dictionary<string, object>)input["page_1"])["duration_minutes"] = "5";

            var data = FirebasePresentationValueMapper.Map(input, "1234", out var errors);
            var validation = PresentationDataValidator.Validate(data);

            Assert.That(errors, Has.Some.Contains("page_3"));
            Assert.That(errors, Has.Some.Contains("presentation_title"));
            Assert.That(errors, Has.Some.Contains("duration_minutes"));
            Assert.That(validation.IsValid, Is.False);
        }

        [Test]
        public void PresentationLoadResult_RepresentsMissingPinWithoutData()
        {
            var result = PresentationLoadResult.Error(
                PresentationLoadStatus.NotFound,
                "존재하지 않는 PIN 번호입니다.");
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Status, Is.EqualTo(PresentationLoadStatus.NotFound));
            Assert.That(result.Data, Is.Null);
        }

        [TestCase(401, EvcErrorKind.Unauthorized)]
        [TestCase(404, EvcErrorKind.NotFound)]
        [TestCase(409, EvcErrorKind.Conflict)]
        [TestCase(413, EvcErrorKind.PayloadTooLarge)]
        [TestCase(415, EvcErrorKind.UnsupportedMediaType)]
        [TestCase(422, EvcErrorKind.Validation)]
        [TestCase(429, EvcErrorKind.RateLimited)]
        [TestCase(502, EvcErrorKind.ProviderUnavailable)]
        [TestCase(500, EvcErrorKind.ServerError)]
        [TestCase(503, EvcErrorKind.ServerError)]
        public void HttpStatus_MapsToDomainError(long status, EvcErrorKind expected)
        {
            Assert.That(EvcErrorMapper.Map(status, false, false), Is.EqualTo(expected));
        }

        [Test]
        public void Timeout_IsDistinctFromOtherConnectionErrors()
        {
            Assert.That(EvcErrorMapper.Map(0, true, true), Is.EqualTo(EvcErrorKind.Timeout));
            Assert.That(EvcErrorMapper.Map(0, true, false), Is.EqualTo(EvcErrorKind.Network));
        }

        [Test]
        public void ServerErrors_AreTransient()
        {
            var exception = new EvcApiException(EvcErrorKind.ServerError, "server_error", 503, "safe");
            Assert.That(exception.IsTransient, Is.True);
        }

        [Test]
        public void EnvironmentConfig_RejectsNonHttpUrl()
        {
            var config = ScriptableObject.CreateInstance<EvcEnvironmentConfig>();
            var previousLocalRecording = EvcEnvironmentConfig.UseLocalRecordingServer;
            try
            {
                EvcEnvironmentConfig.UseLocalRecordingServer = false;
                var serialized = new SerializedObject(config);
                serialized.FindProperty("serverBaseUrl").stringValue = "file:///tmp/evc";
                serialized.ApplyModifiedPropertiesWithoutUndo();

                Assert.That(config.TryValidate(out var error), Is.False);
                Assert.That(error, Does.Contain("HTTP"));
            }
            finally
            {
                EvcEnvironmentConfig.UseLocalRecordingServer = previousLocalRecording;
                UnityEngine.Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void PresentationClock_ExcludesPausedTimeAndIsMonotonic()
        {
            var now = 10d;
            var clock = new PresentationClock(() => now);
            clock.Start();
            now = 12d;
            Assert.That(clock.ElapsedSeconds, Is.EqualTo(2d));
            clock.Pause();
            now = 20d;
            Assert.That(clock.ElapsedSeconds, Is.EqualTo(2d));
            clock.Resume();
            now = 21.5d;
            Assert.That(clock.ElapsedSeconds, Is.EqualTo(3.5d));
        }

        [Test]
        public void WavEncoder_WritesPcm16RiffHeader()
        {
            var bytes = WavEncoder.EncodePcm16(new[] { -1f, 0f, 1f }, 1, 16000);
            Assert.That(bytes.Length, Is.EqualTo(50));
            Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 0, 4), Is.EqualTo("RIFF"));
            Assert.That(System.Text.Encoding.ASCII.GetString(bytes, 8, 4), Is.EqualTo("WAVE"));
        }

        [Test]
        public void CommandFixture_DeserializesAllRoutingFields()
        {
            const string json = "{\"session_id\":\"s\",\"request_id\":\"r\",\"step\":1,\"commands\":[{\"agent_id\":\"audience_01\",\"start_time\":2.5,\"layer\":\"Face\",\"action_id\":\"face.smile\",\"duration\":1.5,\"sync_group\":\"g\",\"selected_behavior_id\":\"b\",\"selected_variation_id\":\"v\",\"priority\":100,\"blend_mode\":\"additive\",\"intensity\":0.8}]}";
            var response = JsonUtility.FromJson<EvcUpdateResponse>(json);
            Assert.That(response.commands, Has.Length.EqualTo(1));
            Assert.That(response.commands[0].agent_id, Is.EqualTo("audience_01"));
            Assert.That(response.commands[0].priority, Is.EqualTo(100));
            Assert.That(response.commands[0].blend_mode, Is.EqualTo("additive"));
            Assert.That(response.commands[0].intensity, Is.EqualTo(0.8f).Within(0.001f));
        }

        [Test]
        public void SanitizedFixtures_DeserializeRequiredContracts()
        {
            var startJson = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Tests/Fixtures/smart-start-response.json");
            var updateJson = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Tests/Fixtures/update-response.json");
            var questionsJson = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Tests/Fixtures/questions-response.json");
            var reportJson = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Tests/Fixtures/report-finish-response.json");
            Assert.That(startJson, Is.Not.Null);
            Assert.That(updateJson, Is.Not.Null);
            Assert.That(questionsJson, Is.Not.Null);
            Assert.That(reportJson, Is.Not.Null);

            var start = JsonUtility.FromJson<SmartStartResponse>(startJson.text);
            var update = JsonUtility.FromJson<EvcUpdateResponse>(updateJson.text);
            var questions = JsonUtility.FromJson<QuestionListResponse>(questionsJson.text);
            var report = JsonUtility.FromJson<ReportFinishResponse>(reportJson.text);
            Assert.That(EvcContractRules.ValidateAudienceSet(start.audiences), Is.Empty);
            Assert.That(update.commands, Has.Length.EqualTo(1));
            Assert.That(questions.questions, Has.Length.EqualTo(1));
            Assert.That(report.status, Is.EqualTo("ready"));
            Assert.That(report.report.score.overall_score, Is.EqualTo(82));
            Assert.That(report.report.audience_analysis.graph, Has.Length.EqualTo(1));
            Assert.That(ClipPoolActionIdExtractor.Extract(updateJson.text), Is.EquivalentTo(new[] { "face.fixture_smile" }));
        }

        [Test]
        public void ReportOpenApiSnapshot_ContainsRequiredContractFields()
        {
            var snapshot = AssetDatabase.LoadAssetAtPath<TextAsset>(
                "Assets/Tests/Fixtures/evc-report-openapi-contract.json");
            Assert.That(snapshot, Is.Not.Null);
            Assert.That(snapshot.text, Does.Contain("/odi/xreal_rehear/evc/sessions/{session_id}/finish"));
            Assert.That(snapshot.text, Does.Contain("\"ReportFinishRequest\""));
            Assert.That(snapshot.text, Does.Contain("\"request_id\""));
            Assert.That(snapshot.text, Does.Contain("\"ReportStatusResponse\""));
            Assert.That(snapshot.text, Does.Contain("\"ReportFeedback\""));
            Assert.That(snapshot.text, Does.Not.Contain("session_token"));
        }

        [Test]
        public void Diagnostics_DoNotLogUntrustedErrorDetails()
        {
            string captured = null;
            Application.LogCallback callback = (condition, trace, type) =>
            {
                if (condition.StartsWith("EVC request failed", StringComparison.Ordinal))
                    captured = condition;
            };
            Application.logMessageReceived += callback;
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex("^EVC request failed.*code=unrecognized$"));
                EvcSafeDiagnostics.RequestFailed(
                    "update",
                    "00000000-0000-0000-0000-000000000001",
                    2,
                    new EvcApiException(
                        EvcErrorKind.Validation,
                        "secret-token transcript contents",
                        422,
                        "safe"));
            }
            finally
            {
                Application.logMessageReceived -= callback;
            }

            Assert.That(captured, Is.Not.Null);
            Assert.That(captured, Does.Not.Contain("secret-token"));
            Assert.That(captured, Does.Not.Contain("transcript contents"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task SessionStart_StoresSixAgentsAndOnlyLinksPinWhenRequested(bool linkPin)
        {
            var fake = new FakeEvcApiClient { StartResponse = CreateStartResponse() };
            var service = new EvcSessionService(fake, context);
            var previousLocalRecording = EvcEnvironmentConfig.UseLocalRecordingServer;
            try
            {
                EvcEnvironmentConfig.UseLocalRecordingServer = false;
                await service.StartAsync(null, 42, CancellationToken.None, linkPresentationPin: linkPin);
            }
            finally
            {
                EvcEnvironmentConfig.UseLocalRecordingServer = previousLocalRecording;
            }
            Assert.That(context.HasEvcSession, Is.True);
            Assert.That(context.Step, Is.Zero);
            Assert.That(context.Seed, Is.EqualTo(7));
            Assert.That(fake.LastStartRequest.presentation_title, Is.EqualTo("Test Presentation"));
            Assert.That(fake.LastStartRequest.pre_session_pin, Is.EqualTo(linkPin ? context.Presentation.pin : null));
            Assert.That(fake.LastStartRequest.seed, Is.EqualTo(42));
        }

        [Test]
        public void AudienceExperiment_BothOrdersKeepOneSeedAndShowOnlyTheBackchannelReport()
        {
            const string backchannelScene = "Scene_02_Presentation";
            const string randomScene = "Scene_02_Presentation_Random";
            var originalRandomState = UnityEngine.Random.state;
            var testedFirstScenes = new HashSet<string>();
            try
            {
                UnityEngine.Random.InitState(42);
                for (int i = 0; i < 16 && testedFirstScenes.Count < 2; i++)
                {
                    string first = AudienceExperiment.Begin(backchannelScene);
                    if (!testedFirstScenes.Add(first)) continue;

                    bool backchannelFirst = first == backchannelScene;
                    string expectedSecond = backchannelFirst ? randomScene : backchannelScene;
                    var backchannelReport = new ReportFeedback();
                    var randomReport = new ReportFeedback();
                    var seed = AudienceExperiment.SeedFor(first);
                    Assert.That(seed, Is.Not.Null);
                    Assert.That(AudienceExperiment.RoundFor(first), Is.EqualTo(1));
                    Assert.That(AudienceExperiment.RoundFor(expectedSecond), Is.Zero);
                    context.ApplySmartStart(CreateStartResponse());

                    Assert.That(AudienceExperiment.TryCompleteRound(first,
                        backchannelFirst ? backchannelReport : randomReport, out var second), Is.True);
                    Assert.That(second, Is.EqualTo(expectedSecond));
                    Assert.That(context.HasPresentation, Is.True);
                    Assert.That(context.HasEvcSession, Is.False);
                    Assert.That(RuntimeReportData.IsLoaded, Is.False);
                    Assert.That(AudienceExperiment.RoundFor(second), Is.EqualTo(2));
                    Assert.That(AudienceExperiment.SeedFor(second), Is.EqualTo(seed));
                    Assert.That(AudienceExperiment.TryCompleteRound(first, backchannelReport, out _), Is.False);

                    Assert.That(AudienceExperiment.TryCompleteRound(second,
                        backchannelFirst ? randomReport : backchannelReport, out var next), Is.True);
                    Assert.That(next, Is.Null);
                    Assert.That(AudienceExperiment.IsComplete, Is.True);
                    Assert.That(RuntimeReportData.Report, Is.SameAs(backchannelReport));
                }
                Assert.That(testedFirstScenes, Is.EquivalentTo(new[] { backchannelScene, randomScene }));
            }
            finally
            {
                AudienceExperiment.Clear();
                RuntimeReportData.Clear();
                UnityEngine.Random.state = originalRandomState;
            }
        }

        [TestCase("P_TEST", false, false)]
        [TestCase(StudyRecorder.TestParticipantId, true, false)]
        [TestCase(StudyRecorder.TestParticipantId, true, true)]
        public void LocalStudy_RecordsAssignmentBothRoundsAndSurveyHandoffsWithoutPin(string participantId, bool isTest, bool skipTutorial)
        {
            var slide = new Texture2D(2, 2) { name = "Test slide" };
            string logRoot = isTest ? Path.Combine(StudyRecorder.Root, "_test") : StudyRecorder.Root;
            string logFolder = null;
            try
            {
                var settings = new StudyEvent { task_duration_sec = 60, recording_consent = true,
                    framework_version = "framework-test", mapping_rule_version = "rules-test",
                    animation_set_version = "assets-test" };
                string entryScene = AudienceExperiment.BeginStudy(participantId, settings, null,
                    new[] { slide }, new[] { slide }, "topic1", "topic2", skipTutorial: skipTutorial);
                var recorder = AudienceExperiment.Study;
                logFolder = recorder.Folder;
                Assert.That(recorder.IsTest, Is.EqualTo(isTest));
                Assert.That(Path.GetDirectoryName(logFolder), Is.EqualTo(logRoot));
                string first = entryScene;
                if (!skipTutorial)
                {
                    Assert.That(entryScene, Is.EqualTo(AudienceExperiment.TutorialScene));
                    Assert.That(AudienceExperiment.AwaitingTutorial, Is.True);
                    Assert.That(AudienceExperiment.IsStudyRound(entryScene), Is.False);
                    Assert.That(recorder.Round, Is.Zero);
                    Assert.Throws<InvalidOperationException>(() => AudienceExperiment.EnterStudyRound());
                    first = AudienceExperiment.CompleteStudyTutorial();
                }
                if (isTest)
                {
                    Assert.That(first, Is.EqualTo(AudienceExperiment.BackchannelScene));
                    Assert.That(recorder.Condition, Is.EqualTo("A"));
                    Assert.That(recorder.Round, Is.EqualTo(1));
                }
                Assert.That(AudienceExperiment.AwaitingTutorial, Is.False);
                Assert.That(context.Presentation.pin, Is.Null);
                Assert.That(AudienceExperiment.IsStudyRound(first), Is.True);
                Assert.That(AudienceExperiment.StudySlides[0], Is.SameAs(slide));
                Assert.Throws<InvalidOperationException>(() => AudienceExperiment.EnterStudyRound());
                Assert.Throws<InvalidOperationException>(() => AudienceExperiment.CompleteStudyTutorial());
                RecordPilotReactions(recorder);
                AudienceExperiment.CompleteStudyRound(60, "time_limit");
                Assert.That(AudienceExperiment.AwaitingSurvey, Is.True);

                string second = AudienceExperiment.EnterStudyRound();
                Assert.That(second, Is.Not.EqualTo(first));
                Assert.That(context.Presentation.pin, Is.Null);
                Assert.That(recorder.Round, Is.EqualTo(2));
                RecordPilotReactions(recorder);
                AudienceExperiment.CompleteStudyRound(60, "time_limit");
                AudienceExperiment.FinishStudy();

                var entries = File.ReadAllLines(Path.Combine(logFolder, "events.jsonl"))
                    .Select(JsonUtility.FromJson<StudyEvent>).ToArray();
                Assert.That(entries.All(e => e.participant_id == participantId && e.session_id == recorder.SessionId), Is.True);
                Assert.That(entries[0].condition_order, Is.EqualTo("AB").Or.EqualTo("BA"));
                if (isTest) Assert.That(entries[0].condition_order, Is.EqualTo("AB"));
                var expectedStart = skipTutorial ? new[] { "study_started", "round_assigned" }
                    : new[] { "study_started", "tutorial_completed", "round_assigned" };
                Assert.That(entries.Take(expectedStart.Length).Select(e => e.event_type), Is.EqualTo(expectedStart));
                Assert.That(entries[expectedStart.Length - 1].condition_type,
                    Is.EqualTo(entries[0].condition_order.Substring(0, 1)));
                Assert.That(entries.Where(e => e.event_type == "round_assigned").Select(e => e.condition_seq),
                    Is.EqualTo(new[] { 1, 2 }));
                Assert.That(entries.Where(e => e.event_type == "survey_handoff_confirmed").Count(), Is.EqualTo(2));
                Assert.That(entries.Last().status, Is.EqualTo("completed"));
                var trace = JsonUtility.FromJson<StudyTrace>(File.ReadAllText(Path.Combine(logFolder, "control-trace.json")));
                Assert.That(trace.opportunities.Select(item => item.commands.Length), Is.EqualTo(new[] { 0, 1 }));
                Assert.That(trace.opportunities[1].commands[0].start_time, Is.EqualTo(12.75f));
            }
            finally
            {
                AudienceExperiment.Clear();
                UnityEngine.Object.DestroyImmediate(slide);
                if (logFolder != null && Path.GetDirectoryName(logFolder) == logRoot)
                    Directory.Delete(logFolder, recursive: true);
            }
        }

        [Test]
        public void StudyAssignment_AlternatesDistinctParticipantsAndIgnoresTestSessions()
        {
            string root = Path.Combine(Path.GetTempPath(), "rehear-assignment-" + Guid.NewGuid().ToString("N"));
            var folders = new List<string>();
            void Save(string parent, string id, string order, string time)
            {
                string folder = Path.Combine(parent, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                folders.Add(folder);
                File.WriteAllText(Path.Combine(folder, "events.jsonl"), JsonUtility.ToJson(new StudyEvent
                {
                    event_type = "study_started", participant_id = id, condition_order = order,
                    timestamp_utc = time, session_id = Path.GetFileName(folder)
                }));
            }

            try
            {
                Assert.That(StudyRecorder.AssignBackchannelFirst(root, null), Is.True);
                Save(root, "P001", "AB", "2026-11-11T01:00:00Z");
                Save(Path.Combine(root, "_test"), "000", "BA", "2026-11-11T01:01:00Z");
                Assert.That(StudyRecorder.AssignBackchannelFirst(root, null), Is.False);
                Save(root, "P002", "BA", "2026-11-11T01:02:00Z");
                Save(root, "P001", "AB", "2026-11-11T01:03:00Z");
                Assert.That(StudyRecorder.AssignBackchannelFirst(root, null), Is.True);
                Assert.That(StudyRecorder.AssignBackchannelFirst(root, "p002"), Is.False);
            }
            finally
            {
                foreach (string folder in folders)
                {
                    File.Delete(Path.Combine(folder, "events.jsonl"));
                    Directory.Delete(folder);
                }
                if (Directory.Exists(Path.Combine(root, "_test"))) Directory.Delete(Path.Combine(root, "_test"));
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        [Test]
        public void StudyControlTrace_BalancesRecordingsAcrossOrdersAndNeverReplaysTheParticipantsOwn()
        {
            string root = Path.Combine(Path.GetTempPath(), "rehear-control-" + Guid.NewGuid().ToString("N"));
            var folders = new List<string>();
            string Save(string id, string order, string source, string time)
            {
                string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                folders.Add(folder);
                File.WriteAllText(Path.Combine(folder, "events.jsonl"), JsonUtility.ToJson(new StudyEvent
                {
                    event_type = "study_started", participant_id = id, condition_order = order, source = source,
                    response_schedule_version = source == null ? "fixed_listening_replay_v4" : StudyRecorder.PooledReplayVersion,
                    timestamp_utc = time, session_id = Path.GetFileName(folder)
                }));
                return Path.GetFileName(folder);
            }
            string Pick(string id, bool linkedFirst, params string[] sources) => StudyRecorder.AssignControlTrace(root, id,
                linkedFirst, sources.Select(source => new StudyTrace { source_session_id = source }).ToArray())?.source_session_id;

            try
            {
                Assert.That(Pick(null, true, "pilot-a", "pilot-b"), Is.EqualTo("pilot-a"));
                Save("P001", "AB", "pilot-a", "2026-11-17T01:00:00Z");
                // A participant who starts with the comparison round gets a recording too,
                // and the one used less so far.
                Assert.That(Pick(null, false, "pilot-a", "pilot-b"), Is.EqualTo("pilot-b"));
                Save("P002", "BA", "pilot-b", "2026-11-17T01:10:00Z");
                // Each recording then fills the order it has not been used in.
                Assert.That(Pick(null, true, "pilot-a", "pilot-b"), Is.EqualTo("pilot-b"));
                Assert.That(Pick(null, false, "pilot-a", "pilot-b"), Is.EqualTo("pilot-a"));
                // Starting again keeps the recording already assigned.
                Assert.That(Pick("p001", false, "pilot-a", "pilot-b"), Is.EqualTo("pilot-a"));
                // A session from before the pool does not count as a use.
                Save("P003", "AB", null, "2026-11-17T01:20:00Z");
                Assert.That(Pick(null, true, "pilot-a", "pilot-b"), Is.EqualTo("pilot-b"));
                // A participant's own linked round is never their comparison round.
                string own = Save("P004", "AB", null, "2026-11-17T01:30:00Z");
                Assert.That(Pick("P005", true, own), Is.EqualTo(own));
                Assert.That(Pick("P004", true, own), Is.Null);
                Assert.That(Pick("P004", true, own, "pilot-a"), Is.EqualTo("pilot-a"));
            }
            finally
            {
                foreach (string folder in folders)
                {
                    File.Delete(Path.Combine(folder, "events.jsonl"));
                    Directory.Delete(folder);
                }
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }

        [Test]
        public void StudySpeechPoint_LinksEvaluationSelectionMotionAndAudio()
        {
            using var recorder = new StudyRecorder("000", new StudyEvent { task_duration_sec = 60 }, null);
            try
            {
                recorder.StartRound(1, "A", "test topic");
                var command = new UnityCommandDto { agent_id = "audience_01", layer = "Face",
                    selected_variation_id = "EM_01.approving_smile" };
                recorder.RecordOpportunity(new AudienceReactionResponse
                {
                    request_id = "blocked", study_decision = new ReactionStudyDecision
                        { input_feature_code = "speech_point", evidence_steps = new[] { 4 } }
                }, 10, replay: false);
                recorder.RecordOpportunity(new AudienceReactionResponse
                {
                    request_id = "selected", commands = new[] { command }, study_decision = new ReactionStudyDecision
                        { input_feature_code = "speech_point", evidence_steps = new[] { 3, 4 } }
                }, 10, replay: false);
                recorder.RecordCommand("selected", command, 10.1, null);
                recorder.Record(new StudyEvent { event_type = "motion_onset", request_id = "selected",
                    agent_id = command.agent_id, action_code = command.selected_variation_id, time_sec = 10.1 });
                recorder.Record(new StudyEvent { event_type = "audio_evaluation", request_id = "speech-upload", step = 4,
                    evaluation = new StudyEvaluation { short_reason = "speech_point:approval" } });
                recorder.Dispose();
                var events = File.ReadAllLines(Path.Combine(recorder.Folder, "events.jsonl"))
                    .Select(JsonUtility.FromJson<StudyEvent>).ToArray();
                Assert.That(events.Select(e => e.event_type), Is.EqualTo(new[] { "reaction_opportunity",
                    "reaction_opportunity", "command_dispatch", "motion_onset", "audio_suppressed", "audio_evaluation" }));
                Assert.That(events.Select(e => e.speech_point_id).Distinct(), Is.EqualTo(new[] { $"{recorder.SessionId}:1:4" }));
                Assert.That(events[0].status, Is.EqualTo("speech_point_blocked"));
                Assert.That(events[4].reason, Is.EqualTo("visual_only"));
            }
            finally
            {
                recorder.Dispose();
                File.Delete(Path.Combine(recorder.Folder, "events.jsonl"));
                Directory.Delete(recorder.Folder);
            }
        }

        [Test]
        public void ComprehensionVocal_UsesAFreshPauseWithinTheOriginalClauseDeadline()
        {
            using var recorder = new StudyRecorder(StudyRecorder.TestParticipantId,
                new StudyEvent { task_duration_sec = 60 }, null);
            try
            {
                recorder.StartRound(1, "A", "test topic");
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                bool presenterResumed = false;
                bool livePause = false;
                typeof(StudyRecorder).GetField("HasPresenterResumed", flags)
                    .SetValue(recorder, (Func<int, bool>)(_ => presenterResumed));
                typeof(StudyRecorder).GetField("HasLiveComprehensionPause", flags)
                    .SetValue(recorder, (Func<bool>)(() => livePause));

                void Recognize(int step, double end, string position, int capture) => recorder.Record(new StudyEvent
                {
                    event_type = "audio_evaluation", step = step, request_id = $"speech-{step}",
                    speech_end_sec = end, segment_end_sec = end + .05, capture_end_position = capture,
                    utterance_position = position, speech_metrics = new StudySpeechMetrics { word_count = 3 }
                });

                Recognize(53, 78.85, "during_speech", 8000);
                Assert.That(recorder.ComprehensionVocalBlock("speech-53", 79.4), Is.EqualTo("speech_boundary_unconfirmed"));
                livePause = true;
                Assert.That(recorder.ComprehensionVocalBlock("speech-53", 79.99), Is.Null);
                Assert.That(recorder.ComprehensionVocalBlock("speech-53", 81.10), Is.EqualTo("speech_backchannel_expired"));
                presenterResumed = true;
                livePause = false;
                Assert.That(recorder.ComprehensionVocalBlock("speech-53", 80.03), Is.EqualTo("presenter_resumed_or_mic_unavailable"));
                livePause = true;
                Assert.That(recorder.ComprehensionVocalBlock("speech-53", 80.75), Is.Null);
                presenterResumed = false;

                Recognize(70, 102.05, "during_speech", 16000);
                Assert.That(recorder.ComprehensionVocalBlock("speech-70", 104.65), Is.EqualTo("speech_backchannel_expired"));
                Recognize(71, 103.26, "utterance_boundary", 24000);
                Assert.That(recorder.ComprehensionVocalBlock("speech-70", 103.4), Is.EqualTo("appraisal_context_changed"));
                Assert.That(recorder.ComprehensionVocalBlock("speech-70", 103.4, allowContinuingPhrase: true), Is.Null);
                livePause = false;
                Assert.That(recorder.ComprehensionVocalBlock("speech-70", 103.4, allowContinuingPhrase: true),
                    Is.EqualTo("speech_boundary_unconfirmed"));
                var recording = typeof(StudyRecorder).GetField("HasLiveBackchannelAudio", flags);
                Assert.That(recorder.TimelyBackchannelBlock("speech-70", 103.4, true, out _),
                    Is.EqualTo("speech_boundary_unconfirmed"));
                recording.SetValue(recorder, (Func<bool>)(() => true));
                Assert.That(recorder.TimelyBackchannelBlock("speech-70", 103.4, true, out bool soft), Is.Null);
                Assert.That(soft, Is.True);
                Assert.That(recorder.TimelyBackchannelBlock("speech-70", 103.4, false, out _),
                    Is.EqualTo("appraisal_context_changed"));
                Assert.That(recorder.ComprehensionVocalBlock("speech-71", 103.7), Is.Null);
                Assert.That(recorder.ContentVocalBlock("speech-71", 103.7, 4, true, true), Is.Null);
                var verdictPlaybackBlock = typeof(StudyRecorder).GetMethod("VerdictPlaybackBlock", flags);
                var secondaryDelay = (double)typeof(StudyRecorder)
                    .GetField("SecondaryAppraisalMaxDelaySeconds", BindingFlags.Static | BindingFlags.NonPublic)
                    .GetRawConstantValue();
                string VerdictBlock(string requestId, double time) =>
                    (string)verdictPlaybackBlock.Invoke(recorder, new object[] { requestId, time, secondaryDelay });
                Assert.That(VerdictBlock("speech-71", 104.7), Is.Null);
                Assert.That(VerdictBlock("speech-71", 105.2), Is.EqualTo("speech_backchannel_expired"));
                Assert.That(VerdictBlock("speech-70", 103.7), Is.EqualTo("appraisal_context_changed"));
                Assert.That(recorder.ContentVocalBlock("speech-70", 103.7, 4, true, true), Is.EqualTo("appraisal_context_changed"));
                Assert.That(recorder.ContentVocalBlock("speech-71", 106, 4, true, true), Is.EqualTo("speech_backchannel_expired"));
                presenterResumed = true;
                Assert.That(recorder.ContentVocalBlock("speech-71", 103.7, 4, true, true), Is.EqualTo("presenter_resumed_or_mic_unavailable"));
                recorder.StartRound(2, "B", "test topic");
                Assert.That(recorder.ComprehensionVocalBlock("speech-70", 104.65), Is.Null);
                Assert.That(recorder.ContentVocalBlock("speech-70", 104.65, 4, true, true), Is.Null);
            }
            finally
            {
                recorder.Dispose();
                File.Delete(Path.Combine(recorder.Folder, "events.jsonl"));
                Directory.Delete(recorder.Folder);
            }
        }

        [Test]
        public void SpeechBackchannelDeadline_UsesSpeechEndAndClearsBetweenRounds()
        {
            using var recorder = new StudyRecorder(StudyRecorder.TestParticipantId,
                new StudyEvent { task_duration_sec = 60 }, null);
            try
            {
                recorder.StartRound(1, "A", "test topic");
                recorder.RecordOpportunity(new AudienceReactionResponse
                {
                    request_id = "reaction",
                    commands = new[] { new UnityCommandDto { selected_variation_id = "CT_04.clarity_recovery_01" } },
                    study_decision = new ReactionStudyDecision { evidence_steps = new[] { 3, 4 } }
                }, 10.7, replay: false);
                Assert.That(recorder.IsSpeechBackchannelExpired("reaction", 12.0, 1.8), Is.False);
                recorder.Record(new StudyEvent
                {
                    event_type = "audio_evaluation", step = 4, request_id = "speech-upload",
                    speech_end_sec = 10.0, segment_end_sec = 10.7,
                    speech_metrics = new StudySpeechMetrics { word_count = 3 }
                });
                Assert.That(recorder.IsSpeechBackchannelExpired("reaction", 11.7, 1.8), Is.False);
                Assert.That(recorder.IsSpeechBackchannelExpired("reaction", 11.8, 1.8), Is.False);
                Assert.That(recorder.IsSpeechBackchannelExpired("reaction", 11.9, 1.8), Is.True);
                Assert.That(recorder.IsSpeechBackchannelExpired("speech-upload", 11.9, 1.8), Is.True);
                Assert.That(recorder.IsSpeechBackchannelExpired("scheduled", 11.9, 1.8), Is.False);

                recorder.StartRound(2, "B", "test topic");
                Assert.That(recorder.IsSpeechBackchannelExpired("reaction", 60, 1.8), Is.False);
                recorder.StartRound(3, "A", "test topic");
                Assert.That(recorder.IsSpeechBackchannelExpired("reaction", 60, 1.8), Is.False);
            }
            finally
            {
                recorder.Dispose();
                File.Delete(Path.Combine(recorder.Folder, "events.jsonl"));
                Directory.Delete(recorder.Folder);
            }
        }

        private static void RecordPilotReactions(StudyRecorder recorder)
        {
            if (recorder.Condition != "A") return;
            recorder.RecordOpportunity(new AudienceReactionResponse { request_id = "noop" }, 7, replay: false);
            var accepted = new UnityCommandDto { agent_id = "audience_01", layer = "Body", selected_variation_id = "AL_01.active_following" };
            var rejected = new UnityCommandDto { agent_id = "audience_02", selected_variation_id = "unknown" };
            var neverStarted = new UnityCommandDto { agent_id = "audience_03", layer = "Body", selected_variation_id = "BL_03.quiet_stable_posture" };
            recorder.RecordOpportunity(new AudienceReactionResponse
            {
                request_id = "reactions", commands = new[] { accepted, rejected, neverStarted }
            }, 12, replay: false);
            recorder.RecordCommand("reactions", rejected, 12, "unknown_variation");
            recorder.RecordCommand("reactions", accepted, 12.5, null);
            recorder.RecordCommand("reactions", neverStarted, 12.6, null);
            recorder.Record(new StudyEvent { event_type = "motion_onset", request_id = "reactions",
                agent_id = accepted.agent_id, action_code = accepted.selected_variation_id, time_sec = 12.75 });
        }

        [Test]
        public void SessionStart_RejectsDuplicateAgent()
        {
            var fake = new FakeEvcApiClient { StartResponse = CreateStartResponse() };
            fake.StartResponse.audiences[5].agent_id = "audience_01";
            var service = new EvcSessionService(fake, context);
            Assert.ThrowsAsync<EvcApiException>(() => service.StartAsync(null, null, CancellationToken.None));
            Assert.That(context.HasEvcSession, Is.False);
        }

        [Test]
        public void SessionStart_FailureDoesNotMutateContext()
        {
            var fake = new FakeEvcApiClient
            {
                StartException = new EvcApiException(EvcErrorKind.Unauthorized, "invalid_session_token", 401, "safe")
            };
            var service = new EvcSessionService(fake, context);
            Assert.ThrowsAsync<EvcApiException>(() => service.StartAsync(null, null, CancellationToken.None));
            Assert.That(context.HasEvcSession, Is.False);
            Assert.That(context.Step, Is.Zero);
        }

        [Test]
        public void BeginningNewPresentation_ClearsPreviousEvcSession()
        {
            context.ApplySmartStart(CreateStartResponse());
            var replacement = CreatePresentation();
            replacement.pin = "5678";

            Assert.That(context.BeginPresentation(replacement).IsValid, Is.True);
            Assert.That(context.HasEvcSession, Is.False);
            Assert.That(context.Presentation.pin, Is.EqualTo("5678"));
        }

        [Test]
        public async Task UpdateQueue_IsSerialAndAdvancesStepAfterSuccess()
        {
            context.ApplySmartStart(CreateStartResponse());
            var releaseFirst = new TaskCompletionSource<bool>();
            var fake = new FakeEvcApiClient();
            fake.SegmentHandler = async request =>
            {
                if (request.expected_step == 0) await releaseFirst.Task;
                return new EvcUpdateResponse
                {
                    session_id = request.session_id,
                    request_id = request.request_id,
                    step = request.expected_step + 1,
                    commands = Array.Empty<UnityCommandDto>()
                };
            };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var first = updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
                var second = updates.EnqueueAsync(CreateSegment(2d), CancellationToken.None);
                await Task.Yield();
                Assert.That(fake.MaxConcurrentSegments, Is.EqualTo(1));
                releaseFirst.SetResult(true);
                await Task.WhenAll(first, second);
                Assert.That(fake.SegmentRequests[0].expected_step, Is.Zero);
                Assert.That(fake.SegmentRequests[1].expected_step, Is.EqualTo(1));
                Assert.That(context.Step, Is.EqualTo(2));
                Assert.That(fake.MaxConcurrentSegments, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task UpdateRetry_PreservesRequestIdAndExpectedStep()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient();
            var calls = 0;
            fake.SegmentHandler = request =>
            {
                calls++;
                if (calls == 1)
                    throw new EvcApiException(EvcErrorKind.Timeout, "timeout", 0, "timeout");
                return Task.FromResult(new EvcUpdateResponse
                {
                    session_id = request.session_id,
                    request_id = request.request_id,
                    step = 1,
                    commands = Array.Empty<UnityCommandDto>()
                });
            };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(
                       fake,
                       context,
                       session,
                       null,
                       1,
                       (attempt, token) => Task.CompletedTask))
            {
                await updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
                Assert.That(fake.SegmentRequests, Has.Count.EqualTo(2));
                Assert.That(fake.SegmentRequests[1].request_id, Is.EqualTo(fake.SegmentRequests[0].request_id));
                Assert.That(fake.SegmentRequests[1].expected_step, Is.EqualTo(fake.SegmentRequests[0].expected_step));
                Assert.That(context.Step, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task UpdateQueue_RetainsFailedSegmentAndRecoversInOrderBeforeCompletion()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fail = true;
            var fake = new FakeEvcApiClient
            {
                SegmentHandler = request =>
                {
                    if (fail) throw new EvcApiException(EvcErrorKind.ServerError,
                        "stt_unverified_empty_transcript", 502, "Retry audio");
                    return Task.FromResult(SuccessfulUpdate(request));
                }
            };
            using var updates = new EvcUpdateService(fake, context, new EvcSessionService(fake, context), null, 0);
            Assert.ThrowsAsync<EvcApiException>(() => updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None));
            Assert.ThrowsAsync<InvalidOperationException>(() => updates.EnqueueAsync(CreateSegment(2d), CancellationToken.None));
            Assert.That(updates.PendingRecoveryCount, Is.EqualTo(2));
            Assert.That(fake.SegmentRequests, Has.Count.EqualTo(1));
            var original = fake.SegmentRequests[0].request_id;
            updates.StopAccepting();
            Assert.ThrowsAsync<EvcApiException>(() => updates.WhenIdleAsync(CancellationToken.None));
            Assert.That(updates.PendingRecoveryCount, Is.EqualTo(2));
            Assert.That(context.Step, Is.Zero);

            fail = false;
            await updates.WhenIdleAsync(CancellationToken.None);
            Assert.That(updates.PendingRecoveryCount, Is.Zero);
            Assert.That(fake.SegmentRequests, Has.Count.EqualTo(4));
            Assert.That(fake.SegmentRequests[1].request_id, Is.EqualTo(original));
            Assert.That(fake.SegmentRequests[2].request_id, Is.EqualTo(original));
            Assert.That(fake.SegmentRequests[2].expected_step, Is.Zero);
            Assert.That(fake.SegmentRequests[3].expected_step, Is.EqualTo(1));
            Assert.That(context.Step, Is.EqualTo(2));
            await updates.WhenIdleAsync(CancellationToken.None);
            Assert.That(fake.SegmentRequests, Has.Count.EqualTo(4));
        }

        [Test]
        public async Task UpdateQueue_TwentyConcurrentEnqueuesRemainSerialAndObservable()
        {
            context.ApplySmartStart(CreateStartResponse());
            var releaseFirst = new TaskCompletionSource<bool>();
            var fake = new FakeEvcApiClient();
            fake.SegmentHandler = async request =>
            {
                if (request.expected_step == 0)
                    await releaseFirst.Task;
                return SuccessfulUpdate(request);
            };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var tasks = new List<Task<EvcUpdateResponse>>();
                for (var index = 0; index < 20; index++)
                    tasks.Add(updates.EnqueueAsync(CreateSegment(index + 1d), CancellationToken.None));

                await Task.Yield();
                Assert.That(updates.PendingCount, Is.EqualTo(20));
                Assert.That(fake.MaxConcurrentSegments, Is.EqualTo(1));

                var captureOwner = new GameObject("Capture during a delayed evaluation");
                try
                {
                    var flow = captureOwner.AddComponent<PresentationFlowController>();
                    SetPrivateField(flow, "updateService", updates);
                    SetPrivateField(flow, "<LocalMaxSegmentSeconds>k__BackingField", 1.5f);
                    Assert.That(flow.CanFlushPeriodicSegment, Is.True,
                        "An in-flight evaluation must not combine the next question with later speech");
                    SetPrivateField(flow, "updateService", null);
                }
                finally { UnityEngine.Object.DestroyImmediate(captureOwner); }

                releaseFirst.SetResult(true);
                await Task.WhenAll(tasks);
                await updates.WhenIdleAsync(CancellationToken.None);

                Assert.That(fake.MaxConcurrentSegments, Is.EqualTo(1));
                Assert.That(fake.SegmentRequests, Has.Count.EqualTo(20));
                Assert.That(updates.PendingCount, Is.Zero);
                Assert.That(updates.SucceededCount, Is.EqualTo(20));
                Assert.That(updates.FailedCount, Is.Zero);
                Assert.That(updates.LastProcessingMilliseconds, Is.GreaterThanOrEqualTo(0d));
                Assert.That(context.Step, Is.EqualTo(20));
            }
        }

        [Test]
        public async Task StudyFinish_LeavesAStalledQueueAndIgnoresItsLateResponse()
        {
            context.ApplySmartStart(CreateStartResponse());
            var release = new TaskCompletionSource<bool>();
            var fake = new FakeEvcApiClient
            {
                SegmentHandler = async request =>
                {
                    await release.Task;
                    return SuccessfulUpdate(request);
                }
            };
            using var updates = new EvcUpdateService(fake, context, new EvcSessionService(fake, context), null, 0);
            var owner = new GameObject("Stalled study finish");
            try
            {
                var flow = owner.AddComponent<PresentationFlowController>();
                SetPrivateField(flow, "updateService", updates);
                var inFlight = updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
                var queued = updates.EnqueueAsync(CreateSegment(2d), CancellationToken.None);
                var finish = flow.FinishStudyRoundAsync(0, CancellationToken.None);
                Assert.That(await Task.WhenAny(finish, Task.Delay(TimeSpan.FromSeconds(8))), Is.SameAs(finish));
                await finish;
                Assert.That(updates.IsAccepting, Is.False);
                Assert.That(inFlight.IsCompleted, Is.False);

                release.TrySetResult(true);
                try { await Task.WhenAll(inFlight, queued); }
                catch (OperationCanceledException) { }
                Assert.That(inFlight.IsCanceled && queued.IsCanceled, Is.True);
                Assert.That(fake.SegmentRequests, Has.Count.EqualTo(1));
                Assert.That(context.Step, Is.Zero);
            }
            finally
            {
                release.TrySetResult(true);
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public async Task UpdateQueue_PreparesNextAudioWhilePreviousUpdateIsInFlight()
        {
            context.ApplySmartStart(CreateStartResponse());
            var releaseFirstUpdate = new TaskCompletionSource<bool>();
            var preparationStarted = new TaskCompletionSource<string>();
            var fake = new FakeEvcApiClient
            {
                SegmentHandler = async request =>
                {
                    if (request.expected_step == 0)
                        await releaseFirstUpdate.Task;
                    return SuccessfulUpdate(request);
                },
                PrepareHandler = requestId => preparationStarted.TrySetResult(requestId)
            };

            using (var updates = new EvcUpdateService(fake, context, new EvcSessionService(fake, context), null, 0))
            {
                var first = updates.EnqueueAsync(CreateSegment(8d), CancellationToken.None);
                var second = updates.EnqueueAsync(CreateSegment(16d), CancellationToken.None);
                try
                {
                    Assert.That(preparationStarted.Task.IsCompletedSuccessfully, Is.True);
                    Assert.That(fake.SegmentRequests, Has.Count.EqualTo(1));
                }
                finally
                {
                    releaseFirstUpdate.SetResult(true);
                    await Task.WhenAll(first, second);
                }
                Assert.That(fake.SegmentRequests[1].request_id, Is.EqualTo(await preparationStarted.Task));
                Assert.That(context.Step, Is.EqualTo(2));
            }
        }

        [Test]
        public void Update_InvalidResponseDoesNotAdvanceStep()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient
            {
                SegmentHandler = request => Task.FromResult(new EvcUpdateResponse
                {
                    session_id = request.session_id,
                    request_id = "different-request",
                    step = request.expected_step + 1,
                    commands = Array.Empty<UnityCommandDto>()
                })
            };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                Assert.ThrowsAsync<EvcApiException>(() =>
                    updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None));
                Assert.That(context.Step, Is.Zero);
                Assert.That(updates.FailedCount, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Update_ClampsSlideIndexAndRejectsDecreasingClientTime()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient();
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var first = CreateSegment(2d);
                first.SlideIndex = 999;
                await updates.EnqueueAsync(first, CancellationToken.None);
                Assert.That(fake.SegmentRequests[0].current_slide_index, Is.EqualTo(2));

                Assert.ThrowsAsync<InvalidOperationException>(() =>
                    updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None));
                Assert.That(context.Step, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Update_EmptyCommandsIsSuccessfulNoOp()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient();
            var sink = new RecordingCommandSink();
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, sink, 0))
            {
                await updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
                Assert.That(sink.CallCount, Is.EqualTo(1));
                Assert.That(sink.LastCommandCount, Is.Zero);
                Assert.That(context.Step, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task IndependentAnalysis_DoesNotOverwriteListenersBetweenTheirEvaluations()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient { SegmentHandler = request => {
                var response = SuccessfulUpdate(request);
                response.independent_reactions = true;
                return Task.FromResult(response);
            }};
            var sink = new RecordingCommandSink();
            using (var updates = new EvcUpdateService(fake, context, new EvcSessionService(fake, context), sink, 0))
                await updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
            Assert.That(context.Step, Is.EqualTo(1));
            Assert.That(sink.CallCount, Is.Zero);
        }

        [Test]
        public async Task EmptyTranscript_DoesNotBreakFollowingAudioStep()
        {
            context.ApplySmartStart(CreateStartResponse());
            int count = 0;
            var fake = new FakeEvcApiClient { SegmentHandler = request => {
                var response = SuccessfulUpdate(request);
                if (count++ == 0) { response.step = request.expected_step; response.no_op_reason = "empty_transcript"; }
                return Task.FromResult(response);
            }};
            using (var updates = new EvcUpdateService(fake, context, new EvcSessionService(fake, context), null, 0))
            {
                await updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
                Assert.That(context.Step, Is.Zero);
                await updates.EnqueueAsync(CreateSegment(2d), CancellationToken.None);
                Assert.That(context.Step, Is.EqualTo(1));
            }
        }

        [Test]
        public void Update_StepConflictRestoresServerStateWithoutAutomaticReplay()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient
            {
                SessionResponse = new SessionResponse
                {
                    session_id = "session",
                    seed = 7,
                    step = 5,
                    slide_count = 3,
                    status = "active",
                    audiences = CreateStartResponse().audiences
                },
                SegmentHandler = request => Task.FromException<EvcUpdateResponse>(
                    new EvcApiException(EvcErrorKind.Conflict, "step_conflict", 409, "safe"))
            };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 2,
                       (attempt, token) => Task.CompletedTask))
            {
                Assert.ThrowsAsync<EvcApiException>(() =>
                    updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None));
                Assert.That(fake.SegmentRequests, Has.Count.EqualTo(1));
                Assert.That(fake.GetSessionCalls, Is.EqualTo(1));
                Assert.That(context.Step, Is.EqualTo(5));
            }
        }

        [Test]
        public async Task Questions_WaitForLastUpdateAndSortByOrder()
        {
            context.ApplySmartStart(CreateStartResponse());
            var pending = new TaskCompletionSource<bool>();
            var fake = new FakeEvcApiClient
            {
                QuestionsResponse = new QuestionListResponse
                {
                    session_id = "session",
                    status = "ready",
                    questions = new[]
                    {
                        new GeneratedQuestion { id = "q2", order = 2, question = "Second", source_steps = new[] { 1 } },
                        new GeneratedQuestion { id = "q1", order = 1, question = "First", source_steps = new[] { 1 } }
                    }
                }
            };
            fake.SegmentHandler = async request =>
            {
                await pending.Task;
                return new EvcUpdateResponse
                {
                    session_id = request.session_id,
                    request_id = request.request_id,
                    step = 1,
                    commands = Array.Empty<UnityCommandDto>()
                };
            };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var update = updates.EnqueueAsync(CreateSegment(1d), CancellationToken.None);
                var questions = new PresentationQuestionService(fake, context, updates, 0);
                var generate = questions.GenerateAfterLastSegmentAsync(2, CancellationToken.None);
                await Task.Yield();
                Assert.That(fake.GenerateQuestionCalls, Is.Zero);
                pending.SetResult(true);
                await update;
                var result = await generate;
                Assert.That(fake.GenerateQuestionCalls, Is.EqualTo(1));
                Assert.That(result[0].id, Is.EqualTo("q1"));
                Assert.That(result[1].id, Is.EqualTo("q2"));
            }
        }

        [Test]
        public async Task Questions_RestoreReadyResultDoesNotGenerateAgain()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient { QuestionsResponse = CreateQuestionResponse(2) };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationQuestionService(fake, context, updates, 1,
                    (attempt, token) => Task.CompletedTask);
                var restored = await service.RestoreOrGenerateAfterLastSegmentAsync(
                    2, true, CancellationToken.None);

                Assert.That(restored, Has.Count.EqualTo(2));
                Assert.That(fake.GetQuestionCalls, Is.EqualTo(1));
                Assert.That(fake.GenerateQuestionCalls, Is.Zero);
            }
        }

        [Test]
        public async Task Questions_NotGeneratedAfterConfirmedEndGeneratesOnce()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient { QuestionsResponse = CreateQuestionResponse(2) };
            fake.GetQuestionFailures.Enqueue(new EvcApiException(
                EvcErrorKind.NotFound, "questions_not_generated", 404, "safe"));
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationQuestionService(fake, context, updates, 1,
                    (attempt, token) => Task.CompletedTask);
                var generated = await service.RestoreOrGenerateAfterLastSegmentAsync(
                    2, true, CancellationToken.None);
                var cached = await service.GenerateAfterLastSegmentAsync(2, CancellationToken.None);

                Assert.That(generated, Is.SameAs(cached));
                Assert.That(fake.GenerateQuestionCalls, Is.EqualTo(1));
            }
        }

        [Test]
        public void Questions_NotGeneratedWithoutEndIntentDoesNotGenerate()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient { QuestionsResponse = CreateQuestionResponse(2) };
            fake.GetQuestionFailures.Enqueue(new EvcApiException(
                EvcErrorKind.NotFound, "questions_not_generated", 404, "safe"));
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationQuestionService(fake, context, updates, 0);
                Assert.ThrowsAsync<EvcApiException>(() => service.RestoreOrGenerateAfterLastSegmentAsync(
                    2, false, CancellationToken.None));
                Assert.That(fake.GenerateQuestionCalls, Is.Zero);
            }
        }

        [Test]
        public async Task Questions_UserRetryReusesGenerationRequestId()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient { QuestionsResponse = CreateQuestionResponse(1) };
            fake.GenerateQuestionFailures.Enqueue(new EvcApiException(
                EvcErrorKind.ProviderUnavailable,
                "question_generation_provider_error",
                502,
                "safe"));
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationQuestionService(fake, context, updates, 0);
                Assert.ThrowsAsync<EvcApiException>(() =>
                    service.GenerateAfterLastSegmentAsync(1, CancellationToken.None));
                var result = await service.GenerateAfterLastSegmentAsync(1, CancellationToken.None);

                Assert.That(result, Has.Count.EqualTo(1));
                Assert.That(fake.QuestionRequestIds, Has.Count.EqualTo(2));
                Assert.That(fake.QuestionRequestIds[1], Is.EqualTo(fake.QuestionRequestIds[0]));
            }
        }

        [Test]
        public async Task Questions_PartialResponseUsesActualCount()
        {
            context.ApplySmartStart(CreateStartResponse());
            var response = CreateQuestionResponse(1);
            response.status = "partial";
            response.requested_count = 2;
            response.reason = "question_validation_failed";
            var fake = new FakeEvcApiClient { QuestionsResponse = response };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationQuestionService(fake, context, updates, 0);
                var result = await service.GenerateAfterLastSegmentAsync(2, CancellationToken.None);
                Assert.That(result, Has.Count.EqualTo(1));
                Assert.That(service.LastOutcome.status, Is.EqualTo("partial"));
                Assert.That(fake.GenerateQuestionCalls, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Questions_TerminalUnavailableRequiresExplicitRetry()
        {
            context.ApplySmartStart(CreateStartResponse());
            var response = CreateQuestionResponse(0);
            response.status = "unavailable";
            response.requested_count = 2;
            response.reason = "provider_timeout";
            response.retryable = true;
            var fake = new FakeEvcApiClient { QuestionsResponse = response };
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationQuestionService(fake, context, updates, 0);
                Assert.That(await service.GenerateAfterLastSegmentAsync(2, CancellationToken.None), Is.Empty);
                Assert.That(fake.GenerateQuestionCalls, Is.EqualTo(1));
                Assert.That(await service.RetryUnavailableAsync(2, CancellationToken.None), Is.Empty);
                Assert.That(fake.GenerateQuestionCalls, Is.EqualTo(2));
                Assert.That(fake.QuestionRequestIds[0], Is.Not.EqualTo(fake.QuestionRequestIds[1]));
            }
        }

        [Test]
        public async Task Report_TransientFailureRetriesWithSameRequestId()
        {
            context.ApplySmartStart(CreateStartResponse());
            var fake = new FakeEvcApiClient
            {
                FinishResponse = CreateFinishResponse(),
                ReportStatusResponse = new ReportStatusResponse
                {
                    session_id = "session",
                    status = "generating"
                }
            };
            fake.FinishFailures.Enqueue(new EvcApiException(
                EvcErrorKind.Timeout, "timeout", 0, "safe"));
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationReportService(fake, context, updates, 1,
                    (attempt, token) => Task.CompletedTask);
                var report = await service.FinishAfterLastSegmentAsync(300, 60, CancellationToken.None);

                Assert.That(report.score.overall_score, Is.EqualTo(82));
                Assert.That(fake.FinishRequestIds, Has.Count.EqualTo(2));
                Assert.That(fake.FinishRequestIds[1], Is.EqualTo(fake.FinishRequestIds[0]));
                Assert.That(Guid.TryParseExact(fake.FinishRequestIds[0], "D", out _), Is.True);
                Assert.That(fake.GetReportCalls, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Report_TimeoutRecoversReadyReportWithoutSecondFinish()
        {
            context.ApplySmartStart(CreateStartResponse());
            var ready = CreateFinishResponse();
            var fake = new FakeEvcApiClient
            {
                FinishResponse = ready,
                ReportStatusResponse = new ReportStatusResponse
                {
                    session_id = "session",
                    status = "ready",
                    report = ready.report
                }
            };
            fake.FinishFailures.Enqueue(new EvcApiException(
                EvcErrorKind.Network, "network", 0, "safe"));
            var session = new EvcSessionService(fake, context);
            using (var updates = new EvcUpdateService(fake, context, session, null, 0))
            {
                var service = new PresentationReportService(fake, context, updates, 2,
                    (attempt, token) => Task.CompletedTask);
                var report = await service.FinishAfterLastSegmentAsync(300, 60, CancellationToken.None);

                Assert.That(report, Is.SameAs(ready.report));
                Assert.That(fake.FinishCalls, Is.EqualTo(1));
                Assert.That(fake.GetReportCalls, Is.EqualTo(1));
            }
        }

        [Test]
        public void AudienceAgent_RoutesKnownActionAndRejectsUnknownAction()
        {
            var registry = ScriptableObject.CreateInstance<AudienceActionRegistry>();
            SetPrivateField(registry, "actions", new[]
            {
                new AudienceActionDefinition
                {
                    actionId = "body.test",
                    layer = "Body",
                    animatorStateName = "TestState"
                }
            });
            var gameObject = new GameObject("Agent");
            var player = gameObject.AddComponent<FakeActionPlayer>();
            var agent = gameObject.AddComponent<AudienceAgent>();
            agent.Configure("audience_01", registry);

            var command = new UnityCommandDto
            {
                agent_id = "audience_01",
                layer = "Body",
                action_id = "body.test",
                blend_mode = "override",
                duration = 1f,
                intensity = 1f
            };
            Assert.That(agent.TryExecute(command, out var reason), Is.True, reason);
            Assert.That(player.PlayCount, Is.EqualTo(1));

            command.action_id = "body.unknown";
            Assert.That(agent.TryExecute(command, out reason), Is.False);
            Assert.That(reason, Is.EqualTo("unknown_action"));
            Assert.That(player.PlayCount, Is.EqualTo(1));

            UnityEngine.Object.DestroyImmediate(gameObject);
            UnityEngine.Object.DestroyImmediate(registry);
        }

        [Test]
        public void QuestionPresenter_StopsAtLastQuestion()
        {
            var gameObject = new GameObject("QuestionPresenter");
            var presenter = gameObject.AddComponent<Rehear.Evc.UI.QuestionPresenter>();
            presenter.ShowReady(CreateQuestionResponse(2).questions);

            Assert.That(presenter.CurrentIndex, Is.Zero);
            Assert.That(presenter.MoveNext(), Is.True);
            Assert.That(presenter.CurrentIndex, Is.EqualTo(1));
            Assert.That(presenter.MoveNext(), Is.False);
            Assert.That(presenter.CurrentIndex, Is.EqualTo(1));

            UnityEngine.Object.DestroyImmediate(gameObject);
        }

        private static PresentationDataDto CreatePresentation()
        {
            return new PresentationDataDto
            {
                pin = "1234",
                presentation_title = "Test Presentation",
                page_1 = new PresentationPage1Dto { duration_minutes = 5, environment_type = "office", qa_count = 3 },
                page_2 = new PresentationPage2Dto
                {
                    presentation_script_content = "script",
                    slide_image = new SlideImageDto { image_urls = Array.Empty<string>() }
                },
                page_3 = new PresentationPage3Dto
                {
                    audience_expertise = "middle",
                    audience_interest = "high",
                    audience_scale = 6
                }
            };
        }

        private static Dictionary<string, object> CreateFirebaseValue()
        {
            return new Dictionary<string, object>
            {
                { "presentation_title", "Test Presentation" },
                { "page_1", new Dictionary<string, object>
                    {
                        { "duration_minutes", 5L },
                        { "environment_type", "office" },
                        { "qa_count", 3L }
                    }
                },
                { "page_2", new Dictionary<string, object>
                    {
                        { "presentation_script_content", "script" },
                        { "slide_image", new Dictionary<string, object>
                            {
                                { "image_urls", new Dictionary<string, object>
                                    {
                                        { "1", "https://example.test/slide-2.png" },
                                        { "0", "https://example.test/slide-1.png" }
                                    }
                                }
                            }
                        }
                    }
                },
                { "page_3", new Dictionary<string, object>
                    {
                        { "audience_expertise", "middle" },
                        { "audience_interest", "high" },
                        { "audience_scale", 6L }
                    }
                }
            };
        }

        private static SmartStartResponse CreateStartResponse()
        {
            var audiences = new AudienceDto[6];
            for (var index = 0; index < audiences.Length; index++)
                audiences[index] = new AudienceDto { agent_id = "audience_0" + (index + 1) };
            return new SmartStartResponse
            {
                session_id = "session",
                session_token = "secret-token",
                seed = 7,
                step = 0,
                slide_count = 3,
                status = "active",
                audiences = audiences
            };
        }

        private static AudioSegmentPayload CreateSegment(double clientTime)
        {
            return new AudioSegmentPayload
            {
                Audio = new BinaryFileDto { bytes = new byte[] { 1, 2 }, file_name = "audio.wav", mime_type = "audio/wav" },
                ClientTimeSeconds = clientTime,
                SlideIndex = 0,
                UtterancePosition = "during_speech"
            };
        }

        private static EvcUpdateResponse SuccessfulUpdate(EvcSegmentRequest request)
        {
            return new EvcUpdateResponse
            {
                session_id = request.session_id,
                request_id = request.request_id,
                step = request.expected_step + 1,
                commands = Array.Empty<UnityCommandDto>()
            };
        }

        private static QuestionListResponse CreateQuestionResponse(int count)
        {
            var questions = new GeneratedQuestion[count];
            for (var index = 0; index < count; index++)
            {
                questions[index] = new GeneratedQuestion
                {
                    id = "q" + (index + 1),
                    order = index + 1,
                    question = "Question " + (index + 1),
                    intent = "intent",
                    source_steps = new[] { 1 }
                };
            }

            return new QuestionListResponse
            {
                session_id = "session",
                status = "ready",
                questions = questions
            };
        }

        private static ReportFinishResponse CreateFinishResponse()
        {
            return new ReportFinishResponse
            {
                session_id = "session",
                status = "ready",
                generated_at = "2026-08-25T12:00:00Z",
                report = new ReportFeedback
                {
                    version = "presentation-report-v1",
                    generation = new ReportGenerationMetadata
                    {
                        generated_at = "2026-08-25T12:00:00Z",
                        generator = "test",
                        source_segment_count = 1,
                        transcript_word_count = 10
                    },
                    score = new ReportScore { overall_score = 82, grade = "B" },
                    duration = new ReportDuration { planned_seconds = 300, actual_seconds = 280, qa_seconds = 60 },
                    score_card = new ReportScoreCard
                    {
                        scores = new ReportScoreCardValues { engagement = 80, clarity = 82, credibility = 84 },
                        descriptions = new ReportScoreCardDescriptions
                        {
                            engagement = "good",
                            clarity = "good",
                            credibility = "good"
                        }
                    },
                    detail_analysis = new DetailAnalysis
                    {
                        content_analysis = new ReportIntegerMap(),
                        delivery_analysis = new ReportIntegerMap()
                    },
                    audience_analysis = new AudienceAnalysis(),
                    ai_insight = new AIInsight { title = "Insight", description = "Description" }
                }
            };
        }

        private static void SetPrivateField(object target, string name, object value)
        {
            var field = target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Missing field " + name);
            field.SetValue(target, value);
        }

        private sealed class FakeActionPlayer : MonoBehaviour, IActionPlayer
        {
            public string Layer => "Body";
            public int PlayCount { get; private set; }

            public bool CanPlay(AudienceActionDefinition action, string blendMode)
            {
                return action != null && action.layer == Layer && blendMode == "override";
            }

            public void Play(AudienceActionDefinition action, UnityCommandDto command)
            {
                PlayCount++;
            }

            public void StopAndRestoreBaseline()
            {
            }
        }

        private sealed class RecordingCommandSink : IAudienceCommandSink
        {
            public int CallCount;
            public int LastCommandCount;

            public void HandleCommands(string requestId, IReadOnlyList<UnityCommandDto> commands)
            {
                CallCount++;
                LastCommandCount = commands?.Count ?? 0;
            }
        }

        private sealed class FakeEvcApiClient : IEvcApiClient, IEvcTranscriptionPreparer
        {
            private int concurrentSegments;
            public SmartStartResponse StartResponse;
            public QuestionListResponse QuestionsResponse;
            public StartSessionRequest LastStartRequest;
            public readonly List<EvcSegmentRequest> SegmentRequests = new List<EvcSegmentRequest>();
            public Func<EvcSegmentRequest, Task<EvcUpdateResponse>> SegmentHandler;
            public Action<string> PrepareHandler;
            public bool CanPrepareTranscription => PrepareHandler != null;
            public int MaxConcurrentSegments;
            public int GenerateQuestionCalls;
            public int GetQuestionCalls;
            public int GetSessionCalls;
            public Exception StartException;
            public SessionResponse SessionResponse;
            public readonly Queue<Exception> GenerateQuestionFailures = new Queue<Exception>();
            public readonly Queue<Exception> GetQuestionFailures = new Queue<Exception>();
            public readonly List<string> QuestionRequestIds = new List<string>();
            public ReportFinishResponse FinishResponse;
            public ReportStatusResponse ReportStatusResponse;
            public int FinishCalls;
            public int GetReportCalls;
            public readonly Queue<Exception> FinishFailures = new Queue<Exception>();
            public readonly List<string> FinishRequestIds = new List<string>();

            public Task<SmartStartResponse> StartSessionAsync(StartSessionRequest request, CancellationToken cancellationToken)
            {
                LastStartRequest = request;
                if (StartException != null)
                    return Task.FromException<SmartStartResponse>(StartException);
                return Task.FromResult(StartResponse);
            }

            public async Task<EvcUpdateResponse> SendSegmentAsync(EvcSegmentRequest request, CancellationToken cancellationToken)
            {
                SegmentRequests.Add(request);
                concurrentSegments++;
                MaxConcurrentSegments = Math.Max(MaxConcurrentSegments, concurrentSegments);
                try
                {
                    return SegmentHandler != null
                        ? await SegmentHandler(request)
                        : SuccessfulUpdate(request);
                }
                finally
                {
                    concurrentSegments--;
                }
            }

            public Task PrepareTranscriptionAsync(string sessionId, string sessionToken, string requestId,
                BinaryFileDto audio, string language, CancellationToken cancellationToken)
            {
                PrepareHandler?.Invoke(requestId);
                return Task.CompletedTask;
            }

            public Task<SessionResponse> GetSessionAsync(string sessionId, string token, CancellationToken cancellationToken)
            {
                GetSessionCalls++;
                return Task.FromResult(SessionResponse ?? new SessionResponse
                {
                    session_id = sessionId,
                    step = 0,
                    slide_count = 3,
                    status = "active",
                    audiences = CreateStartResponse().audiences
                });
            }

            public Task<QuestionListResponse> GenerateQuestionsAsync(
                string sessionId,
                string token,
                string requestId,
                int count,
                CancellationToken cancellationToken)
            {
                GenerateQuestionCalls++;
                QuestionRequestIds.Add(requestId);
                if (GenerateQuestionFailures.Count > 0)
                    return Task.FromException<QuestionListResponse>(GenerateQuestionFailures.Dequeue());
                return Task.FromResult(QuestionsResponse);
            }

            public Task<QuestionListResponse> GetQuestionsAsync(string sessionId, string token, CancellationToken cancellationToken)
            {
                GetQuestionCalls++;
                if (GetQuestionFailures.Count > 0)
                    return Task.FromException<QuestionListResponse>(GetQuestionFailures.Dequeue());
                return Task.FromResult(QuestionsResponse);
            }

            public Task<ReportFinishResponse> FinishSessionAsync(
                string sessionId,
                string token,
                string requestId,
                int plannedSeconds,
                int qaSeconds,
                CancellationToken cancellationToken, string qaEndReason = null, int qaRequestedCount = 0)
            {
                FinishCalls++;
                FinishRequestIds.Add(requestId);
                if (FinishFailures.Count > 0)
                    return Task.FromException<ReportFinishResponse>(FinishFailures.Dequeue());
                return Task.FromResult(FinishResponse);
            }

            public Task<ReportStatusResponse> GetReportAsync(
                string sessionId,
                string token,
                CancellationToken cancellationToken)
            {
                GetReportCalls++;
                return Task.FromResult(ReportStatusResponse);
            }
        }
    }


}
