"""Repeat the live Jev rubric against fixed, fictional Korean speaking examples."""

import argparse
from collections import Counter, defaultdict
from datetime import datetime, timezone
import hashlib
from itertools import combinations
import json
import os
from pathlib import Path
from statistics import median
import sys
from time import perf_counter


ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / 'Server/LocalRecording'), str(ROOT / 'Builds/ServerReview/sushisite/sushi-fast')]

from jev_provider import DEFAULT_MODEL, DIMENSIONS, JevEvaluation, RUBRIC_VERSION
from odi.EVC.evaluation import EvaluationProviderError, build_evaluation_payload
from odi.EVC.schema import SegmentContext, SpeechMetrics
from qwen_provider import create_client
from server import load_settings


CASES = (
    ('greeting', (), '안녕하세요, 와 주셔서 감사합니다. 지금 시작하겠습니다.', 'utterance_boundary'),
    ('unfinished', ('도서관 반납함 배치에 대해 설명하겠습니다.',),
     '입구 오른쪽 반납함을 옮기기로 한 이유는', 'during_speech'),
    ('completed', ('비가 오면 현관 바닥의 물기를 줄여야 합니다.', '입구 옆 우산 보관대를 설치하면'),
     '물 떨어지는 우산을 안쪽까지 들고 가지 않아도 됩니다.', 'utterance_boundary'),
    ('result', ('세 동네 도서관에서 한 달간 어린이 대출 건수를 기록했습니다.',),
     '어린이 책 대출은 이달에 천이백 건으로 지난달보다 삼백 건 늘었습니다.', 'utterance_boundary'),
    ('supported_claim', ('두 전등에 똑같이 하루 네 시간씩 전원을 공급했습니다.',),
     '소비 전력은 기존 전등이 사십 와트, 새 전등이 이십 와트여서 같은 시간에 쓴 전기는 절반이었습니다.', 'utterance_boundary'),
    ('contradiction', ('토요일 자전거 수리 신청 인원을 집계했습니다.',),
     '같은 토요일 집계에서 전체 신청자는 열 명이고, 동시에 전체 신청자는 스무 명입니다.', 'utterance_boundary'),
    ('audience_question', ('오늘은 버려지는 식재료를 줄이는 방법을 다룹니다.',),
     '여러분 중 냉장고에 있는 식재료를 적어 두는 분 계신가요?', 'utterance_boundary'),
    ('repetition', ('우산 보관대는 도서관 입구 오른쪽에 설치합니다.',),
     '우산 보관대는 도서관 입구 오른쪽에 설치합니다!', 'utterance_boundary'),
)


def make_payload(history, speech, position):
    return build_evaluation_payload(
        presentation_title='Fictional public-library and community presentations',
        slides=[], segment_notes=list(history), latest_speech=speech,
        speech_metrics=SpeechMetrics(duration_s=3.0, word_count=len(speech.split()), speech_rate_wps=3.0,
            pause_count=0, pause_total_s=0.0, filler_count=0, repeated_word_count=0,
            avg_confidence=.96, vocal_delivery_score=.4),
        context=SegmentContext(client_time_s=21, current_slide_index=0, language='ko-KR',
                               utterance_position=position),
    )


def summarize(cases, observations, repeats):
    summary = {}
    for name in cases:
        runs = observations[name]
        cues = [r['cue'] for r in runs]
        pairs = list(combinations(cues, 2))
        drift = {}
        for field in DIMENSIONS:
            values = [row['scores'][field] for row in runs if field not in row['missing']]
            if len(values) >= 2:
                drift[field] = round(max(values) - min(values), 4)
        summary[name] = {
            'completed_runs': len(runs),
            'cue_counts': dict(Counter(cues)),
            'unanimous_cue': len(runs) == repeats and len(set(cues)) == 1,
            'cue_pair_agreement': sum(a == b for a, b in pairs) / len(pairs) if pairs else None,
            'move_counts': dict(Counter(r['move'] for r in runs)),
            'missing_input_sets': len({tuple(r['missing']) for r in runs}),
            'score_ranges': drift,
            'median_request_seconds': median(r['seconds'] for r in runs) if runs else None,
        }
    return summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--repeats', type=int, default=5)
    parser.add_argument('--output', type=Path)
    args = parser.parse_args()
    if args.repeats < 2:
        parser.error('--repeats must be at least 2')

    payloads = {name: make_payload(history, speech, position) for name, history, speech, position in CASES}
    observations = defaultdict(list)
    failure = None
    model = DEFAULT_MODEL
    try:
        load_settings()
        model = os.environ.get('REHEAR_JEV_MODEL', '').strip() or DEFAULT_MODEL
        with create_client() as client:
            evaluator = JevEvaluation(client, os.environ.get('TYPESAFE_API_KEY', '').strip(), model)
            for run in range(args.repeats):
                for name, payload in payloads.items():
                    started = perf_counter()
                    result = evaluator.evaluate(payload)
                    observations[name].append({
                        'run': run + 1, 'move': result.move, 'cue': result.short_reason or '(none)',
                        'missing': sorted(result.missing_inputs),
                        'scores': {**result.content.model_dump(), **result.delivery.model_dump()},
                        'seconds': round(perf_counter() - started, 3),
                    })
    except (EvaluationProviderError, RuntimeError, ImportError) as error:
        failure = f'{type(error).__name__}: {error}'

    report = {
        'recorded_at_utc': datetime.now(timezone.utc).isoformat(),
        'corpus': 'fictional-korean-speaking-examples', 'model': model, 'rubric_sha256': RUBRIC_VERSION,
        'repeats_requested': args.repeats, 'failure': failure,
        'payload_sha256': {name: hashlib.sha256(json.dumps(payload, sort_keys=True).encode()).hexdigest()
                           for name, payload in payloads.items()},
        'summary': summarize(payloads, observations, args.repeats), 'observations': dict(observations),
    }
    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    for name, values in report['summary'].items():
        print(f"{name}: {values['completed_runs']}/{args.repeats} {values['cue_counts']}")
    if failure:
        print(failure, file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())
