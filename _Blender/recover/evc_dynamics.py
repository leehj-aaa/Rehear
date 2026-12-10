"""How much did the listeners' E/V/C states and the content evaluation actually move in condition A?
python evc_dynamics.py <session dir> [...]"""
import json, sys, io, os, collections, statistics as st

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
for d in sys.argv[1:]:
    ev = [json.loads(l) for l in open(os.path.join(d, 'events.jsonl'), encoding='utf8') if l.strip()]
    pid = next((e['participant_id'] for e in ev if e.get('participant_id')), '?')
    A = [e for e in ev if e.get('condition_type') == 'A' and e['event_type'] == 'audio_evaluation']
    if not A: continue
    print('=' * 90); print(pid, 'A segments', len(A))
    conf = [e['evaluation'].get('confidence', 0) for e in A if e.get('evaluation')]
    scored = [e for e in A if e.get('evaluation') and any(abs(v) > 1e-6 for v in (e['evaluation'].get('content') or {}).values())]
    moves = collections.Counter((e.get('evaluation') or {}).get('move', '') for e in A)
    print(f'  content scored in {len(scored)}/{len(A)} segments | evaluator confidence median {st.median(conf):.2f}')
    print('  rhetorical moves:', dict(moves.most_common(8)))
    if scored:
        keys = sorted({k for e in scored for k in e['evaluation']['content']})
        for k in keys:
            v = [e['evaluation']['content'][k] for e in scored if abs(e['evaluation']['content'].get(k, 0)) > 1e-6]
            if v: print(f'    content.{k}: n={len(v)} mean {st.mean(v):+.2f} min {min(v):+.2f} max {max(v):+.2f}')
    dl = collections.defaultdict(list)
    for e in A:
        for k, v in ((e.get('evaluation') or {}).get('delivery') or {}).items():
            if abs(v) > 1e-6: dl[k].append(v)
    for k, v in dl.items(): print(f'    delivery.{k}: n={len(v)} mean {st.mean(v):+.2f} range {min(v):+.2f}..{max(v):+.2f}')
    # listener states over the round
    per = collections.defaultdict(list)
    for e in A:
        for a in e.get('audiences') or []:
            s = a.get('state') or {}
            per[a['agent_id']].append((s.get('E', 0), s.get('V', 0), s.get('C', 0)))
    print('  listener   E start→end (min..max)        V start→end (min..max)        C start→end (min..max)')
    allV = []
    for ag in sorted(per):
        xs = per[ag]
        row = []
        for i in range(3):
            col = [x[i] for x in xs]
            row.append(f'{col[0]:+.2f}→{col[-1]:+.2f} ({min(col):+.2f}..{max(col):+.2f})')
        allV += [x[1] for x in xs]
        print(f'  {ag}  ' + '   '.join(row))
    if allV: print(f'  V over all listeners and segments: range {min(allV):+.2f}..{max(allV):+.2f}, share |V|>=.34: {sum(abs(v) >= .34 for v in allV)/len(allV):.0%}')
    reasons = collections.Counter(a.get('no_op_reason') or ('REACTED ' + (a.get('dominant_axis') or '') + (a.get('direction') or '')) for e in A for a in (e.get('audiences') or []))
    print('  per-listener outcome per segment:', dict(reasons.most_common(10)))
    dec = collections.Counter((e.get('study_decision') or {}).get('intended_trigger') or '(none)' for e in A)
    print('  server decision per segment:', dict(dec.most_common(14)))
    pos = collections.Counter(e.get('utterance_position', '') for e in A)
    print('  utterance positions:', dict(pos))
