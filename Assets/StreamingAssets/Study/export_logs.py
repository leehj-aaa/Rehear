"""Export saved ReHear study events as spreadsheet-ready CSV files."""

import argparse
import csv
import json
import math
import os
import tempfile
from collections import Counter, defaultdict
from contextlib import contextmanager
from datetime import datetime
from pathlib import Path
from statistics import mean, median


KEYS = "participant_id session_id condition_seq condition_type subtopic_id".split()
VERSIONS = "framework_version mapping_rule_version animation_set_version".split()
SEGMENT_MEASURES = {
    "mean_speech_rate_wps": ("speech_metrics", "speech_rate_wps"),
    "mean_vocal_delivery_score": ("speech_metrics", "vocal_delivery_score"),
    "mean_organization": ("evaluation", "content", "organization"),
    "mean_supporting_material": ("evaluation", "content", "supporting_material"),
    "mean_central_message": ("evaluation", "content", "central_message"),
    "mean_cer_validity": ("evaluation", "content", "cer_validity"),
}
REACTION_MEASURES = ["body_onsets", "body_duration_sec", "body_agents", "face_onsets", "audience_audio_onsets"]
REACTION_COUNTS = ["body_action_counts", "face_action_counts", "audience_audio_clip_counts"]
EXPOSURE_MEASURES = ["salient_motion_onsets", "salient_motion_seats", "reaction_voice_onsets", "effect_onsets",
                     "spoken_reply_onsets", "mean_reaction_voice_gain", "mean_effect_gain"]
EXPOSURE_COUNTS = ["salient_motion_by_seat"]
PAIR_MEASURES = ["elapsed_sec", "opportunities", "opportunities_with_response", "response_rate",
                 *REACTION_MEASURES, "audio_segment_count", "evaluated_segment_count", *SEGMENT_MEASURES]


def cells(fields, row):
    for field in fields:
        value = row.get(field)
        if isinstance(value, bool):
            yield int(value)
        elif isinstance(value, (dict, list)):
            yield json.dumps(value, ensure_ascii=False, separators=(",", ":"))
        elif isinstance(value, str) and value.lstrip().startswith(("=", "+", "-", "@")):
            yield "'" + value
        else:
            yield value


def is_salient_motion(action):
    return (action.startswith(("ACT_", "CT_04.", "CT_05.", "EM_01.", "EM_05.")) or
            action in {"CT_01.comprehension_nod", "AL_01.agreement_nod", "AL_02.slight_head_tilt_check"})


def is_reaction_voice(event):
    clip = (event.get("source") or "").lower()
    return (clip.endswith(("_comprehension", "_confusion", "_laugh")) or
            clip.startswith(("act11_natural_", "quietdiscomfort", "boredsigh", "drowsybreath", "sideconversation")))


def mean_logged_gain(events):
    gains = [event["intensity"] for event in events if event.get("intensity", 0) > 0]
    return round(mean(gains), 5) if gains else None


def write_csv(output, name, fields, rows):
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8-sig", newline="",
                                     dir=output, suffix=".tmp", delete=False) as stream:
        temporary = Path(stream.name)
        try:
            writer = csv.writer(stream)
            writer.writerow(fields)
            writer.writerows(cells(fields, row) for row in rows)
            stream.close()
            os.replace(temporary, output / (name + ".csv"))
        finally:
            stream.close()
            temporary.unlink(missing_ok=True)


@contextmanager
def lock_export(output):
    output.mkdir(parents=True, exist_ok=True)
    with (output / ".export.lock").open("a+b") as lock:
        lock.seek(0)
        if os.name == "nt":
            import msvcrt
            msvcrt.locking(lock.fileno(), msvcrt.LK_LOCK, 1)
        else:
            import fcntl
            fcntl.flock(lock, fcntl.LOCK_EX)
        yield


def mean_metric(rows, path):
    values = []
    for row in rows:
        value = row
        for key in path:
            value = value.get(key) if isinstance(value, dict) else None
        if type(value) in (int, float) and math.isfinite(value):
            values.append(value)
    return round(mean(values), 6) if values else None


def write_analysis(output, sessions, rounds, audio_rows):
    segments_by_round = defaultdict(list)
    for row in audio_rows:
        segments_by_round[row["session_id"], row["condition_seq"]].append(row)

    session_fields = ["condition_order", "completion_status", "response_schedule_version", "control_source"]
    round_fields = ["round_completed", "end_reason", "survey_handoff_confirmed", "task_duration_sec"]
    long_rows = []
    by_session = defaultdict(dict)
    for row in rounds:
        session = sessions[row["session_id"]]
        segments = segments_by_round[row["session_id"], row["condition_seq"]]
        result = dict(row, **{field: session.get(field) for field in session_fields},
                      audio_segment_count=len(segments),
                      evaluated_segment_count=sum(bool(item.get("evaluation")) for item in segments),
                      response_rate=round(row["opportunities_with_response"] / row["opportunities"], 6)
                      if row["opportunities"] else None)
        result.update({name: mean_metric(segments, path) for name, path in SEGMENT_MEASURES.items()})
        long_rows.append(result)
        if result["round_completed"]:
            by_session[row["session_id"]][row["condition_type"]] = result

    write_csv(output, "analysis_rounds", KEYS + session_fields + round_fields + PAIR_MEASURES +
              REACTION_COUNTS + VERSIONS + EXPOSURE_MEASURES + EXPOSURE_COUNTS, long_rows)

    pair_fields = ["participant_id", "session_id", *session_fields, *VERSIONS,
                   "A_round", "B_round", "A_subtopic_id", "B_subtopic_id", "A_end_reason", "B_end_reason"]
    pair_measures = [f"{prefix}_{name}" for name in PAIR_MEASURES for prefix in ("A", "B", "A_minus_B")]
    pair_counts = [f"{prefix}_{name}" for name in REACTION_COUNTS for prefix in ("A", "B", "A_minus_B")]
    pair_exposure = [f"{prefix}_{name}" for name in (*EXPOSURE_MEASURES, *EXPOSURE_COUNTS)
                     for prefix in ("A", "B", "A_minus_B")]
    pairs = []
    for session_id, conditions in by_session.items():
        session = sessions[session_id]
        if session["completion_status"] != "completed" or not {"A", "B"}.issubset(conditions):
            continue
        a, b = conditions["A"], conditions["B"]
        row = dict(session, A_round=a["condition_seq"], B_round=b["condition_seq"],
                   A_subtopic_id=a["subtopic_id"], B_subtopic_id=b["subtopic_id"],
                   A_end_reason=a["end_reason"], B_end_reason=b["end_reason"])
        for name in (*PAIR_MEASURES, *EXPOSURE_MEASURES):
            row[f"A_{name}"] = a[name]
            row[f"B_{name}"] = b[name]
            row[f"A_minus_B_{name}"] = round(a[name] - b[name], 6) if a[name] is not None and b[name] is not None else None
        for name in (*REACTION_COUNTS, *EXPOSURE_COUNTS):
            row[f"A_{name}"] = a[name]
            row[f"B_{name}"] = b[name]
            if a[name] is not None and b[name] is not None:
                row[f"A_minus_B_{name}"] = {key: a[name].get(key, 0) - b[name].get(key, 0)
                                             for key in sorted(a[name].keys() | b[name].keys())}
        pairs.append(row)
    write_csv(output, "participant_ab", pair_fields + pair_measures + pair_counts + pair_exposure, pairs)


def read_events(path):
    with path.open(encoding="utf-8") as stream:
        for line in stream:
            if not line.strip():
                continue
            try:
                yield json.loads(line)
            except json.JSONDecodeError:
                if line.endswith("\n"):
                    raise
                print(f"Skipped incomplete final event in {path}")


def audio_columns(segment):
    if not segment:
        return {}
    evaluation = segment.get("evaluation") or {}
    missing = set(evaluation.get("missing_inputs") or [])
    content = evaluation.get("content") or {}
    delivery = dict(evaluation.get("delivery") or {})
    if "latest_speech" in missing:
        content, delivery = {}, {}
    if "gaze_delivery_score" in missing:
        delivery.pop("gaze_delivery", None)
    if "slide_context" in missing:
        delivery.pop("slide_speech_alignment", None)
    return dict(segment_start_sec=segment.get("segment_start_sec"), segment_end_sec=segment.get("segment_end_sec"),
                transcript_excerpt=segment.get("transcript_excerpt") or None,
                content_score=mean_metric(content.values(), ()),
                delivery_score=mean_metric(delivery.values(), ()),
                voice_feature_summary=segment.get("speech_metrics") or None)


def study_logs(source):
    if (source / "events.jsonl").is_file():
        yield source / "events.jsonl"
        return
    for folder in sorted(source.iterdir()):
        log = folder / "events.jsonl"
        if not folder.name.startswith("_") and log.is_file():
            yield log


def write_round_quality(output, events, rounds, audio_rows, motion_starts, offsets):
    def key(event):
        return event["session_id"], event["condition_seq"]

    starts = {key(event): event for event in events["round_started"]}
    finish_presses = {key(event): event for event in events["finish_button_pressed"]}
    ends = {key(event): event for event in events["round_ended"]}
    time_limits = {key(event): event for event in events["round_time_limit_reached"]}
    audio_backlog = {key(event) for event in events["technical_error"]
                     if event.get("technical_error_code") in {"study_audio_backlog_full", "study_audio_drain_timeout"}}
    starts_failed = Counter(key(event) for event in events["technical_error"] if event.get("source") == "round_start")
    retries = Counter(key(event) for event in events["round_start_retry"])
    captures = Counter((key(event), event["status"]) for event in events["audio_capture"])
    head_samples = Counter(key(event) for event in events["head_direction"])
    head_interruptions = Counter(key(event) for event in events["head_tracking_unavailable"])
    by_round = defaultdict(list)
    for segment in audio_rows:
        by_round[key(segment)].append(segment)
    motions_by_round = defaultdict(list)
    for group_key, motions in motion_starts.items():
        motions_by_round[group_key[:2]].extend(motions)

    rows = []
    for row in rounds:
        round_key = key(row)
        start = starts.get(round_key, {})
        segments = by_round[round_key]
        evaluations = [segment["evaluation"] for segment in segments if segment["evaluation"]]
        missing_inputs = Counter(item for evaluation in evaluations for item in set(evaluation.get("missing_inputs") or []))
        missing_responses = sum(segment["received_sec"] is None for segment in segments)
        missing_offsets = sum((*round_key, motion["status"]) not in offsets for motion in motions_by_round[round_key])
        # Captures the microphone judged to contain voice. The linked audience can only follow
        # what was recognised from them, and only while it is still recent.
        voiced = [segment for segment in segments if segment["received_sec"] is not None and
                  segment.get("reason") not in {"sustained_silence", "silence_or_pause"}]
        recognised = [segment for segment in voiced if (segment["speech_metrics"] or {}).get("word_count")]
        evaluation_delay = median(segment["received_sec"] - segment["time_sec"] for segment in recognised) if recognised else None
        slide_context = row.get("slide_context_status")
        if not slide_context and missing_inputs["slide_context"]:
            slide_context = "missing_in_evaluation"
        flags = []
        if not row["round_completed"]:
            flags.append("round_incomplete")
        if starts_failed[round_key]:
            flags.append("round_start_failed")
        if round_key in audio_backlog:
            flags.append("study_audio_backlog")
        pressed_at = finish_presses.get(round_key, {}).get("timestamp_utc")
        ended_at = ends.get(round_key, {}).get("timestamp_utc")
        if pressed_at and ended_at and (datetime.fromisoformat(ended_at) - datetime.fromisoformat(pressed_at)).total_seconds() > 15:
            flags.append("round_finish_delayed")
        limit_elapsed = time_limits.get(round_key, {}).get("time_sec")
        if limit_elapsed is not None and row.get("task_duration_sec") and limit_elapsed - row["task_duration_sec"] > 5:
            flags.append("time_limit_signal_late")
        if missing_inputs["slide_context"] or slide_context in {"no_pdf", "pdf_no_extractable_text", "page_count_mismatch"}:
            flags.append("slide_context_missing")
        if slide_context == "pdf_partial_text":
            flags.append("slide_text_partial")
        if slide_context == "pdf_text_unverified":
            flags.append("slide_text_unverified")
        if missing_responses:
            flags.append("segment_without_response")
        if not evaluations:
            flags.append("no_audio_evaluation")
        # Two recorded linked rounds reacted to almost none of the talk: 73% of voiced captures had
        # no words in one, and evaluations arrived 10 s late in the other (normal: under 10%, 0.4 s).
        if len(voiced) >= 5 and len(voiced) - len(recognised) > .30 * len(voiced):
            flags.append("speech_not_recognised")
        if evaluation_delay is not None and evaluation_delay > 3.5:
            flags.append("speech_evaluation_late")
        if missing_offsets:
            flags.append("motion_without_offset")
        if head_interruptions[round_key] or not head_samples[round_key]:
            flags.append("head_tracking_unavailable")
        rows.append(dict(row, startup_elapsed_sec=start.get("startup_elapsed_sec"),
                         start_attempts=start.get("start_attempt"), start_failures=starts_failed[round_key],
                         automatic_start_retries=retries[round_key], slide_context_status=slide_context,
                         captured_segments=captures[round_key, "captured"],
                         empty_captures=captures[round_key, "no_segment"],
                         sent_segments=len(segments), evaluated_segments=len(evaluations),
                         segments_without_response=missing_responses, evaluation_missing_inputs=dict(sorted(missing_inputs.items())),
                         voiced_segments=len(voiced), voiced_segments_without_words=len(voiced) - len(recognised),
                         median_evaluation_delay_sec=evaluation_delay,
                         head_samples=head_samples[round_key], head_tracking_interruptions=head_interruptions[round_key],
                         motion_onsets=len(motions_by_round[round_key]), motions_without_offset=missing_offsets,
                         quality_flags=";".join(flags)))
    write_csv(output, "round_quality", KEYS + [
        "round_completed", "end_reason", "startup_elapsed_sec", "start_attempts", "start_failures",
        "automatic_start_retries", "slide_count", "server_slide_count", "server_text_slide_count",
        "slide_context_status", "captured_segments", "empty_captures", "sent_segments", "evaluated_segments",
        "segments_without_response", "evaluation_missing_inputs", "voiced_segments", "voiced_segments_without_words",
        "median_evaluation_delay_sec", "head_samples", "head_tracking_interruptions",
        "motion_onsets", "motions_without_offset", "quality_flags",
    ], rows)


def export(source, output, include_test=False):
    output.mkdir(parents=True, exist_ok=True)
    events = defaultdict(list)
    for log in study_logs(source):
        if not include_test and log.parent.parent.name == "_test":
            continue
        for event in read_events(log):
            events[event["event_type"]].append(event)
    if not events["study_started"]:
        raise ValueError("No experiment logs found in the selected folder.")

    settings = {e["session_id"]: e for e in events["study_started"]}
    provenance_fields = ["evc_server_base_url", "llm_provider", "llm_model_id", "evaluation_prompt_version",
                         "temperature", "speech_provider", "azure_region", "speech_config_version",
                         "evc_state_version", "reaction_policy_version"]
    slide_fields = ["slide_count", "server_slide_count", "server_text_slide_count", "slide_context_status"]
    server_by_session = defaultdict(lambda: defaultdict(set))
    server_by_round = {}
    for event in events["server_session_started"]:
        provenance = dict(event.get("server_settings") or {}, evc_server_base_url=event.get("evc_server_base_url"))
        sid = event["session_id"]
        server_by_round[sid, event["condition_seq"]] = provenance
        if event.get("log_schema_version", 0) >= 2:
            provenance.update({field: event.get(field) for field in slide_fields})
        for field in provenance_fields:
            if provenance.get(field):
                server_by_session[sid][field].add(provenance[field])
    outcomes = {e["session_id"]: e for e in events["study_ended"]}
    round_ends = {(e["session_id"], e["condition_seq"]): e for e in events["round_ended"]}
    time_limits = {(e["session_id"], e["condition_seq"]): e for e in events["round_time_limit_reached"]}
    finish_presses = {(e["session_id"], e["condition_seq"]): e for e in events["finish_button_pressed"]}
    invalid_slides = {(e["session_id"], e["condition_seq"]): e for e in events["slide_context_validation_failed"]}
    handoffs = {(e["session_id"], e["condition_seq"]) for e in events["survey_handoff_confirmed"]}

    def group(event):
        return event["session_id"], event["condition_seq"], event["request_id"]

    motion_starts = defaultdict(list)
    for event in events["motion_onset"]:
        motion_starts[group(event)].append(event)
    dispatch = defaultdict(list)
    for event in events["command_dispatch"]:
        dispatch[group(event)].append(event)
    offsets = {(e["session_id"], e["condition_seq"], e["status"]): e for e in events["motion_offset"]}
    reaction_ids = {group(e): f'{e["session_id"]}-{e["condition_seq"]}-{e["opportunity_index"]}'
                    for e in events["reaction_opportunity"]}
    segments = {group(e): e for e in events["audio_segment"]}
    evaluations = {group(e): e for e in events["audio_evaluation"]}
    audio_rows = [dict(segment, **{name: evaluations.get(key, {}).get(name) for name in
                  ("step", "received_sec", "speech_end_sec", "speech_metrics", "evaluation", "audiences", "transcript_excerpt")})
                  for key, segment in segments.items()]
    for row in audio_rows:
        row["missing_inputs"] = (row["evaluation"] or {}).get("missing_inputs")
        if row.get("log_schema_version", 0) < 2:
            row["server_slide_index"] = None
    audio_by_step = {(row["session_id"], row["condition_seq"], row["step"]): row
                     for row in audio_rows if row["step"]}
    audio_by_round = defaultdict(list)
    for row in audio_rows:
        if row["step"]:
            audio_by_round[row["session_id"], row["condition_seq"]].append(row)
    audio_outputs = defaultdict(list)
    suppressed_audio = defaultdict(set)
    for event in events["audio_output"]:
        audio_outputs[group(event)].append(event)
    for event in events["audio_suppressed"]:
        if event.get("reason"):
            suppressed_audio[group(event)].add(event["reason"])

    sessions = []
    for sid, event in settings.items():
        row = dict(event)
        row["visit_date"] = event.get("visit_date") or event["timestamp_utc"][:10]
        row["completion_status"] = outcomes.get(sid, {}).get("status", "incomplete")
        row["completion_reason"] = outcomes.get(sid, {}).get("reason")
        assignments = {"A": event.get("subtopic_A"), "B": event.get("subtopic_B")}
        row["subtopic_A"] = assignments.get("A")
        row["subtopic_B"] = assignments.get("B")
        row["subtopic_assignment"] = assignments
        row["control_source"] = event["source"]
        row.update({field: "; ".join(sorted(server_by_session[sid][field])) or None for field in provenance_fields})
        sessions.append(row)
    write_csv(output, "participants", [
        "participant_id", "session_id", "visit_date", "location", "device_model", "condition_order",
        "subtopic_assignment", "subtopic_A", "subtopic_B", "recording_consent", "completion_status",
        "completion_reason", "control_source", "response_schedule_version", "audience_seed", "system_build_version", *VERSIONS,
    ], sessions)
    write_csv(output, "configuration", ["session_id", "visit_date", "system_build_version", "device_model",
              "location", "task_duration_sec", "audience_seed", "response_schedule_version", "control_source",
              *provenance_fields, *VERSIONS], sessions)
    profiles = {(event["session_id"], event["condition_seq"], entry["agent_id"]): entry.get("profile") or {}
                for event in events["server_session_started"]
                for entry in (event.get("audience_profiles") or []) if entry.get("agent_id")}
    profile_traits = ("topic_interest", "prior_knowledge")
    seating = [dict(event, **{trait: profiles.get(
        (event["session_id"], event["condition_seq"], event["agent_id"]), {}).get(trait) for trait in profile_traits})
        for event in events["audience_seat"]]
    write_csv(output, "audience_seating", KEYS + ["agent_id", "seat_id", "actor_name", "has_laptop", *profile_traits],
              seating)

    round_rows = []
    for event in events["round_assigned"]:
        key = event["session_id"], event["condition_seq"]
        end = round_ends.get(key, {})
        press = finish_presses.get(key, {})
        pressed_at = press.get("time_sec")
        round_rows.append(dict(event, elapsed_sec=end.get("time_sec"), end_reason=end.get("reason"),
                               slide_count=event.get("slide_count") or len(event.get("slide_names") or []),
                               time_limit_reached_utc=time_limits.get(key, {}).get("timestamp_utc"),
                               finish_button_pressed_utc=press.get("timestamp_utc"),
                               finish_button_elapsed_sec=pressed_at,
                               overtime_sec=round(max(0, pressed_at - event["task_duration_sec"]), 3)
                               if pressed_at is not None else None,
                               round_completed=bool(end),
                               survey_handoff_confirmed=key in handoffs))
        round_rows[-1].update(server_by_round.get(key, {}))
        if key not in server_by_round or "server_slide_count" not in server_by_round[key]:
            invalid = invalid_slides.get(key, {})
            round_rows[-1]["server_slide_count"] = invalid.get("server_slide_count")
            round_rows[-1]["server_text_slide_count"] = None
            if invalid:
                round_rows[-1]["slide_context_status"] = invalid["slide_context_status"]
    write_csv(output, "rounds", KEYS + ["task_duration_sec", "elapsed_sec", "end_reason",
               "survey_handoff_confirmed", "slide_names"] + slide_fields + provenance_fields + VERSIONS +
              ["time_limit_reached_utc", "finish_button_pressed_utc", "finish_button_elapsed_sec",
               "overtime_sec"], round_rows)

    opportunities = []
    counts = Counter()
    presented_counts = Counter()
    for event in events["reaction_opportunity"]:
        key = group(event)
        observed = motion_starts[key] + [e for e in dispatch[key] if e["source"] != "Body"
                                         and e["presentation_success"]]
        first_response = min((e["time_sec"] for e in observed), default=None)
        decision = event.get("study_decision") or {}
        evidence_steps = decision.get("evidence_steps") or []
        contingent = event["source"] == "contingent"
        linked_segments = [audio_by_step.get((*key[:2], step)) for step in evidence_steps]
        segment = next((row for row in reversed(linked_segments) if row is not None), None)
        link_type = "decision_evidence" if segment else None
        if not contingent:
            segment = min((row for row in audio_by_round[key[:2]]
                           if row["segment_start_sec"] <= event["time_sec"] <= row["segment_end_sec"]),
                          key=lambda row: row["segment_end_sec"], default=None)
            link_type = "temporal_context" if segment else None
        speech_end = segment.get("speech_end_sec") if link_type == "decision_evidence" else None
        output_time = min((row["time_sec"] for row in audio_outputs[key]), default=None)
        trigger = decision.get("trigger_timestamp_sec") if evidence_steps else None
        if not contingent:
            trigger = event["time_sec"]
        thresholds = dict(decision.get("trigger_threshold") or {}) if evidence_steps else {}
        if not thresholds.pop("checks_core_change", False):
            thresholds.pop("core_change_min", None)
            thresholds.pop("core_change_observed", None)
        match = "not_applicable"
        if contingent and observed:
            planned = {(c.get("agent_id"), c.get("selected_variation_id"), c.get("layer"))
                       for c in event.get("commands") or [] if c}
            match = "yes" if all((e.get("agent_id"), e.get("action_code"), e.get("source")) in planned
                                 for e in observed) else "no"
        errors = {e["technical_error_code"] for e in dispatch[key] if e.get("technical_error_code")}
        if len(dispatch[key]) < len(event.get("commands") or []):
            errors.add("command_without_dispatch_result")
        if any(e["source"] == "Body" and e["presentation_success"] for e in dispatch[key]) and not motion_starts[key]:
            errors.add("accepted_without_new_body_onset")
        counts[key[:2]] += 1
        presented_counts[key[:2]] += bool(observed)
        opportunities.append(dict(event, system_log_id=reaction_ids[key],
            reaction_opportunity_id=reaction_ids[key], decision_mode=event["source"],
            **audio_columns(segment), audio_request_id=segment["request_id"] if segment else None,
            audio_evidence_request_ids=[row["request_id"] for row in linked_segments if row] or None,
            audio_evidence_steps=evidence_steps or None, audio_evaluation_link=link_type,
             audio_evidence_missing_steps=[step for step, row in zip(evidence_steps, linked_segments)
                                           if row is None] or None,
            input_source_type="multimodal" if evidence_steps else None,
            input_feature_code=decision.get("input_feature_code") if evidence_steps else None,
            input_feature_value=decision.get("input_feature_value") if evidence_steps else None,
            trigger_threshold=thresholds or None,
            mapping_rule_id=(decision.get("mapping_rule_id") or None) if contingent else event["source"],
            intended_trigger=decision.get("intended_trigger") if evidence_steps else None,
            trigger_timestamp_sec=trigger, selected_valence=decision.get("selected_valence") or None,
            is_contingent_match=match,
            response_latency_ms=None if first_response is None or trigger is None else
                round(max(0, first_response - trigger) * 1000, 2),
            segment_end_to_motion_ms=round((first_response - segment["segment_end_sec"]) * 1000, 2)
                if link_type == "decision_evidence" and first_response is not None and
                   first_response >= segment["segment_end_sec"] else None,
            speech_end_to_audio_output_ms=round((output_time - speech_end) * 1000, 2)
                if speech_end and output_time is not None and output_time >= speech_end else None,
            audio_suppression_reasons=sorted(suppressed_audio[key]) or None,
            head_yaw_deg=event.get("head_yaw_deg") if event.get("has_head_sample") else None,
            head_pitch_deg=event.get("head_pitch_deg") if event.get("has_head_sample") else None,
            response_presented=int(bool(observed)), response_timestamp_sec=first_response,
            poll_to_motion_ms=None if first_response is None else round((first_response - event["time_sec"]) * 1000, 2),
            selected_response_category=sorted({c["selected_behavior_id"] for c in event.get("commands") or []
                                               if c and c.get("selected_behavior_id")}),
            selected_intensity=[c["intensity"] for c in event.get("commands") or [] if c],
            technical_error_code=";".join(sorted(errors)), audience_decisions=event.get("audiences")))
    write_csv(output, "system_log", ["system_log_id", *KEYS, "opportunity_index", "reaction_opportunity_id",
        "segment_start_sec", "segment_end_sec", "transcript_excerpt", "input_source_type", "input_feature_code",
        "input_feature_value", "trigger_threshold", "content_score", "delivery_score", "voice_feature_summary",
        "head_yaw_deg", "head_pitch_deg", "mapping_rule_id", "mapping_rule_version", "intended_trigger",
        "trigger_timestamp_sec", "decision_mode", "response_presented", "selected_response_category",
        "selected_valence", "selected_intensity", "is_contingent_match", "response_timestamp_sec",
        "response_latency_ms", "technical_error_code", "request_id", "time_sec", "received_sec",
        "poll_to_motion_ms", "audience_decisions", "commands", "framework_version", "animation_set_version",
         "audio_request_id", "audio_evidence_request_ids", "audio_evidence_steps",
         "audio_evidence_missing_steps", "audio_evaluation_link",
              "segment_end_to_motion_ms", "speech_end_to_audio_output_ms", "audio_suppression_reasons"], opportunities)

    opportunity_context = {row["system_log_id"]: row for row in opportunities}
    motion_rows = []
    for event in events["motion_onset"]:
        stop = offsets.get((event["session_id"], event["condition_seq"], event["status"]), {})
        end = stop.get("time_sec")
        log_id = reaction_ids.get(group(event))
        context = opportunity_context.get(log_id, {})
        motion_rows.append(dict(event, agent_response_id=event["status"], system_log_id=log_id,
            response_action_code=event["action_code"], response_category=event["action_code"].partition(".")[0],
            response_intensity=event["intensity"], onset_sec=event["time_sec"], offset_sec=end,
            duration_ms=None if end is None else round(max(0, end - event["time_sec"]) * 1000, 2),
            offset_reason=stop.get("reason"), decision_mode=context.get("decision_mode"),
            opportunity_valence=context.get("selected_valence")))
    write_csv(output, "agent_responses", ["agent_response_id", "system_log_id", *KEYS, "agent_id",
        "response_action_code", "response_category", "response_valence", "response_intensity", "onset_sec",
        "offset_sec", "duration_ms", "animation_set_version", "presentation_success", "technical_error_code",
         "offset_reason", "request_id", "decision_mode", "opportunity_valence", "source"], motion_rows)

    write_csv(output, "audience_audio", KEYS + ["time_sec", "agent_id", "request_id", "action_code", "source",
              "intensity", "requested_duration_sec"],
              events["audio_onset"])

    write_csv(output, "audio_segments", KEYS + ["request_id", "slide_index", "server_slide_index", "segment_start_sec",
         "segment_end_sec", "speech_end_sec", "reason", "step", "received_sec", "speech_metrics", "evaluation", "audiences",
        "missing_inputs", "transcript_excerpt"], audio_rows)
    write_csv(output, "head_direction", KEYS + ["time_sec", "slide_index", "head_yaw_deg", "head_pitch_deg"],
              events["head_direction"])
    write_csv(output, "technical_errors", KEYS + ["event_type", "timestamp_utc", "time_sec",
        "request_id", "agent_id", "action_code", "source", "technical_error_code", "reason",
        "http_status", "startup_phase", "start_attempt", "startup_elapsed_sec", "evc_server_base_url"],
        events["technical_error"] + events["round_start_retry"] +
        [e for e in events["command_dispatch"] if not e["presentation_success"]])
    motions_by_round = defaultdict(list)
    audio_by_round = defaultdict(list)
    spoken_by_round = Counter(group(event)[:2] for event in
                              events["live_reply_audio_onset"] + events["live_clarification_acknowledgment"])
    seats_by_agent = {(event["session_id"], event["condition_seq"], event["agent_id"]): event.get("seat_id")
                      for event in seating}
    for event in motion_rows:
        motions_by_round[group(event)[:2]].append(event)
    for event in events["audio_onset"]:
        audio_by_round[group(event)[:2]].append(event)

    manipulation = []
    for row in round_rows:
        key = row["session_id"], row["condition_seq"]
        motions = motions_by_round[key]
        body = [event for event in motions if event.get("source") == "Body"]
        face = [event for event in motions if event.get("source") == "Face"]
        audio = audio_by_round[key]
        voice = [event for event in audio if is_reaction_voice(event)]
        effects = [event for event in audio if not is_reaction_voice(event)]
        salient = [event for event in body + face if is_salient_motion(event.get("response_action_code") or "")]
        salient_seats = Counter(seats_by_agent.get((*key, event["agent_id"])) or "unknown" for event in salient)
        start = settings[key[0]]
        audio_complete = start.get("log_schema_version", 0) >= 3
        manipulation.append(dict(
            row, opportunities=counts[key], opportunities_with_response=presented_counts[key],
            body_onsets=len(body), body_agents=len({event["agent_id"] for event in body if event.get("agent_id")}),
            body_duration_sec=round(sum(event["offset_sec"] - event["onset_sec"] for event in body
                                        if event["offset_sec"] is not None and event["offset_sec"] >= event["onset_sec"]), 3)
            if all(event["duration_ms"] is not None for event in body) else None,
            body_action_counts=dict(sorted(Counter(event["response_action_code"] for event in body).items())),
            face_onsets=len(face),
            face_action_counts=dict(sorted(Counter(event["response_action_code"] for event in face).items())),
            audience_audio_onsets=len(audio) if audio_complete else None,
            audience_audio_clip_counts=dict(sorted(Counter(event.get("source") or "unknown"
                                                          for event in audio).items())) if audio_complete else None,
            salient_motion_onsets=len(salient),
            salient_motion_seats=len(salient_seats.keys() - {"unknown"}),
            salient_motion_by_seat=dict(sorted(salient_seats.items())),
            reaction_voice_onsets=len(voice) if audio_complete else None,
            effect_onsets=len(effects) if audio_complete else None,
            spoken_reply_onsets=spoken_by_round[key] if audio_complete else None,
            mean_reaction_voice_gain=mean_logged_gain(voice) if audio_complete else None,
            mean_effect_gain=mean_logged_gain(effects) if audio_complete else None,
            control_source=start["source"], response_schedule_version=start.get("response_schedule_version")))
    write_csv(output, "manipulation_summary", KEYS + ["task_duration_sec", "elapsed_sec", "end_reason",
        "opportunities", "opportunities_with_response", *REACTION_MEASURES, *REACTION_COUNTS,
        "control_source", "response_schedule_version", *EXPOSURE_MEASURES, *EXPOSURE_COUNTS], manipulation)
    write_analysis(output, {row["session_id"]: row for row in sessions}, manipulation, audio_rows)
    write_round_quality(output, events, round_rows, audio_rows, motion_starts, offsets)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Research log folder or one session folder")
    parser.add_argument("--out", type=Path, required=True, help="Folder for spreadsheet-ready CSV files")
    parser.add_argument("--session", type=Path, help="Also export this session into its own CSV subfolder")
    parser.add_argument("--include-test", action="store_true",
                        help="Export one explicitly selected 000 session outside the research aggregate")
    args = parser.parse_args()
    if args.include_test and (args.source.resolve().parent.name != "_test" or
                              not (args.source / "events.jsonl").is_file() or args.session is not None):
        parser.error("--include-test requires a single 000 session folder and no --session")
    if args.session is not None:
        session_output = args.session / "CSV"
        with lock_export(session_output):
            export(args.session, session_output)
    with lock_export(args.out):
        export(args.source, args.out, include_test=args.include_test)
