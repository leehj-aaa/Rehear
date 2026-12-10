"""Use Azure's audio-based pronunciation accuracy as a bounded delivery cue."""

from math import isfinite

from odi.EVC.schema import SpeechTextResult
from pydantic import Field


ARTICULATION_LOCALES = frozenset(('ko-kr', 'en-us', 'zh-cn'))
MIN_ARTICULATION_AUDIO_S = .6
ARTICULATION_CONCERN_BELOW = 60.
MAX_ARTICULATION_PENALTY = .15


class AssessedSpeechText(SpeechTextResult):
    articulation_accuracy: float | None = Field(default=None, ge=0., le=100.)


def phrase_accuracy(best):
    assessment = best.get('PronunciationAssessment')
    accuracy = assessment.get('AccuracyScore') if isinstance(assessment, dict) else None
    if not isinstance(accuracy, (int, float)) or not isfinite(accuracy) or not 0. <= accuracy <= 100.:
        return None
    durations = (word.get('Duration', 0) for word in best.get('Words', ()))
    speech_seconds = sum(value for value in durations if isinstance(value, int) and value > 0) / 10_000_000
    return (accuracy, speech_seconds) if speech_seconds else None


def combine_accuracy(phrases):
    spoken_seconds = sum(seconds for _, seconds in phrases)
    if spoken_seconds < MIN_ARTICULATION_AUDIO_S:
        return None
    return sum(accuracy * seconds for accuracy, seconds in phrases) / spoken_seconds


def apply_recorded_articulation(evaluation, stt_result, recorded_level, minimum_level):
    accuracy = getattr(stt_result, 'articulation_accuracy', None)
    if accuracy is None:
        return evaluation
    if recorded_level is None:
        from segment_transcription import speech_audio_path, voiced_level_dbfs

        recorded_level = voiced_level_dbfs(speech_audio_path.get(), stt_result.words)
    return apply_articulation(evaluation, accuracy, recorded_level, minimum_level)


def apply_articulation(evaluation, accuracy, recorded_level, minimum_level):
    if (accuracy is None or recorded_level is None or not isfinite(recorded_level)
            or recorded_level < minimum_level):
        return evaluation
    # Severe acoustic concerns can lower Vocal Delivery. Fluency, loudness and
    # transcript confidence already have their own treatment.
    penalty = MAX_ARTICULATION_PENALTY * min(1., max(0., ARTICULATION_CONCERN_BELOW - accuracy) / 30.)
    missing = [item for item in evaluation.missing_inputs if item != 'vocal_delivery']
    baseline = 0. if 'vocal_delivery' in evaluation.missing_inputs else evaluation.delivery.vocal_delivery
    delivery = evaluation.delivery.model_copy(update={'vocal_delivery': max(-1., baseline - penalty)})
    reason = '|'.join(filter(None, (evaluation.short_reason, f'azure_articulation_accuracy:{accuracy:.1f}')))
    return evaluation.model_copy(update={'delivery': delivery, 'missing_inputs': missing, 'short_reason': reason})
