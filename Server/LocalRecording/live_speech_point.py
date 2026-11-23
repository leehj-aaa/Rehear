"""Turn fresh, independently assessed speech cues into listener responses."""

from hashlib import blake2s
from uuid import uuid4

from odi.EVC.behavior_engine import SelectionResult, commit_selection
from odi.EVC.command_builder import build_unity_commands, commit_command_times
from odi.EVC.schema import BehaviorChoice, UnityCommand

from live_appraisal import SCRUTINY_BIAS_MIN, appraisal_stance, open_proposal_review
from note_taking import (FOLLOWED_EXPLANATION, MAX_RECORDERS_PER_POINT, PROMPT_RECORDING_CUES, RECORDING_CUES, STRUCTURE_RECORDING,
                         add_note_taking, recorders_on_point, recording_target)


SPEECH_POINT_MAX_AGE = 3.5
SLIDE_REFERENCE_MAX_AGE = 8.0
SLIDE_RETURN_LEAD = .30
# Each eligible listener can signal the same point within a small group.
SPEECH_POINT_LISTENERS = {'approval': 3, 'understood': 3, 'recording': MAX_RECORDERS_PER_POINT + 1}
# Approval and follow-up responses use a personal tempo.
SPEECH_POINT_FOLLOW_GAP = .15
RECORDING_FOLLOW_GAP = .45
SPEECH_POINT_JOIN_MAX_AGE = 6.0


def follow_gap(agent, point, step):
    """Seconds this listener takes to react once the room has the point."""
    tempo = int.from_bytes(blake2s(f'{agent.agent_id}:{step}'.encode(), digest_size=4).digest(), 'big') / 0xffffffff
    disengaged = (1.0 - max(-1.0, min(1.0, agent.state.E))) / 2
    return (RECORDING_FOLLOW_GAP if point == 'recording' else SPEECH_POINT_FOLLOW_GAP) + 1.5 * tempo + .7 * disengaged


def _max_age(scheduler, evidence):
    """A point the room has already started on stays open a little longer, for the listeners who take their time."""
    known = evidence.step in (scheduler.last_speech_point_step, getattr(scheduler, 'speech_point_seen', (None, 0.0))[0])
    return SPEECH_POINT_JOIN_MAX_AGE if known else SPEECH_POINT_MAX_AGE


COMPREHENSION_NOD = 'CT_01.comprehension_nod'
STABLE_COMPREHENSION = 'CT_01.stable_comprehension'
SLIDE_SPEAKER_TRACKING = 'CT_01.slide_speaker_tracking'
LOW_ENGAGEMENT_FOLLOWING = 'CT_03.understood_low_engagement'
DELAYED_GAZE_RETURN = 'CT_03.delayed_gaze_return'
RESERVED_CHECK = 'CT_02.understood_but_reserved'
LIMITED_CHECK = 'CT_02.limited_nod_reserved'
RECHECK_EXPLANATION = 'CT_05.head_tilt_recheck'
# Showing that a point was followed does not take an interested listener. With the earlier limits
# (E >= .05, C >= -.15) three rear listeners of ten could ever nod in a rehearsal; the profiles start
# between E -.36 and +.36. Approval keeps the stricter limits.
FOLLOWING_MIN_ENGAGEMENT = -.20
FOLLOWING_MIN_CLARITY = -.25
APPROVAL_MIN_VALENCE = .015
# Agreement escalates: an approving smile, an agreement nod, and the fullest one, a deeper nod with a one-hand
# gesture. The fullest goes to one listener per approval point and not again in the room for a while, so hand
# gestures never stack up. The other listeners on the point keep alternating smile and nod.
SOFT_APPROVAL = 'EM_01.soft_approval_nod'
SOFT_APPROVAL_ROOM_GAP = 25.0
SOFT_APPROVAL_LISTENER_GAP = 45.0


def _open_responses(scheduler, evidence):
    """How many listeners may still answer this evidence step's point."""
    if evidence.step != scheduler.last_speech_point_step:
        return int(evidence.step > scheduler.last_speech_point_step)
    point = getattr(evidence.metrics, 'speech_point', '')
    if getattr(scheduler, 'last_scored_approval', (None,))[0] == evidence.step:
        return int(point == 'recording' and getattr(evidence.metrics, 'recording_cue', '') in ('key_evidence', 'result')
                   and recorders_on_point(scheduler, evidence) == 0)
    if point == 'recording' and getattr(evidence.metrics, 'recording_cue', '') == STRUCTURE_RECORDING:
        return 0
    limit = 1 if point == 'understood' else SPEECH_POINT_LISTENERS.get(point, 1)
    return max(0, limit - getattr(scheduler, 'speech_point_responses', 1))


def fresh_speech_point(scheduler, evidence, now):
    return (getattr(evidence.metrics, 'speech_point', '') and evidence.metrics.recording_intelligible
            and evidence.step == scheduler.last_publish_step and _open_responses(scheduler, evidence) > 0
            and not evidence.is_quiet
            and 0 <= now - evidence.context.client_time_s <= _max_age(scheduler, evidence))


def preferred_comprehension_listener(scheduler, evidence, now, *, exclude=()):
    metrics = evidence.metrics
    point = getattr(metrics, 'speech_point', '')
    cue = getattr(metrics, 'recording_cue', '')
    if (point not in ('understood', 'recording') or not getattr(metrics, 'understood_point', False) or
            (point == 'recording' and cue not in RECORDING_CUES - {STRUCTURE_RECORDING}) or
            not fresh_speech_point(scheduler, evidence, now) or
            any(getattr(metrics, signal, False) for signal in (
                'semantic_confusion', 'critical_content', 'critical_issue', 'logical_contradiction', 'separate_response'))):
        return None

    recording_cue = cue if point == 'recording' else FOLLOWED_EXPLANATION
    open_review = open_proposal_review(metrics)
    eligible = (listener for listener in scheduler.listeners.values()
                if not any(listener is member for member in exclude) and listener.action_until <= now and
                now >= listener.last_recovery + scheduler.RECOVERY_DURATION and
                listener.agent.state.E >= FOLLOWING_MIN_ENGAGEMENT and
                listener.agent.state.C >= FOLLOWING_MIN_CLARITY and
                not (open_review and listener.agent.profile.critical_bias >= SCRUTINY_BIAS_MIN) and
                now - listener.agent.cooldowns.get(COMPREHENSION_NOD, float('-inf')) >= 29.0 and
                recording_target(scheduler, listener, evidence, now, cue=recording_cue) is None)
    return min(eligible, key=lambda listener: listener.next_at, default=None)


def add_understanding_check(scheduler, listener, evidence, now, result):
    """Show that a listener is checking a followed explanation while keeping their verdict open."""
    decision, commands, trace = result
    agent, metrics, context = listener.agent, evidence.metrics, evidence.context
    recording = getattr(metrics, 'recording_cue', '')
    slide = (getattr(metrics, 'slide_attention', False) or getattr(metrics, 'slide_evidence_review', False))
    explanation = (slide or getattr(metrics, 'basis_review', '') or getattr(metrics, 'proposal_review', '') or
                   recording in ('key_evidence', 'definition', 'result'))
    if (commands or not explanation or not getattr(metrics, 'understood_point', False) or
            getattr(metrics, 'supported_point', False) or getattr(metrics, 'critical_issue', False) or
            getattr(metrics, 'critical_content', False) or getattr(metrics, 'comprehension_effort', False) or
            getattr(metrics, 'separate_response', False) or getattr(metrics, 'hesitation_only', False) or
            evidence.is_quiet or evidence.step != scheduler.last_publish_step or
            context.utterance_position not in ('during_speech', 'utterance_boundary') or
            not 0 <= now - context.client_time_s <= SPEECH_POINT_MAX_AGE or
            not getattr(metrics, 'recording_intelligible', False) or
            agent.state.E < FOLLOWING_MIN_ENGAGEMENT or agent.state.C < FOLLOWING_MIN_CLARITY or
            listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION or
            now - agent.last_body_command_time < 2.8 or
            now - getattr(scheduler, 'last_understanding_check_at', float('-inf')) < 5.5 or
            now - max(agent.cooldowns.get(clip, float('-inf')) for clip in (RESERVED_CHECK, LIMITED_CHECK, RECHECK_EXPLANATION)) < 14.0 or
            evidence.step == getattr(scheduler, 'last_understanding_check_step', None)):
        return result
    if recording and recording_target(scheduler, listener, evidence, now, cue=recording) is not None:
        return result

    # Unity gives each actor a 22–28 s nod interval. Use the steady check when
    # this actor nodded recently instead of sending a second nod that cannot play.
    recent_nod = any('nod' in variation and now - at < 28.0 for variation, at in agent.cooldowns.items())
    if not slide and agent.state.E >= -.16 and agent.state.C <= -.15:
        variation = RECHECK_EXPLANATION
    else:
        variation = RESERVED_CHECK if slide or recent_nod or context.utterance_position == 'during_speech' else LIMITED_CHECK
    choice = BehaviorChoice(behavior_id=variation.split('.')[0], variation_id=variation, probability=1.0)
    commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=scheduler.catalog,
                                    context=context, accepted_time_s=now)
    if variation == RECHECK_EXPLANATION:
        for command in commands:
            if command.layer == 'Body':
                command.intensity = max(command.intensity, .94)
    if slide:
        for command in commands:
            if command.layer == 'GazeHead':
                command.action_id = 'gaze_head.attentive_slide_check'
        trace.trigger_threshold['evidence_slide_index'] = context.current_slide_index
    elif ((effort := getattr(scheduler, 'last_comprehension_effort', None)) is not None and
          effort[0] < evidence.step and effort[1] == context.current_slide_index and
          0 < context.client_time_s - effort[2] <= 6.0):
        body = next((command for command in commands if command.layer == 'Body'), None)
        if body is not None:
            commands = [command for command in commands if command.layer != 'Face']
            commands.append(body.model_copy(update={'layer': 'Face', 'action_id': 'face.soft_realization',
                'duration': 1.25, 'intensity': .65, 'blend_mode': 'additive'}))
            scheduler.last_comprehension_effort = None
    commit_selection(agent, SelectionResult('C', None, choice, None, None, {}), now)
    commit_command_times(agent, commands)
    scheduler.last_understanding_check_at, scheduler.last_understanding_check_step = now, evidence.step
    listener.action, listener.action_until = 'CT_02', max(c.start_time + c.duration for c in commands)
    decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'C', None
    decision.no_op_reason = None
    trace.input_feature_code = 'understanding_check'
    trace.intended_trigger = 'understanding_check_slide' if slide else 'understanding_check_explanation'
    trace.selected_valence = 'neutral'
    trace.mapping_rule_id = [variation]
    return decision, commands, trace


def add_speech_point(scheduler, listener, evidence, now, result):
    point = getattr(evidence.metrics, 'speech_point', '')
    if not point:
        return result
    approval_signal = point == 'approval'
    decision, commands, trace = result
    if not _open_responses(scheduler, evidence):
        if approval_signal:
            trace.mapping_rule_id.append('speech_point_approval:blocked:point_closed')
        return result

    # The point already has its first response; this listener can only join it.
    joining = evidence.step == scheduler.last_speech_point_step
    if getattr(scheduler, 'speech_point_seen', (None, 0.0))[0] != evidence.step:
        scheduler.speech_point_seen = (evidence.step, now)      # the room has this point from now on
    own_time = scheduler.speech_point_seen[1] + follow_gap(listener.agent, point, evidence.step)
    agent = listener.agent
    context = evidence.context
    stance = appraisal_stance(evidence.metrics, agent)
    approves = stance == 'approval' or stance is None and getattr(agent.state, 'V', 0.0) >= APPROVAL_MIN_VALENCE
    recording_cue = getattr(evidence.metrics, 'recording_cue', '')
    important_understanding = (point == 'recording' and recording_cue in RECORDING_CUES and recording_cue != STRUCTURE_RECORDING and
                               getattr(evidence.metrics, 'understood_point', False))
    first_key_nod = False
    key_nod = False
    if commands:
        if not joining:
            trace.input_feature_code = 'speech_point_competing'
        if approval_signal:
            trace.mapping_rule_id.append('speech_point_approval:blocked:competing_motion')
        return result  # A later listener can react without displacing a committed motion.

    recording_explanation = (point == 'understood' and
        recording_target(scheduler, listener, evidence, now, cue=FOLLOWED_EXPLANATION) is not None)
    can_record_point = (point == 'recording' and
        recording_target(scheduler, listener, evidence, now, cue=recording_cue) is not None)
    prompt_recording = can_record_point and recording_cue in PROMPT_RECORDING_CUES
    scored_approval_already_shown = joining and getattr(scheduler, 'last_scored_approval', (None,))[0] == evidence.step
    if scored_approval_already_shown and not prompt_recording:
        return result
    if (evidence.step != scheduler.last_publish_step or
            not 0 <= now - context.client_time_s <= _max_age(scheduler, evidence)):
        reason = 'speech_point_stale'
    elif evidence.is_quiet:
        reason = 'speech_point_pause'
    elif not evidence.metrics.recording_intelligible:
        reason = 'speech_point_unclear_transcript'
    elif listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION:
        reason = 'speech_point_listener_busy'
    # An understood point has one responder. Let the first eligible turn act
    # on the evaluated evidence while still respecting the room's motion limits.
    elif (not joining and not (can_record_point or recording_explanation) and (now < scheduler.last_evaluation_end or
                           now - scheduler.last_transient < scheduler.TRANSIENT_ROOM_GAP) or
          point not in ('recording', 'understood') and now < own_time):
        reason = 'speech_point_room_busy'
    else:
        reason = 'recording_listener_or_cooldown'
        slide_reference = scheduler.speech_slide_reference
        slide_understood = (getattr(evidence.metrics, 'understood_point', False) and
            slide_reference is not None and slide_reference[0] == context.current_slide_index and
            0 <= context.client_time_s - slide_reference[1] <= SLIDE_REFERENCE_MAX_AGE)
        recorded = recorders_on_point(scheduler, evidence) if point == 'recording' and joining else 0
        nods = (scheduler.speech_point_responses if joining else 0) - recorded
        open_review = open_proposal_review(evidence.metrics)
        reviewing_listener = open_review and agent.profile.critical_bias >= SCRUTINY_BIAS_MIN
        # Keep the ordinary acknowledgment brief while other listeners weigh the proposal.
        key_nod_limit = 1 if open_review else 2
        follow_nod_limit = key_nod_limit if open_review else SPEECH_POINT_LISTENERS['understood']
        if recording_explanation:
            point, recording_cue = 'recording', FOLLOWED_EXPLANATION
            _, commands, _ = add_note_taking(scheduler, listener, evidence, now, result, UnityCommand,
                                            BehaviorChoice, cue=recording_cue)
        elif prompt_recording and (not joining or scored_approval_already_shown):
            _, commands, _ = add_note_taking(scheduler, listener, evidence, now, result, UnityCommand,
                                            BehaviorChoice, cue=recording_cue)
        elif (point == 'recording' and recording_cue != STRUCTURE_RECORDING and joining and
                now >= scheduler.speech_point_seen[1] + .25 and
                getattr(evidence.metrics, 'supported_point', False) and
                evidence.step != getattr(scheduler, 'last_approval_step', 0) and
                approves and agent.state.E >= -.02 and agent.state.C >= -.20):
            point = 'approval'
        elif (important_understanding and not reviewing_listener and nods < key_nod_limit and
                (not joining or now >= own_time) and
                agent.state.E >= FOLLOWING_MIN_ENGAGEMENT and
                agent.state.C >= FOLLOWING_MIN_CLARITY and
                now - agent.cooldowns.get(COMPREHENSION_NOD, float('-inf')) >= 29.0):
            point = 'understood'
        elif (point == 'understood' and stance == 'approval' and not joining and
              getattr(evidence.metrics, 'argument_relation', '') == 'grounded' and
              getattr(evidence.metrics, 'argument_strength', 0.0) >= .28):
            point = 'approval'
        elif point == 'recording':
            _, commands, _ = add_note_taking(scheduler, listener, evidence, now, result, UnityCommand,
                                            BehaviorChoice, cue=recording_cue)
            if (not commands and now >= own_time and
                    getattr(evidence.metrics, 'understood_point', False) and
                    not reviewing_listener and nods < follow_nod_limit):
                # Give a writer the first slot if one is ready. Subsequent responses can overlap.
                if recorded or slide_understood or not any(
                    other is not listener and other.pending and other.pending[-1].step == evidence.step
                    and recording_target(scheduler, other, evidence, now, cue=recording_cue)
                    for other in scheduler.listeners.values()
                ):
                    point = 'understood'
        if point != 'recording':
            if point == 'approval' and not approves and (stance is not None or agent.state.V >= -.10):
                point = 'understood'
            if reviewing_listener and point == 'understood':
                return result
            approval = point == 'approval'
            variation = COMPREHENSION_NOD
            ordinary_following = (not approval and not joining and not important_understanding and
                                  getattr(evidence.metrics, 'speech_point', '') == 'understood')
            previous_following = getattr(scheduler, 'last_following_variation', '')
            low_interest_follow = (ordinary_following and stance not in ('approval', 'critical', 'mild_doubt') and
                                   not open_review and not getattr(evidence.metrics, 'supported_point', False) and
                                   getattr(evidence.metrics, 'understood_point', False) and
                                   -.30 <= agent.state.E < -.06 and agent.state.C >= -.05)
            if ordinary_following:
                if low_interest_follow:
                    variation = DELAYED_GAZE_RETURN if slide_understood and previous_following != DELAYED_GAZE_RETURN else LOW_ENGAGEMENT_FOLLOWING
                elif slide_understood and previous_following != SLIDE_SPEAKER_TRACKING:
                    variation = SLIDE_SPEAKER_TRACKING
                elif previous_following == COMPREHENSION_NOD:
                    variation = STABLE_COMPREHENSION
            if approval:
                variation = ('AL_01.agreement_nod' if scheduler.last_approval == 'EM_01.approving_smile'
                             else 'EM_01.approving_smile')
                if (now - getattr(scheduler, 'last_soft_approval', float('-inf')) >= SOFT_APPROVAL_ROOM_GAP and
                        now - agent.cooldowns.get(SOFT_APPROVAL, float('-inf')) >= SOFT_APPROVAL_LISTENER_GAP):
                    variation = SOFT_APPROVAL
            if (agent.state.E < (-.02 if approval else -.30 if low_interest_follow else FOLLOWING_MIN_ENGAGEMENT) or
                    agent.state.C < (-.20 if approval else FOLLOWING_MIN_CLARITY) or
                    (approval and not approves)):
                reason = 'speech_point_listener_state'
            elif variation == STABLE_COMPREHENSION and listener.current_core == variation:
                reason = 'speech_point_same_pose_held'
            elif now - agent.cooldowns.get(variation, float('-inf')) < (
                    29.0 if variation == COMPREHENSION_NOD else 16.0):
                reason = 'speech_point_listener_cooldown'
            else:
                axis = 'V' if approval else 'C'
                choice = BehaviorChoice(behavior_id=variation.split('.')[0], variation_id=variation, probability=1.0)
                commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=scheduler.catalog,
                                                context=context, accepted_time_s=now)
                if not commands:
                    return result
                if variation == DELAYED_GAZE_RETURN:
                    gaze = commands[0]
                    commands.append(gaze.model_copy(update={'layer': 'Body', 'action_id': 'body.delayed_gaze_return',
                                                             'duration': 2.6}))
                    scheduler.speech_slide_reference = None
                elif variation == LOW_ENGAGEMENT_FOLLOWING:
                    # The clip supplies the subdued body cue; idle/prop gaze keeps its real target.
                    commands = [command for command in commands if command.layer == 'Body']
                direction = None if low_interest_follow else 'positive'
                key_nod = important_understanding and variation == COMPREHENSION_NOD
                first_key_nod = key_nod and nods == 0
                if first_key_nod:
                    for command in commands:
                        if command.layer == 'Body':
                            command.intensity = max(command.intensity, .94)
                if variation == SLIDE_SPEAKER_TRACKING:
                    scheduler.speech_slide_reference = None
                elif variation == COMPREHENSION_NOD and slide_understood:
                    body = commands[0]
                    prepare = body.model_copy(update={
                        'layer': 'GazeHead', 'action_id': 'gaze_head.slide_comprehension_prepare',
                        'selected_variation_id': 'gaze_head.slide_comprehension_prepare',
                        'sync_group': uuid4(), 'duration': SLIDE_RETURN_LEAD,
                    })
                    body.action_id = 'body.slide_comprehension_return'
                    body.start_time += SLIDE_RETURN_LEAD
                    commands.insert(0, prepare)
                    scheduler.speech_slide_reference = None
                if first_key_nod and getattr(evidence.metrics, 'supported_point', False):
                    body = next((command for command in commands if command.layer == 'Body'), None)
                    if body is not None:
                        commands = [command for command in commands if command.layer != 'Face']
                        commands.append(body.model_copy(update={'layer': 'Face', 'action_id': 'face.impressed',
                            'duration': 1.4, 'intensity': .75, 'blend_mode': 'additive'}))
                commit_selection(agent, SelectionResult(axis, direction, choice, None, None, {}), now)
                commit_command_times(agent, commands)
                decision.core_behavior, decision.dominant_axis, decision.direction = choice, axis, direction
                listener.last_transient_state = agent.state.model_copy()
                scheduler.last_transient = now
                scheduler.last_evaluation_end = max(scheduler.last_evaluation_end if joining else float('-inf'),
                                                    max(c.start_time + c.duration for c in commands))
                if approval:
                    scheduler.last_approval_step = evidence.step
                if variation == SOFT_APPROVAL:
                    scheduler.last_soft_approval = now
                elif approval:
                    scheduler.last_approval = variation
                elif ordinary_following:
                    scheduler.last_following_variation = variation
                if variation == STABLE_COMPREHENSION:
                    listener.current_core = variation
                    listener.core_state = agent.state.model_copy()
                trace.selected_valence = 'neutral' if low_interest_follow else 'positive'

    if joining and not commands:
        if approval_signal:
            trace.mapping_rule_id.append(f'speech_point_approval:blocked:{reason}')
        return result  # The point was answered; a listener who cannot join is not a blocked point.
    trace.input_feature_code = 'speech_point'
    trace.intended_trigger = ('speech_point_key_understood' if first_key_nod else
                              'speech_point_key_follow' if key_nod else
                              'speech_point_' + point if point != 'recording' else recording_cue)
    trace.mapping_rule_id = [commands[-1].selected_variation_id] if commands else [reason]
    if approval_signal:
        if point != 'approval':
            trace.mapping_rule_id.append('speech_point_approval:blocked:listener_valence')
        elif not commands:
            trace.mapping_rule_id.append(f'speech_point_approval:blocked:{reason}')
    decision.no_op_reason = None if commands else reason
    if commands:
        scheduler.speech_point_responses = getattr(scheduler, 'speech_point_responses', 1) + 1 if joining else 1
        scheduler.last_speech_point_step = evidence.step
        scheduler.last_speech_point_time = now
    return decision, commands, trace
