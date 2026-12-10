import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class ListeningContinuerTests(unittest.TestCase):
    """The linked room acknowledges ongoing intelligible speech after a long visible gap."""

    def reactions(self, *, at=30.0, last_reaction=-1000.0, position='during_speech', quiet=False, engagement=.55,
                  **metric_changes):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        # The backend package is importable only once the app has added it to the path.
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        agents = initialize_audiences(SmartStartOptions(presentation_title='Continuer', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        for listener in scheduler.listeners.values():
            listener.agent.state = AudienceState(E=engagement, V=.10, C=.45)
        values = dict(speech_point='', recording_cue='', understood_point=False, assessable_speech=False,
                      recording_intelligible=True, duration_s=2, word_count=6, hesitation_only=False,
                      semantic_confusion=False, separate_response=False, slide_attention=False,
                      slide_confusion='', speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                      repeated_word_count=0, avg_confidence=.78, vocal_delivery_score=.4)
        session_id = uuid4()
        found = []

        def run(step, time, context, metrics, is_quiet=False):
            scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0), context, metrics, '', is_quiet=is_quiet))
            for tick in range(15):
                reply = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=time + tick * .12))
                if reply.study_decision and reply.study_decision.intended_trigger == 'listening_continuer':
                    found.append(reply)

        # The first segment only settles every listener into a listening pose.
        scheduler.last_time = 4
        run(1, 4, SegmentContext(client_time_s=4, utterance_position='during_speech'), SimpleNamespace(**values))
        self.assertEqual(found, [])  # inside the opening
        scheduler.last_transient = last_reaction
        run(2, at, SegmentContext(client_time_s=at, utterance_position=position),
            SimpleNamespace(**{**values, **metric_changes}), quiet)
        return found

    def test_one_listener_settles_into_attention_after_a_long_gap(self):
        found = self.reactions()
        self.assertEqual(len(found), 1)
        reply = found[0]
        self.assertEqual(reply.study_decision.input_feature_code, 'speech_continuity')
        self.assertEqual(reply.study_decision.evidence_steps[-1], 2)
        self.assertEqual({command.selected_variation_id for command in reply.commands}, {'BL_03.quiet_stable_posture'})
        self.assertTrue(any(command.layer == 'Body' for command in reply.commands))

    def test_a_listener_with_modest_engagement_can_follow_but_a_disengaged_one_cannot(self):
        self.assertEqual(len(self.reactions(engagement=-.15)), 1)
        # The state drifts back toward each listener's profile between segments, so start well below the limit.
        self.assertEqual(self.reactions(engagement=-.60), [])

    def test_intelligible_speech_can_fill_an_eight_second_gap(self):
        found = self.reactions(at=30.0, last_reaction=22.0)
        self.assertEqual(len(found), 1)
        self.assertLess(found[0].commands[0].start_time, 31.5)

    def test_opening_slide_and_assessable_speech_get_visible_single_listener_reactions(self):
        for params, expected in (
            ({'at': 10.0, 'position': 'slide_transition'}, 'AL_01.stable_attention'),
            ({'at': 30.0, 'avg_confidence': .88}, 'AL_01.stable_attention'),
            ({'at': 26.0, 'assessable_speech': True, 'avg_confidence': .88}, 'AL_01.stable_attention'),
        ):
            with self.subTest(expected=expected):
                found = self.reactions(**params)
                self.assertEqual(len(found), 1)
                self.assertEqual({c.selected_variation_id for c in found[0].commands}, {expected})
                self.assertEqual(found[0].study_decision.selected_valence, 'neutral')

    def test_no_continuer_without_a_gap_or_without_followable_speech(self):
        for label, changes in (
            ('recent reaction', {'last_reaction': 24.5}),
            ('pause', {'position': 'silence_or_pause'}),
            ('quiet', {'quiet': True}),
            ('short fragment', {'word_count': 2}),
            ('unclear transcript', {'recording_intelligible': False}),
            ('hesitation', {'hesitation_only': True}),
            ('unfinished introduction', {'unfinished_preface': True}),
            ('recorded filler-heavy segment', {'word_count': 5, 'filler_count': 3}),
            ('repeated restart', {'word_count': 5, 'repeated_word_count': 3}),
            ('confusing', {'semantic_confusion': True}),
            ('question to the room', {'separate_response': True}),
        ):
            with self.subTest(label=label):
                self.assertEqual(self.reactions(**changes), [])

    def test_jev_withholds_cues_for_the_recorded_preface(self):
        self.reactions()  # Load the backend package before using the evaluator.
        from jev_provider import DIMENSIONS, JevEvaluation
        from live_pace import unfinished_preface

        client = SimpleNamespace(post=lambda *args, **kwargs: self.fail('Unfinished preface reached Jev'))
        evaluator = JevEvaluation(client, 'fixture-key', 'jev-fixture')
        for speech in ('아.', '어 어 제가 그러니까 오늘.', '하려고?',
                       '어.. 음.. 그러니까... 음... 제가 오늘 이야기 하려고 하는 것은..',
                       '하는 것은…', '제가 하려고 하는데?', '혹시?'):
            with self.subTest(speech=speech):
                evaluation = evaluator.evaluate({'latest_speech': speech, 'utterance_position': 'utterance_boundary',
                                                 'recent_segment_notes': ['이 문제를 해결할 수 있습니다.']})
                self.assertEqual(evaluation.short_reason, '')
                self.assertCountEqual(evaluation.missing_inputs, DIMENSIONS)
        self.assertFalse(unfinished_preface('어, 제가 오늘 이야기하려고 하는 것은 탄소 규제입니다.'))
        self.assertFalse(unfinished_preface('새로운 기회가 될 수 있습니다.'))

    def test_slow_delivery_accumulates_across_short_fragments_and_gaps(self):
        from live_pace import SpeechPace

        pace = SpeechPace()
        for end, length, words, fillers in ((2.51, .49, 1, 1), (3.89, 1.16, 1, 0),
                                             (6.07, 1.32, 1, 1), (11.57, 1.34, 2, 1),
                                             (14.09, 2.16, 3, 0), (14.96, .56, 1, 0), (20.18, 2.04, 3, 0)):
            pace.observe(SimpleNamespace(is_quiet=False,
                context=SimpleNamespace(client_time_s=end),
                metrics=SimpleNamespace(duration_s=length, word_count=words, avg_confidence=.9,
                    filler_count=fillers, repeated_word_count=0, pause_count=0, pause_total_s=0.0)))
            if end == 11.57:
                self.assertEqual(pace.delivery_reaction(12.12), 1)
                pace.delivery_stage, pace.last_reaction = 1, 12.12
        self.assertEqual(pace.delivery_reaction(20.64), 2)
        self.assertLess(pace.delivery_wps, pace.SLOW_MAX)


if __name__ == '__main__':
    unittest.main()
