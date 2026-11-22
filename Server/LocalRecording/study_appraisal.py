"""Separate the presentation delivery cue from the listener's appraisal of the content."""

from functools import wraps


def supported_evidence(metrics):
    return (getattr(metrics, 'supported_point', False) and getattr(metrics, 'avg_confidence', 0.) >= .75 and
            getattr(metrics, 'argument_relation', '') not in ('limited', 'unsupported') and
            not any(getattr(metrics, signal, False) for signal in ('basis_review', 'critical_issue',
                    'critical_content', 'semantic_confusion', 'logical_contradiction', 'separate_response')))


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
        verdict = getattr(metrics, 'scored_verdict', '')
        if (getattr(metrics, 'recording_intelligible', False) and
                (not getattr(metrics, 'separate_response', False) or getattr(metrics, 'clarification_appraisal', False))):
            if getattr(metrics, 'logical_contradiction', False):
                valence = min(-.80, valence)
            elif (verdict == 'doubt' or getattr(metrics, 'critical_issue', False) or
                  getattr(metrics, 'critical_content', False)):
                valence = min(-.60, valence)
            elif verdict == 'approval':
                valence = max(.60, valence)
            else:
                strength = getattr(metrics, 'argument_strength', None)
                limited_support = (getattr(metrics, 'argument_relation', '') == 'limited' and
                                   getattr(metrics, 'avg_confidence', 0.) >= .75 and
                                   strength is not None and strength <= -.19)
                if getattr(metrics, 'validation_gap', False) or limited_support:
                    valence = min(-.45, valence)
                elif supported_evidence(metrics) and valence >= 0:
                    valence = max(.45, valence)
        return result.model_copy(update={
            'common': result.common.model_copy(update={'V': .85 * valence}),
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
            # A clear content judgment should register even in a short capture.
            if abs(evidence) >= .38:
                seconds = max(seconds, 2.5)
            standard = 1.15 * (agent.profile.critical_bias - .34)
            retain, target = ((.60 ** (seconds / 2.5), max(-1., min(1., evidence - standard * abs(evidence))))
                              if abs(evidence) >= .08 else (.5 ** (seconds / 60.), 0.))
            state = state.model_copy(update={'V': retain * agent.state.V + (1. - retain) * target})
        return state, sensitivity

    pipeline.compute_study_speech_delta = state_engine.compute_study_speech_delta = speech_delta if enabled else base_delta
    updater = update if enabled else base_update
    pipeline.update_audience_state = scheduler.update_audience_state = state_engine.update_audience_state = updater
