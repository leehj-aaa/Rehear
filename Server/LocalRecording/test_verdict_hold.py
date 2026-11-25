"""Verdict timing and room response added after the 2026-11-24 headset audit."""
from pathlib import Path
from types import SimpleNamespace as NS
from uuid import uuid4
import sys
import time
import unittest

import httpx

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'Builds/ServerReview/sushisite/sushi-fast'))
from strong_reactions import (AGREE, HESITANT, MILD_APPROVAL, PEER_SCRUTINY, PEER_SMILE, SCOWL, SIDELONG_DOUBT,
                              SKEPTICAL, SLOW_SHAKE, StrongReactions)
from odi.EVC.schema import AudienceState, SegmentContext, UnityCommand

DOUBT = dict(scored_verdict='doubt', argument_strength=-.31, avg_confidence=.90)


def member(slot, *, valence=0., clarity=.3, action='', bias=.50):
    return NS(agent=NS(agent_id=f"audience_{slot:02d}", state=AudienceState(E=.32, V=valence, C=clarity),
                       profile=NS(critical_bias=bias, expressivity=.48, responsiveness=.55)),
              action=action, action_until=160. if action else 0., next_at=float(slot))


class VerdictHoldTests(unittest.TestCase):
    def apply(self, policy, listener, trigger, *, metrics=None, now=100., step=12, others=(),
              position='utterance_boundary', original='EM_05.skeptical_monitoring', slide=3):
        decision = NS(no_op_reason='quiet', core_behavior='kept')
        commands = []
        if original:
            behavior = original.split('.')[0]
            commands.append(UnityCommand(agent_id=listener.agent.agent_id, start_time=now, layer='Body',
                action_id='body.look', selected_behavior_id=behavior, selected_variation_id=original,
                sync_group=uuid4(), priority=55, duration=3., intensity=.9, blend_mode='override'))
        trace = NS(intended_trigger=trigger, selected_valence='', mapping_rule_id=[], evidence_steps=[step],
                   input_feature_code='')
        evidence = NS(step=step, is_quiet=False, metrics=NS(**(metrics or {})),
            context=SegmentContext(current_slide_index=slide, client_time_s=now - .4, utterance_position=position))
        scheduler = NS(listeners={m.agent.agent_id: m for m in (listener, *others)}, last_publish_step=step,
                       last_evaluation_end=0.)
        decision, commands, _ = policy.apply(scheduler, listener, evidence, now, (decision, commands, trace),
                                             (listener.action, listener.action_until))
        return decision, [(c.agent_id, c.layer, c.selected_variation_id, round(c.start_time - now, 2)) for c in commands]

    def test_a_doubt_reached_mid_sentence_plays_at_the_sentence_end(self):
        policy, listener = StrongReactions(), member(1, valence=-.22)
        _, shown = self.apply(policy, listener, 'critical_content', metrics=DOUBT, position='during_speech')
        self.assertEqual([item[2] for item in shown], ['EM_05.skeptical_monitoring'])  # the look answers at once
        self.assertIn('audience_01', policy.pending_doubt)
        evidence = NS(step=13, metrics=NS(), context=SegmentContext(current_slide_index=3, client_time_s=101.1,
                                                                    utterance_position='utterance_boundary'))
        self.assertTrue(policy.approval_ready(listener, evidence, 101.5))  # the scheduler gives it the first turn
        _, shown = self.apply(policy, listener, 'utterance_boundary', now=101.5, step=13, original='')
        self.assertEqual(shown[0][:3], ('audience_01', 'Body', SKEPTICAL))
        self.assertNotIn('audience_01', policy.pending_doubt)

    def test_a_held_doubt_plays_after_three_seconds_when_the_speaker_does_not_pause(self):
        policy, listener = StrongReactions(), member(1, valence=-.22)
        self.apply(policy, listener, 'critical_content', metrics=DOUBT, position='during_speech')
        _, early = self.apply(policy, listener, 'during_speech', now=101.5, step=13, original='', position='during_speech')
        self.assertEqual(early, [])
        _, late = self.apply(policy, listener, 'during_speech', now=103.1, step=14, original='', position='during_speech')
        self.assertEqual(late[0][:3], ('audience_01', 'Body', SKEPTICAL))

    def test_a_held_doubt_is_dropped_when_support_arrives_or_time_runs_out(self):
        policy, listener = StrongReactions(), member(1, valence=-.22)
        self.apply(policy, listener, 'critical_content', metrics=DOUBT, position='during_speech')
        _, shown = self.apply(policy, listener, 'utterance_boundary', now=101.5, step=13, original='',
                              metrics=dict(scored_verdict='approval', avg_confidence=.9))
        self.assertEqual(shown, [])
        self.assertNotIn('audience_01', policy.pending_doubt)
        _, shown = self.apply(policy, listener, 'utterance_boundary', now=102.5, step=14, original='')
        self.assertEqual(shown, [])
        policy, listener = StrongReactions(), member(1, valence=-.22)
        self.apply(policy, listener, 'critical_content', metrics=DOUBT, position='during_speech')
        _, shown = self.apply(policy, listener, 'utterance_boundary', now=105.4, step=15, original='')
        self.assertEqual(shown, [])
        self.assertNotIn('audience_01', policy.pending_doubt)

    def test_a_held_approval_no_longer_needs_the_very_next_capture(self):
        policy, listener = StrongReactions(), member(1, valence=.30)
        approval = dict(scored_verdict='approval', argument_relation='grounded', avg_confidence=.90)
        _, shown = self.apply(policy, listener, 'speech_point_approval', metrics=approval, position='during_speech',
                              original='RX_11.approving_nod')
        self.assertEqual(shown, [])  # the nod waits for the end of the point
        _, shown = self.apply(policy, listener, 'utterance_boundary', now=102.8, step=14, original='')
        self.assertEqual(shown[0][:3], ('audience_01', 'Body', AGREE))

    def test_the_room_answers_a_doubt_together(self):
        policy = StrongReactions()
        lead = member(1, valence=-.25)
        others = (member(2, valence=-.20), member(3, valence=-.05, bias=.55), member(4, valence=.0),
                  member(5, valence=.02), member(6, valence=.30))
        _, shown = self.apply(policy, lead, 'critical_content', others=others,
                              metrics=dict(DOUBT, argument_relation='unsupported'))
        self.assertEqual([item[1:3] for item in shown], [
            ('Body', SKEPTICAL), ('Face', SCOWL), ('Body', HESITANT),
            ('Face', SIDELONG_DOUBT), ('Face', PEER_SCRUTINY)])
        self.assertNotIn('audience_06', [item[0] for item in shown])  # a listener who is convinced does not frown
        offsets = [item[3] for item in shown]
        self.assertEqual(offsets, sorted(offsets))
        self.assertLessEqual(offsets[-1], .9)

    def test_the_slow_head_shake_stays_the_only_body(self):
        policy = StrongReactions()
        lead = member(1, valence=-.50)
        others = (member(2, valence=-.20), member(3, valence=-.05), member(4, valence=.0))
        rebuttal = dict(scored_verdict='doubt', critical_issue=True, argument_strength=-.50, avg_confidence=.90)
        _, shown = self.apply(policy, lead, 'critical_content', others=others, metrics=rebuttal)
        self.assertEqual([item[2] for item in shown if item[1] == 'Body'], [SLOW_SHAKE])
        self.assertGreaterEqual(sum(item[1] == 'Face' for item in shown), 2)

    def test_the_room_answers_an_approval_together(self):
        policy = StrongReactions()
        lead = member(1, valence=.30)
        others = (member(2, valence=.20, clarity=.2), member(3, valence=.10), member(4, valence=.05),
                  member(5, valence=-.30), member(6, valence=.0))
        approval = dict(scored_verdict='approval', argument_relation='grounded', avg_confidence=.90)
        _, shown = self.apply(policy, lead, 'speech_point_approval', others=others, metrics=approval,
                              original='RX_11.approving_nod')
        self.assertEqual(shown[0][1:3], ('Body', AGREE))
        self.assertIn(('Body', MILD_APPROVAL), [item[1:3] for item in shown])
        self.assertEqual(sum(item[2] == PEER_SMILE for item in shown), 2)
        self.assertNotIn('audience_05', [item[0] for item in shown])

    def test_fidgets_wait_while_the_room_answers_a_verdict(self):
        policy, lead, bored = StrongReactions(), member(1, valence=-.25), member(2)
        self.apply(policy, lead, 'critical_content', metrics=dict(DOUBT, argument_relation='unsupported'))
        decision, shown = self.apply(policy, bored, 'sustained_low_engagement_fidget', now=101., step=13,
                                     original='DX_01.watch_check', position='during_speech')
        self.assertEqual(shown, [])
        self.assertEqual(decision.no_op_reason, 'verdict_focus')
        self.assertEqual((bored.action, bored.action_until), ('', 0.))
        _, shown = self.apply(policy, bored, 'sustained_low_engagement_fidget', now=104.2, step=15,
                              original='DX_01.watch_check', position='during_speech')
        self.assertEqual([item[2] for item in shown], ['DX_01.watch_check'])


    def test_a_held_doubt_plays_when_the_speaker_moves_to_the_next_slide(self):
        policy, listener = StrongReactions(), member(1, valence=-.22)
        self.apply(policy, listener, 'critical_content', metrics=DOUBT, position='during_speech')
        _, shown = self.apply(policy, listener, 'during_speech', now=101.2, step=13, original='',
                              position='during_speech', slide=4)
        self.assertEqual(shown[0][:3], ('audience_01', 'Body', SKEPTICAL))

    def test_an_ordinary_approval_is_answered_by_the_room(self):
        policy = StrongReactions()
        lead = member(1, valence=.10)
        others = (member(2, valence=.12), member(3, valence=.05), member(4, valence=.02), member(5, valence=-.30))
        _, shown = self.apply(policy, lead, 'speech_point_approval', others=others, original='RX_11.approving_nod',
                              metrics=dict(scored_verdict='approval', avg_confidence=.90))
        self.assertEqual(shown[0][:3], ('audience_01', 'Body', 'RX_11.approving_nod'))
        echoed = {item[0] for item in shown[1:]}
        self.assertGreaterEqual(len(echoed), 2)
        self.assertNotIn('audience_05', echoed)  # a listener who doubts does not smile along

    def test_mood_looks_not_tied_to_a_sentence_are_spread_out(self):
        policy = StrongReactions()
        shown = [self.apply(policy, member(slot, valence=-.4), 'during_speech', now=100. + .3 * slot, step=12 + slot,
                            original='EM_05.cold_monitoring', position='during_speech')[1] for slot in range(1, 6)]
        self.assertEqual(sum(bool(item) for item in shown), 2)
        later = self.apply(policy, member(6, valence=-.4), 'during_speech', now=121., step=30,
                           original='EM_05.cold_monitoring', position='during_speech')[1]
        self.assertTrue(later)
        sentence = self.apply(policy, member(7, valence=-.4), 'critical_content', now=121.2, step=31,
                              original='EM_05.skeptical_monitoring', metrics=DOUBT)[1]
        self.assertTrue(sentence)  # a look answering the sentence just heard is never held back


class ListenerSpreadTests(unittest.TestCase):
    def test_lenient_listeners_soften_a_negative_verdict_and_impressions_fade(self):
        from odi.EVC import pipeline, reaction_scheduler, state_engine
        from study_appraisal import install_study_appraisal
        install_study_appraisal(pipeline, reaction_scheduler, state_engine, enabled=True)
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        base = initialize_audiences(SmartStartOptions(presentation_title='Spread', audience_count=10), 18)[0]
        zero = AudienceState(E=0., V=0., C=0.)

        def after(bias, valence, seconds=2.5, state=zero):
            listener = base.model_copy(update={'state': state, 'profile': base.profile.model_copy(
                update={'critical_bias': bias})})
            return update_audience_state(listener, zero, .5, .5, study_population=True,
                                         speech_duration_s=seconds, content_valence=valence)[0].V

        lenient, reference, strict = after(.22, -.60), after(.34, -.60), after(.62, -.60)
        self.assertLess(strict, reference)
        self.assertGreater(lenient, reference + .05)
        self.assertAlmostEqual(after(.22, .60), after(.22, .60))  # approval is unchanged by this
        faded = after(.50, 0., seconds=30., state=AudienceState(E=0., V=-.5, C=0.))
        self.assertAlmostEqual(faded, -.25)


class EvaluatorTimeoutTests(unittest.TestCase):
    def test_a_timeout_is_short_and_queued_captures_skip_the_service(self):
        import jev_provider
        from odi.EVC.evaluation import EvaluationProviderError

        class Client:
            calls = []

            def post(self, *args, timeout, **kwargs):
                self.calls.append(timeout)
                raise httpx.ReadTimeout('slow')

        client = Client()
        payload = {'latest_speech': '이 방법은 기존 방법보다 정확도가 두 배 높습니다.', 'recent_segment_notes': [],
                   'speech_metrics': {'avg_confidence': .9, 'word_count': 7}, 'current_slide': None,
                   'utterance_position': 'utterance_boundary'}
        judge = jev_provider.JevEvaluation(client, 'key', 'model')
        with self.assertRaises(EvaluationProviderError):
            judge.evaluate(payload)
        self.assertEqual(client.calls, [jev_provider.LIVE_TIMEOUT_S])
        self.assertLessEqual(jev_provider.LIVE_TIMEOUT_S, 2.0)
        with self.assertRaises(EvaluationProviderError):  # the backend's retry and the queued captures
            jev_provider.JevEvaluation(client, 'key', 'model').evaluate(payload)
        self.assertEqual(len(client.calls), 1)
        client.rehear_skip_until = time.monotonic() - .01
        with self.assertRaises(EvaluationProviderError):
            jev_provider.JevEvaluation(client, 'key', 'model').evaluate(payload)
        self.assertEqual(len(client.calls), 2)


class ScoreVerdictTests(unittest.TestCase):
    def verdict(self, *, cer=None, support=None, message=None, tags='speech_point:understood', recognition=.92):
        import asyncio
        from unittest.mock import patch
        from odi.EVC import pipeline
        from odi.EVC.schema import SpeechMetrics
        from note_taking import install_recording_evidence

        metrics = SpeechMetrics(duration_s=2.0, word_count=8, speech_rate_wps=4, pause_count=0, pause_total_s=0,
            filler_count=0, repeated_word_count=0, avg_confidence=recognition, vocal_delivery_score=.5)
        scores = {'cer_validity': cer, 'supporting_material': support, 'central_message': message}
        content = NS(**{name: value for name, value in scores.items() if value is not None})

        async def evaluate(**kwargs):
            return NS(short_reason=tags, missing_inputs=[name for name, value in scores.items() if value is None],
                      confidence=.22, content=content), metrics, []

        with patch.object(pipeline, 'evaluate_presentation_segment', evaluate):
            install_recording_evidence(pipeline, use_scored_points=True)
            _, tagged, _ = asyncio.run(pipeline.evaluate_presentation_segment(
                stt_result=None, context=SegmentContext(client_time_s=50, utterance_position='during_speech')))
        return tagged.scored_verdict, tagged.argument_strength

    def test_two_weak_argument_scores_give_doubt_without_a_tag(self):
        # The judge's confidence was about .2 in every headset capture; it must not cancel the verdict.
        self.assertEqual(self.verdict(cer=-.31, support=-.40), ('doubt', -.40))
        self.assertEqual(self.verdict(cer=-.10, support=-.24), ('', None))
        self.assertEqual(self.verdict(cer=-.40), ('', None))  # one dimension stays an analytical look
        # Thin support alone is not doubt when the claim itself holds.
        self.assertEqual(self.verdict(cer=-.05, support=-.40), ('', None))
        self.assertEqual(self.verdict(cer=-.31, support=-.40, recognition=.70), ('', None))
        self.assertEqual(self.verdict(cer=-.31, support=-.40, tags='content_context:joined_captures'), ('', None))

    def test_the_recognition_gate_follows_a_poorly_recognised_speaker(self):
        import asyncio
        from unittest.mock import patch
        from odi.EVC import pipeline
        from odi.EVC.schema import SpeechMetrics
        from note_taking import install_recording_evidence

        current = {}

        async def evaluate(**kwargs):
            metrics = SpeechMetrics(duration_s=2.0, word_count=8, speech_rate_wps=4, pause_count=0, pause_total_s=0,
                filler_count=0, repeated_word_count=0, avg_confidence=current['recognition'], vocal_delivery_score=.5)
            return NS(short_reason='speech_point:understood', missing_inputs=['central_message'], confidence=.22,
                      content=NS(cer_validity=current['score'], supporting_material=current['score'])), metrics, []

        def verdict(recognition, score):
            current.update(recognition=recognition, score=score)
            _, tagged, _ = asyncio.run(pipeline.evaluate_presentation_segment(
                stt_result=None, context=SegmentContext(client_time_s=50, utterance_position='during_speech')))
            return tagged.scored_verdict

        with patch.object(pipeline, 'evaluate_presentation_segment', evaluate):
            install_recording_evidence(pipeline, use_scored_points=True)
            self.assertEqual(verdict(.66, -.40), '')  # unknown speaker: the usual .75 gate
            for _ in range(8):
                verdict(.68, .0)
            # Eight captures around .68: for this speaker a .66 capture is normal, not noise.
            self.assertEqual(verdict(.66, -.40), 'doubt')
            self.assertEqual(verdict(.58, -.40), '')  # never below the floor

    def test_a_clear_point_without_weakness_gives_an_ordinary_approval(self):
        self.assertEqual(self.verdict(cer=.05, support=.0, message=.30), ('approval', None))
        self.assertEqual(self.verdict(cer=.05, support=.0, message=.10), ('', None))
        # Thin support in one sentence is tolerated; a weak claim or very weak support is not.
        self.assertEqual(self.verdict(cer=.05, support=-.15, message=.30), ('approval', None))
        self.assertEqual(self.verdict(cer=.05, support=-.30, message=.30), ('', None))
        self.assertEqual(self.verdict(cer=-.12, support=.0, message=.30), ('', None))
        self.assertEqual(self.verdict(cer=.05, support=.0, message=.16), ('approval', None))
        self.assertEqual(self.verdict(cer=.05, support=.0, message=.30, recognition=.70), ('', None))


if __name__ == '__main__':
    unittest.main()
