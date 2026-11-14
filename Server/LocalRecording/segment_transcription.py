"""Prepare local Azure transcripts ahead of the ordered EVC update."""
import asyncio
from collections import OrderedDict
import hashlib
import io
from pathlib import Path
from queue import Queue
import time
from uuid import UUID
import wave

from fastapi import File, Form, Header, HTTPException, UploadFile, WebSocket, WebSocketDisconnect
from azure_streaming import recognize_stream


def install_segment_transcription(app, routes):
    from odi.EVC.inputs import LANGUAGE_PATTERN, temporary_audio_file
    from odi.EVC.pipeline import update_pipeline
    from odi.EVC.speech2text import transcribe_audio

    # Keep only a few short-lived results, scoped to the authenticated session.
    prepared = OrderedDict()
    transcription_slot = asyncio.Lock()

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
                if existing is None or existing[1] != fingerprint:
                    result = await transcribe_audio(path, language, retries=0)
                    store_prepared(key, fingerprint, result)
            return {'ready': True}
        except Exception as error:
            raise routes._http_error(error) from error

    @app.websocket('/odi/xreal_rehear/evc/sessions/{session_id}/stream-transcription')
    async def stream_transcription(socket: WebSocket, session_id: UUID, request_id: UUID,
                                   rate: int, language: str = 'ko-KR'):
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
        recognition = asyncio.create_task(asyncio.to_thread(recognize_stream, chunks, rate, language))
        try:
            while True:
                message = await asyncio.wait_for(socket.receive(), timeout=5)
                if message['type'] == 'websocket.disconnect':
                    return
                if message.get('text') == 'finish' and pcm:
                    chunks.put(b'')
                    result = await asyncio.shield(recognition)
                    if result is not None:
                        wav = io.BytesIO()
                        with wave.open(wav, 'wb') as output:
                            output.setparams((1, 2, rate, 0, 'NONE', 'not compressed'))
                            output.writeframes(pcm)
                        fingerprint = (language, hashlib.sha256(wav.getbuffer()).digest())
                        store_prepared((session_id, request_id), fingerprint, result)
                        await socket.send_bytes(b'\x01')
                    break
                chunk = message.get('bytes')
                if not chunk or len(chunk) % 2 or len(pcm) + len(chunk) > rate * 2 * 30:
                    break
                pcm.extend(chunk)
                chunks.put(chunk)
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
        if cached is not None and path is not None:
            fingerprint = (kwargs['context'].language, hashlib.sha256(Path(path).read_bytes()).digest())
            if cached[1] == fingerprint:
                kwargs['stt_provider'] = PreparedTranscription(cached[2])
        response = await update_pipeline(**kwargs)
        prepared.pop(key, None)
        return response

    routes.update_pipeline = update_with_prepared_transcription
