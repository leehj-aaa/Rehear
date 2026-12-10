"""Qwen providers installed only inside the local recording server process."""
from contextlib import nullcontext
from typing import Literal
import json
import os
from urllib.parse import urlsplit
import httpx

from delivery_appraisal import DELIVERY_VALENCE_CHOICES, DELIVERY_VALENCE_INSTRUCTIONS, delivery_cue
from move_appraisal import CONTENT_SCORE_FIELDS, move_appraisal_instructions

TEMPERATURE = 0.2
DELIVERY_SCORE_FIELDS = ('language_clarity', 'slide_speech_alignment')
LIVE_SCORE_FIELDS = CONTENT_SCORE_FIELDS + DELIVERY_SCORE_FIELDS
HUMOR_CUE = 'deliberate_humor'
LIVE_EVALUATION_PROMPT = '''You evaluate the current segment of a Re:hear XR presentation.
Use the current slide and recent speech for context. Score only the current speech.
The current slide's visual_evidence describes visible details from its page image.
Use those details as supporting material or grounds only when the current speech clearly refers to them.
Keep the speaker's reasoning distinct from the displayed details. Missing or unreadable visual detail cannot establish an error.
Assess organization, supporting material, central message, claim-evidence-reasoning validity,
language clarity, and slide-speech alignment on the existing -1 to +1 scale.
Use 0 and record the field in missing_inputs when evidence is unavailable.
Lower confidence for incomplete or very short speech. Mark deliberate_humor only for a completed joke,
clearly playful punchline, or intentional humorous turn in the current speech. Ordinary examples,
smiles mentioned in the text, and partial joke setups do not qualify.
Set recording_cue only when the CURRENT speech contains a completed, substantive point worth recording:
a key claim, a specific important piece of evidence, a result, or a substantive summary. Use none for
transitions, greetings, filler, incomplete statements, routine details, mere slide references, jokes,
and promises to explain something later. A high score or dense wording alone does not qualify.
Return only the requested fields.'''


def live_evaluation_schema():
    from pydantic import BaseModel, Field, FiniteFloat
    from odi.EVC.schema import MoveType

    class LiveEvaluation(BaseModel):
        move: MoveType
        scores: tuple[FiniteFloat, FiniteFloat, FiniteFloat, FiniteFloat, FiniteFloat, FiniteFloat] = Field(
            description=f'Scores in this exact order: {", ".join(LIVE_SCORE_FIELDS)}. Round each to two decimals.')
        missing_inputs: list[str] = Field(default_factory=list)
        confidence: FiniteFloat = Field(default=0.7, description='Evaluation confidence, 0 to 1')
        deliberate_humor: bool = False
        recording_cue: Literal['none', 'key_claim', 'key_evidence', 'result', 'summary'] = 'none'
        evidence_transparency: Literal['transparent', 'misleading', 'unobserved'] = Field(
            default='unobserved', description='How the current speech reports the source or status of evidence.')
        evidence_transparency_confidence: FiniteFloat = Field(default=0., ge=0., le=1.)

    return LiveEvaluation


def system_message(schema, prompt):
    return prompt + '\nRespond in Korean. Return only a JSON object conforming to this schema:\n' + json.dumps(
        schema.model_json_schema(), ensure_ascii=False, separators=(',', ':'))


def endpoint():
    value = os.environ.get('QWEN_BASE_URL', '').strip().rstrip('/')
    url = urlsplit(value)
    host = url.hostname or ''
    allowed = host == 'openrouter.ai' or host == 'dashscope.aliyuncs.com' or (
        host.endswith('.aliyuncs.com') and ('dashscope' in host or '.maas.' in host))
    if url.scheme != 'https' or not allowed or url.username or url.password or url.query or url.fragment:
        raise RuntimeError('Set QWEN_BASE_URL to the HTTPS API base URL from your Qwen provider console.')
    if '{' in value or '}' in value:
        raise RuntimeError('Replace the Qwen workspace placeholder with your actual API base URL.')
    return value + '/chat/completions'


def create_client():
    return httpx.Client(timeout=75, follow_redirects=False,
                        limits=httpx.Limits(max_connections=100, max_keepalive_connections=20,
                                            keepalive_expiry=60))


def generate(schema, prompt, payload, *, client=None, temperature=TEMPERATURE, image_url=None, timeout=None):
    url = endpoint()
    key = os.environ.get('QWEN_API_KEY', '').strip()
    model = os.environ.get('QWEN_MODEL', '').strip()
    if not key or not model:
        raise RuntimeError('QWEN_API_KEY and QWEN_MODEL are required.')
    user_content = json.dumps(payload, ensure_ascii=False, separators=(',', ':'))
    if image_url is not None:
        user_content = [{'type': 'text', 'text': user_content},
                        {'type': 'image_url', 'image_url': {'url': image_url}}]
    body = {
        'model': model,
        'messages': [
            {'role': 'system', 'content': system_message(schema, prompt)},
            {'role': 'user', 'content': user_content},
        ],
        'response_format': {'type': 'json_object'},
        'temperature': temperature,
        'max_tokens': 4096,
    }
    if (urlsplit(url).hostname or '').endswith('.aliyuncs.com'):
        body['enable_thinking'] = False
    try:
        with (nullcontext(client) if client is not None else create_client()) as connection:
            request_options = {} if timeout is None else {'timeout': timeout}
            response = connection.post(url, headers={'Authorization': 'Bearer ' + key}, json=body,
                                       **request_options)
        if response.status_code != 200:
            raise RuntimeError('Qwen API returned HTTP ' + str(response.status_code) + '. Check provider, region, model and account balance.')
        result = response.json()['choices'][0]
        if result.get('finish_reason') != 'stop':
            raise RuntimeError('Qwen response was not completed.')
        return schema.model_validate_json(result['message']['content'])
    except RuntimeError:
        raise
    except httpx.HTTPError:
        raise RuntimeError('Qwen API connection failed.') from None
    except Exception:
        # Never log provider bodies: they can include input text or credential hints.
        raise RuntimeError('Qwen response did not match the required JSON format.') from None


def install(routes, client, live_schema, *, evaluation_factory=None):
    from pydantic import BaseModel, Field
    from jev_provider import QUESTIONS, evaluation_state, incomplete_segment_evaluation
    from odi.EVC import evaluation, question_generation, report_generation, report_service
    from odi.EVC.report_aggregation import _timeline
    from odi.EVC.schema import GeneratedQuestionSet, SegmentEvaluation
    from odi.EVC.report_schema import AIInsight
    from openai_report import REPORT_PROMPT, generate_structured, report_model

    class TimelineExplanation(BaseModel):
        step: int = Field(ge=1)
        explanation: str = Field(min_length=1)

    class ReportInsight(AIInsight):
        timeline_explanations: list[TimelineExplanation] = Field(max_length=8)

    insight_schema = ReportInsight.model_json_schema()
    insight_schema['$defs']['TimelineExplanation']['additionalProperties'] = False

    move_rubric = QUESTIONS['move']
    move_prompt = '\n'.join((
        'Classify the function of the current utterance for the move field.',
        move_rubric['instructions'],
        *(f'{label}: {definition}' for label, definition in move_rubric['criteria'].items()),
        'Use the same move for the move field and the content appraisal below.',
        move_appraisal_instructions(*CONTENT_SCORE_FIELDS),
        'Evaluate evidence_transparency separately from the content scores.',
        DELIVERY_VALENCE_INSTRUCTIONS,
        *(f'{label}: {definition}' for label, definition in DELIVERY_VALENCE_CHOICES.items()),
        '''
Return the evaluation itself as a flat JSON object. Use the exact English enum string for move, keep all keys as written, and do not return a schema, properties, or translated labels.
For example, a segment with no assessable speech can be represented by {"move":"Unknown","scores":[0,0,0,0,0,0],"confidence":0,"missing_inputs":["organization","supporting_material","central_message","cer_validity","language_clarity","slide_speech_alignment"],"deliberate_humor":false,"recording_cue":"none"}.
'''.strip(),
    ))

    class QwenEvaluation:
        def evaluate(self, payload):
            try:
                latest = payload['latest_speech'].strip()
                incomplete = incomplete_segment_evaluation(latest)
                if incomplete is not None:
                    return incomplete
                state, _ = evaluation_state(payload)
                scores = generate(live_schema, LIVE_EVALUATION_PROMPT + '\n\n' + move_prompt,
                                  state, client=client, temperature=0)
                by_field = dict(zip(LIVE_SCORE_FIELDS, scores.scores, strict=True))
                reason = HUMOR_CUE if scores.deliberate_humor else ''
                if not scores.deliberate_humor:
                    if scores.recording_cue != 'none' and scores.confidence >= .7:
                        reason = 'recording_cue:' + scores.recording_cue
                    transparency = delivery_cue(scores.evidence_transparency,
                                                scores.evidence_transparency_confidence,
                                                state.get('speech_metrics', {}).get('avg_confidence', 0.))
                    reason = '|'.join(filter(None, (reason, transparency)))
                # Retain a transcript excerpt as context for the next evaluation.
                return SegmentEvaluation(move=scores.move, confidence=scores.confidence,
                                         missing_inputs=scores.missing_inputs,
                                         content={field: by_field[field] for field in CONTENT_SCORE_FIELDS},
                                         delivery={field: by_field[field] for field in DELIVERY_SCORE_FIELDS},
                                         segment_note=latest[:240],
                                         short_reason=reason)
            except RuntimeError as error:
                raise evaluation.EvaluationProviderError(str(error)) from None

    class QwenQuestions:
        def generate(self, payload):
            try:
                return generate(GeneratedQuestionSet, question_generation.SYSTEM_PROMPT, payload, client=client)
            except RuntimeError as error:
                raise question_generation.QuestionGenerationProviderError(str(error)) from None

    class OpenAIInsight:
        @property
        def model(self):
            return 'openai-report-evidence-v1:' + report_model()

        def generate(self, payload):
            try:
                result = generate_structured(client, os.environ.get('OPENAI_API_KEY', '').strip(),
                                             report_model(), REPORT_PROMPT, payload, insight_schema,
                                             name='rehear_report', max_tokens=4800)
            except RuntimeError as error:
                raise report_generation.ReportInsightProviderError(str(error)) from None
            try:
                parsed = ReportInsight.model_validate(result)
                steps = [item.step for item in parsed.timeline_explanations]
                if sorted(steps) != sorted(payload['timeline_steps']):
                    raise ValueError('Incorrect timeline steps')
                if not parsed.title.strip() or not parsed.description.strip() or any(
                        not item.explanation.strip() for item in parsed.timeline_explanations):
                    raise ValueError('Blank report text')
                return parsed
            except ValueError:
                raise report_generation.ReportInsightProviderError('Invalid OpenAI report content or timeline.') from None

    def build_evidence_payload(title, slides, segments):
        payload = report_generation.build_report_insight_payload(title, slides, segments)
        timeline_steps = [item.source_step for item in _timeline(segments)]
        included_steps = {item['step'] for item in payload['segments']}
        missing_timeline = [item for item in segments
                            if item.step in timeline_steps and item.step not in included_steps]
        if missing_timeline:
            payload['segments'].extend(report_generation.build_report_insight_payload(
                title, slides, missing_timeline)['segments'])
            payload['segments'].sort(key=lambda item: item['step'])
        evaluations = {item.step: item for item in segments}
        for evidence in payload['segments']:
            segment = evaluations[evidence['step']]
            evidence.pop('segment_note')
            evidence['move'] = segment.evaluation.move
            evidence['scores'] = {**segment.evaluation.content.model_dump(),
                                  **segment.evaluation.delivery.model_dump()}
            evidence['missing_inputs'] = segment.evaluation.missing_inputs
            evidence['speech_metrics'] = segment.speech_metrics.model_dump()
        payload['timeline_steps'] = timeline_steps
        payload['evidence_segment_count'] = len(payload['segments'])
        return payload

    # Existing pipeline functions look up these provider factories at call time.
    # Keep their validation/retry/state logic; never install these into production.
    evaluation.OpenAISegmentEvaluationProvider = evaluation_factory or QwenEvaluation
    question_generation.OpenAIQuestionGenerationProvider = QwenQuestions
    report_generation.OpenAIReportInsightProvider = OpenAIInsight
    report_service.build_report_insight_payload = build_evidence_payload

    async def finish_local(*args, include_ai=False, **kwargs):
        if include_ai:
            kwargs['provider'] = OpenAIInsight()
        kwargs['include_ai'] = include_ai
        response = await report_service.finish_session_with_report(*args, **kwargs)
        report = response.report
        explanations = {}
        if isinstance(report.ai_insight, ReportInsight):
            report.generation.generator = 'deterministic-v1+openai-insight'
            explanations = {item.step: item.explanation.strip()
                            for item in report.ai_insight.timeline_explanations}
        for item in report.timeline:
            if explanation := explanations.get(item.source_step):
                item.description = explanation
            elif not item.description:
                item.description = '이 구간의 평가 근거를 정리하지 못했습니다.'
        return response

    routes.finish_session_with_report = finish_local
