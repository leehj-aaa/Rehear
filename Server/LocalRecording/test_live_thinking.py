import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class ThinkingPoseTests(unittest.TestCase):
    """An engaged listener who has not got it yet thinks it over (hand on the chin): thought, not a negative reaction."""

    def reactions(self, *, at=40.0, engagement=.45, clarity=-.25, valence=.10, clearer=0.0, quiet=False,
                  position='during_speech', **metric_changes):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        agents = initialize_audiences(SmartStartOptions(presentation_title='Thinking', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        for listener in scheduler.listeners.values():
            listener.agent.state = AudienceState(E=engagement, V=valence, C=clarity)
        values = dict(speech_point='', recording_cue='', understood_point=False, assessable_speech=False,
                      recording_intelligible=True, duration_s=2, word_count=7, hesitation_only=False,
                      semantic_confusion=False, separate_response=False, slide_attention=False,
                      slide_confusion='', speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                      repeated_word_count=0, avg_confidence=.82, vocal_delivery_score=.4)
        session_id = uuid4()
        found = []

        def run(step, time, context, metrics, delta, is_quiet=False):
            scheduler.publish(Evidence(step, delta, context, metrics, '', is_quiet=is_quiet))
            for tick in range(20):
                reply = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=time + tick * .12))
                if reply.study_decision and reply.study_decision.intended_trigger in (
                        'working_through_explanation', 'considering_key_point'):
                    found.append(reply)

        scheduler.last_time = 4
        run(1, 4, SegmentContext(client_time_s=4, utterance_position='during_speech'), SimpleNamespace(**values),
            AudienceState(E=0, V=0, C=0))
        self.assertEqual(found, [])  # inside the opening
        for listener in scheduler.listeners.values():
            listener.agent.state = AudienceState(E=engagement, V=valence, C=clarity)
        run(2, at, SegmentContext(client_time_s=at, utterance_position=position),
            SimpleNamespace(**{**values, **metric_changes}), AudienceState(E=0, V=0, C=clearer), quiet)
        return found

    def test_an_engaged_listener_who_has_not_got_it_yet_thinks_it_over(self):
        found = self.reactions()
        self.assertEqual(len(found), 1)                         # one listener at a time
        decision = found[0].study_decision
        self.assertEqual({command.selected_variation_id for command in found[0].commands}, {'CT_05.trying_to_understand'})
        self.assertEqual(decision.input_feature_code, 'listener_state')
        self.assertEqual(decision.selected_valence, 'neutral')  # thought, not a negative judgement

    def test_a_listener_who_has_not_followed_a_key_point_thinks_it_over_as_others_take_notes(self):
        # A listener who followed the point and has not judged it yet weighs it with a reserved-evaluation
        # posture instead (EM_09, test_reserved_evaluation). This rule keeps the ones still working it out.
        for cue in ('key_claim', 'key_evidence', 'result'):
            with self.subTest(cue=cue):
                found = self.reactions(clarity=-.45, speech_point='recording', recording_cue=cue)
                self.assertEqual(len(found), 1)
                decision = found[0].study_decision
                self.assertEqual(decision.intended_trigger, 'considering_key_point')
                self.assertEqual(decision.selected_valence, 'neutral')
                self.assertEqual({command.selected_variation_id for command in found[0].commands},
                                 {'EM_02.curious_head_tilt'})

    def test_it_needs_engagement_unclear_but_not_lost_and_no_objection(self):
        for label, change in (('follows fine', dict(clarity=.30)), ('has lost the thread', dict(clarity=-.80)),
                              ('not engaged', dict(engagement=-.40)), ('objects', dict(valence=-.45)),
                              ('what was said made it clearer', dict(clearer=.20)),
                              ('still the opening', dict(at=14.0)), ('nobody is speaking', dict(quiet=True)),
                              ('a pause', dict(position='silence_or_pause')),
                              ('a point being made', dict(speech_point='understood', understood_point=True)),
                              ('a confusing passage has its own reaction', dict(semantic_confusion=True))):
            with self.subTest(label=label):
                self.assertEqual(self.reactions(**change), [])

    def test_a_second_weak_claim_varies_the_critical_look(self):
        with patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        agents = initialize_audiences(SmartStartOptions(presentation_title='Weak support', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        listeners = list(scheduler.listeners.values())
        for step, (now, variation) in enumerate(((40, 'EM_05.skeptical_monitoring'),
                                                  (56, 'EM_05.cold_monitoring')), 1):
            listener = listeners[step - 1]
            listener.agent.state = AudienceState(E=.55, C=.45, V=-.25)
            scheduler.last_note_time = now - 1
            scheduler.last_publish_step = step
            listener.agent.profile = listener.agent.profile.model_copy(update={'critical_bias': .60})
            metrics = SimpleNamespace(critical_content=True, critical_issue=True,
                                      recording_cue='key_claim', recording_intelligible=True, assessable_speech=True)
            evidence = Evidence(step, AudienceState(E=0, C=0, V=0),
                                SegmentContext(client_time_s=now, utterance_position='utterance_boundary'), metrics, '')
            decision = SimpleNamespace(previous_state=listener.agent.state)
            _, commands, trace = scheduler._add_critical_appraisal(listener, evidence, now, (decision, [], SimpleNamespace()))

            self.assertEqual({command.selected_variation_id for command in commands}, {variation})
            self.assertEqual({command.layer for command in commands}, {'Body', 'Face', 'GazeHead'})
            self.assertTrue(any(command.action_id == 'face.questioning_brow' for command in commands))
            self.assertEqual(trace.selected_valence, 'critical')


if __name__ == '__main__':
    unittest.main()
