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
