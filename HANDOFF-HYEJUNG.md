# Re:hear 인수인계 · hyejung

담당은 Unity 개발 및 Firebase다. 운영 Firebase의 네이티브 SDK 연결을 확인하고 jihoo가 준비한 배포 환경에서 Meta Quest 전체 발표 흐름을 검증한다.

## 인수 대상

| 저장소 | 브랜치 | 제품 코드 기준 커밋 |
| --- | --- | --- |
| Rehear-unity | `dev/bora` | `01f9451a` |
| Rehear-integration | `codex/rehear-integration` | `24dc121` |

Unity Editor 버전은 `6000.3.9f1`, Firebase Unity SDK는 `13.13.0`이다. 실제 테스트 배포의 서버 도메인과 백엔드 SHA는 jihoo에게 전달받고 Quest 모델, Unity SHA 및 앱 빌드 번호를 기록한다.

## 로컬에서 확인한 결과

- Unity EditMode 119개 및 PlayMode 10개가 통과했다.
- 사용자 제공 발표 WAV 6개로 PC Unity 회의실에서 발표·질문·답변·보고서를 실행했다. 실제 AI 공급자와 연결한 보고서 6개 및 Q&A 답변 17개가 모두 완료됐다.
- 별도 로컬 Firebase 시험에서 웹 PIN 7개를 발급하고 Unity에서 4~10명 설정 및 3페이지 슬라이드 조회를 확인했다. 다운로드 실패 후 재시도도 통과했다.
- 10명 회의실의 짝 대화(`ACT_08`), 노트북 행동, 추가 여성 W05의 실제 Typecast 질문 음성 재생을 확인했다.
- 기존 dev/bora의 음성 중심 질문 UI를 제품 결정에 따라 유지한다.

위 시험은 PC Unity 및 루프백 Firebase에 대한 기록이다. 운영 Firebase 네이티브 SDK와 실제 Quest에서 동일 흐름을 검증해야 한다. 통합 제품의 웹 E2E 55개와 반응형 포함 단위 테스트 189개가 통과했다. 최종 검증 요약은 Rehear-integration의 `VALIDATION.md`에 있다. 상세 Unity 결과는 기존 검증 PC의 `verification/web-unity-integration/WU8/result.md`에 보관한다.

## 1. Firebase 운영 권한과 네이티브 SDK

- [ ] 실제 Firebase 테스트 프로젝트에서 Realtime Database 및 Cloud Storage 권한을 적용한다. 웹에서 PIN·PDF·슬라이드 이미지를 게시하고 Unity의 네이티브 SDK로 조회한다.
- [ ] 다른 계정 접근, 만료된 PIN과 URL, 일부 게시 실패, Firebase 객체 삭제, PIN 재발급 시 이전 게시 정보 정리를 검증한다. 백엔드 PIN 소유권과 동일하게 동작하는지 jihoo와 대조한다.
- [ ] Windows Unity Editor에서 Firebase Unity SDK `13.13.0`의 `FirebaseDatabase.GetInstance`를 사용한 Emulator 조회 중 `InternalQuery_GetValue` 네이티브 충돌이 발생했다. 실제 Firebase SDK 연결을 재검증하고 재현 환경 및 오류 로그를 남긴다.
- [ ] 권한 오류나 다운로드 실패 시 재시도 UI로 자료를 복구하는지 확인한다. 1페이지·다중 페이지 PDF, 대본 있음·없음, 마지막 페이지 이동을 포함한다.

로컬 Emulator 규칙은 루프백의 `demo-rehear-local` 테스트 프로젝트를 위한 것이다. 운영에는 실제 인증·권한이 적용된 규칙을 사용한다.

### 로컬 재현

1. 기존 검증 PC에서 `verification/web-unity-integration/WU8/firebase-local`의 로컬 재현 설정과 스크립트를 공유받는다. 해당 폴더에서 `firebase emulators:start --project demo-rehear-local --only database,storage`를 실행한다.
2. 웹 개발 서버에 `PUBLIC_REHEAR_FIREBASE_EMULATOR=1`, Unity Editor에 `REHEAR_FIREBASE_EMULATOR=1`을 설정한다. 이 환경변수가 켜진 Editor에서만 RTDB REST 로컬 조회 경로를 이용한다. 배포 빌드는 기존 네이티브 SDK 경로를 이용한다.
3. 같은 폴더의 `web-handoff.mjs`로 테스트 계정의 PIN을 발급한다. 결과 JSON 경로를 `REHEAR_FIREBASE_HANDOFF_RESULTS`로 지정하고 Unity의 `LocalFirebaseHandoffTests`를 실행한다.

관련 파일은 [PIN 및 세션 자료 조회](Assets/02_Scripts/PinInputManager.cs), [Firebase 로컬 PlayMode 시험](Assets/Tests/PlayMode/LocalFirebaseHandoffTests.cs), [청중 규모 시험](Assets/Tests/PlayMode/AudienceCapacityBenchmark.cs)이다.

참고 문서 [Firebase Emulator 설치](https://firebase.google.com/docs/emulator-suite/install_and_configure), [Realtime Database Emulator 연결](https://firebase.google.com/docs/emulator-suite/connect_rtdb).

## 2. Meta Quest 실기기 검증

- [ ] jihoo의 테스트 배포 도메인으로 Unity 빌드를 연결하고 웹 테스트 계정에서 발급한 PIN으로 실제 Quest 회의실에 진입한다.
- [ ] 웹에서 선택한 청중 4~10명, 질문 0~5개, 발표 시간, 언어 및 발표 자료가 실제 회의실에 일치하는지 검증한다.
- [ ] 실제 청중 반응, 짝 대화 및 노트북 동작을 확인한다. 질문자의 캐릭터 코드·성별·Typecast 음색·립싱크가 일치하는지 검증하며 W04/W05 추가 여성 청중도 포함한다.
- [ ] 실제 마이크 권한 허용·거절, 발표·답변 녹음, 질문 음성 재생, 녹음 실패 및 질문 음성 실패·재시도·조기 종료를 확인한다.
- [ ] 헤드셋을 청중·슬라이드·외부 방향으로 돌려 구간별 청중 방향 응시 비율을 대조한다. 트래킹이 끊겼을 때 미측정인지 확인한다. Quest 3 및 3S는 헤드셋 방향을 사용한다.
- [ ] PC 로컬 짝 대화 캡처 가장자리에서 청중 한 명의 얼굴이 녹색으로 표시된 현상을 일반 Editor 카메라 및 실제 기기에서 재현하는지 확인한다.
- [ ] 앱 종료와 인터넷 단절 후 재연결을 확인한다. 서버 세션 토큰과 PIN 상태를 jihoo와 대조하고 복구 가능한 상태에서 보고서가 중복되지 않도록 검증한다.

관련 구현은 [발표 흐름](Assets/02_Scripts/Evc/Presentation/PresentationFlowController.cs), [청중 반응](Assets/02_Scripts/Evc/Audience/AudienceReactionCoordinator.cs), [시선 평가](Assets/02_Scripts/Evc/Presentation/PresenterGazeAssessment.cs), [음성 질문](Assets/02_Scripts/QuestionAnswerManager.cs), [질문 음성 클라이언트](Assets/02_Scripts/Evc/Audio/AzureQuestionSpeechClient.cs)다.

## 3. jihoo와 공동 검증

jihoo가 Mac mini 및 Cloudflare에 배포한 테스트 리비전으로 운영 Firebase와 Quest를 연결한다.

| 테스트 WAV | 청중 | 질문 수 |
| --- | ---: | ---: |
| A00 | 4 | 1 |
| A01 | 5 | 2 |
| A02 | 6 | 3 |
| A03 | 7 | 4 |
| A04 | 8 | 5 |
| A05 | 10 | 2 |

- [ ] 여섯 사례에서 웹 PIN 발급부터 실제 Quest 발표·질문·답변, 웹 보고서까지 한 세션으로 실행한다. 제공된 원본 WAV와 승인된 합성 답변을 사용한다.
- [ ] 실제 청중이 보이는 발표 및 질문·답변 영상, 앱 오류와 지연을 기록한다. jihoo와 서버 로그·공급자 사용량을 같은 세션 기준으로 대조한다.
- [ ] 보고서 5개 탭(요약, 타임라인, 세부 요소, Q&A, 맞춤 훈련) 및 평가 완료 상태를 확인한다. 원본 답변 WAV의 소유자 전용 재생과 테스트 보고서 삭제 시 음성 삭제도 jihoo와 검증한다.
- [ ] 보고서 1개와 XP 1회 적립을 확인한다. 이 인수인계 체크리스트에 실제 리비전과 검증 증거를 기록한다. 기존 검증 PC의 통합 및 남은 문제 체크리스트와 대조한다.

## 참고 자료

- Rehear-integration의 `HANDOFF-JIHOO.md` (서버 배포 및 백엔드 담당)
- Rehear-integration의 `VALIDATION.md` (최종 검증 요약)
- 기존 검증 PC의 `verification/web-unity-integration/WU8/result.md` (상세 통합 검증 기록)

개발 계획, 원시 영상, 캡처, 로그, WAV 및 로컬 재현 자료는 기존 검증 PC에 보관되어 있다. SDK 충돌 로그와 녹색 얼굴 캡처도 위 결과 문서의 경로에서 공유받을 수 있다.
