# 평가적 수반 반응 강화: 새 클립, 음성 반응, 서버 변경 안내 (2026-11-24, Claude → Codex)

**규칙: 아래 클립 연결과 음성 반응은 만들기만 하고, 실제 적용(카탈로그 등록, 서버 규칙 연결, 재생)은 사용자에게 확인을 받은 뒤에 할 것.**

## 1. 내가 이미 바꾼 서버 코드 (충돌 방지용 안내)

커밋 3개: `64af9cbf`, `0353db81`, `f292a7c9` (dev/bora, push 안 함). 네 미커밋 변경(v144, `primary_verdict`, `remaining`)은 건드리지 않았고 커밋에도 넣지 않았음.

| 파일 | 바꾼 것 |
|---|---|
| `jev_provider.py` | 평가 호출 제한 시간 5.0초 → 1.6초(`LIVE_TIMEOUT_S`). 시간 초과 직후 1초 동안은 호출을 건너뜀(client에 `rehear_skip_until`). `warm_up()` 추가. |
| `note_taking.py` | 점수만으로 판정: 인식 ≥ .75, 점수 2개, 약한 쪽 ≤ −.25 → `doubt`(+`argument_strength`). 약점 없음(≥ −.05) + central_message ≥ .18 + understood → `approval`. 상수 `SCORE_DOUBT_MAX`, `SCORE_APPROVAL_MIN`, `CLEAR_MESSAGE_MIN`. |
| `strong_reactions.py` | `pending_doubt` 추가. 보류한 판정은 3초 안의 문장 끝, 없으면 3–5초 사이 다음 구간에서 재생(`approval_due`, `doubt_due`; `approval_ready`는 둘 다 봄). `room_echo`: 약한 몸 1명(RX_17/RX_11) + 표정 2명(FX_14/FX_06). RX_24는 몸 1명 유지. 판정 후 3초 동안 DX_*, ACT_03–08, ACT_12 보류(`focus_until`). |
| `server.py` | 3곳: lifespan에서 `app.state.evaluator_client`, smart-start 미들웨어에서 warm-up(실서버 `main()`만 켬), `_pace_content_reactions`의 shared_point 조건에 `strong_reactions.echo_step`. |
| `test_verdict_hold.py` | 새 테스트 11개. 전체 217개 통과. |

부탁:
- 정책 버전 올리기와 서버 재시작(source revision이 바뀜)은 네 쪽에서.
- `support_followup_withheld`(11–13초 뒤 표정)와 STT 대체 경로의 120초 제한(`EVC_STT_TIMEOUT_S`)은 손대지 않았음.
- 과거 8개 세션에 새 규칙을 대입하면 판정은 세션당 0–8번(의심 0–5, 승인 0–3). 평가 모델이 내용 점수를 주는 구간 자체가 세션당 4–25개뿐이라, 더 늘리려면 `jev_provider.py`의 태그 문턱을 재생으로 조정해야 함.

## 2. 새 애니메이션 클립 (사용자 확인 후 Unity에 설치함, 카탈로그 미등록)

빌더 `_Blender/ev_posture_build.py`, 블렌드 `_Blender/Review/EV/<label>.blend`, 리뷰 장면 `_Blender/Review/STRONG/evaluative_vr_review.blend`.
FBX는 `Assets/06_Animation/Clips/{Female,Male}/<label>_{F,M}.fbx`에 새 GUID로 넣었음(285개 뼈, 검사 통과). 카탈로그 등록과 서버 규칙 연결은 사용자에게 확인을 받은 뒤에.

| 클립 | 길이 | 상황 | 제안 규칙 |
|---|---|---|---|
| `RX_26.note_doubt` | 7.0초 | 필기 중 의심: 펜 멈춤 → 고개 들고 찡그림 → 짧게 두 번 가로젓기 → 다시 적음 | 필기 중(ACT_09)인 청중에게 doubt 판정이 올 때. 지금은 표정(FX_15)만 가능 |
| `RX_27.typing_doubt` | 6.6초 | 타이핑 중 의심: 손 멈춤 → 노트북 위로 고개 들고 한쪽 눈썹 → 천천히 한 번 가로젓기 | 타이핑 중(ACT_01)인 청중의 doubt |
| `RX_28.not_sure_wobble` | 5.8초 | "글쎄…": 아랫입술 내밀고 어깨 으쓱, 고개를 좌우로 갸웃갸웃 | `argument_relation == 'limited'`, 또는 점수가 −.25 ~ −.12인 애매한 근거. 유보(EM_09)와 의심(RX_17) 사이 |
| `RX_29.interested_lean_in` | 6.6초 | "오, 그래?": 눈썹 올리고 입 벌어짐 → 상체를 앞으로 → 미소와 끄덕임 2번 | key_claim/key_evidence/result를 이해했고 V ≥ +.15, E 상승. 승인 판정 전의 긍정적 관심 |
| `RX_30.disappointed_sigh` | 6.8초 | 실망: 숨 들이쉬고 → 볼 부풀려 내쉬며 어깨 떨어짐 → 고개 숙이고 돌림 → 늦게 돌아옴 | 같은 청중의 두 번째 연속 doubt, 또는 V ≤ −.34에서 보완 설명이 실패(`support_followup_doubted`). 90초에 1번 |
| `FX_18.impressed_not_bad` | 3.4초 | "나쁘지 않네": 눈썹 올리고 입꼬리 내리며 아랫입술 내밂 | 승인 반응의 주변 청중(FX_16, FX_06과 번갈아) |
| `FX_19.sidelong_doubt` | 3.4초 | 곁눈질 의심: 눈 가늘게 뜨고 옆으로 흘김, 입 다묾 | 의심 반응의 주변 청중(FX_15, FX_14와 번갈아) |

공통: 전신 클립은 끝까지 재생, 주변 풀(ambient)에 넣지 않음, FX_18/19는 3.4초 전체 재생, 남성 찡그림 계열은 빌더에서 이미 1.4–1.5배.

## 3. 음성 반응 (Codex가 제작, 적용은 사용자 확인 후)

지금 있는 것: 이해(comprehension), 혼란, 아하(aha), 승인(approval M02/M03/W03/W04), 격려, 의심 흠(SkepticalHum 남/여 1개씩, doubt_hum), 한숨, 헛기침, 웃음.
판정 반응이 늘면 같은 소리가 반복되어 티가 나므로, 아래를 남/여 각 2개 이상씩 만들 것.

| 이름(제안) | 소리 | 길이 | 붙일 클립 | 비고 |
|---|---|---|---|---|
| `impressed_oh` | 낮게 "오~" (감탄, 끝이 살짝 올라감) | 0.5–0.8초 | RX_29, FX_18, RX_22 | aha("아~")와 구별되게 |
| `agree_mm` | 짧고 단단한 "음!" 또는 "으음" 두 박 | 0.4–0.7초 | RX_11, RX_22 | 기존 approval과 섞어 쓰기 |
| `doubt_hm` | 내려가는 "흠…" 변형 2–3개 | 0.6–0.9초 | RX_17, RX_20, RX_26, RX_27, FX_19 | 기존 SkepticalHum의 변형 |
| `not_sure_eum` | 흔들리는 "으음…" / "글쎄" 느낌의 콧소리(내려갔다 올라감) | 0.7–1.0초 | RX_28 | 단어로 "글쎄"를 말하지는 않음 |
| `scoff_breath` | 코로 짧게 "허" 하고 내쉬는 숨 | 0.3–0.5초 | RX_19, RX_20, RX_24 | 혀 차는 소리(쯧)는 넣지 않음 |
| `let_down_exhale` | 입술 사이로 "후…" 내쉬는 숨 | 0.8–1.2초 | RX_30 (1.4–2.2초 구간에 맞춤) | 기존 sigh_1/2, BoredSigh보다 짧고 덜 지루하게 |
| `pen_tap` | 펜 끝으로 종이를 두 번 톡톡 | 0.3초 | RX_26 (고개 들기 직전), RX_25 | 기존 pen_click과 구별 |

재생 원칙(제안):
- 한 판정에 목소리는 1명만, 숨소리는 1명 더. 나머지는 몸과 표정만.
- 발표자가 말하는 중에는 시작하지 않고 문장 끝에서만. 발표자가 다시 말하면 기존처럼 끊음.
- 음량은 기존 SkepticalHum 수준(맨 앞줄 기준으로 겨우 들리는 정도). 같은 파일은 60초 안에 반복하지 않음.
- 부정 소리(`scoff_breath`, `let_down_exhale`)는 세션당 합쳐서 3번 이하.
