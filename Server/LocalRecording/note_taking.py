"""Schedule typing and handwritten notes from fresh speech evidence in the PC study."""

from collections import deque
from statistics import median
from uuid import uuid4
from functools import wraps
from hashlib import blake2s
import json
from math import isfinite
from pathlib import Path
import re
from articulation import apply_recorded_articulation
from jev_provider import (BASES_TO_REVIEW_CUE, CHALLENGE_FOLLOWUP_CUE, COMPREHENSION_EFFORT_CUE, CORROBORATED_EXPLANATION_CUE, DESIGN_APPRAISAL_CUE, DIMENSIONS, EVALUATION_UNAVAILABLE, LOGICAL_CONTRADICTION_CUE, SLIDE_ATTENTION_CUE,
                          SLIDE_CONFUSION_PREFIX, SLIDE_EVIDENCE_REVIEW_CUE, STITCHED_CONTENT_CUE, SUPPORT_FOLLOWUP_CUE,
                          _displayed_measurement, _displayed_method_link, evaluation_state, joined_appraisal_recognition,
                          speech_anchor, transcript_context)
from live_appraisal import CONCRETE_REVIEW_BASES
from live_pace import SpeechPace, hesitation_bridge, hesitation_only, unfinished_preface
from qwen_provider import CONTENT_SCORE_FIELDS, DELIVERY_SCORE_FIELDS
from segment_transcription import speech_audio_path, voiced_audio_features

_CONFIG_PATH = Path(__file__).resolve().parents[2] / 'Assets/Resources/Study/AudienceDeskProps.json'
NOTEBOOK_RATIO = max(0.0, min(1.0, json.loads(_CONFIG_PATH.read_text(encoding='utf-8'))['notebookRatio']))
MAX_VOCAL_LEVEL_PENALTY = .15
VOCAL_LEVEL_PENALTY_RANGE_DB = 6.0


STRUCTURE_RECORDING = 'list_structure'
PROCEDURE_RECORDING = 'method_detail'
RECORDING_CUES = frozenset(('definition', 'key_claim', 'key_evidence', 'result', 'summary', STRUCTURE_RECORDING, PROCEDURE_RECORDING))
PROMPT_RECORDING_CUES = RECORDING_CUES - {'summary'}
FOLLOWED_EXPLANATION = 'followed_explanation'
CRITICAL_RECORDING = 'critical_recording'
OPENING_RECORDING_CUES = frozenset(('key_evidence', 'result', STRUCTURE_RECORDING))
OPENING_RECORDING_SECONDS = 20.0
TYPING_CLARITY_MIN = -.05
TYPING_ENGAGEMENT_MIN = -.10
HANDWRITING_CLARITY_MIN = -.10
FOLLOWED_EXPLANATION_CLARITY_MIN = -.05
ENGAGEMENT_MIN = .0
ROOM_GAP = 7.5
LISTENER_GAP = 24.0
HANDWRITING_LISTENER_GAP = 17.0
FOLLOWED_EXPLANATION_MIN_TIME = 20.0
FOLLOWED_EXPLANATION_ROOM_GAP = 14.0
PROCEDURE_RECORDING_ROOM_GAP = 9.0
MAX_EVIDENCE_AGE = 5.0
# Keep time for the client to start the clip before its 3.2-second deadline.
LIVE_RECORDING_MAX_AGE = 2.9
# Verdicts from the two argument scores alone (recognition >= .75). Across eight headset sessions the weaker of
# the two scores had a median of -.17 and reached +.12 in 2% of scored captures, so approval cannot ask for a
# positive score.
SCORE_DOUBT_MAX = -.25
# Recognition gate for score verdicts, set by how well this speaker is recognised. One headset speaker had 81% of
# captures under .75, so no verdict could ever form. Follow the speaker's median, never below .62.
RECOGNITION_GATE = .75
RECOGNITION_GATE_FLOOR = .62
RECOGNITION_SAMPLES = 8
# The judge scores supporting_material from one short capture, so it is nearly always negative (median -.06, a
# tenth under -.38) even for a well-made point: "both scores >= -.05" let through one approval in four replayed
# talks while the same low supporting_material alone produced ten doubts. Approval follows the claim (cer_validity)
# and the message, tolerating thin support in a single sentence; doubt also needs the claim itself to be weak.
APPROVAL_CLAIM_MIN = -.08
APPROVAL_SUPPORT_MIN = -.22
APPROVAL_MESSAGE_MIN = .15
DOUBT_OTHER_MAX = -.08
MAX_RECORDERS_PER_POINT = 4

_KO_LIST_ITEMS = r'(?:스터디(?!룸)|연구|실험|조건|단계|방법|접근법|요인|기준|결과|사례|가설|질문|항목)'
_EN_LIST_ITEMS = r'(?:stud(?:y|ies)|experiments?|conditions?|stages?|steps?|methods?|approaches?|factors?|criteria|results?|cases?|hypothes(?:is|es)|questions?|items?)'
_LIST_STRUCTURE = re.compile(
    rf'(?:[2-9]|두|세|네|다섯|여섯|일곱|여덟|아홉)\s*가지(?:가)?\s*{_KO_LIST_ITEMS}'
    rf'|(?:[1-9]\s*번\s*째|첫\s*번\s*째|두\s*번\s*째|세\s*번\s*째|네\s*번\s*째)\s*(?:로\s*)?{_KO_LIST_ITEMS}'
    rf'|\b(?:[2-9]|two|three|four|five|six|seven|eight|nine|first|second|third|fourth|fifth|[1-9](?:st|nd|rd|th))'
    rf'\s+(?:(?:main|separate|different|experimental|control)\s+){{0,2}}{_EN_LIST_ITEMS}\b',
    re.IGNORECASE,
)

_METHOD_ACCURACY_CLAIM = re.compile(
    r'정확한\s*(?:데이터|측정값|수치)(?:를|을)?\s*(?:얻|구하|산출하|수집하|측정하).{0,18}수\s*있(?:다|습니다|어요)'
    r'|\b(?:gives?|produces?|yields?|provides?|can\s+(?:produce|yield|provide))\s+(?:more\s+)?accurate\s+(?:data|measurements|estimates)\b', re.I)
_VALIDATION_CONTEXT = re.compile(
    r'기준값|오차\s*(?:율|범위)|교정|검증|정확도\s*(?:비교|측정)|\b(?:ground truth|error margin|calibrat\w*|validat\w*|benchmark\w*)\b', re.I)
_HYPOTHETICAL_ACCURACY = re.compile(
    r'목표|가설|기대|예상|계획|얻고자|\b(?:aim|hope|plan|hypothesi[sz]e|expect)\w*\b', re.I)


_ASPIRATIONAL_OUTCOME = re.compile(
    r'기를\s*(?:기대|바라)|것을\s*목표|(?:할|될)\s*것이라고\s*기대'
    r'|\b(?:we hope|we expect|we aim|our goal|we hypothesi[sz]e)\b', re.I)

_KOREAN_RECORDING_END = re.compile(r'(?:습니다|입니다|됩니다|합니다|었어요|았어요|했죠|했다|된다|이다|고요|거든요|죠)$')
_METHOD_FORM = re.compile(r'(?:하는|되는|할\s*수\s*있는)\s+(?:방식|방법|구조|원리)(?:으로|로|입니다)?\s*$')
_RECORDING_OUTCOME = re.compile(
    r'(?:감소|증가|개선|차이가\s*(?:있|없)|더\s*(?:높|낮|빠르|느리)|나타났|줄었|늘었|확인됐|확인되었)')
_RECORDING_MEASURE = re.compile(
    r'(?:\d+(?:[.,]\d+)?\s*(?:%|퍼센트|초|분|시간|명|건|회|점|배|밀리초|미터|센티미터|킬로그램)|'
    r'평균|중앙값|표본|참여자|비교\s*조건|실험\s*결과|측정\s*결과|기존\s*(?:방식|방법|조건)|두\s*조건)')
_PROCEDURE_BASIS = re.compile(
    r'(?:기준으로|에\s*따라|때마다|대상으로|단위로|하기\s*위해|지\s*않도록|할\s*수\s*있도록|'
    r'사용해(?:서)?|적용해(?:서)?|활용해(?:서)?|분리해(?:서)?|비교해(?:서)?|연결해(?:서)?|바탕으로|통해(?:서)?|대신에?|중에서)')
_PROCEDURE_ACTION = re.compile(
    r'(?:분류|비교|측정|수집|계산|분리|제어|조정|변환|구현|연결|제시|입력|출력|추정|선택|기록|적용|구성|설계|배치|표현|'
    r'활용|반영|결정|생성|설정|수정|변경|개발|처리|제작|분석|평가|선정|추가|제거|조합|통합|구분)'
    r'\s*(?:했|합|됩|됐|되었|하였|하는|하고|하여|해\s*|하도록|한\s*것|할\s*수)')


def completed_recording_detail(latest, thought):
    """Recognize a completed, substantive Korean result or method in the captured words."""
    latest = latest.strip()
    if latest.endswith(('?', '？')):
        return ''
    if len(thought.split()) < 5 or _ASPIRATIONAL_OUTCOME.search(thought):
        return ''
    final = latest.rstrip('.!。！ ')
    prior_length = len(thought) - len(latest)
    if (_KOREAN_RECORDING_END.search(final) and
            _RECORDING_OUTCOME.search(thought) and _RECORDING_MEASURE.search(thought)):
        return 'result'
    for basis in _PROCEDURE_BASIS.finditer(thought):
        if len(thought[:basis.start()].split()) < 2:
            continue
        if (_KOREAN_RECORDING_END.search(final) or _METHOD_FORM.search(thought.rstrip('.!。！ '))) and any(
            action.end() > prior_length or _METHOD_FORM.search(final)
            for action in _PROCEDURE_ACTION.finditer(thought, basis.end())
        ):
            return PROCEDURE_RECORDING
    return ''


def explains_a_method(latest, thought, move):
    """A sustained explanation can be worth noting before the speaker stops."""
    return (move in ('Methods', 'Framework', 'Rationale') and not latest.endswith(('?', '？')) and
            len(latest.split()) >= 2 and len(thought.split()) >= 9 and
            _PROCEDURE_BASIS.search(thought) is not None)


def has_list_structure(transcript):
    return _LIST_STRUCTURE.search(transcript or '') is not None


def recording_cue(evaluation):
    reason = evaluation.short_reason.split('|', 1)[0]
    cue = reason.removeprefix('recording_cue:')
    return cue if reason.startswith('recording_cue:') and cue in RECORDING_CUES else ''


_VISUAL_DEMONSTRATION = re.compile(
    r'이걸|이것을|(?:이|이런)\s*(?:그림|사진|영상|도표|그래프|도안|작품|예시)|'
    r'\b(?:this|these)\s+(?:image|photo|figure|chart|diagram|example|drawings?)\b|这(?:张|幅|个)(?:图|照片|示例)',
    re.IGNORECASE)


def recording_slide_basis(slide, latest, preceding, cue, proposal_review):
    """Identify what an active typist could actually compare with the displayed slide."""
    spoken = ' '.join(filter(None, (preceding, latest)))
    if cue in ('key_claim', 'key_evidence', 'result') and _displayed_measurement(slide.text, spoken):
        return 'displayed_measurement'
    if cue in ('key_evidence', 'result') and _displayed_method_link(slide.text, spoken, latest):
        return 'displayed_evidence'
    if (proposal_review == 'implementation' and slide.layout_observations.get('image_led_visual') and
            _VISUAL_DEMONSTRATION.search(spoken)):
        return 'visual_demonstration'
    return ''


def install_recording_evidence(pipeline, *, use_scored_points=False, slide_visuals=None):
    """Carry segment evaluation cues into scheduler evidence."""
    original = pipeline.evaluate_presentation_segment
    if (getattr(original, '_recording_evidence', None) == use_scored_points and
            getattr(original, '_slide_visuals', None) is slide_visuals):
        return
    if hasattr(original, '_recording_evidence'):
        original = original.__wrapped__
    from odi.EVC.evaluation import EvaluationProviderError, assemble_mt_dt, compute_speech_metrics
    from odi.EVC.schema import SegmentEvaluation, SpeechMetrics
    from live_appraisal import scored_verdict, VERDICT_CUES

    class RecordingSpeechMetrics(SpeechMetrics):
        recording_cue: str = ''
        recording_intelligible: bool = False
        semantic_confusion: bool = False
        comprehension_effort: bool = False
        logical_contradiction: bool = False
        critical_content: bool = False
        critical_speech_anchor: str = ''
        support_followup_anchor: str = ''
        challenge_followup_anchor: str = ''
        slide_confusion: str = ''
        slide_attention: bool = False
        slide_evidence_review: bool = False
        recording_slide_basis: str = ''
        assessable_speech: bool = False
        speech_point: str = ''
        understood_point: bool = False
        supported_point: bool = False
        argument_strength: float | None = None
        argument_relation: str = ''
        scored_verdict: str = ''
        positive_appraisal_reliable: bool = False
        approval_from_joined_recognition: bool = False
        critical_issue: bool = False
        analytical_review: bool = False
        proposal_review: str = ''
        basis_review: str = ''
        design_appraisal: str = ''
        validation_gap: bool = False
        voice_level_dbfs: float | None = None
        pitch_center_st: float | None = None
        pitch_spread_st: float | None = None
        hesitation_only: bool = False
        hesitation_bridge: bool = False
        unfinished_preface: bool = False
        separate_response: bool = False
        deliberate_humor: bool = False
        clarification_appraisal: bool = False

    recent_recognition = deque(maxlen=24)

    def recognition_gate():
        if len(recent_recognition) < RECOGNITION_SAMPLES:
            return RECOGNITION_GATE
        return min(RECOGNITION_GATE, max(RECOGNITION_GATE_FLOOR, median(recent_recognition) - .05))

    @wraps(original)
    async def evaluate(*args, **kwargs):
        visual_evidence = ''
        slides = kwargs.get('slides')
        context = kwargs.get('context')
        stt_result = kwargs.get('stt_result')
        if slide_visuals is not None and slides and context and stt_result and stt_result.transcript.strip():
            index = context.current_slide_index
            if 0 <= index < len(slides):
                visual_evidence = slide_visuals.read(slides[index])
                if visual_evidence:
                    slides = list(slides)
                    slides[index] = slides[index].model_copy(update={'visual_evidence': visual_evidence})
                    kwargs['slides'] = slides
        try:
            evaluation, metrics, warnings = await original(*args, **kwargs)
            if visual_evidence:
                evaluation = evaluation.model_copy(update={
                    'short_reason': '|'.join(filter(None, (evaluation.short_reason, 'slide_visual_context'))),
                })
        except EvaluationProviderError:
            if not use_scored_points:
                raise
            # Keep the Azure transcript and measured delivery after Jev exhausts its retry.
            stt_result = kwargs['stt_result']
            metrics = compute_speech_metrics(stt_result)
            unavailable = SegmentEvaluation(
                move='Unknown', confidence=0.0,
                content={field: 0.0 for field in CONTENT_SCORE_FIELDS},
                delivery={field: 0.0 for field in DELIVERY_SCORE_FIELDS},
                missing_inputs=[*DIMENSIONS, EVALUATION_UNAVAILABLE],
                segment_note=stt_result.transcript.strip()[:240], short_reason=EVALUATION_UNAVAILABLE,
            )
            evaluation, warnings = assemble_mt_dt(unavailable, metrics, kwargs['context'], has_slides=bool(kwargs['slides']))
            warnings.append(EVALUATION_UNAVAILABLE)
        evaluation_tags = evaluation.short_reason.split('|')
        stitched_judgement = STITCHED_CONTENT_CUE in evaluation_tags and any(
            tag.startswith((BASES_TO_REVIEW_CUE, 'critical_issue:', DESIGN_APPRAISAL_CUE, SLIDE_CONFUSION_PREFIX, 'confusion_cue:')) or
            tag == COMPREHENSION_EFFORT_CUE for tag in evaluation_tags)
        preface = use_scored_points and not stitched_judgement and unfinished_preface(getattr(stt_result, 'transcript', ''))
        intelligible = use_scored_points and metrics.avg_confidence >= .55 and metrics.word_count > 0
        if metrics.word_count >= 2:
            recent_recognition.append(metrics.avg_confidence)
        hesitation = intelligible and hesitation_only(stt_result)
        unscored_fragment = preface or hesitation
        tags = [] if unscored_fragment else evaluation_tags
        cue = recording_cue(evaluation) if use_scored_points or evaluation.confidence >= .7 else ''
        if unscored_fragment:
            cue = ''
        transcript = getattr(stt_result, 'transcript', '').strip()
        if (not cue and intelligible and not unscored_fragment and EVALUATION_UNAVAILABLE not in warnings and
                metrics.avg_confidence >= .75 and
                not any(tag.startswith(('live_question:', 'confusion_cue:', SLIDE_CONFUSION_PREFIX)) or
                        tag == 'deliberate_humor' for tag in tags) and
                not transcript.endswith(('?', '？')) and
                not any(transcript.casefold().rstrip('.') == note.strip().casefold().rstrip('.')
                        for note in kwargs.get('segment_notes', ())[-4:])):
            scope = transcript_context.get()
            thought = evaluation_state({'latest_speech': transcript})[0]['current_thought'] if scope else transcript
            cue = STRUCTURE_RECORDING if has_list_structure(transcript) else completed_recording_detail(transcript, thought)
            if (not cue and not any(tag.startswith('speech_point:') for tag in tags) and
                    explains_a_method(transcript, thought, getattr(evaluation, 'move', ''))):
                cue = PROCEDURE_RECORDING
            if cue:
                evaluation = evaluation.model_copy(update={
                    'short_reason': '|'.join((f'recording_cue:{cue}', *filter(None, tags))),
                })
        point = ''
        understood = supported = False
        if use_scored_points and not any(tag.startswith('live_question:') for tag in tags):
            supported = 'speech_point:approval' in tags
            understood = supported or 'speech_point:understood' in tags
            point = ('recording' if cue else 'approval' if supported else
                     'understood' if understood else '')
        first_tag = tags[0] if tags else ''
        separate_response = any(tag.startswith('live_question:') or tag == 'deliberate_humor' for tag in tags)
        # Drafting a clarification can fail or be cancelled; the visible reaction has its own path.
        blocks_visible_confusion = any(tag == 'deliberate_humor' or
            (tag.startswith('live_question:') and tag != 'live_question:clarify') for tag in tags)
        sufficient_context = metrics.word_count >= 3 or STITCHED_CONTENT_CUE in tags
        design_appraisal = next((tag.removeprefix(DESIGN_APPRAISAL_CUE) for tag in tags
                                 if tag.startswith(DESIGN_APPRAISAL_CUE)), '') if (
                                     intelligible and not separate_response and sufficient_context) else ''
        contradiction = intelligible and not blocks_visible_confusion and sufficient_context and first_tag == LOGICAL_CONTRADICTION_CUE
        grounded_contradiction = contradiction and metrics.avg_confidence >= .80
        slide_confusion = first_tag.removeprefix(SLIDE_CONFUSION_PREFIX) if (
            intelligible and not blocks_visible_confusion and sufficient_context and first_tag.startswith(SLIDE_CONFUSION_PREFIX)
        ) else ''
        if slide_confusion == 'topic_mismatch' and metrics.avg_confidence < .70:
            slide_confusion = ''
        assessable = use_scored_points and not unscored_fragment and ((intelligible and bool(point)) or
            'language_clarity' not in evaluation.missing_inputs)
        # A listener can follow an argument and still find its evidence unconvincing.
        # These scores come from the existing completed-point evaluation.
        content = getattr(evaluation, 'content', None)
        argument_scores = [score for field in ('cer_validity', 'supporting_material')
                           if (score := getattr(content, field, None)) is not None and field not in evaluation.missing_inputs]
        argument_relation = next((tag.removeprefix('argument_relation:') for tag in tags
                                  if tag.startswith('argument_relation:')), '')
        grounded_argument = (intelligible and not unscored_fragment and
                             not blocks_visible_confusion and not first_tag.startswith(
                                 ('confusion_cue:', SLIDE_CONFUSION_PREFIX)))
        argument_strength = min(argument_scores) if grounded_argument and argument_relation and argument_scores else None
        unsupported_inference = (argument_relation == 'unsupported' and argument_strength is not None and
                                 argument_strength <= -.20)
        clarification_appraisal = ('live_question:clarify' in tags and not blocks_visible_confusion and
                                   grounded_argument and unsupported_inference and sufficient_context and
                                   metrics.avg_confidence >= .75)
        critical_issue = (grounded_argument and metrics.avg_confidence >= .70 and
                          (unsupported_inference or any(tag.startswith('critical_issue:') for tag in tags)))
        proposal_review = ''
        basis_review = ''
        if grounded_argument and not separate_response and metrics.avg_confidence >= .64:
            proposal_review = next((tag.removeprefix('proposal_review:') for tag in tags
                                    if tag.startswith('proposal_review:')), '')
        if grounded_argument and not separate_response:
            basis_review = next((tag.removeprefix(BASES_TO_REVIEW_CUE) for tag in tags
                                 if tag.startswith(BASES_TO_REVIEW_CUE)
                                 and (metrics.avg_confidence >= .64 or
                                      tag == BASES_TO_REVIEW_CUE + 'method_assumption' and metrics.avg_confidence >= .58)), '')
        recent_speech = ' '.join((*kwargs.get('segment_notes', ())[-6:], transcript))
        # A completed claim about an educational or design effect can have a reliable negative CER
        # judgment even when the supporting-material dimension is missing. Require the claim and the
        # judge's effect tag, including when the last capture contains only the sentence ending.
        cer = getattr(content, 'cer_validity', None)
        if cer is not None and 'cer_validity' in evaluation.missing_inputs:
            cer = None
        claimed_effect_gap = (grounded_argument and not separate_response and understood and not supported and
            cue in ('key_claim', 'result') and proposal_review == 'expected_effect' and
            argument_relation in ('', 'limited') and metrics.avg_confidence >= .80 and
            cer is not None and cer <= -.25 and
            (getattr(kwargs.get('context'), 'utterance_position', '') == 'utterance_boundary' or STITCHED_CONTENT_CUE in tags) and
            not _ASPIRATIONAL_OUTCOME.search(' '.join((*kwargs.get('segment_notes', ())[-2:], transcript))))
        validation_gap = claimed_effect_gap or (grounded_argument and understood and not supported and not separate_response and
                          proposal_review == 'rationale' and metrics.avg_confidence >= .76 and
                          argument_relation != 'grounded' and bool(_METHOD_ACCURACY_CLAIM.search(transcript)) and
                          not (_HYPOTHETICAL_ACCURACY.search(transcript) or _VALIDATION_CONTEXT.search(recent_speech)))
        # Two evaluated dimensions and an understood point justify weighing a tentative inference.
        # Small negative scores alone cannot turn into a skeptical look.
        analytical_review = (grounded_argument and not separate_response and
                             (understood or bool(cue)) and len(argument_scores) == 2 and argument_strength is None and
                             min(argument_scores) <= -.12 and max(argument_scores) <= .10)
        critical_content = (grounded_argument and not separate_response and metrics.avg_confidence >= .75 and
                            sufficient_context and (understood or bool(cue)) and
                            (metrics.word_count >= 4 or bool(argument_relation) or critical_issue) and
                            'cer_validity' not in evaluation.missing_inputs and
                            getattr(content, 'cer_validity', 0.) <= -.40)
        support_followup = next((tag.removeprefix(SUPPORT_FOLLOWUP_CUE) for tag in tags
                                 if tag.startswith(SUPPORT_FOLLOWUP_CUE)), '')
        challenge_followup = next((tag.removeprefix(CHALLENGE_FOLLOWUP_CUE) for tag in tags
                                   if tag.startswith(CHALLENGE_FOLLOWUP_CUE)), '')
        context = kwargs.get('context')
        spoken_appraisal = context is None or context.utterance_position in ('during_speech', 'utterance_boundary')
        appraisal_recognition = (joined_appraisal_recognition(transcript, context, metrics)
                                 if STITCHED_CONTENT_CUE in tags else metrics.avg_confidence)
        reliable = recognition_gate()
        clear_approval = (spoken_appraisal and grounded_argument and sufficient_context and not separate_response and
                          not critical_issue and not critical_content and not validation_gap and
                          design_appraisal != 'specific_concern' and argument_relation not in ('limited', 'unsupported'))
        verdict = ''
        joined_approval = False
        if (grounded_argument and (not separate_response or clarification_appraisal) and
                (sufficient_context or bool(argument_relation) or supported) and
                (metrics.avg_confidence >= .66 or (clear_approval and appraisal_recognition >= reliable)) and
                (understood or cue in VERDICT_CUES or bool(argument_relation))):
            verdict = scored_verdict(
                *(None if field in evaluation.missing_inputs else getattr(content, field, None)
                  for field in ('cer_validity', 'supporting_material')),
                relation=argument_relation, basis=basis_review, cue=cue,
                supported=supported and (cue in VERDICT_CUES or not basis_review))
            if (not verdict and supported and CORROBORATED_EXPLANATION_CUE in tags and
                    basis_review == 'mechanism_to_outcome' and metrics.avg_confidence >= .72 and
                    not separate_response and not critical_issue and not slide_confusion and
                    all(score >= -.10 for score in argument_scores)):
                verdict = 'approval'
            if (verdict == 'approval' and not clear_approval or verdict == 'doubt' and
                    (metrics.avg_confidence < .66 or not (argument_relation or basis_review or critical_issue))):
                verdict = ''
            joined_approval = verdict == 'approval' and metrics.avg_confidence < .66
            # The two argument scores can carry a verdict on their own when the words were heard reliably.
            # In eight headset sessions the qualitative tags gave one approval and no doubt, so no listener ever
            # agreed or objected, while the scores marked weak grounds (<= -.25) on followed points up to five
            # times a talk. The judge's own confidence stays near .2 in every capture, so it cannot gate this.
            # A joined, understood passage can carry doubt through a noisy final fragment.
            # Both argument dimensions must point to weakness in this lower-confidence case.
            joined_doubt = (metrics.avg_confidence >= .66 and understood and STITCHED_CONTENT_CUE in tags and
                            len(argument_scores) == 2 and max(argument_scores) <= -.12)
            if (not verdict and (argument_scores or supported) and
                    sufficient_context and not critical_issue and not slide_confusion and not separate_response):
                weakest = min(argument_scores, default=None)
                message = (None if 'central_message' in evaluation.missing_inputs
                           else getattr(content, 'central_message', None))
                # A single negative score stays an analytical look (critical_content); doubt needs both dimensions.
                claim = cer
                support = (None if 'supporting_material' in evaluation.missing_inputs
                           else getattr(content, 'supporting_material', None))
                if ((metrics.avg_confidence >= reliable or joined_doubt) and argument_relation != 'grounded' and
                        len(argument_scores) == 2 and weakest <= SCORE_DOUBT_MAX and
                        max(argument_scores) <= DOUBT_OTHER_MAX):
                    verdict = 'doubt'
                    if argument_strength is None:
                        # Listeners weigh the gap against their own standard, as with a tagged relation.
                        argument_strength = weakest
                elif (clear_approval and appraisal_recognition >= reliable and understood and
                      (claim is None or claim >= APPROVAL_CLAIM_MIN) and
                      (support is None or support >= APPROVAL_SUPPORT_MIN) and
                      message is not None and message >= APPROVAL_MESSAGE_MIN):
                    # A clear point with no weakness found: an ordinary accepting nod, not the emphatic one,
                    # which still needs grounded support (argument_strength stays unset).
                    verdict = 'approval'
                    joined_approval = metrics.avg_confidence < reliable
        positive_appraisal_reliable = (clear_approval and
                                       (verdict == 'approval' or appraisal_recognition >= reliable))
        if not positive_appraisal_reliable:
            supported = False
            if point == 'approval':
                point = 'understood' if intelligible else ''
        elif joined_approval and point == 'approval':
            point = 'understood'  # The scored path gives the joined point one visible approval.
        open_appraisal = (grounded_argument and understood and not supported and not separate_response and
                          bool(proposal_review or basis_review or SLIDE_EVIDENCE_REVIEW_CUE in tags))
        slide_basis = ''
        context, slides = kwargs.get('context'), kwargs.get('slides', ())
        if (grounded_argument and not separate_response and metrics.avg_confidence >= .68 and
                context and context.utterance_position != 'slide_transition' and context.current_slide_index < len(slides)):
            prior = kwargs.get('segment_notes', ())
            preceding = prior[-1] if prior and STITCHED_CONTENT_CUE in tags else ''
            slide_basis = recording_slide_basis(slides[context.current_slide_index], transcript, preceding, cue, proposal_review)
        can_measure_voice = stt_result is not None and metrics.word_count > 0 and metrics.avg_confidence >= .55
        level, pitch, spread = (voiced_audio_features(speech_audio_path.get(), getattr(stt_result, 'words', ()),
                                                     include_pitch=intelligible and not separate_response)
                                if can_measure_voice and not unscored_fragment else (None, None, None))
        if (level is not None and isfinite(level) and not separate_response and
                'vocal_delivery' not in evaluation.missing_inputs and
                level < SpeechPace.LOW_VOICE_LEVEL_DBFS):
            deficit_db = SpeechPace.LOW_VOICE_LEVEL_DBFS - level
            penalty = MAX_VOCAL_LEVEL_PENALTY * min(1.0, deficit_db / VOCAL_LEVEL_PENALTY_RANGE_DB)
            vocal_score = max(-1.0, evaluation.delivery.vocal_delivery - penalty)
            # The pacing detector still needs the unadjusted transcript score in SpeechMetrics.
            evaluation = evaluation.model_copy(update={
                'delivery': evaluation.delivery.model_copy(update={'vocal_delivery': vocal_score}),
            })
        metrics = RecordingSpeechMetrics(**metrics.model_dump(), recording_cue=cue,
            recording_intelligible=intelligible, speech_point=point, understood_point=understood, supported_point=supported,
            argument_strength=argument_strength, argument_relation=argument_relation, scored_verdict=verdict,
            positive_appraisal_reliable=positive_appraisal_reliable,
            approval_from_joined_recognition=joined_approval,
            critical_issue=critical_issue, analytical_review=analytical_review, proposal_review=proposal_review,
            basis_review=basis_review, validation_gap=validation_gap,
            design_appraisal=design_appraisal if grounded_argument or design_appraisal == 'specific_concern' else '',
            voice_level_dbfs=level, pitch_center_st=pitch, pitch_spread_st=spread,
            slide_confusion=slide_confusion, slide_attention=intelligible and SLIDE_ATTENTION_CUE in tags,
            slide_evidence_review=intelligible and not separate_response and SLIDE_EVIDENCE_REVIEW_CUE in tags,
            recording_slide_basis=slide_basis, deliberate_humor='deliberate_humor' in tags,
            comprehension_effort=intelligible and not separate_response and COMPREHENSION_EFFORT_CUE in tags,
            semantic_confusion=bool(slide_confusion) or (contradiction and not grounded_contradiction) or (
                intelligible and not blocks_visible_confusion and sufficient_context and
                first_tag == 'confusion_cue:concrete_confusion'),
            logical_contradiction=grounded_contradiction, critical_content=critical_content,
            critical_speech_anchor=speech_anchor(getattr(evaluation, 'segment_note', ''))
                if critical_content or critical_issue or validation_gap or open_appraisal or verdict == 'doubt' or
                (grounded_argument and not separate_response and cue in VERDICT_CUES and not supported) else '',
            support_followup_anchor=support_followup if intelligible and not blocks_visible_confusion else '',
            challenge_followup_anchor=challenge_followup if intelligible and not blocks_visible_confusion else '',
            assessable_speech=assessable, unfinished_preface=preface,
            # A question to the room or a joke has its own response; it is not routine listening.
            separate_response=separate_response, clarification_appraisal=clarification_appraisal,
            hesitation_only=hesitation,
            hesitation_bridge=intelligible and not separate_response and
                hesitation_bridge(getattr(stt_result, 'transcript', '')))
        if not separate_response and not unscored_fragment:
            evaluation = apply_recorded_articulation(evaluation, stt_result, level, SpeechPace.LOW_VOICE_LEVEL_DBFS)
        return evaluation, metrics, warnings

    evaluate._recording_evidence = use_scored_points
    evaluate._slide_visuals = slide_visuals
    pipeline.evaluate_presentation_segment = evaluate


def recorders_on_point(scheduler, evidence):
    step = getattr(evidence, 'step', None)
    return (getattr(scheduler, 'recorders_on_last_point', 0)
            if step is not None and step == getattr(scheduler, 'last_recording_step', None) else 0)


def recording_habit(agent):
    return int.from_bytes(blake2s(agent.agent_id.encode(), digest_size=2).digest(), 'big') / 65535


def recording_target(scheduler, listener, evidence, now, *, cue=None):
    """Find the usable prop and thresholds without consuming a note-taking turn."""
    agent = listener.agent
    state = agent.state
    context = evidence.context
    cue = cue or getattr(evidence.metrics, 'recording_cue', '')
    typing = agent.profile.has_laptop
    behavior = 'ACT_01' if typing else 'ACT_09'
    variation = 'ACT_01.laptoptyping' if typing else 'ACT_09.note_taking'
    linked = getattr(scheduler, 'WEIGHT_STUDY_EVIDENCE_BY_DURATION', True)
    if (linked and context.client_time_s < OPENING_RECORDING_SECONDS and cue not in OPENING_RECORDING_CUES):
        return None
    followed = cue == FOLLOWED_EXPLANATION
    if followed and (not linked or now < FOLLOWED_EXPLANATION_MIN_TIME or
                     not getattr(evidence.metrics, 'understood_point', False) or
                     not getattr(evidence.metrics, 'recording_intelligible', False) or
                     getattr(evidence.metrics, 'basis_review', '') in CONCRETE_REVIEW_BASES or
                     getattr(evidence.metrics, 'critical_content', False) or
                     getattr(evidence.metrics, 'semantic_confusion', False) or
                     getattr(evidence.metrics, 'separate_response', False)):
        return None
    if not linked:
        clarity_min = .34
    elif typing:
        clarity_min = TYPING_CLARITY_MIN
    else:
        # Jotting down a marked datum can help someone whose overall clarity is still near neutral.
        clarity_min = FOLLOWED_EXPLANATION_CLARITY_MIN if followed else HANDWRITING_CLARITY_MIN
    engagement_min = (TYPING_ENGAGEMENT_MIN if typing else ENGAGEMENT_MIN) if linked else .34
    if linked and cue in PROMPT_RECORDING_CUES and state.C >= clarity_min:
        # An intelligible detail can be worth jotting down even with near-neutral engagement.
        engagement_min = min(engagement_min, -.12)
        if typing and state.C >= .14:
            engagement_min = -.24
    room_gap, listener_gap = (ROOM_GAP, LISTENER_GAP) if linked else (35.0, 65.0)
    if linked:
        if not typing:
            listener_gap = HANDWRITING_LISTENER_GAP
        listener_gap += 11.0 * recording_habit(agent)
        if typing and cue == 'key_evidence' and getattr(evidence.metrics, 'design_appraisal', '') == 'good_fit':
            # A new concrete datum merits reopening the laptop sooner than another general explanation.
            listener_gap -= 7.0
    if followed:
        room_gap = FOLLOWED_EXPLANATION_ROOM_GAP
    elif cue == PROCEDURE_RECORDING:
        room_gap = PROCEDURE_RECORDING_ROOM_GAP
    on_point = recorders_on_point(scheduler, evidence)
    can_join = linked and cue in RECORDING_CUES and cue not in (STRUCTURE_RECORDING, PROCEDURE_RECORDING) and 0 < on_point < MAX_RECORDERS_PER_POINT
    if not typing:
        listeners = scheduler.listeners.values() if isinstance(scheduler.listeners, dict) else scheduler.listeners
        count = round(len(scheduler.listeners) * NOTEBOOK_RATIO)
        if not linked:
            count = min(count, 1)
        notebook_ids = sorted(item.agent.agent_id for item in listeners if not item.agent.profile.has_laptop)[:count]
        if agent.agent_id not in notebook_ids:
            return None
    if (len(scheduler.listeners) != 10 or evidence.is_quiet or getattr(evidence.metrics, 'separate_response', False) or
            not (evidence.clear_speech or getattr(evidence.metrics, 'recording_intelligible', False)) or
            (cue not in RECORDING_CUES and cue not in (FOLLOWED_EXPLANATION, CRITICAL_RECORDING)) or
            (context.utterance_position == 'silence_or_pause' and
             not (linked and getattr(evidence.metrics, 'recording_intelligible', False))) or
            state.C < clarity_min or state.E < engagement_min or
            not 0 <= now - context.client_time_s <= (LIVE_RECORDING_MAX_AGE if linked else MAX_EVIDENCE_AGE) or
            (not can_join and (on_point > 0 or now - scheduler.last_note_time < room_gap)) or
            now - agent.cooldowns.get(behavior, -1000.0) < listener_gap or
            listener.action_until > now or now < listener.last_recovery + scheduler.RECOVERY_DURATION):
        return None

    return behavior, variation, clarity_min, engagement_min, room_gap, listener_gap


def preferred_recorder(scheduler, evidence, now, *, cue=FOLLOWED_EXPLANATION):
    """Start with a writer and alternate available recording media across fresh points."""
    last_was_typing = getattr(scheduler, 'last_recording_was_typing', False)
    linked = getattr(scheduler, 'WEIGHT_STUDY_EVIDENCE_BY_DURATION', True)
    has_handwritten = getattr(scheduler, 'last_handwriting_time', float('-inf')) != float('-inf')
    prefer_typing = not last_was_typing and (has_handwritten or not linked)
    eligible = (listener for listener in scheduler.listeners.values()
                if recording_target(scheduler, listener, evidence, now, cue=cue) is not None)
    return min(eligible, default=None, key=lambda listener: (
        listener.agent.profile.has_laptop != prefer_typing, listener.next_at))


def add_note_taking(scheduler, listener, evidence, now, result, command_type, choice_type, *, cue=None):
    decision, commands, study_decision = result
    target = None if commands else recording_target(scheduler, listener, evidence, now, cue=cue)
    if target is None:
        return result
    behavior, variation, clarity_min, engagement_min, room_gap, listener_gap = target
    agent = listener.agent
    cue = cue or evidence.metrics.recording_cue
    typing = behavior == 'ACT_01'

    duration = 3.5 if typing else 4.0
    start_time = now
    if getattr(scheduler, 'WEIGHT_STUDY_EVIDENCE_BY_DURATION', True):
        personal_pace = recording_habit(agent)
        detail = min(1.0, max(0, getattr(evidence.metrics, 'word_count', 0)) / 18)
        engagement = max(0.0, min(1.0, agent.state.E))
        clarity = max(0.0, min(1.0, agent.state.C))
        appraisal = min(1.0, abs(getattr(agent.state, 'V', 0.0)))
        duration = (4.8 + 3.6 * personal_pace + 3.0 * detail +
                    1.5 * engagement + 1.2 * clarity + .9 * appraisal if typing else
                    5.7 + 4.0 * personal_pace + 3.3 * detail +
                    1.6 * engagement + 1.1 * clarity + .8 * appraisal)
        duration = round(min(14.0 if typing else 16.5, max(5.0 if typing else 5.7, duration)), 2)
        delay = (0.06 if typing else 0.10) + .28 * personal_pace + .12 * (1.0 - clarity)
        start_time += min(delay, max(0.0, LIVE_RECORDING_MAX_AGE - (now - evidence.context.client_time_s)))
    command = command_type(agent_id=agent.agent_id, start_time=start_time, layer='Body',
                           action_id='body.laptop_typing' if typing else 'body.note_taking',
                           duration=duration, sync_group=uuid4(), selected_behavior_id=behavior,
                           selected_variation_id=variation, priority=100, blend_mode='override', intensity=1.0)
    choice = choice_type(behavior_id=behavior, variation_id=variation, probability=1.0)
    scheduler.last_note_time = now
    scheduler.last_recording_was_typing = typing
    if not typing:
        scheduler.last_handwriting_time = now
    scheduler.recorders_on_last_point = recorders_on_point(scheduler, evidence) + 1
    scheduler.last_recording_step = getattr(evidence, 'step', None)
    agent.cooldowns[behavior] = start_time
    agent.last_body_command_time = start_time
    listener.action, listener.action_until = behavior, start_time + duration
    decision.action_overlay = choice
    decision.no_op_reason = None
    study_decision.input_feature_code = 'speech_recording_cue'
    study_decision.intended_trigger = cue
    study_decision.mapping_rule_id = [variation]
    study_decision.trigger_threshold.update(recording_clarity_min=clarity_min,
        recording_engagement_min=engagement_min, recording_room_gap_sec=room_gap,
        recording_listener_gap_sec=listener_gap, recording_max_evidence_age_sec=(
            LIVE_RECORDING_MAX_AGE if getattr(scheduler, 'WEIGHT_STUDY_EVIDENCE_BY_DURATION', True) else MAX_EVIDENCE_AGE),
        recording_duration_sec=duration, recording_start_delay_sec=round(start_time - now, 3))
    return decision, [command], study_decision
