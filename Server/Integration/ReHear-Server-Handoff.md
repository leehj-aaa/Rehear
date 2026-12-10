# ReHear 평가 API 인계

발표 중에는 **TypeSafe Jev**가 최근 발화를 구간별로 평가하고, ReHear의 EVC 파이프라인이 저장된 맥락과 평가 결과를 바탕으로 청중 상태와 반응을 갱신합니다. 발표가 끝나면 **OpenAI GPT**가 저장된 구간 평가, 전사, 슬라이드, 음성 지표를 근거로 한국어 종합 피드백과 타임라인 설명을 작성합니다. 최종 리포트의 점수는 저장된 구간 평가를 서버에서 집계합니다.

| 기능 | 서비스와 호출 | 서버 설정 |
| --- | --- | --- |
| 실시간 평가 | TypeSafe Jev `POST https://api.typesafe.ai/v1/systemone` | `TYPESAFE_API_KEY`, `REHEAR_LIVE_EVALUATOR=jev`, `REHEAR_JEV_MODEL=jev-latest` |
| 발표 종료 후 피드백 | OpenAI Chat Completions `POST https://api.openai.com/v1/chat/completions`, JSON Schema 응답 | `OPENAI_API_KEY`, `REHEAR_REPORT_MODEL=gpt-6.2-sol` |
| 발표 음성 인식 및 기존 음성 합성 | Azure Speech | `AZURE_SPEECH_KEY`, `AZURE_SPEECH_REGION` |
| 로컬의 질문 생성·발표 중 청중 답변·슬라이드 분석 | Qwen 제공사의 OpenAI 호환 API | `QWEN_API_KEY`, `QWEN_BASE_URL`, `QWEN_MODEL`. 청중 답변 모델은 `REHEAR_LIVE_REPLY_MODEL`로 설정 가능 |
| 발표 중 청중 답변 음성 합성 | Typecast `POST https://api.typecast.ai/v1/text-to-speech/stream` | 발표 중 음성 답변까지 이식할 경우 `TYPECAST_API_KEY` |

Jev와 OpenAI 키는 서버 비밀 변수로 등록합니다. 키 값은 보유자가 비밀 저장소에 직접 입력하거나 팀의 보안 채널로 전달합니다. Jev와 GPT 두 경로를 우선 붙일 경우 Qwen과 Typecast는 표에 적힌 기능의 이식 여부에 따라 결정합니다. 현재 로컬 실행기는 Jev를 선택해도 Qwen 설정을 요구합니다.

## 서버 코드 반영

운영 백엔드는 [`4githu/sushisite`](https://github.com/4githu/sushisite)의 `sushi-fast/odi/EVC`입니다. [`rehear-local-evc.patch`](rehear-local-evc.patch)는 서버 `dev/bora`의 기준 커밋 `5ec3a37067ff9b00d5a9f71221de93a9d84b6cf3` 위에 현재 로컬 EVC 백엔드의 변경을 모은 패치입니다. 해당 커밋으로 로컬 환경을 재현할 때는 이 패치 하나를 적용합니다. 최신 운영 브랜치에 옮길 때는 기준 커밋과 최신 운영 코드를 비교해 필요한 변경을 이식합니다.

1. `/odi/xreal_rehear/evc/update`의 구간 평가 공급자에 Jev를 연결합니다. `Server/LocalRecording/jev_provider.py`의 요청·루브릭·응답 변환과 `server.py`의 호출 시점 및 타임아웃 처리가 기준입니다. 운영 경로에서 `SegmentEvaluation`과 Unity 응답 형식을 유지합니다.
2. `/odi/xreal_rehear/evc/sessions/{session_id}/finish`의 리포트 생성에서 `Server/LocalRecording/openai_report.py`와 `qwen_provider.py`의 `OpenAIInsight` 및 `build_evidence_payload`를 참고해 GPT를 연결합니다. 로컬 연구 경로는 `/study-finish`로 구간 스냅샷과 점수를 저장한 뒤 GPT 문안을 생성합니다. 운영에서는 기존 리포트 저장 경로에 같은 역할을 연결합니다.
3. 합성 발화로 발표 중 Jev 평가와 Unity 반응, 종료 후 GPT 문안과 리포트 저장을 순서대로 확인합니다. 클라이언트에는 서버 주소와 기존 세션 인증만 필요합니다.

모델 및 요청 형식은 [OpenAI GPT-6.2 Sol 문서](https://developers.openai.com/api/docs/models/gpt-6.2-sol)에서 확인할 수 있습니다.
