import unittest
from types import SimpleNamespace
from unittest.mock import patch

import server


class StudyAppraisalTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with (patch.object(server, 'load_settings'),
              patch.dict('os.environ', {'TYPESAFE_API_KEY': 'study-appraisal-test'})):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

    def test_gaze_changes_engagement_without_changing_the_content_verdict(self):
        from odi.EVC.schema import MtDtEvaluation
        from odi.EVC.state_engine import compute_study_speech_delta

        evaluation = MtDtEvaluation.model_validate({
            'move': 'Purpose', 'segment_note': 'comparison evidence', 'short_reason': '',
            'content': dict(organization=0, supporting_material=0, central_message=0, cer_validity=0),
            'delivery': dict(language_clarity=.2, vocal_delivery=.2, gaze_delivery=-.65, slide_speech_alignment=.2),
            'missing_inputs': ['supporting_material', 'cer_validity'],
        })
        metrics = SimpleNamespace(avg_confidence=.9, word_count=10, recording_intelligible=True, scored_verdict='')
        looking_away = compute_study_speech_delta(evaluation, metrics)
        facing = evaluation.model_copy(update={'delivery': evaluation.delivery.model_copy(update={'gaze_delivery': .5})})
        looking_at_room = compute_study_speech_delta(facing, metrics)
        self.assertEqual(looking_away.common.V, 0)
        self.assertEqual(looking_at_room.common.V, 0)
        self.assertGreater(looking_at_room.common.E, looking_away.common.E)
        self.assertLess(looking_at_room.common.E - looking_away.common.E, .2)
        metrics.scored_verdict = 'approval'
        self.assertGreater(compute_study_speech_delta(evaluation, metrics).common.V, .2)
        metrics.scored_verdict = 'doubt'
        self.assertLess(compute_study_speech_delta(facing, metrics).common.V, -.2)

    def test_judged_content_moves_listeners_differently_and_by_spoken_duration(self):
        from odi.EVC.schema import AudienceState, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences, update_audience_state

        agent = initialize_audiences(SmartStartOptions(presentation_title='Comparison', audience_count=10), 18)[0]
        agent.state = AudienceState(E=0, V=0, C=0)
        delta = AudienceState(E=0, V=.3, C=0)

        def update(listener, duration):
            return update_audience_state(listener, delta, .5, .5, study_population=True,
                                         speech_duration_s=duration, content_valence=.35)[0]

        warm = agent.model_copy(update={'profile': agent.profile.model_copy(update={'critical_bias': .2})})
        critical = agent.model_copy(update={'profile': agent.profile.model_copy(update={'critical_bias': .7})})
        self.assertGreater(update(warm, 2).V, update(critical, 2).V)
        after_one = warm.model_copy(update={'state': update(warm, 1)})
        self.assertAlmostEqual(update(after_one, 1).V, update(warm, 2).V)

        neutral = warm.model_copy(update={'state': AudienceState(E=0, V=.4, C=0)})
        after_neutral, _ = update_audience_state(neutral, delta.model_copy(update={'V': 0}), .5, .5,
            study_population=True, speech_duration_s=15, content_valence=0)
        self.assertAlmostEqual(after_neutral.V, .4 * .5 ** .25)

    def test_reserved_listener_only_concludes_on_matching_fresh_evidence(self):
        from odi.EVC import pipeline
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences
        from live_reserved_evaluation import _remember_open_appraisal

        options = SmartStartOptions(presentation_title='Open claim', audience_count=10)
        for position, doubt, expected in (
            ('utterance_boundary', False, [('Body', 'RX_11.approving_nod'), ('Face', 'FX_06.faint_smile')]),
            ('during_speech', True, [('Face', 'FX_11.corner_doubt')]),
        ):
            with self.subTest(position=position):
                scheduler = pipeline.AudienceReactionScheduler(initialize_audiences(options, 7), 7, .5, .5)
                listener = next(iter(scheduler.listeners.values()))
                listener.agent.state = AudienceState(E=-.30, V=.05, C=.5)
                _remember_open_appraisal(scheduler, SimpleNamespace(step=12,
                    metrics=SimpleNamespace(critical_speech_anchor='claim-12')), listener.agent, 51.)
                appraisal = scheduler.pending_critical_appraisals[listener.agent.agent_id]
                context = SegmentContext(client_time_s=57.5, utterance_position=position)
                metrics = SimpleNamespace(scored_verdict='doubt' if doubt else 'approval',
                    support_followup_anchor='' if doubt else 'claim-12',
                    challenge_followup_anchor='claim-12' if doubt else '')
                update = SimpleNamespace(step=16, context=context, is_quiet=False, metrics=metrics)
                scheduler.last_publish_step = 16
                self.assertFalse(scheduler._can_acknowledge_appraisal(listener, update, 61.1, appraisal))
                other_anchor = (*appraisal[:2], 'different-claim', True)
                self.assertFalse(scheduler._can_acknowledge_appraisal(listener, update, 57.7, other_anchor))
                self.assertTrue(scheduler._can_acknowledge_appraisal(listener, update, 57.7, appraisal))
                trace = SimpleNamespace(evidence_steps=[16])
                _, commands, trace = scheduler._add_critical_followup(listener, update, 57.7, appraisal,
                    (SimpleNamespace(), [], trace))
                self.assertEqual([(c.layer, c.selected_variation_id) for c in commands if c.layer != 'GazeHead'], expected)
                self.assertEqual({c.agent_id for c in commands}, {listener.agent.agent_id})
                self.assertEqual(trace.evidence_steps, [12, 16])
                self.assertNotIn(listener.agent.agent_id, scheduler.pending_critical_appraisals)
