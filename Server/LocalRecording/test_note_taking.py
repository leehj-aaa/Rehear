"""Regression checks for speech-contingent handwriting and typing."""
import asyncio
from pathlib import Path
import sys
from types import SimpleNamespace as NS
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'Builds/ServerReview/sushisite/sushi-fast'))
from note_taking import (add_note_taking, completed_recording_detail, explains_a_method,
                         install_recording_evidence, preferred_recorder)


class RecordingTests(unittest.TestCase):
    def test_completed_detail_across_short_captures(self):
        for latest, thought, expected in (
            ('줄었습니다.', '기존 방식과 비교해 평균 대기 시간이 2초 줄었습니다.', 'result'),
            ('분리했습니다.', '두 사람의 음성이 겹치지 않도록 마이크 채널을 분리했습니다.', 'method_detail'),
            ('줄었는데.', '기존 방식과 비교해 평균 대기 시간이 2초 줄었는데.', ''),
            ('감소했습니까?', '기존 방식과 비교해 평균 대기 시간이 얼마나 감소했습니까?', ''),
            ('설명하겠습니다.', '다음에는 참여자 설문 내용에 대해 설명하겠습니다.', ''),
        ):
            with self.subTest(latest=latest):
                self.assertEqual(expected, completed_recording_detail(latest, thought))

    def test_sustained_method_explanation_requires_specific_context(self):
        details = '각 구간에서 관찰한 참가자의 행동을 시간 순서에 따라 비교해서 정리한 값이고'
        self.assertTrue(explains_a_method('정리한 값이고', details, 'Methods'))
        self.assertFalse(explains_a_method('정리한 값이고', details, 'Orientation'))
        self.assertFalse(explains_a_method('정리한 값이고', '설문을 정리한 값이고', 'Methods'))

    def setup_case(self, cue='result', index=4):
        listeners = {}
        for i in range(10):
            agent = NS(agent_id=f'audience_{i+1:02}', profile=NS(has_laptop=i<4),
                       state=NS(C=.6, E=.6), cooldowns={}, last_body_command_time=-1000)
            listeners[agent.agent_id] = NS(agent=agent, action_until=0, last_recovery=-1000, action=None)
        scheduler = NS(listeners=listeners, last_note_time=-1000, RECOVERY_DURATION=4.1)
        listener = list(listeners.values())[index]
        evidence = NS(is_quiet=False, clear_speech=True, metrics=NS(recording_cue=cue),
                      context=NS(client_time_s=20, utterance_position='during_speech'))
        result = NS(action_overlay=None, no_op_reason='baseline'), [], NS(trigger_threshold={})
        return scheduler, listener, evidence, result

    def emit(self, case, now=21):
        s,l,e,r = case
        return add_note_taking(s,l,e,now,r,NS,NS)

    def test_key_points_allow_correct_prop(self):
        for cue in ('definition','key_claim','key_evidence','result','summary'):
            for index,variation in ((0,'ACT_01.laptoptyping'),(4,'ACT_09.note_taking')):
                with self.subTest(cue=cue,index=index):
                    _, commands, trace = self.emit(self.setup_case(cue,index))
                    self.assertEqual([c.selected_variation_id for c in commands],[variation])
                    self.assertEqual(trace.intended_trigger,cue)

    def test_no_cue_blocks_dense_clear_positive_speech(self):
        for cue in ('','none','transition','ordinary_detail'):
            for index in (0,4):
                self.assertFalse(self.emit(self.setup_case(cue,index))[1])

    def test_opening_allows_concrete_evidence_but_not_an_ordinary_introductory_claim(self):
        for cue, should_record in (('key_claim', False), ('definition', False),
                                   ('key_evidence', True), ('result', True), ('list_structure', True)):
            with self.subTest(cue=cue):
                case = self.setup_case(cue=cue)
                case[2].context.client_time_s = 17.58
                self.assertEqual(bool(self.emit(case, now=18.97)[1]), should_record)

    def test_followed_explanations_require_fresh_evidence_and_an_available_prop(self):
        from note_taking import FOLLOWED_EXPLANATION, FOLLOWED_EXPLANATION_ROOM_GAP

        for blocked in ('no_prop', 'room_cooldown', 'busy', 'unclear', 'confusion', 'separate_response',
                        'unlinked', 'disengaged', 'stale'):
            with self.subTest(blocked=blocked):
                scheduler, listener, evidence, result = self.setup_case(cue='', index=7 if blocked == 'no_prop' else 0)
                evidence.metrics.understood_point = blocked != 'unclear'
                evidence.metrics.recording_intelligible = True
                evidence.metrics.semantic_confusion = blocked == 'confusion'
                evidence.metrics.separate_response = blocked == 'separate_response'
                if blocked == 'room_cooldown':
                    scheduler.last_note_time = 21 - FOLLOWED_EXPLANATION_ROOM_GAP + .1
                if blocked == 'busy':
                    listener.action_until = 22
                if blocked == 'unlinked':
                    scheduler.WEIGHT_STUDY_EVIDENCE_BY_DURATION = False
                if blocked == 'disengaged':
                    listener.agent.state.E = -.2
                if blocked == 'stale':
                    evidence.context.client_time_s = 15
                self.assertFalse(add_note_taking(scheduler, listener, evidence, 21, result,
                                                 NS, NS, cue=FOLLOWED_EXPLANATION)[1])

    def test_missing_cue_fails_closed(self):
        case=self.setup_case();del case[2].metrics.recording_cue
        self.assertFalse(self.emit(case)[1])

    def test_spoken_definition_can_be_recorded_after_a_short_pause(self):
        case = self.setup_case(cue='definition')
        _, listener, evidence, _ = case
        listener.agent.state = NS(C=.04, E=.05)
        evidence.context.utterance_position = 'silence_or_pause'
        evidence.metrics.recording_intelligible = True
        _, commands, _ = self.emit(case)
        self.assertEqual([c.selected_variation_id for c in commands], ['ACT_09.note_taking'])

    def test_stale_or_future_evidence_rejected(self):
        for now in (19,25.01,90):
            for index in (0,4):self.assertFalse(self.emit(self.setup_case(index=index),now)[1])

    def test_busy_confused_disengaged_quiet_and_unclear_do_not_record(self):
        for key in ('busy','recovery','confused','disengaged','quiet','unclear','pause'):
            for index in (0,4):
                c=self.setup_case(index=index);s,l,e,r=c
                if key=='busy':l.action_until=25
                if key=='recovery':l.last_recovery=20
                if key=='confused':l.agent.state.C=-.2
                if key=='disengaged':l.agent.state.E=-.3
                if key=='quiet':e.is_quiet=True
                if key=='unclear':e.clear_speech=False
                if key=='pause':e.context.utterance_position='silence_or_pause'
                self.assertFalse(self.emit(c)[1],key)

    def test_listener_without_notebook_not_selected(self):
        self.assertFalse(self.emit(self.setup_case(index=7))[1])

    def test_handwriting_has_priority_after_a_gap_and_starts_before_expiry(self):
        scheduler, _, evidence, _ = self.setup_case(cue='method_detail')
        for index, listener in enumerate(scheduler.listeners.values()):
            listener.next_at = index
        writer = preferred_recorder(scheduler, evidence, 22.8, cue='method_detail')
        self.assertFalse(writer.agent.profile.has_laptop)
        result = NS(action_overlay=None, no_op_reason=None), [], NS(trigger_threshold={})
        _, [command], _ = self.emit((scheduler, writer, evidence, result), now=22.8)
        self.assertLessEqual(command.start_time, 22.9)
        self.assertEqual(scheduler.last_handwriting_time, 22.8)
        self.assertIsNone(preferred_recorder(scheduler, evidence, 23.1, cue='method_detail'))

    def test_next_method_detail_can_go_to_a_typist_after_handwriting(self):
        scheduler, _, evidence, _ = self.setup_case(cue='method_detail')
        for index, listener in enumerate(scheduler.listeners.values()):
            listener.next_at = index
        scheduler.last_note_time = scheduler.last_handwriting_time = 10.0
        scheduler.last_recording_was_typing = False
        evidence.step = 4
        typist = preferred_recorder(scheduler, evidence, 20.2, cue='method_detail')
        self.assertIsNotNone(typist)
        self.assertTrue(typist.agent.profile.has_laptop)

    def test_same_point_can_have_two_typists_and_two_handwriters(self):
        scheduler, _, evidence, _ = self.setup_case(index=0)
        evidence.step = 4
        listeners = list(scheduler.listeners.values())
        instruments = []
        starts, ends = [], []
        for index in (0, 4, 1, 5):
            result = NS(action_overlay=None, no_op_reason=None), [], NS(trigger_threshold={})
            _, commands, _ = self.emit((scheduler, listeners[index], evidence, result), now=21 + .35 * len(starts))
            command, = commands
            instruments.append(command.selected_variation_id)
            starts.append(command.start_time)
            ends.append(command.start_time + command.duration)
        self.assertCountEqual(instruments, ['ACT_01.laptoptyping'] * 2 + ['ACT_09.note_taking'] * 2)
        self.assertLess(max(starts), min(ends))
        result = NS(action_overlay=None, no_op_reason=None), [], NS(trigger_threshold={})
        self.assertFalse(self.emit((scheduler, listeners[6], evidence, result), now=22.5)[1])

    def test_each_eligible_listener_records_at_their_evaluation_time(self):
        from live_speech_point import add_speech_point

        scheduler, _, evidence, _ = self.setup_case(index=0)
        evidence.step = scheduler.last_publish_step = 4
        evidence.metrics.speech_point = 'recording'
        evidence.metrics.recording_intelligible = True
        scheduler.last_speech_point_step = 0
        scheduler.last_transient = scheduler.last_evaluation_end = -1000
        scheduler.TRANSIENT_ROOM_GAP = 1
        scheduler.speech_slide_reference = None
        listeners = list(scheduler.listeners.values())
        commands = []
        for poll, index in enumerate((0, 4, 1, 5, 6)):
            now = 21.0 + poll * .10
            result = NS(action_overlay=None, no_op_reason=None), [], NS(trigger_threshold={})
            _, emitted, _ = add_speech_point(scheduler, listeners[index], evidence, now, result)
            if emitted:
                command, = emitted
                self.assertGreater(command.start_time, now)
                self.assertLess(command.start_time - now, 1.0)
                self.assertAlmostEqual(listeners[index].action_until, command.start_time + command.duration)
                commands.append(command)

        self.assertCountEqual([c.selected_variation_id for c in commands],
                              ['ACT_01.laptoptyping'] * 2 + ['ACT_09.note_taking'] * 2)
        writing_durations = [c.duration for c in commands if c.selected_behavior_id == 'ACT_09']
        self.assertNotEqual(*writing_durations)
        typing_durations = [c.duration for c in commands if c.selected_behavior_id == 'ACT_01']
        self.assertNotEqual(*typing_durations)
        self.assertEqual(len({c.agent_id for c in commands}), 4)
        self.assertLess(max(c.start_time for c in commands), min(c.start_time + c.duration for c in commands))

    def test_shared_cooldown_and_no_replay(self):
        c=self.setup_case();self.assertTrue(self.emit(c)[1]);s,l,e,_=c
        other=list(s.listeners.values())[0]
        r=NS(action_overlay=None,no_op_reason=None),[],NS(trigger_threshold={})
        self.assertFalse(add_note_taking(s,other,e,22,r,NS,NS)[1])
        r=NS(action_overlay=None,no_op_reason=None),[],NS(trigger_threshold={})
        self.assertFalse(add_note_taking(s,l,e,80,r,NS,NS)[1])

    def test_result_can_be_recorded_while_another_listener_is_still_reacting(self):
        from live_speech_point import add_speech_point

        for index, expected in ((0, 'ACT_01'), (4, 'ACT_09'), (8, None)):
            with self.subTest(index=index):
                scheduler, listener, evidence, result = self.setup_case(index=index)
                evidence.step = scheduler.last_publish_step = 4
                evidence.context.utterance_position = 'utterance_boundary'
                evidence.metrics.speech_point = 'recording'
                evidence.metrics.recording_intelligible = True
                scheduler.last_speech_point_step = 0
                scheduler.last_transient = 20.2
                scheduler.last_evaluation_end = 22.5
                scheduler.TRANSIENT_ROOM_GAP = 1.5
                scheduler.speech_slide_reference = None
                now = 20.6
                _, commands, trace = add_speech_point(scheduler, listener, evidence, now, result)
                self.assertEqual([command.selected_behavior_id for command in commands], [expected] if expected else [])
                if commands:
                    self.assertGreater(commands[0].start_time, now)
                    self.assertLess(commands[0].start_time - now, 1.0)
                    self.assertEqual(trace.intended_trigger, 'result')

    def test_recording_duration_changes_with_state_content_and_personal_pace(self):
        for index, bounds in ((0, (5, 14)), (4, (5.7, 16.5))):
            def duration(engagement, clarity, valence, words, actor=None):
                case = self.setup_case(index=index)
                listener, evidence = case[1:3]
                listener.agent.state = NS(E=engagement, C=clarity, V=valence)
                if actor is not None:
                    listener.agent.agent_id = actor
                evidence.metrics.word_count = words
                _, commands, trace = self.emit(case)
                command, = commands
                self.assertEqual(trace.trigger_threshold['recording_duration_sec'], command.duration)
                self.assertAlmostEqual(listener.action_until, command.start_time + command.duration)
                self.assertTrue(bounds[0] <= command.duration <= bounds[1])
                return command.duration

            brief = duration(.15, .1, 0, 4)
            engaged = duration(.9, .8, .7, 4)
            detailed = duration(.9, .8, .7, 24)
            self.assertLess(brief, engaged)
            self.assertLess(engaged, detailed)
            self.assertEqual(duration(.5, .5, .6, 10), duration(.5, .5, -.6, 10))
            personal = [duration(.5, .5, .1, 10, f'audience_0{i}') for i in (1, 2, 3)]
            self.assertGreater(len(set(personal)), 1)
            self.assertEqual(personal[0], duration(.5, .5, .1, 10, 'audience_01'))

    def test_recording_cadence_varies_by_listener_and_still_needs_a_fresh_point(self):
        def attempt(index, age, cue='result'):
            scheduler, listener, evidence, result = self.setup_case(cue=cue, index=index)
            now = 21.0
            listener.agent.cooldowns['ACT_01' if index < 4 else 'ACT_09'] = now - age
            return self.emit((scheduler, listener, evidence, result), now)[1]

        self.assertFalse(attempt(0, 20.0))
        fast = [bool(attempt(index, 30.0)) for index in range(4)]
        self.assertIn(True, fast)
        self.assertIn(False, fast)
        self.assertFalse(attempt(4, 36.0, cue='ordinary_detail'))

    def test_existing_reaction_is_preserved(self):
        c=self.setup_case();c[3][1].append(NS(selected_variation_id='CT_01.comprehension_nod'))
        self.assertIs(self.emit(c),c[3]);self.assertEqual(c[0].last_note_time,-1000)

    def test_cue_survives_evidence_copy_without_another_evaluation(self):
        from odi.EVC.schema import SpeechMetrics
        metrics=SpeechMetrics(duration_s=3,word_count=12,speech_rate_wps=4,pause_count=0,
            pause_total_s=0,filler_count=0,repeated_word_count=0,avg_confidence=.9,vocal_delivery_score=.4)
        calls=[]
        async def evaluate():
            calls.append(1)
            return NS(short_reason='recording_cue:key_evidence',confidence=.9,missing_inputs=[]),metrics,[]
        pipeline=NS(evaluate_presentation_segment=evaluate)
        install_recording_evidence(pipeline);installed=pipeline.evaluate_presentation_segment
        install_recording_evidence(pipeline)
        self.assertIs(installed,pipeline.evaluate_presentation_segment)
        _, annotated, _=asyncio.run(installed())
        self.assertEqual(annotated.model_copy().recording_cue,'key_evidence')
        self.assertEqual(calls,[1])

    def test_low_confidence_and_humor_do_not_create_recording_cue(self):
        from odi.EVC.schema import SpeechMetrics
        metrics=SpeechMetrics(duration_s=3,word_count=12,speech_rate_wps=4,pause_count=0,
            pause_total_s=0,filler_count=0,repeated_word_count=0,avg_confidence=.9,vocal_delivery_score=.4)
        for reason,confidence in [('recording_cue:result',.6),('deliberate_humor',.95),('high_information_density',.95)]:
            async def evaluate():return NS(short_reason=reason,confidence=confidence,missing_inputs=[]),metrics,[]
            pipeline=NS(evaluate_presentation_segment=evaluate);install_recording_evidence(pipeline)
            self.assertEqual(asyncio.run(pipeline.evaluate_presentation_segment())[1].recording_cue,'')

    def test_visual_evidence_reaches_only_the_active_slide(self):
        from odi.EVC.schema import SegmentEvaluation, SlideInfo, SpeechMetrics

        class StudySlide(SlideInfo):
            visual_evidence: str = ''

        slides = [StudySlide(index=0, title='Introduction'), StudySlide(index=1, title='Results')]
        visual = 'The first bar is higher than the second.'
        reader = NS(read=lambda slide: visual if slide.index == 1 else '')
        assessment = SegmentEvaluation(
            move='Results', content=dict.fromkeys(('organization', 'supporting_material', 'central_message', 'cer_validity'), 0),
            delivery=dict.fromkeys(('language_clarity', 'vocal_delivery', 'slide_speech_alignment'), 0),
            segment_note='', short_reason='',
        )
        metrics = SpeechMetrics(duration_s=3, word_count=12, speech_rate_wps=4, pause_count=0, pause_total_s=0,
                                filler_count=0, repeated_word_count=0, avg_confidence=.9, vocal_delivery_score=.4)

        async def evaluate(**kwargs):
            self.assertIs(kwargs['slides'][0], slides[0])
            self.assertEqual(kwargs['slides'][1].model_dump()['visual_evidence'], visual)
            return assessment, metrics, []

        pipeline = NS(evaluate_presentation_segment=evaluate)
        install_recording_evidence(pipeline, slide_visuals=reader)
        result, _, _ = asyncio.run(pipeline.evaluate_presentation_segment(
            slides=slides, context=NS(current_slide_index=1, utterance_position='utterance_end'),
            stt_result=NS(transcript='The first condition took longer, as shown here.'),
        ))
        self.assertEqual(result.short_reason, 'slide_visual_context')
        self.assertEqual(slides[1].visual_evidence, '')

    def test_jev_note_requires_an_explicit_substantive_cue(self):
        from odi.EVC.schema import SpeechMetrics
        metrics = SpeechMetrics(duration_s=3, word_count=12, speech_rate_wps=4, pause_count=0,
            pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.9, vocal_delivery_score=.4)

        async def evaluate():
            return NS(short_reason='', confidence=.95, move='Results', missing_inputs=[],
                      content=NS(central_message=.9, supporting_material=.9)), metrics, []

        pipeline = NS(evaluate_presentation_segment=evaluate)
        install_recording_evidence(pipeline, use_scored_points=True)
        _, annotated, _ = asyncio.run(pipeline.evaluate_presentation_segment())
        self.assertEqual(annotated.recording_cue, '')
        self.assertTrue(annotated.recording_intelligible)

    def test_confusion_on_one_word_can_use_a_completed_stitched_passage(self):
        from odi.EVC.schema import SpeechMetrics

        for tags, confidence, expected in (
            ('confusion_cue:concrete_confusion', .92, False),
            ('confusion_cue:concrete_confusion|content_context:joined_captures', .92, True),
            ('confusion_cue:concrete_confusion|content_context:joined_captures', .40, False),
        ):
            with self.subTest(tags=tags, confidence=confidence):
                metrics = SpeechMetrics(duration_s=1, word_count=1, speech_rate_wps=1, pause_count=0,
                    pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=confidence, vocal_delivery_score=.4)

                async def evaluate(**kwargs):
                    return NS(short_reason=tags, confidence=.9, missing_inputs=[]), metrics, []

                pipeline = NS(evaluate_presentation_segment=evaluate)
                install_recording_evidence(pipeline, use_scored_points=True)
                _, annotated, _ = asyncio.run(pipeline.evaluate_presentation_segment(stt_result=NS(transcript='둘입니다.')))
                self.assertEqual(annotated.semantic_confusion, expected)

    def test_jev_outage_keeps_transcript_and_recovery_uses_real_evaluation(self):
        from jev_provider import DIMENSIONS, EVALUATION_UNAVAILABLE
        from odi.EVC.evaluation import EvaluationProviderError
        from odi.EVC.schema import SegmentContext, SpeechTextResult, SpeechWord

        transcript = 'The alternate method reduced the wait at the entrance.'
        stt_result = SpeechTextResult(transcript=transcript, words=[
            SpeechWord(word=word, start=index * .25, end=index * .25 + .20, confidence=.9)
            for index, word in enumerate(transcript.split())])
        context = SegmentContext(client_time_s=12, utterance_position='utterance_boundary', gaze_delivery_score=.4)
        calls = 0

        async def evaluate(**kwargs):
            nonlocal calls
            calls += 1
            if calls == 1:
                raise EvaluationProviderError('Jev API connection failed or timed out.')
            from odi.EVC.evaluation import compute_speech_metrics
            recovered = NS(short_reason='speech_point:understood', confidence=.95, missing_inputs=[])
            return recovered, compute_speech_metrics(kwargs['stt_result']), []

        pipeline = NS(evaluate_presentation_segment=evaluate)
        install_recording_evidence(pipeline, use_scored_points=True)
        args = dict(stt_result=stt_result, context=context, slides=[])
        fallback, speech, warnings = asyncio.run(pipeline.evaluate_presentation_segment(**args))
        self.assertEqual(fallback.segment_note, transcript)
        self.assertEqual(fallback.short_reason, EVALUATION_UNAVAILABLE)
        self.assertTrue(set(DIMENSIONS) <= set(fallback.missing_inputs))
        self.assertEqual(fallback.delivery.gaze_delivery, .4)
        self.assertEqual(warnings, [EVALUATION_UNAVAILABLE])
        self.assertEqual(speech.speech_point, '')
        self.assertFalse(speech.hesitation_only)
        recovered, speech, warnings = asyncio.run(pipeline.evaluate_presentation_segment(**args))
        self.assertEqual(recovered.short_reason, 'speech_point:understood')
        self.assertEqual(speech.speech_point, 'understood')
        self.assertEqual(warnings, [])

    def test_accuracy_claim_requires_a_rationale_and_no_validation_context(self):
        from odi.EVC.schema import SpeechMetrics
        metrics = SpeechMetrics(duration_s=2, word_count=7, speech_rate_wps=3.5, pause_count=0,
            pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.90, vocal_delivery_score=.4)
        claim = '이 방법은 정확한 데이터를 얻을 수 있다는 장점이 있습니다.'
        for speech, earlier, cue, expected in (
            (claim, [], 'speech_point:understood|proposal_review:rationale', True),
            (claim, ['기준값과 오차율을 비교했습니다.'], 'speech_point:understood|proposal_review:rationale', False),
            (claim, [], 'speech_point:understood', False),
            ('정확한 데이터를 얻을 수 있는지 검증할 계획입니다.', [],
             'speech_point:understood|proposal_review:rationale', False),
        ):
            with self.subTest(speech=speech, earlier=earlier, cue=cue):
                async def evaluate(**_):
                    return NS(short_reason=cue, confidence=.92, missing_inputs=['supporting_material', 'cer_validity']), metrics, []
                pipeline = NS(evaluate_presentation_segment=evaluate)
                install_recording_evidence(pipeline, use_scored_points=True)
                _, tagged, _ = asyncio.run(pipeline.evaluate_presentation_segment(
                    stt_result=NS(transcript=speech), segment_notes=earlier))
                self.assertEqual(tagged.validation_gap, expected)

    def test_speech_point_signals_are_independent_of_report_scores(self):
        from odi.EVC.schema import SpeechMetrics
        metrics = SpeechMetrics(duration_s=3, word_count=12, speech_rate_wps=4, pause_count=0,
            pause_total_s=0, filler_count=0, repeated_word_count=0, avg_confidence=.9, vocal_delivery_score=.4)
        for cue, expected in (
            ('speech_point:understood', 'understood'),
            ('speech_point:approval', 'approval'),
            ('recording_cue:key_evidence|speech_point:understood', 'recording'),
            ('recording_cue:definition|speech_point:approval', 'recording'),
            ('recording_cue:key_evidence|live_question:clarify', ''),
        ):
            with self.subTest(cue=cue):
                async def evaluate():
                    return NS(short_reason=cue, confidence=.95, missing_inputs=[
                        'language_clarity', 'supporting_material', 'cer_validity']), metrics, []

                pipeline = NS(evaluate_presentation_segment=evaluate)
                install_recording_evidence(pipeline, use_scored_points=True)
                _, annotated, _ = asyncio.run(pipeline.evaluate_presentation_segment())
                self.assertEqual(annotated.model_copy().speech_point, expected)

if __name__=='__main__':unittest.main()
