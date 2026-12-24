# LayerWatch 1.7.0 development

Windows x64용 .NET 10 WPF 프로그램입니다. FlashForge AD5M Pro, OctoPrint, Klipper와 Moonraker, HTTP 카메라 경로를 C#으로 구현했습니다. 실행 시 Python이나 외부 AI 서버가 필요하지 않습니다.

## 빌드와 검사

Windows 10/11 x64, .NET 10 SDK, Visual Studio 2022 Build Tools의 MSVC x64 C++ 빌드 도구와 Windows SDK를 사용합니다. `src/BuildVideo.cmd`가 `vswhere`로 설치 폴더를 찾아 H.264 입출력 모듈을 빌드합니다. 이 모듈은 Windows Media Foundation을 사용합니다. 빌드할 때는 C++ 도구가 필요하며 일반 사용자는 ZIP의 DLL을 EXE 옆에 유지하세요.

소스 ZIP을 빈 폴더에 풉니다. 원본 배포 ZIP의 Models 폴더는 src 아래로, Notices 폴더는 src 옆으로 복사합니다. 이미 모델과 고지문이 있는 개발 폴더에서는 복사할 필요가 없습니다. .NET 10 SDK가 있는 Windows PowerShell에서 아래 명령을 실행합니다. 이 빌드는 SDK 10.0.400 및 ONNX Runtime 1.23.2에서 확인했습니다.

~~~powershell
dotnet restore tests --locked-mode
dotnet build tests -c Release --no-restore
& '.\tests\bin\Release\net10.0-windows\win-x64\LayerWatch.Tests.exe'
dotnet publish src -c Release --no-restore -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishDir=..\out\LayerWatch-1.7.0-dev
~~~

배포 시 out\LayerWatch-1.7.0-dev에서 LayerWatch.exe, LayerWatch.Video.dll, Models, Notices를 가져오고 사용법과 소스 ZIP을 함께 둡니다. 빌드 도구용 .lib 파일은 실행에 필요하지 않습니다. Data는 개인 폴더이며 배포하지 않습니다.

## 1.7 오프라인 검증

빌드한 테스트 실행 파일에서 `--v17`은 학습 이력, 보류 검증, 예산, 요청 규격과 정지 조건을 검사합니다. 추가로 `--interlocks sample.jpg second.jpg`는 상태 재조회 중 영상 교체, 검증일 분리와 실제 위험도 복구를 확인합니다. 노즐 동반 이탈과 뭉침이 바뀌는 경우, 단순 추적·가림·다른 위치·중복 장면·다른 작업·판정 만료도 포함합니다. 아래 예시 JPEG를 준비한 뒤 `--advisor sample.jpg second.jpg`로 카메라 → ONNX → 메모리 내 HTTP 응답 → 모의 일시정지와 첫층 알림을 실행합니다. `--desk 출력폴더 second.jpg`는 기기 복원과 업데이트 확인을 격리한 WPF 창에서 루프백 프린터와 검토·학습·설정 동선을 검사합니다. 테스트에는 실제 API 키나 프린터가 필요 없습니다.

`--held-replay 학습사본폴더 영상1.avi 영상2.avi`에는 평가 작업과 겹치지 않는 고정 사례 사본을 지정합니다. 같은 작업의 모든 구간을 통째로 분리하세요. 같은 프레임 해시가 발견되면 검증이 중단됩니다. 클립별 시간은 영상 시작 기준입니다.

추가 회귀는 `--audit17 sample.jpg second.jpg`로 실행합니다. 모의 HTTP 1·3·5·10·15초 응답과 20초 지연 시 취소, 전송 중 불량 소멸과 작업 전환, 응답 전 영상 멈춤, 정지 직전 재조회 지연, 완료·영상 끊김이 같은 루프에 발생하는 조건, 자동 자료 순환과 인덱스 반영을 확인합니다. `--desk`는 오프라인·Auto 대기 상태의 예산 변경과 저장, 재연결·재동의 조건도 확인합니다.

## Optional image provider contract

- OpenAI uses [Responses image inputs](https://developers.openai.com/api/docs/guides/images-vision/) with [structured output](https://developers.openai.com/api/docs/guides/structured-outputs/), Bearer authentication and `store=false`. [GPT-6.1 Terra](https://developers.openai.com/api/docs/models/gpt-6.1-terra) is preselected. Other model IDs must support images and strict JSON Schema. No provider is called on initial setup.
- Compatible servers use an exact HTTPS URL ending in `/chat/completions` or HTTP on loopback only. Use a server you control or trust. It must accept Bearer authentication, three JPEG data URLs as image_url content, max_tokens and strict response_format.json_schema with enums. It must return the chosen model ID and one assistant message with finish_reason=stop and matching ticket. See [LM Studio's Chat Completions documentation](https://lmstudio.ai/docs/developer/openai-compat/chat-completions) and [structured output example](https://lmstudio.ai/docs/developer/openai-compat/structured-output). Chat servers have their own logging, retention and pricing policies. Mock tests do not verify any live provider.
- Credential binding includes the printer, camera resolution, crop, service endpoint and model. No redirects or transport retries. Local pause candidates trigger reviews. A separate early audit is opt-in and alert-only. Following a clear normal result, an opt-in recheck is bounded to one additional reservation within 12 seconds and requires continuous matching physical evidence and three fresh frames. A repeated normal or inconclusive reply cannot override that veto.
- One request per printer. HTTP timeout is 15.5 seconds within a 17-second review. A matching defect must still be supported locally. For a validated first abstention (uncertain, kind none, matching ticket, schema and model), only a continuing physical event can authorize a local pause. This requires two distinct strong observations after the submitted triplet, with gaps under 2.1 seconds, and a post-reply capture within 2.1 seconds. One tracking-only frame can bridge nozzle motion but resets the pair. A full-region bed shift needs sustained registration. A lost tip, occluded camera, new job, late reply, invalid payload, network error or budget failure cannot authorize a pause. Preflight rechecks identity and job within 1.8 seconds and rejects a confirmation frame aged 2.1 seconds or more.
- ObservationIndex keeps separate evaluation-only embeddings for the part, tracked nozzle and trailing path. The full image is processed once before cropping. Training coordinates require three continuous localizations and a matching point on the analysis image. The first-layer path needs a known direction and layer 1. User corrections invalidate dependent descriptors. Both the active risk and regional indexes exclude a held-out job, the other jobs recorded on those local dates and linked duplicates across dates. Manual confirmations remain distinct from unverified automatic normals. A change in the selected profile invalidates the existing index. Missing legacy coordinates are never invented. The new embeddings do not feed the pause decision.
- Both modes recheck newly captured images during printer preflight. At most three catch-up analyses can run within the existing freshness limits. If a newer decoded frame is still waiting, the selected finding is lost or the local view becomes obscured, the pause is skipped. Tests use a delayed in-memory printer and local frames.
- The per-request reservation is user-defined and debited before sending. Failed calls also consume it. Reported input and output token totals only include responses with valid usage fields. The report count shows coverage. All devices under one Windows account share the local ledger. Day and month totals roll over by local calendar. Lifetime and audit reservations carry over. To add a budget, explicitly raise the cap while keeping the existing total. Limits cannot enforce provider billing or track other clients. Set independent provider-side limits and verify the maximum cost of the selected model before enabling it.

## 기존 회귀 검사

기본 검사는 프린터에 연결하지 않습니다. 복합 판정의 경계값·연속 횟수·교차 감지와 60초 오탐 유예의 시작 및 해제 조건을 검사합니다. 예시 JPEG를 함께 지정하면 별도 스레드에서 디코딩한 카메라 영상의 확대 분석과 일시적인 프린터 조회 실패 후 복구도 검사합니다. 임시 감지 자료는 테스트 실행 파일 옆 Fixtures 하위의 고유 폴더에 생성합니다. 실제 사용자의 감지 기록과 알림 서비스에 접근하지 않습니다. Telegram과 ntfy는 메모리 내 모의 HTTP 처리기를 사용해 두 채널의 선택·사진 첨부·오류 처리를 검사합니다. 화면 검사에는 테스트 EXE에 --screens, 기존 출력 폴더, 예시 JPEG 경로를 차례로 전달합니다. 감시 화면·설정·저장 관리·휴대폰 알림·영상 재생 화면을 확인할 수 있습니다. 기존 프로그램을 감시 없이 연결하려면 LayerWatch.exe --preview를 사용합니다.

 다음 공개 예시 사진을 별도로 받아 각각 sample.jpg, second.jpg로 저장하고 테스트 EXE 뒤에 두 경로를 전달하면 실제 모델의 양성·비교 점수를 확인합니다. sample.jpg는 반복 프레임으로 재생해 작업 상태 확인과 1회 정지 및 사진 저장까지 모의 프린터로 검사합니다. 테스트 사진은 tests의 빌드 폴더 안에 저장됩니다.

- https://github.com/oliverbravery/PrintGuard/blob/v3.1.1/tests/saved_states/3.1.0/prints/review-f238f19a24d7-7ad94edbd8e9.jpg
- https://github.com/oliverbravery/PrintGuard/blob/v3.1.1/tests/saved_states/3.0.1/prints/review-0c0c048a9799-002535ef95a9.jpg

테스트 전용 --pair 옵션은 명시한 로컬 프로그램 폴더에 아직 연결 정보가 없을 때만 사용합니다. 콘솔에서 내부 IP와 ID를 숨김 입력받아 실기기 검색·상태·카메라·두 모델을 확인한 뒤 그 Windows 사용자 계정으로 암호화한 연결 정보를 씁니다. 프린터 제어는 하지 않습니다. 일반 사용자는 프로그램의 연결 화면을 사용하면 됩니다.

## 타임랩스 검사

테스트 실행 파일의 `--codec`은 색상 띠를 인코딩한 뒤 실제 H.264 프레임의 방향과 경계 위치를 확인합니다. `--films`는 촬영 주기, 레이어별 촬영과 정보가 없는 기기의 대체 주기, 중단과 변환, 임시 자료 복구, 분류·내보내기, 별도 용량 한도와 보호 동작을 확인합니다. 두 검사 모두 기본 검사에도 포함됩니다. 화면 검사는 두 예시 JPEG가 있으면 완성 영상에서 감지 지점 이동과 구간 분류도 확인합니다.

## Auto 검증

화면 검사에서 모의 OctoPrint 서버가 처음 응답하지 않는 상태부터 시작합니다. 저장된 설정으로 재연결해 대기 중에는 상태만 조회하고 카메라 요청이 없는지, 출력 및 일시정지·재개와 완료 후 다음 출력에서 감시가 올바르게 전환되는지 확인합니다. 자동 모드 해제, 한 작업 수동 감시, 토글 저장, 자동 일시정지 설정 보존과 카메라 전용 기기의 제약도 검사합니다.

## 다중 감시 검증

기본 검사에는 프로필 저장·복원, 기기별 설정 및 기록 격리, 재등록, 연결 중복 차단, 배치와 부하 조절이 포함됩니다.
화면 검사 시 sample.jpg와 second.jpg를 같은 폴더에 두세요. --screens에 결과 폴더와 sample.jpg 경로를 주면 루프백 서버가 서로 다른 경로로 10개 장치를 제공합니다. 실제 WPF 화면과 HTTP, 카메라 디코더, ONNX 모델을 사용하여 감시 상태, 2·4·6·9분할, 페이지 이동, 상세 전환, 개별 연결 실패 복구를 검사합니다. 마지막 페이지를 보는 동안 첫 장치에만 불량 사진을 제공하고 해당 모의 장치 한 곳에서만 일시정지 요청이 한 번 수신되는지 확인합니다. 이 검사는 물리 장치의 처리량이나 동시 감시 한도를 보증하지 않습니다.

## 밝기 보정용 유형 분류기 재현

각 모델에는 밝기 보정을 껐을 때 쓰는 close.json과 켰을 때 쓰는 close-p90-v1.json이 모두 필요합니다. 추가 분류기는 원본 ONNX 네트워크의 embedding 출력을 사용합니다. 공개 SKZ 데이터만 사용하며 개인용 Data 폴더를 읽지 않습니다. 개발용 재학습은 별도의 빈 작업 사본에서 진행하세요. Python 3.12, numpy 2.3.5와 Git을 사용했습니다. 아래 절차는 약 660 MB의 공개 사진과 별도 개발 의존성을 내려받습니다.

~~~powershell
New-Item -ItemType Directory -Force .build/training13
$env:GIT_LFS_SKIP_SMUDGE='1'
git clone --bare https://huggingface.co/datasets/DasKunststoffZentrumSKZ/Errors_Additive_Manufacturing_Plattform_Cam .build/training13/skz.git
$rev='ca192db90b68cd5df4f8a0adcd7dbb9c1b8699fa'
git -C .build/training13/skz.git archive --format=zip -o ../labels.zip $rev labels
python -m pip install --target .build/training13/packages numpy==2.3.5
$env:PYTHONPATH=(Resolve-Path .build/training13/packages).Path
python training/fetch.py
& '.\tests\bin\Release\net10.0-windows\win-x64\LayerWatch.Tests.exe' --extract-heads .build/training13
python training/fit.py
~~~

실시간 추론과 동일한 WPF 디코딩·계측·영역 추출·ONNX 경로를 사용합니다. 원본을 해시로 확인하고 전체 영상의 밝기를 맞춘 뒤 두 배율로 잘라 특징을 추출합니다. features-p90-v1.json의 입력 목록과 특징 해시가 일치할 때만 학습합니다. 새 계수는 .build/training13/heads-p90-v1에 저장됩니다. 파일 해시는 재학습 환경에 따라 달라질 수 있습니다. 새 결과를 채택할 때만 검증 후 DefectTypes.cs의 해시를 갱신하고 다시 빌드합니다. 빌드된 테스트 EXE에 --audit-heads .build/training13 인수를 전달하면 보정된 검증 자료를 Standard 보조 분류기로 판정합니다. --audit-heads-raw .build/training13은 보정 전 계수와 원본을 사용합니다. 사진별 SHA-256을 검사하고 원본의 표시 영역을 1.45배로 넓혀 사용합니다. 이는 라벨 위치를 아는 조건이며 자동 위치 탐지 성능을 뜻하지 않습니다. --normal-pair 뒤에 사용자가 정상이라고 확인한 JPEG 경로 두 개를 주면 읽기 전용으로 특징 유사도와 두 모델 점수를 표시합니다.

• 388개 항목에서 파일 중복을 뺀 370장 중 292장을 학습하고 다른 프로필의 78장으로 확인했습니다. 한 이미지의 두 확대 배율은 같은 그룹에만 포함됩니다. 확대 조건을 개발하면서 이 평가 자료를 참조했으므로 새로운 프린터에 대한 독립 성능 보증으로 쓸 수 없습니다.
• 보정 전과 보정 후 모두 무결함 주석 비교군은 32장 모두 유형 경고가 없었습니다. 보정 후에는 스파게티 25/32, 압출 부족 6/12, 첫층 이상 0/2였습니다. 보정 전 Standard 모델의 유형 표시 결과는 무결함 주석 비교군 32장 중 경고 없음 32장, 스파게티 32장 중 26장, 압출 부족 12장 중 7장, 첫층 이상 2장 중 0장이었습니다. 미판정은 정상 판정과 다릅니다. 압출 부족 검증은 한 출력 프로필에 국한되고 첫층 학습은 중복 제거 후 8장뿐입니다.
• 다른 프린터의 상태·일시정지는 모의 HTTP로, JPEG 요청은 루프백 서버로 검증합니다. 실제 프린터 제어 명령은 일반 테스트와 연결 시험에서 전송하지 않습니다. 반복 패턴 검사는 여러 주기의 합성 자이로이드 단면, 누적되는 불규칙 선, 이동 가림과 조명 변화로 검사합니다.

## v1.6 오프라인 영상 검증

테스트 EXE에 `--v16`을 주면 고정 배경, 일시적 가림, 형상 변화, 신호 단절, 자동 정지와 알림 전용 분기를 검사합니다. `--replay-clips` 뒤에 이 앱이 저장한 MJPEG AVI 경로를 한 개 이상 지정하면 각 클립을 독립된 모의 작업으로 처리합니다. AI에는 전체 프레임 밝기 보정을 적용하며 이탈·뭉침의 물리 추적은 원본 명암을 유지합니다. 프레임 간격은 AVI의 평균값을 사용하며 분석 간격은 모델과 움직임 신호에 따라 바뀝니다. 두 ONNX 모델과 영상 판정, 작업 확인 및 일시정지 응답을 검사합니다. 사용자 학습 자료와 실제 프린터 연결은 사용하지 않습니다. 여러 클립이 같은 출력에서 나온 경우 독립된 성공 사례로 집계하지 마세요.

## 라이선스

Models 하위의 별도 close.json은 SKZ 자료에서 얻은 보조 분류 계수이며 출처와 변경 내용 및 CC BY-SA 4.0 조건은 Notices/LayerWatch-SKZ.txt에 있습니다.


LayerWatch source code is provided under the GNU Affero General Public License version 3 only, without warranty. See Notices/AGPL-3.0.txt.
PrintGuard detection model weights Copyright (C) 2026 Oliver Bravery. Unmodified Light and Standard ONNX weights and metadata from https://github.com/oliverbravery/PrintGuard/tree/v3.1.1/models are provided under AGPL-3.0-only with the attribution requirement in Notices/LICENSE.md. The package includes the original model files, notices and separate dependency licenses. No PrintGuard application or firmware is installed.
