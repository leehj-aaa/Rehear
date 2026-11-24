"""Replay a recorded live round through the CURRENT server reaction code, without any outside service.

  <server venv python> _Blender/audit/replay_logged_session.py <session id or folder> [...]

Each recorded capture (audio_evaluation event, condition A) is sent to the real app again with the same time,
position and speech metrics. Speech recognition and the evaluator are replaced by the answers that were logged, so
what is measured is everything after the evaluator: verdict rules, listener state, reaction choice and timing.

Limits: the logged tags were produced by the evaluator thresholds of that day, the transcript is not in the log
(neutral placeholder words are used, so text-based cues such as questions or lists never fire), and no slides are
loaded. The result is a lower bound for content reactions.
"""
import collections, io, json, os, statistics, sys, wave
from pathlib import Path
from unittest.mock import Mock, patch
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Server/LocalRecording'))
sys.path.insert(0, str(ROOT / 'Builds/ServerReview/sushisite/sushi-fast'))
os.chdir(ROOT / 'Server/LocalRecording')
import server  # noqa: E402
from fastapi.testclient import TestClient  # noqa: E402
import httpx  # noqa: E402

WORDS = ('자료', '내용', '부분', '방식', '과정', '결과', '사용자', '기능', '화면', '상황', '경험', '문제', '방향', '구조',
         '단계', '목표', '요소', '관계', '흐름', '기준', '사례', '역할', '특징', '범위', '조건', '의미', '형태', '수준')
DIMENSIONS = ('organization', 'supporting_material', 'central_message', 'cer_validity', 'language_clarity',
              'slide_speech_alignment')
VERDICT = {'speech_point_approval': '+', 'support_followup_acknowledged': '+', 'considering_key_point': '?',
           'critical_content': '-', 'logical_contradiction': '-', 'support_followup_doubted': '-',
           'support_followup_withheld': '-?', 'reserved_evaluation': '?', 'key_claim': '?', 'key_evidence': '?',
           'result': '?'}
EXPLICIT = ('RX_11', 'RX_12', 'RX_13', 'RX_14', 'EM_01', 'RX_21', 'RX_22', 'FX_16', 'FX_18', 'FX_06',
            'RX_06', 'RX_15', 'RX_16', 'RX_17', 'RX_19', 'RX_20', 'RX_24', 'RX_26', 'RX_27', 'RX_28', 'RX_30',
            'EM_05', 'FX_14', 'FX_15', 'FX_19', 'FX_02')


def load(folder):
    events = []
    for line in open(Path(folder) / 'events.jsonl', encoding='utf-8'):
        try:
            event = json.loads(line)
        except Exception:
            continue
        if event.get('condition_type') == 'A':
            events.append(event)
    captures = sorted((e for e in events if e['event_type'] == 'audio_evaluation' and e.get('step')),
                      key=lambda e: e['step'])
    seed = next((e.get('audience_seed') for e in events if e.get('audience_seed')), 7)
    shown = collections.Counter()
    for e in events:
        if e['event_type'] in ('motion_onset', 'paired_face_onset') and not e['action_code'].startswith(('BL_', 'gaze_head')):
            shown[e['action_code']] += 1
    return captures, seed, shown


def replay(folder):
    from odi.EVC import speech2text
    from odi.EVC.schema import SegmentEvaluation, SpeechTextResult, SpeechWord
    import jev_provider

    captures, seed, shown_then = load(folder)
    by_text, transcripts = {}, []
    for capture in captures:
        metrics = capture['speech_metrics']
        count = metrics['word_count']
        code = chr(0xAC00 + 28 * (capture['step'] % 390))  # one distinct syllable per capture keeps texts unique
        words = [code + WORDS[(capture['step'] * 7 + i * 3) % len(WORDS)] for i in range(count)]
        text = ' '.join(words) + ('.' if count and capture['utterance_position'] == 'utterance_boundary' else '')
        duration = max(.05, metrics['duration_s'])
        result = SpeechTextResult(transcript=text, words=[
            SpeechWord(word=word, start=i * duration / max(1, count), end=(i + .8) * duration / max(1, count),
                       confidence=max(0., min(1., metrics['avg_confidence']))) for i, word in enumerate(words)])
        logged = capture['evaluation']
        evaluation = SegmentEvaluation(
            move=logged.get('move') or 'Unknown', confidence=logged.get('confidence', 0.),
            content={key: logged['content'].get(key, 0.) for key in ('organization', 'supporting_material',
                                                                    'central_message', 'cer_validity')},
            delivery={'language_clarity': logged['delivery'].get('language_clarity', 0.),
                      'slide_speech_alignment': logged['delivery'].get('slide_speech_alignment', 0.)},
            missing_inputs=[name for name in logged.get('missing_inputs', []) if name in DIMENSIONS],
            segment_note=text[:240], short_reason=logged.get('short_reason', ''))
        by_text[text.strip()] = evaluation
        transcripts.append(result)

    stt = Mock()
    stt.transcribe.side_effect = transcripts

    def evaluate(self, payload):
        return by_text[payload['latest_speech'].strip()]

    audio = io.BytesIO()
    with wave.open(audio, 'wb') as out:
        out.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
        out.writeframes(b'\x01\x00' * 1600)
    client_stub = httpx.Client(transport=httpx.MockTransport(lambda request: httpx.Response(500)))
    with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'replay-key'}),
          patch('live_audience_reply.typecast_key', return_value=''),
          patch('qwen_provider.create_client', return_value=client_stub)):
        app = server.create_app(ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
    path = '/odi/xreal_rehear/evc'
    replies, valence = [], {}
    with (patch.object(speech2text, 'configured_provider', return_value=stt),
          patch.object(jev_provider.JevEvaluation, 'evaluate', evaluate),
          patch('qwen_provider.generate'), patch('openai_report.generate_structured'), TestClient(app) as client):
        start = client.post(path + '/smart-start', data={'presentation_title': 'replay', 'seed': seed,
                            'audience_count': 10, 'independent_reactions': 'true'})
        assert start.status_code == 200, start.text
        session = start.json()
        headers = {'X-EVC-Session-Token': session['session_token']}
        polls = f"{path}/sessions/{session['session_id']}/reactions"
        expected = 0
        for index, capture in enumerate(captures):
            data = {'session_id': session['session_id'], 'request_id': str(uuid4()), 'expected_step': expected,
                    'client_time_s': capture['segment_end_sec'], 'utterance_position': capture['utterance_position']}
            gaze = capture['evaluation']['delivery'].get('gaze_delivery')
            if gaze:
                data['gaze_delivery_score'] = gaze
            update = client.post(path + '/update', headers=headers, data=data,
                                 files={'audio': ('capture.wav', audio.getvalue(), 'audio/wav')})
            assert update.status_code == 200, update.text
            body = update.json()
            expected = body.get('step', expected + 1)  # a capture without speech does not advance the step
            tags = body['evaluation'].get('short_reason', '')
            received = capture.get('received_sec') or capture['segment_end_sec'] + .5
            until = (captures[index + 1].get('received_sec') or captures[index + 1]['segment_end_sec'] + .5
                     if index + 1 < len(captures) else received + 6.)
            now = received
            while now < until:
                reply = client.post(polls, headers=headers, json={'request_id': str(uuid4()), 'client_time_s': now})
                assert reply.status_code == 200, reply.text
                decision = reply.json()
                for listener in decision.get('audiences') or []:
                    valence.setdefault(listener['agent_id'], []).append((now, listener['state']['V']))
                commands = [c for c in decision.get('commands') or [] if c['layer'] in ('Body', 'Face') and
                            not (c.get('selected_behavior_id') or '').startswith('BL_')]
                if commands:
                    trace = decision.get('study_decision') or {}
                    replies.append((now, capture, trace.get('intended_trigger') or '?', commands, tags))
                now += .14
    return captures, replies, shown_then, valence


def report(folder):
    captures, replies, shown_then, valence = replay(folder)
    length = captures[-1]['segment_end_sec']
    clips = collections.Counter(c['selected_variation_id'] for _, _, _, commands, _ in replies for c in commands)
    triggers = collections.Counter(trigger for _, _, trigger, _, _ in replies)
    explicit = {k: v for k, v in clips.items() if k.split('.')[0] in EXPLICIT}
    then_explicit = {k: v for k, v in shown_then.items() if k.split('.')[0] in EXPLICIT}
    print(f'=== {Path(folder).name[:8]}  {length:.0f} s, {len(captures)} captures')
    print(f'  then (recorded): explicit agree/doubt clips {sum(then_explicit.values())}  {dict(then_explicit)}')
    print(f'  now  (replayed): explicit agree/doubt clips {sum(explicit.values())}  {dict(sorted(explicit.items()))}')
    moments = collections.defaultdict(list)
    for now, capture, trigger, commands, tags in replies:
        kind = VERDICT.get(trigger)
        if kind in ('+', '-'):
            moments[(kind, round(now / 4))].append((now, capture, trigger, commands))
    # Unity (StudyRecorder.VerdictPlaybackBlock) drops a verdict command that has not started when the next capture
    # with words is recognised, or 2.5 s after the speech it answers. A body answering a capture that did not end
    # the sentence also waits for a live pause, which a log cannot show: those are counted separately.
    worded = [c for c in captures if c['speech_metrics']['word_count'] > 0]
    def next_words(capture):
        return next((c.get('received_sec') or c['segment_end_sec'] + .5 for c in worded if c['step'] > capture['step']), 1e9)
    rows, kept_all, sent_all, lead_lost, wait_pause = [], 0, 0, 0, 0
    for (kind, _), group in sorted(moments.items(), key=lambda item: item[1][0][0]):
        sent = {c['agent_id'] for _, _, _, commands in group for c in commands}
        kept = {c['agent_id'] for _, capture, _, commands in group for c in commands
                if c['start_time'] + .05 < next_words(capture) and c['start_time'] <= capture['speech_end_sec'] + 2.5}
        lead = min(((c['start_time'], c['agent_id']) for _, _, _, commands in group for c in commands))[1]
        kept_all += len(kept); sent_all += len(sent); lead_lost += lead not in kept
        wait_pause += group[0][1]['utterance_position'] == 'during_speech'
        first = min(c['start_time'] for _, _, _, commands in group for c in commands)
        last = max(c['start_time'] for _, _, _, commands in group for c in commands)
        people = {c['agent_id'] for _, _, _, commands in group for c in commands}
        bodies = [c['selected_variation_id'] for _, _, _, commands in group for c in commands if c['layer'] == 'Body']
        faces = [c['selected_variation_id'] for _, _, _, commands in group for c in commands if c['layer'] == 'Face']
        capture = group[0][1]
        rows.append((kind, first, first - capture['speech_end_sec'], len(people), last - first, bodies, faces))
    if rows:
        print(f'  if the speaker keeps talking, Unity plays {kept_all} of {sent_all} verdict listeners '
              f'({lead_lost} of {len(rows)} moments lose their first listener); '
              f'{wait_pause} of {len(rows)} moments answer a mid-sentence capture and also need a pause')
    positive, negative = [r for r in rows if r[0] == '+'], [r for r in rows if r[0] == '-']
    print(f'  verdict moments: {len(rows)}  (positive {len(positive)}, negative {len(negative)})'
          f'  = one every {length / max(1, len(rows)):.0f} s')
    for kind, first, delay, people, spread, bodies, faces in rows:
        print(f'    {kind} at {first:6.1f}s  {delay:4.1f}s after speech  {people} listeners over {spread:.1f}s  '
              f'body {[b.split(".")[0] for b in bodies]} face {[f.split(".")[0] for f in faces]}')
    interest = [c['start_time'] - capture['speech_end_sec']
                for _, capture, _, commands, _ in replies
                for c in commands if c['selected_variation_id'] == 'RX_29.interested_lean_in']
    if interest:
        print(f'  interested lean-in: {len(interest)} commands, latest {max(interest):.2f}s after speech')
    if rows:
        print(f'  delay after speech end: median {statistics.median(r[2] for r in rows):.2f}s, '
              f'max {max(r[2] for r in rows):.2f}s; listeners per moment: median {statistics.median(r[3] for r in rows)}')
    content = sum(n for t, n in triggers.items() if t in VERDICT or t.startswith(('speech_point', 'understanding', 'working_')))
    print(f'  all reactions {sum(triggers.values())} ({sum(triggers.values()) / length * 60:.0f}/min), content-related {content}')
    print('  triggers:', dict(triggers.most_common(14)))
    lows = [min(v for _, v in track) for track in valence.values()]
    highs = [max(v for _, v in track) for track in valence.values()]
    ends = [track[-1][1] for track in valence.values()]
    print(f'  listener V: lowest {min(lows):+.2f}, highest {max(highs):+.2f}, at the end {min(ends):+.2f}..{max(ends):+.2f} '
          f'(median {statistics.median(ends):+.2f})')
    state_driven = collections.Counter(c['selected_variation_id'] for _, _, trigger, commands, _ in replies
                                       if trigger in ('during_speech', 'utterance_boundary', 'silence_or_pause')
                                       for c in commands if c['layer'] == 'Body')
    print('  mood clips chosen from listener state (not tied to one sentence):', dict(state_driven.most_common(8)))
    return rows, length


if __name__ == '__main__':
    total, seconds = [], 0.
    for name in sys.argv[1:]:
        # A session id (or its first characters) is looked up in the study log folder; a path is used as given.
        found = sorted((ROOT / '사용자 로그').glob(name + '*')) if not Path(name).exists() else [Path(name).resolve()]
        rows, length = report(found[0])
        total.extend(rows); seconds += length
    if len(sys.argv) > 2:
        print(f'\nALL: {len(total)} verdict moments in {seconds / 60:.1f} min '
              f'(positive {sum(r[0] == "+" for r in total)}, negative {sum(r[0] == "-" for r in total)})')
