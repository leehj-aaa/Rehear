"""PC recording server with Azure speech, live Jev or Qwen, and local study evidence.

Uses unlinked in-memory sessions: no production DB, PIN claims or web report writes.
The Editor loads the presentation through its usual PIN screen, then starts a new
local EVC session. No canned questions or mock providers are installed.
"""
import argparse
from contextlib import asynccontextmanager
from contextvars import ContextVar
from dataclasses import replace
from functools import partial
import hashlib
import importlib
from importlib.util import find_spec
import json
import os
from pathlib import Path
import sys
import types
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
LIVE_REACTION_POLICY_VERSION = 'jev-content-backchannel-v158'
SHARED_POINT_REACTIONS = frozenset((
    'speech_point_approval', 'speech_point_key_understood', 'speech_point_key_follow',
    'support_followup_acknowledged', 'support_followup_doubted', 'critical_content',
    'logical_contradiction', 'deliberate_humor', 'speech_context_expression',
    'reserved_evaluation', 'key_claim', 'key_evidence', 'result',
))
APPROVAL_MOTIONS = ('RX_11.approving_nod', 'RX_12.slide_to_speaker_nod', 'EM_01.soft_approval_nod', 'AL_01.agreement_nod')
PEN_EVIDENCE_REVIEW = 'RX_25.pen_check_look_up'
RECORDING_APPROVAL_MOTIONS = {'ACT_09': 'RX_13.note_nod', 'ACT_01': 'RX_14.typing_nod'}
AUTHORED_APPROVAL_SECONDS = {'RX_11.approving_nod': 4.6, 'RX_12.slide_to_speaker_nod': 5.4,
                             'RX_13.note_nod': 5.6, 'RX_14.typing_nod': 6.0}


def source_revision():
    """Fingerprint code, never credentials. Must match the Unity startup check."""
    folders = ('Server/LocalRecording', 'Builds/ServerReview/sushisite/sushi-fast/odi/EVC')
    paths = sorted(path.relative_to(ROOT).as_posix()
                   for folder in folders for path in (ROOT / folder).rglob('*.py'))
    manifest = ''.join(name + ':' + hashlib.sha256((ROOT / name).read_bytes()).hexdigest() + '\n'
                       for name in paths)
    return hashlib.sha256(manifest.encode('utf-8')).hexdigest()


# Capture once at import. A file edit must never make an old process claim new code.
LOADED_SOURCE_REVISION = source_revision()


def load_settings():
    for path, allowed in (
        (ROOT / 'Server/AzureSpeech/.env', {'AZURE_SPEECH_KEY', 'AZURE_SPEECH_REGION', 'AZURE_STT_MODE'}),
        (Path(__file__).with_name('.env'), {'QWEN_API_KEY', 'QWEN_BASE_URL', 'QWEN_MODEL',
                                            'TYPESAFE_API_KEY', 'REHEAR_LIVE_EVALUATOR', 'REHEAR_JEV_MODEL',
                                            'TYPECAST_API_KEY', 'REHEAR_LIVE_REPLY_MODEL',
                                            'OPENAI_API_KEY', 'REHEAR_REPORT_MODEL'}),
    ):
        if not path.exists():
            continue
        for line in path.read_text(encoding='utf-8-sig').splitlines():
            name, sep, value = line.partition('=')
            if sep and name.strip() in allowed:
                os.environ[name.strip()] = value.strip().strip('"').strip("'")
    missing = [name for name in ('AZURE_SPEECH_KEY', 'AZURE_SPEECH_REGION', 'QWEN_API_KEY', 'QWEN_BASE_URL', 'QWEN_MODEL')
               if not os.environ.get(name, '').strip()]
    if missing:
        raise RuntimeError('Missing local settings: ' + ', '.join(missing))
    from qwen_provider import endpoint
    endpoint()
    os.environ['EVC_STT_PROVIDER'] = 'azure'
    os.environ['EVC_STT_TIMEOUT_S'] = '120'
    os.environ['EVC_LLM_TIMEOUT_S'] = '90'
    os.environ['EVC_QUESTION_TIMEOUT_S'] = '90'
    os.environ['EVC_DEBUG_LOG'] = 'false'
    os.environ['EVC_UPLOAD_DIR'] = str(ROOT / 'Temp/LocalRecording/uploads')
    os.environ['EVC_DEBUG_LOG_DIR'] = str(ROOT / 'Temp/LocalRecording/logs')


def create_app(backend, *, live_evaluator=None):
    load_settings()
    jev_key = os.environ.get('TYPESAFE_API_KEY', '').strip()
    requested_evaluator = live_evaluator or os.environ.get('REHEAR_LIVE_EVALUATOR', '').strip() or 'qwen'
    if requested_evaluator not in ('qwen', 'jev', 'jev-evidence'):
        raise RuntimeError('REHEAR_LIVE_EVALUATOR must be qwen, jev or jev-evidence.')
    evidence_linked = requested_evaluator == 'jev-evidence'
    evaluator = 'jev' if evidence_linked else requested_evaluator
    if evaluator == 'jev' and not jev_key:
        raise RuntimeError('TYPESAFE_API_KEY is required for Jev live evaluation.')
    sys.path.insert(0, str(backend.resolve()))
    database = types.ModuleType('odi.db')

    class NoProductionDatabase:
        def __getattr__(self, name):
            raise RuntimeError('Local recording does not access the production database')

    database.odidb = NoProductionDatabase()
    sys.modules['odi.db'] = database
    from fastapi import FastAPI, File, UploadFile
    from starlette.concurrency import run_in_threadpool
    from tempfile import TemporaryDirectory
    routes = importlib.import_module('odi.EVC.router')
    from odi.EVC import behavior_engine, evaluation, pipeline, reaction_scheduler, state_engine
    from odi.EVC.inputs import extract_slides as extract_uploaded_slides, save_slide_upload
    from odi.EVC.behavior_engine import BOREDOM_ACTIONS, SelectionResult, commit_selection
    from odi.EVC.reaction_scheduler import AudienceReactionScheduler
    from odi.EVC.schema import BehaviorChoice, UnityCommand
    from odi.EVC.command_builder import build_unity_commands, commit_command_times
    from evidence_linked_appraisal import POLICY_VERSION
    from jev_provider import DEFAULT_MODEL, JevEvaluation, RUBRIC_VERSION, transcript_context
    from live_audience_reply import LiveAudienceReply, reply_model, typecast_key
    from live_clarification import install_clarification
    from live_continuer import add_listening_continuer
    from live_contextual_face import add_contextual_face
    from live_thinking import add_thinking_pose
    from listener_state_selection import install as install_listener_state_selection
    from live_appraisal import (ANALYTICAL_BIAS_MIN, CONCRETE_REVIEW_BASES, SCORED_REVIEW_BASES,
                                SCRUTINY_BIAS_MIN, appraisal_stance)
    from live_reserved_evaluation import (APPRAISAL_EYE_CONTACT, BEHAVIOR as RESERVED_EVALUATION,
                                         add_reserved_evaluation, _desk_is_free)
    from live_reengage import add_reengagement
    from live_pace import SpeechPace
    from live_speech_point import (add_speech_point, add_understanding_check, fresh_speech_point,
                                   preferred_comprehension_listener)
    from note_taking import (FOLLOWED_EXPLANATION, PROMPT_RECORDING_CUES, TYPING_ENGAGEMENT_MIN, add_note_taking,
                             install_recording_evidence, preferred_recorder)
    from qwen_provider import (LIVE_EVALUATION_PROMPT, TEMPERATURE, create_client,
                               install, live_evaluation_schema, system_message)
    from segment_transcription import install_segment_transcription
    from speech_language import install_mandarin_metrics
    from slide_context import SlideVisualReader, with_pdf_ocr, with_prepared_pdfs
    from study_finish import install as install_study_reports
    from study_appraisal import (SEGMENT_STATE_VERSION, STUDY_STATE_VERSION, constrain_engagement, install_study_appraisal,
                                 salient_followed_point, supported_evidence)
    from strong_reactions import HESITANT, INTERESTED, StrongReactions

    if evaluator == 'jev' and not all(hasattr(AudienceReactionScheduler, setting) for setting in
            ('ENABLE_COMPREHENSION_NOD_DURING_SPEECH', 'CORE_SYNCHRONIZATION_WINDOW',
             'REQUIRE_SEMANTIC_CONFUSION', 'ENABLE_STAGED_QUIET_REACTIONS', 'ENABLE_CLEAR_SPEECH_BACKCHANNEL')):
        raise RuntimeError('Apply the study Jev nod, live reaction window and sustained quiet patches to the evaluation backend.')

    class LocalAudienceReactionScheduler(AudienceReactionScheduler):
        # Evaluate one listener per local poll. Unity still spaces visible starts.
        STUDY_EVIDENCE_SPACING = 0.10
        WEIGHT_STUDY_EVIDENCE_BY_DURATION = evaluator == 'jev'
        ENABLE_COMPREHENSION_NOD_DURING_SPEECH = evaluator == 'jev'
        # Recorded linked rounds acted on 5.5% of listener turns; these two limits caused 61% of the rest.
        CORE_SYNCHRONIZATION_WINDOW = 2.5 if evaluator == 'jev' else None
        REQUIRE_SEMANTIC_CONFUSION = evaluator == 'jev'
        SEMANTIC_CONFUSION_MIN_ENGAGEMENT = -.24
        ENABLE_STAGED_QUIET_REACTIONS = evaluator == 'jev'
        ENABLE_CLEAR_SPEECH_BACKCHANNEL = evaluator == 'jev'
        CORE_CHANGE_MIN = .05 if evaluator == 'jev' else AudienceReactionScheduler.CORE_CHANGE_MIN
        last_note_time = -1000.0
        last_handwriting_time = float('-inf')
        last_speech_point_step = 0
        last_approval = ''
        last_slide_attention = float('-inf')
        last_slide_attention_step = 0
        speech_slide_reference = None
        # Silence lowers every listener at the same rate: in a silent rehearsal nine of ten took the
        # closed posture within 28 s. A few disengaging reads as a stalled talk, all ten as hostility.
        CLOSED_POSTURE = 'EM_07.closed_posture_negative'
        CLOSED_POSTURE_ROOM_LIMIT = 3
        MID_TALK_QUIET_SECONDS = 7.0
        MID_TALK_QUIET_MAX_ENGAGEMENT = -.14
        MID_TALK_MIN_SPEECH_SECONDS = 8.0
        CRITICAL_LOOK = 'EM_05.cold_monitoring'
        SKEPTICAL_LOOK = 'EM_05.skeptical_monitoring'
        CRITICAL_FOLLOWUP_MAX_AGE = 15.0
        RESERVED_FOLLOWUP_MAX_AGE = 10.0
        APPRAISAL_MIN_VISIBLE_TIME = 1.1
        REAR_CONVERSATION = 'ACT_08.side_conversation'
        REAR_CONVERSATION_QUIET_SECONDS = 14.0
        REAR_CONVERSATION_ENGAGEMENT_MAX = .24

        def _quiet_closed_posture_unavailable(self, listener):
            # Count who closed during this silence, not who the scheduler believes is still closed:
            # Unity's minimum pose hold keeps a listener closed after the scheduler has moved on.
            closed = self.closed_posture_listeners
            return listener.agent.agent_id in closed or len(closed) >= self.CLOSED_POSTURE_ROOM_LIMIT

        def _quiet_reaction(self, listener, evidence, now):
            if self.speech_pace is not None and evidence.is_quiet and (
                    evidence.step != self.last_publish_step or not 0 <= now - evidence.context.client_time_s <= 3.5):
                return None
            reaction = super()._quiet_reaction(listener, evidence, now)
            if (reaction is None and self.speech_pace is not None and evidence.is_quiet and
                    self.latest_evidence_is_quiet and self.quiet_stage == 0 and
                    listener.quiet_seconds >= self.QUIET_CHECK_SECONDS and listener.agent.state.E >= -.22 and
                    listener.action_until <= now and now - self.last_transient >= self.TRANSIENT_ROOM_GAP):
                return 1, 'AL_02', 'AL_02.slight_head_tilt_check'
            if (reaction is None and self.speech_pace is not None and evidence.is_quiet and
                    self.latest_evidence_is_quiet and self.quiet_stage == 1 and
                    self.yawn_speech_seconds >= self.MID_TALK_MIN_SPEECH_SECONDS and
                    listener.quiet_seconds >= self.MID_TALK_QUIET_SECONDS and
                    listener.agent.state.E <= self.MID_TALK_QUIET_MAX_ENGAGEMENT and
                    listener.agent.agent_id != self.quiet_check_listener and
                    listener.action_until <= now and now - self.last_transient >= self.TRANSIENT_ROOM_GAP):
                reaction = (2, 'EM_07', self.CLOSED_POSTURE)
            if (reaction is None and self.speech_pace is not None and evidence.is_quiet and
                    self.latest_evidence_is_quiet and self.quiet_stage >= 2 and listener.quiet_seconds >= 21.0 and
                    listener.agent.state.E <= -.18 and listener.agent.agent_id != self.quiet_check_listener and
                    listener.action_until <= now and now - self.last_transient >= self.TRANSIENT_ROOM_GAP):
                # After the first response to the pause, only sustained disengagement can add a closed posture.
                reaction = (2, 'EM_07', self.CLOSED_POSTURE)
            if reaction and reaction[2] == self.CLOSED_POSTURE and self._quiet_closed_posture_unavailable(listener):
                return None
            return reaction

        def _clarity_recovery(self, listener, previous, evidence, evidence_steps, sensitivity, now):
            if self.speech_pace is not None and (evidence.is_quiet or
                    not getattr(evidence.metrics, 'assessable_speech', False) or
                    getattr(evidence.metrics, 'unfinished_preface', False) or
                    getattr(evidence.metrics, 'hesitation_only', False)):
                return None
            return super()._clarity_recovery(listener, previous, evidence, evidence_steps, sensitivity, now)

        def __init__(self, *args, **kwargs):
            super().__init__(*args, **kwargs)
            self.strong_reactions = StrongReactions()
            self.closed_posture_listeners = set()
            self.last_contextual_face = (0, float('-inf'))
            self.contextual_face_by_listener = {}
            self.last_background_pose = float('-inf')
            self.last_critical_step = 0
            self.last_critical_time = float('-inf')
            self.last_critical_look = None
            self.last_authored_appraisal = float('-inf')
            self.last_confusion_tilt = ''
            self.last_visible_recheck = (float('-inf'), '')
            self.last_scored_approval = (0, float('-inf'))
            self.last_content_reaction = (float('-inf'), None, None)
            self.pending_critical_appraisals = {}
            self.last_appraisal_followup_step = -1
            self.speech_since_quiet = 0.0
            self.yawn_speech_seconds = 0.0
            self.yawned_during_quiet = False
            self.last_quiet_yawn = float('-inf')
            self.yawn_low_energy = {}
            self.last_yawn = float('-inf')
            self.last_yawn_variation = ''
            self.boredom_fidgets = 0
            self.last_fidget = float('-inf')
            self.last_drowsy = float('-inf')
            self.rear_conversation_sent = False
            self.quiet_device_sent = False
            self.last_device_check = {}
            self.low_attention = {}
            self.ordinary_speech = None
            self.ordinary_weak_samples = 0
            self.attention_away_until = {}
            self.last_attention_glance = float('-inf')
            self.last_attention_slide = None
            self.attention_slide_changed_at = float('-inf')
            self.off_task_recent = {}
            self.last_mild_fidget = float('-inf')
            self.last_mild_actor = None
            self.last_mild_variation = ''
            self.last_comprehension_effort = None
            actions = [clip for clip in self.catalog.actions if clip.behavior_id != 'ACT_01']
            self.catalog = self.catalog.model_copy(update={'actions': actions})
            study_reactions = evaluator == 'jev' and len(self.listeners) == 10
            self.speech_pace = SpeechPace() if study_reactions else None
            self.attentive_catalog = self.waiting_catalog = self.speech_point_catalog = self.catalog
            if study_reactions:
                # These baked clips signal understanding or agreement. Accumulated state
                # does not authorize them while the next statement is still unfinished.
                core = [clip for clip in self.catalog.core if clip.behavior_id not in
                        ('AL_01', 'CT_01', 'CT_02', 'CT_03', 'CT_04', 'EM_01')]
                self.attentive_catalog = self.catalog.model_copy(update={
                    'core': core, 'actions': [clip for clip in actions if clip.behavior_id not in ('ACT_02', 'ACT_08')]})
                # Update the appraisal while reserving its motion slot for the fresh point.
                self.speech_point_catalog = self.catalog.model_copy(update={'core': [], 'actions': []})
                # Positive following clips can contain baked nods too. With no current point,
                # only wait or use the dedicated sustained-quiet gestures.
                waiting_core = [clip for clip in core if clip.behavior_id.startswith('BL_') or
                                clip.variation_id in ('AL_02.slight_head_tilt_check', 'EM_07.closed_posture_negative')]
                self.waiting_catalog = self.catalog.model_copy(update={'core': waiting_core, 'actions': []})
                self.hesitation_catalog = self.waiting_catalog.model_copy(
                    update={'core': [clip for clip in waiting_core if clip.behavior_id.startswith('BL_')]})
                self.open_waiting_catalog = self.waiting_catalog.model_copy(
                    update={'core': [clip for clip in waiting_core if clip.variation_id != self.CLOSED_POSTURE]})

        def publish(self, evidence):
            new_evidence = evidence.step > self.last_publish_step
            if new_evidence:
                # A few words inside a long silence do not reopen the room (a rehearsal closed three
                # more listeners after 3 s of speech). Ten seconds of speech start a new episode.
                self.speech_since_quiet = (0.0 if evidence.is_quiet else
                                           self.speech_since_quiet + evidence.metrics.duration_s)
                if self.speech_since_quiet >= 10.0:
                    self.closed_posture_listeners.clear()
                    self.quiet_device_sent = self.rear_conversation_sent = False
            if self.speech_pace is not None and new_evidence:
                if getattr(evidence.metrics, 'comprehension_effort', False):
                    self.last_comprehension_effort = (evidence.step, evidence.context.current_slide_index,
                                                      evidence.context.client_time_s)
                if getattr(evidence.metrics, 'slide_attention', False):
                    self.speech_slide_reference = (evidence.context.current_slide_index, evidence.context.client_time_s)
                elif (self.speech_slide_reference is not None and
                      self.speech_slide_reference[0] != evidence.context.current_slide_index):
                    self.speech_slide_reference = None
                self.speech_pace.observe(evidence)
                slide = evidence.context.current_slide_index
                if self.last_attention_slide is not None and slide != self.last_attention_slide:
                    self.attention_slide_changed_at = evidence.context.client_time_s
                self.last_attention_slide = slide
                if self._yawn_speech_evidence(evidence):
                    self.yawn_speech_seconds += min(5.0, evidence.metrics.duration_s)
                    if self.speech_since_quiet >= 8.0:
                        self.yawned_during_quiet = False
                if self.speech_pace.delivery_strained and self.speech_pace.fast_rate is None:
                    evidence = replace(evidence, delta=self.speech_pace.delivery_delta(evidence))
                evidence = self._limit_ordinary_engagement(evidence)
                checked_by = self.speech_pace.hesitation_listener
                if evidence.is_quiet and checked_by and self.quiet_stage == 0:
                    self.quiet_stage, self.quiet_check_listener = 1, checked_by
                if evidence.clear_speech:
                    evidence = replace(evidence, clear_speech=False)
                point = getattr(evidence.metrics, 'speech_point', '')
                cue = getattr(evidence.metrics, 'recording_cue', '')
                now = max(self.last_time, evidence.context.client_time_s)
                prompt_recording = point == 'recording' and cue in PROMPT_RECORDING_CUES
                explanation_ready = (point == 'understood' and now >= self.last_evaluation_end and
                                     now - self.last_transient >= self.TRANSIENT_ROOM_GAP)
                recorder = None
                if prompt_recording or explanation_ready:
                    recorder = preferred_recorder(self, evidence, now,
                        cue=cue if prompt_recording else FOLLOWED_EXPLANATION)
                    if recorder is not None:
                        first_turn = min(candidate.next_at for candidate in self.listeners.values())
                        recorder.next_at = min(self.last_time, first_turn) - self.STUDY_EVIDENCE_SPACING
            super().publish(evidence)
            if self.speech_pace is not None and new_evidence:
                reviewer = self._preferred_content_listener(evidence)
                delivery = self._preferred_delivery_listener(evidence, now, exclude=reviewer)
                if delivery is not None:
                    first_turn = min(candidate.next_at for candidate in self.listeners.values())
                    delivery.next_at = min(self.last_time, first_turn) - self.STUDY_EVIDENCE_SPACING
                if reviewer is not None:
                    first_turn = min(candidate.next_at for candidate in self.listeners.values())
                    reviewer.next_at = min(self.last_time, first_turn) - self.STUDY_EVIDENCE_SPACING
                if ((point == 'recording' or point == 'understood' and recorder is None) and
                        not getattr(evidence.metrics, 'scored_verdict', '')):
                    follower = preferred_comprehension_listener(self, evidence, now, exclude=(reviewer, delivery))
                    if follower is not None:
                        first_turn = min(candidate.next_at for candidate in self.listeners.values())
                        follower.next_at = min(self.last_time, first_turn) - self.STUDY_EVIDENCE_SPACING

        def _preferred_delivery_listener(self, evidence, now, *, exclude=None):
            if (evidence.is_quiet or evidence.step != self.last_publish_step or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or not self.speech_pace.acoustic_cue(now) or
                    any(getattr(evidence.metrics, tag, False) for tag in ('separate_response', 'semantic_confusion',
                                                                         'hesitation_only', 'logical_contradiction'))):
                return None
            return min((listener for listener in self.listeners.values() if listener is not exclude and listener.pending and
                        listener.action_until <= now and now >= listener.last_recovery + self.RECOVERY_DURATION and
                        listener.agent.state.E >= -.24),
                       key=lambda listener: (listener.agent.agent_id == self.speech_pace.last_acoustic_listener,
                                             listener.agent.last_body_command_time, listener.next_at), default=None)

        def _preferred_content_listener(self, evidence):
            metrics = evidence.metrics
            now = max(self.last_time, evidence.context.client_time_s)
            if (evidence.is_quiet or not getattr(metrics, 'recording_intelligible', False) or
                    getattr(metrics, 'hesitation_only', False) or now - evidence.context.client_time_s > 3.5):
                return None
            if getattr(metrics, 'deliberate_humor', False) and evidence.context.utterance_position == 'utterance_boundary':
                return min(self.listeners.values(), key=lambda m: (-m.agent.state.E, m.next_at), default=None)
            ready = next((m for m in self.listeners.values() if self.strong_reactions.approval_ready(m, evidence, now)), None)
            if ready is not None:
                return ready
            repair = getattr(metrics, 'support_followup_anchor', '') or getattr(metrics, 'challenge_followup_anchor', '')
            if repair:
                for agent_id, appraisal in self.pending_critical_appraisals.items():
                    listener = self.listeners[agent_id]
                    if self._can_acknowledge_appraisal(listener, evidence, now, appraisal):
                        return listener
            if self._pen_comparison_basis(evidence, now):
                writer = min((listener for listener in self.listeners.values()
                              if listener.action == 'ACT_09' and self._can_compare_recording(listener, now)),
                             key=lambda listener: listener.next_at, default=None)
                if writer is not None:
                    return writer
            if self._typing_comparison_basis(evidence, now):
                typist = min((listener for listener in self.listeners.values() if self._can_compare_typing(listener, now)),
                             key=lambda listener: listener.next_at, default=None)
                if typist is not None:
                    return typist
            confused = getattr(metrics, 'semantic_confusion', False) or getattr(metrics, 'logical_contradiction', False)
            effort = getattr(metrics, 'comprehension_effort', False)
            verdict = getattr(metrics, 'scored_verdict', '')
            show_approval = (getattr(metrics, 'positive_appraisal_reliable', True) and
                             (verdict == 'approval' or evidence.context.utterance_position == 'utterance_boundary'
                             and (supported_evidence(metrics) or getattr(metrics, 'design_appraisal', '') == 'good_fit')))
            analytical = verdict == 'doubt' or any(getattr(metrics, field, False) for field in (
                'basis_review', 'proposal_review', 'critical_issue', 'critical_content', 'analytical_review', 'slide_evidence_review'))
            analytical |= getattr(metrics, 'design_appraisal', '') == 'specific_concern'
            weigh_claim = not verdict and getattr(metrics, 'recording_cue', '') in ('key_claim', 'key_evidence', 'result')
            if (not confused and not getattr(metrics, 'separate_response', False) and
                    not verdict and not getattr(metrics, 'critical_issue', False) and
                    (self._references_slide(metrics) or self._references_note(metrics)) and
                    now - self.last_slide_attention >= 9.0):
                recorder = next((listener for listener in sorted(self.listeners.values(), key=lambda item: item.next_at)
                                 if self._can_compare_recording(listener, now) and
                                 (self._references_slide(metrics) or listener.action == 'ACT_09')), None)
                if recorder is not None:
                    return recorder
            if (not (confused or effort or analytical or weigh_claim or show_approval) or
                    (getattr(metrics, 'separate_response', False) and not confused and
                     not getattr(metrics, 'clarification_appraisal', False))):
                return None
            available = (listener for listener in self.listeners.values()
                         if listener.action_until <= now and now >= listener.last_recovery + self.RECOVERY_DURATION
                         and listener.agent.state.E >= self.SEMANTIC_CONFUSION_MIN_ENGAGEMENT
                         and (not (analytical or weigh_claim) or listener.agent.profile.critical_bias >= ANALYTICAL_BIAS_MIN))
            checks_grounds = getattr(metrics, 'basis_review', '') in CONCRETE_REVIEW_BASES
            critical = (getattr(metrics, 'critical_issue', False) or getattr(metrics, 'critical_content', False) or
                        getattr(metrics, 'validation_gap', False))
            return min(available, key=lambda listener: (
                       -listener.agent.state.V if show_approval else 0,
                       show_approval and listener.agent.profile.critical_bias >= SCRUTINY_BIAS_MIN,
                       (checks_grounds or verdict == 'doubt') and listener.agent.profile.critical_bias < SCRUTINY_BIAS_MIN,
                       -listener.agent.profile.critical_bias if critical else 0,
                       listener.agent.last_body_command_time, listener.next_at),
                       default=None)

        def _evaluate(self, listener, now):
            evidence = listener.pending[-1]
            current_action = (listener.action, listener.action_until)
            result = self._evaluate_reaction(listener, now)
            if self.speech_pace is None:
                return result
            if any(command.layer == 'Body' and (command.selected_behavior_id or '').startswith('BL_')
                   for command in result[1]):
                self.last_background_pose = now
            result = self._apply_authored_appraisal(listener, evidence, now, result)
            result = self.strong_reactions.apply(self, listener, evidence, now, result, current_action)
            result = add_contextual_face(self, listener, evidence, now, result)
            return self._pace_content_reactions(evidence, now, result, listener.agent.agent_id)

        def _pace_content_reactions(self, evidence, now, result, listener_id=None):
            decision, commands, trace = result
            if (not commands or evidence.is_quiet or evidence.step != self.last_publish_step or
                    any(command.selected_behavior_id == 'ACT_08' for command in commands)):
                return result
            visible = {}
            for command in commands:
                if (command.layer in ('Body', 'Face') and
                        not (command.selected_behavior_id or '').startswith('BL_')):
                    visible.setdefault(command.agent_id, []).append(command)
            if not visible:
                return result
            metrics = evidence.metrics if trace else None
            shared_point = (evidence.step if trace and trace.intended_trigger in SHARED_POINT_REACTIONS and
                            evidence.step in trace.evidence_steps and
                            (salient_followed_point(metrics) or supported_evidence(metrics) or
                             getattr(metrics, 'design_appraisal', '') in ('good_fit', 'specific_concern') or
                             getattr(metrics, 'scored_verdict', '') in ('approval', 'doubt') or
                             getattr(metrics, 'logical_contradiction', False) or
                             getattr(metrics, 'deliberate_humor', False) or
                             # A verdict held for the sentence end is answered by the room at this later capture.
                             self.strong_reactions.echo_step == evidence.step) else None)
            offsets = {}
            for actor, motions in sorted(visible.items(), key=lambda item: min(c.start_time for c in item[1])):
                requested = min(c.start_time for c in motions)
                last_at, previous_actor, previous_point = self.last_content_reaction
                first_comprehension = (trace is not None and trace.intended_trigger in
                    ('speech_point_key_understood', 'speech_point_understood') and
                    any(c.layer == 'Body' and c.selected_variation_id == 'CT_01.comprehension_nod' for c in motions))
                spacing = (.18 if shared_point is not None and shared_point == previous_point else
                           .26 if first_comprehension else .52)
                start = max(requested, last_at + spacing) if actor != previous_actor else requested
                primary_verdict = (trace is not None and actor == listener_id and trace.intended_trigger in
                                   ('speech_point_approval', 'critical_content', 'logical_contradiction',
                                    'support_followup_acknowledged', 'support_followup_doubted'))
                secondary_appraisal = (actor == listener_id and
                                       any(c.selected_variation_id in (HESITANT, INTERESTED) for c in motions))
                if secondary_appraisal:
                    # This cue is tied to a single point. Do not queue it behind other listeners.
                    start = requested
                elif first_comprehension or primary_verdict:
                    start = min(start, max(requested, now + .28))
                # Keep supporting expressions close to the phrase. Preserve the main body response.
                if start - now > 1.35:
                    if all(c.layer != 'Body' for c in motions):
                        offsets[actor] = None
                        continue
                    start = max(requested, now + 1.35)
                offsets[actor] = start - requested
                if start >= last_at:
                    self.last_content_reaction = start, actor, shared_point
                member = self.listeners[actor]
                for motion in motions:
                    if motion.layer == 'Body' and offsets[actor] > 0:
                        moved = motion.start_time + offsets[actor]
                        member.agent.last_body_command_time = max(member.agent.last_body_command_time, moved)
                        if member.action == motion.selected_behavior_id:
                            member.action_until = max(member.action_until, moved + motion.duration)
                        if actor in self.strong_reactions.busy_bodies:
                            self.strong_reactions.busy_bodies[actor] = max(
                                self.strong_reactions.busy_bodies[actor], moved + motion.duration)
                        if motion.selected_variation_id == 'RX_24.slow_head_shake':
                            self.strong_reactions.last_slow_shake = moved
            paced = [command.model_copy(update={'start_time': command.start_time + offsets[command.agent_id]})
                     if offsets.get(command.agent_id, 0.) else command
                     for command in commands if offsets.get(command.agent_id, 0.) is not None]
            if not paced:
                decision.no_op_reason = 'content_reaction_spacing'
            return decision, paced, trace

        def quiet_state_delta(self, seconds):
            delta = super().quiet_state_delta(seconds)
            return delta.model_copy(update={'V': 0.0}) if self.speech_pace is not None else delta

        def _evaluate_reaction(self, listener, now):
            evidence = listener.pending[-1]
            catalog = self.catalog
            appraisal = self.pending_critical_appraisals.get(listener.agent.agent_id)
            if appraisal and now - appraisal[1] > (
                    self.RESERVED_FOLLOWUP_MAX_AGE + 3.5 if appraisal[3] else self.CRITICAL_FOLLOWUP_MAX_AGE):
                self.pending_critical_appraisals.pop(listener.agent.agent_id)
                appraisal = None
            follows_appraisal = appraisal is not None and self._can_acknowledge_appraisal(listener, evidence, now, appraisal)
            contradiction = self.speech_pace is not None and getattr(evidence.metrics, 'logical_contradiction', False)
            slide_issue = getattr(evidence.metrics, 'slide_confusion', '') if self.speech_pace is not None else ''
            slide_confusion = slide_issue in ('hard_to_read', 'hard_to_follow', 'topic_mismatch')
            concrete_confusion = self.speech_pace is not None and getattr(evidence.metrics, 'semantic_confusion', False)
            delivery_due = (self.speech_pace is not None and
                            (self.speech_pace.delivery_reaction(now) or self.speech_pace.low_voice_ready(now) or
                             self.speech_pace.level_shift_ready(now)) and
                            evidence.step == self.last_publish_step and 0 <= now - evidence.context.client_time_s <= 3.5 and
                            not getattr(evidence.metrics, 'separate_response', False) and
                            not getattr(evidence.metrics, 'semantic_confusion', False))
            content_listener = (self._preferred_content_listener(evidence)
                                if self.speech_pace is not None and evidence.step == self.last_publish_step else None)
            content_turn = listener is content_listener
            delivery_turn = (self.speech_pace is not None and not content_turn and
                             listener is self._preferred_delivery_listener(evidence, now, exclude=content_listener))
            if contradiction or slide_confusion or concrete_confusion or content_turn:
                self.catalog = self.speech_point_catalog
            elif self.speech_pace is not None and (follows_appraisal or getattr(evidence.metrics, 'critical_issue', False) or
                    getattr(evidence.metrics, 'proposal_review', False) or fresh_speech_point(self, evidence, now) or
                    delivery_due or (self.speech_pace.fast_rate is not None and evidence.step == self.last_publish_step)):
                self.catalog = self.speech_point_catalog
            elif self.speech_pace is not None and getattr(evidence.metrics, 'hesitation_only', False):
                self.catalog = self.hesitation_catalog
            elif evidence.is_quiet or not getattr(evidence.metrics, 'assessable_speech', False):
                self.catalog = (self.open_waiting_catalog if self.speech_pace is not None and
                                self._quiet_closed_posture_unavailable(listener) else self.waiting_catalog)
            else:
                self.catalog = self.attentive_catalog
            if self.speech_pace is not None:
                disengaging = self._disengagement_context(evidence, now)
                self.catalog = self.catalog.model_copy(update={
                    'core': [clip for clip in self.catalog.core
                             if not (content_turn or delivery_turn) and (disengaging or clip.behavior_id not in self.DISENGAGEMENT_FAMILIES)
                             and (not clip.behavior_id.startswith('BL_') or now - self.last_background_pose >= 8.0)],
                    'actions': [clip for clip in self.catalog.actions
                                if not (content_turn or delivery_turn) and (disengaging or clip.behavior_id not in self.DISENGAGEMENT_FAMILIES) and
                                (clip.behavior_id != 'ACT_03' or self._device_check_eligible(listener))],
                })
            requires_semantic_confusion = self.REQUIRE_SEMANTIC_CONFUSION
            try:
                if slide_confusion or concrete_confusion:
                    self.REQUIRE_SEMANTIC_CONFUSION = False
                result = super()._evaluate(listener, now)
            finally:
                self.catalog = catalog
                self.REQUIRE_SEMANTIC_CONFUSION = requires_semantic_confusion
            if self.speech_pace is not None and getattr(evidence.metrics, 'deliberate_humor', False):
                return result
            if contradiction:
                return self._add_contradiction_reaction(listener, evidence, now, result)
            if slide_confusion:
                return self._add_slide_confusion(listener, evidence, now, result, slide_issue)
            if concrete_confusion:
                return self._add_concrete_confusion(listener, evidence, now, result)
            if result[2].intended_trigger == 'sustained_quiet_check':
                # The single body command starts the tilt, facial expression and vocal cue together.
                result[1][:] = [command for command in result[1] if command.layer == 'Body']
            if result[2].intended_trigger == 'sustained_quiet_disengagement':
                result[2].trigger_threshold['quiet_evidence_seconds'] = round(listener.quiet_seconds, 2)
                if listener.quiet_seconds < self.QUIET_DISENGAGEMENT_SECONDS:
                    result[2].trigger_threshold['quiet_disengagement_min'] = self.MID_TALK_QUIET_SECONDS
            if self.speech_pace is not None:
                if delivery_turn:
                    delivery = self.speech_pace.add_reaction(self, listener, evidence, now, result,
                                                             UnityCommand, BehaviorChoice, acoustic_only=True)
                    if delivery is not result:
                        return delivery
                if follows_appraisal:
                    followup = self._add_critical_followup(listener, evidence, now, appraisal, result)
                    if followup is not result:
                        return followup
                if (self._can_compare_typing(listener, now) and self._typing_comparison_basis(evidence, now) or
                        listener.action == 'ACT_09' and self._can_compare_recording(listener, now) and
                        self._pen_comparison_basis(evidence, now)):
                    comparison = self._add_slide_attention(listener, evidence, now, result)
                    if comparison is not result:
                        return comparison
                critical = self._add_critical_appraisal(listener, evidence, now, result)
                if critical is not result:
                    return critical
                recognized = self._add_scored_approval(listener, evidence, now, result)
                if recognized is not result:
                    return recognized
                diagnostics = [entry for entry in result[2].mapping_rule_id
                               if entry.startswith('critical_content:blocked:')]
                # Analytically inclined listeners get the first chance to weigh this claim.
                # Other listeners can still take notes or nod to the same evidence.
                reserved = (add_reserved_evaluation(self, listener, evidence, now, result)
                            if listener.agent.profile.critical_bias >= ANALYTICAL_BIAS_MIN else result)
                if reserved is result:
                    if getattr(evidence.metrics, 'comprehension_effort', False):
                        result = add_thinking_pose(self, listener, evidence, now, result)
                    result = self.speech_pace.add_reaction(self, listener, evidence, now, result,
                                                           UnityCommand, BehaviorChoice, acoustic_only=True)
                    # During a confirmed acceleration, leave the first turn available for a listener
                    # checking their understanding before an ordinary acknowledgment takes the room slot.
                    fast_check_pending = (self.speech_pace.acoustic_cue(now) == 'fast' and
                                          self.speech_pace.last_step < evidence.step)
                    if not (fast_check_pending and getattr(evidence.metrics, 'speech_point', '') == 'understood'):
                        checked = add_understanding_check(self, listener, evidence, now, result)
                        result = add_speech_point(self, listener, evidence, now, result) if checked is result else checked
                else:
                    result = reserved
                diagnostics.extend(entry for entry in result[2].mapping_rule_id
                                   if entry.startswith('speech_point_approval:blocked:'))
                if not getattr(evidence.metrics, 'speech_point', ''):
                    result = self.speech_pace.add_reaction(self, listener, evidence, now, result, UnityCommand, BehaviorChoice)
                result = self._add_slide_attention(listener, evidence, now, result)
                result = add_reengagement(self, listener, evidence, now, result)
                # A key claim the listener followed but has not judged yet is weighed (EM_09) before the
                # general thinking pose, which stays for listeners who are still working out what was said.
                result = add_reserved_evaluation(self, listener, evidence, now, result)
                result = add_thinking_pose(self, listener, evidence, now, result)
                result = self._add_mild_disengagement(listener, evidence, now, result)
                result = self._add_attention_glance(listener, evidence, now, result)
                result = add_listening_continuer(self, listener, evidence, now, result)
                result = self._add_rear_conversation(listener, evidence, now, result)
                result = self._add_quiet_device_check(listener, evidence, now, result)
                result = self._map_boredom_yawn(listener, evidence, now, result)
                result = self._map_boredom_drowsy(listener, evidence, now, result)
                if evidence.is_quiet and any(command.selected_variation_id == self.CLOSED_POSTURE for command in result[1]):
                    self.closed_posture_listeners.add(listener.agent.agent_id)
                if any(command.layer == 'Body' and command.selected_behavior_id == 'ACT_03' for command in result[1]):
                    self.last_device_check[listener.agent.agent_id] = now
                rules = result[2].mapping_rule_id
                rules.extend(entry for entry in diagnostics if entry not in rules)
            else:
                result = add_note_taking(self, listener, evidence, now, result, UnityCommand, BehaviorChoice)
            return result

        DISENGAGEMENT_FAMILIES = {
            **{f'DX_{index:02d}': 'off_task' for index in range(1, 7)},
            'ACT_03': 'device_check', 'ACT_04': 'drowsy', 'ACT_12': 'yawn',
            'EM_07': 'withdrawal', 'CT_07': 'withdrawal',
            **{behavior: behavior for behavior in BOREDOM_ACTIONS},
        }

        def _disengagement_context(self, evidence, now):
            if evidence.step != self.last_publish_step or not 0 <= now - evidence.context.client_time_s <= 3.5:
                return False
            if evidence.is_quiet:
                return self.room_quiet_seconds >= self.quiet_disengagement_threshold
            metrics = evidence.metrics
            if self._flat_delivery(evidence):
                return True
            if (not self._yawn_speech_evidence(evidence) or
                    any(getattr(metrics, cue, False) for cue in
                        ('speech_point', 'critical_content', 'logical_contradiction', 'semantic_confusion', 'slide_attention')) or
                    evidence.context.utterance_position == 'slide_transition'):
                return False
            pace = self.speech_pace
            return ((pace.rate is not None and pace.rate <= pace.SLOW_MAX) or
                    (pace.delivery_strained and pace.delivery_wps <= pace.SLOW_MAX))

        @property
        def quiet_disengagement_threshold(self):
            return (self.MID_TALK_QUIET_SECONDS if self.yawn_speech_seconds >= self.MID_TALK_MIN_SPEECH_SECONDS
                    else self.QUIET_DISENGAGEMENT_SECONDS)

        def _flat_delivery(self, evidence):
            return (self.speech_pace is not None and self.speech_pace.flat_pitch_seconds >= 8.0 and
                    self.speech_pace.fast_rate is None and
                    self._ordinary_spoken_passage(evidence, allow_acknowledgment=True))

        def _device_check_eligible(self, listener):
            actor = listener.agent.agent_id
            episode = self.yawn_low_energy.get(actor)
            return (episode is not None and listener.agent.state.E <= self.YAWN_ENGAGEMENT_MAX and
                    episode[2] >= self.BOREDOM_MIN_SAMPLES and episode[1] - episode[0] >= self.BOREDOM_MIN_SECONDS and
                    episode[0] > self.last_device_check.get(actor, float('-inf')))

        def _allow_combined_reaction(self, core, action):
            return (self.speech_pace is None or core.behavior_id not in self.DISENGAGEMENT_FAMILIES or
                    action.behavior_id not in self.DISENGAGEMENT_FAMILIES)

        @staticmethod
        def _record_blocked_reaction(result, trigger, reason):
            trace = result[2]
            trace.mapping_rule_id.append(f'{trigger}:blocked:{reason}')
            return result

        def _verdict_expression(self, body, action, duration=1.4):
            return body.model_copy(update={'layer': 'Face', 'start_time': body.start_time,
                'action_id': action, 'duration': duration, 'sync_group': uuid4(),
                'intensity': .92, 'priority': 65, 'blend_mode': 'additive'})

        def _apply_authored_appraisal(self, listener, evidence, now, result):
            decision, commands, trace = result
            trigger = trace.intended_trigger
            agent = listener.agent
            metrics = evidence.metrics
            effort = (trigger == 'working_through_explanation' and
                      getattr(metrics, 'comprehension_effort', False) and agent.state.C <= -.10)
            strained = (trigger == 'sustained_fast_speech' and agent.state.E >= -.10 and agent.state.C <= -.16)
            clear_difficulty = trigger == 'semantic_confusion' or effort or strained
            evaluative_look = clear_difficulty or trigger in ('logical_contradiction', 'critical_content',
                                                              'support_followup_doubted')
            evaluative_look = evaluative_look and now - self.last_authored_appraisal >= 8.0
            body = next((c for c in commands if c.layer == 'Body' and c.agent_id == agent.agent_id), None)
            recheck = (trigger in ('sustained_fast_speech', 'understanding_check_explanation') and
                       body is not None and body.selected_variation_id == 'CT_05.head_tilt_recheck' and
                       evidence.step == self.last_publish_step and not evidence.is_quiet and
                       0 <= now - evidence.context.client_time_s <= 1.45 and
                       now - self.last_visible_recheck[0] >= 12.)
            if not (recheck or evaluative_look):
                return result
            boundary = evidence.context.utterance_position == 'utterance_boundary'
            face_basis = next((c for c in commands if c.layer == 'Face' and c.agent_id == agent.agent_id), None)
            if body is None and (not clear_difficulty or face_basis is None):
                return result
            template = body if body is not None else face_basis

            used = []
            variation, duration = '', 0.
            if recheck:
                # The scheduler already identified a concrete check. Make that turn legible in VR.
                last_variant = self.last_visible_recheck[1]
                if (trigger == 'understanding_check_explanation' or last_variant == 'RX_15.puzzled_tilt') and (
                        now - evidence.context.client_time_s <= 1.20 and last_variant != HESITANT):
                    variation, duration = HESITANT, 5.8
                else:
                    variation, duration = 'RX_15.puzzled_tilt', 5.0
            elif now - agent.cooldowns.get('authored_appraisal_body', float('-inf')) >= 20.0:
                if trigger in ('logical_contradiction', 'critical_content') and agent.state.E < 0:
                    variation, duration = 'RX_16.double_take', 5.6
                elif (boundary and agent.state.V <= 0 and trigger != 'semantic_confusion' and
                      (getattr(metrics, 'scored_verdict', '') == 'doubt' or
                       getattr(metrics, 'argument_relation', '') == 'unsupported')):
                    variation, duration = 'RX_17.lean_back_doubt', 6.4
                elif (clear_difficulty and (effort or strained or boundary) and agent.state.V > -.12 and
                      (body is None or self.last_confusion_tilt != 'RX_15.puzzled_tilt') and
                      template.selected_variation_id in ('CT_05.head_tilt_recheck', 'CT_05.trying_to_understand')):
                    variation, duration = 'RX_15.puzzled_tilt', 5.0

            if variation:
                behavior, name = variation.split('.', 1)
                replacement = template.model_copy(update={'selected_behavior_id': behavior,
                    'selected_variation_id': variation, 'action_id': 'body.' + name, 'layer': 'Body',
                    'start_time': max(template.start_time, now + .12) if behavior == 'RX_15' else template.start_time,
                    'sync_group': uuid4(),
                    'blend_mode': 'override', 'duration': duration, 'intensity': 1.0 if clear_difficulty else .95})
                if body is None:
                    commands.insert(0, replacement)
                else:
                    commands[commands.index(body)] = replacement
                body = replacement
                decision.core_behavior = BehaviorChoice(behavior_id=behavior, variation_id=variation, probability=1.)
                listener.action, listener.action_until = behavior, body.start_time + duration
                if evaluative_look:
                    agent.cooldowns['authored_appraisal_body'] = now
                if variation in ('RX_15.puzzled_tilt', HESITANT):
                    self.last_visible_recheck = now, variation
                used.append(body)

            if boundary and trigger == 'semantic_confusion' and body is not None:
                self.last_confusion_tilt = body.selected_variation_id

            face_variant, face_action, face_duration = '', '', 0.
            if (evaluative_look and (clear_difficulty or not boundary and
                    (trigger != 'support_followup_doubted' or agent.state.C < .10)) and
                    now - agent.cooldowns.get('FX_14', float('-inf')) >= 20.0):
                face_variant, face_action, face_duration = 'FX_14.puzzled_frown', 'face.puzzled_frown', 3.4
            elif evaluative_look and clear_difficulty and now - agent.cooldowns.get('FX_02', float('-inf')) >= 20.0:
                face_variant, face_action, face_duration = 'FX_02.one_brow_doubt', 'face.questioning_brow', 2.0

            if face_variant:
                face_behavior = face_variant.split('.', 1)[0]
                face = self._verdict_expression(template.model_copy(update={'start_time': now}), face_action, face_duration)
                face = face.model_copy(update={'selected_behavior_id': face_behavior, 'selected_variation_id': face_variant,
                                               'intensity': 1.0 if clear_difficulty else face.intensity})
                prior = next((c for c in commands if c.layer == 'Face' and c.agent_id == agent.agent_id), None)
                if prior is None:
                    commands.append(face)
                else:
                    commands[commands.index(prior)] = face
                agent.cooldowns[face_behavior] = now
                used.append(face)

            if (body is not None and trigger in ('semantic_confusion', 'logical_contradiction') and boundary and
                    not getattr(metrics, 'separate_response', False) and not any(c.selected_behavior_id == 'RX_09' for c in commands)):
                peer = self._neighbor_glance(listener, now, body, puzzled=True)
                if peer is not None:
                    commands.append(peer)
                    used.append(peer)
            if used:
                if evaluative_look:
                    self.last_authored_appraisal = now
                self.last_evaluation_end = max(self.last_evaluation_end,
                    max(c.start_time + c.duration for c in used))
                trace.mapping_rule_id = [c.selected_variation_id for c in commands]
                commit_command_times(agent, [c for c in used if c.agent_id == agent.agent_id])
            return decision, commands, trace

        def _approval_motion(self, agent, choice, context, at):
            duration = AUTHORED_APPROVAL_SECONDS.get(choice.variation_id)
            if duration is not None:
                return [UnityCommand(agent_id=agent.agent_id, start_time=at, layer='Body',
                    action_id='body.' + choice.variation_id.split('.', 1)[1], duration=duration,
                    sync_group=uuid4(), selected_behavior_id=choice.behavior_id,
                    selected_variation_id=choice.variation_id, priority=50, blend_mode='override', intensity=1.)]
            return [c for c in build_unity_commands(agent=agent, core=choice, action=None, catalog=self.catalog,
                    context=context, accepted_time_s=at) if c.layer == 'Body']

        def _add_verdict_peer(self, listener, evidence, now, commands, *, approval):
            if getattr(evidence.metrics, 'recording_cue', '') not in ('key_claim', 'key_evidence', 'result'):
                return
            variation = 'CT_02.understood_but_reserved'
            if approval:
                variation = ('RX_12.slide_to_speaker_nod' if commands[0].selected_variation_id == 'RX_11.approving_nod'
                             else 'RX_11.approving_nod')
            def writing(member):
                return approval and member.action in RECORDING_APPROVAL_MOTIONS and member.action_until > now + 1.3
            def reviewing(member):
                return (approval and member.agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and
                        now - self.contextual_face_by_listener.get(member.agent.agent_id, float('-inf')) >= 7.5)
            peer = min((member for member in self.listeners.values() if member is not listener
                        and (writing(member) or member.action_until <= now) and now >= member.last_recovery + self.RECOVERY_DURATION
                        and member.agent.state.E >= -.18 and member.agent.state.C >= -.20
                        and now - member.agent.cooldowns.get(variation, float('-inf')) >= 23),
                       key=lambda member: (not writing(member), not reviewing(member),
                                           member.agent.last_body_command_time), default=None)
            if peer is None:
                return
            active_recording = writing(peer)
            at = now + .43 + .26 * peer.agent.profile.critical_bias
            if reviewing(peer) and not active_recording:
                # A demanding listener can visibly study the same strong point another listener endorses.
                focus = self._verdict_expression(commands[0], 'face.concentrated_review', 3.5).model_copy(
                    update={'agent_id': peer.agent.agent_id, 'start_time': at})
                commands.append(focus)
                commands.append(focus.model_copy(update={'layer': 'GazeHead', 'duration': 2.7,
                    'action_id': 'gaze_head.appraisal_slide_to_presenter' if self._references_slide(evidence.metrics)
                                 else APPRAISAL_EYE_CONTACT, 'blend_mode': 'override'}))
                peer.agent.cooldowns[variation] = at
                self.last_contextual_face = evidence.step, at
                self.contextual_face_by_listener[peer.agent.agent_id] = at
                return
            selected = RECORDING_APPROVAL_MOTIONS[peer.action] if active_recording else variation
            behavior = BehaviorChoice(behavior_id=selected.split('.')[0], variation_id=selected, probability=1.)
            extra = self._approval_motion(peer.agent, behavior, evidence.context, at)
            if not extra:
                return
            commands.extend(extra)
            if not active_recording:
                peer.action, peer.action_until = behavior.behavior_id, at + extra[0].duration
            peer.agent.cooldowns[variation] = at
            commit_selection(peer.agent, SelectionResult('C', None, behavior, None, None, {}), at)
            commit_command_times(peer.agent, extra)

        def _add_scored_approval(self, listener, evidence, now, result):
            metrics, context = evidence.metrics, evidence.context
            decision, commands, trace = result
            agent = listener.agent
            direct_approval = getattr(metrics, 'scored_verdict', '') == 'approval'
            joined_approval = getattr(metrics, 'approval_from_joined_recognition', False)
            design_fit = getattr(metrics, 'design_appraisal', '') == 'good_fit' and agent.state.V >= .08
            if not (getattr(metrics, 'positive_appraisal_reliable', True) and
                    (direct_approval or context.utterance_position == 'utterance_boundary'
                     and (agent.state.V >= -.12 and supported_evidence(metrics) or design_fit))):
                return result
            step, at = self.last_scored_approval
            max_age = 1.8 if joined_approval else 3.5
            if (commands or evidence.is_quiet or getattr(metrics, 'separate_response', False) or
                    getattr(metrics, 'semantic_confusion', False) or evidence.step != self.last_publish_step or
                    evidence.step <= step or not 0 <= now - context.client_time_s <= max_age or now - at < 8 or now < 12 or
                    listener.action_until > now or now < listener.last_recovery + self.RECOVERY_DURATION or
                    agent.state.E < -.24 or agent.state.C < -.30 or
                    joined_approval and agent.state.V <= max(0., decision.previous_state.V) or
                    now - agent.cooldowns.get('EM_01.scored_approval', float('-inf')) < 18):
                return result
            index = APPROVAL_MOTIONS.index(self.last_approval) + 1 if self.last_approval in APPROVAL_MOTIONS else 0
            variation = APPROVAL_MOTIONS[index % len(APPROVAL_MOTIONS)]
            choice = BehaviorChoice(behavior_id=variation.split('.')[0], variation_id=variation, probability=1.)
            motion = self._approval_motion(agent, choice, context, now)
            if not motion:
                return result
            body = motion[0]
            face = self._verdict_expression(body, 'face.faint_smile', 2.4).model_copy(update={
                'selected_behavior_id': 'FX_06', 'selected_variation_id': 'FX_06.faint_smile'})
            body_lead = .08
            commands = [body.model_copy(update={'start_time': now + body_lead, 'priority': 60}), face]
            if not joined_approval:
                self._add_verdict_peer(listener, evidence, now, commands, approval=True)
            listener.action, listener.action_until = choice.behavior_id, now + body_lead + body.duration
            agent.cooldowns['EM_01.scored_approval'] = now
            commit_selection(agent, SelectionResult('V', 'positive', choice, None, None, {}), now)
            commit_command_times(agent, commands[:2])
            self.last_speech_point_step, self.speech_point_responses = evidence.step, len({c.agent_id for c in commands})
            self.last_approval_step, self.last_approval = evidence.step, variation
            self.last_scored_approval = (evidence.step, now)
            self.last_transient = now
            self.last_evaluation_end = max(self.last_evaluation_end, listener.action_until)
            decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'V', 'positive'
            decision.no_op_reason = None
            trace.input_feature_code, trace.intended_trigger = 'scored_approval', 'speech_point_approval'
            trace.mapping_rule_id = [c.action_id for c in commands]
            trace.selected_valence = 'positive'
            return decision, commands, trace

        def _add_critical_appraisal(self, listener, evidence, now, result):
            decision, commands, trace = result
            agent, context = listener.agent, evidence.context
            state = agent.state
            metrics = evidence.metrics
            stance = appraisal_stance(metrics, agent)
            analytical = agent.profile.critical_bias >= ANALYTICAL_BIAS_MIN
            design_concern = analytical and getattr(metrics, 'design_appraisal', '') == 'specific_concern' and state.V <= -.08
            concrete_issue = getattr(metrics, 'critical_issue', False)
            validation_gap = getattr(metrics, 'validation_gap', False)
            scored_doubt = analytical and getattr(metrics, 'scored_verdict', '') == 'doubt'
            if validation_gap and agent.profile.critical_bias < SCRUTINY_BIAS_MIN and not concrete_issue:
                return result
            if concrete_issue and not analytical:
                return result
            weak_reasoning = (concrete_issue or validation_gap or scored_doubt or design_concern or stance == 'critical' or
                              (stance is None and getattr(metrics, 'critical_content', False)))
            # A prior impression adjusts the listener's standard, but current evidence triggers the objection.
            if not weak_reasoning:
                return result
            deliberate_review = analytical and (concrete_issue or validation_gap or scored_doubt or design_concern or stance == 'critical')
            min_engagement = -.27 if scored_doubt else -.08 if deliberate_review else .02
            min_clarity = -.24 if scored_doubt else -.12 if deliberate_review else -.05
            block = (
                'competing_motion' if commands else
                'ineligible_speech' if (evidence.is_quiet or not getattr(metrics, 'recording_intelligible', False) or
                    (getattr(metrics, 'separate_response', False) and not getattr(metrics, 'clarification_appraisal', False)) or
                    getattr(metrics, 'semantic_confusion', False) or
                    (stance is None and not concrete_issue and getattr(metrics, 'speech_point', '') == 'approval')) else
                'stale_evidence' if evidence.step != self.last_publish_step or
                    not 0 <= now - context.client_time_s <= 3.5 else
                'already_answered' if evidence.step <= self.last_critical_step else
                'utterance_position' if context.utterance_position not in ('during_speech', 'utterance_boundary') else
                'listener_state' if state.E < min_engagement or state.C < min_clarity or
                    (stance is None and not (concrete_issue or validation_gap or scored_doubt) and state.V > 0) else
                'listener_busy' if listener.action_until > now or now < listener.last_recovery + self.RECOVERY_DURATION else
                'room_cooldown' if now - self.last_critical_time < (7.0 if concrete_issue else 9.0) else
                'listener_cooldown' if now - agent.cooldowns.get(self.CRITICAL_LOOK, float('-inf')) < 22.0 else None
            )
            if block:
                return self._record_blocked_reaction(result, 'critical_content', block)

            recording_cue = getattr(metrics, 'recording_cue', '')
            if recording_cue and not deliberate_review:
                decision, commands, trace = add_note_taking(self, listener, evidence, now, result,
                                                            UnityCommand, BehaviorChoice, cue=recording_cue)
            tentative_gap = validation_gap and not concrete_issue and stance != 'critical'
            skeptical = tentative_gap or (weak_reasoning and self.last_critical_look != self.SKEPTICAL_LOOK)
            variation = self.SKEPTICAL_LOOK if skeptical else self.CRITICAL_LOOK
            choice = BehaviorChoice(behavior_id='EM_05', variation_id=variation, probability=1.0)
            if commands:
                recording = commands[0]
                commands = [recording, recording.model_copy(update={
                    'layer': 'Face', 'action_id': 'face.cold_monitoring',
                    'selected_behavior_id': 'EM_05', 'selected_variation_id': self.CRITICAL_LOOK,
                    'blend_mode': 'additive', 'intensity': max(recording.intensity, .90) if deliberate_review else recording.intensity,
                })]
            else:
                commands = [command for command in build_unity_commands(agent=agent, core=choice, action=None,
                    catalog=self.catalog, context=context, accepted_time_s=now) if command.layer == 'Body']
                if not commands:
                    return result
                look = commands[0]
                if deliberate_review:
                    look = look.model_copy(update={'intensity': max(look.intensity, .90)})
                    commands[0] = look
                if deliberate_review:
                    commands[0] = look.model_copy(update={'start_time': now + .10})
                    expression = 'face.mild_doubt' if scored_doubt and not concrete_issue and not skeptical else 'face.questioning_brow'
                    commands.append(self._verdict_expression(look.model_copy(update={'start_time': now}), expression, 2.35))
                commands.append(look.model_copy(update={
                    'layer': 'GazeHead', 'action_id': APPRAISAL_EYE_CONTACT,
                    'duration': min(3.2 if deliberate_review else 1.6, look.duration),
                    'sync_group': uuid4() if deliberate_review else look.sync_group,
                }))
                trace.intended_trigger = 'critical_content'
                commit_command_times(agent, commands)
                if scored_doubt:
                    self._add_verdict_peer(listener, evidence, now, commands, approval=False)
            trace.input_feature_code = 'validation_gap' if tentative_gap else 'critical_content'
            commit_selection(agent, SelectionResult('V', 'negative', choice, None, None, {}), now)
            agent.cooldowns[self.CRITICAL_LOOK] = now
            decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'V', 'negative'
            decision.no_op_reason = None
            listener.last_transient_state = state.model_copy()
            self.last_critical_step, self.last_critical_time = evidence.step, now
            self.last_critical_look = variation
            anchor = getattr(metrics, 'critical_speech_anchor', '')
            if anchor:
                self.pending_critical_appraisals[agent.agent_id] = (evidence.step, now, anchor, False)
            self.last_transient = now
            self.last_evaluation_end = max(self.last_evaluation_end,
                max(command.start_time + command.duration for command in commands))
            trace.mapping_rule_id = [command.selected_variation_id for command in commands]
            trace.selected_valence = 'mild_negative' if tentative_gap else 'critical'
            return decision, commands, trace

        def _can_acknowledge_appraisal(self, listener, evidence, now, appraisal):
            step, at, anchor, from_review = appraisal
            max_age = self.RESERVED_FOLLOWUP_MAX_AGE if from_review else self.CRITICAL_FOLLOWUP_MAX_AGE
            return (bool(anchor) and anchor in (getattr(evidence.metrics, 'support_followup_anchor', ''),
                                                getattr(evidence.metrics, 'challenge_followup_anchor', '')) and
                    step < evidence.step != self.last_appraisal_followup_step and self.APPRAISAL_MIN_VISIBLE_TIME <= now - at <= max_age and
                    (listener.action_until <= now or listener.action == RESERVED_EVALUATION) and
                    now >= listener.last_recovery + self.RECOVERY_DURATION and
                    listener.agent.state.E >= (-.34 if from_review else -.10) and listener.agent.state.C >= -.15)

        def _add_critical_followup(self, listener, evidence, now, appraisal, result):
            earlier_step, _, anchor, from_review = appraisal
            decision, commands, trace = result
            agent = listener.agent
            context = evidence.context
            metrics = evidence.metrics
            doubt = getattr(metrics, 'challenge_followup_anchor', '') == anchor
            recognized = not doubt and (getattr(metrics, 'scored_verdict', '') == 'approval' or
                                        getattr(metrics, 'supported_point', False))
            if (commands or evidence.is_quiet or (from_review and not (recognized or doubt)) or
                    (getattr(metrics, 'separate_response', False) and not (doubt and
                        getattr(metrics, 'clarification_appraisal', False))) or
                    (getattr(metrics, 'critical_content', False) and not doubt) or
                    getattr(metrics, 'semantic_confusion', False) or
                    evidence.step != self.last_publish_step or not 0 <= now - context.client_time_s <= 3.5 or
                    context.utterance_position not in ('during_speech', 'utterance_boundary')):
                return result
            if from_review and recognized:
                approval = APPROVAL_MOTIONS[1 if self._references_slide(metrics) else 0]
                behavior, motion = approval.split('.', 1)
                duration = AUTHORED_APPROVAL_SECONDS[approval]
            else:
                behavior, motion, duration = ('RX_06', 'small_head_shake', 5.) if doubt else ('RX_04', 'tension_release', 5.8)
            choice = BehaviorChoice(behavior_id=behavior, variation_id=f'{behavior}.{motion}', probability=1.0)
            release = UnityCommand(agent_id=agent.agent_id, start_time=now + (.10 if doubt or recognized else .0), layer='Body',
                action_id=f'body.{motion}', selected_behavior_id=choice.behavior_id,
                selected_variation_id=choice.variation_id, sync_group=uuid4(), priority=65, duration=duration,
                intensity=1, blend_mode='override')
            face = 'face.questioning_brow' if doubt else 'face.impressed' if recognized else 'face.review_release'
            expression = self._verdict_expression(release.model_copy(update={'start_time': now}), face, 1.55)
            if from_review and (recognized or doubt and context.utterance_position == 'during_speech'):
                variation = 'FX_11.corner_doubt' if doubt else 'FX_06.faint_smile'
                expression = expression.model_copy(update={'selected_variation_id': variation,
                    'selected_behavior_id': variation.split('.')[0], 'action_id': 'face.' + variation.split('.')[1],
                    'duration': 2.4})
            commands = [release, expression]
            if not doubt:
                commands.append(release.model_copy(update={'layer': 'GazeHead', 'action_id': APPRAISAL_EYE_CONTACT,
                    'duration': 2.15, 'intensity': .85}))
            listener.action, listener.action_until = choice.behavior_id, release.start_time + release.duration
            self.pending_critical_appraisals.pop(agent.agent_id)
            self.last_appraisal_followup_step = evidence.step
            direction = 'negative' if doubt else 'positive' if recognized else None
            axis = 'V' if direction else 'C'
            if doubt:
                self.last_critical_step, self.last_critical_time = evidence.step, now
            commit_selection(agent, SelectionResult(axis, direction, choice, None, None, {}), now)
            decision.core_behavior = choice
            commit_command_times(agent, commands)
            decision.dominant_axis, decision.direction = axis, direction
            decision.no_op_reason = None
            listener.last_transient_state = agent.state.model_copy()
            self.last_transient = now
            self.last_evaluation_end = max(self.last_evaluation_end,
                max(command.start_time + command.duration for command in commands))
            trace.evidence_steps.insert(0, earlier_step)
            trace.input_feature_code = 'critical_followup'
            trace.intended_trigger = 'support_followup_doubted' if doubt else 'support_followup_acknowledged'
            trace.mapping_rule_id = [command.selected_variation_id if command.layer == 'Body' else command.action_id
                                     for command in commands]
            trace.selected_valence = 'mild_negative' if doubt else 'positive' if recognized else 'neutral'
            return decision, commands, trace

        def _add_contradiction_reaction(self, listener, evidence, now, result):
            decision, commands, trace = result
            agent, context = listener.agent, evidence.context
            block = self._confusion_block(listener, evidence, now, commands, max_age=3.5, onset=12.0,
                                          min_clarity=-.25)
            if block:
                return self._record_blocked_reaction(result, 'logical_contradiction', block)
            # The available clips carry the face and body together. A continuing speaker gets
            # a skeptical look; an unresolved contradiction at the boundary gets a restrained objection.
            holds_back = (context.utterance_position == 'during_speech' and
                          not getattr(evidence.metrics, 'separate_response', False))
            variation = ('RX_05.almost_interject' if holds_back else
                         'EM_05.restrained_disagreement' if context.utterance_position == 'utterance_boundary' else
                         'EM_05.skeptical_monitoring')
            last = max(agent.cooldowns.get(f'EM_05.{name}', float('-inf'))
                       for name in ('restrained_disagreement', 'skeptical_monitoring'))
            if now - max(last, agent.cooldowns.get('RX_05.almost_interject', float('-inf'))) < 22:
                return self._record_blocked_reaction(result, 'logical_contradiction', 'listener_cooldown')
            behavior = 'RX_05' if holds_back else 'EM_05'
            choice = BehaviorChoice(behavior_id=behavior, variation_id=variation, probability=1.0)
            if holds_back:
                commands = [UnityCommand(agent_id=agent.agent_id, start_time=now, layer='Body',
                    action_id='body.almost_interject', selected_behavior_id=behavior, selected_variation_id=variation,
                    duration=6.2, sync_group=uuid4(), priority=65, intensity=.88, blend_mode='override')]
                listener.action, listener.action_until = behavior, now + 6.2
            else:
                commands = [command for command in build_unity_commands(
                agent=agent, core=choice, action=None, catalog=self.catalog, context=context, accepted_time_s=now)
                    if command.layer == 'Body']
            if not commands:
                return result
            commit_selection(agent, SelectionResult('V', 'negative', choice, None, None, {}), now)
            commit_command_times(agent, commands)
            decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'V', 'negative'
            decision.no_op_reason = None
            listener.last_transient_state = agent.state.model_copy()
            self.last_confusion_step, self.last_confusion_time = evidence.step, now
            self.last_transient = now
            self.last_evaluation_end = max(self.last_evaluation_end, commands[0].start_time + commands[0].duration)
            trace.input_feature_code = 'logical_contradiction'
            trace.intended_trigger = 'logical_contradiction'
            trace.mapping_rule_id = [variation]
            if not getattr(evidence.metrics, 'separate_response', False) and context.utterance_position != 'utterance_boundary':
                peer = self._neighbor_glance(listener, now, commands[0])
                if peer is not None:
                    commands.append(peer)
                    trace.mapping_rule_id.append(peer.selected_variation_id)
            trace.selected_valence = 'negative'
            return decision, commands, trace

        def _neighbor_glance(self, listener, now, primary, *, puzzled=False):
            pair = [member for member in self.listeners.values() if member.agent.profile.row == 'rear']
            if (len(pair) != 2 or pair[0].agent.profile.seat == pair[1].agent.profile.seat or
                    any(member.action_until > now and member is not listener for member in pair) or
                    not any(member.agent.state.E >= 0 for member in pair)):
                return None
            candidates = [member for member in pair if member is not listener and
                          member.agent.state.C >= -.08 and now >= member.last_recovery + self.RECOVERY_DURATION and
                          now - member.agent.cooldowns.get('neighbor_appraisal', float('-inf')) >= 22.0]
            if not candidates:
                return None
            peer = max(candidates, key=lambda member: member.agent.profile.critical_bias)
            side = 'r' if peer.agent.profile.seat == 'left' else 'l'
            behavior = 'RX_18' if puzzled else 'RX_09'
            variation = f'{behavior}.{"puzzled_neighbor" if puzzled else "neighbor_glance"}_{side}'
            command = primary.model_copy(update={'agent_id': peer.agent.agent_id, 'start_time': now + .45,
                'sync_group': uuid4(), 'action_id': 'body.neighbor_glance', 'selected_behavior_id': behavior,
                'selected_variation_id': variation, 'priority': 48, 'duration': 7.4 if puzzled else 6.4, 'intensity': .72})
            peer.action, peer.action_until = behavior, command.start_time + command.duration
            peer.agent.cooldowns['neighbor_appraisal'] = now
            commit_command_times(peer.agent, [command])
            return command

        def _add_quiet_device_check(self, listener, evidence, now, result):
            decision, commands, trace = result
            agent = listener.agent
            variation = 'ACT_03.device_checking'
            if (commands or self.quiet_device_sent or self.quiet_stage < 2 or not evidence.is_quiet or
                    evidence.step != self.last_publish_step or agent.profile.row == 'rear' or
                    self.yawn_speech_seconds < 8.0 or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or
                    listener.quiet_seconds < self.QUIET_DISENGAGEMENT_SECONDS or
                    listener.action_until > now or agent.state.E > -.20 or
                    agent.agent_id in self.closed_posture_listeners or
                    now - self.last_device_check.get(agent.agent_id, float('-inf')) < 18.0):
                return result
            action = BehaviorChoice(behavior_id='ACT_03', variation_id=variation, probability=1.0)
            commands = [command for command in build_unity_commands(agent=agent, core=None, action=action,
                catalog=self.catalog, context=evidence.context, accepted_time_s=now) if command.layer == 'Body']
            if not commands:
                return result
            listener.action, listener.action_until = action.behavior_id, now + commands[0].duration
            commit_selection(agent, SelectionResult(None, None, None, action, None, {}), now)
            commit_command_times(agent, commands)
            self.quiet_device_sent = True
            decision.action_overlay, decision.no_op_reason = action, None
            trace.input_feature_code = 'sustained_quiet'
            trace.intended_trigger = 'sustained_quiet_device_check'
            trace.selected_valence = 'negative'
            trace.mapping_rule_id = [variation]
            trace.trigger_threshold.update(quiet_evidence_seconds=listener.quiet_seconds)
            return decision, commands, trace

        def _add_rear_conversation(self, listener, evidence, now, result):
            decision, commands, trace = result
            if (commands or self.rear_conversation_sent or listener.agent.profile.row != 'rear'
                    or not evidence.is_quiet or evidence.step != self.last_publish_step
                    or now < 35.0 or self.yawn_speech_seconds < 8.0
                    or self.room_quiet_seconds < self.REAR_CONVERSATION_QUIET_SECONDS
                    or not 0 <= now - evidence.context.client_time_s <= 3.5
                    or now < self.last_evaluation_end + 2.0
                    or now - self.last_salient_action < self.SALIENT_ACTION_ROOM_GAP):
                return result

            pair = [member for member in self.listeners.values() if member.agent.profile.row == 'rear']
            if (len(pair) != 2 or pair[0].agent.profile.seat == pair[1].agent.profile.seat or
                    any(member.action_until > now or now < member.last_recovery + self.RECOVERY_DURATION
                        or member.consumed_step < evidence.step - 1
                        or member.agent.state.E > self.REAR_CONVERSATION_ENGAGEMENT_MAX for member in pair)):
                return result

            action = BehaviorChoice(behavior_id='ACT_08', variation_id=self.REAR_CONVERSATION, probability=1.0)
            paired = [command for member in pair for command in build_unity_commands(
                agent=member.agent, core=None, action=action, catalog=self.catalog,
                context=evidence.context, accepted_time_s=now) if command.layer == 'Body']
            if len(paired) != len(pair) or {command.agent_id for command in paired} != {member.agent.agent_id for member in pair}:
                return result

            group = uuid4()
            for member, command in zip(pair, paired):
                command.sync_group = group
                member.action, member.action_until = action.behavior_id, command.start_time + command.duration
                member.agent.cooldowns[action.variation_id] = now
                commit_command_times(member.agent, [command])
            self.rear_conversation_sent = True
            self.last_salient_action = now
            decision.action_overlay, decision.no_op_reason = action, None
            trace.input_feature_code = 'sustained_quiet'
            trace.intended_trigger = 'sustained_quiet_rear_conversation'
            trace.selected_valence = 'negative'
            trace.mapping_rule_id = [action.variation_id]
            trace.trigger_threshold.update(quiet_evidence_seconds=self.room_quiet_seconds,
                rear_conversation_quiet_min=self.REAR_CONVERSATION_QUIET_SECONDS,
                rear_conversation_engagement_max=self.REAR_CONVERSATION_ENGAGEMENT_MAX)
            return decision, paired, trace

        @staticmethod
        def _references_slide(metrics):
            return getattr(metrics, 'slide_attention', False) or getattr(metrics, 'slide_evidence_review', False)

        @staticmethod
        def _references_note(metrics):
            if (not getattr(metrics, 'recording_intelligible', False) or not getattr(metrics, 'understood_point', False) or
                    any(getattr(metrics, flag, False) for flag in ('hesitation_only', 'semantic_confusion',
                        'critical_issue', 'validation_gap', 'separate_response'))):
                return None
            cue = getattr(metrics, 'recording_cue', '')
            if getattr(metrics, 'supported_point', False) and cue in ('result', 'key_evidence'):
                return 'RX_07.underline', 6.8
            if (not getattr(metrics, 'supported_point', False) and
                    (getattr(metrics, 'argument_relation', '') == 'limited' or
                     getattr(metrics, 'basis_review', '') in CONCRETE_REVIEW_BASES)):
                return 'RX_08.pen_rest_lean_back', 8.4
            if getattr(metrics, 'supported_point', False) or cue in ('definition', 'result', 'key_evidence'):
                return 'RX_01.pen_pause_look', 6.4
            return None

        def _can_compare_recording(self, listener, now):
            action = listener.action
            return (action in ('ACT_01', 'ACT_09') and listener.action_until > now + .8 and
                    now - listener.agent.cooldowns.get(action, now) >= 1.25 and
                    listener.agent.state.E >= .12 and listener.agent.state.C >= -.15 and
                    now >= listener.last_recovery + self.RECOVERY_DURATION)

        def _can_compare_typing(self, listener, now):
            return (listener.action == 'ACT_01' and listener.action_until > now + .8 and
                    now - listener.agent.cooldowns.get('ACT_01', now) >= .75 and
                    listener.agent.state.E >= TYPING_ENGAGEMENT_MIN and listener.agent.state.C >= -.22 and
                    now >= listener.last_recovery + self.RECOVERY_DURATION)

        def _pen_comparison_basis(self, evidence, now):
            metrics = evidence.metrics
            if (evidence.is_quiet or evidence.step != self.last_publish_step or
                    evidence.context.utterance_position not in ('during_speech', 'utterance_boundary') or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or
                    now - self.last_slide_attention < 9.0 or
                    not getattr(metrics, 'recording_intelligible', False) or
                    not getattr(metrics, 'understood_point', False) or
                    getattr(metrics, 'design_appraisal', '') in ('good_fit', 'specific_concern') or
                    any(getattr(metrics, flag, False) for flag in ('supported_point', 'scored_verdict',
                        'critical_issue', 'critical_content', 'validation_gap', 'semantic_confusion',
                        'logical_contradiction', 'separate_response', 'hesitation_only'))):
                return ''
            basis = getattr(metrics, 'basis_review', '')
            return (getattr(metrics, 'recording_slide_basis', '') or
                    ('slide_evidence_review' if getattr(metrics, 'slide_evidence_review', False) else '') or
                    (basis if basis in SCORED_REVIEW_BASES else ''))

        def _typing_comparison_basis(self, evidence, now):
            metrics = evidence.metrics
            if (evidence.is_quiet or evidence.step != self.last_publish_step or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or
                    now - self.last_slide_attention < 9.0 or
                    evidence.context.utterance_position == 'slide_transition' or
                    any(getattr(metrics, flag, False) for flag in ('separate_response', 'semantic_confusion',
                                                                   'logical_contradiction', 'hesitation_only'))):
                return ''
            return (getattr(metrics, 'recording_slide_basis', '') or
                    ('slide_attention' if self._references_slide(metrics) else ''))

        def _add_slide_attention(self, listener, evidence, now, result):
            decision, commands, trace = result
            agent = listener.agent
            slide = self._references_slide(evidence.metrics)
            comparison = self._typing_comparison_basis(evidence, now) if self._can_compare_typing(listener, now) else ''
            check_notes = listener.action == 'ACT_09' and self._references_note(evidence.metrics)
            pen_review = (self._pen_comparison_basis(evidence, now)
                          if listener.action == 'ACT_09' and self._can_compare_recording(listener, now) else '')
            if (commands or not (slide or comparison or check_notes or pen_review) or evidence.is_quiet or
                    evidence.step != self.last_publish_step or evidence.step == self.last_slide_attention_step or
                    now - self.last_slide_attention < 9.0 or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or
                    getattr(evidence.metrics, 'separate_response', False) or
                    (not comparison and (agent.state.E < -.05 or agent.state.C < -.25)) or
                    now < listener.last_recovery + self.RECOVERY_DURATION):
                return result

            if comparison or (listener.action == 'ACT_09' and self._can_compare_recording(listener, now)):
                if comparison:
                    variation, action_id, duration, layer = 'RX_02.typing_compare', 'body.recording_check', 7.6, 'Body'
                elif pen_review:
                    variation, action_id, duration, layer = PEN_EVIDENCE_REVIEW, 'body.recording_check', 7.4, 'Body'
                elif not slide:
                    variation, duration = check_notes
                    action_id, layer = 'body.recording_check', 'Body'
                else:
                    variation = action_id = 'gaze_head.recording_slide_compare'
                    duration, layer = 1.15 + .16 * (sum(agent.agent_id.encode()) % 5), 'GazeHead'
                command = UnityCommand(agent_id=agent.agent_id, start_time=now, layer=layer,
                    action_id=action_id, selected_behavior_id=variation.split('.')[0] if layer == 'Body' else 'AL_02', selected_variation_id=variation,
                    sync_group=uuid4(), priority=75, duration=duration, intensity=1, blend_mode='override')
                # Include time for the head to travel up and back before the hands resume.
                listener.action_until += duration + 1.0
                self.last_slide_attention = now
                self.last_slide_attention_step = evidence.step
                decision.no_op_reason = None
                trace.input_feature_code = comparison or pen_review or ('slide_attention' if slide else 'recording_checks_evidence')
                checks_slide = slide or comparison or (pen_review and getattr(evidence.metrics, 'recording_slide_basis', ''))
                trace.intended_trigger = 'recording_compares_slide' if checks_slide else 'recording_checks_presenter'
                trace.mapping_rule_id = [variation]
                if pen_review:
                    trace.selected_valence = 'reserved'
                if checks_slide:
                    trace.trigger_threshold['evidence_slide_index'] = evidence.context.current_slide_index
                return decision, [command], trace
            if (not slide or listener.action_until > now or
                    any(self._can_compare_recording(candidate, now) for candidate in self.listeners.values())):
                return result
            variation = 'AL_02.attentive_slide_check'
            choice = BehaviorChoice(behavior_id='AL_02', variation_id=variation, probability=1.0)
            commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=self.catalog,
                                            context=evidence.context, accepted_time_s=now)
            for command in commands:
                command.duration = 1.9 + .08 * (sum(agent.agent_id.encode()) % 5)
            listener.action, listener.action_until = 'AL_02', now + max(c.duration for c in commands)
            self.last_slide_attention = now
            self.last_slide_attention_step = evidence.step
            decision.core_behavior = choice
            decision.no_op_reason = None
            trace.input_feature_code = 'slide_attention'
            trace.intended_trigger = 'specific_slide_reference'
            trace.mapping_rule_id = [variation]
            return decision, commands, trace

        def _add_concrete_confusion(self, listener, evidence, now, result):
            decision, commands, trace = result
            block = self._confusion_block(listener, evidence, now, commands, max_age=4.0, onset=12.0, room_gap=9.0)
            if block:
                return self._record_blocked_reaction(result, 'semantic_confusion', block)
            agent, context = listener.agent, evidence.context
            boundary = context.utterance_position == 'utterance_boundary'
            if agent.state.V <= -.12 and agent.state.C <= .05:
                variation = 'CT_06.furrowed_head_tilt' if boundary else 'CT_06.confused_skeptical'
            else:
                variation = ('CT_05.confused_glance' if boundary and agent.state.C <= -.10 and
                             self.last_confusion_tilt == 'CT_05.head_tilt_recheck' else
                             'CT_05.head_tilt_recheck' if boundary else 'CT_05.trying_to_understand')
            if now - agent.cooldowns.get(variation, float('-inf')) < 22.0:
                return self._record_blocked_reaction(result, 'semantic_confusion', 'listener_cooldown')
            choice = BehaviorChoice(behavior_id=variation.split('.')[0], variation_id=variation, probability=1.0)
            commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=self.catalog,
                                            context=context, accepted_time_s=now)
            if not commands:
                return self._record_blocked_reaction(result, 'semantic_confusion', 'missing_clip')
            if variation == 'CT_05.confused_glance':
                # The shared catalog only maps this variation to face and eyes. Use its Unity head/body take.
                gaze = next(command for command in commands if command.layer == 'GazeHead')
                commands.insert(0, gaze.model_copy(update={'layer': 'Body', 'action_id': 'body.confused_glance',
                    'sync_group': uuid4(), 'duration': 2.4, 'intensity': .95}))
            commit_selection(agent, SelectionResult('C', 'negative', choice, None, None, {}), now)
            commit_command_times(agent, commands)
            decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'C', 'negative'
            decision.no_op_reason = None
            listener.last_transient_state = agent.state.model_copy()
            self.last_confusion_step, self.last_confusion_time = evidence.step, now
            self.last_transient = now
            self.last_evaluation_end = max(self.last_evaluation_end, max(c.start_time + c.duration for c in commands))
            trace.input_feature_code = 'semantic_confusion'
            trace.intended_trigger = 'semantic_confusion'
            trace.mapping_rule_id = [variation]
            trace.selected_valence = 'negative'
            return decision, commands, trace

        def _add_slide_confusion(self, listener, evidence, now, result, slide_issue):
            decision, commands, trace = result
            agent = listener.agent
            trigger = 'slide_' + slide_issue
            block = ('unclear_transcript' if not evidence.metrics.recording_intelligible else
                     self._confusion_block(listener, evidence, now, commands, max_age=4.0))
            if block:
                return self._record_blocked_reaction(result, trigger, block)

            variation = 'ACT_11.confused_01' if slide_issue == 'hard_to_read' else 'ACT_11.confused_02'
            if now - agent.cooldowns.get(variation, float('-inf')) < 22.0:
                return self._record_blocked_reaction(result, trigger, 'listener_cooldown')

            # The authored FBX includes the face and head. Full mixer weight preserves its lean and hand pose.
            duration = 179 / 30
            command = UnityCommand(agent_id=agent.agent_id, start_time=now, layer='Body',
                action_id='body.' + variation.split('.')[1], selected_behavior_id='ACT_11',
                selected_variation_id=variation, sync_group=uuid4(), priority=100,
                duration=duration, intensity=1.0, blend_mode='override')
            gaze = command.model_copy(update={'layer': 'GazeHead', 'action_id': 'gaze_head.attentive_slide_check',
                                              'duration': 2.8 if slide_issue == 'hard_to_read' else 2.35})
            decision.action_overlay = BehaviorChoice(behavior_id='ACT_11', variation_id=variation, probability=1.0)
            decision.dominant_axis, decision.direction, decision.no_op_reason = 'C', 'negative', None
            listener.action, listener.action_until = 'ACT_11', now + duration
            listener.last_transient_state = agent.state.model_copy()
            agent.cooldowns[variation] = now
            commit_command_times(agent, [command])
            self.last_confusion_step, self.last_confusion_time = evidence.step, now
            self.last_transient = now
            self.last_evaluation_end = max(self.last_evaluation_end, listener.action_until)
            trace.input_feature_code = 'slide_explanation'
            trace.intended_trigger = trigger
            trace.mapping_rule_id = [variation, gaze.action_id]
            trace.selected_valence = 'negative'
            trace.trigger_threshold['evidence_slide_index'] = evidence.context.current_slide_index
            return decision, [command, gaze], trace

        def _confusion_block(self, listener, evidence, now, commands, *, max_age, onset=0, min_clarity=-1,
                             room_gap=12.0):
            state = listener.agent.state
            return (
                'competing_motion' if commands else
                'quiet' if evidence.is_quiet else
                'stale_evidence' if evidence.step != self.last_publish_step or
                    not 0 <= now - evidence.context.client_time_s <= max_age else
                'opening' if now < onset else
                'already_answered' if evidence.step <= self.last_confusion_step else
                'room_cooldown' if now - self.last_confusion_time < room_gap else
                'listener_state' if state.E < self.SEMANTIC_CONFUSION_MIN_ENGAGEMENT or state.C < min_clarity else
                'listener_busy' if listener.action_until > now or now < listener.last_recovery + self.RECOVERY_DURATION else
                None
            )

        # These catalog IDs are sent directly, so the backend's eight-action pool does not change.
        BOREDOM_FIDGET_CLIPS = (
            ('ACT_05.seatadjust', 'body.seat_adjust', 3.0),
            ('ACT_06.small_stretch', 'body.small_stretch', 3.0),
            ('ACT_07.self_contact', 'body.self_contact', 3.0),
        )
        OFF_TASK_CLIPS = (
            ('DX_01.watch_check', 'body.watch_check', 5.6, 9.0, -.14, False),
            ('DX_02.eye_rub', 'body.eye_rub', 6.4, 12.0, -.16, False),
            ('DX_03.hair_touch', 'body.hair_touch', 5.8, 9.0, -.14, False),
            ('DX_04.cheek_slump', 'body.cheek_slump', 10.0, 22.0, -.27, True),
            # looking at the fingernails is held in front of the body: no free table needed
            ('DX_05.nail_check', 'body.nail_check', 7.6, 15.0, -.19, False),
            ('DX_06.look_around', 'body.look_around', 7.2, 11.0, -.16, False),
        )
        CLEAR_DISENGAGEMENT_CLIPS = frozenset({
            'DX_01.watch_check', 'DX_04.cheek_slump', 'DX_06.look_around',
        })
        DX_CLIP_DIRECTORY = ROOT / 'Assets/06_Animation/Clips'
        MILD_FIDGET_ROOM_GAP = 10.0
        MILD_ENGAGEMENT_MAX = -.14
        MILD_EVIDENCE_SECONDS = 9.0
        LOW_ATTENTION_MAX_GAP = 6.5
        ORDINARY_ENGAGEMENT_MAX = .08
        PHONE_EVIDENCE_SECONDS = 18.0
        YAWN_ROOM_GAP = 55.0
        YAWN_MIN_SECONDS = 16.0
        YAWN_MAX_EVIDENCE_GAP = 7.0
        YAWN_ENGAGEMENT_MAX = -.28
        YAWN_VARIATIONS = ('ACT_12.yawn_01', 'ACT_12.yawn_02')

        @staticmethod
        def _yawn_speech_evidence(evidence):
            metrics = evidence.metrics
            return (not evidence.is_quiet and metrics.word_count > 0 and metrics.avg_confidence >= .55
                    and not getattr(metrics, 'hesitation_only', False)
                    and not getattr(metrics, 'unfinished_preface', False)
                    and not getattr(metrics, 'separate_response', False))

        @staticmethod
        def _ordinary_spoken_passage(evidence, *, allow_acknowledgment=False):
            metrics = evidence.metrics
            return (not evidence.is_quiet and evidence.context.utterance_position != 'slide_transition' and
                    (allow_acknowledgment or getattr(metrics, 'speech_point', '') != 'understood') and
                    not any(getattr(metrics, signal, False) for signal in (
                        'recording_cue', 'supported_point', 'critical_content', 'critical_issue', 'proposal_review', 'basis_review',
                        'logical_contradiction', 'semantic_confusion', 'slide_attention', 'hesitation_only',
                        'unfinished_preface', 'separate_response')))

        def _track_low_attention(self, listener, evidence):
            actor = listener.agent.agent_id
            now = evidence.context.client_time_s
            episode = self.low_attention.get(actor)
            if (listener.agent.state.E > self.MILD_ENGAGEMENT_MAX or
                    not self._ordinary_spoken_passage(evidence, allow_acknowledgment=True) or
                    self.speech_pace.fast_rate is not None):
                self.low_attention.pop(actor, None)
                return
            if episode is not None and now - episode[1] > self.LOW_ATTENTION_MAX_GAP:
                self.low_attention.pop(actor, None)
                episode = None
            # Following one sentence does not reset an otherwise low-engagement episode.
            if getattr(evidence.metrics, 'speech_point', '') == 'understood':
                return
            metrics = evidence.metrics
            if metrics.avg_confidence < .62 or metrics.word_count < 2:
                return
            start, _, samples = episode or (now - min(metrics.duration_s, 1.5), now, 0)
            self.low_attention[actor] = start, now, samples + 1

        def _limit_ordinary_engagement(self, evidence):
            """Routine delivery should only modestly lift interest after a sustained ordinary passage."""
            context, metrics = evidence.context, evidence.metrics
            now, slide = context.client_time_s, context.current_slide_index
            flat_delivery = self._flat_delivery(evidence)
            if flat_delivery:
                evidence = replace(evidence, delta=constrain_engagement(evidence.delta, ceiling=-.12))
            if (not self._ordinary_spoken_passage(evidence, allow_acknowledgment=True) or
                    self.speech_pace.fast_rate is not None):
                self.ordinary_speech = None
                self.ordinary_weak_samples = 0
                return evidence
            start, last, count, previous_slide = self.ordinary_speech or (now, now, 0, slide)
            if previous_slide != slide or now - last > self.LOW_ATTENTION_MAX_GAP:
                self.ordinary_speech = None
                self.ordinary_weak_samples = 0
                start, count = now, 0
            if metrics.word_count < 2 or metrics.avg_confidence < .62:
                return evidence
            self.ordinary_speech = start, now, count + 1, slide
            delivery_engagement = getattr(evidence.delta, 'delivery_engagement', evidence.delta.E)
            if flat_delivery or delivery_engagement < 0.:
                self.ordinary_weak_samples += 1
            if count < 3 or now - start < self.MILD_EVIDENCE_SECONDS:
                return evidence
            # Capping positive input still lets the interest prior pull E upward.
            # Only sustained, weakly engaging delivery can exert downward pressure.
            weak_delivery = self.ordinary_weak_samples >= 3 and self.ordinary_weak_samples / (count + 1) >= .20
            ceiling = -.16 if weak_delivery and now - start >= 12.0 else self.ORDINARY_ENGAGEMENT_MAX
            return replace(evidence, delta=constrain_engagement(evidence.delta, ceiling=ceiling))

        def _add_attention_glance(self, listener, evidence, now, result):
            from uuid import uuid4

            _, commands, trace = result
            agent = listener.agent
            actor = agent.agent_id
            stamp = evidence.context.client_time_s
            if (evidence.step != self.last_publish_step or not 0 <= now - stamp <= 3.5 or
                    any(command.layer == 'GazeHead' for command in commands) or listener.action_until > now):
                return result
            interest = agent.profile.topic_interest
            if interest is None:
                return result
            metrics = evidence.metrics
            slide_changed = 0 <= now - self.attention_slide_changed_at <= 3.5
            important = any(getattr(metrics, signal, False) for signal in
                            ('key_claim', 'supported_point', 'recording_cue', 'slide_attention', 'critical_content'))
            away_until = self.attention_away_until.get(actor)
            if away_until is not None and ((slide_changed and now <= away_until + 4.0) or
                    ((salient_followed_point(metrics) or supported_evidence(metrics)) and now <= away_until + 18.0)):
                action = ('gaze_head.attention_slide_refocus' if slide_changed else
                          'gaze_head.presenter_attention_return')
                duration = 1.7
                reason = 'slide_refocus' if slide_changed else 'important_content_refocus'
                self.attention_away_until.pop(actor)
            else:
                routine = self.ordinary_speech
                if (routine is None or important or slide_changed or
                        not self._ordinary_spoken_passage(evidence, allow_acknowledgment=True) or
                        now - self.last_attention_glance < 3.0 or
                        now - agent.cooldowns.get('attention_glance', float('-inf')) < 24.0):
                    return result
                start, last, samples, slide = routine
                baseline = interest - .50
                weak_passage_seconds = 6.5 + 13.0 * interest
                if (slide != evidence.context.current_slide_index or now - last > 3.5 or samples < 4 or
                        last - start < weak_passage_seconds or
                        agent.state.E > min(.16, max(-.12, baseline - .04)) or self.ordinary_weak_samples < 3):
                    return result
                duration = 1.35 + 1.15 * (1.0 - interest) + .65 * listener.choice_rng.random()
                action = 'gaze_head.presenter_attention_drift'
                reason = 'sustained_low_attention_gaze'
                self.attention_away_until[actor] = now + duration
                self.last_attention_glance = now
                agent.cooldowns['attention_glance'] = now
            commands.append(UnityCommand(agent_id=actor, start_time=now, layer='GazeHead',
                action_id=action, duration=duration, sync_group=uuid4(),
                selected_behavior_id='context_gaze', selected_variation_id=action,
                priority=50, blend_mode='override', intensity=1.0))
            if len(commands) == 1:
                trace.intended_trigger = reason
            trace.trigger_threshold['evidence_slide_index'] = evidence.context.current_slide_index
            trace.mapping_rule_id.append(action)
            return result

        def _add_mild_disengagement(self, listener, evidence, now, result):
            _, commands, _ = result
            agent = listener.agent
            actor = agent.agent_id
            episode = self.low_attention.get(actor)
            if (commands or episode is None or not self._ordinary_spoken_passage(evidence) or
                    evidence.step != self.last_publish_step or self.speech_pace.fast_rate is not None or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or now - episode[1] > 3.5 or
                    episode[2] < 4 or episode[1] - episode[0] < self.MILD_EVIDENCE_SECONDS or
                    listener.action_until > now or now < listener.last_recovery + self.RECOVERY_DURATION or
                    now < self.last_evaluation_end or now - self.last_mild_fidget < self.MILD_FIDGET_ROOM_GAP or
                    now - self.last_salient_action < self.SALIENT_ACTION_ROOM_GAP or
                    now - agent.cooldowns.get('mild_disengagement', float('-inf')) < 24.0):
                return result

            if actor == self.last_mild_actor and any(
                other is not listener and other.action_until <= now and
                (candidate := self.low_attention.get(other.agent.agent_id)) is not None and
                candidate[2] >= 4 and candidate[1] - candidate[0] >= self.MILD_EVIDENCE_SECONDS and
                now - candidate[1] <= 3.5 and
                now - other.agent.cooldowns.get('mild_disengagement', float('-inf')) >= 24.0
                for other in self.listeners.values()
            ):
                return result
            sustained = episode[1] - episode[0]
            clips = list(self.BOREDOM_FIDGET_CLIPS)
            for variation, action, duration, seconds, engagement, needs_table in self.OFF_TASK_CLIPS:
                if (sustained >= seconds and agent.state.E <= engagement and
                        (not needs_table or agent.profile.row != 'rear' and _desk_is_free(self, agent)) and
                        self._off_task_assets_available(variation)):
                    clips.append((variation, action, duration))
            phone = 'ACT_03.device_checking'
            if (agent.state.E <= -.23 and episode[2] >= 6 and sustained >= self.PHONE_EVIDENCE_SECONDS and
                    episode[0] > self.last_device_check.get(actor, float('-inf')) and
                    now - max(self.last_device_check.values(), default=float('-inf')) >= 34):
                clips.append((phone, 'body.device_check', 3.6))
            clips = [clip for clip in clips if clip[0] != self.last_mild_variation]
            clip = min(clips, key=lambda candidate: (
                max(agent.cooldowns.get(candidate[0], -1000.0), self.off_task_recent.get(candidate[0], -1000.0)),
                sustained < 12.0 or candidate[0] not in self.CLEAR_DISENGAGEMENT_CLIPS,
                listener.choice_rng.random() - (.42 if candidate[0].startswith('DX_') else 0)))
            self.off_task_recent[clip[0]] = now
            self.last_mild_fidget, self.last_mild_actor, self.last_mild_variation = now, actor, clip[0]
            agent.cooldowns['mild_disengagement'] = now
            return self._first_boredom_fidget(listener, now, result, clip=clip, mild=True)

        @classmethod
        def _off_task_assets_available(cls, variation):
            stem = variation.replace('.', '_')
            return all((cls.DX_CLIP_DIRECTORY / folder / f'{stem}_{gender}.fbx').is_file()
                       for gender, folder in (('F', 'Female'), ('M', 'Male')))

        def _update_boredom_evidence(self, listener, evidence):
            super()._update_boredom_evidence(listener, evidence)
            if self.speech_pace is None:
                return
            agent = listener.agent
            interest = agent.profile.topic_interest
            now = evidence.context.client_time_s
            if (not evidence.is_quiet and interest is not None and
                    (salient_followed_point(evidence.metrics) or supported_evidence(evidence.metrics))):
                baseline = interest - .50
                last_drift = max(agent.cooldowns.get('attention_glance', float('-inf')),
                                 agent.cooldowns.get('mild_disengagement', float('-inf')))
                recently_drifted = 0 <= now - last_drift <= 30.0
                last_recovery = agent.cooldowns.get('grounded_attention_recovery', float('-inf'))
                if recently_drifted and agent.state.E <= baseline + .10 and now - last_recovery >= 5.0:
                    target = min(1.0, baseline + .55)
                    gain = .18 + .10 * interest
                    agent.state = agent.state.model_copy(update={'E': agent.state.E + gain * (target - agent.state.E)})
                    agent.cooldowns['grounded_attention_recovery'] = now
            self._track_low_attention(listener, evidence)
            actor = agent.agent_id
            start, last, samples = self.yawn_low_energy.get(actor, (now, now, 0))
            grounded = not evidence.is_quiet and self._disengagement_context(evidence, now)
            if not grounded or agent.state.E > self.YAWN_ENGAGEMENT_MAX or now - last > self.YAWN_MAX_EVIDENCE_GAP:
                self.yawn_low_energy.pop(actor, None)
                start, last, samples = now, now, 0
            if grounded and agent.state.E <= self.YAWN_ENGAGEMENT_MAX:
                self.yawn_low_energy[actor] = start, now, samples + 1

        def _map_boredom_yawn(self, listener, evidence, now, result):
            decision, commands, trace = result
            actor = listener.agent.agent_id
            action = decision.action_overlay
            replacing = action is not None and action.behavior_id in BOREDOM_ACTIONS and bool(commands) and all(
                command.selected_behavior_id == action.behavior_id for command in commands)
            quiet = evidence.is_quiet and listener.quiet_seconds >= 24.0
            replacing_idle = all(command.selected_behavior_id in ('BL_01', 'BL_03') for command in commands)
            # Boredom escalates in order: someone shifts or fidgets first, a yawn comes after that, and only
            # if it still goes on does one listener nod off (_map_boredom_drowsy). During speech the first
            # sign therefore stays the ordinary gesture.
            if ((not quiet and (now < 45.0 or self.yawn_speech_seconds < 8.0)) or
                    (evidence.is_quiet and self.yawned_during_quiet) or
                    (quiet and actor in self.closed_posture_listeners) or
                    now - self.last_yawn < self.YAWN_ROOM_GAP or evidence.step != self.last_publish_step or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or
                    (commands and not (replacing or replacing_idle)) or getattr(evidence.metrics, 'separate_response', False) or
                    getattr(evidence.metrics, 'semantic_confusion', False) or
                    getattr(evidence.metrics, 'slide_attention', False) or
                    evidence.context.utterance_position == 'slide_transition' or
                    now < self.last_evaluation_end or now < listener.last_recovery + self.RECOVERY_DURATION):
                return result

            start, last, samples = self.yawn_low_energy.get(actor, (now, now, 0))
            low_seconds = last - start
            sustained = samples >= 4 and low_seconds >= self.YAWN_MIN_SECONDS
            if (listener.agent.state.E > self.YAWN_ENGAGEMENT_MAX or
                    not (quiet or sustained and self._disengagement_context(evidence, now))):
                return result
            if not replacing and (listener.action_until > now or
                    now - self.last_salient_action < self.SALIENT_ACTION_ROOM_GAP or
                    (not sustained and now - self.last_boredom < self.BOREDOM_ROOM_GAP)):
                return result

            if not evidence.is_quiet and self._boredom_fidgets(now) == 0:
                # Everything that would justify a yawn is here, but the room has shown no boredom yet:
                # the first step is an ordinary gesture. The base scheduler only fidgets when the talk is
                # also unclear, so a clear but dull talk gets its first fidget here.
                return result if replacing else self._first_boredom_fidget(listener, now, result)

            choices = [variation for variation in self.YAWN_VARIATIONS if variation != self.last_yawn_variation]
            variation = listener.choice_rng.choice(choices)
            duration = 179 / 30
            yawn = UnityCommand(agent_id=actor, start_time=now, layer='Body', action_id='body.yawn',
                duration=duration, sync_group=uuid4(), selected_behavior_id='ACT_12',
                selected_variation_id=variation, priority=50, blend_mode='override', intensity=1.0)
            decision.action_overlay = BehaviorChoice(behavior_id='ACT_12', variation_id=variation, probability=1.0)
            decision.no_op_reason = None
            listener.action, listener.action_until = 'ACT_12', now + duration
            if evidence.is_quiet:
                self.yawned_during_quiet = True
                self.last_quiet_yawn = now
            self.last_yawn = self.last_boredom = self.last_salient_action = now
            self.last_yawn_variation = variation
            listener.agent.cooldowns['ACT_12'] = now
            listener.agent.last_body_command_time = now
            trace.input_feature_code = ('prolonged_silence' if quiet else
                                        'flat_pitch_delivery' if self._flat_delivery(evidence) else 'sustained_boredom')
            trace.intended_trigger = 'sustained_boredom_yawn'
            trace.selected_valence = 'negative'
            trace.mapping_rule_id = [variation]
            trace.trigger_threshold.update(yawn_engagement_max=self.YAWN_ENGAGEMENT_MAX,
                yawn_low_energy_sec=round(low_seconds, 2), yawn_quiet_sec=round(listener.quiet_seconds, 2))
            return decision, [yawn], trace

        # A drowsy nod requires sustained evidence after the room has already shown milder signs.
        BOREDOM_LAPSE = 75.0             # this long without a fidget or yawn: the room recovered, start over
        DROWSY_OPENING = 75.0            # Unity refuses it before 45 s; a yawn (from 45 s) has to come first
        DROWSY_AFTER_YAWN = 20.0
        DROWSY_LOW_ENERGY_SECONDS = 30.0
        DROWSY_DURATION = 4.5            # the drop and startle take 2 s, then the listener is briefly awake

        def _boredom_fidgets(self, now):
            if self.boredom_fidgets and now - max(self.last_fidget, self.last_yawn) > self.BOREDOM_LAPSE:
                self.boredom_fidgets = 0
            return self.boredom_fidgets

        def _first_boredom_fidget(self, listener, now, result, *, clip=None, mild=False):
            decision, _, trace = result
            actor = listener.agent.agent_id
            if clip is None:
                clip = min(self.BOREDOM_FIDGET_CLIPS, key=lambda option: (
                    listener.agent.cooldowns.get(option[0], float('-inf')), listener.choice_rng.random()))
            variation, action, duration = clip
            behavior = variation.split('.')[0]
            fidget = UnityCommand(agent_id=actor, start_time=now, layer='Body', action_id=action,
                duration=duration, sync_group=uuid4(), selected_behavior_id=behavior,
                selected_variation_id=variation, priority=50, blend_mode='override', intensity=.85)
            decision.action_overlay = BehaviorChoice(behavior_id=behavior, variation_id=variation, probability=1.0)
            decision.no_op_reason = None
            listener.action, listener.action_until = behavior, now + duration
            self.boredom_fidgets, self.last_fidget, self.last_boredom = max(1, self.boredom_fidgets), now, now
            if mild:
                self.last_salient_action = now
            listener.agent.cooldowns[variation] = now
            listener.agent.last_body_command_time = now
            trace.input_feature_code = 'sustained_low_engagement' if mild else 'sustained_boredom'
            trace.intended_trigger = 'sustained_low_engagement_fidget' if mild else 'sustained_boredom_fidget'
            trace.selected_valence = 'neutral' if mild else 'negative'
            trace.mapping_rule_id = [variation]
            return decision, [fidget], trace

        def _map_boredom_drowsy(self, listener, evidence, now, result):
            decision, commands, trace = result
            actor = listener.agent.agent_id
            action = decision.action_overlay
            fidget = action is not None and action.behavior_id in BOREDOM_ACTIONS and bool(commands) and all(
                command.selected_behavior_id == action.behavior_id for command in commands)
            start, last, samples = self.yawn_low_energy.get(actor, (now, now, 0))
            quiet_drowsy = (evidence.is_quiet and now >= 45.0 and listener.quiet_seconds >= 40.0 and
                            actor not in self.closed_posture_listeners and
                            self.last_quiet_yawn >= now - self.room_quiet_seconds and now - self.last_quiet_yawn >= 14.0)
            speech_drowsy = (not evidence.is_quiet and now >= self.DROWSY_OPENING and
                             self.DROWSY_AFTER_YAWN <= now - self.last_yawn <= self.BOREDOM_LAPSE and
                             samples >= 6 and last - start >= self.DROWSY_LOW_ENERGY_SECONDS)
            replacing_idle = (quiet_drowsy or self._flat_delivery(evidence)) and all(
                command.selected_behavior_id in ('BL_01', 'BL_03') for command in commands)
            if (self.last_yawn <= self.last_drowsy or not (quiet_drowsy or speech_drowsy) or
                    evidence.step != self.last_publish_step or
                    not 0 <= now - evidence.context.client_time_s <= 3.5 or
                    (commands and not (fidget or replacing_idle)) or not self._disengagement_context(evidence, now) or
                    listener.agent.state.E > self.YAWN_ENGAGEMENT_MAX or
                    now < self.last_evaluation_end or now < listener.last_recovery + self.RECOVERY_DURATION or
                    (not fidget and (listener.action_until > now or
                                     now - self.last_salient_action < self.SALIENT_ACTION_ROOM_GAP))):
                if fidget:                                   # an ordinary boredom gesture goes out: the first step
                    self.boredom_fidgets = self._boredom_fidgets(now) + 1
                    self.last_fidget = now
                return result

            variation = 'ACT_04.drowsy_nod'
            nod = UnityCommand(agent_id=actor, start_time=now, layer='Body', action_id='body.drowsy_nod',
                duration=self.DROWSY_DURATION, sync_group=uuid4(), selected_behavior_id='ACT_04',
                selected_variation_id=variation, priority=50, blend_mode='override', intensity=1.0)
            decision.action_overlay = BehaviorChoice(behavior_id='ACT_04', variation_id=variation, probability=1.0)
            decision.no_op_reason = None
            listener.action, listener.action_until = 'ACT_04', now + self.DROWSY_DURATION
            self.last_drowsy = now
            self.last_boredom = self.last_salient_action = now
            listener.agent.cooldowns['ACT_04'] = now
            listener.agent.last_body_command_time = now
            trace.input_feature_code = ('prolonged_silence' if quiet_drowsy else
                                        'flat_pitch_delivery' if self._flat_delivery(evidence) else 'sustained_boredom')
            trace.intended_trigger = 'sustained_boredom_drowsy'
            trace.selected_valence = 'negative'
            trace.mapping_rule_id = [variation]
            trace.trigger_threshold.update(drowsy_low_energy_sec=round(last - start, 2),
                drowsy_after_yawn_sec=round(now - self.last_yawn, 2),
                drowsy_quiet_sec=round(listener.quiet_seconds, 2))
            return decision, [nod], trace

    # Reply preparation owns app-specific context. Unwrap it before switching evaluation policies in-process.
    if getattr(pipeline.evaluate_presentation_segment, '_live_reply_prep', False):
        pipeline.evaluate_presentation_segment = pipeline.evaluate_presentation_segment.__wrapped__
    install_mandarin_metrics(evaluation, transcript_context)
    slide_visuals = SlideVisualReader()
    install_recording_evidence(pipeline, use_scored_points=evaluator == 'jev', slide_visuals=slide_visuals)
    install_study_appraisal(pipeline, reaction_scheduler, state_engine, enabled=evaluator == 'jev')
    install_listener_state_selection(behavior_engine, reaction_scheduler)
    pipeline.AudienceReactionScheduler = LocalAudienceReactionScheduler
    # The loopback study server accepts full-size decks using the same streamed file validation.
    routes.save_slide_upload = partial(save_slide_upload, max_bytes=float('inf'))
    extract_slides = with_prepared_pdfs(with_pdf_ocr(extract_uploaded_slides))
    slide_preparation = ContextVar('rehear_slide_preparation', default=None)

    def extract_study_slides(path):
        slides = extract_slides(path)
        preparation = slide_preparation.get()
        if preparation is not None and slides and path.suffix.lower() == '.pdf':
            preparation['first_slide'] = slides[0]
            for slide in slides:
                observations = getattr(slide, 'layout_observations', {})
                featured = observations.get('image_led_visual') or observations.get('result_callout')
                preparation['flags'].append(('1' if featured or observations.get('prominent_figure') else '0',
                                             '1' if featured else '0'))
        return slides

    routes.extract_slides = extract_study_slides
    streaming_available = find_spec('wsproto') is not None
    live_schema = live_evaluation_schema()
    jev_model = os.environ.get('REHEAR_JEV_MODEL', '').strip() or DEFAULT_MODEL
    configured_voice_key = typecast_key()
    if configured_voice_key:
        os.environ['TYPECAST_API_KEY'] = configured_voice_key
    voice_key = configured_voice_key if evaluator == 'jev' else ''
    live_reply = LiveAudienceReply(voice_key, ROOT / 'Library/RehearLiveReply')

    @asynccontextmanager
    async def lifespan(app):
        with create_client() as client, slide_visuals.connection(client):
            evaluation_factory = (partial(JevEvaluation, client, jev_key, jev_model, evidence_linked=evidence_linked)
                                  if evaluator == 'jev' else None)
            install(routes, client, live_schema, evaluation_factory=evaluation_factory)
            app.state.evaluator_client = client if evaluator == 'jev' else None
            study_reports.recover()
            async with live_reply.connection():
                try:
                    yield
                finally:
                    await study_reports.close()

    app = FastAPI(title='Rehear Local Recording', docs_url=None, redoc_url=None, lifespan=lifespan)
    app.include_router(routes.router, prefix='/odi')
    install_segment_transcription(app, routes, live_reply=live_reply if voice_key else None,
                                  use_transcript_context=evaluator == 'jev', slide_visuals=slide_visuals)
    if voice_key:
        live_reply.install(app, routes)
        install_clarification(app, routes, live_reply)
    study_reports = install_study_reports(app, routes, ROOT / '사용자 로그')

    settings = json.dumps({
        'llm_provider': requested_evaluator,
        'llm_model_id': jev_model if evaluator == 'jev' else os.environ.get('QWEN_MODEL', '').strip(),
        'evaluation_prompt_version': (f'{RUBRIC_VERSION}-{POLICY_VERSION}' if evidence_linked else
                                      RUBRIC_VERSION) if evaluator == 'jev' else hashlib.sha256(
            system_message(live_schema, LIVE_EVALUATION_PROMPT).encode('utf-8')).hexdigest(),
        'temperature': '' if evaluator == 'jev' else str(TEMPERATURE),
            'evc_state_version': STUDY_STATE_VERSION if evaluator == 'jev' else SEGMENT_STATE_VERSION,
        'reaction_policy_version': LIVE_REACTION_POLICY_VERSION if evaluator == 'jev' else 'note-taking-boredom-v3',
        'speech_provider': 'azure',
        'live_audience_reply': bool(voice_key),
        'live_reply_model_id': reply_model() if voice_key else '',
        'azure_region': os.environ.get('AZURE_SPEECH_REGION', '').strip(),
        'speech_config_version': ('streaming-v1' if streaming_available else
                                  os.environ.get('AZURE_STT_MODE', 'continuous').strip().lower()),
    }, ensure_ascii=True, separators=(',', ':'))

    @app.middleware('http')
    async def attach_study_settings(request, call_next):
        if request.method != 'POST' or request.url.path != '/odi/xreal_rehear/evc/smart-start':
            return await call_next(request)
        preparation = {'first_slide': None, 'flags': []}
        token = slide_preparation.set(preparation)
        try:
            response = await call_next(request)
        finally:
            slide_preparation.reset(token)
        if response.status_code == 200:
            slide_visuals.read(preparation['first_slide'])
            warm_client = getattr(request.app.state, 'evaluator_client', None)
            if warm_client is not None and getattr(request.app.state, 'warm_up_evaluator', False):
                # A round's first captures follow within seconds and took 2-5 s to evaluate from cold.
                # Wake the judge now, off the request path. Only the real server sets the switch.
                from asyncio import get_running_loop
                from jev_provider import warm_up
                get_running_loop().run_in_executor(None, warm_up, warm_client, jev_key, jev_model)
            response.headers['X-Rehear-Study-Settings'] = settings
            if preparation['flags']:
                figures, image_led = zip(*preparation['flags'])
                response.headers['X-Rehear-Visual-Slides'] = ''.join(figures)
                response.headers['X-Rehear-Image-Led-Slides'] = ''.join(image_led)
            response.headers['X-Rehear-Prepare-Transcription'] = '1'
            if streaming_available:
                response.headers['X-Rehear-Stream-Transcription'] = '1'
        return response

    @app.post('/odi/xreal_rehear/evc/prepare-study-slides')
    async def prepare_study_slides(slide_file: UploadFile = File(...)):
        try:
            with TemporaryDirectory(prefix='rehear-slide-prep-') as folder:
                stored = await routes.save_slide_upload(slide_file, Path(folder))
                if stored.suffix.lower() != '.pdf':
                    raise ValueError('Expected a study PDF')
                slides = await run_in_threadpool(extract_slides, stored)
                return {'slide_count': len(slides)}
        except Exception as error:
            raise routes._http_error(error) from error

    @app.get('/health')
    async def health():
        return {'service': 'rehear-local-recording', 'ready': True,
                'source_revision': LOADED_SOURCE_REVISION,
                'slide_upload_unlimited': getattr(routes.save_slide_upload, 'keywords', {}).get('max_bytes') == float('inf'),
                'process_id': os.getpid(), 'script_path': str(Path(__file__).resolve()),
                'speech': 'azure', 'evaluation': requested_evaluator, 'questions': 'qwen', 'mock': False,
                'stream_transcription': streaming_available,
                'live_audience_reply': bool(voice_key),
                'web_report_saved': False}

    return app


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--check', action='store_true')
    parser.add_argument('--live-evaluator', choices=('qwen', 'jev', 'jev-evidence'))
    parser.add_argument('--backend', type=Path,
                        default=ROOT / 'Builds/ServerReview/sushisite/sushi-fast')
    args = parser.parse_args()
    try:
        app = create_app(args.backend, live_evaluator=args.live_evaluator)
        if args.check:
            print('PASS: real local EVC routes loaded; credentials present (values hidden).')
            return
        import uvicorn
        app.state.warm_up_evaluator = True
        print('Local recording: http://127.0.0.1:8093; Azure speech and local study evaluation.', flush=True)
        uvicorn.run(app, host='127.0.0.1', port=8093, access_log=False, log_level='warning',
                    ws='wsproto' if find_spec('wsproto') else 'none', ws_max_size=128 * 1024)
    except RuntimeError as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)


if __name__ == '__main__':
    main()
