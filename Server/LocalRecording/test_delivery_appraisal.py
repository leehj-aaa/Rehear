import json
from types import SimpleNamespace

import httpx
import pytest

from delivery_appraisal import delivery_cue, delivery_valence
from jev_provider import JevEvaluation
from study_appraisal import install_study_appraisal


@pytest.mark.parametrize('persona', [True, False])
def test_delivery_evidence_moves_valence_through_the_scheduler(monkeypatch, persona):
    from odi.EVC import pipeline, reaction_scheduler, session_store, state_engine
    from odi.EVC.schema import MtDtEvaluation, SmartStartOptions, SpeechMetrics

    for module, fields in (
        (pipeline, ('compute_state_delta', 'compute_study_speech_delta', 'update_audience_state')),
        (state_engine, ('compute_state_delta', 'compute_study_speech_delta', 'update_audience_state', 'initialize_audiences')),
        (reaction_scheduler, ('update_audience_state',)),
        (session_store, ('initialize_audiences',)),
    ):
        for field in fields:
            monkeypatch.setattr(module, field, getattr(module, field))
    install_study_appraisal(pipeline, reaction_scheduler, state_engine, enabled=persona)
    evaluation = MtDtEvaluation.model_validate({
        'move': 'Results', 'segment_note': 'A recorded pilot observation.', 'short_reason': '',
        'content': dict(organization=.2, supporting_material=0., central_message=.2, cer_validity=0.),
        'delivery': dict(language_clarity=-.6, vocal_delivery=-.8, gaze_delivery=-.8, slide_speech_alignment=-.8),
        'missing_inputs': ['supporting_material', 'cer_validity'],
    })
    metrics = SpeechMetrics(duration_s=2.5, word_count=12, speech_rate_wps=4.8, pause_count=0,
        pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=-.8)
    options = SmartStartOptions(presentation_title='Delivery evidence', audience_count=10)
    agent = state_engine.initialize_audiences(options, 7)[0]

    def review(label):
        assessed = evaluation.model_copy(update={'short_reason': delivery_cue(label, .95, .95)})
        delta = pipeline.compute_study_speech_delta(assessed, metrics)
        state, _ = reaction_scheduler.update_audience_state(agent, delta.common.model_copy(), .5, .5,
            study_population=True, speech_duration_s=metrics.duration_s, content_valence=delta.content.V)
        return delta, state

    positive, accepted = review('transparent')
    absent, baseline = review('unobserved')
    negative, questioned = review('misleading')
    assert [delta.delivery.V for delta in (positive, absent, negative)] == [1., 0., -1.]
    assert [delta.common.V for delta in (positive, absent, negative)] == [.15, 0., -.15]
    assert positive.content.V == absent.content.V == negative.content.V == 0.
    assert accepted.V > baseline.V > questioned.V
    assert (accepted.E, accepted.C) == (baseline.E, baseline.C) == (questioned.E, questioned.C)
    assert pipeline.compute_state_delta(evaluation).common.V == 0.
    assert pipeline.compute_state_delta(evaluation.model_copy(update={
        'short_reason': 'evidence_transparency:transparent'})).common.V == .15


@pytest.mark.parametrize('recognition, expected', [(.94, 1.), (.60, 0.)])
def test_jev_carries_only_reliably_recognized_delivery_evidence(recognition, expected):
    def respond(request):
        body = json.loads(request.content)
        question = body['questions']['evidence_transparency']
        assert 'specific evidence' in question['instructions']
        assert list(question['criteria']) == ['transparent', 'misleading', 'unobserved']
        selected = {
            'move': 'Results', 'evidence_unit': 'completed_content', 'humor': 'ordinary_speech',
            'listener_point': 'understood', 'listener_comprehension': 'clear_point',
            'recording': 'none', 'evidence_transparency': 'transparent',
        }
        return httpx.Response(200, json={'answers': {
            field: {'type': 'choice', 'choice': choice, 'confidence': .95,
                    'probabilities': {level: float(level == choice) for level in rubric['criteria']}}
            for field, rubric in body['questions'].items()
            for choice in (selected.get(field, next(reversed(rubric['criteria']))),)
        }})

    with httpx.Client(transport=httpx.MockTransport(respond)) as client:
        result = JevEvaluation(client, 'fixture-key', 'fixture').evaluate({
            'latest_speech': 'The four responses I just showed come from the pilot interviews.',
            'speech_metrics': {'avg_confidence': recognition}, 'utterance_position': 'utterance_boundary',
        })
    assert delivery_valence(result.short_reason) == expected


def test_qwen_retains_delivery_evidence_separately_from_content(monkeypatch):
    from odi.EVC import evaluation, question_generation, report_generation, report_service
    import qwen_provider

    def respond(schema, prompt, state, **kwargs):
        assert 'Evaluate evidence_transparency separately from the content scores' in prompt
        return schema(move='Results', scores=[0.] * 6, missing_inputs=['supporting_material', 'cer_validity'],
                      evidence_transparency='misleading', evidence_transparency_confidence=.95)

    monkeypatch.setattr(qwen_provider, 'generate', respond)
    for module, field in ((evaluation, 'OpenAISegmentEvaluationProvider'),
                          (question_generation, 'OpenAIQuestionGenerationProvider'),
                          (report_generation, 'OpenAIReportInsightProvider'),
                          (report_service, 'build_report_insight_payload')):
        monkeypatch.setattr(module, field, getattr(module, field))
    qwen_provider.install(SimpleNamespace(), None, qwen_provider.live_evaluation_schema())
    result = evaluation.OpenAISegmentEvaluationProvider().evaluate({
        'latest_speech': 'These were final results, not pilot observations.',
        'current_slide': {'text': 'Preliminary pilot observations'},
        'speech_metrics': {'avg_confidence': .95},
    })
    assert delivery_valence(result.short_reason) == -1.
    assert result.content.supporting_material == result.content.cer_validity == 0.
