ANALYTICAL_BIAS_MIN = .40
SCRUTINY_BIAS_MIN = .50
CONCRETE_REVIEW_BASES = frozenset(('claim_scope', 'measurement_to_inference', 'method_assumption', 'open_grounds',
                                  'unverified_design_effect'))
VERDICT_CUES = frozenset(('key_claim', 'key_evidence', 'result'))
SCORED_REVIEW_BASES = CONCRETE_REVIEW_BASES | {'mechanism_to_outcome', 'comparison_design'}


def scored_verdict(cer, support, *, relation, basis, cue, supported):
    """Use a grounded semantic judgment as well as the available numeric scores."""
    scores = [score for score in (cer, support) if score is not None]
    if relation == 'unsupported':
        return 'doubt'
    if (scores and relation != 'grounded' and min(scores) <= -.19 and
            (basis in SCORED_REVIEW_BASES or len(scores) == 2 and cue in VERDICT_CUES)):
        return 'doubt'
    # A grounded qualitative judgment is sufficient when the scores do not disagree.
    if (relation == 'grounded' or supported and relation != 'limited' and cue in VERDICT_CUES) and all(
            score >= 0 for score in scores):
        return 'approval'
    if (relation != 'limited' and scores and min(scores) >= .08 and
            (supported or len(scores) == 2 and max(scores) >= .15)):
        return 'approval'
    return ''


def open_proposal_review(metrics):
    """An assessed proposal still being weighed, without a grounded conclusion."""
    return bool(getattr(metrics, 'proposal_review', '')) and getattr(metrics, 'argument_relation', '') != 'grounded'


def listener_appraisal(metrics, agent):
    """Evaluate the available grounds against this listener's evidence standard."""
    strength = getattr(metrics, 'argument_strength', None)
    if strength is None:
        return None
    return strength - .75 * (agent.profile.critical_bias - .34)


def appraisal_stance(metrics, agent):
    appraisal = listener_appraisal(metrics, agent)
    if appraisal is None:
        return None
    relation = getattr(metrics, 'argument_relation', '')
    if relation == 'limited':
        return ('mild_doubt' if agent.profile.critical_bias >= SCRUTINY_BIAS_MIN and appraisal <= -.05
                else 'reserved')
    if appraisal >= .13 and metrics.argument_strength >= .08 and relation != 'unsupported':
        return 'approval'
    if appraisal <= -.16 and metrics.argument_strength <= .02 and relation != 'grounded':
        return 'critical'
    return 'reserved'
