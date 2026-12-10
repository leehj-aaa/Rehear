import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server

reserved = None     # live_reserved_evaluation; importable once the backend is on the path (setUpClass)


class ReservedEvaluationTests(unittest.TestCase):
    """EM_09: a listener who followed a key claim and has not judged it yet visibly weighs it."""

    @classmethod
    def setUpClass(cls):
        global reserved
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        import live_reserved_evaluation
        reserved = live_reserved_evaluation

    def reactions(self, *, at=40.0, engagement=.45, clarity=.45, valence=.05, quiet=False,
                  position='during_speech', speech_point='recording', recording_cue='key_claim',
                  laptops=None, critical_bias=None, completes_prior=False, prior_kind='', slide_text='',
                  expected_trigger=None, **metric_changes):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        agents = initialize_audiences(SmartStartOptions(presentation_title='Weighing', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        self.scheduler = scheduler

        def set_states():
            for listener in scheduler.listeners.values():
                listener.agent.state = AudienceState(E=engagement, V=valence, C=clarity)
                if laptops is not None:
                    listener.agent.profile = listener.agent.profile.model_copy(update={'has_laptop': laptops})
                if critical_bias is not None:
                    listener.agent.profile = listener.agent.profile.model_copy(update={'critical_bias': critical_bias})

        values = dict(speech_point='', recording_cue='', understood_point=False, assessable_speech=False,
                      recording_intelligible=True, duration_s=2, word_count=7, hesitation_only=False,
                      semantic_confusion=False, separate_response=False, slide_attention=False,
                      slide_confusion='', speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                      repeated_word_count=0, avg_confidence=.82, vocal_delivery_score=.4, critical_content=False)
        session_id = uuid4()
        found = []
        self.scheduled_replies = []

        def run(step, time, context, metrics, is_quiet=False):
            scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0), context, metrics, slide_text, is_quiet=is_quiet))
            for tick in range(24):
                reply = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=time + tick * .12))
                if reply.commands:
                    self.scheduled_replies.append(reply)
                if reply.study_decision and reply.study_decision.intended_trigger == (expected_trigger or reserved.TRIGGER):
                    found.append(reply)

        scheduler.last_time = 4
        set_states()
        run(1, 4, SegmentContext(client_time_s=4, utterance_position='during_speech'), SimpleNamespace(**values))
        self.assertEqual(found, [])     # nothing to weigh yet
        set_states()
        if completes_prior:
            prior_at = at - (4.1 if prior_kind else 2.2)
            run(2, prior_at, SegmentContext(client_time_s=prior_at, utterance_position=position),
                SimpleNamespace(**{**values, 'speech_point': 'recording', 'recording_cue': 'key_claim',
                                   'proposal_review': prior_kind}))
        run(3 if completes_prior else 2, at, SegmentContext(client_time_s=at, utterance_position=position),
            SimpleNamespace(**{**values, 'speech_point': speech_point, 'recording_cue': recording_cue,
                               **metric_changes}), quiet)
        return found

    @staticmethod
    def names(found):
        return [command.selected_variation_id.split('.', 1)[1] for reply in found for command in reply.commands
                if command.layer == 'Body']

    def test_a_followed_key_claim_is_weighed_with_a_neutral_evaluative_posture(self):
        for cue in ('key_claim', 'key_evidence', 'result'):
            with self.subTest(cue=cue):
                found = self.reactions(recording_cue=cue)
                self.assertTrue(1 <= len(found) <= reserved.LISTENERS_PER_POINT)
                for reply in found:
                    command, expression, gaze = reply.commands
                    decision = reply.study_decision
                    self.assertEqual(command.selected_behavior_id, 'EM_09')
                    self.assertEqual(command.layer, 'Body')
                    name = command.selected_variation_id.split('.', 1)[1]
                    self.assertEqual(command.action_id, 'body.' + name)
                    self.assertAlmostEqual(command.duration, reserved.CLIP_SECONDS[name])
                    self.assertEqual(decision.input_feature_code, 'speech_point')
                    self.assertEqual(decision.selected_valence, 'neutral')      # weighing, not a verdict
                    self.assertEqual(expression.layer, 'Face')
                    self.assertEqual(gaze.layer, 'GazeHead')
                    self.assertEqual(gaze.action_id, 'gaze_head.appraisal_presenter_eye_contact')
                    self.assertEqual(gaze.agent_id, expression.agent_id)
                    self.assertEqual(gaze.start_time, expression.start_time)
                    self.assertEqual(decision.mapping_rule_id,
                                     [command.selected_variation_id, expression.action_id, gaze.action_id])
                    self.assertEqual(decision.trigger_threshold['reserved_valence_high'], .34)

    def test_short_transcript_can_land_as_a_completed_claim(self):
        self.assertTrue(self.reactions(word_count=2, understood_point=True, assessable_speech=True))
        self.assertFalse(self.reactions(word_count=2, understood_point=False, assessable_speech=False))

    def test_understood_design_rationale_can_prompt_review_during_the_introduction(self):
        found = self.reactions(at=10, critical_bias=.65, proposal_review='rationale', understood_point=True)
        face, = [c for r in found for c in r.commands if c.action_id == 'face.proposal_rationale']
        self.assertEqual(face.action_id, 'face.proposal_rationale')
        self.assertLess(face.start_time - 10, 1.0)
        self.assertFalse(self.reactions(at=10, critical_bias=.65, understood_point=False))

    def test_scored_key_evidence_has_an_early_verdict_and_a_second_listener(self):
        for score, trigger in (('approval', 'speech_point_approval'), ('doubt', 'critical_content')):
            with self.subTest(score=score):
                replies = self.reactions(scored_verdict=score, expected_trigger=trigger, valence=0.,
                                         critical_bias=.44 if score == 'approval' else .61,
                                         understood_point=True, recording_cue='key_evidence')
                reply, = replies
                body, *peer = [cmd for cmd in reply.commands if cmd.layer == 'Body']
                # Other listeners may echo the verdict with their faces; the lead keeps one expression.
                face, = [cmd for cmd in reply.commands if cmd.layer == 'Face' and cmd.agent_id == body.agent_id]
                self.assertEqual(body.agent_id, face.agent_id)
                self.assertLess(face.start_time, body.start_time)
                self.assertEqual(len(peer), 1)
                self.assertNotEqual(body.agent_id, peer[0].agent_id)
                self.assertTrue(.4 <= peer[0].start_time - face.start_time <= .8)
                if score == 'approval':
                    self.assertEqual(body.selected_variation_id, 'RX_11.approving_nod')
                    self.assertEqual(peer[0].selected_variation_id, 'RX_12.slide_to_speaker_nod')

    def test_scored_verdict_preserves_missing_and_unsettled_grounds(self):
        from live_appraisal import scored_verdict

        tags = {'relation': '', 'basis': '', 'cue': 'key_claim', 'supported': False}
        self.assertEqual(scored_verdict(None, None, **tags), '')
        self.assertEqual(scored_verdict(None, -.38, **tags), '')
        self.assertEqual(scored_verdict(.16, -.09, **tags), '')
        self.assertEqual(scored_verdict(.16, .19, **tags), 'approval')
        self.assertEqual(scored_verdict(.05, -.31, **tags), 'doubt')
        self.assertEqual(scored_verdict(None, None, **{**tags, 'relation': 'grounded'}), 'approval')
        self.assertEqual(scored_verdict(0, 0, **{**tags, 'supported': True}), 'approval')
        self.assertEqual(scored_verdict(0, -.09, **{**tags, 'supported': True}), '')
        self.assertEqual(scored_verdict(None, None, **{**tags, 'relation': 'unsupported'}), 'doubt')
        self.assertEqual(scored_verdict(None, None, **{**tags, 'relation': 'limited'}), '')
        self.assertEqual(scored_verdict(None, None, **{**tags, 'basis': 'open_grounds'}), '')

    def test_a_supported_result_can_prompt_both_approval_and_serious_focus(self):
        reply, = self.reactions(scored_verdict='approval', expected_trigger='speech_point_approval',
                                critical_bias=.61, supported_point=True, understood_point=True,
                                recording_cue='result', laptops=True)
        body, = [command for command in reply.commands if command.layer == 'Body']
        focus, = [command for command in reply.commands if command.action_id == 'face.concentrated_review']
        self.assertEqual(body.selected_variation_id, 'RX_11.approving_nod')
        self.assertNotEqual(body.agent_id, focus.agent_id)
        self.assertLess(focus.start_time - body.start_time, .6)
        self.assertTrue(any(command.action_id == reserved.APPRAISAL_EYE_CONTACT and command.agent_id == focus.agent_id
                            for command in reply.commands))
        writing = [command for item in self.scheduled_replies for command in item.commands
                   if command.selected_variation_id == 'ACT_01.laptoptyping' and command.layer == 'Body']
        self.assertEqual(len(writing), 1)
        self.assertNotIn(writing[0].agent_id, (body.agent_id, focus.agent_id))

    def test_a_fresh_pace_recheck_can_use_a_visible_tilt_without_adding_another_reaction(self):
        from odi.EVC.schema import AudienceState, SegmentContext, UnityCommand

        self.reactions(speech_point='', recording_cue='')
        scheduler = self.scheduler
        first, second = list(scheduler.listeners.values())[:2]
        for listener in (first, second):
            listener.agent.state = AudienceState(E=.22, V=.02, C=.06)

        def recheck(listener, step, now, capture_age=.50):
            scheduler.last_publish_step = step
            evidence = SimpleNamespace(step=step, is_quiet=False, metrics=SimpleNamespace(),
                context=SegmentContext(client_time_s=now - capture_age, utterance_position='during_speech'))
            original = UnityCommand(agent_id=listener.agent.agent_id, start_time=now, layer='Body',
                action_id='body.head_tilt_recheck', duration=2.3, sync_group=uuid4(), selected_behavior_id='CT_05',
                selected_variation_id='CT_05.head_tilt_recheck', priority=50, intensity=.96, blend_mode='override')
            decision = SimpleNamespace(core_behavior=None)
            trace = SimpleNamespace(intended_trigger='sustained_fast_speech', mapping_rule_id=[])
            _, commands, _ = scheduler._apply_authored_appraisal(listener, evidence, now, (decision, [original], trace))
            self.assertEqual(len(commands), 1)
            self.assertLessEqual(commands[0].start_time, now + .12)
            return commands[0].selected_variation_id

        self.assertEqual(recheck(first, 8, 60.), 'RX_15.puzzled_tilt')
        self.assertEqual(recheck(second, 9, 70.), 'CT_05.head_tilt_recheck')
        self.assertEqual(recheck(second, 10, 75., capture_age=1.6), 'CT_05.head_tilt_recheck')
        self.assertEqual(recheck(second, 11, 80.), 'RX_28.not_sure_wobble')

    def test_analytical_listener_weighs_well_supported_key_evidence(self):
        found = self.reactions(recording_cue='key_evidence', argument_strength=.60,
                               argument_relation='grounded', understood_point=True)
        self.assertTrue(found)
        for reply in found:
            actor = self.scheduler.listeners[reply.commands[0].agent_id].agent
            self.assertGreaterEqual(actor.profile.critical_bias, .40)
            self.assertEqual(reply.study_decision.selected_valence, 'neutral')

    def test_concrete_proposal_gets_a_visible_review_without_a_negative_verdict(self):
        found = self.reactions(proposal_review='implementation', speech_point='', recording_cue='')
        marked = [reply for reply in found if reply.study_decision.input_feature_code == 'proposal_review']
        self.assertEqual(len(marked), 1)
        reply = marked[0]
        self.assertEqual([command.layer for command in reply.commands], ['Body', 'Face', 'GazeHead'])
        self.assertEqual(reply.commands[1].action_id, 'face.proposal_scrutiny')
        self.assertEqual(len({command.sync_group for command in reply.commands}), 1)
        self.assertEqual(reply.study_decision.selected_valence, 'neutral')
        actor = self.scheduler.listeners[reply.commands[0].agent_id].agent
        self.assertGreaterEqual(actor.profile.critical_bias, reserved.ANALYTICAL_BIAS_MIN)
        self.assertEqual(self.reactions(proposal_review='implementation', speech_point='', recording_cue='',
                                        quiet=True), [])

    def test_analytical_listeners_show_more_distance_on_an_open_proposal(self):
        found = self.reactions(proposal_review='rationale', speech_point='', recording_cue='', critical_bias=.60)
        reviewed = []
        for reply in found:
            for command in reply.commands:
                actor = self.scheduler.listeners[command.agent_id].agent
                if command.layer == 'Body' and actor.profile.critical_bias >= reserved.SCRUTINY_BIAS_MIN:
                    reviewed.append(command.selected_variation_id.split('.', 1)[1])
                    self.assertEqual(reply.study_decision.selected_valence, 'neutral')
        self.assertTrue(reviewed)
        self.assertTrue(set(reviewed) <= set(reserved.DISTANCING), reviewed)

    def test_focused_review_uses_still_scrutiny_and_a_serious_expression(self):
        for engagement, expected in ((.45, 'face.concentrated_review'), (.05, 'face.proposal_scrutiny')):
            with self.subTest(engagement=engagement):
                found = self.reactions(engagement=engagement, critical_bias=.65, proposal_review='implementation',
                                       speech_point='', recording_cue='')
                review, = [reply for reply in found if reply.study_decision.input_feature_code == 'proposal_review']
                self.assertEqual(review.commands[1].action_id, expected)
                self.assertEqual(review.commands[-1].action_id, reserved.APPRAISAL_EYE_CONTACT)
                if engagement == .45:
                    self.assertEqual(review.commands[0].selected_variation_id, 'EM_09.still_scrutiny')
                self.assertEqual(review.study_decision.selected_valence, 'neutral')

    def test_an_understood_but_unsettled_claim_gets_a_gaze_and_evaluative_expression(self):
        found = self.reactions(critical_bias=.53, understood_point=True, slide_text='Comparison of A and B')
        review, = [reply for reply in found if reply.study_decision.input_feature_code == 'evidence_review']
        self.assertEqual([(c.layer, c.action_id) for c in review.commands[1:]],
                         [('Face', 'face.concentrated_review'), ('GazeHead', reserved.APPRAISAL_EYE_CONTACT)])
        self.assertGreaterEqual(review.commands[1].duration, 3.5)
        self.assertEqual(review.study_decision.selected_valence, 'neutral')
        folded = 'EM_09.folded_arms_review'
        self.assertEqual(review.commands[0].selected_variation_id, folded)
        self.assertAlmostEqual(review.commands[0].duration, 7.2)
        self.assertEqual(sum(c.layer == 'Body' and c.selected_variation_id == folded
                             for reply in found for c in reply.commands), 1)
        grounded = self.reactions(critical_bias=.60, understood_point=True, supported_point=True,
                                  argument_strength=.65, argument_relation='grounded', slide_text='Comparison of A and B')
        self.assertTrue(all(reply.study_decision.input_feature_code != 'evidence_review' for reply in grounded))
        for changes in ({'quiet': True}, {'understood_point': False}, {'engagement': -.45}):
            metrics = {'critical_bias': .65, 'understood_point': True, 'basis_review': 'comparison_design'}
            found = self.reactions(**(metrics | changes))
            self.assertNotIn('folded_arms_review', self.names(found))

    def test_matching_support_releases_the_same_listener_during_a_slide_review(self):
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SpeechMetrics

        anchor = 'earlier-claim'
        found = self.reactions(critical_bias=.65, understood_point=True, proposal_review='rationale',
                               slide_evidence_review=True, critical_speech_anchor=anchor, slide_text='Comparison of A and B')
        first = next(reply for reply in found if reply.commands[0].selected_variation_id == 'RX_03.slide_crosscheck')
        actor = first.commands[0].agent_id
        self.assertEqual([command.layer for command in first.commands], ['Body', 'Face'])
        self.assertEqual(first.commands[1].duration, 4.8)
        speech = SpeechMetrics(duration_s=2, word_count=7, avg_confidence=.95, speech_rate_wps=3.0,
                               vocal_delivery_score=.5, pause_count=0, pause_total_s=0,
                               filler_count=0, repeated_word_count=0)
        session = uuid4()
        for step, at, support in ((3, 43.0, 'unrelated'), (4, 45.0, anchor)):
            context = SegmentContext(client_time_s=at, utterance_position='utterance_boundary')
            updated = SimpleNamespace(recording_intelligible=True, understood_point=True,
                                      support_followup_anchor=support, **speech.model_dump())
            self.scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0), context, updated, 'Comparison of A and B'))
            responses = [self.scheduler.tick(session, ReactionRequest(request_id=uuid4(), client_time_s=at + tick * .12))
                         for tick in range(15)]
            followups = [reply for reply in responses if reply.study_decision and
                         reply.study_decision.intended_trigger == 'support_followup_acknowledged']
            if step == 3:
                self.assertFalse(followups)
                continue
            followup, = followups
            self.assertEqual(followup.study_decision.evidence_steps, [2, 4])
            self.assertTrue(all(command.agent_id == actor for command in followup.commands))
            self.assertEqual([command.action_id for command in followup.commands],
                             ['body.tension_release', 'face.review_release', reserved.APPRAISAL_EYE_CONTACT])

    def test_new_weak_support_can_change_the_same_reviewers_verdict(self):
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SpeechMetrics

        anchor = 'claim-being-weighed'
        heard = self.reactions(critical_bias=.65, understood_point=True, proposal_review='implementation',
                               critical_speech_anchor=anchor)
        reviewer = next(reply for reply in heard if reply.study_decision.input_feature_code == 'proposal_review')
        speech = SpeechMetrics(duration_s=2, word_count=7, avg_confidence=.95, speech_rate_wps=3.0,
                               vocal_delivery_score=.5, pause_count=0, pause_total_s=0,
                               filler_count=0, repeated_word_count=0)
        evidence = Evidence(3, AudienceState(E=0, V=0, C=0), SegmentContext(client_time_s=44,
                            utterance_position='utterance_boundary'), SimpleNamespace(recording_intelligible=True,
                            understood_point=True, challenge_followup_anchor=anchor, **speech.model_dump()), '')
        self.scheduler.publish(evidence)
        session = uuid4()
        replies = [self.scheduler.tick(session, ReactionRequest(request_id=uuid4(), client_time_s=44 + tick * .12))
                   for tick in range(15)]
        result, = [reply for reply in replies if reply.study_decision and
                   reply.study_decision.intended_trigger == 'support_followup_doubted']
        body, face = result.commands
        self.assertEqual(result.study_decision.evidence_steps, [2, 3])
        self.assertEqual(body.agent_id, reviewer.commands[0].agent_id)
        self.assertEqual(body.selected_variation_id, 'RX_06.small_head_shake')
        self.assertEqual(face.action_id, 'face.questioning_brow')
        self.assertLess(face.start_time, body.start_time)

    def test_more_demanding_listener_keeps_a_neutral_expression_and_direct_gaze(self):
        found = self.reactions(critical_bias=.63, understood_point=True, slide_text='Comparison of A and B')
        review, = [reply for reply in found if reply.study_decision.input_feature_code == 'evidence_review']
        self.assertEqual([(c.layer, c.action_id) for c in review.commands[1:]],
                         [('Face', 'face.withheld_approval'), ('GazeHead', reserved.APPRAISAL_EYE_CONTACT)])
        self.assertEqual(review.study_decision.selected_valence, 'neutral')

    def test_limited_grounds_can_be_weighed_without_a_recording_cue(self):
        found = self.reactions(critical_bias=.53, understood_point=True, speech_point='understood',
                               recording_cue='', argument_strength=.10, argument_relation='limited')
        review, = [reply for reply in found if reply.study_decision.input_feature_code == 'evidence_review']
        self.assertEqual(review.commands[-1].action_id, reserved.APPRAISAL_EYE_CONTACT)

    def test_mild_doubt_is_visible_only_when_the_content_supports_it(self):
        for relation, basis in (('limited', ''), ('', 'measurement_to_inference'), ('', 'method_assumption'),
                                ('', 'unverified_design_effect')):
            with self.subTest(relation=relation, basis=basis):
                bias = .42 if basis == 'unverified_design_effect' else .55 if basis == 'method_assumption' else .65
                found = self.reactions(critical_bias=bias,
                                       understood_point=True, speech_point='understood',
                                       recording_cue='', argument_strength=.06 if relation else None,
                                       argument_relation=relation, basis_review=basis)
                mild, = [reply for reply in found if reply.study_decision.input_feature_code == 'mild_doubt']
                self.assertEqual(mild.study_decision.selected_valence, 'mild_negative')
                if relation == 'limited':
                    self.assertEqual(mild.commands[0].selected_variation_id, 'RX_06.small_head_shake')
                    self.assertEqual([c.action_id for c in mild.commands[1:]], ['face.questioning_brow'])
                else:
                    self.assertEqual([c.action_id for c in mild.commands[1:]],
                                     ['face.mild_doubt', reserved.APPRAISAL_EYE_CONTACT])
                    self.assertEqual(mild.commands[0].selected_behavior_id, 'EM_09')
        for metrics in ({'understood_point': False, 'basis_review': 'claim_scope'},
                        {'understood_point': True, 'basis_review': 'comparison_design'},
                        {'understood_point': True, 'supported_point': True, 'basis_review': 'unverified_design_effect'},
                        {'understood_point': True, 'supported_point': True, 'argument_relation': 'grounded'}):
            found = self.reactions(critical_bias=.65, **metrics)
            self.assertTrue(all(reply.study_decision.input_feature_code != 'mild_doubt' for reply in found))

    def test_closed_comprehension_is_a_subdued_response_to_a_clear_but_questionable_method(self):
        found = self.reactions(engagement=-.04, critical_bias=.58, understood_point=True,
                               speech_point='understood', recording_cue='', basis_review='method_assumption')
        review, = [reply for reply in found if reply.study_decision.input_feature_code == 'mild_doubt']
        self.assertEqual([(c.layer, c.action_id) for c in review.commands],
                         [('Body', 'body.closed_comprehension'), ('Face', 'face.questioning_brow'),
                          ('GazeHead', reserved.APPRAISAL_EYE_CONTACT)])

    def test_proposal_completion_updates_a_listener_already_weighing_the_point(self):
        found = self.reactions(proposal_review='implementation', completes_prior=True)
        before = [reply for reply in found if reply.study_decision.evidence_steps == [2]]
        self.assertTrue(before)
        marked = [reply for reply in found if reply.study_decision.input_feature_code == 'proposal_review']
        self.assertEqual(len(marked), 1)
        self.assertEqual([command.layer for command in marked[0].commands], ['Face', 'GazeHead'])
        self.assertIn(marked[0].commands[0].agent_id, {reply.commands[0].agent_id for reply in before})
        self.assertEqual(marked[0].study_decision.selected_valence, 'neutral')

    def test_a_distinct_intended_effect_gets_a_different_review_before_the_general_room_gap(self):
        found = self.reactions(proposal_review='expected_effect', completes_prior=True, prior_kind='rationale')
        marked = [reply for reply in found if reply.study_decision.input_feature_code == 'proposal_review']
        self.assertEqual(len(marked), 2)
        self.assertEqual([next(command.action_id for command in reply.commands if command.layer == 'Face')
                          for reply in marked], ['face.proposal_rationale', 'face.proposal_effect'])
        self.assertNotEqual(marked[0].commands[0].agent_id, marked[1].commands[0].agent_id)
        self.assertTrue(all(reply.study_decision.selected_valence == 'neutral' for reply in marked))

    def test_two_listeners_on_one_point_take_different_postures(self):
        found = self.reactions()
        names = self.names(found)
        self.assertEqual(len(names), len(set(names)))
        self.assertEqual(len({reply.commands[0].agent_id for reply in found}), len(found))

    def test_the_valence_inside_the_reserved_band_sets_approach_or_distance(self):
        for valence, allowed in ((-.25, reserved.DISTANCING), (0.0, reserved.NEUTRAL), (.25, reserved.APPROACHING)):
            with self.subTest(valence=valence):
                names = self.names(self.reactions(valence=valence, laptops=False))
                self.assertTrue(names)
                self.assertTrue(set(names) <= set(allowed), names)

    def test_mid_engagement_keeps_to_the_low_amplitude_postures(self):
        names = self.names(self.reactions(engagement=.10))
        self.assertTrue(names)
        self.assertTrue(set(names) <= reserved.LIGHT, names)

    def test_chin_on_clasped_hands_needs_a_free_desk(self):
        for _ in range(3):
            names = self.names(self.reactions(valence=.25, laptops=True))
            self.assertNotIn('chin_on_clasped_hands', names)

    def test_a_taken_side_or_a_lost_thread_is_not_reserved_evaluation(self):
        for label, change in (('approves', dict(valence=.50)), ('objects', dict(valence=-.50)),
                              ('has not followed it', dict(clarity=-.50)), ('not engaged', dict(engagement=-.50)),
                              ('an ordinary followed point', dict(speech_point='understood', recording_cue='')),
                              ('a definition is recorded, not judged', dict(recording_cue='definition')),
                              ('weak support has the critical look', dict(critical_content=True)),
                              ('a confusing passage', dict(semantic_confusion=True)),
                              ('a question to the audience', dict(separate_response=True)),
                              ('still the opening', dict(at=9.0)), ('nobody is speaking', dict(quiet=True)),
                              ('a pause', dict(position='silence_or_pause'))):
            with self.subTest(label=label):
                self.assertEqual(self.reactions(**change), [])

    def test_it_shares_the_rooms_pacing_with_the_thinking_pose(self):
        found = self.reactions()
        self.assertTrue(found)
        self.assertEqual(self.scheduler.last_thinking_time, self.scheduler.last_reserved_time)


if __name__ == '__main__':
    unittest.main()
