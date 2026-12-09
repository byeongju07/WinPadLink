# WinPadLink — Windows 노트북 → iPhone / iPad 키보드·마우스·클립보드·듀얼모니터 공유

Windows 노트북의 **물리 키보드와 마우스 입력을 iPhone·iPad로 직접 전달**하고, **듀얼 모니터 스트리밍** 및 **양방향 클립보드(텍스트·이미지) 공유**를 제공하는 완전 무료 프로젝트입니다.

---

## 버전별 분리 관리 구조 (`releases/`)

기존 파일을 덮어쓰지 않고 모든 버전의 실행 파일(`.exe`), iOS 앱 패키지(`.ipa`), 당시 소스 코드 스냅샷(`src_snapshot/`)을 `releases/v{버전}/` 아래에 독립 보관합니다.

```text
WinPadLink/
├── VERSION.txt                              # 현재 기본 버전 (1.1.0)
├── CHANGELOG.md                             # 버전별 변경 내역
├── releases/
│   ├── v1.0.0/                              # 초기 버전 보관
│   │   ├── WinPadLink_v1.0.0.ipa
│   │   ├── WinPadLinkHost_v1.0.0.exe
│   │   └── RELEASE_NOTES.md
│   └── v1.1.0/                              # 노트북→폰/패드 키보드·마우스 전달 강화 버전
│       ├── WinPadLink_v1.1.0.ipa            # (1_IPA_클라우드_자동빌드.bat 실행 시 생성)
│       ├── WinPadLinkHost_v1.1.0.exe
│       ├── src_snapshot/                    # v1.1.0 소스 코드 전체 백업
│       └── RELEASE_NOTES.md
├── 1_IPA_클라우드_자동빌드.bat               # 버전 지정 가능 & releases/v{버전}/ 에 분리 저장
├── 2_Windows호스트_실행.bat                  # 현재 VERSION.txt 버전의 Windows 호스트 실행
└── 3_버전선택_및_폴더열기.bat                 # v1.0.0 / v1.1.0 등 원하는 버전을 골라 실행 및 폴더 확인
```

* GitHub Releases에서도 태그가 `v1.0.0`, `v1.1.0`, `v1.2.0` 등 버전별로 각각 분리 생성되므로 이전 버전 `.ipa` 다운로드 링크도 덮어쓰이지 않고 그대로 유지됩니다.
* 동일 버전을 다시 빌드하더라도 기존 파일은 자동으로 `releases/v{버전}/backups/`에 타임스탬프가 붙어 백업됩니다.

---

## 실행 및 빌드 방법

1. **Windows 호스트 실행**: `2_Windows호스트_실행.bat` 더블클릭 (`v1.1.0` 실행) — 이전 버전을 실행하거나 비교하려면 `3_버전선택_및_폴더열기.bat` 실행
2. **SideStore용 `WinPadLink_v1.1.0.ipa` 빌드**: `1_IPA_클라우드_자동빌드.bat` 실행 → `Enter` (또는 원하는 새 버전 번호 입력) → GitHub 토큰 입력 → `releases\v1.1.0\WinPadLink_v1.1.0.ipa` 로 분리 저장 완료
