"""PC recording server with Azure speech, live Jev or Qwen, and Qwen reports.

Uses unlinked in-memory sessions: no production DB, PIN claims or web report writes.
The Editor loads the presentation through its usual PIN screen, then starts a new
local EVC session. No canned questions or mock providers are installed.
"""
import argparse
from contextlib import asynccontextmanager
from functools import partial
import hashlib
import importlib
from importlib.util import find_spec
import json
import os
from pathlib import Path
import sys
import types

ROOT = Path(__file__).resolve().parents[2]


def source_revision():
    """Fingerprint code, never credentials. Must match the Unity startup check."""
    folders = ('Server/LocalRecording', 'Builds/ServerReview/sushisite/sushi-fast/odi/EVC')
    paths = sorted(path.relative_to(ROOT).as_posix()
                   for folder in folders for path in (ROOT / folder).rglob('*.py'))
    manifest = ''.join(name + ':' + hashlib.sha256((ROOT / name).read_bytes()).hexdigest() + '\n'
                       for name in paths)
    return hashlib.sha256(manifest.encode('utf-8')).hexdigest()


# Capture once at import. A file edit must never make an old process claim new code.
LOADED_SOURCE_REVISION = source_revision()


def load_settings():
    for path, allowed in (
        (ROOT / 'Server/AzureSpeech/.env', {'AZURE_SPEECH_KEY', 'AZURE_SPEECH_REGION', 'AZURE_STT_MODE'}),
        (Path(__file__).with_name('.env'), {'QWEN_API_KEY', 'QWEN_BASE_URL', 'QWEN_MODEL',
                                            'TYPESAFE_API_KEY', 'REHEAR_LIVE_EVALUATOR', 'REHEAR_JEV_MODEL'}),
    ):
        if not path.exists():
            continue
        for line in path.read_text(encoding='utf-8-sig').splitlines():
            name, sep, value = line.partition('=')
            if sep and name.strip() in allowed:
                os.environ[name.strip()] = value.strip().strip('"').strip("'")
    missing = [name for name in ('AZURE_SPEECH_KEY', 'AZURE_SPEECH_REGION', 'QWEN_API_KEY', 'QWEN_BASE_URL', 'QWEN_MODEL')
               if not os.environ.get(name, '').strip()]
    if missing:
        raise RuntimeError('Missing local settings: ' + ', '.join(missing))
    from qwen_provider import endpoint
    endpoint()
    os.environ['EVC_STT_PROVIDER'] = 'azure'
    os.environ['EVC_STT_TIMEOUT_S'] = '120'
    os.environ['EVC_LLM_TIMEOUT_S'] = '90'
    os.environ['EVC_QUESTION_TIMEOUT_S'] = '90'
    os.environ['EVC_DEBUG_LOG'] = 'false'
    os.environ['EVC_UPLOAD_DIR'] = str(ROOT / 'Temp/LocalRecording/uploads')
    os.environ['EVC_DEBUG_LOG_DIR'] = str(ROOT / 'Temp/LocalRecording/logs')


def create_app(backend, *, live_evaluator=None):
    load_settings()
    jev_key = os.environ.get('TYPESAFE_API_KEY', '').strip()
    evaluator = live_evaluator or os.environ.get('REHEAR_LIVE_EVALUATOR', '').strip() or 'qwen'
    if evaluator not in ('qwen', 'jev'):
        raise RuntimeError('REHEAR_LIVE_EVALUATOR must be qwen or jev.')
    if evaluator == 'jev' and not jev_key:
        raise RuntimeError('TYPESAFE_API_KEY is required for Jev live evaluation.')
    sys.path.insert(0, str(backend.resolve()))
    database = types.ModuleType('odi.db')

    class NoProductionDatabase:
        def __getattr__(self, name):
            raise RuntimeError('Local recording does not access the production database')

    database.odidb = NoProductionDatabase()
    sys.modules['odi.db'] = database
    from fastapi import FastAPI
    routes = importlib.import_module('odi.EVC.router')
    from odi.EVC import pipeline
    from odi.EVC.inputs import save_slide_upload
    from odi.EVC.reaction_scheduler import AudienceReactionScheduler
    from jev_provider import DEFAULT_MODEL, JevEvaluation, RUBRIC_VERSION
    from qwen_provider import (LIVE_EVALUATION_PROMPT, TEMPERATURE, create_client,
                               install, live_evaluation_schema, system_message)
    from segment_transcription import install_segment_transcription
    from slide_context import with_pdf_ocr

    if evaluator == 'jev' and not hasattr(AudienceReactionScheduler, 'ENABLE_COMPREHENSION_NOD_DURING_SPEECH'):
        raise RuntimeError('Apply the study speech duration and Jev nod patches to the evaluation backend.')

    class LocalAudienceReactionScheduler(AudienceReactionScheduler):
        # Evaluate one listener per local poll. Unity still spaces visible starts.
        STUDY_EVIDENCE_SPACING = 0.10
        WEIGHT_STUDY_EVIDENCE_BY_DURATION = evaluator == 'jev'
        ENABLE_COMPREHENSION_NOD_DURING_SPEECH = evaluator == 'jev'

    pipeline.AudienceReactionScheduler = LocalAudienceReactionScheduler
    # The loopback study server accepts full-size decks using the same streamed file validation.
    routes.save_slide_upload = partial(save_slide_upload, max_bytes=float('inf'))
    routes.extract_slides = with_pdf_ocr(routes.extract_slides)
    streaming_available = find_spec('wsproto') is not None
    live_schema = live_evaluation_schema()
    jev_model = os.environ.get('REHEAR_JEV_MODEL', '').strip() or DEFAULT_MODEL

    @asynccontextmanager
    async def lifespan(app):
        with create_client() as client:
            evaluation_factory = partial(JevEvaluation, client, jev_key, jev_model) if evaluator == 'jev' else None
            install(routes, client, live_schema, evaluation_factory=evaluation_factory)
            yield

    app = FastAPI(title='Rehear Local Recording', docs_url=None, redoc_url=None, lifespan=lifespan)
    app.include_router(routes.router, prefix='/odi')
    install_segment_transcription(app, routes)

    settings = json.dumps({
        'llm_provider': evaluator,
        'llm_model_id': jev_model if evaluator == 'jev' else os.environ.get('QWEN_MODEL', '').strip(),
        'evaluation_prompt_version': RUBRIC_VERSION if evaluator == 'jev' else hashlib.sha256(
            system_message(live_schema, LIVE_EVALUATION_PROMPT).encode('utf-8')).hexdigest(),
        'temperature': '' if evaluator == 'jev' else str(TEMPERATURE),
        'evc_state_version': 'speech-duration-v1' if evaluator == 'jev' else 'segment-v1',
        'reaction_policy_version': 'jev-comprehension-nod-v1' if evaluator == 'jev' else 'default',
        'speech_provider': 'azure',
        'azure_region': os.environ.get('AZURE_SPEECH_REGION', '').strip(),
        'speech_config_version': ('streaming-v1' if streaming_available else
                                  os.environ.get('AZURE_STT_MODE', 'continuous').strip().lower()),
    }, ensure_ascii=True, separators=(',', ':'))

    @app.middleware('http')
    async def attach_study_settings(request, call_next):
        response = await call_next(request)
        if (request.method == 'POST' and request.url.path == '/odi/xreal_rehear/evc/smart-start'
                and response.status_code == 200):
            response.headers['X-Rehear-Study-Settings'] = settings
            response.headers['X-Rehear-Prepare-Transcription'] = '1'
            if streaming_available:
                response.headers['X-Rehear-Stream-Transcription'] = '1'
        return response

    @app.get('/health')
    async def health():
        return {'service': 'rehear-local-recording', 'ready': True,
                'source_revision': LOADED_SOURCE_REVISION,
                'slide_upload_unlimited': getattr(routes.save_slide_upload, 'keywords', {}).get('max_bytes') == float('inf'),
                'process_id': os.getpid(), 'script_path': str(Path(__file__).resolve()),
                'speech': 'azure', 'evaluation': evaluator, 'questions': 'qwen', 'mock': False,
                'stream_transcription': streaming_available,
                'web_report_saved': False}

    return app


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--check', action='store_true')
    parser.add_argument('--live-evaluator', choices=('qwen', 'jev'))
    parser.add_argument('--backend', type=Path,
                        default=ROOT / 'Builds/ServerReview/sushisite/sushi-fast')
    args = parser.parse_args()
    try:
        app = create_app(args.backend, live_evaluator=args.live_evaluator)
        if args.check:
            print('PASS: real local EVC routes loaded; credentials present (values hidden).')
            return
        import uvicorn
        print('Local recording: http://127.0.0.1:8093; Azure speech and local study evaluation.', flush=True)
        uvicorn.run(app, host='127.0.0.1', port=8093, access_log=False, log_level='warning',
                    ws='wsproto' if find_spec('wsproto') else 'none', ws_max_size=128 * 1024)
    except RuntimeError as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)


if __name__ == '__main__':
    main()
