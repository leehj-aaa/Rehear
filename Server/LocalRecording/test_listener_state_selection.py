from types import SimpleNamespace
import unittest
from unittest.mock import patch

from listener_state_selection import choose_dominant_axis, classify_level, level_affinity
import server


class ListenerStateSelectionTests(unittest.TestCase):
    def test_middle_state_cannot_displace_an_active_axis(self):
        self.assertEqual(choose_dominant_axis(SimpleNamespace(E=.33, V=.10, C=.34)), ('C', 'positive'))
        self.assertEqual(choose_dominant_axis(SimpleNamespace(E=.34, V=.10, C=-.33), 'C'), ('E', 'positive'))
        self.assertEqual(choose_dominant_axis(SimpleNamespace(E=.33, V=.10, C=-.33)), (None, None))

    def test_active_near_ties_follow_direction_and_previous_axis_rules(self):
        self.assertEqual(choose_dominant_axis(SimpleNamespace(E=.42, V=-.40, C=-.35), 'E'), ('C', 'negative'))
        self.assertEqual(choose_dominant_axis(SimpleNamespace(E=.42, V=.40, C=.35), 'V'), ('V', 'positive'))
        self.assertEqual(choose_dominant_axis(SimpleNamespace(E=.42, V=.40, C=.35)), ('E', 'positive'))

    def test_level_and_affinity_share_boundaries(self):
        self.assertEqual(classify_level(.34), 'high')
        self.assertEqual(classify_level(-.34), 'low')
        self.assertEqual(level_affinity('high', .34), 0.0)
        self.assertEqual(level_affinity('low', -.34), 0.0)
        self.assertEqual(level_affinity('mid', .34), 0.0)
        self.assertEqual(level_affinity('mid', -.34), 0.0)
        self.assertEqual(level_affinity('mid', 0.0), 1.0)
        self.assertAlmostEqual(level_affinity('mid', .17), 0.5)
        self.assertAlmostEqual(level_affinity('mid', -.17), 0.5)
        self.assertEqual(level_affinity('mid', .50), 0.0)
        self.assertGreater(level_affinity('high', .35), 0.0)
        self.assertEqual(level_affinity('high', 1.0), 1.0)
        self.assertEqual(level_affinity('low', -1.0), 1.0)

    def test_local_app_uses_the_same_selector_for_candidates_and_state_changes(self):
        backend = server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast'
        with patch.object(server, 'load_settings'):
            server.create_app(backend, live_evaluator='qwen')

        from odi.EVC import behavior_engine, reaction_scheduler

        self.assertIs(behavior_engine.choose_dominant_axis, choose_dominant_axis)
        self.assertIs(reaction_scheduler.choose_dominant_axis, choose_dominant_axis)
        self.assertIs(behavior_engine.level_affinity, level_affinity)
