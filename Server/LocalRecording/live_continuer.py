"""Keep the room visibly listening while the presenter keeps speaking intelligibly."""

from odi.EVC.behavior_engine import SelectionResult, commit_selection
from odi.EVC.command_builder import build_unity_commands, commit_command_times
from odi.EVC.schema import BehaviorChoice

from live_speech_point import FOLLOWING_MIN_CLARITY, FOLLOWING_MIN_ENGAGEMENT


# Recorded study rounds left the room without a one-shot reaction for 98 s on average at worst,
# against 29 s in the replayed comparison. A listener acknowledges ongoing speech before that.
CONTINUER_ROOM_GAP = 8.0
CONTINUER_OPENING = 10.0
CONTINUER_MAX_AGE = 3.5
CONTINUER_LISTENER_GAP = 29.0
CONTINUER_VARIATION = 'BL_03.quiet_stable_posture'
STABLE_ATTENTION = 'AL_01.stable_attention'


def add_listening_continuer(scheduler, listener, evidence, now, result):
    """Show that a listener is tracking the speaker after a gap in visible reactions.

    It answers that the presenter is being followed, not a scored point: it never opens the
    approving clips and stays out of pauses, hesitation, questions and confusing passages.
    """
    decision, commands, trace = result
    metrics, context, agent = evidence.metrics, evidence.context, listener.agent
    if ((context.utterance_position == 'slide_transition' and
           not getattr(scheduler, 'last_continuer_step', None)) or
          (metrics.word_count >= 4 and metrics.avg_confidence >= .80)):
        variation = STABLE_ATTENTION
    else:
        variation = CONTINUER_VARIATION
    last_visible = max(scheduler.last_transient, scheduler.last_note_time, scheduler.last_salient_action,
                       scheduler.last_slide_attention, scheduler.last_confusion_time,
                       getattr(scheduler, 'last_continuer_time', float('-inf')))
    room_ready = now - last_visible >= CONTINUER_ROOM_GAP and now >= scheduler.last_evaluation_end
    if (commands or now < CONTINUER_OPENING or not room_ready or
            evidence.step != scheduler.last_publish_step or evidence.is_quiet or
            context.utterance_position == 'silence_or_pause' or
            not getattr(metrics, 'recording_intelligible', False) or metrics.word_count < 3 or
            getattr(metrics, 'speech_point', '') not in ('', 'understood') or getattr(metrics, 'hesitation_only', False) or
            getattr(metrics, 'unfinished_preface', False) or
            2 * max(metrics.filler_count, metrics.repeated_word_count) >= metrics.word_count or
            listener.current_core == variation or
            getattr(metrics, 'semantic_confusion', False) or getattr(metrics, 'separate_response', False) or
            not 0 <= now - context.client_time_s <= CONTINUER_MAX_AGE or
            listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION or
            agent.state.E < FOLLOWING_MIN_ENGAGEMENT or agent.state.C < FOLLOWING_MIN_CLARITY or
            now - agent.cooldowns.get(variation, float('-inf')) < CONTINUER_LISTENER_GAP):
        return result

    choice = BehaviorChoice(behavior_id=variation.split('.')[0], variation_id=variation, probability=1.0)
    commands = build_unity_commands(agent=agent, core=choice, action=None, catalog=scheduler.catalog,
                                    context=context, accepted_time_s=now)
    commit_selection(agent, SelectionResult('E', 'positive', choice, None, None, {}), now)
    commit_command_times(agent, commands)
    decision.core_behavior, decision.dominant_axis, decision.direction = choice, 'E', 'positive'
    decision.no_op_reason = None
    listener.current_core = variation
    listener.core_state = agent.state.model_copy()
    scheduler.last_continuer_step, scheduler.last_continuer_time = evidence.step, now
    trace.input_feature_code = 'speech_continuity'
    trace.intended_trigger = 'listening_continuer'
    trace.mapping_rule_id = [variation]
    trace.selected_valence = 'neutral'
    trace.trigger_threshold.update(continuer_room_gap_sec=CONTINUER_ROOM_GAP,
                                   continuer_listener_gap_sec=CONTINUER_LISTENER_GAP,
                                   continuer_max_evidence_age_sec=CONTINUER_MAX_AGE)
    return decision, commands, trace
