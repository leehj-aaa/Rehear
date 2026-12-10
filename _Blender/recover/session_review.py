"""Review of today's study sessions: how much evaluative, content-linked, timely reaction did condition A show,
compared with B?   python session_review.py <session dir> [...]"""
import csv, json, sys, io, os, collections, statistics as st

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
BASE = {'BL_01', 'BL_02', 'BL_03', 'AL_01', 'AL_02'}                 # listening loops / posture swaps
EVAL_POS = {'EM_01', 'EM_02', 'CT_01', 'RX_11', 'RX_12', 'RX_13', 'RX_14', 'RX_10', 'FX_06', 'FX_03', 'CT_04'}
EVAL_NEG = {'EM_04', 'EM_05', 'EM_07', 'CT_06', 'CT_07', 'CT_08', 'RX_06', 'FX_02', 'FX_11', 'ACT_11'}
EVAL_WEIGH = {'EM_09', 'CT_05', 'FX_05', 'FX_07', 'FX_08', 'FX_09', 'FX_13', 'RX_01', 'RX_03', 'RX_05', 'RX_07', 'RX_02', 'RX_04', 'RX_08', 'FX_10', 'FX_12'}
OFF = {'DX_01', 'DX_02', 'DX_03', 'DX_04', 'DX_05', 'DX_06', 'ACT_12', 'ACT_04', 'ACT_05', 'ACT_06', 'ACT_07', 'ACT_08', 'ACT_03'}


def fam(code):
    p = code.split('.')[0]
    if p in BASE: return 'baseline'
    if p in EVAL_POS: return 'eval+'
    if p in EVAL_NEG: return 'eval-'
    if p in EVAL_WEIGH: return 'weighing'
    if p in OFF: return 'off-task'
    if p in ('ACT_01', 'ACT_09', 'ACT_02'): return 'note/typing'
    if p in ('ACT_10',): return 'laugh'
    return 'other:' + p


def pct(xs, q):
    xs = sorted(xs)
    return xs[min(len(xs) - 1, int(q * len(xs)))] if xs else None


for d in sys.argv[1:]:
    ev = [json.loads(l) for l in open(os.path.join(d, 'events.jsonl'), encoding='utf8') if l.strip()]
    pid = next((e['participant_id'] for e in ev if e.get('participant_id')), '?')
    print('=' * 100); print(pid, os.path.basename(d.rstrip('/'))[:8], ev[0]['timestamp_utc'][11:16], 'UTC')
    for cond in ('A', 'B'):
        E = [e for e in ev if e.get('condition_type') == cond]
        if not E: continue
        dur = max((e.get('time_sec') or 0) for e in E) / 60 or 1
        mo = [e for e in E if e['event_type'] == 'motion_onset']
        faces = [e for e in E if e['event_type'] in ('face_onset', 'paired_face_onset', 'contextual_face_onset')]
        amb = [e for e in E if e['event_type'] == 'ambient_face_onset']
        aud = [e for e in E if e['event_type'] == 'audio_onset']
        sup = [e for e in E if e['event_type'] == 'audio_suppressed']
        c = collections.Counter(fam(e['action_code']) for e in mo)
        print(f'  [{cond}] {dur:.1f} min | body motions {len(mo)} ({len(mo)/dur:.1f}/min) {dict(c)}')
        print(f'      faces paired/contextual {len(faces)}, ambient {len(amb)} | vocal backchannels played {len(aud)}, suppressed {len(sup)}')
        codes = collections.Counter(e['action_code'] for e in mo if fam(e['action_code']) not in ('baseline',))
        print('      non-baseline motions:', ', '.join(f'{k}×{v}' for k, v in codes.most_common(14)))
        fc = collections.Counter(e['action_code'] for e in faces)
        if fc: print('      faces:', ', '.join(f'{k}×{v}' for k, v in fc.most_common(10)))
    # A: what the evaluator saw and what came out
    p = os.path.join(d, 'CSV', 'system_log.csv')
    if os.path.exists(p):
        rows = [r for r in csv.DictReader(open(p, encoding='utf-8-sig')) if r['condition_type'] == 'A']
        trig = collections.Counter(r['input_feature_code'] or '(none)' for r in rows)
        pres = [r for r in rows if r['response_presented'] in ('1', 'true', 'True')]
        lat = [float(r['response_latency_ms']) for r in pres if r['response_latency_ms'] not in ('', None)]
        cats = collections.Counter((r['selected_response_category'] or '-', r['selected_valence'] or '-') for r in pres)
        print(f'  [A system_log] opportunities {len(rows)}, presented {len(pres)}')
        print('      triggers:', ', '.join(f'{k}×{v}' for k, v in trig.most_common(16)))
        print('      presented category/valence:', ', '.join(f'{a}/{b}×{n}' for (a, b), n in cats.most_common(12)))
        if lat: print(f'      response latency ms: median {st.median(lat):.0f}, p90 {pct(lat, .9):.0f}, max {max(lat):.0f} (n={len(lat)})')
        extra = [k for k in rows[0].keys() if 'ms' in k and k != 'response_latency_ms'] if rows else []
        for k in extra:
            v = [float(r[k]) for r in rows if r.get(k) not in ('', None)]
            if v: print(f'      {k}: median {st.median(v):.0f}, p90 {pct(v, .9):.0f} (n={len(v)})')
    q = os.path.join(d, 'CSV', 'round_quality.csv')
    if os.path.exists(q):
        for r in csv.DictReader(open(q, encoding='utf-8-sig')):
            keep = {k: v for k, v in r.items() if v not in ('', None) and any(w in k for w in ('condition_type', 'latency', 'delay', 'motion', 'eval', 'late', 'segments', 'reaction', 'contingent', 'valence', 'face'))}
            print('  [round_quality]', json.dumps(keep, ensure_ascii=False)[:600])
