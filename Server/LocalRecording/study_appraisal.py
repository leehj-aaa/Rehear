"""Combine content and observable delivery cues in the local audience model."""

from functools import wraps

from delivery_appraisal import DELIVERY_VALENCE_WEIGHT, delivery_valence


STUDY_STATE_VERSION = 'persona-weighted-speech-v17'
SEGMENT_STATE_VERSION = 'segment-v4'
STUDY_INTEREST_OFFSETS = (-.28, -.20, -.12, -.065, -.02, .02, .065, .12, .20, .28)
STUDY_KNOWLEDGE_OFFSETS = (-.24, -.17, -.11, -.06, -.02, .02, .06, .11, .17, .24)
VALENCE_EVIDENCE_THRESHOLD = .08
STRONG_EVIDENCE_RETENTION = .30
STRONG_EVIDENCE_SECONDS = 2.5

OPEN_EVIDENCE_GAPS = {
    'open_grounds': -.27,
    'claim_scope': -.23,
    'measurement_to_inference': -.30,
    'method_assumption': -.26,
    'unverified_design_effect': -.32,
}


def supported_evidence(metrics):
    return (getattr(metrics, 'positive_appraisal_reliable', True) and
            getattr(metrics, 'supported_point', False) and getattr(metrics, 'avg_confidence', 0.) >= .75 and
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
    from odi.EVC import behavior_engine, session_store
    from odi.EVC.schema import AudienceState, StateDeltaBreakdown, StateSensitivity, clamp
    from pydantic import Field

    class PersonaSpeechDelta(AudienceState):
        content_engagement: float = Field(exclude=True)
        delivery_engagement: float = Field(exclude=True)
        content_clarity: float = Field(exclude=True)
        delivery_clarity: float = Field(exclude=True)
        has_content_engagement: bool = Field(default=True, exclude=True)
        has_delivery_engagement: bool = Field(default=True, exclude=True)
        has_content_clarity: bool = Field(default=True, exclude=True)
        has_delivery_clarity: bool = Field(default=True, exclude=True)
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
    base_critical_preference = getattr(behavior_engine.critical_preference, '__wrapped__',
                                       behavior_engine.critical_preference)

    @wraps(base_critical_preference)
    def critical_preference(agent, *, critical):
        if critical and behavior_engine.classify_level(agent.state.V) != 'high':
            return .50 * (agent.profile.critical_bias - state_engine.STUDY_MEDIAN_CRITICAL_BIAS)
        return 0.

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
                agent.state = AudienceState(E=profile.topic_interest - .50, V=0.,
                                            C=profile.prior_knowledge - .50)
        return agents

    def weighted_inputs(content, delivery, weight, has_content, has_delivery):
        if has_content and has_delivery:
            return weight * content + (1. - weight) * delivery
        if has_content:
            return content
        return delivery if has_delivery else 0.

    @wraps(base_delta)
    def speech_delta(evaluation, metrics):
        missing = set(evaluation.missing_inputs)
        confidence = min(evaluation.confidence, metrics.avg_confidence)
        negative_weight = .8 * (.55 + .45 * confidence)
        if metrics.word_count < 10 or 'complete_sentence' in missing:
            negative_weight *= .75

        def weighted_score(values, weights, *, measured=()):
            total = available_weight = 0.
            for name, weight in weights.items():
                if name in missing:
                    continue
                value = getattr(values, name)
                if value < 0. and name not in measured:
                    value *= negative_weight
                total += weight * value
                available_weight += weight
            return (total / available_weight, True) if available_weight else (0., False)

        content_e, has_content_e = weighted_score(evaluation.content, {'organization': .5, 'central_message': .5})
        content_c, has_content_c = weighted_score(evaluation.content, {
            'organization': 1., 'supporting_material': .5, 'central_message': 1., 'cer_validity': .5,
        })
        content_v, _ = weighted_score(evaluation.content, {'supporting_material': 1., 'cer_validity': 1.})
        delivery_e, has_delivery_e = weighted_score(evaluation.delivery, {
            'language_clarity': .5, 'vocal_delivery': 1., 'gaze_delivery': .28,
        }, measured=('vocal_delivery', 'gaze_delivery'))
        delivery_c, has_delivery_c = weighted_score(evaluation.delivery, {
            'language_clarity': 1., 'slide_speech_alignment': 1.,
        })
        content = AudienceState(E=content_e, V=content_v, C=content_c)
        valence = content.V
        engagement_floor = clarity_floor = -1.
        clarity_ceiling = 1.
        verdict = getattr(metrics, 'scored_verdict', '')
        preliminary = preliminary_appraisal(metrics)
        has_negative_evidence = False
        followed = False
        if (getattr(metrics, 'recording_intelligible', False) and
                (not getattr(metrics, 'separate_response', False) or getattr(metrics, 'clarification_appraisal', False))):
            strength = getattr(metrics, 'argument_strength', None)
            limited_support = (getattr(metrics, 'argument_relation', '') == 'limited' and
                               getattr(metrics, 'avg_confidence', 0.) >= .75 and
                               strength is not None and strength <= -.19)
            has_negative_evidence = (verdict == 'doubt' or preliminary < 0. or limited_support or
                                     any(getattr(metrics, flag, False) for flag in (
                                         'logical_contradiction', 'critical_issue', 'critical_content', 'validation_gap')))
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
                if getattr(metrics, 'validation_gap', False) or limited_support:
                    valence = min(-.45, valence)
                elif supported_evidence(metrics) and valence >= -.08:
                    # A completed, explicitly supported argument can outrank a weak prior.
                    # Generic understanding alone cannot take this path.
                    valence = max(.56, valence)
                else:
                    if abs(valence) < .08 or (valence * preliminary >= 0 and abs(preliminary) > abs(valence)):
                        valence = preliminary or valence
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
        # A low rubric score contributes to a negative view only with assessable evidence of a weakness.
        if valence < 0. and not has_negative_evidence:
            valence = 0.
        if not getattr(metrics, 'positive_appraisal_reliable', True):
            valence = min(0., valence)
        transparency = delivery_valence(evaluation.short_reason)
        delivery = AudienceState(E=delivery_e, V=transparency, C=delivery_c)
        return StateDeltaBreakdown(
            common=PersonaSpeechDelta(
                E=max(weighted_inputs(content.E, delivery.E, .5, has_content_e, has_delivery_e), engagement_floor),
                V=clamp(valence + DELIVERY_VALENCE_WEIGHT * transparency),
                C=clamp(weighted_inputs(content.C, delivery.C, .5, has_content_c, has_delivery_c), clarity_floor, clarity_ceiling),
                content_engagement=content.E,
                delivery_engagement=delivery.E,
                content_clarity=content.C,
                delivery_clarity=delivery.C,
                has_content_engagement=has_content_e,
                has_delivery_engagement=has_delivery_e,
                has_content_clarity=has_content_c,
                has_delivery_clarity=has_delivery_c,
                delivery_valence=transparency,
                engagement_floor=engagement_floor,
                clarity_floor=clarity_floor,
                clarity_ceiling=clarity_ceiling,
            ),
            content=content.model_copy(update={'V': valence}),
            delivery=delivery,
        )

    def target_from_input(baseline, signal):
        span = 1. - baseline if signal >= 0 else 1. + baseline
        return clamp(baseline + span * signal)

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
            engagement_input = max(delta.engagement_floor, weighted_inputs(
                delta.content_engagement, delta.delivery_engagement, interest,
                delta.has_content_engagement, delta.has_delivery_engagement))
            engagement_input = clamp(engagement_input - delta.engagement_penalty, -1., delta.engagement_ceiling)
            clarity_input = clamp(weighted_inputs(
                delta.content_clarity, delta.delivery_clarity, knowledge,
                delta.has_content_clarity, delta.has_delivery_clarity),
                delta.clarity_floor, delta.clarity_ceiling)

        base_retention = .65 ** (seconds / 8.)
        engagement_baseline = interest - .50
        engagement_target = target_from_input(engagement_baseline, engagement_input)
        engagement = base_retention * agent.state.E + (1. - base_retention) * engagement_target

        attention_loss = max(0., engagement_baseline - agent.state.E) / (1. + engagement_baseline)
        clarity_gain = 1. - attention_loss if clarity_input > 0 else 1.
        clarity_target = target_from_input(knowledge - .50, clarity_input * clarity_gain)
        clarity = base_retention * agent.state.C + (1. - base_retention) * clarity_target
        sensitivity = StateSensitivity(
            E=1.,
            C=max(.6, clarity_gain),
            V=1.,
        )

        evidence = clamp(content_evidence + delivery_adjustment)
        if abs(evidence) >= VALENCE_EVIDENCE_THRESHOLD:
            magnitude = abs(content_evidence)
            bias_offset = bias - state_engine.STUDY_MEDIAN_CRITICAL_BIAS
            adjusted_content = content_evidence - bias_offset * magnitude * (1. - magnitude)
            strength = (abs(evidence) - VALENCE_EVIDENCE_THRESHOLD) / (1. - VALENCE_EVIDENCE_THRESHOLD)
            retain = (base_retention ** (1. - strength) *
                      STRONG_EVIDENCE_RETENTION ** (seconds * strength / STRONG_EVIDENCE_SECONDS))
            target = clamp(adjusted_content + delivery_adjustment)
        else:
            retain, target = base_retention, 0.
        state = AudienceState(E=engagement, C=clarity, V=retain * agent.state.V + (1. - retain) * target)
        return state, sensitivity

    state_engine.initialize_audiences = session_store.initialize_audiences = initialize if enabled else base_initialize
    pipeline.compute_state_delta = state_engine.compute_state_delta = segment_delta
    pipeline.compute_study_speech_delta = state_engine.compute_study_speech_delta = (
        speech_delta if enabled else weighted_segment_delta)
    updater = update if enabled else base_update
    pipeline.update_audience_state = scheduler.update_audience_state = state_engine.update_audience_state = updater
    behavior_engine.critical_preference = critical_preference if enabled else base_critical_preference
