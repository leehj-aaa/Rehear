# PC 촬영용 실제 AI 서버

APK 빌드 없이 Unity Editor에서 사용합니다. 정해진 질문이나 테스트용 AI를 사용하지 않습니다.

- Azure: 발표 중 실시간 음성 인식, 답변 음성 인식, 청중 질문 음성 합성
- Jev 또는 Qwen: 발표 중 실시간 구간 평가
- Qwen API: 실제 발표 기반 질문, 답변 기반 다음 질문, 종료 후 피드백
- 기존 PIN 화면: 운영 서버에서 발표 자료를 읽습니다. 따라서 인터넷은 필요합니다.
- 이후 EVC 세션은 PC 메모리에만 존재하며 운영 PIN을 사용 완료로 바꾸지 않습니다.
- 피드백은 Unity에서 볼 수 있지만 운영 웹사이트에는 저장하지 않습니다. 서버를 끄면 세션은 사라집니다.

## 준비

`.env`에 `QWEN_API_KEY`, `QWEN_BASE_URL`, `QWEN_MODEL`을 입력합니다. 키 값은 Git과 APK에 포함하지 않습니다.
API 주소는 키를 발급한 서비스·지역과 일치해야 합니다. Alibaba Cloud Model Studio 또는 OpenRouter의 OpenAI 호환 API 주소를 사용합니다.
실시간 구간 평가를 Jev로 테스트하려면 같은 `.env`에 `TYPESAFE_API_KEY`를 추가하고 `REHEAR_LIVE_EVALUATOR=jev`로 설정합니다. `REHEAR_JEV_MODEL`로 모델을 고정할 수 있습니다. 설정한 뒤 로컬 서버를 다시 시작합니다. 새 백엔드 작업본에는 `Server/Integration/study-speech-duration.patch`와 `Server/Integration/study-jev-speech-nod.patch`를 차례로 적용합니다.
Azure 설정은 기존 `Server/AzureSpeech/.env`를 읽습니다. 실제 Azure/Qwen 사용량이 발생합니다.

Unity에서 **Rehear → PC Recording → Use Local AI Server**를 누릅니다.
발표 시작 시 Unity가 `http://127.0.0.1:8093/health`를 확인합니다. 로컬 서버가 꺼져 있으면 자동으로 실행하고, 실제 Azure/Qwen 서버가 준비된 뒤 발표 세션을 시작합니다.

발표 중에는 Azure가 마이크 음성을 실시간으로 인식합니다. 발화 뒤 짧은 쉼을 감지하면 평가를 시작하고, 쉼이 없으면 Jev는 최대 2.5초, Qwen은 최대 4초 간격으로 평가합니다. 앞선 평가가 진행 중일 때는 짧은 쉼으로 요청을 추가하지 않습니다. 단어별 시간 정보를 저장하며, 스트리밍을 사용할 수 없는 구간은 녹음 파일로 인식합니다. 새 PC에서는 `Server/AzureSpeech/requirements.txt`로 의존성을 설치합니다.

음성 처리에 동의한 PC 실험은 `events.jsonl`의 `audio_evaluation` 항목에 전체 구간 전사문, 구간 시작·끝 시각, 슬라이드와 평가를 함께 저장합니다.

10인 Jev 실험에서는 인식된 발화 길이에 따라 E·V·C 상태 갱신 비중을 조정합니다. 같은 강도의 근거가 이어지면 여러 짧은 구간으로 나뉘어도 그 비중이 구간 수만큼 늘어나지 않습니다. 실험 로그의 `evc_state_version`에서 적용한 방식을 확인할 수 있습니다.
Jev가 명료하다고 평가한 최근 발화는 발표 중에도 이해 끄덕임 후보를 열어 줍니다. 높은 이해도를 비롯한 기존 청중 상태 기준과 동작 간격을 적용합니다. `reaction_policy_version`과 반응의 `evidence_steps`에서 적용 정책과 근거 구간을 확인할 수 있습니다.

Unity Console에 로컬 서버 시작 오류가 기록되면 프로젝트 폴더에서 설정을 확인할 수 있습니다.

```powershell
& Server/AzureSpeech/.venv/Scripts/python.exe Server/LocalRecording/server.py --check
```

`Scene_00`부터 Play하여 PIN 입력 → 발표 → 질문 → 답변을 직접 진행합니다.
자동으로 씬이나 버튼을 실행하지 않습니다. 질문 생성에는 충분한 실제 발표 음성이 필요합니다.

## 종료

Unity Play를 멈춘 뒤 **Rehear → PC Recording → Restore Production Server**를 누릅니다.
로컬 서버는 다음 발표에서 재사용할 수 있도록 백그라운드에 남습니다. 터미널에서 직접 시작한 서버는 Ctrl+C로 종료할 수 있습니다. 로컬 주소는 Editor 전용입니다.
