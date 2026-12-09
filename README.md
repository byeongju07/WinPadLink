# WinPadLink — Windows ↔ iPhone / iPad 통합 연동 (무료·오픈소스)

Windows 노트북과 iPhone·iPad를 연결해 **듀얼 모니터 스트리밍**, **마우스·키보드 공유(양방향: 터치/트랙패드 제어 + BLE HID 물리 마우스·키보드 에뮬레이션)**, **양방향 클립보드(텍스트·이미지) 공유**를 제공하는 완전 무료 자체 개발 프로젝트입니다.

---

## 프로젝트 구성

* `1_IPA_클라우드_자동빌드.bat` (`build_ipa_via_github.ps1`)
  * Mac이나 Git이 설치되어 있지 않아도 무료 GitHub Actions(`macos-latest`)를 이용해 SideStore 설치용 **`WinPadLink.ipa`** 파일을 자동으로 빌드하고 다운로드합니다.
* `2_Windows호스트_실행.bat` (`windows/WinPadLinkHost.exe`)
  * 이 Windows 노트북에서 바로 실행되는 단일 실행 파일입니다(별도 런타임 설치 불필요).
* `ios/`
  * iPhone·iPad 겸용(Universal) 네이티브 SwiftUI 앱 소스 코드 및 XcodeGen(`project.yml`) 설정입니다.
* `.github/workflows/build-ipa.yml`
  * GitHub에 업로드 시 자동으로 무서명 `WinPadLink.ipa`를 생성하고 GitHub Releases 및 Artifacts에 게시합니다.

---

## 1단계: SideStore용 `WinPadLink.ipa` 파일 만들기 (약 2~3분)

1. 폴더 안의 **`1_IPA_클라우드_자동빌드.bat`** 파일을 더블클릭해 실행합니다.
2. 안내에 따라 `Y`를 눌러 브라우저에서 GitHub 토큰 발급 페이지를 엽니다 (`repo`, `workflow` 권한 자동 체크됨).
3. 하단 **Generate token**을 눌러 발급된 `ghp_...` 토큰을 복사해 창에 붙여넣고 `Enter`를 누릅니다.
4. 자동으로 GitHub에 `WinPadLink` 저장소가 생성되고 macOS 클라우드 빌드가 진행되며, 완료 즉시 이 폴더에 **`WinPadLink.ipa`** 파일이 다운로드됩니다.
   * 또는 아이폰/아이패드 Safari에서 `https://github.com/<본인GitHub아이디>/WinPadLink/releases/latest` 로 접속해 `WinPadLink.ipa`를 기기로 직접 다운로드할 수도 있습니다.
5. iPhone / iPad에서 **SideStore** 앱을 열고 **My Apps → 상단 `+` 버튼**을 눌러 `WinPadLink.ipa`를 설치합니다.

---

## 2단계: Windows 노트북과 연결하기

1. Windows 노트북에서 **`2_Windows호스트_실행.bat`** (또는 `windows\WinPadLinkHost.exe`)를 실행합니다.
   * 처음 실행 시 **Windows 방화벽 액세스 허용** 창이 뜨면 **개인 네트워크 / 공용 네트워크 모두 허용**을 체크해 주세요.
2. Windows 노트북과 iPhone/iPad를 **같은 Wi-Fi**(또는 아이폰 USB/Wi-Fi 개인용 핫스팟)에 연결합니다.
3. iPhone/iPad에서 **WinPadLink** 앱을 실행하고 상단 **[PC 연결]**을 누르면 노트북이 자동 검색됩니다. 탭하면 즉시 연결됩니다(수동 IP 입력도 지원).

---

## 주요 기능 사용법

### 1. 듀얼 모니터 (화면 복제 및 화면 확장)
* **기본 사용**: 연결 즉시 Windows 화면이 실시간 스트리밍되며, 화면 터치(좌클릭), 길게 누르기(우클릭), 드래그, 두 번 탭(더블클릭), 전체화면 모드, 핀치 줌을 지원합니다.
* **진짜 확장 보조 모니터로 쓰기**:
  * 노트북에 물리 모니터가 1개뿐일 때 화면 복제가 아닌 **독립된 2번 확장 모니터**로 쓰려면 오픈소스 가상 디스플레이 드라이버(예: `Virtual-Display-Driver`)를 설치해 가상 모니터를 추가한 뒤, `WinPadLinkHost.exe`에서 **[모니터 새로고침] → `모니터 2 (확장/보조 모니터)`**를 선택하세요.

### 2. 마우스·키보드 공유 (양방향)
* **iPhone/iPad → Windows 제어**: 앱 하단 **[트랙패드·키보드]** 탭에서 멀티터치 트랙패드, 우측 휠 스크롤 바, 드래그 잠금, 한글/영문 텍스트 입력 및 `Win` / `Ctrl` / `Alt` / `한/영` / `복사·붙여넣기` 단축키를 사용할 수 있습니다.
* **Windows 물리 마우스·키보드 → iPad/iPhone 자체 화면 제어 (BLE HID)**:
  1. `WinPadLinkHost.exe`의 4번 항목에서 **[BLE 마우스·키보드 켜기]** 버튼을 클릭합니다.
  2. iPad/iPhone의 **[설정 → Bluetooth]**에서 노트북 이름을 탭해 페어링합니다.
  3. 노트북에서 **`Ctrl + Alt + S`** 단축키를 누르거나 **화면 끝 자동전환(왼쪽/오른쪽 끝)** 옵션을 켜고 마우스를 화면 끝으로 밀면, 노트북의 마우스 커서와 키보드 입력이 즉시 iPad/iPhone으로 넘어갑니다! (한/영 키 입력 시 iOS 언어 전환 지원, 다시 `Ctrl + Alt + S`를 누르면 Windows로 복귀)

### 3. 양방향 클립보드 공유 (텍스트 + 이미지)
* **Windows → iOS**: 노트북에서 텍스트나 화면 캡처(`Win + Shift + S`)를 복사(`Ctrl + C`)하면 연결된 iPhone/iPad 클립보드에 즉시 자동 복사되어 바로 붙여넣기할 수 있습니다.
* **iOS → Windows**: iPhone/iPad에서 텍스트나 이미지를 복사한 뒤 WinPadLink 앱으로 전환하거나 **[현재 iOS 클립보드 → PC 전송]**을 누르면 Windows 클립보드에 즉시 반영됩니다.
