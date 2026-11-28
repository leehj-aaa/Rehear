import asyncio
import io
import json
import os
from threading import Event
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
from uuid import uuid4
import wave
from fastapi.testclient import TestClient
import httpx
from starlette.websockets import WebSocketDisconnect
import server


class RecordingServerTests(unittest.TestCase):
    @staticmethod
    def _transcription_fixture_evaluation(schema, *_args, **_kwargs):
        return schema(move='Unknown', scores=[0.] * 6, confidence=0, missing_inputs=[],
                      deliberate_humor=False, recording_cue='none')

    def setUp(self):
        # Only omit secret loading. No network/model provider is replaced or called.
        with patch.object(server, 'load_settings'):
            self.app = server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='qwen')
        # These tests count how many listeners may answer one point within short polling windows, so each
        # listener's own reaction time (covered by test_follow_gap.py) is taken out here.
        import live_speech_point
        delay = patch.object(live_speech_point, 'follow_gap', lambda agent, point, step: 0.0)
        delay.start()
        self.addCleanup(delay.stop)

    def test_health_identifies_loaded_code_and_actual_upload_policy(self):
        from odi.EVC import router, inputs
        with TestClient(self.app) as client:
            with patch.object(server, 'source_revision', return_value='edited-after-process-start'):
                health = client.get('/health').json()
            self.assertEqual(health['source_revision'], server.LOADED_SOURCE_REVISION)
            self.assertEqual(health['process_id'], os.getpid())
            self.assertEqual(health['script_path'], str(server.Path(server.__file__).resolve()))
            self.assertTrue(health['slide_upload_unlimited'])
            # A reachable server with the old route binding must fail capability checks.
            with patch.object(router, 'save_slide_upload', inputs.save_slide_upload):
                self.assertFalse(client.get('/health').json()['slide_upload_unlimited'])

    def test_qwen_live_appraisal_uses_the_classified_move_for_scoring(self):
        from odi.EVC import evaluation, question_generation, report_generation, report_service
        from qwen_provider import CONTENT_SCORE_FIELDS, install, live_evaluation_schema

        def score(schema, prompt, payload, **kwargs):
            self.assertIn('Use the same move for the move field and the content appraisal', prompt)
            self.assertIn('Purpose: organization: connection among the objectives', prompt)
            self.assertIn('Results: organization: connection between the analysis or comparison', prompt)
            self.assertIn('or while the argument is still unfolding', prompt)
            self.assertEqual(payload['latest_speech'], 'Our goal is to compare two rehearsal formats.')
            return schema(move='Purpose', scores=[.4, 0, .6, 0, .5, 0], confidence=.9,
                          missing_inputs=['supporting_material', 'cer_validity'],
                          deliberate_humor=False, recording_cue='none')

        with (patch.object(evaluation, 'OpenAISegmentEvaluationProvider'),
              patch.object(question_generation, 'OpenAIQuestionGenerationProvider'),
              patch.object(report_generation, 'OpenAIReportInsightProvider'),
              patch.object(report_service, 'build_report_insight_payload'),
              patch('qwen_provider.generate', side_effect=score) as generate):
            install(SimpleNamespace(), None, live_evaluation_schema())
            result = evaluation.OpenAISegmentEvaluationProvider().evaluate(
                {'latest_speech': 'Our goal is to compare two rehearsal formats.'})

        generate.assert_called_once()
        self.assertEqual(result.move, 'Purpose')
        self.assertEqual(list(result.content.model_dump()), list(CONTENT_SCORE_FIELDS))
        self.assertEqual(result.missing_inputs, ['supporting_material', 'cer_validity'])

    def test_large_pdf_can_start_and_retry_without_413(self):
        import pymupdf
        with pymupdf.open() as pdf:
            pdf.new_page().insert_text((72, 72), 'Large deck startup regression')
            pdf.embfile_add('padding.bin', os.urandom(26 * 1024 * 1024))
            payload = pdf.tobytes()
        self.assertGreater(len(payload), 25 * 1024 * 1024)
        with TestClient(self.app) as client:
            for attempt in range(3):
                response = client.post('/odi/xreal_rehear/evc/smart-start',
                    data={'presentation_title': 'Large PDF regression', 'seed': '7',
                          'independent_reactions': 'true'},
                    files={'slide_file': ('large.pdf', payload, 'application/pdf')})
                self.assertEqual(response.status_code, 200, response.text)
                session = response.json()
                path = '/odi/xreal_rehear/evc/sessions/' + session['session_id']
                headers = {'X-EVC-Session-Token': session['session_token']}
                record = client.get(path, headers=headers).json()
                self.assertEqual(len(record['slides']), 1)
                self.assertIn('Large deck startup regression', record['slides'][0]['text'])
                self.assertEqual(client.delete(path, headers=headers).status_code, 204)

    def test_prepared_deck_reuses_the_analysis_only_for_identical_pdf_bytes(self):
        import pymupdf
        from slide_context import extract_local_pdf

        def pdf_bytes(label):
            with pymupdf.open() as pdf:
                pdf.new_page().insert_text((72, 72), label)
                return pdf.tobytes()

        first, different = pdf_bytes('Prepared deck'), pdf_bytes('Different deck')
        start = '/odi/xreal_rehear/evc/smart-start'
        prep = '/odi/xreal_rehear/evc/prepare-study-slides'
        async def check():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(self.app), base_url='http://test') as client:
                response = await client.post(prep, files={'slide_file': ('prepared.pdf', first, 'application/pdf')})
                self.assertEqual(response.status_code, 200, response.text)
                self.assertEqual(response.json(), {'slide_count': 1})
                parsed = []
                for name, data in (('renamed.pdf', first), ('prepared.pdf', first), ('prepared.pdf', different)):
                    response = await client.post(start, data={'presentation_title': 'Prepared deck test'},
                        files={'slide_file': (name, data, 'application/pdf')})
                    self.assertEqual(response.status_code, 200, response.text)
                    self.assertEqual(response.headers['X-Rehear-Visual-Slides'], '0')
                    parsed.append(response.json())
                self.assertEqual(len({row['session_id'] for row in parsed}), 3)
                self.assertEqual(analysis.call_count, 2)
        with patch('slide_context.extract_local_pdf', wraps=extract_local_pdf) as analysis:
            asyncio.run(check())

    def test_smart_start_reports_prominent_figures_by_page(self):
        import pymupdf

        with pymupdf.open() as pdf:
            pdf.new_page().insert_text((72, 72), 'Text only')
            page = pdf.new_page()
            page.insert_text((72, 72), 'A chart')
            picture = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, 32, 32), False)
            picture.clear_with(96)
            page.insert_image(pymupdf.Rect(72, 120, 520, 530), pixmap=picture)
            page = pdf.new_page()
            page.insert_text((72, 72), 'A visual example')
            colors = bytes(channel for y in range(64) for x in range(64)
                           for channel in (x * 4, y * 4, ((x + y) * 3) % 256))
            picture = pymupdf.Pixmap(pymupdf.csRGB, 64, 64, colors, False)
            page.insert_image(pymupdf.Rect(40, 114, 555, 804), pixmap=picture, keep_proportion=False)
            payload = pdf.tobytes()

        path = '/odi/xreal_rehear/evc/smart-start'
        async def check():
            async with httpx.AsyncClient(transport=httpx.ASGITransport(self.app), base_url='http://test') as client:
                response = await client.post(path, data={'presentation_title': 'Slide photo'},
                    files={'slide_file': ('photo.pdf', payload, 'application/pdf')})
                self.assertEqual(response.status_code, 200, response.text)
                self.assertEqual(response.headers.get('X-Rehear-Visual-Slides'), '011')
                self.assertEqual(response.headers.get('X-Rehear-Image-Led-Slides'), '001')
                response = await client.post(path, data={'presentation_title': 'Without a PDF'})
                self.assertEqual(response.status_code, 200, response.text)
                self.assertNotIn('X-Rehear-Visual-Slides', response.headers)
                self.assertNotIn('X-Rehear-Image-Led-Slides', response.headers)

        asyncio.run(check())

    def test_flattened_study_deck_distinguishes_title_and_diagrams(self):
        import pymupdf
        from slide_context import has_slide_figure

        with pymupdf.open(server.ROOT / 'Assets/StreamingAssets/Study/Recommendation Algorithms.pdf') as deck:
            self.assertEqual([has_slide_figure(page) for page in deck], [False, True, True])

    def test_real_session_contract_and_auth(self):
        with TestClient(self.app) as client:
            health = client.get('/health').json()
            self.assertFalse(health['mock'])
            response = client.post('/odi/xreal_rehear/evc/smart-start', data={
                'presentation_title': 'Local route verification', 'seed': '7',
                'independent_reactions': 'true'})
            self.assertEqual(response.status_code, 200, response.text)
            session = response.json()
            path = '/odi/xreal_rehear/evc/sessions/' + session['session_id']
            headers = {'X-EVC-Session-Token': session['session_token']}
            self.assertNotEqual(client.get(path).status_code, 200)
            record = client.get(path, headers=headers)
            self.assertEqual(record.status_code, 200)
            self.assertEqual(len(record.json()['audiences']), 6)
            self.assertEqual(client.delete(path, headers=headers).status_code, 204)

    def test_study_start_keeps_the_client_room_seating_and_equipment(self):
        from odi.EVC.state_engine import AUDIENCE_LAYOUT

        positions = [{'agent_id': actor, 'row': row, 'seat': side, 'has_laptop': index in (0, 5, 6, 8)}
                     for index, (actor, row, side) in enumerate(AUDIENCE_LAYOUT)]
        positions[0]['seat'], positions[1]['seat'] = positions[1]['seat'], positions[0]['seat']
        url = '/odi/xreal_rehear/evc'
        data = {'presentation_title': 'Room seating', 'seed': '8', 'audience_count': '10',
                'independent_reactions': 'true', 'audience_layout': json.dumps(positions[::-1])}
        with TestClient(self.app) as client:
            response = client.post(url + '/smart-start', data=data)
            self.assertEqual(response.status_code, 200, response.text)
            session = response.json()
            self.assertEqual([{'agent_id': item['agent_id'], **{k: item['profile'][k] for k in ('row', 'seat', 'has_laptop')}}
                              for item in session['audiences']], positions)
            self.assertEqual(client.delete(url + '/sessions/' + session['session_id'],
                headers={'X-EVC-Session-Token': session['session_token']}).status_code, 204)
            positions[0]['seat'] = positions[1]['seat']
            invalid = client.post(url + '/smart-start', data={**data, 'audience_layout': json.dumps(positions)})
            self.assertEqual(invalid.status_code, 422)

    def test_speech_and_answer_routes_exist(self):
        paths = self.app.openapi()['paths']
        for suffix in ('speech', 'answer'):
            self.assertIn('post', paths['/odi/xreal_rehear/evc/sessions/{session_id}/questions/{index}/' + suffix])

    def test_jev_scores_a_grounded_split_claim_and_keeps_an_unfinished_claim_missing(self):
        from jev_provider import DIMENSIONS, JevEvaluation, recent_transcript_fragments, transcript_context

        def respond(request):
            body = json.loads(request.content)
            state = body['state']
            self.assertIn('12%에서 8%로', state['current_thought'])
            relation = 'grounded' if state['latest_speech'] == '줄었습니다.' else 'none'
            selections = {'move': 'Results', 'evidence_unit': 'incomplete', 'humor': 'ordinary_speech',
                          'listener_point': 'none', 'listener_comprehension': 'no_clear_point',
                          'recording': 'none', 'confusion': 'no_confusion', 'clarification': 'skip',
                          'argument_relation': relation, 'critical_issue': 'none'}
            return httpx.Response(200, json={'answers': {
                field: {'type': 'choice', 'choice': selected, 'confidence': .90,
                        'probabilities': {level: float(level == selected) for level in rubric['criteria']}}
                for field, rubric in body['questions'].items()
                for selected in (selections.get(field, 'none' if field == 'proposal_review' else 'insufficient_evidence'),)
            }})

        fragments = [
            SimpleNamespace(text=text, slide_index=2, client_time_s=stamp)
            for stamp, text in ((10.0, '같은 조건의 검증 자료에서.'),
                                (14.0, '오차율이.'),
                                (18.0, '12%에서 8%로.'))
        ]
        context = SimpleNamespace(current_slide_index=2, client_time_s=20.0, utterance_position='during_speech')
        raw = recent_transcript_fragments(fragments, context)
        self.assertEqual(len(raw), 3)
        self.assertEqual(recent_transcript_fragments(fragments, SimpleNamespace(
            current_slide_index=3, client_time_s=20.0, utterance_position='during_speech')), ())
        token = transcript_context.set((raw, 'ko-KR'))
        try:
            with httpx.Client(transport=httpx.MockTransport(respond)) as client:
                evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
                result = evaluator.evaluate({'latest_speech': '줄었습니다.'})
                self.assertEqual(result.content.supporting_material, .35)
                self.assertEqual(result.content.cer_validity, .35)
                self.assertIn('speech_point:approval', result.short_reason)
                pending = evaluator.evaluate({'latest_speech': '바뀌는지 아직'})
                self.assertEqual(pending.missing_inputs, list(DIMENSIONS))
                self.assertEqual(pending.short_reason, '')
        finally:
            transcript_context.reset(token)

    def test_jev_distinguishes_a_grounded_rationale_from_an_unfinished_causal_clause(self):
        from jev_provider import JevEvaluation, transcript_context

        def respond(request):
            request = json.loads(request.content)
            choices = dict(move='Purpose', evidence_unit='incomplete', humor='ordinary_speech',
                           listener_point='none', listener_comprehension='no_clear_point',
                           recording='none', confusion='no_confusion', clarification='skip',
                           argument_relation='grounded_rationale', critical_issue='none', design_appraisal='none')
            return httpx.Response(200, json={'answers': {
                field: {'type': 'choice', 'choice': choice, 'confidence': .90,
                        'probabilities': {level: float(level == choice) for level in rubric['criteria']}}
                for field, rubric in request['questions'].items()
                for choice in (choices.get(field, 'none' if field == 'proposal_review' else 'insufficient_evidence'),)
            }})

        token = transcript_context.set((('신호가 화면 가운데에 있어서',), 'ko-KR'))
        try:
            with httpx.Client(transport=httpx.MockTransport(respond)) as client:
                judge = JevEvaluation(client, 'fixture-key', 'jev-fixture')
                complete = judge.evaluate({'latest_speech': '다음 버튼을 바로 찾을 수 있습니다.',
                                           'speech_metrics': {'avg_confidence': .92}})
                self.assertIn('argument_relation:grounded', complete.short_reason)
                self.assertIn('speech_point:approval', complete.short_reason)
                self.assertEqual(complete.content.supporting_material, .22)
                incomplete = judge.evaluate({'latest_speech': '화면 가운데에 있어서',
                                             'speech_metrics': {'avg_confidence': .92}})
                self.assertNotIn('speech_point:approval', incomplete.short_reason)
                self.assertIn('supporting_material', incomplete.missing_inputs)
        finally:
            transcript_context.reset(token)

    def test_photo_cue_needs_a_figure_and_a_finished_important_point(self):
        from jev_provider import JevEvaluation, PHOTO_CUE
        completeness = 'completed_content'
        priority = 'key_visual'

        def respond(request):
            questions = json.loads(request.content)['questions']
            selections = {'move': 'Results', 'evidence_unit': completeness, 'humor': 'ordinary_speech',
                          'listener_point': 'none', 'listener_comprehension': 'no_clear_point',
                          'recording': 'none', 'confusion': 'no_confusion', 'clarification': 'skip',
                          'argument_relation': 'none', 'critical_issue': 'none',
                          'slide_confusion': 'none', 'photo_worthy_slide': priority}
            answers = {}
            for field, rubric in questions.items():
                selected = selections.get(field, 'insufficient_evidence')
                if selected not in rubric['criteria']:
                    selected = next(iter(rubric['criteria']))
                answers[field] = {'type': 'choice', 'choice': selected, 'confidence': .91,
                                  'probabilities': {key: float(key == selected) for key in rubric['criteria']}}
            return httpx.Response(200, json={'answers': answers})

        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            evaluator = JevEvaluation(client, 'fixture-key', 'fixture')
            slide = {'text': 'Chart: error fell from 12% to 8%', 'layout_observations': {'prominent_figure': True}}
            def score():
                return evaluator.evaluate({'latest_speech': 'The chart shows error falling from 12% to 8%.',
                                           'current_slide': slide}).short_reason.split('|')
            self.assertIn(PHOTO_CUE, score())
            priority = 'none'
            self.assertNotIn(PHOTO_CUE, score())
            priority = 'key_visual'
            completeness = 'incomplete'
            self.assertNotIn(PHOTO_CUE, score())
            priority = 'method_diagram'
            self.assertIn(PHOTO_CUE, score())
            completeness = 'completed_content'
            slide['layout_observations']['prominent_figure'] = False
            self.assertNotIn(PHOTO_CUE, score())

    def test_rehearsal_vector_chart_is_a_photo_candidate(self):
        import pymupdf
        from slide_context import has_slide_figure

        path = server.ROOT / 'Assets/StreamingAssets/Study/ReHear-Test-Slides.pdf'
        with pymupdf.open(path) as deck:
            self.assertEqual([has_slide_figure(page) for page in deck], [False, False, True, True, True, False])

    def test_source_photo_matches_independent_spoken_labels_on_the_current_slide(self):
        from jev_provider import displayed_source_reference

        slide = '미술작품에서 영향받은 곡 화가 <아르놀트 뵈클린> 작품 <죽음의 섬> ➜ 교향시'
        artist = '바르놀트 배클린의 작품.'
        title = '중 죽음의 삼.'
        self.assertEqual(displayed_source_reference(slide, [], artist), (True, False))
        self.assertEqual(displayed_source_reference(slide, [artist], title), (True, True))
        self.assertEqual(displayed_source_reference(slide, [], title), (True, False))
        self.assertEqual(displayed_source_reference(slide.replace('➜', ''), [artist], title), (False, False))
        self.assertEqual(displayed_source_reference(slide, [artist, title], '그리고요.'), (False, False))
        similar = '두 작품의 영향 <피아노협주곡1번> <피아노협주곡2번> ➜ 후대'
        self.assertEqual(displayed_source_reference(similar, [], '피아노협주곡 1번입니다.'), (True, False))

    def test_photo_corroboration_requires_a_new_displayed_detail_or_matching_quantity(self):
        from jev_provider import _displayed_measurement, _displayed_method_link

        slide = '신청 · 멘토 매칭 · 활동 승인. 첫 활동 목표 6명.'
        self.assertTrue(_displayed_method_link(slide, '멘토 매칭 후 활동을 승인합니다.', '활동 승인까지.'))
        self.assertFalse(_displayed_method_link(slide, '멘토 매칭 후 추가로 설명하겠습니다.', '추가로 설명하겠습니다.'))
        self.assertTrue(_displayed_measurement(slide, '활동은 6명이 참여하는 것을 목표로 합니다.'))
        self.assertFalse(_displayed_measurement(slide.replace('6명', '16명'), '활동 6명 목표입니다.'))
        self.assertFalse(_displayed_measurement(slide, '활동은 6주 동안 합니다.'))

    def test_effort_corroboration_requires_both_sides_of_the_new_contrast(self):
        from jev_provider import _explicit_contrast_through_captures

        self.assertTrue(_explicit_contrast_through_captures(
            {'current_thought': '반면 배경은 감추고 보여주고 싶어 하는 것도.'}, '보여주고 싶어 하는 것도.'))
        self.assertFalse(_explicit_contrast_through_captures(
            {'current_thought': '반면 배경은 감추고 이어서는 사례를 소개합니다.'}, '이어서는 사례를 소개합니다.'))
        self.assertFalse(_explicit_contrast_through_captures(
            {'current_thought': '반면 공개할 정보와 감추고 싶은 정보 보여주고 싶은 것도.'}, '보여주고 싶은 것도.'))

    def test_a_specific_scope_gap_can_be_flagged_without_filling_missing_rubric_scores(self):
        from jev_provider import JevEvaluation
        completeness = 'completed_content'
        issue = 'scope_gap'

        def respond(request):
            questions = json.loads(request.content)['questions']
            selections = {'move': 'Results', 'evidence_unit': completeness, 'humor': 'ordinary_speech',
                          'listener_point': 'none', 'listener_comprehension': 'no_clear_point',
                          'recording': 'none', 'confusion': 'no_confusion', 'clarification': 'skip',
                          'argument_relation': 'none', 'critical_issue': issue,
                          'proposal_review': 'expected_effect'}
            return httpx.Response(200, json={'answers': {
                field: {'type': 'choice', 'choice': selected, 'confidence': .91,
                        'probabilities': {key: float(key == selected) for key in rubric['criteria']}}
                for field, rubric in questions.items()
                for selected in (selections.get(field, 'insufficient_evidence'),)
            }})

        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
            result = evaluator.evaluate({'latest_speech': 'This one classroom proves it works nationwide.'})
            self.assertIn('critical_issue:scope_gap', result.short_reason)
            self.assertIn('proposal_review:expected_effect', result.short_reason)
            self.assertTrue({'supporting_material', 'cer_validity'} <= set(result.missing_inputs))
            completeness = 'incomplete'
            result = evaluator.evaluate({'latest_speech': 'The classroom result might'})
            self.assertNotIn('critical_issue:', result.short_reason)
            completeness, issue = 'completed_content', 'evidence_mismatch'
            fragment = {'latest_speech': '사망은 1944.', 'utterance_position': 'during_speech'}
            self.assertNotIn('critical_issue:', evaluator.evaluate(fragment).short_reason)
            complete = {'latest_speech': '사망한 해는 1944년입니다.', 'utterance_position': 'utterance_boundary'}
            self.assertIn('critical_issue:evidence_mismatch', evaluator.evaluate(complete).short_reason)

    def test_specific_review_survives_uncertain_generic_comprehension(self):
        from jev_provider import JevEvaluation
        completeness = 'completed_content'
        basis = 'measurement_to_inference'

        def respond(request):
            questions = json.loads(request.content)['questions']
            selections = {'move': 'Methods', 'evidence_unit': completeness, 'humor': 'ordinary_speech',
                          'listener_point': 'understood', 'listener_comprehension': 'clear_point',
                          'recording': 'none', 'confusion': 'no_confusion', 'clarification': 'skip',
                          'argument_relation': 'none', 'critical_issue': 'none', 'basis_review': basis,
                          'design_appraisal': 'none'}
            return httpx.Response(200, json={'answers': {
                field: {'type': 'choice', 'choice': selected,
                        'confidence': .44 if field in ('listener_point', 'listener_comprehension') else .91,
                        'probabilities': {key: float(key == selected) for key in rubric['criteria']}}
                for field, rubric in questions.items()
                for selected in (selections.get(field, 'none' if field == 'proposal_review' else 'insufficient_evidence'),)
            }})

        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
            claim = {'latest_speech': 'The sensor readings determine which nutrients to recommend.'}
            result = evaluator.evaluate(claim)
            self.assertIn('basis_review:measurement_to_inference', result.short_reason)
            self.assertIn('speech_point:understood', result.short_reason)
            self.assertNotIn('speech_point:approval', result.short_reason)
            self.assertTrue({'supporting_material', 'cer_validity'} <= set(result.missing_inputs))
            basis = 'insufficient_evidence'
            self.assertNotIn('basis_review:', evaluator.evaluate(claim).short_reason)
            basis = 'measurement_to_inference'
            completeness = 'incomplete'
            self.assertNotIn('basis_review:', evaluator.evaluate(claim).short_reason)
            basis = 'mechanism_to_outcome'
            mechanism = {'latest_speech': 'The linked records contribute words that form a sentence.',
                         'speech_metrics': {'avg_confidence': .92}}
            result = evaluator.evaluate(mechanism)
            self.assertIn('basis_review:mechanism_to_outcome', result.short_reason)
            self.assertIn('speech_point:understood', result.short_reason)
            self.assertNotIn('speech_point:approval', result.short_reason)
            self.assertTrue({'supporting_material', 'cer_validity'} <= set(result.missing_inputs))
            self.assertNotIn('basis_review:', evaluator.evaluate(
                {**mechanism, 'speech_metrics': {'avg_confidence': .46}}).short_reason)
            completeness = 'non_content'
            self.assertNotIn('basis_review:', evaluator.evaluate(mechanism).short_reason)

    def test_a_pace_increase_requires_two_adjacent_voiced_samples(self):
        from live_pace import SpeechPace

        pace = SpeechPace()

        def capture(now, words, is_quiet=False):
            metrics = SimpleNamespace(duration_s=1.1, pause_total_s=0, word_count=words, avg_confidence=.9,
                                      filler_count=0, repeated_word_count=0, pause_count=0)
            pace.observe(SimpleNamespace(metrics=metrics, context=SimpleNamespace(client_time_s=now),
                                         is_quiet=is_quiet))

        for segment in range(1, 6):
            capture(segment * 1.1, 2)
        self.assertIsNone(pace.fast_rate)
        capture(6.6, 4)
        self.assertIsNone(pace.fast_rate)
        capture(7.7, 4)
        self.assertAlmostEqual(pace.fast_rate, 8 / 2.2)
        self.assertLess(pace.rate, pace.FAST_MIN)
        capture(8.8, 0, is_quiet=True)
        self.assertIsNone(pace.fast_rate)

    def test_pace_slowdown_is_relative_to_the_presenters_own_baseline(self):
        from live_pace import SpeechPace

        pace = SpeechPace()
        for step, words in enumerate((5, 5, 5, 5, 3, 3), 1):
            metrics = SimpleNamespace(duration_s=1.4, pause_total_s=0, word_count=words, avg_confidence=.9,
                                      filler_count=0, repeated_word_count=0, pause_count=0)
            pace.observe(SimpleNamespace(metrics=metrics, context=SimpleNamespace(client_time_s=step * 1.4),
                                         is_quiet=False))
            self.assertEqual(pace.acoustic_cue(step * 1.4), 'slow' if step == 6 else None)
        self.assertGreater(pace.slow_rate, pace.SLOW_MAX)

    def test_same_argument_can_be_reserved_or_approved_and_reserved_or_critical(self):
        from live_appraisal import appraisal_stance

        open_listener = SimpleNamespace(profile=SimpleNamespace(critical_bias=.258))
        critical_listener = SimpleNamespace(profile=SimpleNamespace(critical_bias=.715))
        scoped_finding = SimpleNamespace(argument_strength=.24)
        limited_claim = SimpleNamespace(argument_strength=.02)
        self.assertEqual(appraisal_stance(scoped_finding, open_listener), 'approval')
        self.assertEqual(appraisal_stance(scoped_finding, critical_listener), 'reserved')
        self.assertEqual(appraisal_stance(limited_claim, open_listener), 'reserved')
        self.assertEqual(appraisal_stance(limited_claim, critical_listener), 'critical')
        weak_inference = SimpleNamespace(argument_strength=.09, argument_relation='limited')
        self.assertEqual(appraisal_stance(weak_inference, open_listener), 'reserved')
        self.assertEqual(appraisal_stance(weak_inference, critical_listener), 'mild_doubt')
        weak_inference.argument_relation = 'grounded'
        self.assertEqual(appraisal_stance(weak_inference, critical_listener), 'reserved')
        self.assertIsNone(appraisal_stance(SimpleNamespace(argument_strength=None), critical_listener))

    def test_jev_uses_scores_only_for_completed_content(self):
        from jev_provider import DIMENSIONS, QUESTIONS, JevEvaluation

        def respond(request):
            state = json.loads(request.content)['state']
            history = state['recent_segment_notes']
            self.assertEqual(history, ['The greatest cause of presentation anxiety is'])
            self.assertEqual(state['continuous_speech'], f'{history[0]} {speech}')
            selections = {
                'evidence_unit': evidence, 'move': 'Rationale', 'humor': 'ordinary_speech',
                'recording': 'none', 'audience_question': question, 'central_message': 'good',
                'argument_relation': 'none', 'critical_issue': 'none', 'basis_review': 'insufficient_evidence',
                'listener_point': 'understood' if speech in (
                    'the fear of negative evaluation.', 'An interface exposes actions through visible controls.'
                ) else 'none',
                'listener_comprehension': 'clear_point' if clear_point else 'no_clear_point',
                'confusion': 'concrete_confusion' if speech.startswith('The same total') else 'no_confusion',
                'clarification': 'ask' if 'reaction load' in speech else 'skip',
            }
            if speech.startswith('In the same sample'):
                selections['confusion'] = 'logical_contradiction'
            if speech.startswith('The median'):
                selections['recording'] = 'key_evidence'
            if speech.startswith('The median fell'):
                selections['listener_point'] = 'supported'
            if speech.startswith('Interaction means'):
                selections['recording'] = 'definition'
            answers = {}
            for field, rubric in QUESTIONS.items():
                selected = selections.get(field, 'none' if field == 'proposal_review' else 'weak')
                answers[field] = {'type': 'choice', 'choice': selected, 'confidence': .95,
                                  'probabilities': {key: float(key == selected) for key in rubric['criteria']}}
            if question == 'open_question':
                probability = .76 if speech == 'Does anyone know?' else .92
                answers['audience_question']['probabilities'].update(
                    open_question=probability, no_answer_expected=1 - probability)
            if speech == 'An interface exposes actions through visible controls.':
                answers['listener_comprehension']['probabilities'].update(no_clear_point=.58, clear_point=.42)
            if selections['clarification'] == 'ask':
                answers['clarification']['confidence'] = .50 if speech.endswith('provisionally.') else .91
                answers['clarification']['probabilities'].update(ask=.75, skip=.25)
            if speech.endswith(('in the pilot.', 'in the sustained trial.')):
                answers['recording']['probabilities'].update(key_evidence=.58, none=.42)
            return httpx.Response(200, json={'answers': answers})

        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
            for evidence, speech, question, position, clear_point, scores_available, cue in (
                ('incomplete', 'the fear that the audience might', 'no_answer_expected', 'during_speech', False, False, ''),
                ('non_content', 'Can I start?', 'reply_yes', 'utterance_boundary', False, False, 'live_question:reply_yes'),
                ('non_content', 'Have you heard of it?', 'open_question', 'utterance_boundary', True, False, 'live_question:open_question'),
                ('non_content', 'Does anyone know?', 'open_question', 'utterance_boundary', False, False, ''),
                ('non_content', 'Now I will move on to the next slide.', 'no_answer_expected',
                 'utterance_boundary', True, False, ''),
                ('incomplete', 'Have you heard of', 'open_question', 'during_speech', False, False, ''),
                ('non_content', '여러분도.', 'open_question', 'utterance_boundary', False, False, ''),
                ('incomplete', '가요?', 'open_question', 'utterance_boundary', False, False, ''),
                ('non_content', '혹시 여러분도 소셜 미디어를 사용하시나요?', 'reply_yes',
                 'during_speech', False, False, 'live_question:open_question'),
                ('incomplete', 'the fear of negative evaluation.', 'no_answer_expected', 'utterance_boundary', True, True, 'speech_point:understood'),
                ('incomplete', 'the need to balance speed with accuracy.', 'no_answer_expected', 'utterance_boundary', True, False, 'speech_point:understood'),
                ('incomplete', 'Interaction means a user acts and the system responds.', 'no_answer_expected',
                 'utterance_boundary', False, True, 'recording_cue:definition'),
                ('completed_content', 'An interface exposes actions through visible controls.', 'no_answer_expected',
                 'utterance_boundary', False, True, 'speech_point:understood'),
                ('completed_content', 'The median was two seconds in the full sample.', 'no_answer_expected', 'utterance_boundary', False, True, 'recording_cue:key_evidence'),
                ('completed_content', 'The median fell from five to two seconds in the same sample.', 'no_answer_expected',
                 'utterance_boundary', False, True, 'recording_cue:key_evidence|speech_point:approval'),
                ('completed_content', 'The median was two seconds in the pilot.', 'no_answer_expected', 'utterance_boundary', False, True, ''),
                ('completed_content', 'The median was two seconds in the sustained trial.', 'no_answer_expected',
                 'utterance_boundary', True, True, 'recording_cue:key_evidence|speech_point:understood'),
                ('completed_content', 'We matched the reaction load across both conditions.', 'no_answer_expected', 'during_speech', True, True, 'live_question:clarify'),
                ('completed_content', 'We matched the reaction load provisionally.', 'no_answer_expected', 'during_speech', False, True, ''),
                ('non_content', 'We matched the reaction load. Next, I will cover the survey.', 'no_answer_expected', 'during_speech', True, False, 'live_question:clarify'),
                ('incomplete', 'We checked the reaction load because', 'no_answer_expected', 'during_speech', False, False, ''),
                ('completed_content', 'The same total was both two and twelve.', 'no_answer_expected', 'utterance_boundary', True, True, 'confusion_cue:concrete_confusion'),
                ('completed_content', 'In the same sample, the total was two and also twelve.', 'no_answer_expected',
                 'utterance_boundary', True, True, 'confusion_cue:logical_contradiction|live_question:clarify'),
                ('incomplete', 'The same total was both two and twelve.', 'no_answer_expected', 'utterance_boundary', False, False, 'confusion_cue:concrete_confusion'),
                ('incomplete', 'The same total was both', 'no_answer_expected', 'during_speech', False, False, ''),
            ):
                with self.subTest(speech=speech, position=position):
                    speech_metrics = {'avg_confidence': .93} if speech.startswith('In the same sample') else {}
                    result = evaluator.evaluate({'latest_speech': speech,
                        'utterance_position': position,
                        'speech_metrics': speech_metrics,
                        'recent_segment_notes': ['The greatest cause of presentation anxiety is']})
                    self.assertEqual(result.short_reason, cue)
                    if scores_available:
                        self.assertEqual(result.missing_inputs, [])
                        self.assertEqual(result.content.central_message, .5)
                        self.assertEqual(result.content.organization, -.5)
                    else:
                        self.assertCountEqual(result.missing_inputs, DIMENSIONS)
                        self.assertEqual(result.content.central_message, 0)
                        self.assertEqual(result.delivery.language_clarity, 0)

    def test_split_transcript_context_joins_raw_words_on_the_same_slide(self):
        from types import SimpleNamespace
        from jev_provider import join_current_thought, recent_transcript_fragments

        segments = [
            SimpleNamespace(slide_index=1, client_time_s=3, text='이전 슬라이드입니다.'),
            SimpleNamespace(slide_index=2, client_time_s=6, text='새로운 주제입니다.'),
            SimpleNamespace(slide_index=2, client_time_s=7.5, text='활동한 후기 낭만파.'),
            SimpleNamespace(slide_index=2, client_time_s=9, text='음악가로?'),
        ]
        context = SimpleNamespace(current_slide_index=2, client_time_s=10, utterance_position='during_speech')
        recent = recent_transcript_fragments(segments, context)
        self.assertNotIn(segments[0].text, recent)
        self.assertEqual(join_current_thought(recent, '분류됩니다.', 'ko-KR'),
                         '활동한 후기 낭만파 음악가로 분류됩니다.')
        context.client_time_s = 15
        self.assertEqual(recent_transcript_fragments(segments, context), ())
        context.client_time_s = 10
        context.utterance_position = 'slide_transition'
        self.assertEqual(recent_transcript_fragments(segments, context), ())

    def test_mid_speech_punctuation_does_not_drop_the_subject_of_a_short_capture(self):
        from jev_provider import evaluation_state, join_current_thought, transcript_context

        history = ('That was the baseline.', 'A single specimen.', 'From this group?')
        positions = ('utterance_boundary', 'during_speech', 'during_speech')
        latest = 'yielded three measurements.'
        token = transcript_context.set((history, 'en-US', history, positions))
        try:
            state, _ = evaluation_state({'latest_speech': latest})
        finally:
            transcript_context.reset(token)
        self.assertEqual(state['prior_thought'], 'A single specimen From this group')
        self.assertEqual(state['current_thought'], 'A single specimen From this group yielded three measurements.')
        self.assertEqual(state['latest_speech'], latest)
        self.assertTrue(state['assembled_from_captures'])
        self.assertEqual(join_current_thought(history, latest, 'en-US', (*positions[:2], 'utterance_boundary')), latest)

    def test_claim_scope_corroboration_requires_the_new_outcome_and_both_anchors(self):
        from jev_provider import _has_explicit_transfer_anchors

        state = {
            'assembled_from_captures': True,
            'prior_thought': '오이 하나를 가지고 수많은 오이들이 어떻게 생겼는지',
            'speech_metrics': {'avg_confidence': .92},
        }
        self.assertTrue(_has_explicit_transfer_anchors(state, '파악할 수 있습니다.'))
        self.assertFalse(_has_explicit_transfer_anchors(state, '예를 들면요.'))
        self.assertFalse(_has_explicit_transfer_anchors({**state, 'prior_thought': '오이 하나를 가지고'}, '파악할 수 있습니다.'))
        self.assertFalse(_has_explicit_transfer_anchors({**state, 'speech_metrics': {'avg_confidence': .62}}, '파악할 수 있습니다.'))

    def test_repeat_observation_review_requires_spoken_method_unit_and_slide_corroboration(self):
        from jev_provider import _has_repeated_unit_assumption

        state = {'speech_metrics': {'avg_confidence': .9},
                 'earlier_method_speech': '일몰 시점이 확인되는 개별 특례 1건을 한 주기로 세겠습니다.'}
        slides = ('분석 단위 개별 특례 1건 × 1회일몰주기',)
        self.assertTrue(_has_repeated_unit_assumption(state, '카이 제곱 검정을 하겠습니다.', slides))
        self.assertFalse(_has_repeated_unit_assumption(state, '그다음 분석하겠습니다.', slides))
        self.assertFalse(_has_repeated_unit_assumption(state, '카이 제곱 검정을 하겠습니다.', ()))
        self.assertFalse(_has_repeated_unit_assumption(
            {**state, 'earlier_method_speech': '자료를 수집했습니다.'}, '카이 제곱 검정을 하겠습니다.', slides))
        self.assertFalse(_has_repeated_unit_assumption(
            state, '카이 제곱 검정을 하겠습니다.', (*slides, '최초 일몰만 사용합니다.')))

    def test_split_room_question_at_pause_can_reach_live_reply(self):
        from jev_provider import QUESTIONS, JevEvaluation

        def respond(request):
            rubrics = json.loads(request.content)['questions']
            selections = {'evidence_unit': 'non_content', 'move': 'Results', 'humor': 'ordinary_speech',
                          'recording': 'none', 'listener_point': 'none', 'listener_comprehension': 'no_clear_point',
                          'confusion': 'no_confusion', 'clarification': 'skip', 'support_followup': 'none',
                          'audience_question': choice}
            answers = {}
            for field, rubric in rubrics.items():
                selected = selections.get(field, 'none' if field in ('argument_relation', 'critical_issue') else next(iter(rubric['criteria'])))
                answers[field] = {'type': 'choice', 'choice': selected, 'confidence': .95,
                                  'probabilities': {key: float(key == selected) for key in rubric['criteria']}}
            if 'audience_question' in rubrics:
                self.assertEqual(rubrics['audience_question'], QUESTIONS['audience_question'])
                score = .76 if choice == 'open_question' else .20
                answers['audience_question']['probabilities'].update(open_question=score, no_answer_expected=1 - score)
            return httpx.Response(200, json={'answers': answers})

        quantity = ('그럼 여러분 두 목록을.', '비교해 봤을 때.')
        familiarity = ('혹시?', '개인화 추천이라는 말을 들어?')
        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
            for latest, history, position, choice, should_reply, recognition in (
                ('차이는 몇 개였나요?', quantity, 'utterance_boundary', 'open_question', True, .90),
                ('들어보신 적 있으실까요?', familiarity, 'utterance_boundary', 'open_question', True, .90),
                ('차이는 몇 개였나요?', quantity, 'during_speech', 'open_question', False, .90),
                ('차이는 몇 개였나요?', (), 'utterance_boundary', 'open_question', False, .90),
                ('차이는 몇 개였나요?', quantity, 'utterance_boundary', 'no_answer_expected', False, .90),
                ('그렇죠?', quantity, 'utterance_boundary', 'open_question', False, .90),
                ('비교해 봤는데?', quantity, 'utterance_boundary', 'open_question', False, .90),
                ('들어보신 적이 있으실까요?', ('저는 추천 알고리즘에 대해서.',), 'during_speech', 'open_question', True, .87),
                ('들어보신 적이 있으실까요?', ('저는 추천 알고리즘에 대해서.',), 'during_speech', 'open_question', False, .65),
                ('들어보신 적이 있으실까요?', ('설문에 이런 문항을 넣었습니다.',), 'during_speech', 'no_answer_expected', False, .87),
            ):
                with self.subTest(latest=latest, position=position, choice=choice, history=history):
                    result = evaluator.evaluate({'latest_speech': latest, 'recent_segment_notes': list(history),
                                                 'utterance_position': position, 'speech_metrics': {'avg_confidence': recognition}})
                    self.assertEqual(result.short_reason, 'live_question:open_question' if should_reply else '')
            invited = evaluator.evaluate({'latest_speech': '질문 있으시면은 자유롭.',
                                          'utterance_position': 'during_speech',
                                          'speech_metrics': {'avg_confidence': .90}})
            self.assertIn('live_question:invite_question', invited.short_reason.split('|'))

    def test_explicit_invitation_is_distinct_from_direct_and_reported_questions(self):
        from jev_provider import invites_audience_questions

        for invitation in ('혹시 질문 있으신가요?', '질문 있으시면은 자유롭.', 'Any questions?', '各位有问题吗？'):
            self.assertTrue(invites_audience_questions(invitation), invitation)
        self.assertTrue(invites_audience_questions('있으신가요?', ('그럼 혹시 질문이.',)))
        for statement in ('추천 알고리즘을 아시나요?', '질문이 없으시다면 넘어가겠습니다.',
                          '설문에는 질문이 있으신가요를 넣었습니다.', '질문이 있으시면 조교에게 연락하세요.'):
            self.assertFalse(invites_audience_questions(statement), statement)

    def test_invited_question_is_grounded_in_preceding_spoken_claim(self):
        from fastapi import FastAPI
        from unittest.mock import AsyncMock

        from live_audience_reply import LiveAudienceReply
        from live_clarification import install_clarification

        async def run():
            session, source = uuid4(), uuid4()
            prior = '두 그룹의 반응 빈도를 비교했습니다.'
            response = SimpleNamespace(step=2, evaluation=SimpleNamespace(short_reason='live_question:invite_question'),
                                       latest_speech='질문 있으시면은 자유롭.', current_slide_index=1, accepted_client_time_s=20)
            record = SimpleNamespace(step=2, presentation_status='running', request_cache={source: response},
                                     slides=[], transcript_segments=[
                                         SimpleNamespace(step=1, client_time_s=14, text=prior, slide_index=0)])
            app = FastAPI()
            speech = LiveAudienceReply('fixture-key')
            speech.client = None
            speech.synthesize = AsyncMock(return_value=b'\x20\x10' * 1600)
            routes = SimpleNamespace(session_store=SimpleNamespace(get_authorized_session=AsyncMock(return_value=record)),
                                     _required_token=lambda token: token, _http_error=lambda error: error)
            install_clarification(app, routes, speech)
            path = f'/odi/xreal_rehear/evc/sessions/{session}/live-clarification/{source}?actor=M01'
            question = '반응 빈도는 어떤 기준으로 세셨나요?'
            with patch('live_clarification.decide', new_callable=AsyncMock) as draft:
                draft.return_value = ('{"anchor":"' + prior + '","reference":"반응 빈도","question":"' + question + '"}')
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app), base_url='http://test') as client:
                    result = await client.post(path, headers={'X-EVC-Session-Token': 'fixture-token'})
                self.assertEqual(result.status_code, 200)
                self.assertEqual(draft.await_args.args[2]['latest_speech'], prior)
                self.assertEqual(speech.synthesize.await_args.args[-1], question)

        asyncio.run(run())

    def test_grounded_contradiction_selects_one_visible_reaction(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.state_engine import initialize_audiences
        from note_taking import install_recording_evidence

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        for position, confidence, cue, clarification, expected in (
            ('during_speech', .95, 'logical_contradiction', True, 'RX_19.firm_disagree'),
            ('during_speech', .95, 'logical_contradiction', False, 'RX_19.firm_disagree'),
            ('utterance_boundary', .95, 'logical_contradiction', True, 'RX_19.firm_disagree'),
            ('utterance_boundary', .72, 'logical_contradiction', True, 'RX_15.puzzled_tilt'),
            ('utterance_boundary', .95, 'concrete_confusion', True, 'RX_15.puzzled_tilt'),
        ):
            with self.subTest(position=position, confidence=confidence, cue=cue):
                metrics = SpeechMetrics(duration_s=2.5, word_count=9, speech_rate_wps=3.6, pause_count=0,
                    pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=confidence,
                    vocal_delivery_score=.4)

                async def evaluate():
                    return SimpleNamespace(short_reason=f'confusion_cue:{cue}' + ('|live_question:clarify' if clarification else ''),
                        missing_inputs=[], confidence=.95), metrics, []

                restored = SimpleNamespace(evaluate_presentation_segment=evaluate)
                install_recording_evidence(restored, use_scored_points=True)
                _, tagged, _ = asyncio.run(restored.evaluate_presentation_segment())
                self.assertEqual(tagged.separate_response, clarification)
                opts = SmartStartOptions(presentation_title='Contradiction fixture', audience_count=10, seed=7)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(opts, 7), 7, .5, .5)
                scheduler.last_time = 18
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.45, V=.20, C=.30)
                context = SegmentContext(client_time_s=18, utterance_position=position)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, tagged, ''))
                session = uuid4()
                body = [command for index in range(12) for command in scheduler.tick(
                    session, ReactionRequest(request_id=uuid4(), client_time_s=18 + .12 * index)).commands
                    if command.layer == 'Body' and command.selected_behavior_id in ('EM_05', 'CT_05', 'RX_05', 'RX_09', 'RX_15', 'RX_18', 'RX_19')]
                self.assertEqual([c.selected_variation_id for c in body if c.selected_behavior_id != 'RX_09'], [expected])
                if not clarification:
                    main, glance = body
                    self.assertEqual(glance.selected_behavior_id, 'RX_09')
                    self.assertNotEqual(glance.agent_id, main.agent_id)
                    self.assertEqual(scheduler.listeners[glance.agent_id].agent.profile.row, 'rear')
                    self.assertAlmostEqual(glance.start_time - main.start_time, .35)

    def test_critical_listening_requires_current_evidence_and_can_accompany_note_taking(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.state_engine import initialize_audiences
        from note_taking import install_recording_evidence

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        metrics = SpeechMetrics(duration_s=2.0, word_count=8, speech_rate_wps=4, pause_count=0,
            pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.5)
        context = SegmentContext(client_time_s=50, utterance_position='utterance_boundary')
        for clarity, valence, weak_reasoning, record, expected in (
            (.60, -.20, True, True, {('Body', 'ACT_09.note_taking'), ('Face', 'EM_05.cold_monitoring')}),
            (.60, -.20, False, False, set()),
            (.60, .30, True, False, set()),
            (-.40, -.20, True, False, set()),
        ):
            with self.subTest(clarity=clarity, valence=valence, record=record):
                cue = 'recording_cue:key_claim|speech_point:understood' if record else 'speech_point:understood'

                async def evaluate(**kwargs):
                    return SimpleNamespace(short_reason=cue, missing_inputs=[], confidence=.95,
                        content=SimpleNamespace(cer_validity=-.65 if weak_reasoning else 0)), metrics, []

                with patch.object(pipeline, 'evaluate_presentation_segment', evaluate):
                    install_recording_evidence(pipeline, use_scored_points=True)
                    _, tagged, _ = asyncio.run(pipeline.evaluate_presentation_segment(stt_result=None))
                self.assertEqual(tagged.critical_content, weak_reasoning)
                options = SmartStartOptions(presentation_title='Critical appraisal', audience_count=10, seed=7)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
                scheduler.last_time = 50
                if not record:
                    scheduler.last_note_time = 49  # Isolate appraisal from the inferred note fallback.
                writer = min((item for item in scheduler.listeners.values() if not item.agent.profile.has_laptop),
                             key=lambda item: item.agent.agent_id)
                writer.agent.state = AudienceState(E=.55, V=valence, C=clarity)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, tagged, ''))
                _, commands, trace = scheduler._evaluate(writer, 50.1)
                relevant = {(command.layer, command.selected_variation_id) for command in commands
                            if command.layer != 'GazeHead' and command.selected_behavior_id in ('EM_05', 'ACT_09')}
                self.assertEqual(relevant, expected)
                if expected:
                    self.assertEqual(trace.selected_valence, 'critical')
                    if not record:
                        self.assertIn('gaze_head.appraisal_presenter_eye_contact', [command.action_id for command in commands])
                if record:
                    self.assertEqual(trace.intended_trigger, 'key_claim')
                    self.assertEqual(len({command.sync_group for command in commands}), 1)
                    self.assertEqual(len({command.agent_id for command in commands}), 1)
                    self.assertEqual(len({command.start_time for command in commands}), 1)

    def test_same_listener_revisits_the_exact_claim_when_its_scope_is_corrected(self):
        from types import SimpleNamespace
        from jev_provider import JevEvaluation, SUPPORT_FOLLOWUP_CUE, speech_anchor
        from note_taking import install_recording_evidence
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.state_engine import initialize_audiences

        claim = 'Accuracy rose by 20 percent, so this works for every speaker.'
        unrelated = 'The questionnaire had three parts.'
        correction = 'To be precise, the increase was observed only in our sample.'

        def jev_response(request):
            data = json.loads(request.content)
            latest = data['state']['latest_speech']
            choices = {'evidence_unit': 'completed_content', 'move': 'Results', 'humor': 'ordinary_speech',
                       'listener_point': 'understood', 'listener_comprehension': 'clear_point',
                       'recording': 'none', 'confusion': 'no_confusion', 'clarification': 'skip',
                       'support_followup': 'prior_2' if latest == correction else 'none', 'argument_relation': 'none',
                       'critical_issue': 'scope_gap' if latest == claim else 'none',
                       'basis_review': 'insufficient_evidence',
                       'cer_validity': 'weak' if latest == claim else 'adequate'}
            answers = {}
            for field, question in data['questions'].items():
                selected = choices.get(field, 'none' if field == 'proposal_review' else 'adequate')
                answers[field] = {'type': 'choice', 'choice': selected, 'confidence': .95,
                                  'probabilities': {option: float(option == selected) for option in question['criteria']}}
            return httpx.Response(200, json={'answers': answers})

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        metrics = SpeechMetrics(duration_s=2, word_count=10, avg_confidence=.95, speech_rate_wps=3.2,
                                vocal_delivery_score=.5, pause_count=0, pause_total_s=0,
                                filler_count=0, repeated_word_count=0)
        with httpx.Client(transport=httpx.MockTransport(jev_response)) as client:
            evaluator = JevEvaluation(client, 'fixture', 'fixture')

            async def score(**kwargs):
                return evaluator.evaluate(kwargs['payload']), metrics, []

            adapter = SimpleNamespace(evaluate_presentation_segment=score)
            install_recording_evidence(adapter, use_scored_points=True)
            tagged = []
            for latest, history in ((claim, []), (unrelated, [claim]), (correction, [claim, unrelated])):
                evaluation, speech, _ = asyncio.run(adapter.evaluate_presentation_segment(payload={
                    'latest_speech': latest, 'recent_segment_notes': history,
                    'utterance_position': 'utterance_boundary'}))
                tagged.append(speech)
                if latest == correction:
                    self.assertIn(SUPPORT_FOLLOWUP_CUE + speech_anchor(claim), evaluation.short_reason)

        self.assertEqual(tagged[0].critical_speech_anchor, speech_anchor(claim))
        self.assertEqual(tagged[1].support_followup_anchor, '')
        options = SmartStartOptions(presentation_title='Scope correction', audience_count=10)
        for match, repair_time in ((True, 56), (False, 56), (True, 68)):
            with self.subTest(match=match, repair_time=repair_time):
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
                critic = max(scheduler.listeners.values(), key=lambda listener: listener.agent.profile.critical_bias)
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.55, V=-.20 if listener is critic else .05, C=.55)
                scheduler.last_time = 50
                session = uuid4()
                seen = []
                followup_faces = []
                repair = tagged[2] if match else tagged[2].model_copy(update={
                    'support_followup_anchor': speech_anchor(unrelated)})
                for step, (at, speech) in enumerate(zip((50, 53, repair_time), [*tagged[:2], repair]), 1):
                    context = SegmentContext(client_time_s=at, utterance_position='utterance_boundary')
                    scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0), context, speech, ''))
                    for tick in range(29):
                        reply = scheduler.tick(session, ReactionRequest(request_id=uuid4(), client_time_s=at + .10 * tick))
                        if reply.study_decision and reply.commands:
                            seen.append((step, reply.study_decision, reply.commands[0]))
                            if reply.study_decision.intended_trigger == 'support_followup_acknowledged':
                                followup_faces.extend((command.agent_id, command.action_id) for command in reply.commands
                                                      if command.layer == 'Face')
                first = [(step, command.agent_id) for step, trace, command in seen
                         if trace.intended_trigger == 'critical_content']
                first_listeners = [agent_id for step, agent_id in first if step == 1]
                self.assertEqual(len(first_listeners), 1)
                self.assertIn('RX_17.lean_back_doubt',
                              [command.selected_variation_id for step, trace, command in seen
                               if step == 1 and trace.intended_trigger == 'critical_content'])
                followups = [(step, trace, command) for step, trace, command in seen
                             if trace.intended_trigger == 'support_followup_acknowledged']
                if match and repair_time == 56:
                    self.assertEqual(len(followups), 1)
                    step, trace, command = followups[0]
                    self.assertEqual((step, command.agent_id), (3, first_listeners[0]))
                    self.assertEqual(command.selected_variation_id, 'RX_04.tension_release')
                    self.assertEqual(trace.evidence_steps, [1, 3])
                    self.assertEqual(trace.selected_valence, 'neutral')
                    self.assertIn((first_listeners[0], 'face.review_release'), followup_faces)
                else:
                    self.assertEqual(followups, [])
                    self.assertEqual(followup_faces, [])

    def test_jev_evaluates_speech_and_local_finish_keeps_the_scores(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult, SpeechWord

        transcript = '두 조건의 차이를 비교하기 위해 참가자는 조건마다 세 분 동안 발표했습니다.'
        transcripts = (
            transcript,
            "Each presenter saw the same number of audience members in both conditions.",
            transcript.rstrip('.') + '!',
            "We collected one rating after each talk to compare perceived responsiveness.",
            "Both groups saw the same actors, so actor choice cannot explain the difference.",
            "The median was two seconds in the linked condition and five in the comparison condition.",
            "This timing difference would let more listeners respond before the next topic.",
            "The maximum observed delay was seven seconds in the comparison condition.",
        )
        stt = Mock()
        stt.transcribe.side_effect = [
            SpeechTextResult(transcript=text, words=[
                SpeechWord(word=word, start=index * .35, end=index * .35 + .3, confidence=.97)
                for index, word in enumerate(text.split())])
            for text in transcripts]
        audio_bytes = io.BytesIO()
        with wave.open(audio_bytes, 'wb') as audio:
            audio.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            audio.writeframes(b'\x01\x00' * 1600)
        requests = []

        def respond(request):
            self.assertEqual(str(request.url), 'https://api.typesafe.ai/v1/systemone')
            self.assertEqual(request.headers['authorization'], 'Bearer fixture-key')
            body = json.loads(request.content)
            index = len(requests)
            self.assertEqual(body['state']['latest_speech'], transcripts[index])
            from jev_provider import QUESTIONS, has_current_question
            expected_questions = set(QUESTIONS)
            if not (body['state'].get('current_slide') or {}).get('text'):
                expected_questions.discard('explanation_grounding')
            if not has_current_question(transcripts[index], body['state']['recent_segment_notes']):
                expected_questions.remove('audience_question')
            if body['state']['recent_segment_notes']:
                expected_questions.add('support_followup')
            self.assertEqual(set(body['questions']), expected_questions)
            requests.append(body)
            answers = {}
            for field, question in body['questions'].items():
                selected = {'move': 'Methods', 'evidence_unit': 'completed_content',
                            'slide_speech_alignment': 'insufficient_evidence',
                            'humor': 'ordinary_speech', 'recording': 'result' if index >= 5 else 'none',
                            'audience_question': 'no_answer_expected', 'confusion': 'no_confusion',
                            'listener_point': {0: 'supported', 4: 'supported', 7: 'none'}.get(index, 'understood'),
                            'listener_comprehension': 'no_clear_point' if index in (5, 7) else 'clear_point',
                            'supporting_material': 'insufficient_evidence', 'cer_validity': 'insufficient_evidence',
                            'clarification': 'skip', 'support_followup': 'none', 'argument_relation': 'none',
                            'critical_issue': 'none', 'proposal_review': 'none', 'design_appraisal': 'none',
                            'basis_review': 'insufficient_evidence'}.get(field, 'strong')
                answers[field] = {'type': 'choice', 'choice': selected, 'confidence': .9,
                                  'probabilities': {key: float(key == selected) for key in question['criteria']}}
            if index == 0:
                answers['listener_point']['confidence'] = .43
                answers['listener_point']['probabilities'].update(none=.20, understood=.37, supported=.43)
            return httpx.Response(200, json={'model': 'jev-fixture', 'answers': answers})

        jev_client = httpx.Client(transport=httpx.MockTransport(respond))
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value=''),
              patch('qwen_provider.create_client', return_value=jev_client)):
            app = server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        path = '/odi/xreal_rehear/evc'
        with (patch.object(speech2text, 'configured_provider', return_value=stt),
              patch('qwen_provider.generate') as qwen, patch('openai_report.generate_structured') as openai,
              TestClient(app) as client):
            self.assertEqual(client.get('/health').json()['evaluation'], 'jev')
            start = client.post(path + '/smart-start', data={'presentation_title': '합성 발표', 'seed': 7,
                                'audience_count': 10, 'independent_reactions': 'true'})
            self.assertEqual(start.status_code, 200, start.text)
            self.assertEqual(json.loads(start.headers['X-Rehear-Study-Settings'])['llm_provider'], 'jev')
            session = start.json()
            session_id = session['session_id']
            headers = {'X-EVC-Session-Token': session['session_token']}
            update = client.post(path + '/update', headers=headers,
                data={'session_id': session_id, 'request_id': str(uuid4()), 'expected_step': 0,
                      'client_time_s': 4, 'utterance_position': 'during_speech'},
                files={'audio': ('synthetic.wav', audio_bytes.getvalue(), 'audio/wav')})
            self.assertEqual(update.status_code, 200, update.text)
            body = update.json()
            self.assertEqual(body['evaluation']['move'], 'Methods')
            self.assertEqual(body['evaluation']['short_reason'], 'speech_point:understood')
            self.assertEqual(body['evaluation']['content']['central_message'], 1)
            self.assertIn('slide_speech_alignment', body['evaluation']['missing_inputs'])
            self.assertTrue(any(agent['state'] != agent['previous_state'] for agent in body['audiences']))
            self.assertEqual(len(requests), 1)
            qwen.assert_not_called()

            session_path = f'{path}/sessions/{session_id}'
            decisions = []
            for index in range(16):
                poll = client.post(session_path + '/reactions', headers=headers,
                                   json={'request_id': str(uuid4()), 'client_time_s': 4 + .12 * index})
                self.assertEqual(poll.status_code, 200, poll.text)
                decisions.append(poll.json())
            self.assertTrue(any(decision['commands'] and decision['study_decision']['evidence_steps'] == [1]
                                for decision in decisions))
            comprehension = [decision for decision in decisions
                              if (decision.get('study_decision') or {}).get('intended_trigger') == 'speech_point_understood'
                              and decision['commands']]
            self.assertEqual(len(comprehension), 1,
                             [d.get('study_decision') for d in decisions if d.get('study_decision')])
            nod_commands = [c for reply in comprehension for c in reply['commands'] if c['layer'] == 'Body']
            self.assertEqual([c['selected_variation_id'] for c in nod_commands], ['CT_01.comprehension_nod'])
            speakers = {c['agent_id'] for c in nod_commands}
            self.assertEqual(len(speakers), 1)
            for step, timestamp, expected_variations in (
                (1, 6.5, ['CT_01.stable_comprehension']),
                (2, 9, []),
                (3, 11.5, ['CT_01.comprehension_nod']),
            ):
                update = client.post(path + '/update', headers=headers,
                    data={'session_id': session_id, 'request_id': str(uuid4()), 'expected_step': step,
                          'client_time_s': timestamp, 'utterance_position': 'utterance_boundary'},
                    files={'audio': ('synthetic.wav', audio_bytes.getvalue(), 'audio/wav')})
                self.assertEqual(update.status_code, 200, update.text)
                following = []
                for index in range(16):
                    poll = client.post(session_path + '/reactions', headers=headers,
                        json={'request_id': str(uuid4()), 'client_time_s': timestamp + .12 * index})
                    self.assertEqual(poll.status_code, 200, poll.text)
                    reply = poll.json()
                    if (reply.get('study_decision') or {}).get('intended_trigger') == 'speech_point_understood':
                        following.extend(command for command in reply['commands'] if command['layer'] == 'Body')
                self.assertEqual([command['selected_variation_id'] for command in following], expected_variations)
                listeners = {command['agent_id'] for command in following}
                self.assertEqual(len(listeners), len(following))
                if expected_variations == ['CT_01.comprehension_nod']:
                    self.assertTrue(speakers.isdisjoint(listeners))
                    speakers.update(listeners)
            for step, timestamp, cue, variations, responses in (
                (4, 17.0, 'speech_point:approval',
                 {'RX_11.approving_nod'}, 1),
                (5, 25.0, 'recording_cue:result', {'ACT_09.note_taking', 'ACT_01.laptoptyping'}, 4),
                (6, 29.0, 'recording_cue:result|speech_point:understood',
                 {'CT_01.comprehension_nod'}, 3),
                (7, 31.0, 'recording_cue:result', set(), 0),
            ):
                update = client.post(path + '/update', headers=headers,
                    data={'session_id': session_id, 'request_id': str(uuid4()), 'expected_step': step,
                          'client_time_s': timestamp, 'utterance_position': 'utterance_boundary'},
                    files={'audio': ('synthetic.wav', audio_bytes.getvalue(), 'audio/wav')})
                self.assertEqual(update.status_code, 200, update.text)
                self.assertIn(cue, update.json()['evaluation']['short_reason'])
                selected = []
                attempts = []
                for index in range(16):
                    poll = client.post(session_path + '/reactions', headers=headers,
                        json={'request_id': str(uuid4()), 'client_time_s': timestamp + .12 * index})
                    self.assertEqual(poll.status_code, 200, poll.text)
                    reply = poll.json()
                    if reply.get('study_decision'):
                        attempts.append(reply['study_decision']['mapping_rule_id'])
                    trace = reply.get('study_decision') or {}
                    if (trace.get('intended_trigger') in (
                            'speech_point_approval', 'speech_point_understood', 'speech_point_key_understood',
                            'speech_point_key_follow', 'result') and reply['commands']):
                        selected.append(reply)
                self.assertEqual(len(selected), responses, (cue, attempts))
                if not variations:
                    continue
                self.assertEqual(selected[0]['study_decision']['evidence_steps'][-1], step + 1)
                # Each response is led by one listener; the leads are all different. An accepted point is the
                # exception that others answer in the same reply (the room echo); other responses stay single.
                leads = [reply['commands'][0]['agent_id'] for reply in selected]
                self.assertEqual(len(set(leads)), responses)
                for reply, lead in zip(selected, leads):
                    own = [c for c in reply['commands'] if c['agent_id'] == lead]
                    others = [c for c in reply['commands'] if c['agent_id'] != lead]
                    self.assertTrue({c['selected_variation_id'] for c in own
                                     if not c['selected_behavior_id'].startswith('FX_')} <= variations)
                    if step == 4:
                        self.assertTrue(others)
                        self.assertTrue({c['selected_variation_id'] for c in others} <=
                                        {'RX_11.approving_nod', 'FX_06.faint_smile', 'FX_18.impressed_not_bad'})
                    else:
                        self.assertEqual(others, [])
                if step == 4:
                    self.assertEqual({c['selected_variation_id'] for c in selected[0]['commands']
                                      if c['agent_id'] == leads[0]}, {'RX_11.approving_nod', 'FX_06.faint_smile'})
                if step == 6:
                    triggers = [item['study_decision']['intended_trigger'] for item in selected]
                    self.assertEqual(triggers, ['speech_point_key_understood', 'speech_point_key_follow',
                                               'speech_point_key_follow'])
            finish = client.post(session_path + '/finish', headers=headers,
                                 json={'request_id': str(uuid4()), 'planned_seconds': 180})
            self.assertEqual(finish.status_code, 200, finish.text)
            self.assertEqual(len(requests), len(transcripts))
            qwen.assert_not_called()
            openai.assert_not_called()
            self.assertEqual(finish.json()['report']['generation']['generator'], 'deterministic-v1')
            client.delete(session_path, headers=headers)

    def test_jev_can_follow_a_specific_slide_reference_before_the_point_ends(self):
        from jev_provider import JevEvaluation, SLIDE_ATTENTION_CUE

        slide_issue = 'specific_reference'
        completeness = 'incomplete'

        def respond(request):
            body = json.loads(request.content)
            choices = {'evidence_unit': completeness, 'move': 'Framework', 'humor': 'ordinary_speech',
                       'recording': 'none', 'audience_question': 'no_answer_expected',
                       'listener_point': 'none', 'listener_comprehension': 'no_clear_point',
                       'confusion': 'no_confusion', 'clarification': 'skip',
                       'slide_confusion': slide_issue, 'argument_relation': 'none', 'critical_issue': 'none'}
            answers = {}
            for field, rubric in body['questions'].items():
                chosen = choices.get(field, 'none' if field == 'proposal_review' else 'insufficient_evidence')
                answers[field] = {'type': 'choice', 'choice': chosen, 'confidence': .91,
                                  'probabilities': {key: float(key == chosen) for key in rubric['criteria']}}
            return httpx.Response(200, json={'answers': answers})

        with httpx.Client(transport=httpx.MockTransport(respond)) as client:
            evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
            evidence = {'latest_speech': '공급망 전반을 Scope 3로 보면', 'utterance_position': 'during_speech'}
            result = evaluator.evaluate({**evidence, 'current_slide': {'text': 'Scope 1 · Scope 2 · Scope 3'}})
            self.assertEqual(result.short_reason, SLIDE_ATTENTION_CUE)
            self.assertIn('language_clarity', result.missing_inputs)
            self.assertEqual(evaluator.evaluate(evidence).short_reason, '')

            evidence = {'latest_speech': '두 집단은 반응량을 기준으로 맞췄습니다.',
                        'utterance_position': 'utterance_boundary',
                        'current_slide': {'text': '반응량 비교', 'layout_observations': {'dense_running_text': True}}}
            slide_issue, completeness = 'hard_to_follow', 'completed_content'
            self.assertEqual(evaluator.evaluate(evidence).short_reason,
                             'confusion_cue:slide_hard_to_follow|live_question:clarify')
            slide_issue = 'hard_to_read'
            self.assertEqual(evaluator.evaluate(evidence).short_reason, 'confusion_cue:slide_hard_to_read')
            slide_issue = 'topic_mismatch'
            self.assertEqual(evaluator.evaluate(evidence).short_reason, 'confusion_cue:slide_topic_mismatch')
            self.assertEqual(evaluator.evaluate({**evidence, 'utterance_position': 'slide_transition'}).short_reason, '')
            completeness = 'incomplete'
            self.assertEqual(evaluator.evaluate(evidence).short_reason, '')

    def test_new_slide_reference_prioritizes_one_listener_already_recording(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        agents = initialize_audiences(SmartStartOptions(presentation_title='Slide comparison', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        listeners = list(scheduler.listeners.values())
        typing = next(listener for listener in listeners if listener.agent.profile.has_laptop)
        watching = next(listener for listener in listeners if not listener.agent.profile.has_laptop)
        for listener in (typing, watching):
            listener.agent.state = AudienceState(E=.3, C=.3, V=.1)
        typing.action = 'ACT_01'
        typing.action_until = 24.4
        typing.agent.cooldowns['ACT_01'] = 21.0
        scheduler.last_publish_step = 2
        evidence = SimpleNamespace(step=2, is_quiet=False, context=SegmentContext(client_time_s=23.1),
                                   metrics=SimpleNamespace(slide_attention=True, speech_point=''))

        def evaluate(listener, when=23.4):
            return scheduler._add_slide_attention(listener, evidence, when,
                (SimpleNamespace(), [], SimpleNamespace(trigger_threshold={})))

        self.assertEqual(evaluate(watching)[1], [])
        evidence.metrics.speech_point = 'understood'
        _, commands, trace = evaluate(typing)
        self.assertEqual(len(commands), 1)
        command = commands[0]
        self.assertEqual((command.agent_id, command.layer, command.action_id),
                         (typing.agent.agent_id, 'Body', 'body.recording_check'))
        self.assertEqual(command.selected_variation_id, 'RX_02.typing_compare')
        self.assertEqual(trace.intended_trigger, 'recording_compares_slide')
        self.assertAlmostEqual(typing.action_until, 24.4 + command.duration + 1.0)
        self.assertEqual(evaluate(typing, 23.5)[1], [])

        scheduler.last_publish_step = evidence.step = 3
        evidence.context.client_time_s = 37.0
        _, commands, trace = evaluate(watching, 39.5)
        self.assertEqual(len(commands), 1)
        self.assertEqual((commands[0].agent_id, commands[0].action_id),
                         (watching.agent.agent_id, 'gaze_head.attentive_slide_check'))
        self.assertEqual(trace.intended_trigger, 'specific_slide_reference')
        self.assertGreaterEqual(commands[0].duration, 1.9)
        self.assertEqual(evaluate(typing, 39.6)[1], [])

        scheduler.last_publish_step = evidence.step = 4
        evidence.context.client_time_s = 52.0
        evidence.metrics.slide_attention = False
        self.assertEqual(evaluate(typing, 52.0)[1], [])
        evidence.metrics.slide_evidence_review = True
        evidence.context.current_slide_index = 3
        watching.action = 'ACT_09'
        watching.action_until = 56.0
        watching.agent.cooldowns['ACT_09'] = 50.0
        _, commands, trace = evaluate(watching, 52.1)
        self.assertEqual([(c.agent_id, c.action_id) for c in commands],
                         [(watching.agent.agent_id, 'gaze_head.recording_slide_compare')])
        self.assertEqual(trace.trigger_threshold['evidence_slide_index'], 3)

        scheduler.last_publish_step = evidence.step = 5
        evidence.context.client_time_s = 66.0
        evidence.metrics.slide_evidence_review = False
        evidence.metrics.understood_point = evidence.metrics.recording_intelligible = True
        evidence.metrics.recording_cue = 'result'
        watching.action_until = 70
        watching.agent.cooldowns['ACT_09'] = 64.0
        _, commands, trace = evaluate(watching, 66.2)
        self.assertEqual([(c.layer, c.selected_variation_id) for c in commands], [('Body', 'RX_01.pen_pause_look')])
        self.assertEqual(trace.intended_trigger, 'recording_checks_presenter')
        self.assertNotIn('evidence_slide_index', trace.trigger_threshold)

        for timestamp, step, supported, relation, expected in (
                (84., 6, True, 'grounded', 'RX_07.underline'),
                (105., 7, False, 'limited', 'RX_08.pen_rest_lean_back')):
            scheduler.last_publish_step = evidence.step = step
            evidence.context.client_time_s = timestamp
            evidence.metrics.supported_point, evidence.metrics.argument_relation = supported, relation
            watching.action_until = timestamp + 6
            watching.agent.cooldowns['ACT_09'] = timestamp - 2
            _, commands, trace = evaluate(watching, timestamp + .2)
            self.assertEqual([c.selected_variation_id for c in commands], [expected])

        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        scheduler.last_time = 23
        typing = next(listener for listener in scheduler.listeners.values() if listener.agent.profile.has_laptop)
        for listener in scheduler.listeners.values():
            listener.agent.state = AudienceState(E=.3, C=.3, V=.1)
        typing.action, typing.action_until = 'ACT_01', 30.0
        typing.agent.cooldowns['ACT_01'] = 20
        metrics = SimpleNamespace(slide_attention=True, speech_point='', assessable_speech=True,
            recording_intelligible=True, duration_s=2, word_count=8, hesitation_only=False,
            semantic_confusion=False, speech_rate_wps=2.5, pause_count=0, pause_total_s=0,
            filler_count=0, repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.4)
        scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0),
            SegmentContext(client_time_s=23, utterance_position='utterance_boundary'), metrics, 'A specific slide term'))
        commands = []
        for tick in range(17):
            response = scheduler.tick(uuid4(), ReactionRequest(request_id=uuid4(), client_time_s=23 + tick * .1))
            commands.extend(c for c in response.commands if c.selected_variation_id == 'RX_02.typing_compare')
        self.assertEqual([c.agent_id for c in commands], [typing.agent.agent_id])

    def test_typing_comparison_requires_relevant_displayed_evidence_and_an_active_typist(self):
        from types import SimpleNamespace
        from note_taking import recording_slide_basis
        from odi.EVC import pipeline
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        chart = SimpleNamespace(text='비교 결과: 12건에서 18건으로 증가', layout_observations={})
        measurement = recording_slide_basis(chart, '18건으로 증가했습니다', '', 'result', '')
        self.assertEqual(measurement, 'displayed_measurement')
        self.assertEqual(recording_slide_basis(chart, '28건으로 증가했습니다', '', 'result', ''), '')
        self.assertEqual(recording_slide_basis(chart, '18건입니다', '', '', ''), '')
        picture = SimpleNamespace(text='', layout_observations={'image_led_visual': True})
        self.assertEqual(recording_slide_basis(picture, '시켜서', '이걸 화분에까지 연결', '', 'implementation'),
                         'visual_demonstration')
        self.assertEqual(recording_slide_basis(picture, '판매하고 기부합니다', '', '', 'implementation'), '')

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        agents = initialize_audiences(SmartStartOptions(presentation_title='Chart evidence', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        scheduler.last_publish_step = 5
        typing = next(listener for listener in scheduler.listeners.values() if listener.agent.profile.has_laptop)
        watching = next(listener for listener in scheduler.listeners.values() if listener is not typing)
        typing.action, typing.action_until = 'ACT_01', 44.
        typing.agent.cooldowns['ACT_01'] = 38.55
        typing.agent.state = AudienceState(E=-.07, C=.22, V=.1)
        evidence = SimpleNamespace(step=5, is_quiet=False,
            context=SegmentContext(client_time_s=39.4, current_slide_index=2),
            metrics=SimpleNamespace(recording_intelligible=True, recording_slide_basis=measurement))

        def compare(listener, at):
            result = (SimpleNamespace(), [], SimpleNamespace(trigger_threshold={}))
            return scheduler._add_slide_attention(listener, evidence, at, result)

        self.assertIs(scheduler._preferred_content_listener(evidence), typing)
        self.assertEqual(compare(watching, 39.6)[1], [])
        self.assertEqual(compare(typing, 43.1)[1], [])
        evidence.context.utterance_position = 'slide_transition'
        self.assertEqual(compare(typing, 39.7)[1], [])
        evidence.context.utterance_position = 'during_speech'
        _, [command], trace = compare(typing, 39.7)
        self.assertEqual(command.selected_variation_id, 'RX_02.typing_compare')
        self.assertEqual(trace.input_feature_code, measurement)
        self.assertEqual(trace.trigger_threshold['evidence_slide_index'], 2)
        self.assertEqual(compare(typing, 40.0)[1], [])

    def test_recording_cooldown_can_use_an_independent_understanding_cue(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        agents = initialize_audiences(SmartStartOptions(presentation_title='Fallback', audience_count=10), 7)
        # Recording and comprehension both use each listener's own eligibility.
        for label, at, note_time, point, understood, expected, responses in (
            ('recording available', 10, -1000, 'recording', True,
             {'ACT_09.note_taking', 'ACT_01.laptoptyping', 'CT_01.comprehension_nod'}, 5),
            ('recording only', 10, -1000, 'recording', False, {'ACT_09.note_taking', 'ACT_01.laptoptyping'}, 4),
            ('note cooldown', 10, 9, 'recording', True, {'CT_01.comprehension_nod'}, 3),
            ('note cue only', 10, 9, 'recording', False, set(), 0),
            ('opening key claim', 10, -1000, 'recording', True, {'CT_01.comprehension_nod'}, 3),
            ('ordinary explanation after a long gap', 60, -1000, 'understood', True, {'ACT_09.note_taking'}, 1),
            ('ordinary explanation after earlier typing', 60, 19, 'understood', True, {'ACT_09.note_taking'}, 1),
            ('ordinary explanation 20 seconds after a note', 60, 40, 'understood', True, {'ACT_09.note_taking'}, 1),
            ('ordinary explanation soon after a note', 60, 48, 'understood', True, {'CT_01.comprehension_nod'}, 1),
            ('ordinary opening explanation', 10, -1000, 'understood', True, {'CT_01.comprehension_nod'}, 1),
        ):
            with self.subTest(label=label):
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.last_note_time = note_time
                scheduler.last_recording_was_typing = label == 'ordinary explanation after earlier typing'
                scheduler.last_time = at
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.55, V=.10, C=.45)
                context = SegmentContext(client_time_s=at, utterance_position='utterance_boundary')
                cue = ('key_claim' if label == 'opening key claim' else 'key_evidence') if point == 'recording' else ''
                metrics = SimpleNamespace(speech_point=point, recording_cue=cue, understood_point=understood,
                    assessable_speech=True, recording_intelligible=True, duration_s=2, word_count=8,
                    hesitation_only=False, semantic_confusion=False, speech_rate_wps=2.5,
                    pause_count=0, pause_total_s=0, filler_count=0, repeated_word_count=0,
                    avg_confidence=.95, vocal_delivery_score=.4)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                session_id = uuid4()
                reactions, triggers = [], []
                for tick in range(15):
                    reply = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=at + tick * .12))
                    if reply.study_decision and reply.study_decision.input_feature_code == 'speech_point':
                        reactions.extend(command.selected_variation_id for command in reply.commands
                                         if command.layer == 'Body')
                        if reply.commands:
                            triggers.append(reply.study_decision.intended_trigger)
                self.assertEqual(len(reactions), responses)
                self.assertTrue(set(reactions) <= expected)
                note_count = sum(reaction.startswith(('ACT_01.', 'ACT_09.')) for reaction in reactions)
                self.assertLessEqual(note_count, 1 if point == 'understood' else 4)
                if point == 'understood':
                    is_recording = bool(expected & {'ACT_01.laptoptyping', 'ACT_09.note_taking'})
                    self.assertEqual(note_count, int(is_recording))
                    self.assertEqual(triggers, ['followed_explanation' if is_recording else 'speech_point_understood'])
                if label == 'recording available':
                    self.assertTrue(reactions[0].startswith(('ACT_01.', 'ACT_09.')))
                    self.assertIn('CT_01.comprehension_nod', reactions[1:])

    def test_jev_waits_for_sustained_hesitation_and_reacts_once(self):
        from live_pace import hesitation_bridge, hesitation_only
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechMetrics, SpeechTextResult
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

        for label, segments, expected in (
            ('short filler then speech', [(30, '어…'), (32.5, '결과를 설명하겠습니다')], []),
            ('slow connected speech', [(30, '먼저'), (32.5, '결과를'), (35, '보겠습니다')], []),
            ('fillers with gaps', [(30, '어…'), (32.5, '음…'), (35, '으…'), (37.5, '음…')], ['sustained_hesitation']),
            ('repeated starters in separate captures', [(30, '내가.'), (32.5, '음.'), (35, '그러니까.'),
                                                        (37.5, '내가.'), (40, '결과를 설명하겠습니다.')],
             ['sustained_hesitation']),
            ('repeated first word', [(30, '제가 제가'), (32.5, '제가 제가'), (35, '제가 제가')], ['sustained_hesitation']),
            ('filler followed by silence', [(30, '어…'), (32.5, None), (35, None), (37.5, None)], ['sustained_hesitation']),
            ('P016 interrupted phrase', [(138.6, '이렇게 그'), (141.1, '네'), (143.6, '아, 주로 그'),
                                         (146.1, None), (148, '주로 이용자의 반응을 살펴봤습니다')],
             ['sustained_hesitation']),
            ('P016 sparse acknowledgments', [(138.5, '먼저 설명을 해주면서.'), (140.1, '이렇게 그.'),
                                            (145.5, '네.'), (148.5, '아, 주로 그 부분을 살펴봤습니다.')],
             ['sustained_hesitation']),
            ('ordinary use of the same words', [(138.6, '이렇게 그 문제를 해결했습니다'), (141.1, '네'),
                                               (143.6, '주로 그 결과를 확인하는 것입니다')], []),
            ('progress resets separated fillers', [(30, '어…'), (32.5, '모두 완료했습니다'),
                                                  (35, '음…'), (37.5, '그리고 결과가 나왔습니다')], []),
        ):
            with self.subTest(label=label):
                options = SmartStartOptions(presentation_title=label, seed=7, audience_count=10)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.45, V=.1, C=.1)
                session_id = uuid4()
                reactions = []
                hesitation_durations = []
                for step, (timestamp, text) in enumerate(segments, 1):
                    words = (text or '').split()
                    recognized = SpeechTextResult(transcript=text or '', words=[
                        {'word': word, 'start': 0, 'end': .6, 'confidence': .95} for word in words])
                    hesitant = hesitation_only(recognized)
                    quiet = text is None
                    metrics = SpeechMetrics(duration_s=2.5 if quiet and step > 2 else .6,
                        word_count=len(words), speech_rate_wps=len(words) / .6, pause_count=0, pause_total_s=0,
                        filler_count=int(hesitant), repeated_word_count=max(0, len(words) - 1) if hesitant else 0,
                        avg_confidence=.95, vocal_delivery_score=0)
                    metrics = metrics.model_copy(update={'hesitation_only': hesitant, 'assessable_speech': not hesitant,
                                                         'hesitation_bridge': hesitation_bridge(text)})
                    context = SegmentContext(client_time_s=timestamp,
                        utterance_position='silence_or_pause' if quiet else 'utterance_boundary')
                    scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0),
                        context, metrics, '', is_quiet=quiet))
                    for index in range(18):
                        response = scheduler.tick(session_id, ReactionRequest(
                            request_id=uuid4(), client_time_s=timestamp + index * .12))
                        if (response.study_decision and
                                response.study_decision.intended_trigger == 'sustained_hesitation'):
                            self.assertLess(timestamp + index * .12, 148)
                            gaze = [c for c in response.commands if c.action_id in
                                    ('gaze_head.presenter_brief_aversion', 'gaze_head.attentive_slide_check')]
                            body = [c for c in response.commands if c.layer == 'Body']
                            if body[0].selected_variation_id == 'RX_10.encouraging_wait':
                                self.assertEqual(gaze, [])
                            else:
                                self.assertEqual(len(gaze), 1)
                                self.assertEqual(gaze[0].sync_group, body[0].sync_group)
                        for command in response.commands:
                            if command.layer == 'Body' and command.selected_variation_id in (
                                    'CT_05.head_tilt_recheck', 'RX_10.encouraging_wait'):
                                reactions.append(response.study_decision.intended_trigger)
                    hesitation_durations.append(scheduler.speech_pace.hesitation_seconds)
                self.assertEqual(reactions, expected)
                observation = scheduler.speech_pace.delivery_observations(quiet_capture_enabled=True)
                self.assertEqual(observation['sustained_hesitation_count'], len(expected))
                self.assertEqual(observation['longest_sustained_hesitation_seconds'],
                    round(max(hesitation_durations), 2) if expected else 0)

    def test_jev_yawns_for_sustained_low_engagement(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

        for case, expected in (
            # A silence that lasts answers itself: one yawn once it has gone on for 24 s, also before the presenter
            # has said anything (test_boredom_escalation: test_long_opening_silence_can_escalate_without_prior_speech).
            ('sustained', 2), ('short', 0), ('engaged', 0), ('silent opening', 1),
            ('speech then silence', 1), ('semantic confusion', 0), ('low state only', 0),
        ):
            with self.subTest(case=case):
                options = SmartStartOptions(presentation_title=case, seed=42, audience_count=10)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 42), 42, .5, .5)
                session_id = uuid4()
                yawns = []
                for frame in range(601):
                    now = frame * .25
                    if frame > 0 and frame % 10 == 0:
                        quiet = case == 'silent opening' or (case == 'speech then silence' and now > 27)
                        low = case != 'engaged' and (case != 'short' or 62.5 <= now < 72.5)
                        for listener in scheduler.listeners.values():
                            listener.agent.profile.topic_interest = .28 if low else .8
                        delta = scheduler.quiet_state_delta(2.5) if quiet else AudienceState(
                            E=-.42 if low else .55, V=-.25 if low else .3, C=.42)
                        slow = low and case not in ('low state only', 'speech then silence')
                        metrics = SpeechMetrics(duration_s=2.5, word_count=0 if quiet else 2 if slow else 7,
                            speech_rate_wps=0 if quiet else .8 if slow else 2.8, pause_count=int(quiet),
                            pause_total_s=2.5 if quiet else 0, filler_count=0, repeated_word_count=0,
                            avg_confidence=0 if quiet else .9, vocal_delivery_score=0).model_copy(update={
                                'assessable_speech': not quiet, 'semantic_confusion': case == 'semantic confusion'})
                        context = SegmentContext(client_time_s=now,
                            utterance_position='silence_or_pause' if quiet else 'during_speech')
                        scheduler.publish(Evidence(frame // 10, delta, context, metrics, '', is_quiet=quiet))
                    response = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=now))
                    for command in response.commands:
                        if command.selected_behavior_id == 'ACT_12':
                            self.assertEqual(len(response.commands), 1)
                            self.assertEqual(command.layer, 'Body')
                            self.assertEqual(response.study_decision.intended_trigger, 'sustained_boredom_yawn')
                            # during speech never in the first 45 s; a long silence may draw one from 24 s on
                            self.assertGreaterEqual(now, 24 if case == 'silent opening' else 45)
                            yawns.append((now, command.agent_id, command.selected_variation_id))
                self.assertEqual(len(yawns), expected, yawns)
                if expected == 2:
                    self.assertGreaterEqual(yawns[1][0] - yawns[0][0], 55)

                    self.assertEqual({yawn[2] for yawn in yawns}, {'ACT_12.yawn_01', 'ACT_12.yawn_02'})

    def test_jev_rear_conversation_requires_two_disengaged_listeners_and_a_long_pause(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechMetrics
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

        for case, expected in (('long pause', 1), ('brief pause', 0), ('one engaged', 0), ('silent opening', 0)):
            with self.subTest(case=case):
                options = SmartStartOptions(presentation_title=case, seed=42, audience_count=10)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 42), 42, .5, .5)
                rear = [member for member in scheduler.listeners.values() if member.agent.profile.row == 'rear']
                self.assertEqual(len(rear), 2)
                session = uuid4()
                reactions = []
                for frame in range(361):
                    now = frame * .25
                    if frame and frame % 10 == 0:
                        quiet = case == 'silent opening' or (now > 40 and (case != 'brief pause' or now <= 47.5))
                        if case == 'one engaged':
                            rear[0].agent.state.E = .70
                        delta = scheduler.quiet_state_delta(2.5) if quiet else AudienceState(E=-.08, V=-.05, C=.02)
                        metrics = SpeechMetrics(duration_s=2.5, word_count=0 if quiet else 7,
                            speech_rate_wps=0 if quiet else 2.8, pause_count=int(quiet), pause_total_s=2.5 if quiet else 0,
                            filler_count=0, repeated_word_count=0, avg_confidence=0 if quiet else .95,
                            vocal_delivery_score=.5).model_copy(update={'assessable_speech': not quiet})
                        context = SegmentContext(client_time_s=now,
                            utterance_position='silence_or_pause' if quiet else 'utterance_boundary')
                        scheduler.publish(Evidence(frame // 10, delta, context, metrics, '', is_quiet=quiet))
                    response = scheduler.tick(session, ReactionRequest(request_id=uuid4(), client_time_s=now))
                    commands = [command for command in response.commands if command.selected_behavior_id == 'ACT_08']
                    if commands:
                        self.assertEqual(response.study_decision.intended_trigger, 'sustained_quiet_rear_conversation')
                        self.assertGreaterEqual(response.study_decision.trigger_threshold['quiet_evidence_seconds'], 14)
                        self.assertEqual(len(commands), 2)
                        self.assertEqual({command.agent_id for command in commands}, {member.agent.agent_id for member in rear})
                        self.assertEqual(len({command.sync_group for command in commands}), 1)
                        self.assertEqual(len({command.start_time for command in commands}), 1)
                        reactions.append(now)
                self.assertEqual(len(reactions), expected, reactions)

    def test_jev_quiet_reactions_follow_two_stages(self):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            app = server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        path = '/odi/xreal_rehear/evc'
        with TestClient(app) as client:
            start = client.post(path + '/smart-start', data={'presentation_title': 'Quiet presentation',
                                'audience_count': 10, 'seed': 7, 'independent_reactions': 'true'})
            self.assertEqual(start.status_code, 200, start.text)
            self.assertEqual(json.loads(start.headers['X-Rehear-Study-Settings'])['reaction_policy_version'],
                             server.LIVE_REACTION_POLICY_VERSION)
            session = start.json()
            session_id = session['session_id']
            session_path = f'{path}/sessions/{session_id}'
            headers = {'X-EVC-Session-Token': session['session_token']}
            stages = []
            for step in range(7):
                timestamp = 4.5 + 2.5 * step
                update = client.post(path + '/update', headers=headers,
                    data={'session_id': session_id, 'request_id': str(uuid4()), 'expected_step': step,
                          'client_time_s': timestamp, 'quiet_seconds': 2.5,
                          'utterance_position': 'silence_or_pause'})
                self.assertEqual(update.status_code, 200, update.text)
                delta = update.json()['delta']['common']
                self.assertAlmostEqual(delta['E'], -.050)
                self.assertAlmostEqual(delta['C'], -.0225)
                self.assertAlmostEqual(delta['V'], 0.0)
                for index in range(13):
                    poll = client.post(session_path + '/reactions', headers=headers,
                                       json={'request_id': str(uuid4()), 'client_time_s': timestamp + .18 * index})
                    self.assertEqual(poll.status_code, 200, poll.text)
                    payload = poll.json()
                    self.assertFalse(any(command['selected_behavior_id'].startswith('ACT_')
                                         for command in payload['commands']))
                    trigger = (payload.get('study_decision') or {}).get('intended_trigger', '')
                    if trigger and trigger.startswith('sustained_quiet_'):
                        command = payload['commands'][0]
                        stages.append((trigger, command['selected_variation_id'], command['agent_id']))
            self.assertEqual([(trigger, variation) for trigger, variation, _ in stages], [
                ('sustained_quiet_check', 'AL_02.slight_head_tilt_check'),
                ('sustained_quiet_disengagement', 'EM_07.closed_posture_negative')])
            self.assertNotEqual(stages[0][2], stages[1][2])
            client.delete(session_path, headers=headers)

    def test_requested_jev_mode_requires_a_key(self):
        with patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': ''}):
            with self.assertRaisesRegex(RuntimeError, 'TYPESAFE_API_KEY'):
                server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

    def test_speech_duration_keeps_state_gain_stable_across_segment_sizes(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Duration', audience_count=10), 7)[0]
        agent.profile.topic_interest = agent.profile.prior_knowledge = .5
        evidence = AudienceState(E=.6, V=.6, C=.6)

        def apply(windows):
            copy = agent.model_copy(deep=True)
            copy.state = AudienceState(E=0, V=0, C=0)
            for duration in windows:
                copy.state, _ = update_audience_state(copy, evidence, .5, .5, study_population=True,
                                                     speech_duration_s=duration)
            return copy.state

        whole, split = apply([8]), apply([2, 2, 4])
        legacy_split = apply([None, None, None])
        for axis in ('E', 'V', 'C'):
            self.assertAlmostEqual(getattr(whole, axis), getattr(split, axis))
            self.assertGreater(getattr(legacy_split, axis), getattr(split, axis))

    def test_presenter_gaze_score_affects_study_engagement_and_preserves_missing_input(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult

        stt = Mock()
        stt.transcribe.return_value = SpeechTextResult(transcript='This explains the comparison across two conditions.')
        clip = io.BytesIO()
        with wave.open(clip, 'wb') as audio:
            audio.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            audio.writeframes(b'\x01\x00' * 1600)

        def respond(schema, *args, **kwargs):
            return schema.model_validate({'move': 'Methods', 'confidence': .8, 'scores': [.4] * 6})

        path = '/odi/xreal_rehear/evc'
        with (TestClient(self.app) as client, patch.object(speech2text, 'configured_provider', return_value=stt),
              patch('qwen_provider.generate', side_effect=respond)):
            start = client.post(path + '/smart-start', data={'presentation_title': 'Presenter gaze',
                                'audience_count': 10, 'independent_reactions': 'true', 'seed': 7})
            self.assertEqual(start.status_code, 200, start.text)
            session_id = start.json()['session_id']
            headers = {'X-EVC-Session-Token': start.json()['session_token']}
            engagement = []
            for step, score in enumerate((.35, 0, -.4, None)):
                form = {'session_id': session_id, 'request_id': str(uuid4()), 'expected_step': step,
                        'client_time_s': 3 * (step + 1)}
                if score is not None:
                    form['gaze_delivery_score'] = score
                update = client.post(path + '/update', headers=headers, data=form,
                                     files={'audio': ('sample.wav', clip.getvalue(), 'audio/wav')})
                self.assertEqual(update.status_code, 200, update.text)
                body = update.json()
                self.assertAlmostEqual(body['evaluation']['delivery']['gaze_delivery'], score or 0)
                self.assertEqual('gaze_delivery_score' in body['evaluation']['missing_inputs'], score is None)
                engagement.append(body['delta']['common']['E'])
            self.assertGreater(engagement[0], engagement[1])
            self.assertGreater(engagement[1], engagement[2])
            self.assertAlmostEqual(engagement[1], engagement[3])
            client.delete(f'{path}/sessions/{session_id}', headers=headers)

    def test_local_finish_saves_live_evaluation_without_another_model_call(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult

        transcript = '두 조건에서 참가자가 같은 시간 동안 발표했습니다.'
        stt = Mock()
        stt.transcribe.return_value = SpeechTextResult(transcript=transcript)
        clip = io.BytesIO()
        with wave.open(clip, 'wb') as audio:
            audio.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            audio.writeframes(b'\x01\x00' * 1600)

        def respond(schema, prompt, payload, *, client, temperature=.2):
            self.assertEqual(payload['latest_speech'], transcript)
            self.assertEqual(temperature, 0)
            self.assertNotIn('short_reason', schema.model_fields)
            self.assertNotIn('segment_note', schema.model_fields)
            return schema.model_validate({'move': 'Methods', 'confidence': .8,
                                          'scores': [.9, .8, .7, .6, .5, .4]})

        path = '/odi/xreal_rehear/evc'
        with (TestClient(self.app) as client,
              patch.object(speech2text, 'configured_provider', return_value=stt),
              patch('qwen_provider.generate', side_effect=respond) as generate):
            session = client.post(path + '/smart-start', data={'presentation_title': '발표 평가'}).json()
            session_id = session['session_id']
            headers = {'X-EVC-Session-Token': session['session_token']}
            update = client.post(path + '/update', headers=headers,
                                 data={'session_id': session_id, 'request_id': str(uuid4()),
                                       'expected_step': 0, 'client_time_s': 8},
                                 files={'audio': ('sample.wav', clip.getvalue(), 'audio/wav')})
            self.assertEqual(update.status_code, 200, update.text)
            self.assertEqual(update.json()['evaluation']['short_reason'], '')
            self.assertEqual(generate.call_count, 1)

            session_path = f'{path}/sessions/{session_id}'
            finish = {'request_id': str(uuid4()), 'planned_seconds': 180}
            report = client.post(session_path + '/finish', headers=headers, json=finish)
            self.assertEqual(report.status_code, 200, report.text)
            self.assertEqual(report.json()['report']['generation']['generator'], 'deterministic-v1')
            self.assertEqual(report.json()['report']['timeline'][0]['source_step'], 1)
            self.assertEqual(generate.call_count, 1)
            stored = client.get(session_path + '/report', headers=headers).json()
            self.assertEqual(stored['report']['timeline'], report.json()['report']['timeline'])
            retry = client.post(session_path + '/finish', headers=headers, json=finish)
            self.assertEqual(retry.json(), report.json())
            self.assertEqual(generate.call_count, 1)
            client.delete(session_path, headers=headers)

    def test_streamed_audio_reuses_text_and_empty_or_disconnected_streams_fall_back(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult

        pcm = b'\x01\x00' * 1600
        buffer = io.BytesIO()
        with wave.open(buffer, 'wb') as clip:
            clip.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            clip.writeframes(pcm)

        mode = 'text'

        def recognize(chunks, rate, language):
            self.assertEqual((rate, language), (16000, 'ko-KR'))
            received = b''
            while chunk := chunks.get(timeout=5):
                received += chunk
            if chunk is None:
                return None
            self.assertEqual(received, pcm)
            return SpeechTextResult(transcript='테스트입니다.' if mode == 'text' else '')

        path = '/odi/xreal_rehear/evc'
        provider = Mock()
        provider.transcribe.return_value = SpeechTextResult(transcript='')
        with (TestClient(self.app) as client,
              patch.object(speech2text, 'configured_provider', return_value=provider),
              patch('qwen_provider.generate', side_effect=self._transcription_fixture_evaluation),
              patch('segment_transcription.recognize_stream', side_effect=recognize) as stream_recognizer):
            start = client.post(path + '/smart-start', data={'presentation_title': 'Streaming test', 'seed': '7'})
            session = start.json()
            session_id = session['session_id']
            headers = {'X-EVC-Session-Token': session['session_token']}
            expected_step = 0
            for mode, expected_calls in (('text', 0), ('empty', 1), ('disconnected', 2)):
                request_id = str(uuid4())
                url = f'{path}/sessions/{session_id}/stream-transcription?request_id={request_id}&rate=16000'
                with self.assertRaises(WebSocketDisconnect):
                    with client.websocket_connect(url):
                        pass
                with client.websocket_connect(url, headers=headers) as socket:
                    socket.send_bytes(pcm[:1200])
                    socket.send_bytes(pcm[1200:])
                    if mode != 'disconnected':
                        socket.send_text('finish')
                        if mode == 'text':
                            self.assertEqual(socket.receive_bytes(), b'\x01')
                        else:
                            with self.assertRaises(WebSocketDisconnect):
                                socket.receive_bytes()
                update = client.post(path + '/update', headers=headers,
                                     data={'session_id': session_id, 'request_id': request_id,
                                           'expected_step': expected_step, 'client_time_s': 8},
                                     files={'audio': ('sample.wav', buffer.getvalue(), 'audio/wav')})
                self.assertEqual(update.status_code, 200, update.text)
                expected_step = update.json()['step']
                self.assertEqual(provider.transcribe.call_count, expected_calls)
            self.assertEqual(stream_recognizer.call_count, 3)
            client.delete(path + '/sessions/' + session_id, headers=headers)

    def test_live_stream_sends_hesitation_and_resumption_before_finishing(self):
        from odi.EVC.schema import SpeechTextResult

        heard_hesitation, heard_resumption = Event(), Event()
        pcm = b'\x01\x00' * 1600

        def recognize(chunks, rate, language, on_speech):
            self.assertEqual(chunks.get(timeout=3), pcm)
            on_speech('이렇게 그… 네… 아, 주로 그…')
            heard_hesitation.set()
            # The next block gives the socket an opportunity to send the pending hint.
            self.assertEqual(chunks.get(timeout=3), pcm)
            self.assertEqual(chunks.get(timeout=3), pcm)
            on_speech('주로 이용자의 반응을 살펴봤습니다')
            heard_resumption.set()
            self.assertEqual(chunks.get(timeout=3), pcm)
            self.assertEqual(chunks.get(timeout=3), b'')
            return SpeechTextResult(transcript='이용자의 반응을 살펴봤습니다.')

        path = '/odi/xreal_rehear/evc'
        with (TestClient(self.app) as client,
              patch('segment_transcription.recognize_stream', side_effect=recognize)):
            session = client.post(path + '/smart-start', data={'presentation_title': 'Live hesitation'}).json()
            session_url = f"{path}/sessions/{session['session_id']}"
            headers = {'X-EVC-Session-Token': session['session_token']}
            url = f'{session_url}/stream-transcription?request_id={uuid4()}&rate=16000&live_hesitation=true'
            with client.websocket_connect(url, headers=headers) as socket:
                socket.send_bytes(pcm)
                self.assertTrue(heard_hesitation.wait(3))
                socket.send_bytes(pcm)
                self.assertEqual(socket.receive_bytes(), b'\x02')
                socket.send_bytes(pcm)
                self.assertTrue(heard_resumption.wait(3))
                socket.send_bytes(pcm)
                self.assertEqual(socket.receive_bytes(), b'\x03')
                socket.send_text('finish')
                self.assertEqual(socket.receive_bytes(), b'\x01')
            client.delete(session_url, headers=headers)

    def test_live_stream_reports_and_revokes_a_boundary_before_finishing(self):
        from odi.EVC.schema import SpeechTextResult
        from segment_transcription import predicts_utterance_boundary

        for text, lang, expected in (
            ('이 부분을 설명합니다', 'ko-KR', True),
            ('효과를 확인했거든요', 'ko-KR', True),
            ('효과를 확인했고 이후', 'ko-KR', False),
            ('음… 그러니까…', 'ko-KR', False),
            ('That was our finding.', 'en-US', True),
            ('When we started to', 'en-US', False),
        ):
            with self.subTest(text=text):
                self.assertEqual(predicts_utterance_boundary(text, lang), expected)

        hinted, revised = Event(), Event()
        pcm = b'\x01\x00' * 1600

        def recognize(chunks, rate, language, on_speech):
            self.assertEqual(chunks.get(timeout=3), pcm)
            on_speech('첫 번째 결과입니다')
            hinted.set()
            self.assertEqual(chunks.get(timeout=3), pcm)
            self.assertEqual(chunks.get(timeout=3), pcm)
            on_speech('첫 번째 결과입니다 그리고 다음 결과는')
            revised.set()
            self.assertEqual(chunks.get(timeout=3), pcm)
            self.assertEqual(chunks.get(timeout=3), b'')
            return SpeechTextResult(transcript='첫 번째 결과입니다.')

        path = '/odi/xreal_rehear/evc'
        with (TestClient(self.app) as client,
              patch('segment_transcription.recognize_stream', side_effect=recognize)):
            session = client.post(path + '/smart-start', data={'presentation_title': 'Boundary prediction'}).json()
            session_url = f"{path}/sessions/{session['session_id']}"
            headers = {'X-EVC-Session-Token': session['session_token']}
            url = f'{session_url}/stream-transcription?request_id={uuid4()}&rate=16000&live_boundary=true'
            with client.websocket_connect(url, headers=headers) as socket:
                socket.send_bytes(pcm)
                self.assertTrue(hinted.wait(3))
                socket.send_bytes(pcm)
                self.assertEqual(socket.receive_bytes(), b'\x04')
                socket.send_bytes(pcm)
                self.assertTrue(revised.wait(3))
                socket.send_bytes(pcm)
                self.assertEqual(socket.receive_bytes(), b'\x05')
                socket.send_text('finish')
                self.assertEqual(socket.receive_bytes(), b'\x01')
            client.delete(session_url, headers=headers)

    def test_prepared_transcription_is_authenticated_and_reused_only_for_matching_audio(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult

        def wav(sample):
            buffer = io.BytesIO()
            with wave.open(buffer, 'wb') as clip:
                clip.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
                clip.writeframes(sample * 1600)
            return ('sample.wav', buffer.getvalue(), 'audio/wav')

        path = '/odi/xreal_rehear/evc'
        provider = Mock()
        expected_step = 0
        with (TestClient(self.app) as client,
              patch.object(speech2text, 'configured_provider', return_value=provider),
              patch('qwen_provider.generate', side_effect=self._transcription_fixture_evaluation)):
            start = client.post(path + '/smart-start', data={'presentation_title': 'Test', 'seed': '7'})
            self.assertEqual(start.headers['X-Rehear-Prepare-Transcription'], '1')
            session = start.json()
            headers = {'X-EVC-Session-Token': session['session_token']}
            for transcript, update_audio, expected_calls in (
                ('테스트입니다.', wav(b'\x00\x00'), 1), ('테스트입니다.', wav(b'\x01\x00'), 2),
                ('', wav(b'\x00\x00'), 2),
            ):
                provider.reset_mock()
                provider.transcribe.return_value = SpeechTextResult(transcript=transcript)
                fields = {'session_id': session['session_id'], 'request_id': str(uuid4())}
                original = {'audio': wav(b'\x00\x00')}
                prepare_url = path + '/prepare-transcription'
                self.assertEqual(client.post(prepare_url, data=fields, files=original).status_code, 401)
                prepared = client.post(prepare_url, data=fields, headers=headers, files=original)
                self.assertEqual(prepared.status_code, 200)
                self.assertEqual(prepared.json()['ready'], bool(transcript))
                update = client.post(path + '/update', data=dict(fields, expected_step=expected_step, client_time_s=8),
                                     headers=headers, files={'audio': update_audio})
                self.assertEqual(update.status_code, 200, update.text)
                expected_step = update.json()['step']
                self.assertEqual(provider.transcribe.call_count, expected_calls)
            client.delete(path + '/sessions/' + session['session_id'], headers=headers)

    def test_slide_confusion_becomes_the_matching_slide_check_action(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        for issue, intelligible, expected in (
            ('hard_to_read', True, 'ACT_11.confused_01'),
            ('hard_to_follow', True, 'ACT_11.confused_02'),
            ('topic_mismatch', True, 'ACT_11.confused_02'),
            ('hard_to_read', False, None),
            ('', True, None),
        ):
            with self.subTest(issue=issue, intelligible=intelligible):
                agents = initialize_audiences(SmartStartOptions(presentation_title='Slide review', audience_count=10), 7)
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.last_time = 26
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.4, V=.1, C=.1)
                    listener.agent.cooldowns['CT_05.head_tilt_recheck'] = 25.0
                context = SegmentContext(client_time_s=26, utterance_position='utterance_boundary')
                metrics = SimpleNamespace(slide_confusion=issue, semantic_confusion=bool(issue),
                    assessable_speech=True, recording_intelligible=intelligible, duration_s=2, word_count=8,
                    speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                    repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.4)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                session_id = uuid4()
                seen = []
                for tick in range(17):
                    reply = scheduler.tick(session_id,
                        ReactionRequest(request_id=uuid4(), client_time_s=26 + tick * .12))
                    seen.extend(c for c in reply.commands if c.selected_behavior_id in ('ACT_11', 'CT_05'))
                self.assertEqual([c.selected_variation_id for c in seen], [expected, expected] if expected else [])
                if expected:
                    command, gaze = seen
                    self.assertEqual((command.layer, command.blend_mode, command.intensity), ('Body', 'override', 1.0))
                    self.assertEqual((gaze.layer, gaze.action_id, gaze.sync_group),
                                     ('GazeHead', 'gaze_head.attentive_slide_check', command.sync_group))
                    self.assertAlmostEqual(command.duration, 179 / 30)
                    self.assertLess(command.start_time - 26, 1.5)
                    self.assertEqual(scheduler.listeners[command.agent_id].action, 'ACT_11')

    def test_soft_recognized_speech_initiates_a_listening_check(self):
        from array import array
        from pathlib import Path
        from tempfile import TemporaryDirectory
        import sys
        from segment_transcription import voiced_level_dbfs
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechWord
        from odi.EVC.state_engine import initialize_audiences

        with TemporaryDirectory() as directory:
            path = str(Path(directory) / 'segment.wav')
            words = [SpeechWord(word='설명', start=.1, end=1.4)]
            levels = []
            for amplitude in (120, 1800):
                with wave.open(path, 'wb') as wav:
                    wav.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
                    pcm = array('h', (amplitude, -amplitude)) * 12000
                    if sys.byteorder != 'little':
                        pcm.byteswap()
                    wav.writeframes(pcm.tobytes())
                levels.append(voiced_level_dbfs(path, words))
            self.assertIsNone(voiced_level_dbfs(path, []))
        self.assertLess(levels[0], -42)
        self.assertGreater(levels[1], -42)

        with patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        for second_level, expected in ((levels[0], True), (levels[1], False), (None, False)):
            agents = initialize_audiences(SmartStartOptions(presentation_title='Speech audibility', audience_count=10), 7)
            scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
            scheduler.last_time = 20
            for listener in scheduler.listeners.values():
                listener.agent.state = AudienceState(E=.4, V=.1, C=.2)
            session_id = uuid4()
            observed = []
            for step, level in enumerate((levels[0], second_level), 1):
                at = 20 + step * 1.5
                metrics = SimpleNamespace(voice_level_dbfs=level, duration_s=1.5, word_count=5, speech_rate_wps=3.3,
                    pause_count=0, pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.92,
                    vocal_delivery_score=.5, assessable_speech=True)
                context = SegmentContext(client_time_s=at, utterance_position='during_speech')
                scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                for tick in range(12):
                    response = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=at + tick * .1))
                    if response.study_decision and response.study_decision.intended_trigger == 'sustained_low_voice':
                        self.assertEqual(step, 2)
                        observed.extend(command.action_id for command in response.commands)
            self.assertEqual(observed, ['body.slight_head_tilt_check', 'gaze_head.presenter_eye_contact',
                                        'face.listening_strain'] if expected else [])

    def test_voice_changes_react_to_sustained_deviation_from_this_presenter(self):
        from live_pace import SpeechPace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        with patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        for changes, trigger, face in (
            ([-35, -36, -36], 'voice_level_drop', 'face.listening_strain'),
            ([-19, -18, -18], 'voice_level_rise', 'face.voice_emphasis'),
            ([-36, -29, -30], None, None),
        ):
            with self.subTest(changes=changes):
                agents = initialize_audiences(SmartStartOptions(presentation_title='Delivery', audience_count=10), 7)
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.speech_pace = SpeechPace()
                scheduler.last_time = 22
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.4, C=.25, V=0)
                found = []
                for step, level in enumerate([-28, -29, -28, *changes], 1):
                    at = 22 + step * 1.5
                    if step == 5:
                        scheduler.last_evaluation_end = at + 3.0
                        scheduler.last_transient = at - .1
                    metrics = SimpleNamespace(voice_level_dbfs=level, duration_s=1.5, word_count=5,
                        pause_count=0, pause_total_s=0, filler_count=0, repeated_word_count=0,
                        avg_confidence=.92, vocal_delivery_score=.5, assessable_speech=True)
                    context = SegmentContext(client_time_s=at, utterance_position='during_speech')
                    scheduler.publish(Evidence(step, AudienceState(E=0, C=0, V=0), context, metrics, ''))
                    for tick in range(13):
                        response = scheduler.tick(uuid4(), ReactionRequest(request_id=uuid4(), client_time_s=at + tick * .1))
                        if response.study_decision and (response.study_decision.intended_trigger or '').startswith('voice_level_'):
                            found.append((step, response))
                if trigger is None:
                    self.assertEqual(found, [])
                    continue
                (step, response), = found
                self.assertEqual(step, 5)
                self.assertEqual(response.study_decision.intended_trigger, trigger)
                self.assertEqual(response.study_decision.selected_valence, 'neutral')
                self.assertLess(response.commands[0].start_time - (22 + step * 1.5), .25)
                self.assertEqual([item.action_id for item in response.commands if item.layer == 'Face'], [face])
                self.assertEqual(any(item.layer == 'Body' for item in response.commands), trigger == 'voice_level_drop')

    def test_jev_routes_fresh_semantic_confusion_to_a_listener_still_following(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        for engaged, valence, clarity, concrete, expected in (
            (-.10, .10, .10, True, 'RX_15.puzzled_tilt'),
            (.35, -.40, -.15, True, 'CT_06.furrowed_head_tilt'),
            (-.65, .10, .10, True, None),
            (-.10, .10, .10, False, None),
        ):
            with self.subTest(engaged=engaged, valence=valence, concrete=concrete):
                agents = initialize_audiences(SmartStartOptions(presentation_title='A comparison', audience_count=10), 7)
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.last_time = 26
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=engaged, V=valence, C=clarity)
                context = SegmentContext(client_time_s=26, utterance_position='utterance_boundary')
                metrics = SimpleNamespace(semantic_confusion=concrete, assessable_speech=True, duration_s=2,
                    word_count=8, speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                    repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.4)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                session_id = uuid4()
                choices = []
                puzzled_faces = []
                for tick in range(17):
                    reply = scheduler.tick(session_id,
                        ReactionRequest(request_id=uuid4(), client_time_s=26 + tick * .12))
                    if reply.study_decision and reply.study_decision.intended_trigger == 'semantic_confusion':
                        choices.extend(c for c in reply.commands if c.layer == 'Body' and
                                       c.selected_behavior_id in ('CT_05', 'CT_06', 'RX_15'))
                        puzzled_faces.extend(c for c in reply.commands if c.selected_behavior_id == 'FX_14')
                self.assertEqual(bool(choices), expected is not None)
                self.assertEqual(bool(puzzled_faces), expected is not None)
                if expected:
                    self.assertEqual({c.selected_variation_id for c in choices}, {expected})
                    self.assertEqual(len({c.agent_id for c in choices}), 1)
                    self.assertEqual({c.agent_id for c in puzzled_faces}, {choices[0].agent_id})
                    if expected == 'RX_15.puzzled_tilt':
                        self.assertLess(puzzled_faces[0].start_time, choices[0].start_time)

    def test_rejected_semantic_reactions_expose_the_gate_in_wire_trace(self):
        from types import SimpleNamespace
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        for flags, state, expected in (
            ({'critical_content': True}, AudienceState(E=.4, V=.25, C=.3),
             'critical_content:blocked:listener_state'),
            ({'slide_confusion': 'hard_to_read', 'semantic_confusion': True}, AudienceState(E=-.6, V=0, C=.2),
             'slide_hard_to_read:blocked:listener_state'),
            ({'logical_contradiction': True}, AudienceState(E=-.6, V=0, C=.2),
             'logical_contradiction:blocked:listener_state'),
            ({'speech_point': 'approval'}, AudienceState(E=.4, V=0, C=.3),
             'speech_point_approval:blocked:listener_valence'),
        ):
            with self.subTest(flag=flags):
                opts = SmartStartOptions(presentation_title='Diagnostic fixture', audience_count=10)
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(opts, 7), 7, .5, .5)
                scheduler.last_time = 26
                for listener in scheduler.listeners.values():
                    listener.agent.state = state.model_copy()
                context = SegmentContext(client_time_s=26, utterance_position='utterance_boundary')
                metrics = SimpleNamespace(assessable_speech=True, recording_intelligible=True, duration_s=2,
                    word_count=8, speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                    repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.4, **flags)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                session = uuid4()
                rules = []
                for tick in range(17):
                    response = scheduler.tick(session, ReactionRequest(request_id=uuid4(), client_time_s=26 + tick * .12))
                    trace = response.model_dump()['study_decision']
                    if trace:
                        rules.extend(trace['mapping_rule_id'])
                self.assertIn(expected, rules)


if __name__ == '__main__':
    unittest.main()
