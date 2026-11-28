import json

import httpx

from jev_provider import JevEvaluation


def test_live_evidence_policy_distinguishes_missing_and_weak_inputs():
    requests = []

    def respond(request):
        body = json.loads(request.content)
        questions = body['questions']
        requests.append(questions)
        selected = {
            'move': 'Results',
            'evidence_unit': 'completed_content',
            'humor': 'ordinary_speech',
            'listener_point': 'supported',
            'listener_comprehension': 'clear_point',
            'recording': 'none',
            'confusion': 'no_confusion',
            'clarification': 'skip',
            'argument_relation': 'grounded',
            'supporting_material': 'weak',
            'cer_validity': 'good',
            'language_clarity': 'adequate',
            'slide_speech_alignment': 'good',
            'evidence_supporting_material': 'observable_gap',
            'evidence_cer_validity': 'slide_visual',
            'evidence_language_clarity': 'speech',
            'evidence_slide_speech_alignment': 'unobservable',
        }
        return httpx.Response(200, json={'answers': {
            field: {'type': 'choice', 'choice': choice, 'confidence': .90,
                    'probabilities': {level: float(level == choice) for level in question['criteria']}}
            for field, question in questions.items()
            for choice in (selected.get(field, next(iter(question['criteria']))),)
        }})

    payload = {'latest_speech': 'We measured five cases and concluded the intervention works for all presenters.',
               'utterance_position': 'utterance_boundary'}
    with httpx.Client(transport=httpx.MockTransport(respond)) as client:
        result = JevEvaluation(client, 'fixture-key', 'fixture', evidence_linked=True).evaluate(payload)
    assert len(requests) == 1
    questions = requests[0]
    assert 'sequence and connections among the procedures' in questions['organization']['instructions']
    assert 'relevance and sufficiency of observations or data' in questions['supporting_material']['instructions']
    assert 'clarity and scope of the objective' in questions['central_message']['instructions']
    assert 'whether the data justify the stated conclusion' in questions['cer_validity']['instructions']
    assert 'or while the argument is still unfolding' in questions['cer_validity']['instructions']
    assert 'First determine the function' not in questions['language_clarity']['instructions']
    assert 'slide_visual' not in requests[0]['evidence_cer_validity']['criteria']
    assert result.content.supporting_material == -.5
    assert result.content.cer_validity == result.delivery.slide_speech_alignment == result.delivery.language_clarity == 0
    assert 'cer_validity' in result.missing_inputs
    assert 'slide_speech_alignment' in result.missing_inputs
    assert 'language_clarity' not in result.missing_inputs
    assert 'cer_validity=invalid_output' in result.short_reason
    assert 'slide_speech_alignment=unobservable' in result.short_reason
    assert 'speech_point:approval' not in result.short_reason
