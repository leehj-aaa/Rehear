"""Compare live-reply text generation on synthetic Korean questions."""

import argparse
import ast
import getpass
import json
import os
import re
import statistics
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory
from urllib.parse import urlsplit


ROOT = Path(__file__).resolve().parents[2]
SERVER = ROOT / 'Server' / 'LocalRecording'
QUESTIONS = [
    ('표본이 몇 명이었죠?', ['이번 조사에는 참가자 열두 명이 참여했습니다.'],
     '표본과 조사 결과', 'quantity'),
    ('여러분은 발표 불안에 대해 들어보셨나요?', [],
     '발표 불안', 'familiarity'),
    ('어느 조건에서 반응이 더 자주 나왔나요?',
     ['연동형은 평균 8회, 비연동형은 평균 5회 반응했습니다.'],
     '조건별 평균 반응 횟수', 'fact'),
    ('어떤 발표 자료를 더 선호하시나요?', [],
     '그래프와 글머리표 비교', 'perspective'),
    ('비연동형에서는 반응이 하나도 없었다는 뜻인가요?',
     ['비연동형 청중은 평균 다섯 번 반응했습니다.'],
     '조건별 평균 반응 횟수', 'yes_no'),
    ('이 실험에 비용이 얼마나 들었나요?',
     ['실험은 3주 동안 진행했습니다.'],
     '연구비와 일정', 'quantity'),
    ('표본은 몇 명이었을까요? 이번 조사에는 열두 명이 참여했습니다.', [],
     '표본과 조사 결과', 'skip'),
    ('어느 쪽이 더 높았죠?',
     ['연동형은 몰입도 4.2점, 비연동형은 몰입도 4.8점을 받았습니다.',
      '지금은 몰입도에 대해서만 묻겠습니다.'],
     '연동형의 반응성', 'fact'),
    ('있으신가요?', ['여러분, 추천이라는 말을 들어본 적이'],
     '추천 알고리즘', 'familiarity'),
]
OPENAI_MODELS = ('gpt-6-luna', 'gpt-5.6-luna', 'gpt-4o-mini')


def read_env(path):
    if not path.is_file():
        return {}
    settings = {}
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        name, separator, value = line.strip().removeprefix('export ').partition('=')
        if separator and not name.startswith('#'):
            settings[name.strip()] = value.strip().strip('"').strip("'")
    return settings


def reply_prompt():
    source = ast.parse((SERVER / 'live_audience_reply.py').read_text(encoding='utf-8-sig'))
    for node in source.body:
        if isinstance(node, ast.Assign) and any(
                isinstance(target, ast.Name) and target.id == 'ANSWER_INSTRUCTION'
                for target in node.targets):
            return ast.literal_eval(node.value)
    raise ValueError('ReHear reply prompt could not be found.')


def qwen_endpoint(settings):
    base = settings.get('QWEN_BASE_URL', '').rstrip('/')
    url = urlsplit(base)
    host = url.hostname or ''
    approved = host in {'openrouter.ai', 'dashscope.aliyuncs.com'} or (
        host.endswith('.aliyuncs.com') and ('dashscope' in host or '.maas.' in host))
    if url.scheme != 'https' or not approved or url.username or url.password or url.query or url.fragment:
        raise ValueError('A supported Qwen API address is required in Server/LocalRecording/.env.')
    return base + '/chat/completions'


def request(url, key, payload_path):
    if not re.fullmatch(r'[A-Za-z0-9_.-]+', key):
        return None, None, 'API key missing or invalid format'
    # Pass the authorization header over stdin so it never appears in the process arguments.
    config = f'header = "Authorization: Bearer {key}"\n'
    headers_path = payload_path.with_suffix('.headers')
    result = subprocess.run(
        ['curl.exe', '-q', '--config', '-', '--url', url, '--proto', '=https',
         '--silent', '--show-error', '--connect-timeout', '5',
         '--max-time', '10', '--dump-header', str(headers_path), '--header', 'Content-Type: application/json',
         '--data-binary', '@' + str(payload_path), '--write-out', '\n%{http_code} %{time_total}'],
        input=config.encode('ascii'), capture_output=True, timeout=12,
    )
    body, _, metrics = result.stdout.decode('utf-8', errors='replace').rpartition('\n')
    if result.returncode:
        reason = 'connection timeout' if result.returncode == 28 else f'connection error (curl {result.returncode})'
        return None, None, reason
    status, seconds = metrics.split()
    if status != '200':
        description = f'HTTP {status}'
        try:
            error = json.loads(body).get('error', {})
            code = error.get('code') or error.get('type')
        except (AttributeError, ValueError):
            code = None
        if isinstance(code, str) and re.fullmatch(r'[a-z][a-z0-9_]{0,48}', code):
            description += f' ({code})'
        elif status == '429':
            headers = headers_path.read_text(encoding='iso-8859-1').lower()
            if '<html' in body.lower() or 'content-type: text/html' in headers:
                description += ' (HTML response, no API error code)'
            elif 'x-request-id:' in headers:
                description += ' (API returned no recognized error code)'
            retry = re.search(r'\nretry-after:\s*(\d+)\s*$', headers, re.MULTILINE)
            if retry:
                description += f' (retry after {retry.group(1)} s)'
        return int(status), None, description
    try:
        content = json.loads(body)['choices'][0]['message']['content']
        reply = json.loads(content)
        if isinstance(reply, dict):
            return 200, float(seconds), reply
    except (KeyError, IndexError, TypeError, ValueError):
        pass
    return 200, None, 'reply is not a valid JSON object'


def compare(legacy_env, openai_models, qwen_model, retry_key=False):
    qwen_settings = read_env(SERVER / '.env')
    legacy_settings = read_env(legacy_env)
    openai_key = os.environ.get('OPENAI_API_KEY', '').strip() or legacy_settings.get('OPENAI_API_KEY', '')
    qwen_url = qwen_endpoint(qwen_settings)
    qwen_model = qwen_model or qwen_settings.get('REHEAR_LIVE_REPLY_MODEL') or qwen_settings['QWEN_MODEL']
    qwen_flags = {'reasoning': {'enabled': False}} if urlsplit(qwen_url).hostname == 'openrouter.ai' else {
        'enable_thinking': False}
    providers = []
    for model in openai_models:
        flags = {'max_completion_tokens': 100}
        if model in ('gpt-6-luna', 'gpt-5.6-luna'):
            flags['reasoning_effort'] = 'none'
        providers.append((model, 'https://api.openai.com/v1/chat/completions', flags))
    providers.append((qwen_model, qwen_url, {'max_tokens': 100, 'temperature': .1, **qwen_flags}))
    prompt = reply_prompt() + ' Reply in Korean, ideally within six spaced words.'
    timings = {model: [] for model, *_ in providers}
    unavailable = set()
    with TemporaryDirectory(prefix='rehear-live-reply-') as temp:
        payload_path = Path(temp) / 'request.json'
        for index, (question, preceding, slide, expected) in enumerate(QUESTIONS, 1):
            print(f'[{index}] {question}', flush=True)
            messages = [
                {'role': 'system', 'content': prompt},
                {'role': 'user', 'content': json.dumps({
                    'latest_speech': question, 'previous_speech': preceding,
                    'slide': slide, 'language': 'ko',
                }, ensure_ascii=False)},
            ]
            for model, url, flags in providers:
                if model in unavailable:
                    continue
                is_openai = model in openai_models
                key = openai_key if is_openai else qwen_settings.get('QWEN_API_KEY', '')
                payload_path.write_text(json.dumps({
                    'model': model, **flags, 'messages': messages,
                    'response_format': {'type': 'json_object'},
                }, ensure_ascii=False), encoding='utf-8')
                status, seconds, reply = request(url, key, payload_path)
                key_rejected = status == 401 or reply == 'HTTP 429 (credit_balance_exhausted)'
                if key_rejected and is_openai and retry_key:
                    retry_key = False
                    openai_key = getpass.getpass(
                        'OpenAI key or credits unavailable. Paste a key with API access: ').strip()
                    status, seconds, reply = request(url, openai_key, payload_path)
                if seconds is None:
                    print(f'  {model}: {reply}', flush=True)
                    unavailable.add(model)
                    continue
                timings[model].append(seconds)
                print(f"  {model}: {seconds:.3f} s, {reply.get('intent')} "
                      f"(expected {expected}), {reply.get('answer')} [anchor: {reply.get('anchor')}]", flush=True)

    print('Text generation only (includes API round-trip, excludes speech recognition and synthesis).')
    for model, samples in timings.items():
        if samples:
            print(f'{model}: median {statistics.median(samples):.3f} s, {len(samples)}/{len(QUESTIONS)} completed')
    available_openai = any(timings[model] for model in openai_models)
    return 0 if available_openai and timings[qwen_model] else 1


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--legacy-env', type=Path, default=Path('D:/ReHear/.env'))
    parser.add_argument('--openai-model', action='append', help='Limit comparison to the specified OpenAI models.')
    parser.add_argument('--qwen-model', default=None)
    parser.add_argument('--retry-key', action='store_true', help='Prompt for a key on authentication or credit failure.')
    args = parser.parse_args()
    try:
        raise SystemExit(compare(args.legacy_env, args.openai_model or OPENAI_MODELS, args.qwen_model, args.retry_key))
    except (OSError, ValueError, subprocess.TimeoutExpired):
        raise SystemExit('Could not complete the benchmark. Check the local settings and network connection.') from None
