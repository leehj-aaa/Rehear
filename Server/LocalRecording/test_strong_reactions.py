from pathlib import Path
from types import SimpleNamespace as NS
from uuid import uuid4
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'Builds/ServerReview/sushisite/sushi-fast'))
from strong_reactions import (
    AGREE, CHUCKLE, DISAGREE, DISAPPOINTED, GRIN, HESITANT, IMPRESSED, INTERESTED,
    MILD_APPROVAL, NOTE_DOUBT, PEER_FROWN, PEER_SCRUTINY, PEER_SMILE, REALIZATION, RECOGNITION, SCOWL,
    SIDELONG_DOUBT, SKEPTICAL, TYPING_DOUBT, StrongReactions,
)
from odi.EVC.schema import AudienceState, SegmentContext, UnityCommand


def member(slot, *, valence=0., clarity=.3, action='', expressivity=.50, responsiveness=.55, critical_bias=.50):
    return NS(agent=NS(agent_id=f"audience_{slot:02d}", state=AudienceState(E=.32, V=valence, C=clarity), cooldowns={},
                       profile=NS(critical_bias=critical_bias, expressivity=expressivity, responsiveness=responsiveness)),
              action=action, action_until=160. if action else 0., next_at=1.)


class StrongReactionTests(unittest.TestCase):
    def apply(self, policy, listener, trigger, *, metrics=None, now=100., step=12, others=(),
              position='utterance_boundary', valence='', original=True, slide=3, with_face=False, capture_age=.4):
        decision = NS(no_op_reason='quiet')
        command = UnityCommand(agent_id=listener.agent.agent_id, start_time=now, layer='Body',
            action_id='body.review', selected_behavior_id='EM_09', selected_variation_id='EM_09.still_scrutiny',
            sync_group=uuid4(), priority=55, duration=4., intensity=.9, blend_mode='override')
        original = [command] if original else []
        if with_face:
            original.append(command.model_copy(update={'layer': 'Face', 'action_id': 'face.faint_smile',
                            'selected_behavior_id': 'FX_06', 'selected_variation_id': 'FX_06.faint_smile'}))
        trace = NS(intended_trigger=trigger, selected_valence=valence, mapping_rule_id=[], evidence_steps=[step])
        evidence = NS(step=step, is_quiet=False, metrics=metrics or NS(),
            context=SegmentContext(current_slide_index=slide, client_time_s=now-capture_age, utterance_position=position))
        scheduler = NS(listeners={m.agent.agent_id: m for m in (listener, *others)}, last_publish_step=step, last_evaluation_end=0.)
        _, commands, _ = policy.apply(scheduler, listener, evidence, now, (decision, original, trace),
                                     (listener.action, listener.action_until))
        return [(c.agent_id, c.layer, c.selected_variation_id, c.start_time) for c in commands]

    def test_disagreement_upgrades_one_actor_and_a_recording_peer_gets_only_a_scowl(self):
        primary, writer = member(1, valence=-.39), member(2, valence=-.16, action='ACT_09')
        result = self.apply(StrongReactions(), primary, 'logical_contradiction', others=(writer,))
        self.assertEqual([item[:3] for item in result], [('audience_01', 'Body', DISAGREE), ('audience_02', 'Face', SCOWL)])
        self.assertEqual((writer.action, writer.action_until), ('ACT_09', 160.))
        result = self.apply(StrongReactions(), writer, 'utterance_boundary', original=False,
                            metrics=NS(critical_issue=True, avg_confidence=.90))
        self.assertEqual([item[:3] for item in result], [('audience_02', 'Body', NOTE_DOUBT)])
        self.assertEqual(writer.action, 'ACT_09')

    def test_typing_doubt_keeps_the_recording_context(self):
        listener = member(1, valence=-.28, action='ACT_01')
        result = self.apply(StrongReactions(), listener, 'critical_content', original=False,
                            metrics=NS(scored_verdict='doubt', argument_relation='unsupported', avg_confidence=.90))
        self.assertEqual(result[0][1:3], ('Body', TYPING_DOUBT))
        self.assertEqual(listener.action, 'ACT_01')

    def test_a_listener_already_recording_can_echo_a_grounded_doubt(self):
        metrics = NS(scored_verdict='doubt', argument_relation='unsupported', avg_confidence=.90)
        for action, variant in (('ACT_09', NOTE_DOUBT), ('ACT_01', TYPING_DOUBT)):
            with self.subTest(action=action):
                reviewer = member(1, valence=-.28)
                recorder = member(2, valence=-.08, action=action)
                recorder.agent.cooldowns[action] = 98.
                shown = self.apply(StrongReactions(), reviewer, 'critical_content', others=(recorder,), metrics=metrics)
                self.assertIn((recorder.agent.agent_id, 'Body', variant, 100.45), shown)
                self.assertEqual((recorder.action, recorder.action_until), (action, 160.))

    def test_secondary_reactions_distinguish_tentative_support_from_positive_interest(self):
        for relation, cue, valence, expected in (('limited', 'key_evidence', .17, HESITANT),
                                                ('', 'key_evidence', .05, INTERESTED),
                                                ('', 'method_detail', .05, INTERESTED)):
            listener = member(1, valence=valence)
            result = self.apply(StrongReactions(), listener, 'considering_key_point',
                                metrics=NS(understood_point=True, recording_cue=cue,
                                           argument_relation=relation, avg_confidence=.90))
            self.assertEqual(result[0][1:3], ('Body', expected))
            delayed = self.apply(StrongReactions(), member(1, valence=valence), 'considering_key_point',
                                 metrics=NS(understood_point=True, recording_cue=cue,
                                            argument_relation=relation, avg_confidence=.90), capture_age=1.8)
            self.assertFalse(any(item[2] == expected for item in delayed))

    def test_failed_followup_uses_disappointment_once_in_ninety_seconds(self):
        policy = StrongReactions()
        metrics = NS(scored_verdict='doubt', argument_relation='unsupported', argument_strength=-.40, avg_confidence=.91)
        shown = self.apply(policy, member(1, valence=-.38), 'support_followup_doubted', metrics=metrics)
        self.assertEqual(shown[0][2], DISAPPOINTED)
        shown = self.apply(policy, member(2, valence=-.38), 'support_followup_doubted', metrics=metrics, now=120., step=13)
        self.assertNotEqual(shown[0][2], DISAPPOINTED)

    def test_an_explicitly_unresolved_followup_can_show_disappointment(self):
        metrics = NS(challenge_followup_anchor='same-evidence', avg_confidence=.80)
        shown = self.apply(StrongReactions(), member(1, valence=-.25), 'support_followup_doubted', metrics=metrics)
        self.assertEqual(shown[0][2], DISAPPOINTED)

    def test_peers_can_use_each_new_expression_with_its_own_valence(self):
        for negative, expected in ((True, SIDELONG_DOUBT), (False, IMPRESSED)):
            peer = member(2, valence=-.02 if negative else .20)
            scheduler = NS(last_publish_step=13, listeners={peer.agent.agent_id: peer})
            echo = StrongReactions().room_echo(scheduler, 100., [], negative=negative, body=False)
            self.assertEqual([command.selected_variation_id for command in echo], [expected])

    def test_room_echo_gives_supporters_a_nod_and_positive_faces_with_individual_timing(self):
        nodding = member(1, valence=.25, critical_bias=.40, responsiveness=.73)
        expressive = member(2, valence=.20, expressivity=.68, responsiveness=.66)
        reserved = member(3, valence=.06, expressivity=.31, critical_bias=.67)
        opposed = member(4, valence=-.25, responsiveness=.74)
        scheduler = NS(listeners={m.agent.agent_id: m for m in (nodding, expressive, reserved, opposed)})

        echo = StrongReactions().room_echo(scheduler, 100., [], negative=False, latest_start=101.)

        self.assertEqual([(c.agent_id, c.layer, c.selected_variation_id) for c in echo], [
            (nodding.agent.agent_id, 'Body', MILD_APPROVAL),
            (expressive.agent.agent_id, 'Face', IMPRESSED),
            (reserved.agent.agent_id, 'Face', PEER_SMILE),
        ])
        self.assertEqual(echo[1].intensity, echo[2].intensity)
        self.assertTrue(echo[0].start_time < echo[1].start_time < echo[2].start_time <= 101.)

    def test_changing_playback_presets_does_not_change_room_echo_selection(self):
        scenarios = []
        for expressivity, responsiveness in ((.30, .40), (.70, .75)):
            peer = member(2, valence=.20, expressivity=expressivity, responsiveness=responsiveness)
            scheduler = NS(listeners={peer.agent.agent_id: peer})
            echo = StrongReactions().room_echo(scheduler, 100., [], negative=False, body=False)
            scenarios.append([(c.agent_id, c.selected_variation_id, c.start_time, c.intensity) for c in echo])
        self.assertEqual(scenarios[0], scenarios[1])
        self.assertEqual(scenarios[0][0][1], IMPRESSED)

    def test_skeptical_peers_keep_different_expressions_and_respect_the_deadline(self):
        skeptical = member(1, valence=-.18, critical_bias=.66, responsiveness=.70)
        uncertain = member(2, valence=-.02, critical_bias=.28, responsiveness=.52, action='ACT_09')
        scheduler = NS(listeners={m.agent.agent_id: m for m in (skeptical, uncertain)})

        echo = StrongReactions().room_echo(scheduler, 100., [], negative=True, body=False, latest_start=101.)
        self.assertEqual([c.selected_variation_id for c in echo], [SIDELONG_DOUBT, PEER_FROWN])
        self.assertEqual((uncertain.action, uncertain.action_until), ('ACT_09', 160.))

        echo = StrongReactions().room_echo(scheduler, 100., [], negative=True, body=False, latest_start=100.7)
        self.assertEqual([c.selected_variation_id for c in echo], [SIDELONG_DOUBT])

    def test_focused_assent_is_synchronized_with_the_same_listeners_nod(self):
        focused = member(1, valence=-.02, clarity=.04, critical_bias=.50, responsiveness=.72)
        smiling = member(2, valence=.12, expressivity=.35)
        scheduler = NS(listeners={m.agent.agent_id: m for m in (focused, smiling)})
        nod, brow, smile = StrongReactions().room_echo(scheduler, 100., [], negative=False)

        self.assertEqual(nod.selected_variation_id, MILD_APPROVAL)
        self.assertEqual((brow.action_id, brow.selected_variation_id), ('face.focused_assent', PEER_SCRUTINY))
        self.assertEqual((brow.agent_id, brow.start_time, brow.sync_group), (nod.agent_id, nod.start_time, nod.sync_group))
        self.assertLess(brow.priority, nod.priority)
        self.assertEqual(smile.selected_variation_id, PEER_SMILE)

        faces = StrongReactions().room_echo(scheduler, 100., [], negative=False, body=False)
        self.assertNotIn('face.focused_assent', [c.action_id for c in faces])

    def test_approval_can_repeat_a_nod_and_smile_without_interrupting_recording(self):
        lead = member(1, valence=.16, expressivity=.36)
        smiling = member(2, valence=.03, expressivity=.35, responsiveness=.69)
        nodding = member(3, valence=.30, critical_bias=.40, expressivity=.58, responsiveness=.72)
        typist = member(4, valence=.03, expressivity=.35, action='ACT_01')
        scheduler = NS(listeners={m.agent.agent_id: m for m in (lead, smiling, nodding, typist)})
        policy = StrongReactions()
        existing = [policy.command(lead, MILD_APPROVAL, 100.), policy.command(lead, PEER_SMILE, 100.)]

        echo = policy.room_echo(scheduler, 100., existing, negative=False)

        self.assertEqual([(c.agent_id, c.layer, c.selected_variation_id) for c in echo],
                         [(nodding.agent.agent_id, 'Body', MILD_APPROVAL),
                          (smiling.agent.agent_id, 'Face', PEER_SMILE),
                          (typist.agent.agent_id, 'Face', PEER_SMILE)])
        self.assertEqual((typist.action, typist.action_until), ('ACT_01', 160.))

    def test_skepticism_requires_a_doubt_at_boundary_and_alternates(self):
        p = StrongReactions()
        self.assertEqual(self.apply(p, member(1, valence=-.16), 'critical_content',
                                    metrics=NS(scored_verdict='doubt'))[0][2], 'EM_09.still_scrutiny')
        self.assertEqual(self.apply(p, member(2, valence=-.28), 'critical_content', position='during_speech',
                                    metrics=NS(scored_verdict='doubt'))[0][2], 'EM_09.still_scrutiny')
        self.assertEqual(self.apply(p, member(3, valence=-.24), 'critical_content',
                                    metrics=NS(scored_verdict='doubt', argument_relation='unsupported',
                                               avg_confidence=.90))[0][2], SKEPTICAL)
        self.assertEqual(self.apply(p, member(4, valence=-.25), 'critical_content',
                                    metrics=NS(scored_verdict='doubt'), now=107.)[0][2], 'EM_09.still_scrutiny')
        self.assertEqual(self.apply(p, member(3, valence=-.24), 'critical_content',
                                    metrics=NS(scored_verdict='doubt', argument_relation='unsupported',
                                               avg_confidence=.90), now=130.)[0][2], 'EM_09.still_scrutiny')

    def test_realization_requires_the_same_listener_to_resolve_recent_difficulty(self):
        p = StrongReactions()
        listener = member(1, clarity=-.21)
        self.apply(p, listener, 'semantic_confusion', now=94., step=10)
        listener.agent.state.C = .28
        metrics = NS(supported_point=True)
        self.assertEqual(self.apply(p, member(2), 'support_followup_acknowledged',
                                    metrics=metrics, valence='positive')[0][2], 'EM_09.still_scrutiny')
        self.assertEqual(self.apply(p, listener, 'support_followup_acknowledged', slide=4,
                                    metrics=metrics, valence='positive')[0][2], 'EM_09.still_scrutiny')
        self.assertEqual(self.apply(p, listener, 'support_followup_acknowledged',
                                    metrics=metrics, valence='positive')[0][2], REALIZATION)

    def test_bright_agreement_and_recognition_require_strong_approval(self):
        primary, typist = member(1, valence=.38), member(2, action='ACT_01')
        self.assertEqual(self.apply(StrongReactions(), primary, 'speech_point_approval',
                                    metrics=NS(supported_point=True))[0][2], 'EM_09.still_scrutiny')
        result = self.apply(StrongReactions(), primary, 'speech_point_approval',
                            metrics=NS(scored_verdict='approval', argument_relation='grounded',
                                       avg_confidence=.90), others=(typist,))
        self.assertEqual([item[:3] for item in result], [('audience_01', 'Body', AGREE), ('audience_02', 'Face', RECOGNITION)])

    def test_specific_design_concern_can_show_skepticism_but_not_rejection(self):
        reviewer, writer = member(1, valence=-.25), member(2, valence=-.16, action='ACT_09')
        metrics = NS(design_appraisal='specific_concern', avg_confidence=.88)
        result = self.apply(StrongReactions(), reviewer, 'critical_content', metrics=metrics,
                            position='during_speech', others=(writer,))
        self.assertEqual([item[:3] for item in result],
                         [('audience_01', 'Body', SKEPTICAL), ('audience_02', 'Face', SCOWL)])

    def test_complete_contradiction_can_show_strong_objection_while_speech_continues(self):
        from strong_reactions import SLOW_SHAKE

        metrics = NS(logical_contradiction=True, avg_confidence=.94)
        for score, expected in ((-.35, DISAGREE), (-.60, SLOW_SHAKE)):
            with self.subTest(score=score):
                result = self.apply(StrongReactions(), member(1, valence=score), 'logical_contradiction',
                                    position='during_speech', metrics=metrics)
                self.assertEqual(result[0][2], expected)

    def test_humor_uses_two_staggered_bodies_and_faces_and_respects_recording(self):
        p = StrongReactions()
        people = [member(i + 1, action='ACT_01' if i == 0 else '') for i in range(6)]
        options = dict(metrics=NS(deliberate_humor=True), others=people[1:], original=False)
        commands = self.apply(p, people[0], 'utterance_boundary', **options)
        bodies = [r for r in commands if r[2] == CHUCKLE]
        self.assertEqual(len(bodies), 2)
        self.assertAlmostEqual(bodies[1][3] - bodies[0][3], .42)
        self.assertEqual([(r[0], r[1]) for r in commands if r[2] == GRIN], [('audience_01', 'Face'), ('audience_04', 'Face')])
        self.assertEqual(self.apply(p, people[0], 'utterance_boundary', now=101., **options), [])

    def test_recognized_approval_waits_for_the_next_clear_boundary(self):
        p, listener = StrongReactions(), member(1, valence=.40)
        self.assertEqual(self.apply(p, listener, 'speech_point_approval', position='during_speech',
                                    metrics=NS(scored_verdict='approval', argument_relation='grounded',
                                               avg_confidence=.90), with_face=True),
                         [('audience_01', 'Face', 'FX_06.faint_smile', 100.)])
        # Moving to the next slide closes the point: the held agreement plays there instead of being lost.
        result = self.apply(p, listener, 'utterance_boundary', now=101., step=13, slide=4,
                            metrics=NS(understood_point=True), original=False)
        self.assertEqual([r[:3] for r in result], [('audience_01', 'Body', AGREE)])
        self.assertEqual(self.apply(p, listener, 'utterance_boundary', now=101.5, step=14,
                                    metrics=NS(understood_point=True), original=False), [])
