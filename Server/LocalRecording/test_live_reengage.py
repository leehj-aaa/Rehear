import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class ReengagementTests(unittest.TestCase):
    """Listeners who closed up during a silence come back to attention when the presenter speaks again."""

    CLOSED = 'EM_07.closed_posture_negative'

    def resume(self, *, closed=2, quiet=False, position='during_speech', **metric_changes):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        from odi.EVC import pipeline
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences

        agents = initialize_audiences(SmartStartOptions(presentation_title='Resume', audience_count=10), 7)
        scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        values = dict(speech_point='', recording_cue='', understood_point=False, assessable_speech=False,
                      recording_intelligible=True, duration_s=2, word_count=6, hesitation_only=False,
                      semantic_confusion=False, separate_response=False, slide_attention=False,
                      slide_confusion='', speech_rate_wps=2.5, pause_count=0, pause_total_s=0, filler_count=0,
                      repeated_word_count=0, avg_confidence=.82, vocal_delivery_score=.4)
        session_id = uuid4()
        found = []

        def run(step, time, context, metrics, is_quiet=False, ticks=15):
            scheduler.publish(Evidence(step, AudienceState(E=0, V=0, C=0), context, metrics, '', is_quiet=is_quiet))
            for tick in range(ticks):
                reply = scheduler.tick(session_id, ReactionRequest(request_id=uuid4(), client_time_s=time + tick * .12))
                if reply.study_decision and reply.study_decision.intended_trigger == 'attention_after_silence':
                    found.append(reply)

        scheduler.last_time = 4
        run(1, 4, SegmentContext(client_time_s=4, utterance_position='during_speech'), SimpleNamespace(**values))
        # A silence has closed some listeners (the stage logic itself is covered by the quiet-reaction tests).
        listeners = list(scheduler.listeners.values())
        self.closed_ids = set()
        for listener in listeners[:closed]:
            listener.current_core = self.CLOSED
            scheduler.closed_posture_listeners.add(listener.agent.agent_id)
            self.closed_ids.add(str(listener.agent.agent_id))
        scheduler.speech_since_quiet = 0.0
        run(2, 40, SegmentContext(client_time_s=40, utterance_position=position),
            SimpleNamespace(**{**values, **metric_changes}), quiet, ticks=50)
        return found

    def test_each_closed_listener_looks_up_once_in_their_own_time(self):
        found = self.resume()
        self.assertEqual(len(found), 2)
        who = [command.agent_id for reply in found for command in reply.commands if command.layer == 'Body']
        self.assertEqual({str(agent) for agent in who}, self.closed_ids)          # only those who had closed, once each
        for reply in found:
            self.assertEqual({command.selected_variation_id for command in reply.commands}, {'AL_01.stable_attention'})
            self.assertEqual(reply.study_decision.input_feature_code, 'speech_resumed')
        first, second = sorted(reply.study_decision.trigger_timestamp_sec for reply in found)
        self.assertGreaterEqual(first, 40.3)                                      # nobody snaps up on the first word
        self.assertLessEqual(second, 43.0)

    def test_nothing_happens_without_a_silence_or_while_it_lasts(self):
        for label, change in (('nobody had closed', dict(closed=0)), ('still silent', dict(quiet=True)),
                              ('a pause, not speech', dict(position='silence_or_pause')),
                              ('a mumble', dict(recording_intelligible=False)), ('one word', dict(word_count=1)),
                              ('only hesitation', dict(hesitation_only=True))):
            with self.subTest(label=label):
                self.assertEqual(self.resume(**change), [])


if __name__ == '__main__':
    unittest.main()
