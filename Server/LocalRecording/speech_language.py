"""Small language-aware text helpers for streaming presentation cues."""

import re


HAN = re.compile(r'[\u3400-\u4dbf\u4e00-\u9fff]')
_OTHER_WORD = re.compile(r'[a-zA-Z0-9]+', re.ASCII)


def language_family(language):
    prefix = language.casefold().split('-', 1)[0]
    return prefix if prefix in ('en', 'zh') else 'ko'


def speech_length(text, language=None):
    """Estimate phrase length for cue gates that were tuned on spaced words."""
    if (language is None or language_family(language) == 'zh') and (han := HAN.findall(text)):
        return (len(han) + 1) // 2 + len(_OTHER_WORD.findall(text))
    return len(text.split())


def install_mandarin_metrics(evaluator, transcript_context):
    """Normalize Azure's one-timestamp-per-Han-character output for pacing."""
    original = evaluator.compute_speech_metrics
    if getattr(original, '_rehear_mandarin', False):
        return

    def compute(result):
        metrics = original(result)
        context = transcript_context.get()
        if (context is None or language_family(context[1]) != 'zh' or
                not metrics.word_count or not HAN.search(result.transcript)):
            return metrics
        count = speech_length(' '.join(word.word for word in result.words), 'zh')
        filler = min(count, sum(word.word.strip() in ('嗯', '呃', '唔') for word in result.words))
        repeated = min(count, metrics.repeated_word_count)
        rate = count / metrics.duration_s
        score = evaluator.compute_vocal_delivery_score(
            speech_rate_wps=rate, pause_total_s=metrics.pause_total_s,
            filler_count=filler, repeated_word_count=repeated, avg_confidence=metrics.avg_confidence,
            duration_s=metrics.duration_s, word_count=count)
        return metrics.model_copy(update={'word_count': count, 'speech_rate_wps': rate,
            'filler_count': filler, 'repeated_word_count': repeated, 'vocal_delivery_score': score})

    compute._rehear_mandarin = True
    evaluator.compute_speech_metrics = compute
