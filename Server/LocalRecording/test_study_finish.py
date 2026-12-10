import asyncio
import json
from pathlib import Path
import sys
import tempfile
import time
import types
import unittest
from unittest.mock import AsyncMock, patch
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'Builds/ServerReview/sushisite/sushi-fast'))
if 'odi.db' not in sys.modules:
    database = types.ModuleType('odi.db')
    database.odidb = object()
    sys.modules['odi.db'] = database

from odi.EVC import report_service
from odi.EVC.schema import SmartStartOptions, MtDtEvaluation, SpeechMetrics, ContentScores, DeliveryScores
from odi.EVC.report_schema import ReportSegmentRecord
from odi.EVC.session_store import session_store
from study_finish import StudyReports, StudyFinishRequest


class StudyFinishTests(unittest.IsolatedAsyncioTestCase):
    async def asyncSetUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.root = Path(self.temp.name)
        self.folder = self.root / 'study'
        self.folder.mkdir()
        (self.folder / 'events.jsonl').write_text(json.dumps({
            'event_type': 'study_started', 'recording_consent': True}), encoding='utf-8')
        self.record, self.token = await session_store.create_session(SmartStartOptions(presentation_title='Test'))
        self.record.report_segments = [ReportSegmentRecord(step=1, client_time_s=5, slide_index=0,
            transcript='Synthetic test evidence', evc_state={'E': 0, 'V': 0, 'C': 0},
            evaluation=MtDtEvaluation(move='Purpose', segment_note='test', short_reason='',
                content={k: 0 for k in ContentScores.model_fields},
                delivery={k: 0 for k in DeliveryScores.model_fields}),
            speech_metrics=SpeechMetrics(**{k: 0 for k in SpeechMetrics.model_fields}))]
        self.release = asyncio.Event()
        self.calls = 0

        async def delayed_report(**kwargs):
            self.calls += 1
            await self.release.wait()
            with patch.dict('os.environ', {'OPENAI_API_KEY': ''}):
                return await report_service.finish_session_with_report(**kwargs)

        self.routes = types.SimpleNamespace(finish_session_with_report=delayed_report)
        self.jobs = StudyReports(self.root, self.routes, generate_insight=True)
        self.request = StudyFinishRequest(folder=str(self.folder), round=1, condition='A',
                                         subtopic='Test', planned_seconds=180)
        self.job = self.folder / 'round-1-report-job.json'

    async def asyncTearDown(self):
        await self.jobs.close()
        await session_store.delete_session(self.record.session_id, self.token)
        self.temp.cleanup()

    async def enqueue(self):
        return await self.jobs.enqueue(self.record.session_id, self.token, self.request)

    async def test_ack_does_not_wait_for_ai_and_retry_is_idempotent(self):
        start = time.perf_counter()
        self.assertEqual(await asyncio.wait_for(self.enqueue(), 2), {'status': 'saved'})
        print(f'Durable finish acknowledgement: {time.perf_counter() - start:.3f}s (AI still blocked)')
        self.assertTrue(self.job.exists())
        snapshot = self.job.read_text(encoding='utf-8')
        self.assertIn('Synthetic test evidence', snapshot)
        self.assertNotIn(self.token, snapshot)
        await self.enqueue()
        await asyncio.sleep(0)
        self.assertEqual(self.calls, 1)
        self.assertTrue((self.folder / 'round-1-evaluation.json').exists())
        self.release.set()
        await asyncio.gather(*self.jobs.tasks.values())
        self.assertFalse(self.job.exists())
        report = json.loads((self.folder / 'round-1-evaluation.json').read_text(encoding='utf-8'))
        self.assertNotIn('ai_insight_pending', report['generation']['warnings'])
        await self.enqueue()
        self.assertEqual(self.calls, 1)

    async def test_server_shutdown_recovers_without_live_session(self):
        await self.enqueue()
        await asyncio.sleep(0)
        await self.jobs.close()
        self.assertTrue(self.job.exists())
        self.record.report_segments.clear()
        self.jobs = StudyReports(self.root, self.routes, generate_insight=True)
        self.release.set()
        self.jobs.recover()
        await asyncio.gather(*self.jobs.tasks.values())
        self.assertFalse(self.job.exists())

    async def test_failed_provider_keeps_recoverable_job_and_scores(self):
        self.routes.finish_session_with_report = AsyncMock(side_effect=RuntimeError('test failure'))
        await self.enqueue()
        await asyncio.gather(*self.jobs.tasks.values())
        self.assertTrue(self.job.exists())
        self.assertTrue((self.folder / 'round-1-evaluation.json').exists())

    async def test_study_saves_numeric_evaluation_without_an_ai_call(self):
        self.jobs = StudyReports(self.root, self.routes)
        self.routes.finish_session_with_report = AsyncMock(side_effect=AssertionError('Unexpected AI call'))
        await self.enqueue()
        await asyncio.gather(*self.jobs.tasks.values())
        self.routes.finish_session_with_report.assert_not_called()
        self.assertFalse(self.job.exists())
        report = json.loads((self.folder / 'round-1-evaluation.json').read_text(encoding='utf-8'))
        self.assertEqual(report['generation']['generator'], 'deterministic-v1')
        self.assertEqual(report['generation']['warnings'], [])

    async def test_local_finish_fallback_skips_ai_even_with_an_api_key(self):
        import qwen_provider
        from odi.EVC import evaluation, question_generation, report_generation
        from odi.EVC.report_schema import ReportFinishRequest

        routes = types.SimpleNamespace()
        with (
            patch.dict('os.environ', {'OPENAI_API_KEY': 'fixture-key'}),
            patch.object(evaluation, 'OpenAISegmentEvaluationProvider'),
            patch.object(question_generation, 'OpenAIQuestionGenerationProvider'),
            patch.object(report_generation, 'OpenAIReportInsightProvider'),
            patch.object(report_service, 'build_report_insight_payload'),
            patch.object(report_service, 'generate_report_insight', new_callable=AsyncMock) as generate,
        ):
            qwen_provider.install(routes, None, qwen_provider.live_evaluation_schema())
            response = await routes.finish_session_with_report(
                session_id=self.record.session_id, token=self.token,
                payload=ReportFinishRequest(request_id=uuid4(), planned_seconds=180, qa_seconds=0))
            generate.assert_not_called()
        self.assertEqual(response.report.generation.generator, 'deterministic-v1')

    async def test_deterministic_report_keeps_job_when_ai_insight_falls_back(self):
        finish = self.routes.finish_session_with_report

        async def fallback(**kwargs):
            response = await finish(**kwargs)
            response.report.generation.warnings.append('ai_insight_fallback')
            return response

        self.routes.finish_session_with_report = fallback
        self.release.set()
        await self.enqueue()
        await asyncio.gather(*self.jobs.tasks.values())
        self.assertTrue(self.job.exists())
        report = json.loads((self.folder / 'round-1-evaluation.json').read_text(encoding='utf-8'))
        status = json.loads((self.folder / 'round-1-report-status.json').read_text(encoding='utf-8'))
        self.assertIn('ai_insight_fallback', report['generation']['warnings'])
        self.assertEqual(status['status'], 'pending_recovery')

        self.routes.finish_session_with_report = finish
        self.jobs.recover()
        await asyncio.gather(*self.jobs.tasks.values())
        self.assertFalse(self.job.exists())

    async def test_invalid_token_path_or_consent_cannot_save(self):
        from odi.EVC.session_store import InvalidSessionTokenError
        with self.assertRaises(InvalidSessionTokenError):
            await self.jobs.enqueue(self.record.session_id, 'wrong', self.request)
        self.assertFalse(self.job.exists())
        with self.assertRaises(ValueError):
            self.jobs.folder(self.root.parent)
        (self.folder / 'events.jsonl').write_text(json.dumps({
            'event_type': 'study_started', 'recording_consent': False}), encoding='utf-8')
        with self.assertRaises(ValueError):
            await self.enqueue()


if __name__ == '__main__':
    unittest.main()
