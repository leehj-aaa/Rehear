import io
import json
import os
import unittest
from unittest.mock import Mock, patch
from uuid import uuid4
import wave
from fastapi.testclient import TestClient
import httpx
from starlette.websockets import WebSocketDisconnect
import server


class RecordingServerTests(unittest.TestCase):
    def setUp(self):
        # Only omit secret loading. No network/model provider is replaced or called.
        with patch.object(server, 'load_settings'):
            self.app = server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='qwen')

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

    def test_speech_and_answer_routes_exist(self):
        paths = self.app.openapi()['paths']
        for suffix in ('speech', 'answer'):
            self.assertIn('post', paths['/odi/xreal_rehear/evc/sessions/{session_id}/questions/{index}/' + suffix])

    def test_jev_evaluates_speech_and_qwen_writes_the_report(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult, SpeechWord

        transcript = '두 조건의 차이를 비교하기 위해 참가자는 조건마다 세 분 동안 발표했습니다.'
        stt = Mock()
        stt.transcribe.return_value = SpeechTextResult(transcript=transcript, words=[
            SpeechWord(word=word, start=index * .35, end=index * .35 + .3, confidence=.97)
            for index, word in enumerate(transcript.split())])
        audio_bytes = io.BytesIO()
        with wave.open(audio_bytes, 'wb') as audio:
            audio.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            audio.writeframes(b'\x01\x00' * 1600)
        requests = []

        def respond(request):
            self.assertEqual(str(request.url), 'https://api.typesafe.ai/v1/systemone')
            self.assertEqual(request.headers['authorization'], 'Bearer fixture-key')
            body = json.loads(request.content)
            self.assertEqual(body['state']['latest_speech'], transcript)
            self.assertEqual(len(body['questions']), 8)
            requests.append(body)
            answers = {}
            for field, question in body['questions'].items():
                selected = {'move': 'Methods', 'slide_speech_alignment': 'insufficient_evidence',
                            'humor': 'ordinary_speech'}.get(field, 'strong')
                answers[field] = {'type': 'choice', 'choice': selected, 'confidence': .9,
                                  'probabilities': {key: float(key == selected) for key in question['criteria']}}
            return httpx.Response(200, json={'model': 'jev-fixture', 'answers': answers})

        def report_response(schema, prompt, payload, *, client):
            self.assertEqual(payload['segments'][0]['transcript'], transcript)
            self.assertEqual(payload['segments'][0]['time_sec'], 4)
            return schema.model_validate({'title': '발표 방법', 'description': '발표 조건을 설명했습니다.',
                'timeline_explanations': [{'step': step, 'explanation': '조건별 발표 시간을 제시했습니다.'}
                                          for step in payload['timeline_steps']]})

        jev_client = httpx.Client(transport=httpx.MockTransport(respond))
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('qwen_provider.create_client', return_value=jev_client)):
            app = server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        path = '/odi/xreal_rehear/evc'
        with (patch.object(speech2text, 'configured_provider', return_value=stt),
              patch('qwen_provider.generate', side_effect=report_response) as qwen,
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
                data={'session_id': session_id, 'request_id': str(uuid4()), 'expected_step': 0, 'client_time_s': 4},
                files={'audio': ('synthetic.wav', audio_bytes.getvalue(), 'audio/wav')})
            self.assertEqual(update.status_code, 200, update.text)
            body = update.json()
            self.assertEqual(body['evaluation']['move'], 'Methods')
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
            finish = client.post(session_path + '/finish', headers=headers,
                                 json={'request_id': str(uuid4()), 'planned_seconds': 180})
            self.assertEqual(finish.status_code, 200, finish.text)
            self.assertEqual(len(requests), 1)
            qwen.assert_called_once()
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

    def test_live_evaluation_defers_explanation_to_report(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult

        transcript = '두 조건에서 참가자가 같은 시간 동안 발표했습니다.'
        explanation = '조건별 발표 시간을 동일하게 설정해 비교 방법을 명확히 설명했습니다.'
        stt = Mock()
        stt.transcribe.return_value = SpeechTextResult(transcript=transcript)
        clip = io.BytesIO()
        with wave.open(clip, 'wb') as audio:
            audio.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            audio.writeframes(b'\x01\x00' * 1600)

        def respond(schema, prompt, payload, *, client):
            if 'latest_speech' in payload:
                self.assertNotIn('short_reason', schema.model_fields)
                self.assertNotIn('segment_note', schema.model_fields)
                return schema.model_validate({
                    'move': 'Methods', 'confidence': .8,
                    'scores': [.9, .8, .7, .6, .5, .4]})
            self.assertEqual(payload['timeline_steps'], [1])
            self.assertEqual(payload['segments'][0]['transcript'], transcript)
            self.assertEqual(payload['segments'][0]['time_sec'], 8)
            self.assertEqual(payload['segments'][0]['scores']['organization'], .9)
            self.assertEqual(payload['segments'][0]['scores']['language_clarity'], .5)
            self.assertEqual(payload['segments'][0]['scores']['slide_speech_alignment'], 0)
            return schema.model_validate({'title': '발표 방법', 'description': explanation,
                                          'timeline_explanations': [{'step': 1, 'explanation': explanation}]})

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
            self.assertEqual(report.json()['report']['timeline'][0]['description'], explanation)
            self.assertEqual(generate.call_count, 2)
            stored = client.get(session_path + '/report', headers=headers).json()
            self.assertEqual(stored['report']['timeline'], report.json()['report']['timeline'])
            retry = client.post(session_path + '/finish', headers=headers, json=finish)
            self.assertEqual(retry.json(), report.json())
            self.assertEqual(generate.call_count, 2)
            client.delete(session_path, headers=headers)

    def test_streamed_audio_reuses_result_and_disconnect_falls_back(self):
        from odi.EVC import speech2text
        from odi.EVC.schema import SpeechTextResult

        pcm = b'\x01\x00' * 1600
        buffer = io.BytesIO()
        with wave.open(buffer, 'wb') as clip:
            clip.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            clip.writeframes(pcm)

        def recognize(chunks, rate, language):
            self.assertEqual((rate, language), (16000, 'ko-KR'))
            received = b''
            while chunk := chunks.get(timeout=5):
                received += chunk
            if chunk is None:
                return None
            self.assertEqual(received, pcm)
            return SpeechTextResult(transcript='')

        path = '/odi/xreal_rehear/evc'
        provider = Mock()
        provider.transcribe.return_value = SpeechTextResult(transcript='')
        with (TestClient(self.app) as client,
              patch.object(speech2text, 'configured_provider', return_value=provider),
              patch('segment_transcription.recognize_stream', side_effect=recognize) as stream_recognizer):
            start = client.post(path + '/smart-start', data={'presentation_title': 'Streaming test', 'seed': '7'})
            session = start.json()
            session_id = session['session_id']
            headers = {'X-EVC-Session-Token': session['session_token']}
            for finish in (True, False):
                request_id = str(uuid4())
                url = f'{path}/sessions/{session_id}/stream-transcription?request_id={request_id}&rate=16000'
                with self.assertRaises(WebSocketDisconnect):
                    with client.websocket_connect(url):
                        pass
                with client.websocket_connect(url, headers=headers) as socket:
                    socket.send_bytes(pcm[:1200])
                    socket.send_bytes(pcm[1200:])
                    if finish:
                        socket.send_text('finish')
                        self.assertEqual(socket.receive_bytes(), b'\x01')
                update = client.post(path + '/update', headers=headers,
                                     data={'session_id': session_id, 'request_id': request_id,
                                           'expected_step': 0, 'client_time_s': 8},
                                     files={'audio': ('sample.wav', buffer.getvalue(), 'audio/wav')})
                self.assertEqual(update.status_code, 200, update.text)
                self.assertEqual(provider.transcribe.call_count, 0 if finish else 1)
            self.assertEqual(stream_recognizer.call_count, 2)
            client.delete(path + '/sessions/' + session_id, headers=headers)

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
        provider.transcribe.return_value = SpeechTextResult(transcript='')
        with TestClient(self.app) as client, patch.object(speech2text, 'configured_provider', return_value=provider):
            start = client.post(path + '/smart-start', data={'presentation_title': 'Test', 'seed': '7'})
            self.assertEqual(start.headers['X-Rehear-Prepare-Transcription'], '1')
            session = start.json()
            headers = {'X-EVC-Session-Token': session['session_token']}
            for update_audio, expected_calls in ((wav(b'\x00\x00'), 1), (wav(b'\x01\x00'), 2)):
                provider.reset_mock()
                fields = {'session_id': session['session_id'], 'request_id': str(uuid4())}
                original = {'audio': wav(b'\x00\x00')}
                prepare_url = path + '/prepare-transcription'
                self.assertEqual(client.post(prepare_url, data=fields, files=original).status_code, 401)
                self.assertEqual(client.post(prepare_url, data=fields, headers=headers, files=original).status_code, 200)
                update = client.post(path + '/update', data=dict(fields, expected_step=0, client_time_s=8),
                                     headers=headers, files={'audio': update_audio})
                self.assertEqual(update.status_code, 200, update.text)
                self.assertEqual(provider.transcribe.call_count, expected_calls)
            client.delete(path + '/sessions/' + session['session_id'], headers=headers)


if __name__ == '__main__':
    unittest.main()
