"""Separate the presentation delivery cue from the listener's appraisal of the content."""

from functools import wraps


OPEN_EVIDENCE_GAPS = {
    'open_grounds': -.27,
    'claim_scope': -.23,
    'measurement_to_inference': -.30,
    'method_assumption': -.26,
    'unverified_design_effect': -.32,
}


def supported_evidence(metrics):
    return (getattr(metrics, 'supported_point', False) and getattr(metrics, 'avg_confidence', 0.) >= .75 and
            getattr(metrics, 'argument_relation', '') not in ('limited', 'unsupported') and
            not any(getattr(metrics, signal, False) for signal in ('basis_review', 'critical_issue',
                    'critical_content', 'semantic_confusion', 'logical_contradiction', 'separate_response')))


def clear_rebuttal(metrics):
    """Strong negative evidence requires a specific unsupported inference or an explicit contradiction."""
    if getattr(metrics, 'avg_confidence', 0.) < .80:
        return False
    if getattr(metrics, 'logical_contradiction', False):
        return True
    strength = getattr(metrics, 'argument_strength', None)
    return (getattr(metrics, 'scored_verdict', '') == 'doubt' and
            getattr(metrics, 'critical_issue', False) and strength is not None and strength <= -.48)


def salient_followed_point(metrics):
    return (getattr(metrics, 'recording_intelligible', False)
            and getattr(metrics, 'avg_confidence', 0.) >= .72
            and getattr(metrics, 'understood_point', False)
            and getattr(metrics, 'recording_cue', '') in ('key_claim', 'key_evidence', 'result')
            and not any(getattr(metrics, flag, False) for flag in (
                'hesitation_only', 'unfinished_preface', 'semantic_confusion', 'separate_response')))


def preliminary_appraisal(metrics):
    """A specific mechanism or an identifiable gap can matter before a full verdict."""
    design = getattr(metrics, 'design_appraisal', '')
    if (not getattr(metrics, 'recording_intelligible', False) or
            (not getattr(metrics, 'understood_point', False) and not design) or
            getattr(metrics, 'avg_confidence', 0.) < .72 or
            any(getattr(metrics, flag, False) for flag in (
                'hesitation_only', 'unfinished_preface', 'separate_response')) or
            (getattr(metrics, 'semantic_confusion', False) and design != 'specific_concern')):
        return 0.
    basis = getattr(metrics, 'basis_review', '')
    if design == 'specific_concern':
        return -.44
    if design == 'good_fit' and basis not in OPEN_EVIDENCE_GAPS:
        return .42
    if basis in OPEN_EVIDENCE_GAPS:
        return OPEN_EVIDENCE_GAPS[basis]
    if (basis == 'mechanism_to_outcome' and
            (getattr(metrics, 'proposal_review', '') == 'implementation' or
             getattr(metrics, 'recording_cue', '') in ('key_claim', 'key_evidence')) and
            getattr(metrics, 'argument_relation', '') not in ('unsupported', 'limited')):
        return .28
    return 0.


def install_study_appraisal(pipeline, scheduler, state_engine, *, enabled):
    base_delta = getattr(pipeline.compute_study_speech_delta, '__wrapped__', pipeline.compute_study_speech_delta)
    base_update = getattr(scheduler.update_audience_state, '__wrapped__', scheduler.update_audience_state)

    @wraps(base_delta)
    def speech_delta(evaluation, metrics):
        # Looking away can weaken attention. It supplies no evidence about the argument.
        delivery = evaluation.delivery.model_copy(update={'gaze_delivery': .28 * evaluation.delivery.gaze_delivery})
        result = base_delta(evaluation.model_copy(update={'delivery': delivery}), metrics)
        content = result.content
        valence = content.V
        engagement, clarity = result.common.E, result.common.C
        verdict = getattr(metrics, 'scored_verdict', '')
        preliminary = preliminary_appraisal(metrics)
        if (getattr(metrics, 'recording_intelligible', False) and
                (not getattr(metrics, 'separate_response', False) or getattr(metrics, 'clarification_appraisal', False))):
            if getattr(metrics, 'logical_contradiction', False):
                valence = min(-.80, valence)
            elif clear_rebuttal(metrics):
                valence = min(-.72, valence)
            elif (verdict == 'doubt' or getattr(metrics, 'critical_issue', False) or
                  getattr(metrics, 'critical_content', False)):
                valence = min(-.60, valence)
            elif getattr(metrics, 'design_appraisal', '') == 'specific_concern' and preliminary < 0:
                valence = min(preliminary, valence)
            elif verdict == 'approval':
                valence = max(.60, valence)
            else:
                strength = getattr(metrics, 'argument_strength', None)
                limited_support = (getattr(metrics, 'argument_relation', '') == 'limited' and
                                   getattr(metrics, 'avg_confidence', 0.) >= .75 and
                                   strength is not None and strength <= -.19)
                if getattr(metrics, 'validation_gap', False) or limited_support:
                    valence = min(-.45, valence)
                elif supported_evidence(metrics) and valence >= -.08:
                    # A completed, explicitly supported argument can outrank a weak prior.
                    # Generic understanding alone cannot take this path.
                    valence = max(.56, valence)
                else:
                    if abs(valence) < .08 or (valence * preliminary >= 0 and abs(preliminary) > abs(valence)):
                        valence = preliminary or valence
            if (valence < -.20 and evaluation.confidence < .40 and not verdict and preliminary >= 0 and
                    not any(getattr(metrics, flag, False) for flag in (
                        'logical_contradiction', 'critical_issue', 'critical_content', 'validation_gap'))):
                valence = -.20
            followed = salient_followed_point(metrics)
            if followed or preliminary or verdict:
                # Understanding is independent of agreeing, and an objection can also keep a listener engaged.
                engagement = max(engagement, .37)
            if getattr(metrics, 'semantic_confusion', False):
                clarity = min(clarity, -.56)
            elif getattr(metrics, 'comprehension_effort', False):
                clarity = min(clarity, -.29)
            elif followed:
                clarity = max(clarity, .40)
        return result.model_copy(update={
            'common': result.common.model_copy(update={'E': engagement, 'V': .85 * valence, 'C': clarity}),
            'content': content.model_copy(update={'V': valence}),
            'delivery': result.delivery.model_copy(update={'V': 0.0}),
        })

    @wraps(base_update)
    def update(agent, delta, topic_interest, prior_knowledge, *, study_population=False, **options):
        state, sensitivity = base_update(agent, delta, topic_interest, prior_knowledge,
                                         study_population=study_population, **options)
        evidence = options.get('content_valence', 0.)
        seconds = options.get('speech_duration_s')
        if study_population and seconds and seconds > 0:
            changes = {}
            for axis, threshold, multiplier in (('E', .30, 1.65), ('C', .28, 1.85)):
                if abs(getattr(delta, axis)) >= threshold:
                    prior = getattr(agent.state, axis)
                    observed = getattr(state, axis)
                    changes[axis] = min(1., max(-1., prior + multiplier * (observed - prior)))
            # A clear content judgment should register even in a short capture.
            if abs(evidence) >= .38:
                seconds = max(seconds, 2.5)
            standard = 1.15 * (agent.profile.critical_bias - .34)
            # Evidence strength sets revision speed. The earlier impression affects the
            # starting point, without making an initially favorable reviewer overshoot a neutral one.
            base_retention = (.30 if evidence <= -.68 else .40 if evidence <= -.38 else
                              .22 if evidence >= .42 else .55 if abs(evidence) >= .23 else .60)
            retain, target = ((base_retention ** (seconds / 2.5), max(-1., min(1., evidence - standard * abs(evidence))))
                              if abs(evidence) >= .08 else (.5 ** (seconds / 60.), 0.))
            state = state.model_copy(update={**changes, 'V': retain * agent.state.V + (1. - retain) * target})
        return state, sensitivity

    pipeline.compute_study_speech_delta = state_engine.compute_study_speech_delta = speech_delta if enabled else base_delta
    updater = update if enabled else base_update
    pipeline.update_audience_state = scheduler.update_audience_state = state_engine.update_audience_state = updater
