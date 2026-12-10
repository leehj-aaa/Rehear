import asyncio
import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class FollowGapTests(unittest.TestCase):
    """Check which speech-point reactions wait for a listener's own tempo."""

    def setUp(self):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        import live_speech_point
        self.module = live_speech_point

    def agent(self, name, engagement=.3):
        return SimpleNamespace(agent_id=name, state=SimpleNamespace(E=engagement))

    def test_listeners_wait_different_times_and_none_follows_at_once(self):
        gaps = [self.module.follow_gap(self.agent(f'audience_{i:02d}'), 'approval', 7) for i in range(1, 11)]
        self.assertGreaterEqual(min(gaps), self.module.SPEECH_POINT_FOLLOW_GAP)
        self.assertLessEqual(max(gaps), self.module.SPEECH_POINT_FOLLOW_GAP + 2.0)
        self.assertGreaterEqual(len({round(gap, 2) for gap in gaps}), 8)
        self.assertGreater(max(gaps) - min(gaps), .5)

    def test_the_same_listener_is_not_always_the_quick_one(self):
        listener = self.agent('audience_03')
        self.assertGreater(len({round(self.module.follow_gap(listener, 'understood', step), 2) for step in range(1, 9)}), 4)

    def test_a_less_engaged_listener_and_a_writer_take_longer(self):
        keen, bored = self.agent('audience_05', .8), self.agent('audience_05', -.6)
        self.assertGreater(self.module.follow_gap(bored, 'understood', 4), self.module.follow_gap(keen, 'understood', 4) + .4)
        self.assertGreater(self.module.follow_gap(keen, 'recording', 4), self.module.follow_gap(keen, 'understood', 4) + .1)

    def test_four_writers_all_start_within_three_seconds_but_at_different_moments(self):
        starts = sorted(self.module.follow_gap(self.agent(f'audience_{i:02d}'), 'recording', 12) for i in (2, 4, 6, 8))
        self.assertLessEqual(starts[-1], 3.0)
        self.assertGreater(starts[-1] - starts[0], .3)

    def test_a_point_the_room_has_started_on_stays_open_for_slower_listeners(self):
        scheduler = SimpleNamespace(last_speech_point_step=5)
        self.assertEqual(self.module._max_age(scheduler, SimpleNamespace(step=5)), self.module.SPEECH_POINT_JOIN_MAX_AGE)
        self.assertEqual(self.module._max_age(scheduler, SimpleNamespace(step=6)), self.module.SPEECH_POINT_MAX_AGE)
        scheduler.speech_point_seen = (6, 10.0)
        self.assertEqual(self.module._max_age(scheduler, SimpleNamespace(step=6)), self.module.SPEECH_POINT_JOIN_MAX_AGE)

    def test_substantive_list_cues_make_a_listener_write_in_korean_and_english(self):
        from note_taking import STRUCTURE_RECORDING, install_recording_evidence
        from odi.EVC import pipeline
        from odi.EVC.evaluation import compute_speech_metrics, empty_evaluation
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions, SpeechTextResult
        from odi.EVC.state_engine import initialize_audiences

        async def evaluate(**kwargs):
            return empty_evaluation().model_copy(update={'short_reason': ''}), compute_speech_metrics(kwargs['stt_result']), []

        wrapper = SimpleNamespace(evaluate_presentation_segment=evaluate)
        install_recording_evidence(wrapper, use_scored_points=True)
        for language, transcript, should_write in (
            ('ko-KR', '저는 총 세 가지가 스터디를.', True),
            ('ko-KR', '그다음에 2번째 스터디에서.', True),
            ('en-US', 'We compared three separate experimental conditions.', True),
            ('en-US', 'The second study measured the response times.', True),
            ('ko-KR', '우선 1번째로.', False),
            ('ko-KR', '세 가지 스터디가 있나요?', False),
            ('en-US', 'The first day was sunny.', False),
        ):
            with self.subTest(transcript=transcript):
                words = SpeechTextResult(transcript=transcript, words=[
                    {'word': word, 'start': index * .22, 'end': index * .22 + .18, 'confidence': .94}
                    for index, word in enumerate(transcript.split())])
                context = SegmentContext(client_time_s=66.37, utterance_position='during_speech', language=language)
                evaluation, metrics, _ = asyncio.run(wrapper.evaluate_presentation_segment(stt_result=words))
                self.assertEqual(metrics.recording_cue, STRUCTURE_RECORDING if should_write else '')
                if should_write:
                    self.assertEqual(evaluation.short_reason, 'recording_cue:list_structure')
                agents = initialize_audiences(SmartStartOptions(presentation_title='List', audience_count=10), 7)
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.last_time = 66.80
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=.25, V=.05, C=.20)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                session_id = uuid4()
                writes = []
                for index in range(33):
                    response = scheduler.tick(session_id, ReactionRequest(
                        request_id=uuid4(), client_time_s=66.81 + .1 * index))
                    writes.extend(c for c in response.commands if c.layer == 'Body' and
                                  c.selected_behavior_id in ('ACT_01', 'ACT_09'))
                self.assertEqual(len(writes), int(should_write), writes)
                if writes:
                    self.assertLess(writes[0].start_time - 66.37, 1.5)

    def test_ordinary_understanding_nods_once_on_the_first_eligible_poll(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        for point, intelligible, room_busy, should_nod in (
            ('understood', True, False, True),
            ('understood', False, False, False),
            ('understood', True, True, False),
            ('', True, False, False),
        ):
            with self.subTest(point=point, intelligible=intelligible, room_busy=room_busy):
                agents = initialize_audiences(SmartStartOptions(presentation_title='Example', audience_count=10), 7)
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.last_time = 10.45
                if room_busy:
                    scheduler.last_evaluation_end = 13
                listeners = list(scheduler.listeners.values())
                for index, listener in enumerate(listeners):
                    listener.next_at = 20 + index
                    listener.agent.state = AudienceState(E=.3, V=.1, C=.3)
                listeners[0].action_until = 12
                context = SegmentContext(client_time_s=10, utterance_position='utterance_boundary')
                metrics = SimpleNamespace(speech_point=point, understood_point=bool(point), assessable_speech=True,
                    recording_intelligible=intelligible, duration_s=1.5, word_count=8, hesitation_only=False,
                    semantic_confusion=False, speech_rate_wps=3.0, pause_count=0, pause_total_s=0,
                    filler_count=0, repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.4)
                scheduler.publish(Evidence(1, AudienceState(E=0, V=0, C=0), context, metrics, ''))
                session_id = uuid4()
                nods = []
                for when in (10.50, 10.61, 10.73, 10.85, 10.97, 11.09, 11.21):
                    response = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=when))
                    if response.study_decision and response.study_decision.intended_trigger == 'speech_point_understood':
                        nods.extend((when, command.agent_id) for command in response.commands
                                    if command.selected_variation_id == self.module.COMPREHENSION_NOD)
                self.assertEqual(nods, [(10.50, listeners[1].agent.agent_id)] if should_nod else [])

    def test_ordinary_understanding_uses_posture_and_a_referenced_slide(self):
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        zero = AudienceState(E=0, V=0, C=0)
        for previous, slide_time, engagement, expected, layers in (
            (self.module.COMPREHENSION_NOD, None, .4, self.module.STABLE_COMPREHENSION, {'Body', 'GazeHead'}),
            (self.module.COMPREHENSION_NOD, 9.0, .4, self.module.SLIDE_SPEAKER_TRACKING, {'GazeHead'}),
            (self.module.STABLE_COMPREHENSION, 1.0, .4, self.module.COMPREHENSION_NOD, {'Body'}),
            ('', None, -.12, self.module.LOW_ENGAGEMENT_FOLLOWING, {'Body'}),
            ('', 9.0, -.12, self.module.DELAYED_GAZE_RETURN, {'Body', 'GazeHead'}),
        ):
            with self.subTest(previous=previous, slide_time=slide_time, engagement=engagement):
                agents = initialize_audiences(SmartStartOptions(presentation_title='Example', audience_count=10), 7)
                scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
                scheduler.last_time = 10.45
                scheduler.last_following_variation = previous
                context = SegmentContext(client_time_s=10, utterance_position='during_speech')
                if slide_time is not None:
                    scheduler.speech_slide_reference = (context.current_slide_index, slide_time)
                for listener in scheduler.listeners.values():
                    listener.agent.state = AudienceState(E=engagement, V=.1, C=.3)
                metrics = SimpleNamespace(speech_point='understood', understood_point=True, assessable_speech=True,
                    recording_intelligible=True, duration_s=1.5, word_count=8, hesitation_only=False,
                    semantic_confusion=False, speech_rate_wps=3.0, pause_count=0, pause_total_s=0,
                    filler_count=0, repeated_word_count=0, avg_confidence=.95, vocal_delivery_score=.4)
                scheduler.publish(Evidence(1, zero, context, metrics, ''))
                session_id, replies = uuid4(), []
                for tick in range(18):
                    reply = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=10.46 + tick * .1))
                    if reply.study_decision and reply.study_decision.intended_trigger == 'speech_point_understood':
                        replies.extend(reply.commands)
                self.assertEqual({c.selected_variation_id for c in replies}, {expected})
                self.assertEqual({c.layer for c in replies}, layers)
                self.assertEqual(len({c.agent_id for c in replies}), 1)
                self.assertLess(replies[0].start_time - 10, 1.0)


if __name__ == '__main__':
    unittest.main()
