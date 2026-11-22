"""When the presenter starts speaking again after a silence, the listeners who had closed up come back to attention."""

from hashlib import blake2s

from odi.EVC.behavior_engine import SelectionResult, commit_selection
from odi.EVC.command_builder import build_unity_commands, commit_command_times
from odi.EVC.schema import BehaviorChoice


CLOSED_POSTURE = 'EM_07.closed_posture_negative'
# Sitting up and looking at the presenter. In the linked condition Unity lets this pose replace the current one at
# once (it is exempt from the minimum pose hold), so the folded arms open when the talk resumes instead of some
# ten to twenty seconds later.
ATTENTION = 'AL_01.stable_attention'
ATTENTIVE = (ATTENTION, 'AL_01.active_following')
REENGAGE_MAX_AGE = 6.0
REENGAGE_MIN_WORDS = 3


def own_delay(agent, step):
    """Seconds this listener takes to look up once the talk has resumed: their own tempo, slower if disengaged."""
    tempo = int.from_bytes(blake2s(f'{agent.agent_id}:resume:{step}'.encode(), digest_size=4).digest(), 'big') / 0xffffffff
    disengaged = (1.0 - max(-1.0, min(1.0, agent.state.E))) / 2
    return .30 + 1.6 * tempo + .6 * disengaged


def add_reengagement(scheduler, listener, evidence, now, result):
    decision, commands, trace = result
    metrics, context, agent = evidence.metrics, evidence.context, listener.agent
    if evidence.is_quiet or context.utterance_position == 'silence_or_pause':
        scheduler.speech_resumed = None           # still, or again, silent
        scheduler.reopened_listeners = set()
        return result
    if (evidence.step != scheduler.last_publish_step or not getattr(metrics, 'recording_intelligible', False) or
            metrics.word_count < REENGAGE_MIN_WORDS or getattr(metrics, 'hesitation_only', False) or
            not 0 <= now - context.client_time_s <= REENGAGE_MAX_AGE):
        return result
    if getattr(scheduler, 'speech_resumed', None) is None:
        scheduler.speech_resumed = (evidence.step, now)   # the room hears the talk again from now on
    closed = getattr(scheduler, 'closed_posture_listeners', ())
    reopened = getattr(scheduler, 'reopened_listeners', None)
    if reopened is None:
        reopened = scheduler.reopened_listeners = set()
    if agent.agent_id not in closed or agent.agent_id in reopened:
        return result
    if listener.current_core in ATTENTIVE:
        reopened.add(agent.agent_id)
        return result
    # A nod or a note on top of the folded arms leaves them folded; wait for a turn of this listener's own.
    if (commands or listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION or
            now < scheduler.speech_resumed[1] + own_delay(agent, scheduler.speech_resumed[0])):
        return result

    choice = BehaviorChoice(behavior_id='AL_01', variation_id=ATTENTION, probability=1.0)
    commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=scheduler.catalog,
                                    context=context, accepted_time_s=now)
    commit_selection(agent, SelectionResult('E', 'positive', choice, None, None, {}), now)
    commit_command_times(agent, commands)
    decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'E', 'positive'
    decision.no_op_reason = None
    listener.current_core = ATTENTION
    listener.core_state = agent.state.model_copy()
    reopened.add(agent.agent_id)
    trace.input_feature_code = 'speech_resumed'
    trace.intended_trigger = 'attention_after_silence'
    trace.mapping_rule_id = [ATTENTION]
    trace.selected_valence = 'neutral'
    trace.trigger_threshold.update(reengage_min_words=REENGAGE_MIN_WORDS, reengage_max_evidence_age_sec=REENGAGE_MAX_AGE)
    return decision, commands, trace
