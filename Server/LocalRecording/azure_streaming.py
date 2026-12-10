"""Azure recognition of one live PCM segment, using the existing Azure quota slot."""
import io
import json
from pathlib import Path
from queue import Empty, Queue
import threading
import wave


def recognize_stream(chunks, rate, language, on_speech=None):
    import azure.cognitiveservices.speech as sdk
    from articulation import ARTICULATION_LOCALES, AssessedSpeechText, combine_accuracy, phrase_accuracy
    from odi.EVC.azure_continuous_stt import _recognition_lock
    from odi.EVC.azure_speech import setting
    from odi.EVC.schema import SpeechTextResult

    if not _recognition_lock.acquire(timeout=2):
        raise RuntimeError('Azure recognition is busy')

    stream = recognizer = None
    started = False
    try:
        config = sdk.SpeechConfig(subscription=setting('AZURE_SPEECH_KEY'), region=setting('AZURE_SPEECH_REGION'))
        config.speech_recognition_language = language
        config.output_format = sdk.OutputFormat.Detailed
        config.request_word_level_timestamps()
        config.set_property(sdk.PropertyId.Speech_SegmentationSilenceTimeoutMs, '300')
        stream = sdk.audio.PushAudioInputStream(
            stream_format=sdk.audio.AudioStreamFormat(samples_per_second=rate, bits_per_sample=16, channels=1))
        recognizer = sdk.SpeechRecognizer(speech_config=config, audio_config=sdk.audio.AudioConfig(stream=stream))
        assess_articulation = language.casefold() in ARTICULATION_LOCALES
        if assess_articulation:
            try:
                pronunciation = sdk.PronunciationAssessmentConfig(
                    reference_text='', grading_system=sdk.PronunciationAssessmentGradingSystem.HundredMark,
                    granularity=sdk.PronunciationAssessmentGranularity.Word, enable_miscue=False)
                pronunciation.apply_to(recognizer)
            except (AttributeError, RuntimeError, ValueError):
                assess_articulation = False
        done = threading.Event()
        phrases, words, failures = [], [], []
        accuracies = []

        def recognizing(event):
            if event.result.text:
                on_speech(event.result.text)

        def recognized(event):
            if event.result.reason != sdk.ResultReason.RecognizedSpeech or not event.result.text:
                return
            if on_speech is not None:
                on_speech(event.result.text)
            try:
                best = json.loads(event.result.json)['NBest'][0]
                phrases.append(event.result.text.strip())
                for word in best.get('Words', []):
                    words.append({'word': word['Word'], 'start': word['Offset'] / 10_000_000,
                                  'end': (word['Offset'] + word['Duration']) / 10_000_000,
                                  'confidence': word.get('Confidence', best.get('Confidence', 0))})
                if assess_articulation and (measurement := phrase_accuracy(best)) is not None:
                    accuracies.append(measurement)
            except (KeyError, IndexError, TypeError, ValueError):
                failures.append('invalid_result')

        def canceled(event):
            details = event.cancellation_details
            if details.reason == sdk.CancellationReason.Error:
                failures.append(str(details.code))
            done.set()

        recognizer.recognized.connect(recognized)
        if on_speech is not None:
            recognizer.recognizing.connect(recognizing)
        recognizer.canceled.connect(canceled)
        recognizer.session_stopped.connect(lambda _: done.set())
        recognizer.start_continuous_recognition_async().get()
        started = True
        while True:
            chunk = chunks.get(timeout=5)
            if chunk is None:
                return None
            if not chunk:
                break
            stream.write(chunk)

        stream.close()
        if not done.wait(2) or (phrases and not words):
            raise RuntimeError('Azure streaming result unavailable')
        if failures:
            raise RuntimeError('Azure streaming recognition failed: ' + failures[0])
        accuracy = combine_accuracy(accuracies)
        if accuracy is not None:
            return AssessedSpeechText(transcript=' '.join(phrases), words=words, articulation_accuracy=accuracy)
        return SpeechTextResult.model_validate({'transcript': ' '.join(phrases), 'words': words})
    except Empty:
        return None
    finally:
        try:
            if stream is not None:
                stream.close()
            if started:
                recognizer.stop_continuous_recognition_async().get()
        finally:
            _recognition_lock.release()


class AzureArticulationTranscriber:
    """Use the streaming recognizer for segment WAVs when a stream is unavailable."""

    def transcribe(self, file_path, language):
        from articulation import ARTICULATION_LOCALES
        from odi.EVC.azure_speech import validate_wav
        from odi.EVC.speech2text import AzureSpeechToTextProvider

        if language.casefold() in ARTICULATION_LOCALES:
            try:
                wav = Path(file_path).read_bytes()
                validate_wav(wav)
                chunks = Queue()
                with wave.open(io.BytesIO(wav), 'rb') as audio:
                    rate = audio.getframerate()
                    while chunk := audio.readframes(4096):
                        chunks.put(chunk)
                chunks.put(b'')
                result = recognize_stream(chunks, rate, language)
                if result is not None:
                    return result
            except (OSError, RuntimeError):
                pass
        return AzureSpeechToTextProvider().transcribe(file_path, language)
