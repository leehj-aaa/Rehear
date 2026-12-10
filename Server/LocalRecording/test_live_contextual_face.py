import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class ContextualFaceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture'}):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

    def test_expressions_follow_their_evidence(self):
        from live_contextual_face import add_contextual_face
        from odi.EVC.schema import UnityCommand

        for expected, flags in (
            ('FX_05', {'recording_cue': 'key_evidence', 'critical_bias': .35}),
            ('FX_06', {'supported_point': True}),
            ('FX_07', {'comprehension_effort': True}),
            ('FX_08', {'comprehension_effort': True, 'critical_bias': .65}),
            ('FX_13', {'recording_cue': 'followed_explanation', 'understood_point': True, 'E': .22}),
            ('FX_05', {'recording_cue': 'followed_explanation', 'understood_point': True, 'E': .34, 'critical_bias': .35}),
            ('FX_08', {'recording_cue': 'key_claim'}),
            ('FX_08', {'recording_cue': 'result'}),
            ('FX_09', {'recording_cue': 'result'}),
            ('FX_11', {'argument_relation': 'unsupported'}),
        ):
            with self.subTest(expected=expected):
                listener, scheduler, evidence, result = self.fixture(**flags)
                if expected == 'FX_09':
                    result[1].append(UnityCommand(agent_id='audience_01', start_time=20.2, layer='Body',
                        action_id='body.note_taking', duration=6., sync_group=uuid4(), selected_behavior_id='ACT_09',
                        selected_variation_id='ACT_09.note_taking', priority=55, blend_mode='override', intensity=1.))
                _, commands, trace = add_contextual_face(scheduler, listener, evidence, 20.1, result)
                face = commands[-1]
                self.assertEqual((face.layer, face.selected_behavior_id), ('Face', expected))
                self.assertEqual(trace.evidence_steps, [1])
                if expected == 'FX_09':
                    self.assertEqual(face.sync_group, commands[0].sync_group)
                    self.assertEqual(face.start_time, commands[0].start_time)
                    self.assertGreater(face.priority, commands[0].priority)
                self.assertIs(add_contextual_face(scheduler, listener, evidence, 20.5, result), result)

    def test_no_fresh_content_signal_or_only_a_filler_produces_no_evaluation_face(self):
        from live_contextual_face import add_contextual_face

        for flags, when, quiet in (({}, 20.2, False), ({'recording_cue': 'key_claim'}, 23.4, False),
                                    ({'recording_cue': 'followed_explanation', 'understood_point': True, 'E': .22}, 22.2, False),
                                    ({'recording_cue': 'followed_explanation', 'E': .22}, 20.2, False),
                                    ({'hesitation_only': True, 'recording_cue': 'key_claim'}, 20.2, False),
                                    ({'recording_cue': 'key_claim'}, 20.2, True),
                                    ({'unfinished_preface': True, 'recording_cue': 'key_claim'}, 20.2, False)):
            with self.subTest(flags=flags, when=when, quiet=quiet):
                listener, scheduler, evidence, result = self.fixture(**flags)
                evidence.is_quiet = quiet
                self.assertIs(add_contextual_face(scheduler, listener, evidence, when, result), result)

    def test_the_listeners_own_state_decides_whether_the_look_fits(self):
        from live_contextual_face import add_contextual_face

        for label, expected, state, flags in (
            # the same supported point: a listener leaning against the talk does not smile
            ('assent, with the presenter', 'FX_06', dict(E=.2, V=.15, C=.3), {'supported_point': True}),
            ('assent, against the presenter', None, dict(E=.2, V=-.3, C=.3), {'supported_point': True}),
            # a mild weakness passes a listener who is won over; a contradiction does not
            ('mild doubt, sceptical', 'FX_11', dict(E=.2, V=-.1, C=.3), {'argument_relation': 'unsupported'}),
            ('mild doubt, won over', None, dict(E=.2, V=.4, C=.3), {'argument_relation': 'unsupported'}),
            ('contradiction, won over', 'FX_11', dict(E=.2, V=.4, C=.3), {'logical_contradiction': True}),
            # effort shows only on a listener who does not follow easily
            ('effort, following easily', None, dict(E=.2, V=0., C=.5), {'comprehension_effort': True}),
            # an engaged, following, undecided listener is absorbed by a result or a key point
            ('absorbed in a result', 'FX_13', dict(E=.5, V=.1, C=.3),
             {'recording_cue': 'result', 'critical_bias': .35}),
            ('absorbed, exacting but warming', 'FX_13', dict(E=.5, V=.2, C=.3), {'recording_cue': 'key_claim'}),
            ('exacting and unconvinced keeps the knit brow', 'FX_08', dict(E=.5, V=0., C=.3),
             {'recording_cue': 'key_claim'}),
            ('grounded key claim holds an engaged listener', 'FX_13', dict(E=.5, V=.1, C=.3),
             {'recording_cue': 'key_claim', 'argument_relation': 'grounded', 'critical_bias': .35}),
            ('grounded key claim, listener only half there', None, dict(E=.1, V=.1, C=.3),
             {'recording_cue': 'key_claim', 'argument_relation': 'grounded', 'critical_bias': .35}),
            ('result, listener drifting', None, dict(E=-.2, V=0., C=.3),
             {'recording_cue': 'result', 'critical_bias': .35}),
        ):
            with self.subTest(label=label):
                listener, scheduler, evidence, result = self.fixture(**state, **flags)
                reply = add_contextual_face(scheduler, listener, evidence, 20.1, result)
                if expected is None:
                    self.assertIs(reply, result)
                    # a listener who passes leaves the room's slot open for one whose state fits
                    self.assertEqual(scheduler.last_contextual_face, (0, float('-inf')))
                else:
                    self.assertEqual(reply[1][-1].selected_behavior_id, expected)

    def test_supported_point_can_prompt_assent_and_scrutiny(self):
        from live_contextual_face import add_contextual_face

        flags = dict(supported_point=True, recording_cue='key_evidence', argument_relation='grounded')
        listener, scheduler, evidence, result = self.fixture(critical_bias=.35, V=.15, **flags)
        first = add_contextual_face(scheduler, listener, evidence, 20.3, result)
        self.assertEqual(first[1][-1].selected_behavior_id, 'FX_06')

        reviewer, _, _, review_result = self.fixture(critical_bias=.62, V=.02, **flags)
        reviewer.agent.agent_id = 'audience_02'
        self.assertIs(add_contextual_face(scheduler, reviewer, evidence, 20.5, review_result), review_result)
        second = add_contextual_face(scheduler, reviewer, evidence, 20.9, review_result)
        self.assertEqual(second[1][-1].selected_behavior_id, 'FX_08')
        self.assertEqual(second[2].evidence_steps, [1])

        reviewer.agent.agent_id = 'audience_03'
        self.assertIs(add_contextual_face(scheduler, reviewer, evidence, 21.5, review_result), review_result)

    def test_recent_completed_point_can_still_receive_scrutiny(self):
        from live_contextual_face import add_contextual_face

        listener, scheduler, evidence, result = self.fixture(recording_cue='key_claim')
        reply = add_contextual_face(scheduler, listener, evidence, 22.8, result)
        self.assertEqual(reply[1][-1].selected_behavior_id, 'FX_08')

    def test_a_specific_doubt_can_show_a_sidelong_look_without_an_emphatic_objection(self):
        from live_contextual_face import add_contextual_face
        from strong_reactions import SIDELONG_DOUBT, StrongReactions

        listener, scheduler, evidence, result = self.fixture(V=-.12, scored_verdict='doubt',
                                                               argument_relation='unsupported')
        scheduler.strong_reactions = StrongReactions()
        _, commands, _ = add_contextual_face(scheduler, listener, evidence, 20.1, result)
        self.assertEqual([c.selected_variation_id for c in commands], [SIDELONG_DOUBT])

    def test_two_serious_looks_can_follow_a_method_explanation(self):
        from live_contextual_face import add_contextual_face

        flags = dict(proposal_review='implementation')
        listener, scheduler, evidence, first_result = self.fixture(E=.23, **flags)
        listener.action, listener.action_until = 'EM_09', 24.0
        first = add_contextual_face(scheduler, listener, evidence, 20.1, first_result)
        self.assertEqual(first[1][-1].selected_behavior_id, 'FX_08')

        peer, _, _, second_result = self.fixture(E=.26, **flags)
        peer.agent.agent_id = 'audience_02'
        second = add_contextual_face(scheduler, peer, evidence, 20.7, second_result)
        self.assertEqual(second[1][-1].selected_behavior_id, 'FX_13')

    @staticmethod
    def fixture(*, critical_bias=.55, E=.1, V=0., C=.2, **flags):
        listener = SimpleNamespace(action_until=0., agent=SimpleNamespace(agent_id='audience_01',
            state=SimpleNamespace(E=E, V=V, C=C), profile=SimpleNamespace(critical_bias=critical_bias)))
        scheduler = SimpleNamespace(last_publish_step=1, last_contextual_face=(0, float('-inf')),
            contextual_face_by_listener={})
        evidence = SimpleNamespace(is_quiet=False, step=1,
            context=SimpleNamespace(client_time_s=20., utterance_position='utterance_boundary'),
            metrics=SimpleNamespace(avg_confidence=.90, recording_intelligible=True, **flags))
        trace = SimpleNamespace(evidence_steps=[], mapping_rule_id=[])
        return listener, scheduler, evidence, (SimpleNamespace(no_op_reason='no_signal'), [], trace)
