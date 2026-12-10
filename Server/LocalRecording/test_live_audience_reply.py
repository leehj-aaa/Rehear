import asyncio
import io
import json
import os
import struct
from types import SimpleNamespace
import unittest
from unittest.mock import AsyncMock, patch
from uuid import uuid4
import wave

from fastapi import FastAPI, HTTPException
import httpx

from live_audience_reply import LiveAudienceReply, REPLY_MAX_TOKENS, TYPECAST_URL, VOICES, answer_text, wave_pcm
from segment_transcription import may_invite_a_reply


class SplitWav(httpx.AsyncByteStream):
    async def __aiter__(self):
        pcm = b'\x00\x10' * 6000
        audio = io.BytesIO()
        with wave.open(audio, 'wb') as writer:
            writer.setparams((1, 2, 32000, 0, 'NONE', 'not compressed'))
            writer.writeframes(pcm)
        data = audio.getvalue()
        for start, end in ((0, 5), (5, 21), (21, 43), (43, 71), (71, len(data))):
            yield data[start:end]


class LiveReplyTests(unittest.TestCase):
    def test_identical_reply_audio_is_reused_for_the_same_voice(self):
        async def run():
            calls = []

            def respond(request):
                calls.append(json.loads(request.content)['voice_id'])
                return httpx.Response(200, stream=SplitWav())

            reply = LiveAudienceReply('fixture')
            async with httpx.AsyncClient(transport=httpx.MockTransport(respond)) as reply.client:
                text = '네, 들어본 적 있어요.'
                first = await reply.synthesize(VOICES['M03'], 'ko', text)
                self.assertEqual(await reply.synthesize(VOICES['M03'], 'ko', text), first)
                self.assertEqual(await reply.synthesize(VOICES['W03'], 'ko', text), first)
                self.assertEqual(calls, [VOICES['M03'], VOICES['W03']])

        asyncio.run(run())

    def test_draft_reuse_matches_session_and_all_question_evidence(self):
        async def run():
            reply = LiveAudienceReply('fixture')
            reply.generate_draft = AsyncMock(return_value='네, 들어본 적 있어요.')
            evidence = ('들어보신 적 있으신가요?', ['추천 알고리즘 발표입니다.'], '개인화', 'ko')
            other_slide = (*evidence[:2], '다른 자료', evidence[-1])
            await reply.draft_for_session('first', evidence)
            await reply.draft_for_session('first', evidence)
            self.assertEqual(reply.generate_draft.await_count, 1)
            await reply.draft_for_session('second', evidence)
            await reply.draft_for_session('first', other_slide)
            self.assertEqual(reply.generate_draft.await_count, 3)

        asyncio.run(run())

    def test_split_question_retains_subject_and_starts_draft(self):
        from jev_provider import has_current_question

        head, tail = '추천이라는 말을 들어본 적이.', '있으신가요?'
        record = SimpleNamespace(transcript_segments=[
            SimpleNamespace(step=1, client_time_s=8, text='추천 알고리즘 이야기입니다.'),
            SimpleNamespace(step=2, client_time_s=9, text=head),
        ], slides=[], accepted_client_time_s=9)
        self.assertFalse(has_current_question(tail))
        self.assertTrue(has_current_question(tail, [head]))
        self.assertTrue(may_invite_a_reply(tail))
        expected = '추천이라는 말을 들어본 적이 있으신가요?'
        evidence = LiveAudienceReply.evidence(record, tail, 'ko', 3, 10, 0)
        self.assertEqual(evidence, (expected, ['추천 알고리즘 이야기입니다.'], '', 'ko'))

        async def run():
            reply = LiveAudienceReply('fixture')
            reply.generate_draft = AsyncMock(return_value='네, 들어본 적 있어요.')
            context = SimpleNamespace(language='ko', client_time_s=10, current_slide_index=0)
            draft = reply.prepare('fixture-turn', record, tail, context, 3)
            try:
                self.assertEqual(await draft.answer, '네, 들어본 적 있어요.')
                reply.generate_draft.assert_awaited_once_with(evidence)
            finally:
                reply.discard_draft('fixture-turn')

        asyncio.run(run())

    def test_reply_preserves_full_recent_question_across_audio_segments(self):
        history = ['발표 불안은 발표를 앞두고 경험하는 긴장입니다. ' * 14,
                   '그중에서도', '처음 발표하는 분들이', '가장 크게 느끼는 어려움이']
        segments = [SimpleNamespace(step=1, client_time_s=1, text='이전 주제')]
        segments.extend(SimpleNamespace(step=i, client_time_s=10 + i, text=fragment)
                        for i, fragment in enumerate(history, 2))
        question = '청중의 표정과 시선에 관한 설명입니다. ' * 30 + '무엇이라고 생각하시나요?'
        segments.append(SimpleNamespace(step=6, client_time_s=22, text=question))
        record = SimpleNamespace(transcript_segments=segments, slides=[])

        latest, previous, _, _ = LiveAudienceReply.evidence(record, question, 'ko', 6, 22, 0)

        self.assertEqual(latest, question)
        self.assertEqual(previous, history)

    def test_skipped_turn_does_not_speak_or_start_synthesis(self):
        async def run():
            handler = LiveAudienceReply('fixture-key')
            handler.synthesize = AsyncMock()
            draft = asyncio.get_running_loop().create_future()
            draft.set_result(None)
            pcm = await handler.render('open_question', VOICES['M01'], 'ko', '이제 방법을 설명하겠습니다.', [], '', draft)
            self.assertEqual(pcm, b'')
            handler.synthesize.assert_not_awaited()

        asyncio.run(run())

    def test_reply_prefetch_accepts_korean_question_endings_without_stt_punctuation(self):
        self.assertTrue(may_invite_a_reply('이 알고리즘을 들어보셨나요.'))
        self.assertTrue(may_invite_a_reply('Shall I start?'))
        self.assertFalse(may_invite_a_reply('다음 슬라이드를 보세요.'))
        self.assertFalse(may_invite_a_reply('여러분도.'))
        self.assertFalse(may_invite_a_reply('혹시?'))

    def test_only_a_completed_current_question_is_eligible(self):
        from jev_provider import asks_to_proceed, has_current_question

        self.assertFalse(has_current_question('여러분도.', ['혹시?']))
        self.assertFalse(has_current_question('혹시 잘 안쓰?'))
        self.assertFalse(has_current_question('언급된 예시는 초파리?'))
        self.assertTrue(has_current_question('여러분은 그 도구를 사용하시나요?'))
        self.assertFalse(has_current_question('가요?', ['혹시?', '여러분도.', '어 소셜미디어.']))
        self.assertTrue(has_current_question('나요?', ['혹시 여러분도 소셜 미디어를 사용하시']))
        self.assertTrue(has_current_question('있을까요?', ['이 개념을 들어보셨.']))
        self.assertTrue(has_current_question('있으신가요?', ['이 개념을 들어보신 적']))
        self.assertFalse(has_current_question('있으신가요?', ['오늘 발표의 실험 방법을 설명했습니다.']))
        self.assertTrue(has_current_question('여기 있으신가요?', ['프리즘에 대해서 들어보신 적.']))
        self.assertTrue(has_current_question('콘텐츠가 어떤 콘텐츠?', [
            '어 여러분은 유튜브 화면.', '열었을 때 유튜브 앱을.', '열었을 때 가장 먼저 나오는.']))
        self.assertFalse(has_current_question('콘텐츠가 어떤 콘텐츠?', ['그 결과였습니다.']))
        self.assertFalse(has_current_question('들어보신 적.', ['어 여러분은 유튜브 화면.']))
        self.assertFalse(has_current_question('될까요?', ['발표 불안이라는 용어를 들어보셨어요?']))
        self.assertTrue(has_current_question('발표 불안이라는 용어를 들어보셨어요?'))
        self.assertTrue(asks_to_proceed('시작해도 될까요?'))
        self.assertFalse(asks_to_proceed('혹시 여러분도 소셜 미디어를 사용하시나요?'))

    def test_reply_model_uses_short_nonthinking_request_and_rejects_non_answers(self):
        async def run():
            def response(request):
                payload = json.loads(request.content)
                self.assertEqual(payload['model'], 'qwen3.5-flash')
                self.assertEqual(payload['max_tokens'], REPLY_MAX_TOKENS)
                self.assertEqual(payload['response_format'], {'type': 'json_object'})
                self.assertFalse(payload['enable_thinking'])
                evidence = json.loads(payload['messages'][-1]['content'])
                self.assertEqual(evidence['latest_speech'], question)
                return httpx.Response(200, json={'choices': [{'finish_reason': 'stop',
                    'message': {'content': json.dumps(dict(zip(('intent', 'anchor', 'answer'), reply)))}}]})

            settings = {'QWEN_API_KEY': 'fixture', 'QWEN_MODEL': 'qwen3.8-flash',
                        'REHEAR_LIVE_REPLY_MODEL': 'qwen3.5-flash'}
            with (patch.dict(os.environ, settings),
                  patch('live_audience_reply.endpoint', return_value='https://dashscope.aliyuncs.com/chat/completions')):
                async with httpx.AsyncClient(transport=httpx.MockTransport(response)) as client:
                    familiarity = '여러분 발표 불안에 대해 들어보신적 있으신가요?'
                    for question, reply, expected in (
                        (familiarity, ('familiarity', '들어보신적', '발표 제목입니다.'), None),
                        (familiarity, ('slide', '들어보신적', '발표 제못이에요.'), None),
                        (familiarity, ('familiarity', '들어보신적', '발표 불안입니다.'), None),
                        (familiarity, ('familiarity', '들어보신적', '네, 들어본 적 있어요.'), '네, 들어본 적 있어요.'),
                        ('혹시 여러분도 소셜 미디어를 사용하시나요?', ('permission', '사용하시나요', '네 진행하겠습니다.'), None),
                        ('혹시 여러분도 소셜 미디어를 사용하시나요?', ('yes_no', '사용하시나요', '네 진행하겠습니다.'), None),
                        ('혹시 여러분도 소셜 미디어를 사용하시나요?', ('yes_no', '사용하시나요', '네, 가끔 사용해요.'), '네, 가끔 사용해요.'),
                        ('표본이 몇 명이었죠?', ('quantity', '몇 명', '네.'), None),
                        ('표본이 몇 명이었죠?', ('quantity', '몇 명', '열두 명이요.'), '열두 명이요.'),
                        ('표본이 몇 명이었죠?', ('quantity', '몇 명', '마지막에 말씀드린 대로 40명입니다.'), '40명입니다.'),
                        ('발표 제목은 뭔가요?', ('slide', '발표 제목', '발표 불안입니다.'), '발표 불안입니다.'),
                        ('어떤 점이 어려울까요?', ('perspective', '발표 제목', '처음 말을 꺼내는 게요.'), None),
                        ('어떤 점이 어려울까요?', ('perspective', '어려울까요', '처음 말을 꺼내는 게요.'), '처음 말을 꺼내는 게요.'),
                        ('어떤 점이 어려울까요?', ('slide', '어려울까요', '발표 불안입니다.'), None),
                        ('발표 불안이란 뭘까요? 먼저 정의부터 보겠습니다.', ('skip', '', ''), None),
                    ):
                        self.assertEqual(await answer_text(client, question, ['참여자는 열두 명입니다.'], '발표 불안', 'ko'), expected)

        asyncio.run(run())

    def test_fixed_reply_uses_typecast_once_and_open_reply_uses_short_context(self):
        requests = []

        async def typecast(request):
            requests.append(request)
            self.assertEqual(str(request.url), TYPECAST_URL)
            self.assertEqual(request.headers['X-API-KEY'], 'fixture-key')
            return httpx.Response(200, stream=SplitWav())

        async def run():
            handler = LiveAudienceReply('fixture-key')
            async with httpx.AsyncClient(transport=httpx.MockTransport(typecast)) as handler.client:
                with patch('live_audience_reply.answer_text', new_callable=AsyncMock) as answer:
                    answer.return_value = '두 명이요.'
                    for cue in ('reply_yes', 'reply_no', 'reply_yes', 'reply_no', 'open_question'):
                        pcm = await handler.render(
                            cue, VOICES['M01'], 'ko', '몇 명인가요?', ['두 명이 참여했습니다.'], '참가자 수')
                        self.assertEqual(pcm, b'\x00\x10' * 6000)
                    answer.assert_awaited_once_with(handler.client, '몇 명인가요?',
                                                   ['두 명이 참여했습니다.'], '참가자 수', 'ko')
                    answer.return_value = '네'
                    pcm = await handler.render('open_question', VOICES['M01'], 'ko', '시작해도 될까요?', [], '')
                    self.assertEqual(pcm, b'\x00\x10' * 6000)
            self.assertEqual(len(requests), 3)
            for expected, request in zip(('네.', '아니요.', '두 명이요.'), requests):
                self.assertIn(expected.encode(), request.content)

        asyncio.run(run())

    def test_route_requires_authorization_a_current_cue_and_running_session(self):
        session, request = uuid4(), uuid4()
        evaluation = SimpleNamespace(short_reason='recording_cue:key_claim|live_question:reply_yes')
        response = SimpleNamespace(step=2, evaluation=evaluation, current_slide_index=0,
                                   latest_speech='시작해도 될까요?', accepted_client_time_s=8)
        record = SimpleNamespace(step=2, presentation_status='running', slides=[], transcript_segments=[],
                                 accepted_client_time_s=8,
                                 request_cache={request: response})

        async def authorized(session_id, token):
            if session_id != session or token != 'fixture-token':
                raise HTTPException(401)
            return record

        app = FastAPI()
        routes = SimpleNamespace(session_store=SimpleNamespace(get_authorized_session=authorized),
                                 _required_token=lambda token: token, _http_error=lambda error: error)
        handler = LiveAudienceReply('fixture-key')
        handler.fixed_audio[VOICES['M01'], 'ko', 'reply_yes'] = b'\x00\x10' * 6000
        handler.fixed_audio[VOICES['M01'], 'ko', 'reply_no'] = b'\x00\x20' * 6000
        handler.install(app, routes)
        path = f'/odi/xreal_rehear/evc/sessions/{session}/live-audience-reply/{request}?actor=M01'
        headers = {'X-EVC-Session-Token': 'fixture-token'}
        async def run():
            nonlocal path
            async with httpx.AsyncClient(transport=httpx.ASGITransport(app), base_url='http://test') as client:
                self.assertEqual((await client.post(path)).status_code, 401)
                self.assertEqual((await client.post(path, headers=headers)).content, b'\x00\x10' * 6000)
                duplicate = await client.post(path, headers=headers)
                self.assertEqual(duplicate.status_code, 409)
                self.assertEqual(duplicate.json()['detail']['code'], 'live_reply_already_requested')
                next_request = uuid4()
                record.request_cache[next_request] = response
                path = path.replace(str(request), str(next_request))
                evaluation.short_reason = 'live_question:reply_no'
                self.assertEqual((await client.post(path, headers=headers)).content, b'\x00\x20' * 6000)
                evaluation.short_reason = ''
                self.assertEqual((await client.post(path, headers=headers)).status_code, 409)
                evaluation.short_reason = 'live_question:reply_yes'
                record.step = 3
                record.accepted_client_time_s = 9
                newer_request = uuid4()
                record.request_cache[newer_request] = response
                recent_path = path.replace(str(next_request), str(newer_request))
                self.assertEqual((await client.post(recent_path, headers=headers)).content, b'\x00\x10' * 6000)
                record.accepted_client_time_s = 14
                self.assertEqual((await client.post(path, headers=headers)).json()['detail']['code'],
                                 'live_reply_not_available')
                record.step = 2
                record.accepted_client_time_s = 8
                record.presentation_status = 'finished'
                self.assertEqual((await client.post(path, headers=headers)).status_code, 409)

        asyncio.run(run())

    def test_open_reply_uses_the_remaining_onset_budget(self):
        async def run():
            session, request = uuid4(), uuid4()
            response = SimpleNamespace(step=1, evaluation=SimpleNamespace(short_reason='live_question:open_question'),
                                       latest_speech='How many?', accepted_client_time_s=4, current_slide_index=0)
            record = SimpleNamespace(step=2, presentation_status='running', slides=[], transcript_segments=[],
                                     accepted_client_time_s=5, request_cache={request: response})
            app = FastAPI()
            routes = SimpleNamespace(session_store=SimpleNamespace(get_authorized_session=AsyncMock(return_value=record)),
                                     _required_token=lambda token: token, _http_error=lambda error: error)
            handler = LiveAudienceReply('fixture-key')
            fallback = b'\x00\x20' * 6000
            handler.fixed_audio[VOICES['M01'], 'en', 'reply_unsure'] = fallback
            handler.install(app, routes)
            started = asyncio.Event()
            cancelled = asyncio.Event()

            async def slow_render(*args):
                started.set()
                try:
                    await asyncio.Future()
                finally:
                    cancelled.set()

            async with httpx.AsyncClient(transport=httpx.ASGITransport(app), base_url='http://test') as client:
                with patch.object(handler, 'render', side_effect=slow_render):
                    url = (f'/odi/xreal_rehear/evc/sessions/{session}/live-audience-reply/{request}'
                           '?actor=M01&language=en&budget_ms=20')
                    reply = await asyncio.wait_for(client.post(url, headers={'X-EVC-Session-Token': 'fixture-token'}), 1)
                    self.assertEqual(reply.status_code, 204)
                    self.assertEqual(reply.content, b'')
                    self.assertEqual(reply.headers['X-Rehear-Reply-Mode'], 'deadline_missed')
                    self.assertTrue(started.is_set() and cancelled.is_set())

        asyncio.run(run())

    def test_open_reply_reuses_in_flight_draft_with_matching_evidence(self):
        async def run():
            session, request = uuid4(), uuid4()
            key = session, request
            response = SimpleNamespace(step=1, evaluation=SimpleNamespace(short_reason='live_question:open_question'),
                                       latest_speech='How many?', accepted_client_time_s=4, current_slide_index=0)
            record = SimpleNamespace(step=1, presentation_status='running', slides=[], transcript_segments=[],
                                     accepted_client_time_s=0, request_cache={request: response})
            context = SimpleNamespace(language='en', client_time_s=4, current_slide_index=0)
            started = asyncio.Event()
            allow_finish = asyncio.Event()
            audio_started = asyncio.Event()

            async def answer(*args):
                started.set()
                await allow_finish.wait()
                return 'Three.'

            handler = LiveAudienceReply('fixture-key')
            def typecast(_):
                audio_started.set()
                return httpx.Response(200, stream=SplitWav())

            routes = SimpleNamespace(session_store=SimpleNamespace(get_authorized_session=AsyncMock(return_value=record)),
                                     _required_token=lambda token: token, _http_error=lambda error: error)
            app = FastAPI()
            handler.install(app, routes)
            async with (httpx.AsyncClient(transport=httpx.MockTransport(typecast)) as handler.client,
                        httpx.AsyncClient(transport=httpx.ASGITransport(app), base_url='http://test') as client):
                with patch('live_audience_reply.answer_text', side_effect=answer) as generate:
                    handler.prepare(key, record, 'How many?', context, 1, actor='M01')
                    await asyncio.wait_for(started.wait(), 1)
                    request_path = f'/odi/xreal_rehear/evc/sessions/{session}/live-audience-reply/{request}?actor=M01&language=en'
                    allow_finish.set()
                    await asyncio.wait_for(audio_started.wait(), 1)
                    reply = await client.post(request_path)
                    self.assertEqual(reply.content, b'\x00\x10' * 6000)
                    self.assertEqual(reply.headers['X-Rehear-Reply-Mode'], 'prepared_audio')
                    self.assertNotIn(key, handler.drafts)
                    generate.assert_awaited_once_with(handler.client, 'How many?', [], '', 'en')

        asyncio.run(run())

    def test_truncated_or_failed_audio_never_becomes_a_cached_reply(self):
        class BrokenAudio(httpx.AsyncByteStream):
            def __init__(self, fail):
                self.fail = fail

            async def __aiter__(self):
                data = b''.join([part async for part in SplitWav()])
                yield data[:100]
                if self.fail:
                    raise httpx.ReadError('synthetic disconnected stream')

        async def run():
            for fail in (False, True):
                async def typecast(request):
                    return httpx.Response(200, stream=BrokenAudio(fail))
                handler = LiveAudienceReply('fixture-key')
                async with httpx.AsyncClient(transport=httpx.MockTransport(typecast)) as handler.client:
                    self.assertEqual(await handler.render('reply_yes', VOICES['M01'], 'ko', '', [], ''), b'')
                    self.assertEqual(handler.fixed_audio, {})
                    fallback = b'\x00\x20' * 6000
                    handler.fixed_audio[VOICES['M01'], 'ko', 'reply_unsure'] = fallback
                    with patch('live_audience_reply.answer_text', new_callable=AsyncMock, return_value='두 명이요.') as text:
                        self.assertEqual(await handler.render('open_question', VOICES['M01'], 'ko', '', [], ''), b'')
                        text.return_value = ''
                        self.assertEqual(await handler.render('open_question', VOICES['M01'], 'ko', '', [], ''), b'')
        asyncio.run(run())

    def test_streaming_wav_accepts_split_samples_and_rejects_a_partial_sample(self):
        async def run():
            data = bytearray(b''.join([part async for part in SplitWav()]))
            struct.pack_into('<I', data, 40, 0xFFFFFFFF)
            async def chunks(payload):
                for index in range(0, len(payload), 17):
                    yield bytes(payload[index:index + 17])
            pcm = b''.join([part async for part in wave_pcm(chunks(data))])
            self.assertEqual(pcm, b'\x00\x10' * 6000)
            with self.assertRaisesRegex(ValueError, 'Incomplete PCM'):
                _ = [part async for part in wave_pcm(chunks(data[:-1]))]
        asyncio.run(run())

    def test_cancelled_answer_does_not_start_typecast(self):
        async def run():
            handler = LiveAudienceReply('fixture-key')
            handler.client = SimpleNamespace(stream=unittest.mock.Mock())
            with patch('live_audience_reply.answer_text', new_callable=AsyncMock,
                       side_effect=asyncio.CancelledError):
                with self.assertRaises(asyncio.CancelledError):
                    await handler.render('open_question', VOICES['M01'], 'ko', '', [], '')
                handler.client.stream.assert_not_called()
        asyncio.run(run())

    def test_legacy_confirmation_does_not_reuse_unconditional_yes(self):
        async def run():
            handler = LiveAudienceReply('fixture-key')
            handler.client = object()
            handler.fixed_audio[VOICES['M01'], 'ko', 'simple_ack'] = b'old yes'
            with patch('live_audience_reply.answer_text', new_callable=AsyncMock, return_value='') as answer:
                for cue in ('simple_ack', 'audio_check'):
                    self.assertEqual(await handler.render(cue, VOICES['M01'], 'ko', '안 들리세요?', [], ''), b'')
                self.assertEqual(answer.await_count, 2)
        asyncio.run(run())
