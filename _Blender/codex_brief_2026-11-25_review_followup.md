# Codex 검수(2026-11-25) 후속: Claude가 바꾼 것과 Codex에게 넘기는 것

## 1. 바꾼 것 (커밋함, push 안 함)

| 파일 | 내용 |
|---|---|
| `Server/LocalRecording/note_taking.py` | 점수 판정의 균형 조정. 평가 모델은 한 문장짜리 capture의 `supporting_material`을 거의 항상 음수로 줌(중앙값 −.06, 10%는 −.38 이하). 그래서 "두 점수 모두 ≥ −.05"인 동의는 거의 통과하지 못했고, 같은 낮은 근거 점수만으로 의심이 났음. **동의**: understood, 인식 ≥ 게이트, relation이 limited/unsupported 아님, `cer_validity` ≥ −.08, `supporting_material` ≥ −.22, `central_message` ≥ .15 (상수 `APPROVAL_*`). 점수가 없어도 `speech_point:approval`(supported)이면 같은 규칙으로 판정. **의심**: 기존 조건에 더해, 두 점수 중 높은 쪽도 ≤ −.08이어야 함(`DOUBT_OTHER_MAX`). 주장은 타당하고 근거만 얇은 문장은 의심으로 보지 않음. |
| `Server/LocalRecording/test_verdict_hold.py` | 위 규칙의 테스트 추가. 서버 테스트 225개 통과(네 미커밋 `server.py`/`strong_reactions.py` 변경 포함 상태). |
| `RX_26.note_doubt`, `RX_27.typing_doubt` (F/M FBX, GUID 유지) | 첫 의심 신호를 앞당김. 고개 들기 0.15–0.8초(전에는 0.55–1.2초), 찡그림 0.3초부터, 고개 젓기 시작 1.0초/1.05초(전에는 1.9초/2.0초). RX_27은 입꼬리를 더 내리고 눈썹과 같이 시작(여성 얼굴이 놀란 미소처럼 보였음). 몸 동작 끝(필기·타이핑 재개)은 약 4.4초/4.0초. 클립 길이는 그대로(7.0초/6.6초)여서 카탈로그 길이 값은 바꿀 필요 없음. |

재생 검수 (`_Blender/audit/replay_logged_session.py`, 네가 쓴 4개 회차):

| 회차 | 동의 | 의심 | 첫 반응 지연 |
|---|---|---|---|
| 2baa9618 | 1 | 2 | 0.5–1.4초 |
| d7a4b222 | 5 | 4 | 0.5–1.1초 |
| 3fbf486a (비판 받은 발표) | 0 | 3 | 0.6–0.8초 |
| 23f86a47 | 1 | 1 | 0.5–0.6초 |
| 합계 | **7** (전: 1) | **10** | |

동의는 대부분 3–4명(RX_11/RX_12 + FX_06/FX_18)이 함께 반응함.

## 2. Codex에게 부탁

1. **서버 재시작과 정책 버전 올리기**: `note_taking.py`가 바뀌었으므로 실행 중인 서버(8093)는 재시작해야 새 규칙이 적용됨.
2. **Unity의 판정 반응 취소** (`StudyRecorder.VerdictPlaybackBlock`): `latestRecognizedSpeechStep > step`이면 아직 시작하지 않은 판정 명령이 모두 `appraisal_context_changed`로 버려짐. room echo는 첫 반응 뒤 +0.55–0.87초에 예약되므로, 같은 판정의 **선두 청중이 이미 재생을 시작했다면** 뒤따르는 청중(같은 request의 echo)은 다음 발화 인식만으로 취소하지 않도록 제안. 선두가 시작하기 전에는 지금처럼 취소. 과거 로그(echo 도입 전)에서는 이 사유로 취소된 것이 회차당 1–3개였고 대부분 음성(`audio_suppressed`, EM_09 계열)이었음. echo 도입 후의 실제 빈도는 다음 실제 발표 로그에서 확인 필요.
3. 음성 반응은 이전 브리프대로 사용자 확인 후 적용.
