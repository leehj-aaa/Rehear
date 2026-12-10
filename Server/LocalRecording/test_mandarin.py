import unittest
from types import SimpleNamespace

from jev_provider import evaluation_state, has_current_question, join_current_thought, transcript_context
from live_audience_reply import LiveAudienceReply
from live_clarification import question_draft
from live_pace import hesitation_fragment
from segment_transcription import predicts_utterance_boundary
from speech_language import install_mandarin_metrics


class MandarinTests(unittest.TestCase):
    def test_mandarin_boundaries_and_fragments(self):
        self.assertTrue(predicts_utterance_boundary('这项任务用了三十秒。', 'zh-CN'))
        self.assertFalse(predicts_utterance_boundary('嗯，这个，那个……', 'zh-CN'))
        self.assertTrue(hesitation_fragment('嗯，这个，那个……'))
        self.assertEqual(join_current_thought(('这是上一个结论。', '我们对照了两组，'), '平均快了十五秒。', 'zh-CN'),
                         '我们对照了两组，平均快了十五秒。')
        state, _ = evaluation_state({'latest_speech': '这项任务用了三十秒。', 'speech_language': 'zh-CN'})
        self.assertEqual(state['speech_language'], 'zh-CN')

    def test_mandarin_rebuilds_words_cut_in_mid_speech_only(self):
        fragments = ('前一页的结论。', '数字模型不能直接。', '驱动制造设备，需要。')
        positions = ('slide_transition', 'during_speech', 'during_speech')
        latest = '翻译成机器指令。'
        expected = '数字模型不能直接驱动制造设备，需要翻译成机器指令。'
        self.assertEqual(join_current_thought(fragments, latest, 'zh-CN', positions), expected)
        self.assertEqual(join_current_thought(fragments, latest, 'zh-CN', (*positions[:2], 'utterance_boundary')),
                         latest)
        self.assertEqual(join_current_thought(('大约在195。',), '0年代开始。', 'zh-CN', ('during_speech',)),
                         '大约在1950年代开始。')
        token = transcript_context.set((fragments, 'zh-CN', fragments, positions))
        try:
            state, _ = evaluation_state({'latest_speech': latest})
            self.assertTrue(state['assembled_from_captures'])
            self.assertEqual(state['current_thought'], expected)
            self.assertEqual(state['latest_speech'], latest)
        finally:
            transcript_context.reset(token)

    def test_mandarin_questions_stay_mandarin(self):
        question = '大家知道这个概念吗？'
        self.assertTrue(has_current_question(question))
        self.assertFalse(has_current_question('另一个实验？'))
        record = SimpleNamespace(transcript_segments=[], slides=[])
        self.assertEqual(LiveAudienceReply.evidence(record, question, 'zh-CN', 1, 5, 0)[-1], 'zh')
        self.assertEqual(question_draft(
            '{"anchor":"新方法缩短了时间。","reference":"时间","question":"时间是怎么测量的？"}',
            '新方法缩短了时间。', 'zh'), ('新方法缩短了时间。', '时间是怎么测量的？'))

    def test_han_timestamps_do_not_inflate_pace(self):
        class Metrics:
            word_count = 8
            duration_s = 2.0
            pause_total_s = 0.0
            repeated_word_count = 0
            avg_confidence = .90

            def model_copy(self, *, update):
                return SimpleNamespace(**update)

        evaluator = SimpleNamespace(compute_speech_metrics=lambda _: Metrics(),
                                    compute_vocal_delivery_score=lambda **_: .1)
        install_mandarin_metrics(evaluator, transcript_context)
        chars = '两组完成同样任务'
        utterance = SimpleNamespace(transcript=chars, words=[SimpleNamespace(word=char) for char in chars])
        token = transcript_context.set(((), 'zh-CN'))
        try:
            result = evaluator.compute_speech_metrics(utterance)
            self.assertEqual((result.word_count, result.speech_rate_wps), (4, 2.0))
        finally:
            transcript_context.reset(token)
        self.assertEqual(evaluator.compute_speech_metrics(utterance).word_count, 8)
