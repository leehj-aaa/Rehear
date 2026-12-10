using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Rehear.Evc.Contracts;
using Unity.Profiling;
using UnityEngine;
using Unity.Profiling;

namespace Rehear.Evc.Presentation
{
    [Serializable]
    public sealed class StudyTrace
    {
        public string source_session_id;
        public string framework_version;
        public string mapping_rule_version;
        public string animation_set_version;
        public string reaction_policy_version;
        public int audience_seed;
        public int task_duration_sec;
        public StudyTraceOpportunity[] opportunities;
    }

    [Serializable]
    public sealed class StudyTraceOpportunity
    {
        public float time_sec;
        public AudienceUpdateDto[] audiences;
        public UnityCommandDto[] commands;
    }

    [Serializable]
    public sealed class StudyFrameTiming
    {
        public int frames, frames_over_33ms;
        public float mean_ms, max_ms, xr_refresh_hz, xr_app_gpu_last_frame_ms;
    }

    [Serializable]
    public sealed class StudyEvent
    {
        public string event_type, timestamp_utc, participant_id, session_id, condition_type, subtopic_id;
        public string request_id, agent_id, action_code, technical_error_code, status, source, reason;
        public string speech_point_id, audio_cue_version;
        public BackchannelVocalCue backchannel_vocal;
        public string backchannel_plan_version;
        public string audience_pacing_version;
        public string framework_version, mapping_rule_version, animation_set_version, system_build_version;
        public string device_model, location, visit_date, condition_order, evc_session_id, deck_name;
        public string subtopic_A, subtopic_B;
        public string response_schedule_version, seat_id, actor_name;
        public string evc_server_base_url;
        public string slide_context_status, startup_phase;
        public string speech_language, utterance_position;
        [NonSerialized] public int capture_end_position = -1;
        public StudyServerSettings server_settings;
        public string[] slide_names;
        public int condition_seq, opportunity_index, slide_index, step, task_duration_sec, audience_seed;
        public int log_schema_version, event_sequence, slide_count, server_slide_count, server_text_slide_count;
        public int server_slide_index, start_attempt;
        public long http_status;
        public double time_sec, segment_start_sec, segment_end_sec, speech_end_sec, received_sec;
        public double startup_elapsed_sec;
        public float head_yaw_deg, head_pitch_deg, intensity, requested_duration_sec;
        public float backchannel_vocal_probability;
        public float gaze_delivery_score;
        public bool has_gaze_delivery_score;
        public bool recording_consent, presentation_success, has_laptop, has_head_sample;
        public bool has_notebook;
        public bool takes_notes;
        public string writing_instrument;
        public AudienceDto[] audience_profiles;
        public AudienceUpdateDto[] audiences;
        public UnityCommandDto[] commands;
        public StudySpeechMetrics speech_metrics;
        public StudyEvaluation evaluation;
        public StudyFrameTiming frame_timing;
        public string transcript_excerpt, transcript;
        public ReactionStudyDecision study_decision;

        internal StudyEvent SnapshotIfScalar() =>
            server_settings == null && slide_names == null && audience_profiles == null && audiences == null &&
            commands == null && speech_metrics == null && evaluation == null && frame_timing == null &&
            study_decision == null ? (StudyEvent)MemberwiseClone() : null;
    }

    public sealed class StudyRecorder : IDisposable
    {
        private static readonly ProfilerMarker WriteMarker = new("Rehear.StudyWrite");
        private static readonly float[] VocalProbabilityDeciles =
            { .071f, .119f, .163f, .206f, .249f, .293f, .340f, .390f, .447f, .520f };
        public const string TestParticipantId = "000";

        public static string Root
        {
            get
            {
#if UNITY_EDITOR_WIN
                return Path.Combine(Path.GetDirectoryName(Application.dataPath), "사용자 로그");
#else
#if UNITY_STANDALONE_WIN
                const string project = @"D:\Github\ReHear";
                if (Directory.Exists(project)) return Path.Combine(project, "사용자 로그");
#endif
                return Path.Combine(Application.persistentDataPath, "StudyLogs");
#endif
            }
        }
        public string SessionId { get; }
        public string ParticipantId { get; }
        public bool IsTest => ParticipantId == TestParticipantId;
        public string Folder { get; }
        private volatile string writeError;
        public string WriteError => writeError;
        public StudyTrace ControlTrace { get; }
        public int DurationSeconds { get; }
        internal double LastVisibleMotionSeconds { get; private set; } = double.NegativeInfinity;
        internal bool HasRecordingConsent => settings.recording_consent;
        public int Round { get; set; }
        public string Condition { get; set; }
        public string Subtopic { get; set; }
        public string SpeechLanguage { get; private set; }
        private float evaluatedSpeechSeconds;
        private string linkedReactionPolicyVersion;
        public bool HasOpeningSpeechEvidence => evaluatedSpeechSeconds >= 8f;

        [Serializable]
        private sealed class RoundEvaluationEvidence
        {
            public int round;
            public string condition, subtopic;
            public ReportGenerationMetadata generation;
            public ReportScore score;
            public ReportScoreCard score_card;
            public TimelineItem[] timeline;
            public AIInsight ai_insight;
        }

        public void SaveRoundEvaluationEvidence(ReportFeedback report)
        {
            var evidence = new RoundEvaluationEvidence
            {
                round = Round, condition = Condition, subtopic = Subtopic, generation = report.generation,
                score = report.score, score_card = report.score_card, timeline = report.timeline, ai_insight = report.ai_insight
            };
            string path = Path.Combine(Folder, $"round-{Round}-evaluation.json");
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonUtility.ToJson(evidence, prettyPrint: true));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        private readonly StreamWriter writer;
        private readonly BlockingCollection<(StudyEvent Snapshot, string Json, TaskCompletionSource<bool> Checkpoint)> writeQueue =
            new(1024);
        private readonly Task writeTask;
        private readonly StudyEvent settings;
        private readonly List<StudyTraceOpportunity> trace = new();
        private readonly Dictionary<string, StudyTraceOpportunity> traceByRequest = new();
        private readonly Dictionary<string, string> speechPointsByRequest = new();
        private readonly Dictionary<int, double> speechEndByStep = new();
        private readonly Dictionary<int, int> speechCaptureByStep = new();
        private readonly Dictionary<int, int> boundaryCaptureByStep = new();
        internal Func<int, bool> HasPresenterResumed;
        internal Func<bool> HasLiveSpeechPause;
        internal Func<bool> HasLiveComprehensionPause;
        internal Func<bool> HasLiveBackchannelAudio;
        public bool IsPresenterInLiveSpeechPause => HasLiveSpeechPause?.Invoke() == true;
        private int latestRecognizedSpeechStep;
        private readonly Dictionary<string, int> speechStepByRequest = new();
        private readonly Dictionary<string, int> appraisalStepByRequest = new();
        private readonly Dictionary<int, string> appraisingListenerByStep = new();
        private readonly HashSet<string> speechPointAudio = new();
        private readonly Dictionary<(string request, string agent, string variation), double> motionOnsets = new();
        private readonly HashSet<(string request, string agent, string variation)> vocalOutputs = new();
        private readonly HashSet<(string request, string agent)> consideredVocalOpportunities = new();
        private readonly float[] vocalProbabilities;
        private readonly System.Random vocalSelection;
        private int opportunity;
        private int unrecognisedCaptures, lateEvaluations;
        private int eventSequence;
        private StudyEvent latestHeadSample;
        private bool disposed;

        public static string NextParticipantId() => NextParticipantId(reserve: false);

        private static string NextParticipantId(bool reserve)
        {
            string root = Root;
            string reservations = Path.Combine(root, "_participant_ids");
            if (reserve) Directory.CreateDirectory(reservations);

            var used = new HashSet<string>(ReadStudyStarts(root).Select(entry => entry.participant_id),
                StringComparer.OrdinalIgnoreCase);

            for (int number = 1; ; number++)
            {
                string id = "P" + number.ToString("D3", CultureInfo.InvariantCulture);
                if (used.Contains(id)) continue;
                string reservation = Path.Combine(reservations, id);
                if (reserve ? TryReserve(reservation) : !File.Exists(reservation)) return id;
            }
        }

        internal static FileStream LockAssignment()
        {
            Directory.CreateDirectory(Root);
            string path = Path.Combine(Root, "_assignment.lock");
            for (int attempt = 0; ; attempt++)
            {
                try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) when (attempt < 100 && File.Exists(path)) { Thread.Sleep(20); }
            }
        }

        public static bool AssignBackchannelFirst(string root, string participantId)
        {
            var assignments = ReadStudyStarts(root)
                .Where(entry => entry.condition_order == "AB" || entry.condition_order == "BA")
                .OrderBy(entry => entry.timestamp_utc, StringComparer.Ordinal)
                .ThenBy(entry => entry.session_id, StringComparer.Ordinal)
                .GroupBy(entry => entry.participant_id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
            var previous = assignments.FirstOrDefault(entry =>
                string.Equals(entry.participant_id, participantId, StringComparison.OrdinalIgnoreCase));
            return previous != null ? previous.condition_order == "AB" :
                assignments.LastOrDefault()?.condition_order != "AB";
        }

        public const string ControlTraceFolder = "_control-traces";
        public const string PooledReplayVersion = "pooled_linked_replay_v1";

        /// <summary>
        /// Picks the linked round another person recorded that this participant's comparison round replays.
        /// It does not depend on the participant's own linked round, so it works in either order.
        /// Each recording is used equally often in AB and BA, so across participants the comparison
        /// rounds are the linked rounds: same amount and mix of reactions, only unrelated to this talk.
        /// </summary>
        public static StudyTrace AssignControlTrace(string root, string participantId, bool backchannelFirst,
            IReadOnlyList<StudyTrace> pool)
        {
            var starts = ReadStudyStarts(root).ToArray();
            bool Same(StudyEvent entry) => participantId != null &&
                string.Equals(entry.participant_id, participantId, StringComparison.OrdinalIgnoreCase);
            var assigned = starts.Where(entry => entry.response_schedule_version == PooledReplayVersion)
                .OrderBy(entry => entry.timestamp_utc, StringComparer.Ordinal)
                .ThenBy(entry => entry.session_id, StringComparer.Ordinal)
                .GroupBy(entry => entry.participant_id, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
            // A participant who has to start again keeps the recording already assigned.
            string kept = assigned.FirstOrDefault(Same)?.source;
            var own = new HashSet<string>(starts.Where(Same).Select(entry => entry.session_id), StringComparer.Ordinal);
            string order = backchannelFirst ? "AB" : "BA";
            return pool.FirstOrDefault(trace => trace.source_session_id == kept) ??
                pool.Where(trace => !own.Contains(trace.source_session_id))
                    .OrderBy(trace => assigned.Count(entry => entry.source == trace.source_session_id &&
                                                              entry.condition_order == order))
                    .ThenBy(trace => assigned.Count(entry => entry.source == trace.source_session_id))
                    .ThenBy(trace => trace.source_session_id, StringComparer.Ordinal)
                    .FirstOrDefault();
        }

        private static IEnumerable<StudyEvent> ReadStudyStarts(string root)
        {
            if (!Directory.Exists(root)) yield break;
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) continue;
                var entry = ReadStudyStart(Path.Combine(folder, "events.jsonl"));
                if (entry != null && !string.IsNullOrWhiteSpace(entry.participant_id) &&
                    entry.participant_id != TestParticipantId)
                    yield return entry;
            }
        }

        private static StudyEvent ReadStudyStart(string log)
        {
            try
            {
                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                string line = reader.ReadLine();
                return string.IsNullOrWhiteSpace(line) ? null : JsonUtility.FromJson<StudyEvent>(line);
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static bool TryReserve(string path)
        {
            try
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                return true;
            }
            catch (IOException) when (File.Exists(path))
            {
                return false;
            }
        }

        public StudyRecorder(string participantId, StudyEvent settings, StudyTrace controlTrace)
        {
            ParticipantId = participantId ?? NextParticipantId(reserve: true);
            if (participantId != null && Regex.IsMatch(participantId, @"\A[Pp][0-9]{3,}\z"))
            {
                string reservations = Path.Combine(Root, "_participant_ids");
                Directory.CreateDirectory(reservations);
                TryReserve(Path.Combine(reservations, participantId.ToUpperInvariant()));
            }
            this.settings = settings;
            vocalProbabilities = AssignVocalProbabilities(settings.audience_seed);
            vocalSelection = new System.Random(settings.audience_seed ^ 0x4D3182F);
            ControlTrace = controlTrace;
            DurationSeconds = settings.task_duration_sec;
            SessionId = Guid.NewGuid().ToString("N");
            Folder = Path.Combine(IsTest ? Path.Combine(Root, "_test") : Root, SessionId);
            Directory.CreateDirectory(Folder);
            writer = new StreamWriter(Path.Combine(Folder, "events.jsonl"), false, new UTF8Encoding(false), 16384);
            writeTask = Task.Factory.StartNew(DrainEventLog, CancellationToken.None, TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        internal static float[] AssignVocalProbabilities(int audienceSeed)
        {
            var probabilities = (float[])VocalProbabilityDeciles.Clone();
            var random = new System.Random(audienceSeed ^ 0x3A920E1);
            for (int index = probabilities.Length - 1; index > 0; index--)
            {
                int other = random.Next(index + 1);
                (probabilities[index], probabilities[other]) = (probabilities[other], probabilities[index]);
            }
            return probabilities;
        }

        public string BackchannelVocalPreferenceBlock(string requestId, string agentId, string variation, double elapsed)
        {
            const string agentPrefix = "audience_";
            // The comparison round replays the vocal exposures already recorded in its source trace.
            if (Condition != "A" || string.IsNullOrEmpty(requestId) || agentId == null ||
                !agentId.StartsWith(agentPrefix, StringComparison.Ordinal) ||
                !int.TryParse(agentId.Substring(agentPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int agentNumber) ||
                agentNumber < 1 || agentNumber > vocalProbabilities.Length)
                return null;
            if (!consideredVocalOpportunities.Add((requestId, agentId)))
                return "vocal_opportunity_already_considered";

            float probability = vocalProbabilities[agentNumber - 1];
            bool selected = vocalSelection.NextDouble() < probability;
            Record(new StudyEvent
            {
                event_type = "vocal_preference_decision",
                request_id = requestId,
                agent_id = agentId,
                action_code = variation,
                time_sec = elapsed,
                backchannel_vocal_probability = probability,
                status = selected ? "selected" : "omitted",
                source = "audience_vocal_preset_v1"
            });
            return selected ? null : "audience_vocal_preference";
        }

        public void Record(StudyEvent entry)
        {
            using var profile = WriteMarker.Auto();
            if (disposed || WriteError != null) return;
            if (Condition == "A" && entry.event_type == "server_session_started")
                linkedReactionPolicyVersion = entry.server_settings?.reaction_policy_version;
            bool linkedPoint = false;
            if (Condition == "A" && entry.request_id != null &&
                speechPointsByRequest.TryGetValue(entry.request_id, out var pointId))
            {
                entry.speech_point_id = pointId;
                linkedPoint = true;
            }
            if (Condition == "A" && entry.event_type == "audio_evaluation" && entry.step > 0 &&
                IsSpeechPoint(entry.evaluation?.short_reason))
                entry.speech_point_id = SpeechPointId(entry.step);
            if (linkedPoint && (entry.event_type is "audio_onset" or "audio_suppressed"))
                speechPointAudio.Add(entry.request_id);
            // Streaming can confirm the end of an already evaluated phrase without returning new words.
            if (Condition == "A" && entry.event_type == "audio_evaluation" && entry.step > 0 &&
                entry.capture_end_position >= 0 && entry.utterance_position == "utterance_boundary" &&
                speechEndByStep.ContainsKey(entry.step))
                boundaryCaptureByStep[entry.step] = entry.capture_end_position;
            if (entry.event_type == "audio_evaluation" && entry.speech_metrics is { word_count: > 0 } speech)
            {
                if (Condition == "A" && entry.step > 0 && entry.speech_end_sec > 0 &&
                    double.IsFinite(entry.speech_end_sec) && entry.speech_end_sec <= entry.segment_end_sec)
                {
                    speechEndByStep[entry.step] = entry.speech_end_sec;
                    latestRecognizedSpeechStep = Math.Max(latestRecognizedSpeechStep, entry.step);
                    if (entry.capture_end_position >= 0)
                    {
                        speechCaptureByStep[entry.step] = entry.capture_end_position;
                        if (entry.utterance_position is "utterance_boundary" or "silence_or_pause")
                            boundaryCaptureByStep[entry.step] = entry.capture_end_position;
                    }
                    if (!string.IsNullOrEmpty(entry.request_id))
                        speechStepByRequest[entry.request_id] = entry.step;
                }
                float seconds = speech.duration_s - speech.pause_total_s;
                if (float.IsFinite(seconds) && seconds > 0f) evaluatedSpeechSeconds += seconds;
            }
            if (entry.event_type == "head_direction") latestHeadSample = entry;
            else if (entry.event_type == "head_tracking_unavailable") latestHeadSample = null;
            else if (entry.event_type == "motion_onset")
            {
                LastVisibleMotionSeconds = Math.Max(LastVisibleMotionSeconds, entry.time_sec);
                if (Condition == "A" && entry.request_id != null && traceByRequest.ContainsKey(entry.request_id))
                    motionOnsets.TryAdd((entry.request_id, entry.agent_id, NormalizeTraceAction(entry.action_code)), entry.time_sec);
            }
            else if (Condition == "A" && entry.event_type == "audio_output" &&
                entry.request_id != null && traceByRequest.ContainsKey(entry.request_id))
                vocalOutputs.Add((entry.request_id, entry.agent_id, NormalizeTraceAction(entry.action_code)));
            entry.timestamp_utc = DateTime.UtcNow.ToString("O");
            entry.participant_id = ParticipantId;
            entry.session_id = SessionId;
            entry.condition_seq = Round;
            entry.condition_type = Condition;
            entry.subtopic_id = Subtopic;
            entry.framework_version = settings.framework_version;
            entry.mapping_rule_version = settings.mapping_rule_version;
            entry.animation_set_version = settings.animation_set_version;
            entry.log_schema_version = 3;
            entry.backchannel_plan_version = "multimodal-v10";
            entry.event_sequence = ++eventSequence;
            bool checkpoint = entry.event_type is "study_started" or "round_assigned" or "round_started" or
                "finish_button_pressed" or "round_ended" or "study_ended";
            var saved = checkpoint ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            // API DTO arrays can still be edited by the dispatcher. Snapshot these before deferring disk I/O.
            var snapshot = checkpoint ? null : entry.SnapshotIfScalar();
            try
            {
                writeQueue.Add((snapshot, snapshot == null ? JsonUtility.ToJson(entry) : null, saved));
                saved?.Task.GetAwaiter().GetResult();
            }
            catch (InvalidOperationException) when (writeQueue.IsAddingCompleted) { }

            if (linkedPoint && !speechPointAudio.Contains(entry.request_id))
            {
                bool plannedVoice = traceByRequest.TryGetValue(entry.request_id, out var opportunity) &&
                    opportunity.commands.Any(command => command.agent_id == entry.agent_id &&
                        NormalizeTraceAction(command.selected_variation_id) == NormalizeTraceAction(entry.action_code) &&
                        command.backchannel_vocal is not (BackchannelVocalCue.Legacy or BackchannelVocalCue.Silent));
                bool silentWeighing = entry.action_code != null &&
                    entry.action_code.StartsWith("EM_09.", StringComparison.Ordinal) &&
                    !plannedVoice;
                bool visualOnly = entry.event_type == "motion_offset" && silentWeighing ||
                    entry.event_type == "motion_onset" &&
                    entry.action_code is "EM_01.approving_smile" or "AL_01.agreement_nod" or "EM_01.soft_approval_nod";
                bool plannedVoiceEnded = entry.event_type == "motion_offset" && plannedVoice;
                if (visualOnly || plannedVoiceEnded)
                    Record(new StudyEvent
                    {
                        event_type = "audio_suppressed", request_id = entry.request_id, time_sec = entry.time_sec,
                        agent_id = entry.agent_id, action_code = entry.action_code,
                        reason = visualOnly ? "visual_only" : "motion_ended_before_audio"
                    });
            }
            if (entry.event_type == "audio_evaluation" && entry.reason != "sustained_silence")
                WatchSpeechInput(entry);
        }

        // The linked audience can only follow speech recognised while it is still recent. Two recorded
        // rounds lost it unnoticed: 73% of voiced captures had no words in one, evaluations came 10 s
        // late in the other. Four such captures in a row (about 10 s) tell the operator during the round.
        private void WatchSpeechInput(StudyEvent evaluation)
        {
            bool recognised = evaluation.speech_metrics is { word_count: > 0 };
            unrecognisedCaptures = recognised ? 0 : unrecognisedCaptures + 1;
            lateEvaluations = recognised && evaluation.received_sec - evaluation.time_sec > 3.5 ? lateEvaluations + 1 : 0;
            string problem = unrecognisedCaptures == 4 ? "speech_not_recognised" :
                lateEvaluations == 4 ? "speech_evaluation_late" : null;
            if (problem == null) return;
            Debug.LogWarning(problem == "speech_not_recognised"
                ? "[Study] 음성 입력 확인 필요: 목소리는 잡히는데 최근 4개 구간에서 인식된 말이 없습니다. 마이크와 발표 언어 설정을 확인하세요."
                : "[Study] 음성 입력 확인 필요: 최근 4개 구간의 평가가 3.5초 넘게 늦게 도착했습니다. 청중이 발화에 맞춰 반응하지 못합니다.");
            Record(new StudyEvent
            {
                event_type = "technical_error", source = "speech_input", technical_error_code = problem,
                time_sec = evaluation.received_sec
            });
        }

        private string SpeechPointId(int step) => $"{SessionId}:{Round}:{step}";

        private static bool IsSpeechPoint(string cue) => !string.IsNullOrEmpty(cue) &&
            !cue.Contains("live_question:", StringComparison.Ordinal) &&
            (cue.StartsWith("recording_cue:", StringComparison.Ordinal) ||
             cue.Contains("speech_point:", StringComparison.Ordinal));

        public bool IsSpeechBackchannelExpired(string requestId, double playbackTime, double maxDelaySeconds)
        {
            return Condition == "A" && requestId != null &&
                speechStepByRequest.TryGetValue(requestId, out int step) &&
                speechEndByStep.TryGetValue(step, out double speechEnd) &&
                playbackTime > speechEnd + maxDelaySeconds;
        }

        public const double ComprehensionVocalMaxDelaySeconds = 2.2;
        internal const double VerdictMaxDelaySeconds = 2.5;
        internal const double SecondaryAppraisalMaxDelaySeconds = 1.8;
        internal const string VerdictEvidencePending = "appraisal_evidence_pending";

        internal string VerdictPlaybackBlock(string requestId, double playbackTime, double maxDelaySeconds = VerdictMaxDelaySeconds)
        {
            if (Condition != "A") return null;
            if (string.IsNullOrEmpty(requestId) || !speechStepByRequest.TryGetValue(requestId, out int step))
                return "appraisal_evidence_missing";
            if (latestRecognizedSpeechStep > step) return "appraisal_context_changed";
            if (!speechEndByStep.TryGetValue(step, out double end)) return VerdictEvidencePending;
            return playbackTime < end || playbackTime > end + maxDelaySeconds
                ? "speech_backchannel_expired" : null;
        }

        public string ComprehensionVocalBlock(string requestId, double playbackTime, bool allowContinuingPhrase = false)
        {
            if (Condition != "A") return null;
            if (string.IsNullOrEmpty(requestId) || !speechStepByRequest.TryGetValue(requestId, out int step) ||
                !speechEndByStep.TryGetValue(step, out double speechEnd))
                return "speech_boundary_unconfirmed";
            if (playbackTime < speechEnd || playbackTime > speechEnd + ComprehensionVocalMaxDelaySeconds)
                return "speech_backchannel_expired";
            if (latestRecognizedSpeechStep > step)
            {
                // A streaming segment split can advance the step within the same unfinished phrase.
                if (!allowContinuingPhrase || latestRecognizedSpeechStep != step + 1 ||
                    boundaryCaptureByStep.ContainsKey(step))
                    return "appraisal_context_changed";
                return HasLiveComprehensionPause?.Invoke() == true ? null : "speech_boundary_unconfirmed";
            }

            if (boundaryCaptureByStep.TryGetValue(step, out int captureEnd))
            {
                if (HasPresenterResumed?.Invoke(captureEnd) == false || HasLiveComprehensionPause?.Invoke() == true)
                    return null;
                return "presenter_resumed_or_mic_unavailable";
            }
            if (speechCaptureByStep.TryGetValue(step, out captureEnd))
            {
                if (HasLiveComprehensionPause?.Invoke() == true) return null;
                return HasPresenterResumed?.Invoke(captureEnd) == false ? "speech_boundary_unconfirmed" :
                    "presenter_resumed_or_mic_unavailable";
            }
            return "presenter_resumed_or_mic_unavailable";
        }

        public string TimelyBackchannelBlock(string requestId, double playbackTime, bool allowSoftContinuation,
            out bool softContinuation)
        {
            softContinuation = false;
            var block = ComprehensionVocalBlock(requestId, playbackTime, allowSoftContinuation);
            if (!allowSoftContinuation || block is not ("speech_boundary_unconfirmed" or "presenter_resumed_or_mic_unavailable") ||
                string.IsNullOrEmpty(requestId) || !speechStepByRequest.TryGetValue(requestId, out int step) ||
                !speechEndByStep.TryGetValue(step, out double speechEnd) || !speechCaptureByStep.ContainsKey(step) ||
                boundaryCaptureByStep.ContainsKey(step) || HasLiveBackchannelAudio?.Invoke() != true)
                return block;

            // A quiet listener hum can accompany an unfinished phrase within its original reaction window.
            double age = playbackTime - speechEnd;
            if (age < .75 || age > 1.9) return block;
            softContinuation = true;
            return null;
        }

        public string ContentVocalBlock(string requestId, double playbackTime, double maxDelaySeconds,
            bool allowLivePause = false, bool synchronizedAppraisal = false)
        {
            if (Condition != "A") return null;
            if (synchronizedAppraisal)
            {
                string blocked = VerdictPlaybackBlock(requestId, playbackTime);
                if (blocked != null) return blocked;
            }
            if (string.IsNullOrEmpty(requestId) || !speechStepByRequest.TryGetValue(requestId, out int step) ||
                !speechEndByStep.TryGetValue(step, out double speechEnd))
                return "speech_boundary_unconfirmed";
            bool hasBoundary = boundaryCaptureByStep.TryGetValue(step, out int captureEnd);
            if (!hasBoundary && !allowLivePause) return "speech_boundary_unconfirmed";
            if (playbackTime < speechEnd || playbackTime > speechEnd + maxDelaySeconds)
                return "speech_backchannel_expired";
            if (allowLivePause && latestRecognizedSpeechStep > step)
                return "appraisal_context_changed";
            if (hasBoundary && HasPresenterResumed?.Invoke(captureEnd) == false) return null;
            if (synchronizedAppraisal && !hasBoundary && speechCaptureByStep.TryGetValue(step, out int captured) &&
                HasPresenterResumed?.Invoke(captured) != false)
                return "presenter_resumed_or_mic_unavailable";
            if (allowLivePause && !hasBoundary && HasLiveSpeechPause?.Invoke() == true) return null;
            return hasBoundary ? "presenter_resumed_or_mic_unavailable" : "speech_boundary_unconfirmed";
        }

        public string AppraisingListenerForSpeech(string requestId) =>
            Condition == "A" && requestId != null && speechStepByRequest.TryGetValue(requestId, out int step) &&
            appraisingListenerByStep.TryGetValue(step, out string actor) ? actor : null;

        public void RecordOpportunity(AudienceReactionResponse response, double elapsed, bool replay)
        {
            var head = latestHeadSample;
            bool hasHead = head != null && elapsed >= head.time_sec && elapsed - head.time_sec <= .75;
            var decision = response.study_decision;
            bool directPointer = !replay && decision?.input_feature_code == PresentationFlowController.ControllerLaserTrigger;
            bool selected = !replay && decision?.input_feature_code == "speech_point" && response.commands?.Length > 0;
            string pointId = !replay && (decision?.input_feature_code is "speech_point" or "speech_point_competing") &&
                decision.evidence_steps is { Length: > 0 } steps ? SpeechPointId(steps[^1]) : null;
            if (selected && pointId != null && response.request_id != null)
                speechPointsByRequest[response.request_id] = pointId;
            if (Condition == "A" && !replay && response.commands is { Length: > 0 } &&
                !string.IsNullOrEmpty(response.request_id) && decision?.evidence_steps is { Length: > 0 } evidence)
            {
                speechStepByRequest[response.request_id] = evidence[^1];
                if (decision.intended_trigger is "critical_content" or "critical_recording" or
                    "logical_contradiction" or "slide_hard_to_follow" or "slide_hard_to_read" or "slide_topic_mismatch")
                    appraisalStepByRequest[response.request_id] = evidence[^1];
            }
            Record(new StudyEvent
            {
                event_type = "reaction_opportunity", request_id = response.request_id,
                speech_point_id = pointId,
                status = pointId == null ? null : selected ? "speech_point_selected" : "speech_point_blocked",
                reason = pointId == null || selected ? null : decision.input_feature_code == "speech_point_competing"
                    ? "competing_motion" : response.audiences?.FirstOrDefault()?.no_op_reason,
                opportunity_index = ++opportunity, time_sec = response.accepted_client_time_s,
                received_sec = elapsed, audiences = response.audiences, commands = response.commands,
                study_decision = replay ? null : response.study_decision,
                has_head_sample = hasHead,
                head_yaw_deg = hasHead ? head.head_yaw_deg : 0,
                head_pitch_deg = hasHead ? head.head_pitch_deg : 0,
                source = directPointer ? "direct_pointer" :
                    !replay ? "contingent" : ControlTrace != null ? "pre_scheduled" : "pilot_random"
            });
            if (!replay && !directPointer)
            {
                var item = new StudyTraceOpportunity
                {
                    time_sec = (float)elapsed, audiences = response.audiences, commands = Array.Empty<UnityCommandDto>()
                };
                trace.Add(item);
                traceByRequest.Add(response.request_id, item);
            }
        }

        public void RecordCommand(string requestId, UnityCommandDto command, double elapsed, string error)
        {
            if (error == null && command?.agent_id != null && requestId != null &&
                appraisalStepByRequest.TryGetValue(requestId, out int appraisalStep))
                appraisingListenerByStep.TryAdd(appraisalStep, command.agent_id);
            Record(new StudyEvent
            {
                event_type = "command_dispatch", request_id = requestId, time_sec = elapsed,
                agent_id = command?.agent_id, action_code = command?.selected_variation_id,
                source = command?.layer, intensity = command?.intensity ?? 0,
                backchannel_vocal = command?.backchannel_vocal ?? BackchannelVocalCue.Legacy,
                requested_duration_sec = command?.duration ?? 0, presentation_success = error == null,
                technical_error_code = error
            });
            if (error == null && command != null && requestId != null && traceByRequest.TryGetValue(requestId, out var item))
            {
                var replay = JsonUtility.FromJson<UnityCommandDto>(JsonUtility.ToJson(command));
                replay.study_uses_baked_clip = command.study_uses_baked_clip;
                replay.start_time = (float)elapsed;
                var commands = item.commands;
                Array.Resize(ref commands, commands.Length + 1);
                commands[commands.Length - 1] = replay;
                item.commands = commands;
            }
        }

        public void StartRound(int round, string condition, string subtopic, string speechLanguage = null)
        {
            Round = round;
            Condition = condition;
            Subtopic = subtopic;
            SpeechLanguage = speechLanguage;
            evaluatedSpeechSeconds = 0f;
            LastVisibleMotionSeconds = double.NegativeInfinity;
            opportunity = 0;
            unrecognisedCaptures = lateEvaluations = 0;
            latestHeadSample = null;
            traceByRequest.Clear();
            speechPointsByRequest.Clear();
            speechEndByStep.Clear();
            speechCaptureByStep.Clear();
            boundaryCaptureByStep.Clear();
            HasPresenterResumed = null;
            HasLiveSpeechPause = null;
            HasLiveComprehensionPause = null;
            HasLiveBackchannelAudio = null;
            latestRecognizedSpeechStep = 0;
            speechStepByRequest.Clear();
            appraisalStepByRequest.Clear();
            appraisingListenerByStep.Clear();
            speechPointAudio.Clear();
            motionOnsets.Clear();
            vocalOutputs.Clear();
            consideredVocalOpportunities.Clear();
        }

        public void SaveTrace(double elapsed)
        {
            if (!(elapsed >= DurationSeconds) || trace.Count == 0 || WriteError != null) return;
            var requests = traceByRequest.ToDictionary(pair => pair.Value, pair => pair.Key);
            var opportunities = new List<StudyTraceOpportunity>();
            foreach (var item in trace)
            {
                if (item.time_sec > DurationSeconds || !requests.TryGetValue(item, out var request)) continue;
                var played = new List<UnityCommandDto>();
                foreach (var command in item.commands)
                {
                    var key = (request, command.agent_id, NormalizeTraceAction(command.selected_variation_id));
                    bool hasOnset = motionOnsets.TryGetValue(key, out double onset);
                    if ((command.layer == "Body" || command.study_uses_baked_clip) && !hasOnset) continue;
                    if (hasOnset) command.start_time = (float)onset;
                    if (command.start_time > DurationSeconds) continue;
                    // Replay the source round's actual vocal exposure. Older traces use their original renderer behavior.
                    if (command.backchannel_vocal != BackchannelVocalCue.Legacy && !vocalOutputs.Contains(key))
                        command.backchannel_vocal = BackchannelVocalCue.Silent;
                    played.Add(command);
                }
                opportunities.Add(new StudyTraceOpportunity
                {
                    time_sec = item.time_sec, audiences = item.audiences, commands = played.ToArray()
                });
            }
            var bankItem = new StudyTrace
            {
                source_session_id = SessionId, task_duration_sec = DurationSeconds,
                framework_version = settings.framework_version, mapping_rule_version = settings.mapping_rule_version,
                animation_set_version = settings.animation_set_version, audience_seed = settings.audience_seed,
                reaction_policy_version = linkedReactionPolicyVersion,
                opportunities = opportunities.ToArray()
            };
            if (!bankItem.opportunities.Any(item => item.commands.Length > 0)) return;
            try
            {
                File.WriteAllText(Path.Combine(Folder, "control-trace.json"), JsonUtility.ToJson(bankItem));
            }
            catch (IOException error) { Fail(error); }
            catch (UnauthorizedAccessException error) { Fail(error); }
        }

        private static string NormalizeTraceAction(string variation)
        {
            if (string.IsNullOrEmpty(variation)) return string.Empty;
            if (variation.StartsWith("ACT_08.", StringComparison.OrdinalIgnoreCase)) return "act08";
            return variation.Replace("_", string.Empty).Replace("-", string.Empty)
                .Replace(" ", string.Empty).ToLowerInvariant();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            writeQueue.CompleteAdding();
            writeTask.GetAwaiter().GetResult();
        }

        private void DrainEventLog()
        {
            TaskCompletionSource<bool> checkpoint = null;
            var sinceFlush = System.Diagnostics.Stopwatch.StartNew();
            bool dirty = false;
            try
            {
                using (writer)
                {
                    while (!writeQueue.IsCompleted)
                    {
                        if (writeQueue.TryTake(out var row, 200))
                        {
                            checkpoint = row.Checkpoint;
                            writer.WriteLine(row.Json ?? JsonUtility.ToJson(row.Snapshot));
                            dirty = true;
                        }
                        if (checkpoint != null || dirty && sinceFlush.ElapsedMilliseconds >= 250)
                        {
                            writer.Flush();
                            if (checkpoint != null && writer.BaseStream is FileStream file)
                                file.Flush(flushToDisk: true);
                            checkpoint?.TrySetResult(true);
                            checkpoint = null;
                            sinceFlush.Restart();
                            dirty = false;
                        }
                    }
                }
            }
            catch (Exception error)
            {
                Fail(error);
                writeQueue.CompleteAdding();
                checkpoint?.TrySetResult(false);
                while (writeQueue.TryTake(out var row)) row.Checkpoint?.TrySetResult(false);
            }
        }

        private void Fail(Exception error)
        {
            writeError = error.GetType().Name;
            Debug.LogError("[Study] Unable to save research logs: " + WriteError);
        }
    }
}
