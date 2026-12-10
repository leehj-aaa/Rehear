"""Use sustained changes in presentation delivery for mild audience responses."""

from collections import deque
from statistics import median
import re
from uuid import uuid4

from study_appraisal import constrain_engagement


_FILLED_PAUSE = re.compile(r'(?:아+|어+|으+|음+|흠+|um+|uh+|erm+|hmm+)')
_PREFACE_WORDS = frozenset(('그러니까', '그러면', '그래서', '말하자면', '그', '저',
                            '저는', '제가', '내가', '오늘', '오늘은', '이제', '뭐', '혹시'))
_HESITATION_FRAGMENTS = _PREFACE_WORDS | {'이렇게', '그렇게', '주로', '네', '예', '그게', '그걸'}
_HESITATION_STARTERS = frozenset({'내가', '제가', '그러니까', '말하자면'})
_HESITATION_BRIDGES = frozenset({'네', '예', '그', '저', '이렇게', '그렇게', '주로', '그게', '그걸'})
_MANDARIN_FILLERS = re.compile(r'(?:[嗯呃额唔]+|那个|这个|然后|就是说|就是)+')
_UNFINISHED_OPENING = re.compile(
    r'(?:(?:(?:이야기|얘기|발표|말씀)(?:하|드리))?'
    r'(?:하려고|하려는|려고|려는|고자)(?:하는데|하는(?:것|거|것은|거는|건)?)?'
    r'|하는(?:것은|거는|건)|내용은)'
)


def unfinished_preface(transcript):
    """Fillers and an open introduction with no statement after it."""
    words = re.findall(r'[^\W_]+', (transcript or '').casefold())
    if _MANDARIN_FILLERS.fullmatch(''.join(words)):
        return True
    remaining = ''.join(word for word in words
                        if word not in _PREFACE_WORDS and not _FILLED_PAUSE.fullmatch(word))
    return bool(words) and (not remaining or _UNFINISHED_OPENING.fullmatch(remaining) is not None)


def hesitation_fragment(transcript):
    """Fillers, restarts, or unfinished connective fragments without a substantive word."""
    if '?' in (transcript or '') or '？' in (transcript or ''):
        return False
    words = re.findall(r'[^\W_]+', (transcript or '').casefold())
    if _MANDARIN_FILLERS.fullmatch(''.join(words)):
        return True
    meaningful = [word for word in words if not _FILLED_PAUSE.fullmatch(word)]
    if not words:
        return False
    if not meaningful or (len(meaningful) >= 2 and len(set(meaningful)) == 1):
        return True
    return (all(word in _HESITATION_FRAGMENTS for word in meaningful) and
            (any(word in _HESITATION_STARTERS for word in meaningful) or
             len(meaningful) < len(words) or
             len(words) >= 2 and words[-1] in {'그', '저', '뭐'} or
             bool(re.search(r'…|\.{2,}', transcript))))


def hesitation_only(stt_result):
    if stt_result is None:
        return False
    return hesitation_fragment(stt_result.transcript or ' '.join(word.word for word in stt_result.words))


def hesitation_bridge(transcript):
    """A short acknowledgement or connective keeps an already detected episode open."""
    return (transcript or '').strip().casefold().rstrip('.,…。，').strip() in _HESITATION_BRIDGES | {'对', '是的', '好的'}


class SpeechPace:
    WINDOW_SECONDS = 10.0
    MIN_VOICED_SECONDS = 5.0
    SLOW_MAX = 1.10
    FAST_MIN = 4.05
    FAST_SHORT_VOICED_SECONDS = 1.8
    FAST_ACCELERATION_MIN = 2.8
    FAST_ACCELERATION_RATIO = 1.45
    SLOW_DECELERATION_RATIO = .69
    SLOW_MIN_CHANGE_WPS = .65
    LOW_VOICE_LEVEL_DBFS = -42.0
    LOW_VOICE_MIN_SECONDS = 2.4
    LEVEL_CHANGE_MIN_SECONDS = 1.5
    LEVEL_DROP_DB = 6.0
    LEVEL_RISE_DB = 7.0
    HESITATION_MIN_SECONDS = 5.5
    HESITATION_MAX_GAP = 4.5
    HESITATION_BRIDGE_GAP = 6.5
    DELIVERY_WINDOW_SECONDS = 13.0
    DELIVERY_MAX_SEGMENT_GAP = 7.0
    DELIVERY_MIN_DURATION = 7.5
    DELIVERY_DISENGAGEMENT_SECONDS = 16.0

    def __init__(self):
        self.samples = deque()
        self.delivery_samples = deque()
        self.delivery_since = None
        self.delivery_stage = 0
        self.delivery_strained = False
        self.delivery_first_listener = None
        self.delivery_wps = self.delivery_filler_share = 0.0
        self.low_voice_seconds = 0.0
        self.low_voice_segments = 0
        self.low_voice_end = None
        self.last_audibility_reaction = float('-inf')
        self.voice_levels = deque(maxlen=8)
        self.level_shift = None
        self.shift_seconds = 0.0
        self.shift_segments = 0
        self.shift_responded = False
        self.last_level_reaction = float('-inf')
        self.rate = self.fast_rate = self.slow_rate = None
        self.last_speed_reaction = float('-inf')
        self.last_speed_kind = None
        self.last_acoustic_reaction = float('-inf')
        self.last_acoustic_listener = None
        self.last_reaction = float('-inf')
        self.last_step = -1
        self.filler_count = self.repeated_word_count = self.pause_count = 0
        self.pause_seconds = self.quiet_seconds = self.longest_quiet_seconds = 0.0
        self.continuous_quiet_seconds = 0.0
        self.flat_pitch = deque(maxlen=16)
        self.flat_pitch_seconds = 0.0
        self.last_capture_time = None
        self.hesitation_started_at = None
        self.hesitation_slide = None
        self.hesitation_seconds = 0.0
        self.hesitation_listener = None
        self.hesitation_count = 0
        self.total_hesitation_seconds = self.longest_hesitation_seconds = 0.0

    def observe(self, evidence):
        self.rate = self.fast_rate = self.slow_rate = None
        metrics = evidence.metrics
        now = evidence.context.client_time_s
        self._observe_hesitation(evidence, now)
        self._observe_delivery(evidence, now)
        self._observe_pitch(evidence, now)
        level = getattr(metrics, 'voice_level_dbfs', None)
        self._observe_level_shift(evidence, level, now)
        if (evidence.is_quiet or level is None or level > self.LOW_VOICE_LEVEL_DBFS or
                getattr(metrics, 'separate_response', False)):
            self.low_voice_end, self.low_voice_seconds = None, 0.0
            self.low_voice_segments = 0
        else:
            start = now - metrics.duration_s
            contiguous = self.low_voice_end is not None and start - self.low_voice_end <= 1.25
            voiced = max(0.0, metrics.duration_s - metrics.pause_total_s)
            self.low_voice_seconds = (self.low_voice_seconds + min(voiced, max(0.0, now - self.low_voice_end))
                                      if contiguous else voiced)
            self.low_voice_segments = self.low_voice_segments + 1 if contiguous else 1
            self.low_voice_end = now
        if evidence.is_quiet:
            self.quiet_seconds += metrics.duration_s
            self.continuous_quiet_seconds += metrics.duration_s
            self.longest_quiet_seconds = max(self.longest_quiet_seconds, self.continuous_quiet_seconds)
        else:
            self.continuous_quiet_seconds = 0.0
            self.pause_count += metrics.pause_count
            self.pause_seconds += metrics.pause_total_s
            if metrics.avg_confidence >= .62:
                self.filler_count += metrics.filler_count
                self.repeated_word_count += metrics.repeated_word_count
        voiced = metrics.duration_s - metrics.pause_total_s
        if (evidence.is_quiet or getattr(metrics, 'hesitation_only', False) or getattr(metrics, 'separate_response', False) or
                metrics.word_count == 0 or metrics.avg_confidence < .62 or
                voiced < .45 or (metrics.filler_count + metrics.repeated_word_count) >= metrics.word_count * .5):
            self.samples.clear()
            return
        start = now - metrics.duration_s
        if self.samples and start - self.samples[-1][0] > 2.0:
            self.samples.clear()
        while self.samples and self.samples[0][0] <= now - self.WINDOW_SECONDS:
            self.samples.popleft()
        meaningful_words = max(1, metrics.word_count - metrics.filler_count - metrics.repeated_word_count)
        self.samples.append((now, voiced, meaningful_words))
        duration = sum(sample[1] for sample in self.samples)
        if len(self.samples) >= 2 and duration >= self.MIN_VOICED_SECONDS:
            self.rate = sum(sample[2] for sample in self.samples) / duration
        if len(self.samples) < 2:
            return
        samples = tuple(self.samples)
        first, last = samples[-2:]
        recent_duration = first[1] + last[1]
        if recent_duration < self.FAST_SHORT_VOICED_SECONDS or last[0] - first[0] > 2.8:
            return
        recent = (first[2] + last[2]) / recent_duration
        if min(first[2] / first[1], last[2] / last[1]) < .75 * recent:
            return
        earlier = samples[:-2]
        earlier_duration = sum(sample[1] for sample in earlier)
        baseline = sum(sample[2] for sample in earlier) / earlier_duration if earlier_duration >= 3.5 else None
        if recent >= self.FAST_MIN or (baseline is not None and recent >= self.FAST_ACCELERATION_MIN and
                recent - baseline >= .75 and recent >= baseline * self.FAST_ACCELERATION_RATIO):
            self.fast_rate = recent
        elif (max(first[2] / first[1], last[2] / last[1]) <= recent * 1.28 and
                (recent <= self.SLOW_MAX or baseline is not None and
                 baseline - recent >= self.SLOW_MIN_CHANGE_WPS and recent <= baseline * self.SLOW_DECELERATION_RATIO)):
            self.slow_rate = recent

    def _observe_pitch(self, evidence, now):
        metrics, context = evidence.metrics, evidence.context
        pitch = getattr(metrics, 'pitch_center_st', None)
        spread = getattr(metrics, 'pitch_spread_st', None)
        voiced = max(0., metrics.duration_s - metrics.pause_total_s)
        self.flat_pitch_seconds = 0.
        if (pitch is None or spread is None or spread > 3.8 or voiced < .65 or metrics.word_count < 2 or
                metrics.avg_confidence < .62 or evidence.is_quiet or context.utterance_position == 'slide_transition' or
                any(getattr(metrics, cue, False) for cue in ('hesitation_only', 'separate_response', 'unfinished_preface',
                    'recording_cue', 'proposal_review', 'basis_review', 'critical_issue', 'slide_attention'))):
            self.flat_pitch.clear()
            return
        previous = self.flat_pitch[-1] if self.flat_pitch else None
        if previous and (context.current_slide_index != previous[3] or now - previous[0] - metrics.duration_s > 2.):
            self.flat_pitch.clear()
        while self.flat_pitch and (now - self.flat_pitch[0][0] > 28. or
                                   abs(pitch - self.flat_pitch[0][1]) > 2.8):
            self.flat_pitch.popleft()
        self.flat_pitch.append((now, pitch, min(voiced, max(0., now - previous[0])) if previous else voiced,
                                context.current_slide_index))
        if len(self.flat_pitch) >= 3:
            self.flat_pitch_seconds = sum(item[2] for item in self.flat_pitch)

    def _observe_level_shift(self, evidence, level, now):
        metrics = evidence.metrics
        voiced = max(0.0, metrics.duration_s - metrics.pause_total_s)
        if self.voice_levels and now - self.voice_levels[-1][0] > 6:
            self.voice_levels.clear()
        if (evidence.is_quiet or level is None or metrics.word_count == 0 or
                voiced < .45 or metrics.avg_confidence < .62 or getattr(metrics, 'separate_response', False)):
            self.level_shift = None
            self.shift_seconds = self.shift_segments = 0
            self.shift_responded = False
            return
        levels = [value for _, value in self.voice_levels]
        baseline = median(levels) if len(levels) >= 3 else level
        change = level - baseline
        shift = 'drop' if change <= -self.LEVEL_DROP_DB else 'rise' if change >= self.LEVEL_RISE_DB else None
        if shift != self.level_shift:
            self.level_shift = shift
            self.shift_seconds = self.shift_segments = 0
            self.shift_responded = False
        if shift is None or self.shift_responded:
            self.voice_levels.append((now, level))
        if shift is not None:
            self.shift_seconds += voiced
            self.shift_segments += 1
        self.level_change_db = change

    def level_shift_ready(self, now):
        return (self.level_shift if not self.shift_responded and self.shift_segments >= 2 and
                self.shift_seconds >= self.LEVEL_CHANGE_MIN_SECONDS and now - self.last_level_reaction >= 6.0 else None)

    def _observe_delivery(self, evidence, now):
        # Capture-time gaps contain the pauses between very slowly delivered words.
        # Azure may also return nothing in those gaps, so a single empty capture
        # should not erase the preceding disfluency evidence.
        self.delivery_strained = False
        samples = self.delivery_samples
        if samples and now - samples[-1][1] > self.DELIVERY_MAX_SEGMENT_GAP:
            samples.clear()
            self.delivery_since = None
            self.delivery_stage = 0
        metrics = evidence.metrics
        if evidence.is_quiet or not metrics.word_count or metrics.avg_confidence < .62:
            return
        interruptions = min(metrics.word_count, max(metrics.filler_count, metrics.repeated_word_count))
        samples.append((now - metrics.duration_s, now, metrics.word_count, interruptions))
        while samples[0][1] < now - self.DELIVERY_WINDOW_SECONDS:
            samples.popleft()
        span = now - samples[0][0]
        words = sum(sample[2] for sample in samples)
        fillers = sum(sample[3] for sample in samples)
        meaningful = words - fillers
        self.delivery_wps = meaningful / max(span, .01)
        self.delivery_filler_share = fillers / words
        # Sparse fillers between two short, completed phrases do not establish slow delivery.
        slow = sum(sample[2] > sample[3] for sample in samples) >= 3 and self.delivery_wps <= self.SLOW_MAX
        repeated_fillers = (fillers >= 3 and self.delivery_filler_share >= .30 and
                            sum(sample[3] > 0 for sample in samples) >= 2)
        self.delivery_strained = len(samples) >= 4 and span >= self.DELIVERY_MIN_DURATION and (slow or repeated_fillers)
        if self.delivery_strained and self.delivery_since is None:
            self.delivery_since = samples[0][0]
        elif not self.delivery_strained:
            self.delivery_since = None
            self.delivery_stage = 0

    def delivery_reaction(self, now):
        if not self.delivery_strained or self.delivery_since is None:
            return 0
        if self.delivery_stage == 0 and now - self.last_reaction >= 8.0:
            return 1
        if (self.delivery_stage == 1 and now >= 20.0 and now - self.last_reaction >= 7.0 and
                now - self.delivery_since >= self.DELIVERY_DISENGAGEMENT_SECONDS):
            return 2
        return 0

    def delivery_delta(self, evidence):
        """Correct voiced-word pacing with observed elapsed time and repeated fillers."""
        if not self.delivery_strained:
            return evidence.delta
        measured = max(-1.0, min(-.15, .6 * (self.delivery_wps - self.SLOW_MAX) - .5 * self.delivery_filler_share))
        correction = max(0.0, evidence.metrics.vocal_delivery_score - measured)
        return constrain_engagement(evidence.delta, penalty=.55 * correction,
                                    V=max(-1.0, evidence.delta.V - .225 * correction))

    def _observe_hesitation(self, evidence, now):
        gap = now - self.last_capture_time if self.last_capture_time is not None else float('inf')
        self.last_capture_time = now
        confirmed = getattr(evidence.metrics, 'hesitation_only', False)
        bridged = evidence.is_quiet or getattr(evidence.metrics, 'hesitation_bridge', False)
        slide = getattr(evidence.context, 'current_slide_index', None)
        continuing = (self.hesitation_started_at is not None and slide == self.hesitation_slide and
                      0 <= gap <= (self.HESITATION_BRIDGE_GAP if bridged else self.HESITATION_MAX_GAP))
        if not (confirmed or bridged and continuing):
            self.hesitation_started_at = None
            self.hesitation_seconds = 0.0
            self.hesitation_listener = None
            return
        if not continuing:
            # Word timestamps support the first observation; later capture endpoints
            # include the intervening gaps in the same episode.
            self.hesitation_started_at = now - min(evidence.metrics.duration_s, max(0.0, gap))
            self.hesitation_slide = slide
            self.hesitation_seconds = 0.0
            self.hesitation_listener = None
        previous = self.hesitation_seconds
        self.hesitation_seconds = now - self.hesitation_started_at
        if self.hesitation_seconds >= self.HESITATION_MIN_SECONDS:
            if previous < self.HESITATION_MIN_SECONDS:
                self.hesitation_count += 1
                previous = 0.0
            self.total_hesitation_seconds += self.hesitation_seconds - previous
            self.longest_hesitation_seconds = max(self.longest_hesitation_seconds, self.hesitation_seconds)

    def low_voice_ready(self, now):
        return (self.low_voice_segments >= 2 and self.low_voice_seconds >= self.LOW_VOICE_MIN_SECONDS and
                now - self.last_audibility_reaction >= 18.0)

    def acoustic_cue(self, now):
        if now - self.last_acoustic_reaction < 1.6:
            return None
        if self.low_voice_ready(now):
            return 'low_voice'
        if shift := self.level_shift_ready(now):
            return shift
        kind = 'fast' if self.fast_rate is not None else 'slow' if self.slow_rate is not None else None
        if kind and now - self.last_speed_reaction >= (9.0 if kind == self.last_speed_kind else 2.5):
            return kind
        return None

    def add_reaction(self, scheduler, listener, evidence, now, result, command_type, choice_type, *, acoustic_only=False):
        decision, commands, study_decision = result
        if evidence.step != scheduler.last_publish_step:
            return result
        if self.hesitation_started_at is not None and study_decision.intended_trigger == 'sustained_quiet_check' and commands:
            self.hesitation_listener = listener.agent.agent_id
        hesitating = self.hesitation_seconds >= self.HESITATION_MIN_SECONDS and self.hesitation_listener is None
        cue = None if evidence.is_quiet or hesitating else self.acoustic_cue(now)
        delivery = 0 if cue or self.fast_rate is not None else self.delivery_reaction(now)
        fast, slow = cue == 'fast', cue == 'slow'
        low_voice = cue == 'low_voice'
        shift = cue if cue in ('drop', 'rise') else None
        if acoustic_only and not cue:
            return result
        if (commands or not (cue or hesitating or delivery) or evidence.step <= self.last_step or
                not 0 <= now - evidence.context.client_time_s <= 3.5 or
                (not cue and (now < scheduler.last_evaluation_end or
                              now - scheduler.last_transient < scheduler.TRANSIENT_ROOM_GAP)) or
                listener.action_until > now or (cue and now < listener.last_recovery + scheduler.RECOVERY_DURATION) or
                listener.agent.state.E < (-.24 if cue else -.22 if hesitating else -.2) or
                getattr(evidence.metrics, 'semantic_confusion', False) or
                getattr(evidence.metrics, 'separate_response', False)):
            return result
        disengaging = delivery == 2 and not low_voice and not hesitating
        if disengaging and (self.delivery_wps > self.SLOW_MAX or scheduler._quiet_closed_posture_unavailable(listener) or
                             listener.agent.agent_id == self.delivery_first_listener):
            return result
        slow_disengaging = slow and (listener.agent.state.E <= -.16 or
                                     self.slow_rate <= 1.65 and listener.agent.state.E <= -.05)
        head_check = not disengaging and (low_voice or shift == 'drop' or hesitating or delivery == 1 or fast)
        encouraging = (hesitating and not low_voice and listener.agent.profile.critical_bias <= .34 and
                       listener.agent.state.E >= .12 and listener.agent.state.C >= -.20)
        if disengaging:
            behavior, variation, action, duration = 'EM_07', scheduler.CLOSED_POSTURE, 'body.closed_posture_negative', 3.5
        elif slow_disengaging:
            behavior, variation, action, duration = 'EM_07', 'EM_07.disengaged_negative', 'body.disengaged_negative', 3.5
        elif encouraging:
            behavior, variation, action, duration = 'RX_10', 'RX_10.encouraging_wait', 'body.encouraging_wait', 6.6
        elif (hesitating and not low_voice) or fast:
            behavior, variation, action, duration = 'CT_05', 'CT_05.head_tilt_recheck', 'body.head_tilt_recheck', 2.3
        elif head_check:
            behavior, variation, action, duration = 'AL_02', 'AL_02.slight_head_tilt_check', 'body.slight_head_tilt_check', 1.4
        else:
            behavior, variation, action, duration = 'ACT_05', 'ACT_05.seatadjust', 'body.seat_adjust', 3.0
        cooldown = 'face.voice_emphasis' if shift == 'rise' else variation
        if now - listener.agent.cooldowns.get(cooldown, float('-inf')) < 22.0:
            return result
        command = command_type(agent_id=listener.agent.agent_id, start_time=now, layer='Body',
            action_id=action, duration=duration, sync_group=uuid4(), selected_behavior_id=behavior, selected_variation_id=variation,
            priority=50, blend_mode='override', intensity=.58 if hesitating else .96 if cue else .85)
        commands = [command]
        if low_voice or shift or hesitating and not encouraging:
            direction = 'gaze_head.presenter_eye_contact'
            if hesitating and not low_voice:
                direction = ('gaze_head.attentive_slide_check' if evidence.slide_text.strip()
                             else 'gaze_head.presenter_brief_aversion')
            commands.append(command.model_copy(update={
                'layer': 'GazeHead', 'action_id': direction,
                'duration': 2.65,
            }))
        elif fast and not delivery:
            commands.append(command.model_copy(update={
                'layer': 'GazeHead', 'action_id': ('gaze_head.attentive_slide_check' if evidence.slide_text.strip()
                                                   else 'gaze_head.presenter_eye_contact'), 'duration': 2.2,
            }))
        elif slow and not slow_disengaging:
            commands.append(command.model_copy(update={'layer': 'GazeHead',
                'action_id': 'gaze_head.presenter_brief_aversion', 'duration': 1.9}))
        choice = choice_type(behavior_id=behavior, variation_id=variation, probability=1.0)
        if shift == 'rise':
            commands = commands[1:]
        elif encouraging:
            decision.core_behavior = choice
            listener.action, listener.action_until = behavior, now + command.duration
        elif head_check or disengaging or slow_disengaging:
            decision.core_behavior = choice
        else:
            decision.action_overlay = choice
            listener.action, listener.action_until = behavior, now + command.duration
        decision.no_op_reason = None
        face = ('face.listening_strain' if low_voice or shift == 'drop' or hesitating or fast or delivery == 1 else
                'face.voice_emphasis' if shift == 'rise' else None)
        if encouraging:
            face = None
        elif hesitating and not low_voice and not evidence.slide_text.strip():
            face = 'face.awkward_look_away'
        if face:
            commands.append(command.model_copy(update={'layer': 'Face', 'action_id': face, 'duration': 2.65,
                                                       'priority': 45, 'intensity': .96, 'blend_mode': 'additive'}))
        if low_voice:
            self.last_audibility_reaction = now
            self.low_voice_seconds, self.low_voice_segments = 0.0, 0
            study_decision.input_feature_code = 'voice_level'
            study_decision.intended_trigger = 'sustained_low_voice'
            study_decision.selected_valence = 'neutral'
            study_decision.trigger_threshold.update(voice_level_dbfs=round(evidence.metrics.voice_level_dbfs, 1),
                low_voice_threshold_dbfs=self.LOW_VOICE_LEVEL_DBFS, low_voice_min_seconds=self.LOW_VOICE_MIN_SECONDS)
        elif shift:
            self.shift_responded = True
            self.last_level_reaction = now
            study_decision.input_feature_code = 'voice_level'
            study_decision.intended_trigger = 'voice_level_drop' if shift == 'drop' else 'voice_level_rise'
            study_decision.selected_valence = 'neutral'
            study_decision.trigger_threshold.update(voice_level_dbfs=round(evidence.metrics.voice_level_dbfs, 1),
                                                     voice_level_change_db=round(self.level_change_db, 1))
        elif delivery and not hesitating:
            self.delivery_stage = delivery
            if disengaging:
                scheduler.closed_posture_listeners.add(listener.agent.agent_id)
            else:
                self.delivery_first_listener = listener.agent.agent_id
            study_decision.input_feature_code = 'speech_pace'
            study_decision.intended_trigger = 'sustained_delivery_disengagement' if disengaging else 'sustained_delivery_strain'
            study_decision.selected_valence = 'negative' if disengaging else 'neutral'
            study_decision.trigger_threshold.update(delivery_strain_sec=round(now - self.delivery_since, 2),
                elapsed_speech_wps=round(self.delivery_wps, 2), filler_share=round(self.delivery_filler_share, 2))
        elif hesitating:
            self.hesitation_listener = listener.agent.agent_id
            if evidence.is_quiet and scheduler.quiet_stage == 0:
                scheduler.quiet_stage, scheduler.quiet_check_listener = 1, self.hesitation_listener
            study_decision.input_feature_code = 'speech_hesitation'
            study_decision.intended_trigger = 'sustained_hesitation'
            study_decision.trigger_threshold.update(hesitation_seconds=round(self.hesitation_seconds, 2),
                hesitation_min=self.HESITATION_MIN_SECONDS)
        else:
            study_decision.input_feature_code = 'speech_pace'
            study_decision.intended_trigger = 'sustained_fast_speech' if fast else 'sustained_slow_speech'
            study_decision.selected_valence = 'mild_negative' if slow_disengaging else 'neutral'
            rate = self.fast_rate if fast else self.slow_rate
            study_decision.trigger_threshold.update(speech_pace_wps=round(rate, 2),
                speech_pace_slow_max=self.SLOW_MAX, speech_pace_fast_min=self.FAST_MIN,
                speech_pace_min_voiced_sec=self.FAST_SHORT_VOICED_SECONDS)
            self.last_speed_reaction, self.last_speed_kind = now, cue
        if cue:
            self.last_acoustic_reaction, self.last_acoustic_listener = now, listener.agent.agent_id
        study_decision.mapping_rule_id = [variation if item.layer == 'Body' else item.action_id for item in commands]
        self.last_reaction, self.last_step = now, evidence.step
        scheduler.last_transient = now
        scheduler.last_evaluation_end = max(scheduler.last_evaluation_end, now + max(item.duration for item in commands))
        listener.agent.cooldowns[cooldown] = now
        listener.agent.last_body_command_time = now
        return decision, commands, study_decision

    def delivery_observations(self, *, quiet_capture_enabled):
        values = {'filler_count': self.filler_count, 'repeated_word_count': self.repeated_word_count,
                  'within_speech_pause_count': self.pause_count,
                  'within_speech_pause_seconds': round(self.pause_seconds, 2),
                  'sustained_hesitation_count': self.hesitation_count,
                  'sustained_hesitation_seconds': round(self.total_hesitation_seconds, 2),
                  'longest_sustained_hesitation_seconds': round(self.longest_hesitation_seconds, 2)}
        if quiet_capture_enabled:
            values.update(sustained_silence_seconds=round(self.quiet_seconds, 2),
                          longest_sustained_silence_seconds=round(self.longest_quiet_seconds, 2))
        return values
