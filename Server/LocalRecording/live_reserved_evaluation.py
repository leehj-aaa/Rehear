"""Reserved evaluation (EM_09): a listener visibly weighs a claim before taking a side.

Where it sits in the model
--------------------------
Evaluative Monitoring covers positive evaluation, negative evaluation and evaluation held in reserve. The clip
pool had clips only for the first two (V high: EM_01/02/04, V low: EM_05/07), so a listener who had followed a
central claim but had not yet judged it could only nod, take a note or sit still. EM_09 is the missing pattern:

    Jev marks a completed point that calls for judgement (key claim, key evidence, result)
        support is persuasive  -> V rises  -> positive evaluative monitoring (approval, EM_01)
        support is weak        -> V falls  -> negative evaluative monitoring (critical look, EM_05)
        neither, and this listener's V is in the reserved band -> EM_09: weighing it

State gate, in the model's own levels: E mid or high, V mid (reserved), C mid or high. A listener who has not
followed the point (C low) works on understanding it instead (CT_05, live_thinking).

Which posture
-------------
All eight clips keep a neutral, serious face; they differ in how the body shows the weighing.
  - direction inside the reserved band: V leaning negative -> distancing postures, leaning positive -> approaching
    postures, near zero -> neutral ones (the model's approach / avoidance cue for evaluative monitoring)
  - expressivity: E mid -> the low-amplitude postures, E high -> the full ones
  - utterance position: at a boundary the short "having heard that" postures come first, during speech the held ones
  - desk: resting the chin on clasped hands needs a free table in front of the listener
  - no repeat of the listener's or the room's previous posture
"""
from uuid import uuid4

from odi.EVC.behavior_engine import SelectionResult, classify_level, commit_selection
from odi.EVC.schema import BehaviorChoice, UnityCommand

from live_appraisal import (ANALYTICAL_BIAS_MIN, CONCRETE_REVIEW_BASES, SCRUTINY_BIAS_MIN, appraisal_stance,
                            listener_appraisal, open_proposal_review)
from live_thinking import KEY_POINT_CUES
from note_taking import NOTEBOOK_RATIO


BEHAVIOR = 'EM_09'
FOLDED_ARMS_REVIEW = 'folded_arms_review'
COMPACT_FOLDED_REVIEW = 'folded_arms_review_compact'
APPRAISAL_EYE_CONTACT = 'gaze_head.appraisal_presenter_eye_contact'
# The model's level bounds (behavior_engine.classify_level): low <= -0.34, high >= 0.34, mid in between.
LEVEL_LOW_MAX, LEVEL_HIGH_MIN = -.34, .34
TRIGGER = 'reserved_evaluation'
# Authored one-shot durations and, for the folded posture, the timed hold including its entry.
CLIP_SECONDS = {
    'evaluating_cheek': 8.6, 'chin_stroke': 9.0, 'finger_to_lips': 8.2, 'chin_on_clasped_hands': 9.0,
    'lean_back_weigh': 9.0, 'lean_in_clasped': 8.6, 'still_scrutiny': 8.0, 'hmm_tilt': 8.2,
    FOLDED_ARMS_REVIEW: 7.2, COMPACT_FOLDED_REVIEW: 6.6,
}
# direction inside the reserved band (thresholds on V)
LEAN_BAND = .10
DISTANCING = ('lean_back_weigh', 'hmm_tilt', 'still_scrutiny')
NEUTRAL = ('evaluating_cheek', 'chin_stroke', 'finger_to_lips', 'still_scrutiny')
APPROACHING = ('lean_in_clasped', 'chin_on_clasped_hands', 'chin_stroke')
HAND_TO_FACE = frozenset(('evaluating_cheek', 'chin_stroke', 'finger_to_lips', 'chin_on_clasped_hands'))
# low-amplitude postures for a listener whose engagement is only mid
LIGHT = frozenset(('still_scrutiny', 'hmm_tilt', 'finger_to_lips', 'chin_stroke'))
# short reactions that read best right after the point is completed; the others are held while speech goes on
AT_BOUNDARY = frozenset(('chin_stroke', 'finger_to_lips', 'hmm_tilt', 'lean_back_weigh'))
NEEDS_FREE_DESK = frozenset(('chin_on_clasped_hands',))

OPENING = 15.0              # no weighing before the talk has had time to make a point
SUBSTANTIVE_OPENING = 8.0   # a concrete comparison or rationale can arrive during the introduction
MAX_AGE = 3.5               # the posture has to start while the point is still the latest thing said
ROOM_GAP = 14.0             # between two points the room weighs
LISTENER_GAP = 40.0
KEY_ROOM_GAP = 8.0
KEY_LISTENER_GAP = 25.0
LISTENERS_PER_POINT = 2     # a second listener may join the same point, with a different posture
JOIN_GAP = .9
DISTINCT_REVIEW_GAP = 2.8
STEADY_REVIEW_BIAS = .58
FOCUSED_REVIEW_ENGAGEMENT = .15
PROPOSAL_EXPRESSIONS = {
    'implementation': ('face.proposal_scrutiny', 4.2, 2.5),
    'rationale': ('face.proposal_rationale', 3.8, 2.35),
    'expected_effect': ('face.proposal_effect', 3.65, 2.35),
}
PROPOSAL_POSTURES = {
    'rationale': ('chin_stroke', 'evaluating_cheek', 'lean_back_weigh'),
    'expected_effect': ('lean_in_clasped', 'hmm_tilt', 'finger_to_lips'),
}


def _variation(name):
    return f'{BEHAVIOR}.{name}'


def _desk_is_free(scheduler, agent):
    """No laptop and no notebook in front of this listener (same assignment rule as note_taking)."""
    if agent.profile.has_laptop:
        return False
    listeners = scheduler.listeners.values() if isinstance(scheduler.listeners, dict) else scheduler.listeners
    count = round(len(scheduler.listeners) * NOTEBOOK_RATIO)
    notebook_ids = sorted(item.agent.agent_id for item in listeners if not item.agent.profile.has_laptop)[:count]
    return agent.agent_id not in notebook_ids


def posture_candidates(scheduler, listener, context, appraisal=None):
    """(direction, ordered candidate names) for this listener's state; the first tier is preferred."""
    agent = listener.agent
    state = agent.state
    valence = state.V if appraisal is None else appraisal
    if valence < -LEAN_BAND:
        direction, names = 'distancing', DISTANCING
    elif valence > LEAN_BAND:
        direction, names = 'approaching', APPROACHING
    else:
        direction, names = 'neutral', NEUTRAL
    names = [name for name in names if name not in NEEDS_FREE_DESK or _desk_is_free(scheduler, agent)]
    recent = getattr(scheduler, 'reserved_by_listener', {}).get(agent.agent_id, '')
    previous = getattr(scheduler, 'last_reserved_variation', '')
    fresh = [name for name in names if _variation(name) not in (recent, previous)] or names
    if any(item.partition('.')[2] in HAND_TO_FACE for item in (recent, previous)):
        fresh = [name for name in fresh if name not in HAND_TO_FACE] or fresh
    uses = getattr(scheduler, 'reserved_posture_counts', {})
    if fresh:
        least_used = min(uses.get(name, 0) for name in fresh)
        fresh = [name for name in fresh if uses.get(name, 0) == least_used]
    if classify_level(state.E) != 'high':
        light = [name for name in fresh if name in LIGHT]
        fresh = light or fresh
    boundary = context.utterance_position == 'utterance_boundary'
    preferred = [name for name in fresh if (name in AT_BOUNDARY) == boundary]
    return direction, preferred or fresh


def _proposal_expression(command, kind, focused=False):
    if focused and kind == 'implementation':
        return _concentrated_review_expression(command)
    face, face_seconds, gaze_seconds = PROPOSAL_EXPRESSIONS[kind]
    return [
        command.model_copy(update={'layer': 'Face', 'action_id': face,
                                   'duration': face_seconds, 'intensity': .93, 'blend_mode': 'additive'}),
        command.model_copy(update={'layer': 'GazeHead', 'action_id': APPRAISAL_EYE_CONTACT,
                                   'duration': gaze_seconds, 'intensity': .90}),
    ]


def _evidence_review_expression(command, steady):
    return [
        command.model_copy(update={'layer': 'Face',
                                   'action_id': 'face.withheld_approval' if steady else 'face.proposal_rationale',
                                   'duration': 3.9 if steady else 3.55, 'intensity': .88, 'blend_mode': 'additive'}),
        command.model_copy(update={'layer': 'GazeHead', 'duration': 2.5, 'intensity': .92,
                                   'action_id': APPRAISAL_EYE_CONTACT}),
    ]


def _mild_doubt_expression(command):
    return [
        command.model_copy(update={'layer': 'Face', 'action_id': 'face.mild_doubt',
                                   'duration': 3.0, 'intensity': .91, 'blend_mode': 'additive'}),
        command.model_copy(update={'layer': 'GazeHead', 'action_id': APPRAISAL_EYE_CONTACT,
                                   'duration': 3.1, 'intensity': .94}),
    ]


def _concentrated_review_expression(command):
    return [
        command.model_copy(update={'layer': 'Face', 'action_id': 'face.concentrated_review',
                                   'duration': 4.45, 'intensity': .92, 'blend_mode': 'additive'}),
        command.model_copy(update={'layer': 'GazeHead', 'action_id': APPRAISAL_EYE_CONTACT,
                                   'duration': 2.5, 'intensity': .94}),
    ]


def _silent_scrutiny_face(command, name, focused):
    face = ('face.pressed_lips' if name in ('still_scrutiny', 'lean_back_weigh') else
            'face.concentrated_review' if focused or name in ('lean_in_clasped', 'hmm_tilt') else
            'face.withheld_approval')
    return command.model_copy(update={'layer': 'Face', 'action_id': face, 'priority': 45,
        'duration': 3.85 if focused else 3.15, 'intensity': .98 if focused else .86, 'blend_mode': 'additive'})


def _review_current_slide(expression, evidence, trace):
    trace.input_feature_code = 'slide_evidence_review'
    trace.trigger_threshold['evidence_slide_index'] = evidence.context.current_slide_index
    return [
        command.model_copy(update={'action_id': 'gaze_head.appraisal_slide_to_presenter', 'duration': 4.15,
                                   'intensity': .96}) if command.layer == 'GazeHead' else
        command.model_copy(update={'duration': max(4.3, command.duration)})
        for command in expression
    ]


def _remember_open_appraisal(scheduler, evidence, agent, now, *, from_review=True):
    pending = getattr(scheduler, 'pending_critical_appraisals', None)
    anchor = getattr(evidence.metrics, 'critical_speech_anchor', '')
    if pending is not None and anchor and not getattr(evidence.metrics, 'supported_point', False):
        previous = pending.get(agent.agent_id)
        if previous is None or previous[2] != anchor:
            pending[agent.agent_id] = (evidence.step, now, anchor, from_review)


def add_reserved_evaluation(scheduler, listener, evidence, now, result):
    decision, commands, trace = result
    if commands or getattr(scheduler, 'last_scored_approval', (None,))[0] == evidence.step:
        return result       # this listener already answers the point (a note, a nod, a critical look)
    metrics, context, agent = evidence.metrics, evidence.context, listener.agent
    state = agent.state
    cue = getattr(metrics, 'recording_cue', '')
    relation = getattr(metrics, 'argument_relation', '')
    stance = appraisal_stance(metrics, agent)
    analytical = agent.profile.critical_bias >= ANALYTICAL_BIAS_MIN
    slide_review = (agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and bool(evidence.slide_text.strip()) and
                    getattr(metrics, 'slide_evidence_review', False))
    weighing_without_verdict = (agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and
                                stance not in ('approval', 'critical') and
                                not getattr(metrics, 'supported_point', False))
    focused_listener = weighing_without_verdict and state.E >= FOCUSED_REVIEW_ENGAGEMENT
    kind = getattr(metrics, 'proposal_review', '')
    basis = getattr(metrics, 'basis_review', '')
    basis_review = analytical and bool(basis)
    tagged_review = basis_review or (analytical and kind in PROPOSAL_EXPRESSIONS)
    last_tagged = getattr(scheduler, 'last_tagged_review', None)
    new_design_check = (basis_review and basis in ('comparison_design', 'unverified_design_effect') and last_tagged is not None and
                        last_tagged[0] != basis and last_tagged[1] != evidence.step and
                        3.5 <= now - last_tagged[2] <= 7.0)
    # A concrete outstanding check can prompt doubt in demanding listeners.
    # A missing score or an incomplete introduction alone never does.
    # A missing explanation of the design's specific downstream effect calls for
    # mild scrutiny from analytical listeners even when their overall stance is neutral.
    basis_doubt = basis in CONCRETE_REVIEW_BASES and (
        analytical if basis == 'unverified_design_effect' else agent.profile.critical_bias >= SCRUTINY_BIAS_MIN)
    basis_doubt |= (basis in ('mechanism_to_outcome', 'comparison_design') and
                    agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and getattr(metrics, 'analytical_review', False))
    mild_doubt = (getattr(metrics, 'understood_point', False) and not getattr(metrics, 'supported_point', False) and
                  not getattr(metrics, 'critical_issue', False) and stance not in ('approval', 'critical') and
                  (stance == 'mild_doubt' or basis_doubt))
    proposal_review = analytical and not basis_review and not mild_doubt and kind in PROPOSAL_EXPRESSIONS and stance != 'critical'
    latest_review = getattr(scheduler, 'last_proposal_review', None)
    if (proposal_review and latest_review is not None and kind == latest_review[0] and
            evidence.step == latest_review[1] + 1 and context.current_slide_index == latest_review[3] and
            now - latest_review[2] <= MAX_AGE):
        return result
    distinct_review = (proposal_review and latest_review is not None and kind != latest_review[0] and
                       evidence.step != latest_review[1] and now - latest_review[2] >= DISTINCT_REVIEW_GAP)
    if proposal_review and getattr(scheduler, 'last_proposal_expression_step', None) != evidence.step:
        recent = getattr(scheduler, 'last_reserved_proposal_candidate', None)
        if (recent and not distinct_review and evidence.step == recent[0] + 1 and
                context.current_slide_index == recent[1] and
                now - recent[2] <= MAX_AGE and evidence.step == scheduler.last_publish_step and
                0 <= now - context.client_time_s <= MAX_AGE and not evidence.is_quiet):
            # The prior capture was the set-up of this same point. Add scrutiny to
            # the listener already weighing it without restarting the body clip.
            if recent[3].agent_id != agent.agent_id or listener.action != BEHAVIOR or listener.action_until <= now:
                return result
            command = recent[3].model_copy(update={'start_time': now, 'sync_group': uuid4()})
            scheduler.last_proposal_expression_step = evidence.step
            trace.input_feature_code, trace.intended_trigger = 'proposal_review', TRIGGER
            trace.selected_valence = 'neutral'
            expression = _proposal_expression(command, kind, focused_listener)
            if slide_review:
                expression = _review_current_slide(expression, evidence, trace)
            _remember_open_appraisal(scheduler, evidence, agent, now)
            scheduler.last_proposal_review = (kind, evidence.step, now, context.current_slide_index)
            trace.mapping_rule_id = [command.selected_variation_id, *(item.action_id for item in expression)]
            return decision, expression, trace
    tentative = getattr(metrics, 'analytical_review', False) and analytical
    evidence_review = (not proposal_review and stance not in ('critical', 'approval') and
                       getattr(metrics, 'understood_point', False) and
                       not getattr(metrics, 'supported_point', False) and
                       (basis_review or analytical and relation == 'limited' or
                        cue in KEY_POINT_CUES and agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and not relation))
    key_review = (cue in KEY_POINT_CUES and agent.profile.critical_bias >= ANALYTICAL_BIAS_MIN and
                  (stance == 'approval' or classify_level(state.V) == 'mid'))
    scored_review = (stance == 'reserved' or mild_doubt or tentative or key_review or proposal_review or
                     evidence_review or slide_review)
    if stance == 'critical' or (stance == 'approval' and not (key_review or proposal_review)) or (not scored_review and
            (getattr(metrics, 'speech_point', '') != 'recording' or cue not in KEY_POINT_CUES)):
        return result
    joining = (evidence.step == getattr(scheduler, 'last_reserved_step', None) and
               getattr(scheduler, 'reserved_responses', 0) < LISTENERS_PER_POINT)
    last = getattr(scheduler, 'last_reserved_time', float('-inf'))
    key_review = key_review or mild_doubt or proposal_review or evidence_review or slide_review
    room_gap = 6.0 if tagged_review else KEY_ROOM_GAP if key_review else ROOM_GAP
    listener_gap = KEY_LISTENER_GAP if key_review else LISTENER_GAP
    shares_active_point = (joining or scheduler.last_speech_point_step == evidence.step or distinct_review or
                           new_design_check or
                           (basis_doubt and getattr(scheduler, 'last_recording_step', None) == evidence.step))
    last_thinking = getattr(scheduler, 'last_thinking_time', float('-inf'))
    last_relevant = last if tagged_review or key_review and shares_active_point else max(last, last_thinking)
    room_ready = (distinct_review or new_design_check or
                  now - (last if joining else last_relevant) >= (JOIN_GAP if joining else room_gap))
    opening = SUBSTANTIVE_OPENING if getattr(metrics, 'understood_point', False) and (
        slide_review or proposal_review or basis_review and basis in CONCRETE_REVIEW_BASES) else OPENING
    if (now < opening or not room_ready or evidence.step != scheduler.last_publish_step or evidence.is_quiet or
            context.utterance_position == 'silence_or_pause' or
            not getattr(metrics, 'recording_intelligible', False) or metrics.word_count < 1 or
            (metrics.word_count < 4 and not proposal_review and not getattr(metrics, 'understood_point', False) and
             not getattr(metrics, 'assessable_speech', False)) or
            getattr(metrics, 'hesitation_only', False) or (stance is None and getattr(metrics, 'critical_content', False)) or
            getattr(metrics, 'semantic_confusion', False) or getattr(metrics, 'separate_response', False) or
            not 0 <= now - context.client_time_s <= MAX_AGE or
            listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION or
            (now < scheduler.last_evaluation_end and not (shares_active_point or tagged_review)) or
            now - agent.cooldowns.get(BEHAVIOR, float('-inf')) < listener_gap or
            classify_level(state.E) == 'low' or (not key_review and classify_level(state.V) != 'mid') or
            classify_level(state.C) == 'low'):
        return result

    scrutiny = (mild_doubt or tentative or evidence_review or (proposal_review and open_proposal_review(metrics) and
                             agent.profile.critical_bias >= SCRUTINY_BIAS_MIN))
    appraisal = -.13 if scrutiny else listener_appraisal(metrics, agent)
    direction, names = posture_candidates(scheduler, listener, context, appraisal)
    if not names:
        return result
    focused_review = (focused_listener and not joining and
                      (proposal_review or mild_doubt or evidence_review and (basis_review or relation == 'limited')))
    crosscheck = slide_review and not mild_doubt and not joining
    head_shake = (mild_doubt and not joining and relation == 'limited' and
                  agent.profile.critical_bias >= STEADY_REVIEW_BIAS and appraisal_stance(metrics, agent) == 'mild_doubt')
    folded_name = COMPACT_FOLDED_REVIEW if proposal_review and not evidence_review else FOLDED_ARMS_REVIEW
    folded = _variation(folded_name)
    last_for_listener = getattr(scheduler, 'reserved_by_listener', {}).get(agent.agent_id, '')
    folded_review = (not (crosscheck or head_shake or joining) and weighing_without_verdict and
                     state.E >= 0 and state.C >= 0 and
                     getattr(metrics, 'understood_point', False) and
                     (tagged_review or evidence_review or (key_review and stance == 'reserved')) and
                     folded != getattr(scheduler, 'last_reserved_variation', '') and
                     last_for_listener not in (_variation(FOLDED_ARMS_REVIEW), _variation(COMPACT_FOLDED_REVIEW)))
    if folded_review:
        names = (folded_name,)
    elif focused_review and kind == 'implementation' and not getattr(scheduler, 'reserved_posture_counts', {}):
        names = ('still_scrutiny',)
    elif proposal_review and kind in PROPOSAL_POSTURES:
        preferred = tuple(name for name in names if name in PROPOSAL_POSTURES[kind])
        names = preferred or names
    name = listener.choice_rng.choice(names)
    closed_comprehension = (not (crosscheck or head_shake or folded_review or joining) and
                            weighing_without_verdict and state.C >= 0 and
                            getattr(metrics, 'understood_point', False) and
                            (mild_doubt or evidence_review and relation == 'limited') and
                            getattr(scheduler, 'last_reserved_variation', '') != 'CT_02.closed_comprehension' and
                            last_for_listener != 'CT_02.closed_comprehension')
    if head_shake:
        behavior, variation, duration, action = 'RX_06', 'RX_06.small_head_shake', 5., 'body.small_head_shake'
    elif crosscheck:
        behavior, variation, duration, action = 'RX_03', 'RX_03.slide_crosscheck', 8., 'body.slide_crosscheck'
    elif closed_comprehension:
        behavior, variation, duration, action = 'CT_02', 'CT_02.closed_comprehension', 3.8, 'body.closed_comprehension'
    else:
        behavior, variation, duration, action = BEHAVIOR, _variation(name), CLIP_SECONDS[name], 'body.' + name
    choice = BehaviorChoice(behavior_id=behavior, variation_id=variation,
                            probability=1.0 if crosscheck or head_shake or closed_comprehension else round(1 / len(names), 4))
    command = UnityCommand(agent_id=agent.agent_id, start_time=now, layer='Body',
                           action_id=action,
                           duration=duration, sync_group=uuid4(), selected_behavior_id=behavior,
                           selected_variation_id=variation, priority=50, blend_mode='override', intensity=1.0)
    commit_selection(agent, SelectionResult('V', None, choice, None, None, {}), now)
    agent.cooldowns[BEHAVIOR] = now
    if not hasattr(scheduler, 'reserved_by_listener'):
        scheduler.reserved_by_listener = {}
    scheduler.reserved_by_listener[agent.agent_id] = variation
    if not hasattr(scheduler, 'reserved_posture_counts'):
        scheduler.reserved_posture_counts = {}
    scheduler.reserved_posture_counts[name] = scheduler.reserved_posture_counts.get(name, 0) + 1
    agent.last_body_command_time = now
    decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'V', None
    decision.no_op_reason = None
    # Leave room for the authored uncrossing before another full-body response.
    listener.action, listener.action_until = BEHAVIOR, now + duration + (1.8 if folded_review else 0)
    scheduler.reserved_responses = getattr(scheduler, 'reserved_responses', 0) + 1 if joining else 1
    scheduler.last_reserved_step, scheduler.last_reserved_time = evidence.step, now
    scheduler.last_reserved_variation = variation
    if tagged_review and not joining:
        scheduler.last_tagged_review = (basis if basis_review else kind, evidence.step, now)
    # One pacing for every "thinking it over" reaction in the room, whichever rule produced it.
    scheduler.last_thinking_time = now
    trace.input_feature_code = 'speech_point'
    trace.intended_trigger = TRIGGER
    commands = [command]
    trace.mapping_rule_id = [variation]
    if key_review and not (crosscheck or head_shake):
        scheduler.last_reserved_proposal_candidate = (evidence.step, context.current_slide_index, now, command)
    trace.selected_valence = 'neutral'
    if mild_doubt and getattr(scheduler, 'last_evidence_review_step', None) != evidence.step:
        expression = _mild_doubt_expression(command)
        if head_shake or basis in ('method_assumption', 'unverified_design_effect') and agent.profile.critical_bias >= STEADY_REVIEW_BIAS:
            expression = [item.model_copy(update={'action_id': 'face.questioning_brow'})
                          if item.layer == 'Face' else item for item in expression]
        if head_shake:
            expression = [item for item in expression if item.layer == 'Face']
        commands.extend(expression)
        scheduler.last_evidence_review_step = evidence.step
        trace.input_feature_code = 'mild_doubt'
        trace.selected_valence = 'mild_negative'
        trace.mapping_rule_id.extend(item.action_id for item in expression)
    elif proposal_review and not joining and getattr(scheduler, 'last_proposal_expression_step', None) != evidence.step:
        expression = _proposal_expression(command, kind, focused_review)
        commands.extend(expression)
        scheduler.last_proposal_expression_step = evidence.step
        scheduler.last_proposal_review = (kind, evidence.step, now, context.current_slide_index)
        trace.input_feature_code = 'proposal_review'
        trace.mapping_rule_id.append(expression[0].action_id)
    elif evidence_review and getattr(scheduler, 'last_evidence_review_step', None) != evidence.step:
        steady = relation == 'limited' or agent.profile.critical_bias >= STEADY_REVIEW_BIAS
        expression = (_concentrated_review_expression(command) if focused_review or closed_comprehension or folded_review and not steady
                      else _evidence_review_expression(command, steady))
        commands.extend(expression)
        scheduler.last_evidence_review_step = evidence.step
        trace.input_feature_code = 'evidence_review'
        trace.mapping_rule_id.extend(item.action_id for item in expression)
    else:
        face = _silent_scrutiny_face(command, name, focused_listener)
        gaze = command.model_copy(update={'layer': 'GazeHead', 'action_id': APPRAISAL_EYE_CONTACT,
                                           'duration': min(3.1, face.duration), 'intensity': .94})
        commands.extend((face, gaze))
        trace.mapping_rule_id.extend((face.action_id, gaze.action_id))
    if crosscheck:
        commands = [command, *(item.model_copy(update={'duration': 4.8}) for item in commands if item.layer == 'Face')]
        trace.input_feature_code = 'slide_evidence_review'
        trace.trigger_threshold['evidence_slide_index'] = context.current_slide_index
        trace.mapping_rule_id = [variation, *(item.action_id for item in commands[1:])]
    elif slide_review and not mild_doubt and len(commands) > 1:
        if not any(item.layer == 'GazeHead' for item in commands):
            commands.append(command.model_copy(update={'layer': 'GazeHead'}))
        commands[1:] = _review_current_slide(commands[1:], evidence, trace)
        trace.mapping_rule_id = [variation, *(item.action_id for item in commands[1:])]
    if behavior == BEHAVIOR and not head_shake:
        _remember_open_appraisal(scheduler, evidence, agent, now)
    elif crosscheck and not joining:
        _remember_open_appraisal(scheduler, evidence, agent, now, from_review=False)
    # Numbers only (the log schema): levels as their bounds, the posture direction as -1 / 0 / +1.
    trace.trigger_threshold.update(
        reserved_engagement_min=LEVEL_LOW_MAX, reserved_valence_low=LEVEL_LOW_MAX, reserved_valence_high=LEVEL_HIGH_MIN,
        reserved_clarity_min=LEVEL_LOW_MAX, reserved_lean_band=LEAN_BAND,
        reserved_posture_direction={'distancing': -1.0, 'neutral': 0.0, 'approaching': 1.0}[direction],
        reserved_room_gap_sec=room_gap, reserved_listener_gap_sec=listener_gap,
        reserved_max_evidence_age_sec=MAX_AGE, reserved_listeners_per_point=float(LISTENERS_PER_POINT))
    return decision, commands, trace
