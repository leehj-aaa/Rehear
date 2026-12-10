"""Select a prepared face clip from freshly evaluated speech evidence.

Two steps, as in the rest of the EVC model: the Jev evidence of the segment proposes a look (doubt at weak support,
effort at an unclear explanation, assent at a supported point, interest at a result), and the listener's own state
(E engagement, V valence, C clarity) decides whether this listener shows it, shows the absorbed look instead, or
stays still. Without the second step every listener answered the same sentence the same way."""

from uuid import uuid4

from odi.EVC.schema import UnityCommand

from live_appraisal import VERDICT_CUES, SCRUTINY_BIAS_MIN
from study_appraisal import preliminary_appraisal
from strong_reactions import BODY_SECONDS, RECOGNITION, SCOWL, SIDELONG_DOUBT


SURPRISE = 'FX_01.brow_surprise'
INTEREST = 'FX_05.brow_flash'
ASSENT = 'FX_06.faint_smile'
THINKING = 'FX_07.lip_purse_think'
SCRUTINY = 'FX_08.brow_knit_focus'
CHECKING_NOTES = 'FX_09.assess_squint'
DOUBT = 'FX_11.corner_doubt'
ABSORBED = 'FX_13.absorbed_focus'
REVIEW_FACES = {THINKING, SCRUTINY, CHECKING_NOTES, DOUBT, ABSORBED, SCOWL, SIDELONG_DOUBT}
POINT_MAX_AGE = 3.2
ROOM_FACE_GAP = 2.6
POINT_JOIN_GAP = .45
SERIOUS_LISTENING_POSES = {'EM_09', 'CT_02', 'CT_05'}

# The speech evidence proposes a look; the listener's own E/V/C decides whether this listener wears it.
ASSENT_MIN_VALENCE = -.05      # a listener leaning against the talk does not smile at a supported point
DOUBT_MAX_VALENCE = .20        # a listener who is with the presenter lets a mild weakness pass
THINKING_MAX_CLARITY = .34     # a listener who follows easily shows no effort
INTEREST_MIN_ENGAGEMENT = 0.   # a brow flash needs a listener who is at least following
ABSORBED_MIN_ENGAGEMENT = .30  # serious, held attention: engaged, following, neither won over nor against
ABSORBED_MIN_CLARITY = -.34
ABSORBED_VALENCE = (-.10, .34)


def listener_face(candidate, agent, metrics, important):
    """Fit the look the evidence suggests to this listener's state. Returns (face, signal, valence) or None."""
    state = agent.state
    E, V, C = state.E, getattr(state, 'V', 0.), getattr(state, 'C', 0.)
    absorbed = (E >= ABSORBED_MIN_ENGAGEMENT and C > ABSORBED_MIN_CLARITY and
                ABSORBED_VALENCE[0] <= V < ABSORBED_VALENCE[1])
    if candidate is None:
        # An important point with nothing to approve or question still holds an engaged listener.
        return (ABSORBED, 'absorbed_in_important_point', 'neutral') if important and absorbed else None
    face, signal, valence = candidate
    if face == ASSENT:
        if important and agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and V < .10 and E >= -.08:
            return SCRUTINY, 'checking_supported_claim', 'neutral'
        return candidate if V >= ASSENT_MIN_VALENCE else None
    if face == DOUBT:
        plain = getattr(metrics, 'logical_contradiction', False) or getattr(metrics, 'critical_issue', False)
        return candidate if plain or V <= DOUBT_MAX_VALENCE else None
    if face == THINKING:
        return candidate if C < THINKING_MAX_CLARITY else None
    if signal == 'claim_to_review' and E >= .22 and C >= .10 and ABSORBED_VALENCE[0] <= V < .10:
        return ABSORBED, 'absorbed_while_reviewing', 'neutral'
    if signal in ('concrete_evidence_or_result', 'focused_on_important_point') and absorbed:
        # The exacting listeners keep their knitted brow until the point has started to win them over.
        if not (face == SCRUTINY and V < .10):
            return ABSORBED, 'absorbed_in_important_point', 'neutral'
    if face == INTEREST and E < INTEREST_MIN_ENGAGEMENT:
        return None
    return candidate


def add_contextual_face(scheduler, listener, evidence, now, result):
    decision, commands, trace = result
    agent, metrics = listener.agent, evidence.metrics
    last_step, last_time = scheduler.last_contextual_face
    if (evidence.is_quiet or evidence.step != scheduler.last_publish_step or
            evidence.context.utterance_position in ('slide_transition', 'silence_or_pause') or
            not 0 <= now - evidence.context.client_time_s <= POINT_MAX_AGE or
            now - scheduler.contextual_face_by_listener.get(agent.agent_id, float('-inf')) < 7.5 or
            agent.state.E < -.26 or getattr(metrics, 'avg_confidence', 0.) < .64 or
            not getattr(metrics, 'recording_intelligible', False) or
            any(getattr(metrics, flag, False) for flag in ('hesitation_only', 'unfinished_preface', 'separate_response'))):
        return result

    faces_at_point = getattr(scheduler, 'contextual_faces_at_point', (None, ()))
    joining = last_step == evidence.step
    if joining:
        if faces_at_point[0] != evidence.step or len(faces_at_point[1]) != 1 or now - last_time < POINT_JOIN_GAP:
            return result
    elif now - last_time < ROOM_FACE_GAP:
        return result

    own = [command for command in commands if command.agent_id == agent.agent_id]
    if any(command.layer == 'Face' for command in own):
        return result
    body = next((command for command in own if command.layer == 'Body'), None)
    if body and (body.selected_variation_id in BODY_SECONDS or
                 body.selected_behavior_id in ('ACT_02', 'ACT_03', 'ACT_04', 'ACT_08', 'ACT_10', 'ACT_12', 'QS_01')):
        return result
    writing = (body is not None and body.selected_behavior_id in ('ACT_01', 'ACT_09') or
               body is None and listener.action_until > now and getattr(listener, 'action', '') in ('ACT_01', 'ACT_09'))
    active_pose = getattr(listener, 'action', '')
    if body is None and listener.action_until > now and not writing and active_pose not in SERIOUS_LISTENING_POSES:
        return result

    cue = getattr(metrics, 'recording_cue', '')
    relation = getattr(metrics, 'argument_relation', '')
    strength = getattr(metrics, 'argument_strength', None)
    supported = getattr(metrics, 'supported_point', False)
    verdict = getattr(metrics, 'scored_verdict', '')
    preliminary = preliminary_appraisal(metrics)
    important = cue in VERDICT_CUES or bool(getattr(metrics, 'proposal_review', '') or
                                           getattr(metrics, 'basis_review', '') or
                                           getattr(metrics, 'design_appraisal', ''))
    if (verdict == 'doubt' or getattr(metrics, 'logical_contradiction', False) or
            getattr(metrics, 'critical_issue', False) or getattr(metrics, 'critical_content', False) or
            relation == 'unsupported' or (relation == 'limited' and strength is not None and strength <= -.12) or
            preliminary <= -.26 and agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and agent.state.V <= -.06):
        face, signal, valence = DOUBT, 'weak_or_conflicting_support', 'mild_negative'
    elif getattr(metrics, 'semantic_confusion', False) or getattr(metrics, 'comprehension_effort', False):
        exacting = agent.profile.critical_bias >= .60 and agent.state.C <= .20
        face, signal, valence = (SCRUTINY if exacting else THINKING), 'unclear_explanation', 'neutral'
    elif writing and important:
        face, signal, valence = CHECKING_NOTES, 'reviewing_recorded_point', 'neutral'
    elif verdict == 'approval' or supported and relation != 'limited' and (strength is None or strength >= 0):
        face, signal, valence = ASSENT, 'supported_claim', 'positive'
    elif preliminary > 0 and agent.profile.critical_bias < .40 and agent.state.V >= .08:
        if getattr(metrics, 'design_appraisal', '') == 'good_fit':
            face, signal, valence = ASSENT, 'design_fit_to_purpose', 'mild_positive'
        else:
            face, signal, valence = INTEREST, 'concrete_explained_mechanism', 'mild_positive'
    elif important and agent.profile.critical_bias >= SCRUTINY_BIAS_MIN:
        face, signal, valence = SCRUTINY, 'focused_on_important_point', 'neutral'
    elif cue in ('key_evidence', 'result'):
        face, signal, valence = INTEREST, 'concrete_evidence_or_result', 'neutral'
    elif (cue == 'followed_explanation' and getattr(metrics, 'understood_point', False)
          and now - evidence.context.client_time_s <= 1.8 and agent.state.E >= .15 and agent.state.C >= .04):
        face = INTEREST if agent.profile.critical_bias < .45 and agent.state.E >= .30 else ABSORBED
        signal, valence = 'following_explanation', 'neutral'
    elif (cue == 'definition' and getattr(metrics, 'understood_point', False) and
            agent.state.E >= .25 and agent.state.C >= .03):
        face, signal, valence = ABSORBED, 'following_definition', 'neutral'
    elif (cue == 'key_claim' and relation != 'grounded' or getattr(metrics, 'basis_review', '') or
          getattr(metrics, 'proposal_review', '') or getattr(metrics, 'analytical_review', False)):
        face, signal, valence = SCRUTINY, 'claim_to_review', 'neutral'
    else:
        face = None

    fitted = listener_face((face, signal, valence) if face else None, agent, metrics, important)
    if fitted is None:
        return result
    face, signal, valence = fitted
    state = agent.state
    if face == ASSENT and cue == 'result' and verdict == 'approval' and state.V >= .30 and state.E >= .18:
        face, signal = SURPRISE, 'strongly_supported_result'
    if (face == SCRUTINY and important and state.E >= .18 and state.C >= -.12 and
            ABSORBED_VALENCE[0] <= state.V < ABSORBED_VALENCE[1] and
            (getattr(metrics, 'proposal_review', '') or getattr(metrics, 'basis_review', ''))):
        face = ABSORBED if SCRUTINY in faces_at_point[1] or state.E >= ABSORBED_MIN_ENGAGEMENT else SCRUTINY
    strong = getattr(scheduler, 'strong_reactions', None)
    show_recognition = (strong is not None and face == ASSENT and
                        getattr(metrics, 'design_appraisal', '') == 'good_fit' and
                        state.V >= .26 and state.E >= .25 and state.C >= .03 and
                        strong.available(listener, RECOGNITION, now))
    if show_recognition:
        face, signal = RECOGNITION, 'concrete_design_fit'
    show_scowl = (strong is not None and face == DOUBT and state.V <= -.30 and
                  (verdict == 'doubt' or getattr(metrics, 'critical_issue', False) or
                   getattr(metrics, 'logical_contradiction', False)) and strong.available(listener, SCOWL, now))
    if show_scowl:
        face, signal = SCOWL, 'specific_contradiction_or_weak_support'
    show_sidelong = (strong is not None and face == DOUBT and verdict == 'doubt' and
                     relation in ('unsupported', 'limited') and agent.profile.critical_bias >= .46 and
                     state.V <= .12 and now - evidence.context.client_time_s <= 2.2 and
                     strong.available(listener, SIDELONG_DOUBT, now))
    if show_sidelong:
        face, signal = SIDELONG_DOUBT, 'questioning_weak_support'
    if joining and (not important or face == faces_at_point[1][0] or
                    not ({face, faces_at_point[1][0]} & REVIEW_FACES)):
        return result

    # Distribute the evaluative looks towards the more analytical listeners.
    if face in REVIEW_FACES and face != ABSORBED and not writing and agent.profile.critical_bias < (.42 if face in (DOUBT, SCOWL) else .32):
        return result
    command = UnityCommand(agent_id=agent.agent_id, start_time=body.start_time if body else now, layer='Face',
        action_id='face.' + face.split('.', 1)[1], duration=3.4 if show_scowl or show_recognition or show_sidelong else 2.4,
        sync_group=body.sync_group if body else uuid4(), selected_behavior_id=face.split('.')[0],
        selected_variation_id=face, priority=max(63, body.priority + 1) if body else 56,
        blend_mode='additive', intensity=.87 if face in (INTEREST, ASSENT) else .90 if face == ABSORBED else .94)
    if show_scowl or show_recognition or show_sidelong:
        strong.last_variant[agent.agent_id, face] = strong.last_strong[agent.agent_id] = now
    scheduler.last_contextual_face = evidence.step, now
    scheduler.contextual_face_by_listener[agent.agent_id] = now
    scheduler.contextual_faces_at_point = (evidence.step, (*faces_at_point[1], face) if joining else (face,))
    if not commands:
        decision.no_op_reason = None
        trace.input_feature_code = 'contextual_micro_expression'
        trace.intended_trigger = 'speech_context_expression'
        trace.selected_valence = valence
    if evidence.step not in trace.evidence_steps:
        trace.evidence_steps.append(evidence.step)
    trace.mapping_rule_id.append(f'contextual_face:{signal}:{face}')
    return decision, [*commands, command], trace
