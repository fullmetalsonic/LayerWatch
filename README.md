# LayerWatch

**[English](#english)** · Local AI monitoring for 3D printers on Windows, with optional automatic pause.

Windows PC에서 3D 프린터 영상을 로컬 AI로 분석합니다. 한 대는 상세 화면으로, 여러 대는 한 화면에 모아 볼 수 있습니다. 불량 징후가 이어지면 알림을 보내거나 지원 기기의 출력을 일시정지할 수 있습니다.

**[Windows x64 정식 릴리스 및 다운로드](https://github.com/fullmetalsonic/LayerWatch/releases/latest)** · [한국어 사용법](사용법.txt) · [빌드와 검증](BUILD.md)

**v1.7.0은 시험판입니다.** [배포 목록](https://github.com/fullmetalsonic/LayerWatch/releases)에서 시험판과 안정판을 구분해 주세요. v1.6.8은 기존 안정판입니다. 이 문서의 검토·학습과 보조 AI 기능은 시험판에 해당합니다.

**먼저 알림 전용으로 확인하세요.** 기록 속도로 재생한 이탈 사례(F3)에서 노즐 추적이 끊겨 일시정지하지 못했습니다. 첫층 안착 불량의 독립 검증 자료도 부족하고 정상 출력에서 높은 점수가 나올 수 있습니다. 무인 출력의 안전을 보장하지 않습니다.

Terra를 포함한 **보조 AI는 기본 꺼짐**입니다. 로컬 AI의 오정지를 줄이려면 본인의 API 키와 이미지 입력 지원 모델을 연결할 수 있습니다. 사용할 때는 전송할 영역과 요금을 먼저 확인하세요.

## 시작하기

1. ZIP을 쓰기 가능한 새 폴더에 모두 풀고 `LayerWatch.exe`를 실행하세요. 설치나 Python, 외부 AI 계정이 필요 없습니다. 실행 파일은 코드 서명되지 않았습니다.
2. PC와 프린터를 같은 신뢰할 수 있는 내부망에 연결하고 기기 이름과 연결 방식을 선택하세요.
3. 영상과 상태가 같은 프린터의 정보인지 확인하고 **알림 전용**으로 감시를 시작하세요. 추가 장치는 **＋ 기기 추가**에서 등록합니다.
4. 카메라와 조명을 고정하고 출력 영역을 조정하세요. 자동 일시정지는 폐기 가능한 시험 출력에서 먼저 확인하세요. 저장된 자동 감시 설정을 건너뛰려면 `LayerWatch.exe --preview`로 실행하세요.

| 연결 방식 | 처음 연결할 때 | 자동 일시정지 |
| --- | --- | --- |
| FlashForge Adventurer 5M Pro | 자동 찾기 또는 내부 IP와 본체의 Printer ID. LAN Only를 끈 상태로 Flash Studio와 모바일 앱 병행 가능 | 지원 |
| OctoPrint | 서버 주소, API 키, 카메라 주소 | 작업 제어 권한 필요 |
| Klipper / Moonraker | Moonraker 주소, 필요한 경우 API 키, 카메라 주소 | pause_resume 설정 필요 |
| 일반 네트워크 카메라 | HTTP(S) MJPEG 또는 JPEG 직접 주소 | 알림과 기록만 지원 |

## Auto · 출력 연동 감시

기기 상세 화면에서 **Auto**를 켜면 프린터가 보고한 작업 상태에 따라 감시합니다. Flash Studio와 모바일 앱, 프린터 본체에서 시작한 작업 모두 해당합니다. 진행 중인 작업도 감시하고, 일시정지 중에는 판정을 쉽니다. 완료·취소하면 영상을 마무리하고 다음 출력을 기다립니다. LayerWatch를 트레이에 두고 PC가 절전 상태로 들어가지 않도록 하세요.

Auto를 끄면 미리보기로 전환합니다. 수동 감시는 한 작업만 감시합니다. **불량 감지 시 자동 일시정지**는 별도로 설정하세요. 카메라만 연결하면 Auto를 사용할 수 없습니다.

진행률이 100%가 돼도 기기가 계속 출력 중이면 완료 또는 취소를 보고할 때까지 분석과 설정된 촬영을 이어갑니다. 이 구간은 자동 일시정지를 켜 두어도 알림만 보냅니다.

## v1.7 시험판 · 불량 표시와 검토

출력 중 **불량 표시 → 종류 선택 → 불량 저장**을 누르세요. 구간은 타임라인에서 **시작**과 **끝**을 지정합니다. 이 버튼은 기록만 남깁니다. **검토·학습**에서 작업별로 수정하거나 되돌리고, 원본을 남긴 채 학습에서 제외할 수 있습니다. 기존 자료는 그대로 읽습니다. **보관 관리 → 이 작업과 같은 날짜의 자료를 검증용으로 분리**를 선택하면 해당 작업, 같은 날짜의 작업과 연결된 복사본이 개인 위험도 계산과 부위별 학습에서 빠집니다. 날짜는 이 PC의 현지 시각 기준입니다. 되돌리면 다음 분석부터 다시 반영합니다. 자동 정상 후보와 사례는 학습 용량의 절반 안에서 관리합니다. 여러 장이 있는 작업의 오래된 자동 자료부터 정리하고 사용자 분류·제외·검증용 사진은 보호합니다.

안전하게 완료를 확인한 작업에서만 조명과 위치가 안정된 저위험 후보를 로컬 비교에 사용합니다. 정상 자료를 매번 지정할 필요가 없습니다. 나중에 불량을 지정하면 해당 구간과 앞뒤 15초의 정상 사례를 뺍니다. 모델 가중치는 유지됩니다. 완료 신호를 구분할 수 없는 연결에서는 자동 반영을 보류합니다.

**불량 감지 시 자동 일시정지**는 기본적으로 로컬에서 동작합니다. **보조 AI 설정**은 기본 꺼짐입니다. 사용자 키와 이미지 모델을 등록하고 프린터 내부 영역과 전송 주소에 동의하면, 로컬 정지 후보가 생겼을 때 전후 사진 세 장과 출력 단계·층을 보냅니다. 알림 전용 모드에서는 정지 검토를 요청하지 않습니다. 선택 사항인 첫층 점검은 별도 한도를 지정한 경우에만 추가로 실행하며 알림만 보냅니다.

- 보조 AI가 **정상**으로 판단하면 멈추지 않고 12초간 집중 관찰합니다. 재확인을 직접 켠 경우, 같은 이탈·뭉침이 새 영상에서 계속될 때만 예산 안에서 한 번 더 확인합니다. 두 번째 답도 정상이거나 판단을 보류하면 정지하지 않습니다.
- 불량 종류가 일치하면 새 영상과 프린터 상태를 다시 확인합니다. 보조 AI 혼자 불량으로 판단해도 멈추지 않습니다.
- 보조 AI가 **판단 보류**로 정상 응답한 경우, 전송 이후 서로 다른 새 사진 두 장에 같은 이탈·뭉침이 연속으로 확인돼야 정지할 수 있습니다. 점수만 높거나 로컬 카메라가 가려진 경우에는 정지하지 않습니다.
- 시간 초과·통신 오류·잘못된 응답·예산 소진 시 감시와 알림만 유지합니다. 로컬 단독 정지로 돌아가려면 보조 AI를 끄세요.

**부위별 학습 준비**는 한 번의 불량 표시로 출력물, 노즐, 노즐 아래 경로에 맞는 로컬 사례를 선별합니다. 노즐을 놓치거나 첫층 위치가 불확실하면 해당 부위는 건너뜁니다. 감시 중 최근 기록에서 부위별 수를 확인할 수 있습니다. 이 새 사례는 별도 비교용으로만 사용하며 모델 가중치와 정지 조건을 바꾸지 않습니다.

카메라 대기 중에도 기존 연결을 유지하면서 예산과 다른 설정을 저장하거나 보조 AI를 끌 수 있습니다. 전송 범위·모델·키를 바꾸려면 실시간 미리보기에서 다시 동의하세요. 응답은 최대 15.5초간 기다리며 계속 영상을 분석합니다. 중간에 근거가 끊기면 해당 요청으로는 멈추지 않습니다. 답이 온 뒤 새 사진에서 같은 불량이 이어지고 프린터와 작업도 다시 확인된 경우에만 일시정지합니다. 같은 노즐 아래에서 이탈한 출력물이 뭉치거나 함께 움직일 때는 두 장 연속으로 이상이 다시 확인돼야 합니다. 위치를 놓치거나 가려지면 정지를 보류합니다. 두 모드 모두 프린터 상태를 다시 조회하는 사이 새 영상이 들어오면 정지 직전에 다시 분석합니다. 최신 장면을 제때 검증할 수 없으면 멈추지 않습니다.

[연결 규격과 검증 방법](BUILD.md)을 먼저 확인하세요. 개인 키는 Windows 사용자별로 보호합니다. 앱의 한도는 사용자가 설정한 예약액 기준입니다. 제공자가 알려 준 입력·출력 토큰과 해당 응답 수를 따로 표시합니다. 실제 요금·청구 한도는 제공자에서 확인하세요. 초기 이탈은 여전히 놓칠 수 있습니다.

## 출력 위험 지수와 원점수

큰 숫자는 모델 간 일치 정도와 시간에 따른 증거를 합친 **위험 지수**입니다. 통계적으로 보정된 불량 확률은 아닙니다. L과 S는 선택한 영역의 두 모델 원점수입니다. 같은 프린터의 서로 다른 정상 사진 두 장과 닮을수록 모델 간 일치 정도를 더 많이 반영합니다. 정상 근거가 부족하거나 불량 유형이 감지된 장면은 높은 원점수를 유지합니다. 한 모델만 높아도 같은 영역에서 연속 확인이 쌓이면 그 모델의 원점수까지 반영합니다. 노즐 아래 동반 이동은 먼저 알리고, 변형까지 확인되거나 베드 이탈이 확인되면 모델 점수가 낮아도 별도로 판정합니다.

가림이 의심되는 동안에는 확대 영역과 주변 화면을 서로 대조합니다. 두 범위가 정상 사례와 유사하면 확대 화면만의 고점도 주변과 비교합니다. 가림으로 판정한 장면은 정상 자동 학습에서 제외합니다. 새 타임랩스에는 위험 지수와 판정 영역의 원점수를 함께 보관합니다. 구버전의 영상과 기록은 당시의 점수를 유지합니다.

**감시 설정 → 실시간 영상과 AI 분석 밝기 보정**으로 헤드 이동에 따른 밝기 변화를 줄일 수 있습니다. 카메라의 노출 설정과 녹화 원본은 유지됩니다.

보정을 켜면 실시간 화면과 과거 정상·불량 학습 사진 모두 전체 화면 밝기를 먼저 맞춘 뒤 분석 영역을 자릅니다. 유형 분류기도 같은 방식으로 학습한 계수를 사용합니다. 새 기록은 저장된 화소의 처리 상태와 분석에 사용한 보정 버전(`p90-v1`)을 따로 남깁니다. 설정을 바꾸면 원본에서 개인 특징을 다시 계산합니다. 이전 점수와 분류는 유지됩니다. 빛 반사나 처음 보는 형상에서 오탐이 생길 수 있으므로 새 환경에서는 알림 전용으로 먼저 확인하세요.

복합 감시에서 한 모델만 높고 다른 모델이 25% 미만이면 해당 영역과 확대 영역이 모두 정상 사례와 유사할 때 단독 정지를 보류합니다. 이탈·뭉침이나 두 모델의 동시 감지는 계속 판정합니다. 정상과 비슷한 불량은 놓칠 수 있습니다.

확대 화면은 정상과 일치하고 해당 영역은 부분적으로만 일치하거나, 같은 단독 고점이 지속되면서 정상 일치가 끊기면 최대 두 배의 연속 확인이 필요합니다. 부분 일치만으로 정상 학습을 하지 않습니다. 엉킴 증가는 새로 생긴 선이 유지되면서 추가로 늘어난 장면만 셉니다.

## v1.6 출력물 이탈과 노즐 뭉침

**감시 설정 → 출력물 이탈과 노즐 뭉침 추적**을 켜면 AI 점수와 별도로 움직임을 판정합니다. 고정된 배경을 기준으로 출력물이 옮겨진 뒤 원래 자리가 비거나, 노즐 아래 변형되는 덩어리가 헤드와 함께 여러 번 방향을 바꾸면 재확인합니다. 두 번 연속 조건을 충족하면 자동 정지 모드에서는 일시정지를 요청합니다. 알림 전용과 카메라 전용은 프린터에 명령을 보내지 않습니다.

기존 움직임 추적 설정이 이어집니다. 어두운 물체와 밝은 베드의 경계가 잘 보이는 고정 카메라에 적합합니다. 작은 이탈, 배경과 비슷한 색, 가림, 움직이는 베드에서는 놓치거나 잘못 감지할 수 있습니다. 처음에는 알림 전용으로 확인하세요.

개인 학습은 분류별로 작업과 시간대를 나누어 최대 24장씩 비교합니다. 동일 파일은 한 표만 주며 상충하는 분류는 투표에서 뺍니다. 노즐 아래 윤곽이 보이면 이탈과 뭉침을 함께 비교할 수 있습니다. 사진 유사도만으로 정지하지 않습니다.

## v1.5 타임랩스와 학습 자료

**감시 설정 → 촬영·학습**에서 자동 촬영을 켜고 기기별 저장 폴더, 5·10·30·60초 또는 레이어별 촬영, 재생 속도와 보관 한도를 지정하세요. 기본은 10초 간격, 30fps, 30일, 10GB입니다. 감시 중인 작업이 끝나면 Windows Media Foundation으로 H.264 MP4를 생성하고 검증합니다. 실행 파일과 함께 `LayerWatch.Video.dll`을 보관하세요.

감지와 고득점 장면을 먼저 검토하고 전체 정상 또는 구간별로 직접 분류할 수 있습니다. **검토·학습 → 보관 관리**에서 분류한 사진과 JSON을 내보냅니다. 학습 후보는 별도의 1024MB 한도로 관리합니다. 사용자가 분류한 사진은 기기별 사례 비교에 반영됩니다. 모델 가중치는 변경되지 않습니다.

## 감시 기능과 한계

- Light와 Standard 두 모델의 점수와 감지 지속 시간을 함께 봅니다. 자이로이드처럼 반복되는 무늬와 새로 늘어나는 불규칙한 선을 비교해 오탐을 줄입니다.
- 위치 변화가 지속되면 베드 이탈 가능성을 알립니다. 확대 영역에서 스파게티, 압출 부족, 첫층 이상 후보도 표시합니다. 단순한 위치 변화나 보조 분류만으로 출력이 멈추지는 않습니다.
- 첫층 이상은 공개 자료 확대 시험에서 2건 모두 놓쳤습니다. 베드 이동, 가림, 반사도 판정에 영향을 줍니다. 감시 결과에 오탐과 누락이 있을 수 있습니다. [검증 조건과 결과](BUILD.md)를 확인하세요.
- 여러 장치를 2·4·6·9분할과 페이지로 표시합니다. 보이지 않는 페이지도 계속 감시합니다. 모의 장치 10대로 화면 전환과 기기별 정지 요청을 검증했습니다. 실제 처리량은 PC와 카메라 환경에 따라 달라집니다.

## 저장과 통신

기기별 설정, 감지 사진, 직접 분류한 사례는 실행 폴더의 `Data`에 저장합니다. 저장한 인증 정보는 Windows 사용자 계정으로 암호화합니다. 사진 보관 기간과 용량은 기기별로 조절할 수 있습니다. 다른 사람에게 전달할 때는 원본 ZIP을 사용하세요.

기본 영상 분석은 PC에서 실행됩니다. 보조 AI를 켜면 동의한 영역을 선택한 서버가 함께 분석합니다. Telegram과 ntfy는 기본으로 꺼져 있으며 직접 설정한 경우에만 알림을 전송합니다. 시작할 때 GitHub 공개 API에서 최신 정식 버전을 확인합니다. 상단 **업데이트**에서 자동 확인을 끄거나 수동으로 확인할 수 있습니다. 자동 다운로드나 설치는 하지 않습니다.

## 출처와 라이선스

- LayerWatch 소스는 [AGPL-3.0-only](LICENSE)로 제공합니다.
- PrintGuard detection model weights Copyright (C) 2026 Oliver Bravery. [PrintGuard v3.1.1](https://github.com/oliverbravery/PrintGuard/tree/v3.1.1/models)의 Light와 Standard 원본 모델에는 [AGPL-3.0-only 및 저작자 표시 조건](Notices/LICENSE.md)이 적용됩니다.
- SKZ 공개 자료를 사용해 학습한 별도 분류 계수 `close.json`과 `close-p90-v1.json`은 [CC BY-SA 4.0](Notices/LayerWatch-SKZ.txt)으로 제공합니다. 다른 구성 요소의 고지문은 [Notices](Notices)에 있습니다.

---

## English

LayerWatch monitors one or more 3D printers from a Windows PC. It analyzes camera images locally and can notify you or pause a supported printer when signs of a print failure persist. **The app interface is in Korean.** The setup steps below include the Korean button labels.

**[Latest Windows x64 release and downloads](https://github.com/fullmetalsonic/LayerWatch/releases/latest)** · [Korean manual](사용법.txt) · [Build and test notes in Korean](BUILD.md)

**v1.7.0 is a prerelease.** The [release list](https://github.com/fullmetalsonic/LayerWatch/releases) distinguishes previews from stable releases. v1.6.8 remains the stable version. The review workflow and optional AI features described below are in the preview.

**Start in alert-only mode.** During recorded-speed replay of a detachment (F3), the tracker lost the nozzle and missed the pause. Independent first-layer adhesion examples are scarce, and normal prints can still score highly. LayerWatch cannot guarantee safe unattended printing.

**Optional AI review, including Terra, is off by default.** To help prevent false pauses, you can bring your own API key and select a model that accepts images. Check the crop and provider charges before enabling it.

### Connect your first printer

1. Extract the entire ZIP into a new writable folder. Keep `Models` and `Notices` next to `LayerWatch.exe` and run it. The executable is unsigned. You do not need an installer, Python or a cloud AI account.
2. Connect the PC and printer to the same trusted local network. Choose a connection type and give the device a recognizable name. Use **＋ 기기 추가** (Add device) to register more printers.
3. Select **연결 확인** (Check connection). Confirm that the camera and the reported printer status belong to the same machine. Under **감시 설정** (Monitoring settings), select a region that includes the print and some space around it.
4. Leave automatic pause off and select **감시 시작** (Start monitoring). Check the alerts during a normal print. Before enabling **불량 감지 시 자동 일시정지** (Pause on failure), test it on a print you can afford to interrupt. Resume the print yourself after inspecting it.

| Connection | What you need | Automatic pause |
| --- | --- | --- |
| FlashForge Adventurer 5M Pro | Use **자동 찾기** (Auto-discover) or enter the local IP address. Find the eight-character Printer ID under Settings → Network → Network Mode on the printer. LAN Only can stay off so you can keep using Flash Studio and the mobile app. | Supported |
| OctoPrint | Server base URL and an application key. Leave the camera URL blank to try the default webcam stream, or supply a direct URL. | Requires job control permission |
| Klipper with Moonraker | Moonraker base URL, an API key if required, and a camera stream or snapshot URL. | Requires `pause_resume` and valid print progress |
| Network camera | Direct HTTP or HTTPS MJPEG stream or JPEG snapshot URL. RTSP, WebRTC and HLS are unsupported. | Alerts and records only |

### Auto monitoring

Switch **Auto** on in the printer detail view to follow jobs started from Flash Studio, the mobile app or the printer itself. LayerWatch checks the connected printer for job status. It joins prints already in progress, suspends analysis during a pause and waits for the next job after completion or cancellation. Leave LayerWatch running in the system tray and keep the PC awake.

Switching Auto off returns to preview. Manual monitoring covers one job. Automatic pause on failure is a separate setting. Standalone cameras cannot report print status, so Auto is unavailable for these connections.

Some printers report 100% while still printing. LayerWatch continues analysis and any enabled recording until the printer reports completion or cancellation. During this interval, detections can raise alerts but cannot pause the printer.

### v1.7 preview

Choose **불량 표시** (Mark failure), select a type and save. Use the timeline for a range. Marking a failure never sends a printer command. **검토·학습** (Review and learning) brings together job history, corrections, exclusions and undo. Local comparison uses stable samples from confirmed completions. Marking a defect also excludes nearby normal examples within 15 seconds. Model weights are unchanged. If a device cannot confirm completion, automatic samples remain pending. Reserving a job for validation excludes that job, jobs on the same local dates and linked copies from both the live risk calculation and regional indexes. Manually reviewed labels remain distinct from unconfirmed automatic samples.

Automatic pause works locally by default. Optional AI review is off until you supply a key, choose an image-capable model and approve the destination and interior crop. OpenAI Responses and compatible multimodal Chat Completions endpoints are supported. A local pause candidate initiates a review of three crops, print phase and layer. Alert-only mode skips pause reviews. An independent, optional early audit has its own budget and can only alert.

A clear normal vote defers the pause and starts 12 seconds of focused monitoring. An opt-in second request requires new frames and continuing physical evidence of the same fault. A second normal or inconclusive vote blocks the pause. An agreeing fault still needs fresh local confirmation. A valid abstention on the first request permits a pause only for persistent displacement or a carried part or blob independently observed in two fresh images after the submitted triplet. High scores alone cannot override an abstention. A lost track, local occlusion, errors, invalid replies, timeouts and depleted budgets leave monitoring and alerts running. Turn the assistant off to return to local-only pause.

One correction can supply separate local examples of the part, the nozzle or its trailing path. The app rejects unreliable positions and reserves the new regional descriptors for evaluation. They have no pause authority. Neither the classifier weights nor your photos are uploaded for training.

Local analysis continues for the entire request, up to 15.5 seconds of HTTP time. A lost signal, interrupted local evidence, changed job or stale reply blocks a pause. In both modes the app checks for new images during printer preflight and reanalyzes the newest frame before dispatch. If it cannot catch up in time, it skips the pause. A new frame after the reply must confirm the same fault before the printer and job are checked again. A detached part can move with the nozzle and form a blob. The app follows this transition only with a continuous tip track and two distinct, consecutive confirmations. Losing sight of the tip cancels that review. Offline edits can retain the original binding or disable assistance. Changing the key or transmission target requires a live preview and renewed consent. Automatic examples and candidates rotate within half of the training quota. Human labels, explicit exclusions and reserved examples stay protected.

Keys are protected for the current Windows user. App budgets use user-defined reservations. A separate counter totals reported input and output tokens and shows how many calls supplied usage. Verify prices and billing limits with your provider. See [integration requirements and offline tests](BUILD.md). Early detachment can still go undetected.

### Risk index and raw model scores

The risk index combines model agreement with consecutive observations and physical evidence. It is not a calibrated probability of failure. L and S show raw scores in the selected region. The correction depends on similarity to two distinct normal examples from the same printer. Unfamiliar scenes and suspected defect types retain the higher raw score. A sustained solo signal gains weight with each confirmation. Suspected occlusions are checked across wide and focused views and excluded from automatic learning. A close-up spike is also checked against its surroundings when both views resemble normal examples. Motion under the nozzle may prompt an advisory before deformation is confirmed. New time-lapses retain raw scores alongside the index. Older clips keep their original scores.

Optional brightness correction stabilizes the preview and AI input while retaining the original camera settings and recordings. If one model scores high and the other stays below 25%, LayerWatch checks both the scoring region and the focus crop against known normal examples. Matching views can defer a solo pause. Consensus and physical detection remain active. A failure resembling a normal example may be missed.

With correction enabled, live inference, labelled photos and training frames use the same full-frame meter before cropping. The auxiliary classifiers have separate weights for this mode. New records distinguish stored pixel processing from the analysis version (`p90-v1`). Changing modes rebuilds personal features from source images and preserves old scores and labels. Reflections and unfamiliar shapes can still cause false alarms. Try alert-only monitoring first.

A partial match in the scoring region with a strong normal match in the focus crop can double the number of consecutive checks for that model. This review also applies when a normal match drops out during the same high-score streak. Partial matches do not qualify as normal training images. Strand growth requires fresh evidence on each check.

### Detachment and nozzle buildup in v1.6

With motion tracking enabled, LayerWatch checks for a displaced part against fixed landmarks and for a changing mass that repeatedly follows the print head. Two consecutive confirmations can request a pause even at a low AI score. Alert-only mode and standalone cameras never send printer commands. Existing motion preferences carry over. Use a fixed camera with a clear view of both sides of the nozzle and good contrast against the bed. Occlusion, moving beds and low contrast can cause missed detections or false alarms.

Local comparison samples up to 24 images per label across jobs and time. Duplicate files get one vote and contradictory copies are excluded from voting. A visible protrusion can prompt a combined detachment and buildup hint. Image similarity alone cannot request a pause.

### Timelapse and training data in v1.5

Open **감시 설정 → 촬영·학습** (Settings → Recording and learning) to enable recording and choose a destination per device. Choose capture every 5, 10, 30 or 60 seconds or on layer changes. The default is 10 seconds at 30 fps with a 30-day, 10 GB video limit. Keep `LayerWatch.Video.dll` beside the executable. The app uses Windows Media Foundation to encode H.264 MP4 files and checks the decoded frame count before removing temporary frames.

Use the timeline to review alerts and high scores. Label a frame, a range of suggested samples or all remaining candidates as normal after reviewing them. **검토·학습 → 보관 관리** (Review → Storage) exports labeled JPEGs and JSON. These examples are kept separately with a 1024 MB default limit and used for local comparison. Model weights do not change.

### How to interpret alerts

The Light and Standard models score each image. With the default settings, either model can trigger a detection at 85% for five consecutive checks in the same region. Both models together can trigger it at 75% for three checks or 90% for two. **These scores are model outputs, not measured failure probabilities.**

LayerWatch compares repeating infill such as gyroid with newly accumulating irregular strands. When a repeating pattern is stable and there are no early-print, movement or tangling warnings, the single-model rule requires eight checks. The two-model rules stay active.

Persistent movement can indicate a detached print. A separate classifier can flag possible spaghetti, under-extrusion and first-layer defects in the selected region. A single movement warning and these additional labels are advisory only. The classifier missed both first-layer examples in a small evaluation using cropped public images. Moving beds, reflections and occlusion can also cause false alarms or missed failures.

### Multiple printers and privacy

The overview shows 2, 4, 6 or 9 tiles per page. Monitoring continues on other pages. Select a tile for details or **전체 보기** (Overview) to return. Tests with ten simulated devices verified paging and separate pause commands. Real capacity depends on your PC, cameras and network. Keep the PC awake while monitoring.

- Each printer has its own settings, captures, labeled examples and retention limits. Keep the local `Data` folder private. Saved credentials are encrypted for the current Windows account. Share the original ZIP when moving to a different PC.
- Telegram and ntfy notifications are off by default. **감시 설정 → 휴대폰 알림** (Settings → Phone notifications) lets you configure the destination and optional photo attachments.
- On launch, LayerWatch checks GitHub for the latest stable release without sending printer details or photos. Use **업데이트** (Updates) to disable startup checks or check manually. Downloads and installation are manual.
- To upgrade, finish the current job, close LayerWatch and extract the new ZIP into a separate folder. On the same PC and Windows account, you can copy your existing `Data` folder into the new folder. Run `LayerWatch.exe --preview` first to bypass saved automatic monitoring settings.

### Credits and licenses

LayerWatch source code is licensed under [AGPL-3.0-only](LICENSE). PrintGuard detection model weights Copyright (C) 2026 Oliver Bravery. The unmodified Light and Standard models from [PrintGuard v3.1.1](https://github.com/oliverbravery/PrintGuard/tree/v3.1.1/models) are distributed under [AGPL-3.0-only with attribution requirements](Notices/LICENSE.md). The separate `close.json` and `close-p90-v1.json` classifiers trained on public SKZ data are distributed under [CC BY-SA 4.0](Notices/LayerWatch-SKZ.txt). See [Notices](Notices) for additional licenses.
