# LayerWatch

**[English](#english)** · Local AI monitoring for 3D printers on Windows, with optional automatic pause.

Windows PC에서 3D 프린터 영상을 로컬 AI로 분석합니다. 한 대는 상세 화면으로, 여러 대는 한 화면에 모아 볼 수 있습니다. 불량 징후가 이어지면 알림을 보내거나 지원 기기의 출력을 일시정지할 수 있습니다.

**[Windows x64 포터블 ZIP 다운로드](https://github.com/fullmetalsonic/LayerWatch/releases/download/v1.4.0/LayerWatch-1.4.0-win-x64.zip)** · [정식 릴리스](https://github.com/fullmetalsonic/LayerWatch/releases/latest) · [한국어 사용법](사용법.txt) · [빌드와 검증](BUILD.md)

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

## 감시 기능과 한계

- Light와 Standard 두 모델의 점수와 감지 지속 시간을 함께 봅니다. 자이로이드처럼 반복되는 무늬와 새로 늘어나는 불규칙한 선을 비교해 오탐을 줄입니다.
- 위치 변화가 지속되면 베드 이탈 가능성을 알립니다. 확대 영역에서 스파게티, 압출 부족, 첫층 이상 후보도 표시합니다. 위치 변화나 보조 분류만으로 출력이 멈추지는 않습니다.
- 첫층 이상은 공개 자료 확대 시험에서 2건 모두 놓쳤습니다. 베드 이동, 가림, 반사도 판정에 영향을 줍니다. 감시 결과에 오탐과 누락이 있을 수 있습니다. [검증 조건과 결과](BUILD.md)를 확인하세요.
- 여러 장치를 2·4·6·9분할과 페이지로 표시합니다. 보이지 않는 페이지도 계속 감시합니다. 모의 장치 10대로 화면 전환과 기기별 정지 요청을 검증했습니다. 실제 처리량은 PC와 카메라 환경에 따라 달라집니다.

## 저장과 통신

기기별 설정, 감지 사진, 직접 분류한 사례는 실행 폴더의 `Data`에 저장합니다. 저장한 인증 정보는 Windows 사용자 계정으로 암호화합니다. 사진 보관 기간과 용량은 기기별로 조절할 수 있습니다. 다른 사람에게 전달할 때는 원본 ZIP을 사용하세요.

영상 분석은 PC에서 실행됩니다. Telegram과 ntfy는 기본으로 꺼져 있으며 직접 설정한 경우에만 알림을 전송합니다. 시작할 때 GitHub 공개 API에서 최신 정식 버전을 확인합니다. 상단 **업데이트**에서 자동 확인을 끄거나 수동으로 확인할 수 있습니다. 자동 다운로드나 설치는 하지 않습니다.

## 출처와 라이선스

- LayerWatch 소스는 [AGPL-3.0-only](LICENSE)로 제공합니다.
- PrintGuard detection model weights Copyright (C) 2026 Oliver Bravery. [PrintGuard v3.1.1](https://github.com/oliverbravery/PrintGuard/tree/v3.1.1/models)의 Light와 Standard 원본 모델에는 [AGPL-3.0-only 및 저작자 표시 조건](Notices/LICENSE.md)이 적용됩니다.
- SKZ 공개 자료를 사용해 학습한 별도 분류 계수 `close.json`은 [CC BY-SA 4.0](Notices/LayerWatch-SKZ.txt)으로 제공합니다. 다른 구성 요소의 고지문은 [Notices](Notices)에 있습니다.

---

## English

LayerWatch monitors one or more 3D printers from a Windows PC. It analyzes camera images locally and can notify you or pause a supported printer when signs of a print failure persist. **The app interface is in Korean.** The setup steps below include the Korean button labels.

**[Download the Windows x64 portable ZIP](https://github.com/fullmetalsonic/LayerWatch/releases/download/v1.4.0/LayerWatch-1.4.0-win-x64.zip)** · [Latest release](https://github.com/fullmetalsonic/LayerWatch/releases/latest) · [Korean manual](사용법.txt) · [Build and test notes in Korean](BUILD.md)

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

### How to interpret alerts

The Light and Standard models score each image. With the default settings, either model can trigger a detection at 85% for five consecutive checks in the same region. Both models together can trigger it at 75% for three checks or 90% for two. **These scores are model outputs, not measured failure probabilities.**

LayerWatch compares repeating infill such as gyroid with newly accumulating irregular strands. When a repeating pattern is stable and there are no early-print, movement or tangling warnings, the single-model rule requires eight checks. The two-model rules stay active.

Persistent movement can indicate a detached print. A separate classifier can flag possible spaghetti, under-extrusion and first-layer defects in the selected region. Movement and these additional labels are advisory only. The classifier missed both first-layer examples in a small evaluation using cropped public images. Moving beds, reflections and occlusion can also cause false alarms or missed failures.

### Multiple printers and privacy

The overview shows 2, 4, 6 or 9 tiles per page. Monitoring continues on other pages. Select a tile for details or **전체 보기** (Overview) to return. Tests with ten simulated devices verified paging and separate pause commands. Real capacity depends on your PC, cameras and network. Keep the PC awake while monitoring.

- Each printer has its own settings, captures, labeled examples and retention limits. Keep the local `Data` folder private. Saved credentials are encrypted for the current Windows account. Share the original ZIP when moving to a different PC.
- Telegram and ntfy notifications are off by default. **휴대폰 알림** (Phone notifications) lets you configure the destination and optional photo attachments.
- On launch, LayerWatch checks GitHub for the latest stable release without sending printer details or photos. Use **업데이트** (Updates) to disable startup checks or check manually. Downloads and installation are manual.
- To upgrade, finish the current job, close LayerWatch and extract the new ZIP into a separate folder. On the same PC and Windows account, you can copy your existing `Data` folder into the new folder. Run `LayerWatch.exe --preview` first to bypass saved automatic monitoring settings.

### Credits and licenses

LayerWatch source code is licensed under [AGPL-3.0-only](LICENSE). PrintGuard detection model weights Copyright (C) 2026 Oliver Bravery. The unmodified Light and Standard models from [PrintGuard v3.1.1](https://github.com/oliverbravery/PrintGuard/tree/v3.1.1/models) are distributed under [AGPL-3.0-only with attribution requirements](Notices/LICENSE.md). The separate `close.json` classifiers trained on public SKZ data are distributed under [CC BY-SA 4.0](Notices/LayerWatch-SKZ.txt). See [Notices](Notices) for additional licenses.
