"""Durable local study reports: acknowledge saved evidence before generating prose."""
import asyncio
import json
import os
from pathlib import Path
from uuid import UUID

from fastapi import Header, HTTPException
from pydantic import BaseModel, Field


class StudyFinishRequest(BaseModel):
    folder: str
    round: int = Field(ge=1, le=2)
    condition: str
    subtopic: str
    planned_seconds: int = Field(ge=0, le=86400)


def write_json(path, value):
    temporary = path.with_suffix(path.suffix + '.tmp')
    with temporary.open('w', encoding='utf-8') as stream:
        json.dump(value, stream, ensure_ascii=False, indent=2)
        stream.flush()
        os.fsync(stream.fileno())
    temporary.replace(path)


class StudyReports:
    def __init__(self, root, routes, *, generate_insight=False):
        self.root = Path(root).resolve()
        self.routes = routes
        self.generate_insight = generate_insight
        self.tasks = {}
        self.gate = asyncio.Semaphore(1)

    def folder(self, value):
        folder = Path(value).resolve()
        if not folder.is_relative_to(self.root) or folder == self.root:
            raise ValueError('Expected a study log folder')
        with (folder / 'events.jsonl').open(encoding='utf-8-sig') as stream:
            settings = json.loads(stream.readline())
        if settings.get('event_type') != 'study_started' or not settings.get('recording_consent'):
            raise ValueError('Recorded study consent is required')
        return folder

    def schedule(self, path):
        if path not in self.tasks or self.tasks[path].done():
            self.tasks[path] = asyncio.create_task(self.run(path))

    def recover(self):
        for path in self.root.glob('**/round-*-report-job.json'):
            self.schedule(path)

    async def close(self):
        for task in self.tasks.values():
            task.cancel()
        await asyncio.gather(*self.tasks.values(), return_exceptions=True)

    async def enqueue(self, session_id, token, request):
        from odi.EVC.session_store import session_store
        from odi.EVC.report_aggregation import aggregate_report
        folder = self.folder(request.folder)
        path = folder / f'round-{request.round}-report-job.json'
        async with session_store.locked_session(session_id, token) as record:
            if record.pre_session_pin or record.qa_answers:
                raise ValueError('Only local study presentation sessions are supported')
            if not record.report_segments:
                raise ValueError('No analyzed presentation segments are available')
            # A retry after a lost acknowledgement must not replace an existing job.
            status_path = path.with_name(f'round-{request.round}-report-status.json')
            if status_path.exists():
                status = json.loads(status_path.read_text(encoding='utf-8'))
                if status['session_id'] != str(session_id):
                    raise ValueError('This round already belongs to another session')
                if path.exists():
                    self.schedule(path)
                return {'status': 'saved'}
            job = dict(request.model_dump(), session_id=str(session_id),
                       title=record.presentation_title,
                       sustained_silence_seconds=record.sustained_silence_seconds,
                       slides=[v.model_dump(mode='json') for v in record.slides],
                       segments=[v.model_dump(mode='json') for v in record.report_segments])
            pace = getattr(record.reaction_scheduler, 'speech_pace', None)
            if pace is not None:
                job['delivery_observations'] = pace.delivery_observations(quiet_capture_enabled=request.condition == 'A')
            if record.slides:
                job['slide_quality'] = [dict(slide_index=slide.index,
                    **getattr(slide, 'layout_observations', {}),
                    speech_alignment_samples=sum(segment.slide_index == slide.index and
                        'slide_speech_alignment' not in segment.evaluation.missing_inputs
                        for segment in record.report_segments)) for slide in record.slides]
            report = aggregate_report(segments=record.report_segments,
                planned_seconds=request.planned_seconds, qa_seconds=0,
                sustained_silence_seconds=record.sustained_silence_seconds,
                extra_warnings=['ai_insight_pending'] if self.generate_insight else None)
            # Both the immediate scores and all source evidence survive Unity exit.
            write_json(path, job)
            self.save_report(folder, job, report)
            write_json(status_path, {'session_id': str(session_id), 'status': 'queued'})
            record.presentation_status = 'finished'
        self.schedule(path)
        return {'status': 'saved'}

    @staticmethod
    def save_report(folder, job, report):
        data = report.model_dump(mode='json')
        evidence = {key: data[key] for key in
                    ('generation', 'score', 'score_card', 'detail_analysis', 'timeline', 'ai_insight')}
        evidence.update({key: job[key] for key in ('round', 'condition', 'subtopic')})
        evidence.update({key: job[key] for key in ('slide_quality', 'delivery_observations') if key in job})
        write_json(folder / f"round-{job['round']}-evaluation.json", evidence)

    async def run(self, path):
        async with self.gate:
            folder = None
            try:
                job = json.loads(path.read_text(encoding='utf-8'))
                folder = self.folder(path.parent)
                from odi.EVC.report_schema import ReportSegmentRecord
                segments = [ReportSegmentRecord.model_validate(v) for v in job['segments']]
                if self.generate_insight:
                    report = await self._generate_insight(job, segments)
                else:
                    from odi.EVC.report_aggregation import aggregate_report
                    report = aggregate_report(segments=segments, planned_seconds=job['planned_seconds'],
                                              sustained_silence_seconds=job.get('sustained_silence_seconds', 0.0))
                self.save_report(folder, job, report)
                if 'ai_insight_fallback' in report.generation.warnings:
                    # Keep the evidence so a later startup can finish the explanation.
                    write_json(folder / f"round-{job['round']}-report-status.json",
                               {'session_id': job['session_id'], 'status': 'pending_recovery',
                                'error': 'ReportInsightProviderError'})
                    return
                write_json(folder / f"round-{job['round']}-report-status.json",
                           {'session_id': job['session_id'], 'status': 'ready'})
                path.unlink()
            except asyncio.CancelledError:
                raise  # Durable job is resumed on the next local server startup.
            except Exception as error:
                # Keep the source for recovery; never log transcript or provider bodies.
                if folder is not None:
                    try:
                        write_json(folder / f"round-{job['round']}-report-status.json",
                                   {'session_id': job['session_id'], 'status': 'pending_recovery',
                                    'error': type(error).__name__})
                    except OSError:
                        pass
                print(f'[Study report] Pending recovery: {type(error).__name__}', flush=True)

    async def _generate_insight(self, job, segments):
        from odi.EVC.session_store import SessionStore
        from odi.EVC.schema import SmartStartOptions, SlideInfo
        from odi.EVC.report_schema import ReportFinishRequest

        # Use an isolated snapshot with no production report link.
        store = SessionStore()
        record, token = await store.create_session(
            SmartStartOptions(presentation_title=job['title']),
            slides=[SlideInfo.model_validate(v) for v in job['slides']])
        record.report_segments = segments
        record.sustained_silence_seconds = job.get('sustained_silence_seconds', 0.0)
        response = await self.routes.finish_session_with_report(
            session_id=record.session_id, token=token, store=store, include_ai=True,
            payload=ReportFinishRequest(request_id=UUID(job['session_id']),
                planned_seconds=job['planned_seconds'], qa_seconds=0))
        return response.report


def install(app, routes, root):
    reports = StudyReports(root, routes)

    @app.post('/odi/xreal_rehear/evc/sessions/{session_id}/study-finish')
    async def finish(session_id: UUID, request: StudyFinishRequest,
                     x_evc_session_token: str = Header(default='')):
        try:
            return await reports.enqueue(session_id, x_evc_session_token, request)
        except (OSError, ValueError) as error:
            raise HTTPException(422, detail={'code': type(error).__name__}) from None
        except Exception as error:
            raise routes._http_error(error) from error

    return reports
