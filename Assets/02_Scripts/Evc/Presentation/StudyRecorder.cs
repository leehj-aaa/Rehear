using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Rehear.Evc.Contracts;
using UnityEngine;

namespace Rehear.Evc.Presentation
{
    [Serializable]
    public sealed class StudyTrace
    {
        public string source_session_id;
        public string framework_version;
        public string mapping_rule_version;
        public string animation_set_version;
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
    public sealed class StudyEvent
    {
        public string event_type, timestamp_utc, participant_id, session_id, condition_type, subtopic_id;
        public string request_id, agent_id, action_code, technical_error_code, status, source, reason;
        public string framework_version, mapping_rule_version, animation_set_version, system_build_version;
        public string device_model, location, visit_date, condition_order, evc_session_id, deck_name;
        public string subtopic_A, subtopic_B;
        public string response_schedule_version, seat_id, actor_name;
        public string evc_server_base_url;
        public string slide_context_status, startup_phase;
        public StudyServerSettings server_settings;
        public string[] slide_names;
        public int condition_seq, opportunity_index, slide_index, step, task_duration_sec, audience_seed;
        public int log_schema_version, event_sequence, slide_count, server_slide_count, server_text_slide_count;
        public int server_slide_index, start_attempt;
        public long http_status;
        public double time_sec, segment_start_sec, segment_end_sec, received_sec;
        public double startup_elapsed_sec;
        public float head_yaw_deg, head_pitch_deg, intensity, requested_duration_sec;
        public bool recording_consent, presentation_success, has_laptop, has_head_sample;
        public AudienceDto[] audience_profiles;
        public AudienceUpdateDto[] audiences;
        public UnityCommandDto[] commands;
        public StudySpeechMetrics speech_metrics;
        public StudyEvaluation evaluation;
        public string transcript_excerpt, transcript;
        public ReactionStudyDecision study_decision;
    }

    public sealed class StudyRecorder : IDisposable
    {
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
        public string WriteError { get; private set; }
        public StudyTrace ControlTrace { get; }
        public int DurationSeconds { get; }
        internal bool HasRecordingConsent => settings.recording_consent;
        public int Round { get; set; }
        public string Condition { get; set; }
        public string Subtopic { get; set; }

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
        private readonly StudyEvent settings;
        private readonly List<StudyTraceOpportunity> trace = new();
        private readonly Dictionary<string, StudyTraceOpportunity> traceByRequest = new();
        private readonly Dictionary<(string request, string agent, string variation), double> motionOnsets = new();
        private int opportunity;
        private int eventSequence;
        private StudyEvent latestHeadSample;
        private bool disposed;

        public static string NextParticipantId() => NextParticipantId(reserve: false);

        public static IEnumerable<StudyTrace> ReadCompletedCalibrationTraces(string serverBaseUrl)
        {
            if (string.IsNullOrWhiteSpace(serverBaseUrl)) yield break;
            string root = Path.Combine(Root, "_test");
            if (!Directory.Exists(root)) yield break;
            foreach (string folder in Directory.EnumerateDirectories(root))
            {
                string sessionId = Path.GetFileName(folder);
                if (!Guid.TryParseExact(sessionId, "N", out _)) continue;
                var trace = ReadCompletedCalibrationTrace(folder, sessionId, serverBaseUrl);
                if (trace != null) yield return trace;
            }
        }

        private static StudyTrace ReadCompletedCalibrationTrace(string folder, string sessionId, string serverBaseUrl)
        {
            try
            {
                var trace = JsonUtility.FromJson<StudyTrace>(
                    File.ReadAllText(Path.Combine(folder, "control-trace.json")));
                if (trace == null || trace.source_session_id != sessionId) return null;

                bool correctAudience = false;
                bool roundStarted = false;
                using var stream = new FileStream(Path.Combine(folder, "events.jsonl"),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                var start = JsonUtility.FromJson<StudyEvent>(reader.ReadLine());
                if (start == null || start.event_type != "study_started" || start.participant_id != TestParticipantId ||
                    start.session_id != sessionId || start.task_duration_sec != trace.task_duration_sec ||
                    start.audience_seed != trace.audience_seed || start.framework_version != trace.framework_version ||
                    start.mapping_rule_version != trace.mapping_rule_version ||
                    start.animation_set_version != trace.animation_set_version)
                    return null;

                while (reader.ReadLine() is string line)
                {
                    var entry = JsonUtility.FromJson<StudyEvent>(line);
                    if (entry?.session_id != sessionId || entry.condition_type != "A") continue;
                    if (entry.event_type == "server_session_started")
                        correctAudience = entry.audience_seed == trace.audience_seed &&
                            entry.audience_profiles?.Length == EvcContractRules.StudyAudienceCount &&
                            entry.evc_server_base_url == serverBaseUrl;
                    if (entry.event_type == "round_started") roundStarted = correctAudience;
                    if (entry.event_type == "round_ended" && roundStarted &&
                        entry.reason == "time_limit" && entry.time_sec >= trace.task_duration_sec)
                        return trace;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            return null;
        }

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
            ControlTrace = controlTrace;
            DurationSeconds = settings.task_duration_sec;
            SessionId = Guid.NewGuid().ToString("N");
            Folder = Path.Combine(IsTest ? Path.Combine(Root, "_test") : Root, SessionId);
            Directory.CreateDirectory(Folder);
            writer = new StreamWriter(Path.Combine(Folder, "events.jsonl"), false, new UTF8Encoding(false))
            {
                AutoFlush = true
            };
        }

        public void Record(StudyEvent entry)
        {
            if (disposed || WriteError != null) return;
            if (entry.event_type == "head_direction") latestHeadSample = entry;
            else if (entry.event_type == "head_tracking_unavailable") latestHeadSample = null;
            else if (Condition == "A" && entry.event_type == "motion_onset" &&
                entry.request_id != null && traceByRequest.ContainsKey(entry.request_id))
                motionOnsets.TryAdd((entry.request_id, entry.agent_id, NormalizeTraceAction(entry.action_code)), entry.time_sec);
            entry.timestamp_utc = DateTime.UtcNow.ToString("O");
            entry.participant_id = ParticipantId;
            entry.session_id = SessionId;
            entry.condition_seq = Round;
            entry.condition_type = Condition;
            entry.subtopic_id = Subtopic;
            entry.framework_version = settings.framework_version;
            entry.mapping_rule_version = settings.mapping_rule_version;
            entry.animation_set_version = settings.animation_set_version;
            entry.log_schema_version = 2;
            entry.event_sequence = ++eventSequence;
            try
            {
                writer.WriteLine(JsonUtility.ToJson(entry));
                if ((entry.event_type == "study_started" || entry.event_type == "round_assigned" ||
                     entry.event_type == "round_started" || entry.event_type == "finish_button_pressed" ||
                     entry.event_type == "round_ended" || entry.event_type == "study_ended") &&
                    writer.BaseStream is FileStream file)
                    file.Flush(flushToDisk: true);
            }
            catch (IOException error) { Fail(error); }
            catch (UnauthorizedAccessException error) { Fail(error); }
        }

        public void RecordOpportunity(AudienceReactionResponse response, double elapsed, bool replay)
        {
            var head = latestHeadSample;
            bool hasHead = head != null && elapsed >= head.time_sec && elapsed - head.time_sec <= .75;
            Record(new StudyEvent
            {
                event_type = "reaction_opportunity", request_id = response.request_id,
                opportunity_index = ++opportunity, time_sec = response.accepted_client_time_s,
                received_sec = elapsed, audiences = response.audiences, commands = response.commands,
                study_decision = replay ? null : response.study_decision,
                has_head_sample = hasHead,
                head_yaw_deg = hasHead ? head.head_yaw_deg : 0,
                head_pitch_deg = hasHead ? head.head_pitch_deg : 0,
                source = !replay ? "contingent" : ControlTrace != null ? "pre_scheduled" : "pilot_random"
            });
            if (!replay)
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
            Record(new StudyEvent
            {
                event_type = "command_dispatch", request_id = requestId, time_sec = elapsed,
                agent_id = command?.agent_id, action_code = command?.selected_variation_id,
                source = command?.layer, intensity = command?.intensity ?? 0,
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

        public void StartRound(int round, string condition, string subtopic)
        {
            Round = round;
            Condition = condition;
            Subtopic = subtopic;
            opportunity = 0;
            latestHeadSample = null;
            traceByRequest.Clear();
            motionOnsets.Clear();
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
            try { writer.Dispose(); }
            catch (IOException error) { Fail(error); }
        }

        private void Fail(Exception error)
        {
            WriteError = error.GetType().Name;
            Debug.LogError("[Study] Unable to save research logs: " + WriteError);
        }
    }
}
