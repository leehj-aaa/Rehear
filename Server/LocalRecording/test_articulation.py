from types import SimpleNamespace
import unittest
from unittest.mock import patch

import server


class ArticulationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        with patch.object(server, 'load_settings'), patch.dict('os.environ', {'TYPESAFE_API_KEY': 'test'}):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')

    def test_azure_accuracy_uses_audio_duration_and_requires_enough_speech(self):
        from articulation import combine_accuracy, phrase_accuracy

        def phrase(score, duration):
            return {'Confidence': .99, 'PronunciationAssessment': {'AccuracyScore': score},
                    'Words': [{'Duration': duration}]}

        first = phrase_accuracy(phrase(40., 4_000_000))
        second = phrase_accuracy(phrase(80., 8_000_000))
        self.assertIsNone(combine_accuracy([first]))
        self.assertAlmostEqual(combine_accuracy([first, second]), 200. / 3.)
        self.assertIsNone(phrase_accuracy({'Confidence': .99}))
        self.assertIsNone(phrase_accuracy(phrase(float('nan'), 10_000_000)))

    def test_audio_articulation_changes_delivery_even_with_low_stt_confidence(self):
        from articulation import AssessedSpeechText
        from note_taking import install_recording_evidence
        from odi.EVC.schema import MtDtEvaluation, SpeechMetrics
        from odi.EVC.state_engine import compute_study_speech_delta

        for confidence, level, accuracy, expected, missing in (
            (.9, -30., 30., .25, []),
            (.9, -30., 85., .40, []),
            (.9, -30., None, .40, []),
            (.4, -30., 30., -.15, ['low_stt_confidence']),
            (.4, None, 30., 0., ['low_stt_confidence', 'vocal_delivery']),
        ):
            with self.subTest(confidence=confidence, level=level, accuracy=accuracy):
                base = .4 if confidence >= .5 else 0.
                base_missing = [] if confidence >= .5 else ['low_stt_confidence', 'vocal_delivery']
                appraisal = MtDtEvaluation.model_validate({
                    'move': 'Results', 'segment_note': '', 'short_reason': '',
                    'content': dict(organization=0, supporting_material=0, central_message=0, cer_validity=0),
                    'delivery': dict(language_clarity=.2, vocal_delivery=base, gaze_delivery=0, slide_speech_alignment=0),
                    'missing_inputs': base_missing,
                })
                metrics = SpeechMetrics(duration_s=2., word_count=4, speech_rate_wps=2., pause_count=0,
                                        pause_total_s=0., filler_count=0, repeated_word_count=0,
                                        avg_confidence=confidence, vocal_delivery_score=base)
                speech = AssessedSpeechText(transcript='The result was stable.', articulation_accuracy=accuracy)

                async def evaluate(**_):
                    return appraisal, metrics, []

                pipeline = SimpleNamespace(evaluate_presentation_segment=evaluate)
                install_recording_evidence(pipeline)
                with (patch('note_taking.voiced_audio_features', return_value=(level, None, None)),
                      patch('segment_transcription.voiced_level_dbfs', return_value=level)):
                    # The evaluator is an immediate stub, so no event loop or network socket is needed.
                    with self.assertRaises(StopIteration) as completed:
                        pipeline.evaluate_presentation_segment(stt_result=speech).send(None)
                assessed, annotated, _ = completed.exception.value
                self.assertAlmostEqual(assessed.delivery.vocal_delivery, expected)
                self.assertEqual(assessed.missing_inputs, missing)
                self.assertEqual(annotated.vocal_delivery_score, base)
                baseline = compute_study_speech_delta(appraisal, metrics)
                scored = compute_study_speech_delta(assessed, annotated)
                self.assertEqual(scored.common.V, baseline.common.V)
                self.assertEqual(scored.common.C, baseline.common.C)
                self.assertAlmostEqual(scored.common.E - baseline.common.E, .55 * (expected - base))
                from articulation import apply_articulation
                self.assertIs(apply_articulation(appraisal, 30., -55., -42.), appraisal)
