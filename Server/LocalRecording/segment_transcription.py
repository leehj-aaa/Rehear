"""Prepare local Azure transcripts ahead of the ordered EVC update."""
import asyncio
from array import array
from collections import OrderedDict
from contextvars import ContextVar
from functools import wraps
import hashlib
import io
import math
import os
from pathlib import Path
from queue import Queue
import re
import sys
import time
from uuid import UUID
import wave

from fastapi import File, Form, Header, HTTPException, UploadFile, WebSocket, WebSocketDisconnect
import numpy as np
from azure_streaming import AzureArticulationTranscriber, recognize_stream
from jev_provider import (earlier_method_fragments, has_current_question, is_question_tail,
                          recent_transcript_fragments, transcript_context)
from live_pace import hesitation_bridge, hesitation_fragment
from speech_language import language_family, speech_length


_KOREAN_BOUNDARY = re.compile(r'(?:니다|니까|세요|거든요|고요|는데요|했어요|됐어요|해요)$')
_TERMINAL_PUNCTUATION = re.compile(r'[.!?。！？]$')
speech_audio_path = ContextVar('speech_audio_path', default=None)


def voiced_level_dbfs(path, words):
    return voiced_audio_features(path, words, include_pitch=False)[0]


def voiced_audio_features(path, words, *, include_pitch=True):
    """Measure the louder portion of PCM frames inside recognized words."""
    if path is None or not words:
        return None, None, None
    try:
        with wave.open(str(path), 'rb') as stream:
            if stream.getsampwidth() != 2:
                return None, None, None
            rate, channels = stream.getframerate(), stream.getnchannels()
            length = stream.getnframes()
            samples = array('h', stream.readframes(length))
    except (EOFError, OSError, ValueError, wave.Error):
        return None, None, None
    if sys.byteorder != 'little':
        samples.byteswap()
    window = max(1, rate // 50)
    frames = {index for word in words if word.end > word.start
              for index in range(int(word.start * rate) // window,
                                 min(length, math.ceil(word.end * rate) + window - 1) // window)}
    if len(frames) < 10:
        return None, None, None
    powers = sorted(sum(sample * sample for sample in samples[index * window * channels:
                        (index + 1) * window * channels]) / (window * channels) for index in frames)
    power = powers[3 * (len(powers) - 1) // 4]
    level = 10 * math.log10(max(1.0, power) / (32768 * 32768))
    center, spread = _pitch_summary(samples, rate, channels, window, frames) if include_pitch else (None, None)
    return level, center, spread


def _pitch_summary(samples, rate, channels, window, word_frames):
    """Estimate pitch only from periodic voiced frames within recognized words."""
    stride = max(1, rate // 8000)
    sample_rate = rate / stride
    width = int(sample_rate * .050)
    min_lag, max_lag = int(sample_rate / 420), int(sample_rate / 65)
    # A 50 ms window needs more than one of the 20 ms word frames.
    starts = sorted(i for i in word_frames if i + 1 in word_frames and i + 2 in word_frames)
    if len(starts) < 8 or min_lag < 2 or max_lag + 2 >= width:
        return None, None
    values = np.asarray(samples, dtype=np.float32).reshape(-1, channels)
    chosen = starts[::max(1, math.ceil(len(starts) / 24))]
    pitches = []
    lags = np.arange(min_lag - 1, max_lag + 2)
    for i in chosen:
        start = i * window
        block = values[start:start + width * stride]
        if len(block) < width * stride:
            continue
        voice = block.reshape(width, stride, channels).mean(axis=(1, 2))
        voice -= voice.mean()
        energy = np.concatenate(([0.], np.cumsum(voice * voice, dtype=np.float64)))
        if energy[-1] / width < 8 ** 2:
            continue
        auto = np.correlate(voice, voice, mode='full')[width - 1 + lags]
        norm = np.sqrt(energy[width - lags] * (energy[-1] - energy[lags]))
        score = auto / np.maximum(norm, 1.)
        peaks = np.flatnonzero((score[1:-1] > score[:-2]) & (score[1:-1] >= score[2:])) + 1
        if not len(peaks):
            continue
        good = peaks[score[peaks] >= max(.72, .91 * score[peaks].max())]
        if len(good):
            pitches.append(12 * math.log2(sample_rate / lags[good[0]]))
    if len(pitches) < max(6, len(chosen) // 3):
        return None, None
    lower, upper = np.percentile(pitches, (10, 90))
    return round(float(np.median(pitches)), 2), round(float(upper - lower), 2)


def predicts_utterance_boundary(text, language):
    candidate = text.strip().rstrip('”’"\'」』)')
    if speech_length(candidate, language) < 2 or candidate.endswith(('...', '…')) or hesitation_fragment(candidate):
        return False
    if _TERMINAL_PUNCTUATION.search(candidate):
        return True
    return language.lower().startswith('ko') and bool(_KOREAN_BOUNDARY.search(candidate))


def may_invite_a_reply(text, previous=()):
    return has_current_question(text, previous) or is_question_tail(text)


def install_segment_transcription(app, routes, *, live_reply=None, use_transcript_context=False, slide_visuals=None):
    from odi.EVC import pipeline
    from odi.EVC.inputs import LANGUAGE_PATTERN, temporary_audio_file
    from odi.EVC.pipeline import update_pipeline
    from odi.EVC.speech2text import transcribe_audio

    articulation_provider = (AzureArticulationTranscriber()
                             if os.environ.get('EVC_STT_PROVIDER', '').strip().lower() == 'azure' else None)

    # Keep only a few short-lived results, scoped to the authenticated session.
    prepared = OrderedDict()
    transcription_slot = asyncio.Lock()
    prepare_reply = ContextVar('prepare_live_reply', default=False)
    prepare_reply_actor = ContextVar('prepare_live_reply_actor', default=None)
    entered_evaluation = ContextVar('prepare_reply_at_evaluation', default=None)

    if live_reply:
        evaluate = pipeline.evaluate_presentation_segment

        @wraps(evaluate, updated=())
        async def evaluate_with_reply_prep(*args, **kwargs):
            prepare = entered_evaluation.get()
            if prepare is not None:
                prepare(kwargs['stt_result'].transcript)
            return await evaluate(*args, **kwargs)

        evaluate_with_reply_prep._live_reply_prep = True
        pipeline.evaluate_presentation_segment = evaluate_with_reply_prep

        @app.middleware('http')
        async def enable_reply_draft(request, call_next):
            if (request.url.path != '/odi/xreal_rehear/evc/update' or
                    request.headers.get('X-Rehear-Prepare-Live-Reply') != '1'):
                return await call_next(request)
            flag = prepare_reply.set(True)
            actor = prepare_reply_actor.set(request.headers.get('X-Rehear-Live-Reply-Actor'))
            try:
                return await call_next(request)
            finally:
                prepare_reply.reset(flag)
                prepare_reply_actor.reset(actor)

    def find_prepared(key):
        now = time.monotonic()
        while prepared and next(iter(prepared.values()))[0] <= now:
            prepared.popitem(last=False)
        return prepared.get(key)

    def store_prepared(key, fingerprint, result):
        find_prepared(key)
        prepared[key] = (time.monotonic() + 60, fingerprint, result)
        prepared.move_to_end(key)
        if len(prepared) > 8:
            prepared.popitem(last=False)

    @app.post('/odi/xreal_rehear/evc/prepare-transcription')
    async def prepare_transcription(
        session_id: UUID = Form(...), request_id: UUID = Form(...),
        language: str = Form('ko-KR'), audio: UploadFile = File(...),
        token: str | None = Header(None, alias='X-EVC-Session-Token'),
    ):
        try:
            record = await routes.session_store.get_authorized_session(session_id, routes._required_token(token))
            if record.presentation_status != 'running':
                raise HTTPException(409, detail={'code': 'presentation_finished'})
            if not LANGUAGE_PATTERN.fullmatch(language):
                raise HTTPException(422, detail={'code': 'invalid_language'})
            if transcription_slot.locked():
                raise HTTPException(429, detail={'code': 'transcription_busy'})

            async with transcription_slot, temporary_audio_file(audio) as path:
                key = (session_id, request_id)
                fingerprint = (language, hashlib.sha256(Path(path).read_bytes()).digest())
                existing = find_prepared(key)
                if existing is not None and existing[1] == fingerprint:
                    result = existing[2]
                else:
                    result = await transcribe_audio(path, language, provider=articulation_provider, retries=0)
                    if result.transcript.strip():
                        store_prepared(key, fingerprint, result)
            return {'ready': bool(result.transcript.strip())}
        except Exception as error:
            raise routes._http_error(error) from error

    @app.websocket('/odi/xreal_rehear/evc/sessions/{session_id}/stream-transcription')
    async def stream_transcription(socket: WebSocket, session_id: UUID, request_id: UUID,
                                   rate: int, language: str = 'ko-KR', live_hesitation: bool = False,
                                   live_boundary: bool = False):
        try:
            token = routes._required_token(socket.headers.get('X-EVC-Session-Token'))
            record = await routes.session_store.get_authorized_session(session_id, token)
            if (record.presentation_status != 'running' or rate not in (8000, 16000, 48000)
                    or not LANGUAGE_PATTERN.fullmatch(language)):
                raise HTTPException(422)
        except (HTTPException, routes.SessionNotFoundError, routes.InvalidSessionTokenError):
            await socket.close(code=1008)
            return

        await socket.accept()
        pcm = bytearray()
        chunks = Queue()
        loop = asyncio.get_running_loop()
        pending_signal = None
        last_sent = None
        last_sent_at = float('-inf')
        pending_boundary = False
        sent_boundary = False

        def keep_latest(signal, boundary):
            nonlocal pending_signal, pending_boundary
            if signal is not None:
                pending_signal = signal
            pending_boundary = boundary

        def observe_speech(text):
            signal = None
            if live_hesitation:
                if hesitation_fragment(text):
                    signal = b'\x02'
                elif not hesitation_bridge(text):
                    signal = b'\x03'
            boundary = live_boundary and predicts_utterance_boundary(text, language)
            loop.call_soon_threadsafe(keep_latest, signal, boundary)

        async def send_live_signal(include_boundary=True):
            nonlocal last_sent, last_sent_at, pending_signal, sent_boundary
            signal, pending_signal = pending_signal, None
            now = time.monotonic()
            if signal is not None and (signal != last_sent or signal == b'\x02' and now - last_sent_at >= 1):
                last_sent = signal
                last_sent_at = now
                await socket.send_bytes(signal)
            if include_boundary and pending_boundary != sent_boundary:
                sent_boundary = pending_boundary
                await socket.send_bytes(b'\x04' if sent_boundary else b'\x05')

        args = (chunks, rate, language, observe_speech) if live_hesitation or live_boundary else (chunks, rate, language)
        recognition = asyncio.create_task(asyncio.to_thread(recognize_stream, *args))
        try:
            while True:
                message = await asyncio.wait_for(socket.receive(), timeout=5)
                if message['type'] == 'websocket.disconnect':
                    return
                if message.get('text') == 'finish' and pcm:
                    chunks.put(b'')
                    result = await asyncio.shield(recognition)
                    # Azure can finish a stream successfully without recognising any words.
                    # Do not acknowledge that as a prepared transcript: the ordered WAV can still recover it.
                    if result is not None and result.transcript.strip():
                        wav = io.BytesIO()
                        with wave.open(wav, 'wb') as output:
                            output.setparams((1, 2, rate, 0, 'NONE', 'not compressed'))
                            output.writeframes(pcm)
                        fingerprint = (language, hashlib.sha256(wav.getbuffer()).digest())
                        store_prepared((session_id, request_id), fingerprint, result)
                        if live_hesitation:
                            await send_live_signal(include_boundary=False)
                        await socket.send_bytes(b'\x01')
                    break
                chunk = message.get('bytes')
                if not chunk or len(chunk) % 2 or len(pcm) + len(chunk) > rate * 2 * 30:
                    break
                pcm.extend(chunk)
                chunks.put(chunk)
                if live_hesitation or live_boundary:
                    await send_live_signal()
            await socket.close()
        except (WebSocketDisconnect, OSError):
            pass
        except Exception:
            try:
                await socket.close(code=1011)
            except (WebSocketDisconnect, OSError, RuntimeError):
                pass
        finally:
            chunks.put(None)
            try:
                await asyncio.shield(recognition)
            except Exception:
                # A failed stream leaves the ordered WAV update available as fallback.
                pass

    class PreparedTranscription:
        def __init__(self, result):
            self.result = result

        def transcribe(self, file_path, language):
            return self.result

    async def update_with_prepared_transcription(**kwargs):
        key = (kwargs['session_id'], kwargs['request_id'])
        cached = find_prepared(key)
        path = kwargs['audio_path']
        context = kwargs['context']
        use_context = use_transcript_context or language_family(context.language) == 'zh'
        draft = None
        setup = None
        if cached is not None and path is not None and cached[2].transcript.strip():
            fingerprint = (context.language, hashlib.sha256(Path(path).read_bytes()).digest())
            if cached[1] == fingerprint:
                kwargs['stt_provider'] = PreparedTranscription(cached[2])
        if path is not None and kwargs.get('stt_provider') is None:
            kwargs['stt_provider'] = articulation_provider
        reply_enabled = live_reply and prepare_reply.get()
        context_scope = None
        if path is not None and (reply_enabled or use_context or slide_visuals is not None):
            record = await routes.session_store.get_authorized_session(key[0], kwargs['token'])
            if (slide_visuals is not None and record.presentation_status == 'running' and
                    record.step == kwargs['expected_step'] and key[1] not in record.request_cache and
                    0 <= context.current_slide_index < len(record.slides)):
                slide_visuals.read(record.slides[context.current_slide_index])

        if path is not None and reply_enabled:
            def prepare(transcript):
                nonlocal draft
                previous = recent_transcript_fragments(record.transcript_segments, context)
                if (record.presentation_status == 'running' and record.step == kwargs['expected_step']
                        and key[1] not in record.request_cache and may_invite_a_reply(transcript, previous)):
                    draft = live_reply.prepare(key, record, transcript, context, record.step + 1,
                                               actor=prepare_reply_actor.get())

            setup = entered_evaluation.set(prepare)
        response = None
        audio_scope = speech_audio_path.set(path)
        try:
            if path is not None and use_context:
                captures = recent_transcript_fragments(record.transcript_segments, context, with_positions=True)
                slide_index = context.current_slide_index
                recent = record.transcript_segments[-len(captures):] if captures else ()
                recognized = {update.step: update.speech_metrics.avg_confidence
                              for update in record.request_cache.values()
                              if getattr(update, 'latest_speech', '') and getattr(update, 'speech_metrics', None)}
                context_scope = transcript_context.set(
                    (tuple(text for text, _ in captures), context.language,
                     recent_transcript_fragments(record.transcript_segments, context, adjacent_slides=True),
                     tuple(position for _, position in captures),
                     earlier_method_fragments(record.transcript_segments, context),
                     tuple(slide.text for slide in record.slides[max(0, slide_index - 2):slide_index + 1]),
                     tuple((segment.client_time_s, segment.word_count, recognized.get(segment.step)) for segment in recent)))
            response = await update_pipeline(**kwargs)
            prepared.pop(key, None)
            return response
        finally:
            speech_audio_path.reset(audio_scope)
            if context_scope is not None:
                transcript_context.reset(context_scope)
            if setup is not None:
                entered_evaluation.reset(setup)
            if draft is not None and live_reply.response_cue(response) != 'open_question':
                live_reply.discard_draft(key, draft)

    routes.update_pipeline = update_with_prepared_transcription
