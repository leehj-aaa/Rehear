import asyncio
from types import SimpleNamespace
import unittest
from unittest.mock import AsyncMock, patch
from uuid import uuid4

from fastapi import FastAPI, HTTPException
import httpx

from live_audience_reply import LiveAudienceReply
from live_clarification import (ANSWER_PROMPT, BEFORE_PROMPT, QUESTION_PROMPT,
                                _only_explicit_correction, install_clarification, question_draft)


class ClarificationTests(unittest.TestCase):
    def test_question_requires_an_exact_anchor_and_one_short_question(self):
        latest = 'We matched the reaction load across both conditions.'
        self.assertIsNone(question_draft('{"anchor":"the timing", "question":"How was timing measured?"}', latest, 'en'))
        self.assertIsNone(question_draft('{"anchor":"reaction load", "question":"Timing? Frequency?"}', latest, 'en'))
        self.assertIsNone(question_draft('{"anchor":"reaction load", "reference":"reaction load", '
                                         '"question":"How many people used the app?"}', latest, 'en'))
        self.assertEqual(question_draft('{"anchor":"reaction load", "reference":"reaction load", '
                                        '"question":"How did you measure reaction load?"}',
                                       latest, 'en'), ('reaction load', 'How did you measure reaction load?'))
        self.assertIsNone(question_draft('{"anchor":"reaction load", "question":"How did you measure it?"}',
                                         latest, 'ko'))

    def test_short_korean_reference_distinguishes_measure_from_generic_word(self):
        latest = '설문은 5점 척도로 진행했습니다.'
        question = '설문의 척도는 5점과 7점 중 어느 쪽인가요?'
        self.assertEqual(question_draft(
            '{"anchor":"설문은 5점 척도로 진행했습니다.","reference":"척도","question":"' + question + '"}',
            latest, 'ko'), (latest, question))
        self.assertIsNone(question_draft(
            '{"anchor":"방법은 5점 척도입니다.","reference":"방법","question":"방법은 무엇인가요?"}',
            '방법은 5점 척도입니다.', 'ko'))

    def test_explicit_correction_and_shared_noun_reference(self):
        corrected = '제가 아까 잘못 말씀드렸습니다. 정확히는 평가 항목이 5점 척도입니다.'
        self.assertTrue(_only_explicit_correction(corrected))
        self.assertFalse(_only_explicit_correction(corrected + ' 참여 인원은 다시 확인이 필요합니다.'))
        latest = '참가자는 각자 한 조건만 경험했습니다.'
        question = '참가자는 두 조건 중 하나만 경험했나요?'
        self.assertEqual(question_draft(
            '{"anchor":"' + latest + '","reference":"각자 한 조건","question":"' + question + '"}',
            latest, 'ko'), (latest, question))

    def test_prepare_cancel_and_review_the_answer_against_post_question_speech(self):
        async def run():
            session, source, explained, answered = (uuid4() for _ in range(4))
            source_text = 'We matched the reaction load across both conditions.'
            early_text = 'We used the number of reactions for that comparison.'
            answer_text = 'We counted individual reactions in each session.'
            source_response = SimpleNamespace(step=1, evaluation=SimpleNamespace(short_reason='live_question:clarify'),
                                             latest_speech=source_text, current_slide_index=0, accepted_client_time_s=3)
            record = SimpleNamespace(step=1, presentation_status='running', request_cache={source: source_response},
                                     slides=[], transcript_segments=[])

            async def authorize(session_id, token):
                if session_id != session or token != 'fixture-token':
                    raise HTTPException(401)
                return record

            async def provider(_client, prompt, evidence, **_):
                if prompt == QUESTION_PROMPT:
                    self.assertEqual(evidence['latest_speech'], source_text)
                    return '{"anchor":"reaction load", "reference":"reaction load", "question":"What counted as reaction load?"}'
                if prompt == BEFORE_PROMPT:
                    self.assertEqual(evidence['subsequent_speech'], [early_text])
                    return 'skip'
                self.assertEqual(prompt, ANSWER_PROMPT)
                self.assertEqual(evidence['subsequent_speech'], [answer_text])
                return 'clear'

            app = FastAPI()
            speech = LiveAudienceReply('fixture-key')
            speech.client = None
            speech.synthesize = AsyncMock(return_value=b'\x20\x10' * 1600)
            routes = SimpleNamespace(session_store=SimpleNamespace(get_authorized_session=authorize),
                                     _required_token=lambda token: token, _http_error=lambda error: error)
            install_clarification(app, routes, speech)
            path = f'/odi/xreal_rehear/evc/sessions/{session}/live-clarification/{source}'
            headers = {'X-EVC-Session-Token': 'fixture-token'}
            with patch('live_clarification.decide', side_effect=provider):
                async with httpx.AsyncClient(transport=httpx.ASGITransport(app), base_url='http://test') as client:
                    self.assertEqual((await client.post(path + '?actor=M01')).status_code, 401)

                    async def slow_decision(*_, **__):
                        await asyncio.sleep(.2)

                    with patch('live_clarification.decide', side_effect=slow_decision):
                        late = await client.post(path + '?actor=M01&language=en&budget_ms=20', headers=headers)
                    self.assertEqual(late.status_code, 204)
                    self.assertEqual(late.headers['X-Rehear-Reply-Mode'], 'deadline_missed')
                    speech.synthesize.assert_not_awaited()

                    question = await client.post(path + '?actor=M01&language=en', headers=headers)
                    self.assertEqual(question.content, b'\x20\x10' * 1600)
                    self.assertEqual(speech.synthesize.await_count, 1)
                    record.step = 2
                    record.request_cache[explained] = SimpleNamespace(step=2)
                    record.transcript_segments.append(SimpleNamespace(step=2, client_time_s=5, text=early_text))
                    later = await client.post(f'{path}/review?through={explained}', headers=headers)
                    self.assertEqual(later.headers['X-Rehear-Clarification'], 'skip')
                    record.step = 3
                    record.request_cache[answered] = SimpleNamespace(step=3)
                    record.transcript_segments.append(SimpleNamespace(step=3, client_time_s=8, text=answer_text))
                    silent = await client.post(f'{path}/review?through={answered}&after=6', headers=headers)
                    self.assertEqual(silent.headers['X-Rehear-Clarification'], 'clear')
                    self.assertEqual(silent.content, b'')
                    voiced = await client.post(f'{path}/review?through={answered}&after=6&voice_ack=true', headers=headers)
                    self.assertEqual(voiced.headers['X-Rehear-Clarification'], 'clear')
                    self.assertEqual(voiced.content, b'\x20\x10' * 1600)
                    self.assertEqual(speech.synthesize.await_args.args[-1], 'Oh, I see.')

        asyncio.run(run())
