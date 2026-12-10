"""Stage latencies of the live reaction path, per session folder (args).
speech segment end -> evaluation received by Unity -> reaction opportunity (poll) -> command start -> motion onset."""
import json, sys, statistics, collections

def q(xs, p):
    xs = sorted(xs)
    return xs[min(len(xs) - 1, int(p * len(xs)))] if xs else float('nan')

def row(name, xs):
    if not xs: print(f'  {name:46} n=0'); return
    print(f'  {name:46} n={len(xs):3}  median {statistics.median(xs):5.2f}  p90 {q(xs, .9):5.2f}  max {max(xs):5.2f}')

for s in sys.argv[1:]:
    ev = []
    for l in open(f'{s}/events.jsonl', encoding='utf-8'):
        try:
            e_ = json.loads(l)
            if e_.get('condition_type') == 'A': ev.append(e_)
        except Exception: pass
    ae = {e['step']: e for e in ev if e['event_type'] == 'audio_evaluation' and e.get('step')}
    if not ae: print('===', s[:8], 'no evaluations'); continue
    ver = next((e.get('server_settings', {}).get('reaction_policy_version') for e in ev if e.get('server_settings', {}).get('reaction_policy_version')), '?')
    end_t = max(e.get('time_sec') or 0 for e in ev)
    print('===', s[:8], ver, 'subtopic:', ev[-1].get('subtopic_id'), 'length %.0fs' % end_t, 'segments', len(ae))
    seg = [e['segment_end_sec'] - e.get('segment_start_sec', e['segment_end_sec']) for e in ae.values() if e.get('segment_start_sec')]
    row('segment length (s)', seg)
    row('segment end -> evaluation received', [e['received_sec'] - e['segment_end_sec'] for e in ae.values() if e.get('received_sec')])
    pos = collections.Counter(e.get('utterance_position') for e in ae.values())
    print('  utterance positions:', dict(pos))
    onset = collections.defaultdict(list)
    for e in ev:
        if e['event_type'] in ('motion_onset', 'paired_face_onset'):
            onset[e.get('request_id')].append(e)
    polls = [e for e in ev if e['event_type'] == 'reaction_opportunity']
    row('poll round trip (received - sent)', [e['received_sec'] - e['time_sec'] for e in polls if e.get('received_sec')])
    gaps = [b['time_sec'] - a['time_sec'] for a, b in zip(polls, polls[1:])]
    row('gap between polls', gaps)
    a2c, c2o, end2onset, end2onset_boundary = [], [], [], []
    slow = []
    for e in polls:
        cmds = [c for c in e.get('commands') or [] if c['layer'] in ('Body', 'Face') and not (c.get('selected_behavior_id') or '').startswith('BL_')]
        if not cmds: continue
        steps = (e.get('study_decision') or {}).get('evidence_steps') or []
        step = max((x for x in steps if x in ae), default=None)
        first = min(c['start_time'] for c in cmds)
        ons = [o['time_sec'] for o in onset.get(e['request_id'], []) if not o['action_code'].startswith(('BL_', 'gaze_head'))]
        if step is not None:
            a = ae[step]
            if a.get('received_sec'): a2c.append(first - a['received_sec'])
            if ons:
                d = min(ons) - a['speech_end_sec']
                end2onset.append(d)
                if a.get('utterance_position') == 'utterance_boundary': end2onset_boundary.append(d)
                if d > 2.5: slow.append((round(d, 2), step, cmds[0]['selected_variation_id'], (e.get('study_decision') or {}).get('intended_trigger') or e.get('reason') or ''))
        if ons: c2o.append(min(ons) - first)
    row('evaluation received -> command start time', a2c)
    row('command start time -> motion onset in Unity', c2o)
    row('SPEECH END -> MOTION ONSET (all)', end2onset)
    row('SPEECH END -> MOTION ONSET (sentence ends)', end2onset_boundary)
    print('  share over 1.5 s: %.0f%%, over 2.5 s: %.0f%%' % (100 * sum(d > 1.5 for d in end2onset) / max(1, len(end2onset)), 100 * sum(d > 2.5 for d in end2onset) / max(1, len(end2onset))))
    for x in sorted(slow, reverse=True)[:8]: print('   slow:', x)
    ft = [e['frame_timing'] for e in ev if e['event_type'] == 'frame_timing' and e['frame_timing'].get('frames', 0) > 10]
    if ft: print('  frame time mean %.1f ms, worst %.0f ms, XR hz %s' % (statistics.mean(f['mean_ms'] for f in ft), max(f['max_ms'] for f in ft), ft[-1].get('xr_refresh_hz')))
