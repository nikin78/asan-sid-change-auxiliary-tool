# SID 변경 보조 도구

Windows SID 변경 전 내장 부트로더 충돌을 정리하고 WinPE USB로 부팅한다. 변경 후 프린터 스풀러를 초기화한다.

[![최신 릴리스](https://img.shields.io/github/v/release/nikin78/asan-sid-change-auxiliary-tool?label=release)](https://github.com/nikin78/asan-sid-change-auxiliary-tool/releases/latest) [![MIT License](https://img.shields.io/badge/license-MIT-blue)](LICENSE) ![Windows 10/11 · WinPE](https://img.shields.io/badge/Windows-10%2F11%20%7C%20WinPE-0078D4)

```mermaid
flowchart LR
    A["STEP 1 내장 부트로더 충돌 정리"] --> B["STEP 2 부팅 USB 재부팅 (OneClick 엔진)"]
    B --> C["WinPE SID 변경"] --> D["사후 프린터 스풀러 초기화"]
```

## 빠른 시작

`SID_Change_Aux_Tool.bat`을 내려받아 더블클릭하고 관리자 권한 요청을 승인한다. [최신 릴리스](https://github.com/nikin78/asan-sid-change-auxiliary-tool/releases/latest)

읽기 전용 USB에서 실행할 수 있으며 원본 USB에 쓰지 않는다. 공유폴더·네트워크 드라이브에서는 더블클릭으로 실행해 로컬 스테이징을 사용한다.

## 1. STEP 1 내장 부트로더 충돌 정리

보조 디스크에 잔존 EFI 또는 MBR 충돌이 표시되면 **잔존 부트로더 정리**를 실행한다. 분리 부팅 경고가 뜨면 디스크 구성을 먼저 확인한다.

![STEP 1 내장 디스크 EFI 충돌 감지](docs/images/02_pre_sid_conflict.png)

## 2. STEP 2 부팅 USB 선택

WinPE 또는 Ventoy USB를 선택하고 **선택한 USB로 재부팅**을 누른다. 직접 부팅이 제한되면 **고급 부팅으로 이동**의 **장치 사용**에서 USB를 선택한다.

![STEP 2 USB 부팅 준비 완료](docs/images/01_pre_sid_ready.png)

## 3. Windows 복귀 후 프린터 스풀러 초기화

WinPE에서 SID 변경을 마치고 Windows로 돌아온 뒤 **SID 변경 후 프린터 복구**에서 **프린터 스풀러 초기화**를 실행한다. 프린터 공유 PC와 클라이언트에서 각각 실행한다.

![사후 프린터 스풀러 초기화 화면](docs/images/03_post_sid_spooler.png)

**WinPE 비상 복구** · Windows가 부팅되지 않으면 WinPE에서 같은 BAT를 실행한다.<br>
비상 복구 창에서 대상 디스크를 확인하고 **선택 디스크 전환**으로 백업된 부트로더를 복구한다.

## BIOS · 부팅 메뉴

| 제조사 | BIOS 설정 | 1회 부팅 메뉴 |
| --- | --- | --- |
| HP | `F10` | `F9` ([HP](https://support.hp.com/sk-en/document/ish_6930187-6931079-16)) |
| Dell | `F2` | `F12` ([Dell](https://www.dell.com/support/kbdoc/en-us/000126121/access-uefi-bios-system-setup-from-windows-on-your-dell-system)) |
| 삼성 데스크톱 | `F2` | `F10` · 구형 `Esc` ([삼성전자서비스](https://www.samsungsvc.co.kr/solution/34402)) |
| Lenovo ThinkCentre | `F1` | `F12` ([BIOS](https://support.lenovo.com/us/en/solutions/ht500217) · [부팅 메뉴](https://support.lenovo.com/us/en/solutions/ht104668)) |
| ASUS 메인보드 | `Del` / `F2` | `F8` ([ASUS](https://www.asus.com/microsite/2013/mb/8series_motherboards/book/book_2/diy_guide.pdf#page=20)) |

## 요구 환경 · 빌드

- Windows 10/11 또는 PowerShell 5.1을 포함한 WinPE. 1회성 직접 USB 부팅은 UEFI에서 지원한다.
- SHA-256은 릴리스의 `SHA256SUMS.txt`와 비교한다. `Get-FileHash .\SID_Change_Aux_Tool.bat -Algorithm SHA256`
- 빌드 시 OneClick v1.2.0 엔진을 배포 BAT에 포함한다. BAT 한 파일로 오프라인 실행할 수 있다. [oneclick-usb-booting-helper](https://github.com/nikin78/oneclick-usb-booting-helper)

```powershell
git clone --recursive https://github.com/nikin78/asan-sid-change-auxiliary-tool.git
cd asan-sid-change-auxiliary-tool
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Build-Tool.ps1
powershell -STA -NoProfile -ExecutionPolicy Bypass -File tools\Test-Tool.ps1
```

## 주의사항 · 제보

정리는 보조 디스크의 부트로더 이름과 MBR 활성 플래그를 변경한다. USB 1회 부팅과 Windows 부팅 우선순위 설정은 NVRAM에 반영된다.<br>
스풀러 초기화는 서비스를 재시작하고 대기 중인 인쇄 작업을 삭제한다. 소프트웨어는 보증 없이 AS-IS로 제공한다.

버그 제보에는 **진단 리포트**에서 저장한 파일을 첨부한다. [GitHub Issues](https://github.com/nikin78/asan-sid-change-auxiliary-tool/issues)<br>
[변경 이력](CHANGELOG.md) · [설계 문서](docs/DIRECTION_AND_DECISIONS.md) · [MIT 라이선스](LICENSE)
