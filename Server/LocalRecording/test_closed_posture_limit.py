import os
import unittest
from unittest.mock import patch
from uuid import uuid4

from fastapi.testclient import TestClient

import server


class ClosedPostureLimitTests(unittest.TestCase):
    def test_long_silence_closes_only_part_of_the_room(self):
        """The staged quiet reactions stay; the room as a whole does not turn away."""
        with (patch.object(server, 'load_settings'), patch.dict(os.environ, {'TYPESAFE_API_KEY': 'fixture-key'}),
              patch('live_audience_reply.typecast_key', return_value='')):
            app = server.create_app(server.ROOT / 'Builds/ServerReview/sushisite/sushi-fast', live_evaluator='jev')
        path = '/odi/xreal_rehear/evc'
        with TestClient(app) as client:
            start = client.post(path + '/smart-start', data={'presentation_title': 'Silent presentation',
                                'audience_count': 10, 'seed': 7, 'independent_reactions': 'true'})
            self.assertEqual(start.status_code, 200, start.text)
            session = start.json()
            session_path = f"{path}/sessions/{session['session_id']}"
            headers = {'X-EVC-Session-Token': session['session_token']}
            closed, triggers = set(), []
            # 22 captures of 2.5 s: the 56 s silent rehearsal that closed nine listeners.
            for step in range(22):
                timestamp = 4.5 + 2.5 * step
                update = client.post(path + '/update', headers=headers,
                    data={'session_id': session['session_id'], 'request_id': str(uuid4()), 'expected_step': step,
                          'client_time_s': timestamp, 'quiet_seconds': 2.5, 'utterance_position': 'silence_or_pause'})
                self.assertEqual(update.status_code, 200, update.text)
                for index in range(13):
                    poll = client.post(session_path + '/reactions', headers=headers,
                                       json={'request_id': str(uuid4()), 'client_time_s': timestamp + .18 * index})
                    self.assertEqual(poll.status_code, 200, poll.text)
                    payload = poll.json()
                    trigger = (payload.get('study_decision') or {}).get('intended_trigger', '')
                    for command in payload['commands']:
                        if command['layer'] == 'Body':
                            # Unity can hold a closed listener after the scheduler moves on, so count
                            # everyone who closed during the silence rather than the latest poses.
                            if command['selected_variation_id'] == 'EM_07.closed_posture_negative':
                                self.assertNotIn(command['agent_id'], closed)
                                closed.add(command['agent_id'])
                            if trigger.startswith('sustained_quiet_'):
                                triggers.append((trigger, command['selected_variation_id']))
            self.assertEqual(triggers[:2], [('sustained_quiet_check', 'AL_02.slight_head_tilt_check'),
                                            ('sustained_quiet_disengagement', 'EM_07.closed_posture_negative')])
            self.assertEqual(len(closed), 3, sorted(closed))
            client.delete(session_path, headers=headers)


if __name__ == '__main__':
    unittest.main()
