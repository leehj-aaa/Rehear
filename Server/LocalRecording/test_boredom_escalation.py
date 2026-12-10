import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch
from uuid import uuid4

import server


class BoredomEscalationTests(unittest.TestCase):
    """Persistent boredom shows in order: a fidget, then a yawn, then one listener nods off."""

    def setUp(self):
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        from odi.EVC import pipeline
        from odi.EVC.schema import SmartStartOptions
        from odi.EVC.state_engine import initialize_audiences
        agents = initialize_audiences(SmartStartOptions(presentation_title='Bored', audience_count=10), 7)
        self.scheduler = pipeline.AudienceReactionScheduler(agents, 7, .5, .5)
        self.listeners = list(self.scheduler.listeners.values())
        self.scheduler.last_publish_step = 1
        self.scheduler.yawn_speech_seconds = 8.0
        self.scheduler.speech_pace.rate = .85

    def evidence(self, now, quiet=False):
        return SimpleNamespace(step=1, is_quiet=quiet,
            context=SimpleNamespace(client_time_s=now, utterance_position='during_speech'),
            metrics=SimpleNamespace(word_count=7, avg_confidence=.95, duration_s=1.5))

    def result(self, listener, behavior=None, variation=None):
        from odi.EVC.schema import BehaviorChoice, UnityCommand
        commands = [UnityCommand(agent_id=listener.agent.agent_id, start_time=50.0, layer='Body',
                                 action_id='body.' + variation.split('.')[1], duration=3.0, sync_group=uuid4(),
                                 selected_behavior_id=behavior, selected_variation_id=variation,
                                 priority=50, blend_mode='additive', intensity=.6)] if behavior else []
        decision = SimpleNamespace(no_op_reason='no_core_candidate', action_overlay=BehaviorChoice(
            behavior_id=behavior, variation_id=variation, probability=1.0) if behavior else None)
        trace = SimpleNamespace(input_feature_code='evc_state', intended_trigger='during_speech',
                                mapping_rule_id=[], trigger_threshold={})
        return decision, commands, trace

    def bored(self, listener, now, seconds):
        listener.agent.state.E = -.65
        self.scheduler.yawn_low_energy[listener.agent.agent_id] = (now - seconds, now, 8)

    def step(self, listener, now, result):
        result = self.scheduler._map_boredom_yawn(listener, self.evidence(now), now, result)
        return self.scheduler._map_boredom_drowsy(listener, self.evidence(now), now, result)

    def test_the_first_sign_of_boredom_stays_a_fidget_and_the_next_is_a_yawn(self):
        first, second = self.listeners[:2]
        self.bored(first, 50.0, 20); self.bored(second, 80.0, 20)
        _, commands, _ = self.step(first, 50.0, self.result(first, 'ACT_05', 'ACT_05.seat_adjust'))
        self.assertEqual([c.selected_variation_id for c in commands], ['ACT_05.seat_adjust'])
        self.assertEqual(self.scheduler.boredom_fidgets, 1)
        _, commands, trace = self.step(second, 80.0, self.result(second, 'ACT_06', 'ACT_06.small_stretch'))
        self.assertEqual(commands[0].selected_behavior_id, 'ACT_12')
        self.assertEqual(trace.intended_trigger, 'sustained_boredom_yawn')

    def test_same_listener_can_yawn_then_nod_off_if_boredom_continues(self):
        sleepy, other = self.listeners[:2]
        self.scheduler.boredom_fidgets, self.scheduler.last_fidget = 1, 50.0
        self.bored(sleepy, 70.0, 20)
        _, yawn, _ = self.step(sleepy, 70.0, self.result(sleepy))
        self.assertEqual([c.selected_behavior_id for c in yawn], ['ACT_12'])
        self.bored(sleepy, 95.0, 45)
        decision, commands, trace = self.step(sleepy, 95.0, self.result(sleepy))
        self.assertEqual([(c.selected_variation_id, c.action_id, c.layer) for c in commands],
                         [('ACT_04.drowsy_nod', 'body.drowsy_nod', 'Body')])
        self.assertAlmostEqual(commands[0].duration, 4.5)
        self.assertEqual((sleepy.action, trace.intended_trigger), ('ACT_04', 'sustained_boredom_drowsy'))
        self.assertIsNone(decision.no_op_reason)
        self.bored(other, 105.0, 60)
        self.assertEqual(self.step(other, 105.0, self.result(other))[1], [])
        self.scheduler.last_yawn = 130.0
        self.bored(other, 151.0, 60)
        self.assertEqual([c.selected_behavior_id for c in self.step(other, 151.0, self.result(other))[1]], ['ACT_04'])

    def test_no_drowsy_nod_without_the_earlier_steps_or_when_the_room_recovers(self):
        sleepy = self.listeners[0]
        cases = {
            'no yawn yet': dict(),
            'too early in the talk': dict(yawn_at=45.0, now=70.0),
            'right after the yawn': dict(yawn_at=95.0, now=105.0),
            'boredom lapsed': dict(yawn_at=80.0, now=170.0),
            'listener only briefly low': dict(yawn_at=80.0, now=105.0, low=12),
            'listener engaged': dict(yawn_at=80.0, now=105.0, engaged=True),
        }
        for label, case in cases.items():
            with self.subTest(label=label):
                self.setUp()
                sleepy = self.listeners[0]
                now = case.get('now', 105.0)
                if 'yawn_at' in case:
                    self.scheduler.last_yawn = case['yawn_at']
                self.bored(sleepy, now, case.get('low', 35))
                if case.get('engaged'): sleepy.agent.state.E = .40
                result = self.scheduler._map_boredom_drowsy(sleepy, self.evidence(now), now, self.result(sleepy))
                self.assertEqual(result[1], [])
                self.assertEqual(self.scheduler.last_drowsy, float('-inf'))

    def test_long_opening_silence_can_escalate_without_prior_speech(self):
        listener = self.listeners[0]
        self.scheduler.yawn_speech_seconds = 0.
        listener.agent.state.E = -.65
        for now, expected in ((12., None), (25., 'ACT_12'), (38., None), (46., 'ACT_04')):
            self.scheduler.room_quiet_seconds = listener.quiet_seconds = now
            evidence = self.evidence(now, quiet=True)
            if expected:
                actor = listener.agent.agent_id
                self.scheduler.closed_posture_listeners.add(actor)
                held_pose = self.result(listener)
                result = self.scheduler._map_boredom_yawn(listener, evidence, now, held_pose)
                self.assertIs(self.scheduler._map_boredom_drowsy(listener, evidence, now, result), held_pose)
                self.scheduler.closed_posture_listeners.remove(actor)
            result = self.scheduler._map_boredom_yawn(listener, evidence, now, self.result(listener))
            _, commands, trace = self.scheduler._map_boredom_drowsy(listener, evidence, now, result)
            self.assertEqual([c.selected_behavior_id for c in commands], [expected] if expected else [])
            if expected:
                self.assertEqual(trace.input_feature_code, 'prolonged_silence')

    def test_flat_pitch_is_separate_from_speaking_speed_and_resets_on_important_content(self):
        from live_pace import SpeechPace
        pace = SpeechPace()
        self.scheduler.speech_pace = pace
        for now in (3., 6., 9., 12.):
            evidence = self.evidence(now)
            evidence.context.current_slide_index = 0
            evidence.metrics = SimpleNamespace(word_count=7, avg_confidence=.94, duration_s=3., pause_total_s=0.,
                pause_count=0, filler_count=0, repeated_word_count=0, pitch_center_st=94., pitch_spread_st=1.6)
            pace.observe(evidence)
        self.assertGreater(pace.rate, pace.SLOW_MAX)
        self.assertTrue(self.scheduler._flat_delivery(evidence))
        evidence.metrics.recording_cue = 'key_evidence'
        pace.observe(evidence)
        self.assertFalse(self.scheduler._flat_delivery(evidence))

    def test_periodic_pcm_has_a_pitch_but_silent_pcm_does_not(self):
        from array import array
        import math
        from pathlib import Path
        import tempfile
        import wave
        from segment_transcription import voiced_audio_features
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'pitch.wav'
            rate = 16000
            words = [SimpleNamespace(start=0., end=1.)]
            for amplitude in (2800, 0):
                samples = array('h', (int(amplitude * math.sin(2 * math.pi * 150 * i / rate)) for i in range(rate)))
                with wave.open(str(path), 'wb') as stream:
                    stream.setparams((1, 2, rate, 0, 'NONE', 'not compressed'))
                    stream.writeframes(samples.tobytes())
                _, center, spread = voiced_audio_features(path, words)
                if amplitude:
                    self.assertAlmostEqual(center, 12 * math.log2(150), delta=.25)
                    self.assertLess(spread, .2)
                else:
                    self.assertIsNone(center)

    def test_normal_delivery_with_sustained_low_engagement_emits_only_mild_disengagement(self):
        from odi.EVC.reaction_scheduler import Evidence, ReactionRequest
        from odi.EVC.schema import AudienceState, SegmentContext, SpeechMetrics

        session = uuid4()
        observed = {}
        for step, now in enumerate(range(3, 180, 3), 1):
            for index, listener in enumerate(self.listeners):
                listener.agent.state = AudienceState(E=-.75 if index in (0, 4) else -.4, V=-.3, C=-.65)
            context = SegmentContext(client_time_s=now, utterance_position='during_speech')
            metrics = SpeechMetrics(duration_s=3, word_count=7, speech_rate_wps=2.33, avg_confidence=.9,
                                    pause_count=0, pause_total_s=0, filler_count=0, repeated_word_count=0,
                                    vocal_delivery_score=0)
            metrics = metrics.model_copy(update={'assessable_speech': True, 'recording_intelligible': True})
            self.scheduler.publish(Evidence(step, AudienceState(E=-.38, V=-.2, C=-.32), context, metrics, ''))
            for frame in range(22):
                response = self.scheduler.tick(session, ReactionRequest(
                    request_id=uuid4(), client_time_s=now + frame * .12))
                for command in response.commands:
                    if command.layer != 'Body':
                        continue
                    family = self.scheduler.DISENGAGEMENT_FAMILIES.get(command.selected_behavior_id)
                    if family:
                        observed.setdefault(command.agent_id, []).append(
                            (command.start_time, command.selected_behavior_id, response.study_decision.intended_trigger))

        self.assertGreater(len(observed), 1)
        for when, behavior, trigger in (item for actions in observed.values() for item in actions):
            self.assertGreaterEqual(when, self.scheduler.MILD_EVIDENCE_SECONDS)
            self.assertIn(behavior, {'ACT_03', 'ACT_05', 'ACT_06', 'ACT_07',
                                     *(f'DX_{index:02d}' for index in range(1, 7))})
            self.assertEqual(trigger, 'sustained_low_engagement_fidget')

    def test_off_task_choices_respect_the_table_and_depth_of_disengagement(self):
        from live_reserved_evaluation import _desk_is_free

        scheduler = self.scheduler
        free = next(listener for listener in self.listeners
                    if listener.agent.profile.row != 'rear' and _desk_is_free(scheduler, listener.agent))
        rear = next(listener for listener in self.listeners if listener.agent.profile.row == 'rear')
        original = scheduler.OFF_TASK_CLIPS
        scheduler.OFF_TASK_CLIPS = tuple(clip for clip in original if clip[0] == 'DX_04.cheek_slump')
        scheduler.off_task_recent.update({clip[0]: 27 for clip in scheduler.BOREDOM_FIDGET_CLIPS})
        with patch.object(type(scheduler), '_off_task_assets_available', return_value=True):
            for listener, low_time, expected_slump in ((rear, 25, False), (free, 18, False), (free, 24, True)):
                scheduler.last_mild_fidget = float('-inf')
                scheduler.last_mild_actor = None
                scheduler.last_salient_action = float('-inf')
                listener.agent.cooldowns.clear()
                listener.action_until = 0
                listener.agent.state.E = -.32
                actor = listener.agent.agent_id
                scheduler.last_device_check[actor] = 49.0
                scheduler.low_attention.clear()
                scheduler.low_attention[actor] = 50.0 - low_time, 50.0, 8
                commands = scheduler._add_mild_disengagement(
                    listener, self.evidence(50.0), 50.0, self.result(listener))[1]
                self.assertEqual(any(cmd.selected_variation_id == 'DX_04.cheek_slump' for cmd in commands),
                                 expected_slump)

    def test_a_brief_acknowledgment_preserves_the_episode_but_a_key_point_resets_it(self):
        listener = self.listeners[0]
        listener.agent.state.E = -.35
        for now in (22.0, 25.0, 28.0, 31.0):
            self.scheduler._track_low_attention(listener, self.evidence(now))
        actor = listener.agent.agent_id
        episode = self.scheduler.low_attention[actor]
        self.assertGreaterEqual(episode[2], 4)
        acknowledgment = self.evidence(32.0)
        acknowledgment.metrics.speech_point = 'understood'
        self.scheduler._track_low_attention(listener, acknowledgment)
        self.assertEqual(self.scheduler.low_attention[actor], episode)
        self.assertEqual(self.scheduler._add_mild_disengagement(
            listener, acknowledgment, 32.0, self.result(listener))[1], [])
        key_point = self.evidence(33.0)
        key_point.metrics.recording_cue = 'key_claim'
        self.scheduler._track_low_attention(listener, key_point)
        self.assertNotIn(actor, self.scheduler.low_attention)
        subsequent = self.evidence(34.0)
        self.scheduler._track_low_attention(listener, subsequent)
        self.assertEqual(self.scheduler._add_mild_disengagement(
            listener, subsequent, 34.0, self.result(listener))[1], [])

    def test_prolonged_ordinary_speech_caps_positive_engagement_until_a_key_point(self):
        from odi.EVC.reaction_scheduler import Evidence
        from odi.EVC.schema import AudienceState, SegmentContext, SpeechMetrics

        def capture(step, now, cue=''):
            return Evidence(step, AudienceState(E=.35, C=.20, V=.10),
                SegmentContext(client_time_s=now, utterance_position='during_speech'),
                SpeechMetrics(duration_s=3, word_count=7, avg_confidence=.9, speech_rate_wps=7/3,
                    pause_count=0, pause_total_s=0, filler_count=0, repeated_word_count=0,
                    vocal_delivery_score=.30).model_copy(
                    update={'recording_cue': cue}), '')

        for step, now in enumerate((4, 7, 10), 1):
            early = capture(step, now)
            self.assertIs(self.scheduler._limit_ordinary_engagement(early), early)
        sustained = self.scheduler._limit_ordinary_engagement(capture(4, 13))
        self.assertEqual(sustained.delta.E, self.scheduler.ORDINARY_ENGAGEMENT_MAX)
        self.assertEqual((sustained.delta.C, sustained.delta.V), (.20, .10))

        important = capture(5, 16, 'key_claim')
        self.assertIs(self.scheduler._limit_ordinary_engagement(important), important)
        after = capture(6, 19)
        self.assertIs(self.scheduler._limit_ordinary_engagement(after), after)

    def test_device_check_rearms_after_a_new_stretch_of_disengagement(self):
        listener = self.listeners[0]
        self.bored(listener, 40.0, 18.0)
        self.assertTrue(self.scheduler._device_check_eligible(listener))
        self.scheduler.last_device_check[listener.agent.agent_id] = 40
        self.bored(listener, 100.0, 78.0)
        self.assertFalse(self.scheduler._device_check_eligible(listener))
        # A key point ends the boredom evidence, even if the state has not recovered yet.
        evidence = self.evidence(101.0)
        evidence.metrics.speech_point = 'understood'
        self.scheduler._update_boredom_evidence(listener, evidence)
        self.assertFalse(self.scheduler._device_check_eligible(listener))
        self.bored(listener, 112.0, 10.0)
        self.assertTrue(self.scheduler._device_check_eligible(listener))


if __name__ == '__main__':
    unittest.main()
