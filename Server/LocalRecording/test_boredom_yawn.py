import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class BoredomYawnTests(unittest.TestCase):
    """The yawn uses fresh evidence, room spacing, and two alternating variants."""

    def setUp(self):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        from odi.EVC import pipeline
        from odi.EVC.schema import SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences
        agents = initialize_audiences(SmartStartOptions(presentation_title='Yawn', audience_count=10), 7)
        self.scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        self.listeners = list(self.scheduler.listeners.values())
        self.scheduler.last_publish_step = 1
        self.scheduler.yawn_speech_seconds = 8.0
        self.scheduler.speech_pace.rate = .85
        # A yawn is the second step of boredom: someone in the room has already fidgeted.
        self.scheduler.boredom_fidgets, self.scheduler.last_fidget = 1, 30.0

    def map_yawn(self, listener, now, result, *, disengaged=True):
        listener.agent.state.E = -.65 if disengaged else .50
        if disengaged:
            self.scheduler.yawn_low_energy[listener.agent.agent_id] = (now - 20, now, 5)
        evidence = SimpleNamespace(step=1, is_quiet=False,
            context=SimpleNamespace(client_time_s=now, utterance_position='during_speech'),
            metrics=SimpleNamespace(word_count=7, avg_confidence=.95))
        return self.scheduler._map_boredom_yawn(listener, evidence, now, result)

    def result(self, listener, behavior, variation, with_core=False):
        from odi.EVC.schema import BehaviorChoice, UnityCommand

        def command(behavior_id, variation_id, layer):
            return UnityCommand(agent_id=listener.agent.agent_id, start_time=50.0, layer=layer,
                                action_id={'Body': 'body', 'GazeHead': 'gaze_head'}[layer] + '.' + variation_id.split('.')[1],
                                duration=3.0, sync_group=uuid4(),
                                selected_behavior_id=behavior_id, selected_variation_id=variation_id,
                                priority=50, blend_mode='additive', intensity=.6)
        commands = [command(behavior, variation, 'Body'), command(behavior, variation, 'GazeHead')] if behavior else []
        if with_core:
            commands.insert(0, command('BL_01', 'BL_01.neutral_listening', 'Body'))
        decision = SimpleNamespace(action_overlay=BehaviorChoice(behavior_id=behavior, variation_id=variation, probability=1.0)
                                   if behavior else None)
        trace = SimpleNamespace(input_feature_code='evc_state', intended_trigger='during_speech',
                                mapping_rule_id=[], trigger_threshold={})
        return decision, commands, trace

    def test_a_boredom_gesture_becomes_a_yawn(self):
        listener = self.listeners[0]
        with_core = self.result(listener, 'ACT_06', 'ACT_06.small_stretch', with_core=True)
        self.assertEqual(self.map_yawn(listener, 50.0, with_core)[1], with_core[1])
        decision, commands, trace = self.map_yawn(
            listener, 50.0, self.result(listener, 'ACT_06', 'ACT_06.small_stretch'))
        self.assertEqual(len(commands), 1)
        yawn = commands[0]
        self.assertEqual((yawn.layer, yawn.action_id, yawn.intensity), ('Body', 'body.yawn', 1.0))
        self.assertAlmostEqual(yawn.duration, 179 / 30)
        self.assertIn(decision.action_overlay.variation_id, self.scheduler.YAWN_VARIATIONS)
        self.assertEqual((listener.action, trace.intended_trigger), ('ACT_12', 'sustained_boredom_yawn'))
        self.assertAlmostEqual(listener.action_until, 50.0 + 179 / 30)

    def test_yawns_alternate_and_keep_a_room_gap(self):
        first, second, third = self.listeners[:3]
        _, first_commands, _ = self.map_yawn(first, 50.0, self.result(first, 'ACT_05', 'ACT_05.seat_adjust'))
        # Another bored listener 20 s later keeps the ordinary gesture.
        _, commands, _ = self.map_yawn(second, 70.0, self.result(second, 'ACT_07', 'ACT_07.self_contact'))
        self.assertEqual({c.selected_variation_id for c in commands}, {'ACT_07.self_contact'})
        _, commands, _ = self.map_yawn(third, 105.0, self.result(third, 'ACT_06', 'ACT_06.small_stretch'))
        self.assertEqual({first_commands[0].selected_variation_id, commands[0].selected_variation_id},
                         set(self.scheduler.YAWN_VARIATIONS))

    def test_other_actions_are_left_alone(self):
        listener = self.listeners[0]
        for behavior, variation in (('ACT_02', 'ACT_02.photo_slide'), ('ACT_03', 'ACT_03.device_checking'), (None, None)):
            with self.subTest(behavior=behavior):
                original = self.result(listener, behavior, variation)
                _, commands, trace = self.map_yawn(listener, 50.0, original, disengaged=behavior is not None)
                self.assertEqual(commands, original[1])
                self.assertEqual(trace.intended_trigger, 'during_speech')

    def test_sustained_weak_delivery_moves_only_gaze_then_refocuses(self):
        scheduler = self.scheduler
        listener = self.listeners[0]
        listener.agent.profile.topic_interest = .35
        listener.agent.state.E = -.22
        scheduler.ordinary_speech = (21.0, 40.0, 10, 0)
        scheduler.ordinary_weak_samples = 3
        evidence = SimpleNamespace(step=1, is_quiet=False,
            context=SimpleNamespace(client_time_s=40.0, current_slide_index=0, utterance_position='during_speech'),
            metrics=SimpleNamespace())

        _, commands, _ = scheduler._add_attention_glance(listener, evidence, 40.0, self.result(listener, None, None))
        self.assertEqual([(c.layer, c.action_id) for c in commands],
                         [('GazeHead', 'gaze_head.presenter_attention_drift')])

        evidence.context.client_time_s = 41.0
        evidence.metrics.supported_point = True
        evidence.metrics.avg_confidence = .90
        _, commands, _ = scheduler._add_attention_glance(listener, evidence, 41.0, self.result(listener, None, None))
        self.assertEqual([(c.layer, c.action_id) for c in commands],
                         [('GazeHead', 'gaze_head.presenter_attention_return')])

    def test_ordinary_speech_without_weak_delivery_does_not_trigger_glance(self):
        listener = self.listeners[0]
        listener.agent.state.E = -.30
        self.scheduler.ordinary_speech = (21.0, 40.0, 10, 0)
        self.scheduler.ordinary_weak_samples = 2
        evidence = SimpleNamespace(step=1, is_quiet=False,
            context=SimpleNamespace(client_time_s=40.0, current_slide_index=0, utterance_position='during_speech'),
            metrics=SimpleNamespace())
        _, commands, _ = self.scheduler._add_attention_glance(listener, evidence, 40.0,
                                                             self.result(listener, None, None))
        self.assertEqual(commands, [])

    def test_strong_head_shake_is_room_capped_and_excludes_rx19_for_the_same_point(self):
        from strong_reactions import SLOW_SHAKE

        scheduler = self.scheduler
        first, second = self.listeners[:2]
        first.agent.state.V = second.agent.state.V = -.6
        evidence = SimpleNamespace(step=1, is_quiet=False,
            context=SimpleNamespace(client_time_s=40.0, current_slide_index=0, utterance_position='utterance_boundary'),
            metrics=SimpleNamespace(logical_contradiction=True, avg_confidence=.95))

        def candidate(listener, at):
            result = self.result(listener, 'EM_05', 'EM_05.restrained_disagreement')
            result[2].intended_trigger = 'logical_contradiction'
            return scheduler.strong_reactions.apply(scheduler, listener, evidence, at, result, (None, 0))[1]

        first_commands = candidate(first, 40.0)
        self.assertEqual([(c.selected_variation_id, c.duration) for c in first_commands if c.layer == 'Body'],
                         [(SLOW_SHAKE, 6.6)])
        self.assertFalse(any(c.layer == 'Face' and c.agent_id == first.agent.agent_id for c in first_commands))
        self.assertFalse(any(c.selected_variation_id.startswith(('RX_19', 'RX_24')) for c in candidate(second, 40.5)))
        scheduler.last_publish_step = evidence.step = 2
        evidence.context.client_time_s = 100.0
        self.assertFalse(any(c.selected_variation_id == SLOW_SHAKE for c in candidate(second, 100.0)))


if __name__ == '__main__':
    unittest.main()
