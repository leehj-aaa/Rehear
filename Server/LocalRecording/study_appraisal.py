"""Combine content and observable delivery cues in the local audience model."""

from functools import wraps

from delivery_appraisal import DELIVERY_VALENCE_WEIGHT, delivery_valence


STUDY_STATE_VERSION = 'persona-weighted-speech-v13'
SEGMENT_STATE_VERSION = 'segment-v4'
STUDY_INTEREST_OFFSETS = (-.28, -.20, -.12, -.065, -.02, .02, .065, .12, .20, .28)
STUDY_KNOWLEDGE_OFFSETS = (-.24, -.17, -.11, -.06, -.02, .02, .06, .11, .17, .24)
WEAK_SUPPORT_LIMIT = .38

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
            getattr(metrics, 'argument_relation', '') not in ('unsupported', 'limited')):
        return (.28 if getattr(metrics, 'proposal_review', '') == 'implementation' or
                getattr(metrics, 'recording_cue', '') in ('key_claim', 'key_evidence') else .20)
    return 0.


def initial_appraisal(critical_bias):
    """A small prior for a listener's initial receptiveness."""
    return max(-.06, min(.06, .26 * (.40 - critical_bias)))


def spread_trait(agents, field, center, offsets):
    # Keep the room's selected mean and the seeded, independently assigned ranks.
    ranked = sorted(agents, key=lambda agent: getattr(agent.profile, field))
    scale = 2. * min(center, 1. - center)
    for agent, offset in zip(ranked, offsets):
        setattr(agent.profile, field, center + scale * offset)


def constrain_engagement(delta, *, penalty=0., ceiling=1., **updates):
    """Apply the same delivery constraint to shared and agent-specific engagement."""
    updates['E'] = max(-1., min(ceiling, delta.E - penalty))
    if hasattr(delta, 'engagement_ceiling'):
        updates['engagement_ceiling'] = max(-1., min(ceiling, delta.engagement_ceiling - penalty))
        updates['engagement_penalty'] = delta.engagement_penalty + penalty
    return delta.model_copy(update=updates)


def install_study_appraisal(pipeline, scheduler, state_engine, *, enabled):
    from odi.EVC import session_store
    from odi.EVC.schema import AudienceState, StateSensitivity, clamp
    from pydantic import Field

    class PersonaSpeechDelta(AudienceState):
        content_engagement: float = Field(exclude=True)
        delivery_engagement: float = Field(exclude=True)
        content_clarity: float = Field(exclude=True)
        delivery_clarity: float = Field(exclude=True)
        delivery_valence: float = Field(exclude=True)
        engagement_floor: float = Field(exclude=True)
        engagement_ceiling: float = Field(default=1., exclude=True)
        engagement_penalty: float = Field(default=0., exclude=True)
        clarity_floor: float = Field(exclude=True)
        clarity_ceiling: float = Field(exclude=True)

    base_segment_delta = getattr(pipeline.compute_state_delta, '__wrapped__', pipeline.compute_state_delta)
    base_delta = getattr(pipeline.compute_study_speech_delta, '__wrapped__', pipeline.compute_study_speech_delta)
    base_update = getattr(scheduler.update_audience_state, '__wrapped__', scheduler.update_audience_state)
    base_initialize = getattr(state_engine.initialize_audiences, '__wrapped__', state_engine.initialize_audiences)

    def with_delivery_valence(result, evaluation):
        transparency = delivery_valence(evaluation.short_reason)
        common_valence = clamp(state_engine.CONTENT_WEIGHT_IN_VALENCE * result.content.V +
                               DELIVERY_VALENCE_WEIGHT * transparency)
        return result.model_copy(update={
            'delivery': result.delivery.model_copy(update={'V': transparency}),
            'common': result.common.model_copy(update={'V': common_valence}),
        })

    @wraps(base_segment_delta)
    def segment_delta(evaluation):
        return with_delivery_valence(base_segment_delta(evaluation), evaluation)

    @wraps(base_delta)
    def weighted_segment_delta(evaluation, metrics):
        return with_delivery_valence(base_delta(evaluation, metrics), evaluation)

    @wraps(base_initialize)
    def initialize(options, seed, rngs=None):
        agents = base_initialize(options, seed, rngs=rngs)
        if len(agents) == 10:
            spread_trait(agents, 'topic_interest', options.topic_interest, STUDY_INTEREST_OFFSETS)
            spread_trait(agents, 'prior_knowledge', options.prior_knowledge, STUDY_KNOWLEDGE_OFFSETS)
            for agent in agents:
                profile = agent.profile
                agent.state = AudienceState(E=2. * profile.topic_interest - 1.,
                                            V=initial_appraisal(profile.critical_bias),
                                            C=2. * profile.prior_knowledge - 1.)
        return agents

    @wraps(base_delta)
    def speech_delta(evaluation, metrics):
        # Looking away can weaken attention. It supplies no evidence about the argument.
        delivery = evaluation.delivery.model_copy(update={'gaze_delivery': .28 * evaluation.delivery.gaze_delivery})
        result = base_delta(evaluation.model_copy(update={'delivery': delivery}), metrics)
        content = result.content
        valence = content.V
        engagement_floor = clarity_floor = -1.
        clarity_ceiling = 1.
        verdict = getattr(metrics, 'scored_verdict', '')
        preliminary = preliminary_appraisal(metrics)
        followed = False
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
                engagement_floor = .37
            if getattr(metrics, 'semantic_confusion', False):
                clarity_ceiling = -.56
            elif getattr(metrics, 'comprehension_effort', False):
                clarity_ceiling = -.29
            elif followed:
                clarity_floor = .40
        transparency = delivery_valence(evaluation.short_reason)
        return result.model_copy(update={
            'common': PersonaSpeechDelta(
                E=max(result.common.E, engagement_floor),
                V=clamp(.85 * valence + DELIVERY_VALENCE_WEIGHT * transparency),
                C=clamp(result.common.C, clarity_floor, clarity_ceiling),
                content_engagement=content.E,
                delivery_engagement=result.delivery.E,
                content_clarity=content.C,
                delivery_clarity=result.delivery.C,
                delivery_valence=transparency,
                engagement_floor=engagement_floor,
                clarity_floor=clarity_floor,
                clarity_ceiling=clarity_ceiling,
            ),
            'content': content.model_copy(update={'V': valence}),
            'delivery': result.delivery.model_copy(update={'V': transparency}),
        })

    def trait_weighted_input(content, delivery, trait, midpoint, slope):
        # Keep both sources positively weighted even at the trait extremes.
        content_weight = clamp(midpoint + slope * (trait - .5), .10, .90)
        return content_weight * content + (1. - content_weight) * delivery

    @wraps(base_update)
    def update(agent, delta, topic_interest, prior_knowledge, *, study_population=False, **options):
        content_evidence = options.get('content_valence', 0.)
        seconds = options.get('speech_duration_s')
        if not study_population or not seconds or seconds <= 0:
            return base_update(agent, delta, topic_interest, prior_knowledge,
                               study_population=study_population, **options)
        profile = agent.profile
        interest = profile.topic_interest if profile.topic_interest is not None else topic_interest
        knowledge = profile.prior_knowledge if profile.prior_knowledge is not None else prior_knowledge
        bias = profile.critical_bias
        engagement_input, clarity_input = delta.E, delta.C
        delivery_adjustment = 0.
        if isinstance(delta, PersonaSpeechDelta):
            delivery_adjustment = DELIVERY_VALENCE_WEIGHT * delta.delivery_valence
            engagement_input = max(delta.engagement_floor, trait_weighted_input(
                delta.content_engagement, delta.delivery_engagement, interest, .45, 2.))
            engagement_input = clamp(engagement_input - delta.engagement_penalty, -1., delta.engagement_ceiling)
            clarity_input = clamp(trait_weighted_input(
                delta.content_clarity, delta.delivery_clarity, knowledge, .50, 2.5),
                delta.clarity_floor, delta.clarity_ceiling)

        # A small positive cue can sustain an interested listener, while a less interested
        # listener needs a more salient point. They also lose attention at different rates.
        engagement_signal = (max(0., engagement_input - .24 * max(0., .5 - interest)) * (.50 + 1.55 * interest)
                             if engagement_input >= 0 else engagement_input * (2.15 - 1.9 * interest))
        e_retention = .65 ** (seconds / 8.)
        engagement = e_retention * agent.state.E + (1. - e_retention) * clamp(2 * interest - 1 + engagement_signal)

        # Knowledge buffers incomplete explanations. Attention also affects how much
        # of a clear explanation a listener can absorb.
        attention_loss = max(0., (-agent.state.E - .15) / .85)
        clarity_signal = (max(0., clarity_input - .25 * max(0., .5 - knowledge)) * (.65 + 1.65 * knowledge)
                          if clarity_input >= 0 else clarity_input * (2.25 - 1.9 * knowledge))
        clarity_signal -= max(0., clarity_signal) * .50 * attention_loss
        c_retention = .65 ** (seconds / (11.5 - 6. * knowledge))
        clarity = c_retention * agent.state.C + (1. - c_retention) * clamp(
            2 * knowledge - 1 + clarity_signal - .19 * attention_loss)
        sensitivity = StateSensitivity(
            E=clamp(abs(engagement_signal / engagement_input), .6, 1.4) if engagement_input else 1.,
            C=clamp(abs(clarity_signal / clarity_input), .6, 1.4) if clarity_input else 1.,
            V=1.,
        )

        # Use the combined evidence for the revision speed and the content evidence for skepticism.
        evidence = clamp(content_evidence + delivery_adjustment)
        if abs(evidence) >= .38:
            seconds = max(seconds, 2.5)
        standard = 1.15 * (bias - .34)
        # Evidence strength sets revision speed. The earlier impression affects the
        # starting point, without making an initially favorable reviewer overshoot a neutral one.
        base_retention = (.30 if evidence <= -.68 else .40 if evidence <= -.38 else
                          .22 if evidence >= .42 else .55 if abs(evidence) >= .23 else .60)
        if abs(evidence) >= .08:
            target = content_evidence - standard * abs(content_evidence)
            if 0 < content_evidence < WEAK_SUPPORT_LIMIT:
                # Reduce the reserve gradually so nearby evidence yields nearby target values.
                reserve = max(.02, .04 + .32 * (bias - .30))
                weak_support_fraction = 1. - content_evidence / WEAK_SUPPORT_LIMIT
                target = max(0., target - reserve * weak_support_fraction)
            if content_evidence < 0:
                # Lenient listeners give a weak point the benefit of the doubt. In a replayed criticised talk all
                # ten sank to V -.4..-.7 within a minute and stayed, so the room read as hostile, not critical.
                # Only listeners more lenient than the reference standard (.34) soften the verdict.
                target *= max(.45, min(1., 1. + 2. * (bias - .34)))
            revision_rate = .85 + .22 * (bias if evidence < 0 else 1. - bias)
            retain = base_retention ** (seconds * revision_rate / 2.5)
            target = clamp(target + delivery_adjustment)
        else:
            # Without new evidence an impression fades back toward neutral over about half a minute of speech.
            retain, target = .5 ** (seconds / 30.), 0.
        state = AudienceState(E=engagement, C=clarity, V=retain * agent.state.V + (1. - retain) * target)
        return state, sensitivity

    state_engine.initialize_audiences = session_store.initialize_audiences = initialize if enabled else base_initialize
    pipeline.compute_state_delta = state_engine.compute_state_delta = segment_delta
    pipeline.compute_study_speech_delta = state_engine.compute_study_speech_delta = (
        speech_delta if enabled else weighted_segment_delta)
    updater = update if enabled else base_update
    pipeline.update_audience_state = scheduler.update_audience_state = state_engine.update_audience_state = updater
