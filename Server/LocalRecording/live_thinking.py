"""Give engaged listeners a quiet thinking pose while working through a point."""

from odi.EVC.behavior_engine import SelectionResult, commit_selection
from odi.EVC.command_builder import build_unity_commands, commit_command_times
from odi.EVC.schema import BehaviorChoice


# The clip brings a hand to the chin as the listener works through an explanation or considers a key point.
THINKING = 'CT_05.trying_to_understand'
CONSIDERING = 'EM_02.curious_head_tilt'
THINKING_OPENING = 25.0
THINKING_ROOM_GAP = 16.0
THINKING_LISTENER_GAP = 45.0
THINKING_MAX_AGE = 3.5
THINKING_MIN_ENGAGEMENT = .10
# Below neutral, but not lost: a listener who has stopped following does not sit and think about it.
THINKING_CLARITY = (-.50, -.05)
KEY_POINT_MAX_CLARITY = .60
KEY_POINT_CUES = frozenset(('key_claim', 'key_evidence', 'result'))
THINKING_MIN_VALENCE = -.10
# The hand is back on the lap by then; the listener is left alone until it is.
THINKING_HOLD = 7.5


def add_thinking_pose(scheduler, listener, evidence, now, result):
    decision, commands, trace = result
    metrics, context, agent = evidence.metrics, evidence.context, listener.agent
    state = agent.state
    if commands:
        existing_thought = next((command.selected_variation_id for command in commands
                                 if command.selected_variation_id in (THINKING, CONSIDERING)), None)
        if existing_thought:
            trace.selected_valence = 'neutral'
            scheduler.last_thinking_time = now
            scheduler.last_thinking_variation = existing_thought
        return result
    point = getattr(metrics, 'speech_point', '')
    effort = getattr(metrics, 'comprehension_effort', False)
    weighs_key_point = point == 'recording' and getattr(metrics, 'recording_cue', '') in KEY_POINT_CUES
    shares_active_point = weighs_key_point and scheduler.last_speech_point_step == evidence.step
    max_clarity = .72 if effort else KEY_POINT_MAX_CLARITY if weighs_key_point else THINKING_CLARITY[1]
    opening = 12.0 if effort else THINKING_OPENING
    room_gap = 8.0 if effort else THINKING_ROOM_GAP
    engagement_min = -.05 if effort else THINKING_MIN_ENGAGEMENT
    if (now < opening or evidence.step != scheduler.last_publish_step or evidence.is_quiet or
            context.utterance_position == 'silence_or_pause' or
            not getattr(metrics, 'recording_intelligible', False) or metrics.word_count < (1 if effort else 4) or
            (point and not weighs_key_point and not effort) or getattr(metrics, 'hesitation_only', False) or
            getattr(metrics, 'semantic_confusion', False) or getattr(metrics, 'separate_response', False) or
            (effort and getattr(scheduler, 'last_comprehension_effort_step', -1) == evidence.step) or
            not 0 <= now - context.client_time_s <= THINKING_MAX_AGE or
            listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION or
            (now < scheduler.last_evaluation_end and not shares_active_point) or
            now - getattr(scheduler, 'last_thinking_time', float('-inf')) < room_gap or
            now - agent.cooldowns.get(THINKING, float('-inf')) < THINKING_LISTENER_GAP or
            state.E < engagement_min or state.V < THINKING_MIN_VALENCE or
            not THINKING_CLARITY[0] <= state.C <= max_clarity or
            (not weighs_key_point and not effort and evidence.delta.C > 0)):
        return result

    previous = getattr(scheduler, 'last_thinking_variation', None)
    # Alternate visible silhouettes across the room. For the first cue, a
    # key claim gets a brief head tilt while a difficult explanation gets the chin pose.
    use_tilt = previous == THINKING or (previous is None and weighs_key_point)
    variation = CONSIDERING if use_tilt else THINKING
    behavior = 'EM_02' if use_tilt else 'CT_05'
    choice = BehaviorChoice(behavior_id=behavior, variation_id=variation, probability=1.0)
    commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=scheduler.catalog,
                                    context=context, accepted_time_s=now)
    if not commands:
        return result
    if effort and not any(command.layer == 'Body' for command in commands):
        # The study catalog can retain only the face and gaze mappings for this
        # variant. A content-triggered recheck should still change posture.
        commands.insert(0, commands[0].model_copy(update={
            'layer': 'Body', 'action_id': 'body.' + variation.split('.', 1)[1],
            'duration': 3.0 if use_tilt else THINKING_HOLD, 'blend_mode': 'override',
        }))
    commit_selection(agent, SelectionResult('C', None, choice, None, None, {}), now)
    agent.cooldowns[THINKING] = now
    commit_command_times(agent, commands)
    decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'C', None
    decision.no_op_reason = None
    listener.action, listener.action_until = behavior, now + (3.0 if use_tilt else THINKING_HOLD)
    scheduler.last_thinking_time = now
    scheduler.last_thinking_variation = variation
    if effort:
        scheduler.last_comprehension_effort_step = evidence.step
    trace.input_feature_code = 'comprehension_effort' if effort else 'speech_point' if weighs_key_point else 'listener_state'
    trace.intended_trigger = 'considering_key_point' if weighs_key_point and not effort else 'working_through_explanation'
    trace.mapping_rule_id = [variation]
    trace.selected_valence = 'neutral'
    trace.trigger_threshold.update(thinking_min_engagement=engagement_min,
                                   thinking_clarity_low=THINKING_CLARITY[0], thinking_clarity_high=max_clarity,
                                   thinking_min_valence=THINKING_MIN_VALENCE, thinking_room_gap_sec=room_gap,
                                   thinking_listener_gap_sec=THINKING_LISTENER_GAP)
    return decision, commands, trace
