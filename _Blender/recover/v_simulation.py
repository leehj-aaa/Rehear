"""Does the new content-valence rule (study_appraisal.py, policy v120, rerun on v121) move a listener's V far enough?
Runs the real patched functions on a 3-minute talk with a few verdict moments and neutral speech in between.
Run from Server/LocalRecording with the server's Python."""
import os, sys, io
from types import SimpleNamespace
from unittest.mock import patch

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding='utf8', errors='replace')
import server

with patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture'}):
    server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
from odi.EVC import state_engine, pipeline
from odi.EVC.schema import MtDtEvaluation
import odi.EVC.schema as schema

fields = MtDtEvaluation.model_fields
Content = fields['content'].annotation; Delivery = fields['delivery'].annotation


def evaluation(sup=0., cer=0., org=0., msg=0., gaze=-.65, vocal=.4, missing=()):
    return MtDtEvaluation.model_validate(dict(move='Rationale', short_reason='', segment_note='', confidence=.8, missing_inputs=list(missing),
        content=dict(organization=org, supporting_material=sup, central_message=msg, cer_validity=cer),
        delivery=dict(language_clarity=0., vocal_delivery=vocal, gaze_delivery=gaze, slide_speech_alignment=0.)))


def metrics(**flags):
    base = dict(duration_s=2.5, speech_rate_wps=3., pause_total_s=0., avg_confidence=.9, vocal_delivery_score=.4,
                pitch_center_st=0., pitch_spread_st=0., word_count=12, pause_count=0, filler_count=0, repeated_word_count=0,
                recording_intelligible=True)
    base.update(flags)
    return SimpleNamespace(**base)


def run(label, critical_bias, script, seconds=2.5):
    profile = SimpleNamespace(topic_interest=.55, prior_knowledge=.55, critical_bias=critical_bias)
    agent = SimpleNamespace(profile=profile, state=schema.AudienceState(E=.1, V=0., C=.1))
    peak = low = 0.; out = []
    for t, kind in script:
        if kind == 'approval': ev, m = evaluation(sup=.3, cer=.3), metrics(scored_verdict='approval')
        elif kind == 'supported': ev, m = evaluation(sup=.2), metrics(supported_point=True)
        elif kind == 'doubt': ev, m = evaluation(sup=-.4), metrics(scored_verdict='doubt')
        elif kind == 'contradiction': ev, m = evaluation(cer=-.5), metrics(logical_contradiction=True)
        else: ev, m = evaluation(missing=('supporting_material', 'cer_validity')), metrics()
        delta = pipeline.compute_study_speech_delta(ev, m)
        state, _ = state_engine.update_audience_state(agent, delta.common, .5, .5, study_population=True,
                                                      speech_duration_s=seconds, content_valence=delta.content.V)
        agent.state = state
        peak, low = max(peak, state.V), min(low, state.V)
        if kind != 'neutral': out.append(f'{t:>3}s {kind[:5]}→{state.V:+.2f}')
    print(f'{label:34} critical_bias {critical_bias:.2f} | V peak {peak:+.2f}, lowest {low:+.2f}, end {agent.state.V:+.2f} | ' + '  '.join(out))


def talk(events, step=3.0):
    script = []; t = 0.0
    while t < 180:
        script.append((int(t), events.get(t, 'neutral'))); t += step
    return script


print('gaze share of delivery after the change:', pipeline.compute_study_speech_delta(evaluation(gaze=-.65), metrics()).common)
for cb in (.20, .34, .55):
    run('typical: 3 approvals, 2 doubts', cb, talk({30: 'approval', 66: 'doubt', 96: 'approval', 129: 'doubt', 159: 'approval'}))
for cb in (.20, .34, .55):
    run('strong talk: approval every 15 s', cb, talk({t: 'approval' for t in range(15, 180, 15)}))
for cb in (.20, .34, .55):
    run('weak talk: doubt every 15 s', cb, talk({t: 'doubt' for t in range(15, 180, 15)}))
run('three approvals in a row', .34, talk({60: 'approval', 63: 'approval', 66: 'approval'}))
run('contradiction once', .34, talk({60: 'contradiction'}))

# 2026-11-22, v121: the sessions' real segments carry about 1.2 s of speech each (P033/P034 median), one every 1.5 s.
print()
print("--- with the real segment length of the sessions (1.2 s of speech per segment, one every 1.5 s)")
for cb in (.20, .34, .55):
    run('typical: 3 approvals, 2 doubts', cb, talk({30: 'approval', 66: 'doubt', 96: 'approval', 129: 'doubt', 159: 'approval'}, 1.5), 1.2)
for cb in (.20, .34, .55):
    run('supported point every 30 s', cb, talk({t: 'supported' for t in range(30, 180, 30)}, 1.5), 1.2)
for cb in (.20, .34, .55):
    run('weak talk: doubt every 15 s', cb, talk({t: 'doubt' for t in range(15, 180, 15)}, 1.5), 1.2)
run('one doubt', .34, talk({60: 'doubt'}, 1.5), 1.2)
run('contradiction once', .34, talk({60: 'contradiction'}, 1.5), 1.2)
