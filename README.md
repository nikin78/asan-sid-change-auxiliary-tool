# SID 변경 사전·사후 보조 도구

![지원 환경](https://img.shields.io/badge/Windows_10%2F11_·_WinPE-.NET_Framework_4.8-005658)
[![MIT License](https://img.shields.io/badge/License-MIT-006769)](LICENSE)
[![Latest Release](https://img.shields.io/github/v/release/nikin78/asan-sid-change-auxiliary-tool?label=Latest%20Release)](https://github.com/nikin78/asan-sid-change-auxiliary-tool/releases/latest)

SID 변경 전에는 보조 디스크의 부팅 충돌을 점검하고 WinPE 부팅을 준비합니다.
변경 후에는 인쇄 대기열과 Spooler 서비스를 복구합니다. SID 변경 자체는 별도 도구에서 수행합니다.

브랜드·PC 정보, 조건부 경고, 번호 탭과 카드, 상태바와 접이식 로그의 네 구역으로 구성됩니다.

![v3.0.1 사전 작업과 사후 작업 화면 예시](docs/images/gui_overview.svg)

```mermaid
flowchart TD
    A{실행 환경} -->|Windows| B{작업 선택}
    B -->|사전| C{STEP 1 내장 디스크 점검}
    C -->|충돌| D[정리 후 재점검 또는 IGNORE 확인]
    D -->|정리| C
    D -->|위험 확인| E[STEP 2 USB와 부팅 방식 선택]
    C -->|충돌 없음| E
    C -->|분리 부팅 또는 위치 불명| F[자동 작업 차단 및 수동 확인]
    E --> G[확인 후 재부팅]
    B -->|사후| H[대기열 정리 및 Spooler 재검증]
    A -->|WinPE| I[내장 디스크 비상 복구]
```

## 빠른 시작

1. [v3.0.1 릴리스](https://github.com/nikin78/asan-sid-change-auxiliary-tool/releases/tag/v3.0.1)의 `SID_Change_Aux_Tool_v3.0.1.exe`와 `SHA256SUMS.txt`를 준비합니다. 아래 해시를 해당 파일의 기록과 대조합니다.
2. 관리자 권한으로 단일 EXE를 실행합니다. 읽기 전용 USB나 공유 폴더에서 실행할 수 있으며 기본 화면에는 콘솔이 열리지 않습니다.
3. **사전 작업** 또는 **사후 작업**을 선택합니다. F5로 현재 화면을 갱신합니다.

```powershell
Get-FileHash .\SID_Change_Aux_Tool_v*.exe -Algorithm SHA256
```

## 작업별 동작

- **사전 작업**에서 보조 내장 디스크의 GPT EFI와 활성 MBR을 검사합니다. 정리는 이름에 `_OLD`를 붙이고 대상 MBR을 비활성화합니다. 분리 부팅은 우회할 수 없습니다.
- **USB 부팅**에는 [OneClick v2.0.0 Core](vendor/oneclick-usb-booting-helper)를 사용합니다. Ventoy는 UEFI 직접 부팅 가능 여부를 확인합니다. 표준 WinPE는 `sources\boot.wim`이 있으면 C: RAMDISK를 선택할 수 있습니다.
- **사후 작업**은 USB 없이도 가능합니다. 호스트와 클라이언트에서 대기 중인 인쇄 작업을 지우고 Spooler를 재시작합니다. 프린터, 드라이버, 공유 설정은 유지합니다.
- **장치 및 프린터 열기**는 사후 작업 탭 하단에서 고전 창을 엽니다. 여기서 프린터를 추가하거나 포트를 관리할 수 있습니다.
- **WinPE 비상 복구**는 시스템 드라이브가 `X:`이면 열립니다. 보호되지 않은 내장 부트로더를 전환하거나 Windows 원본과 대상 EFI 파티션을 선택해 `bcdboot`로 복구합니다.

`--winpe-recovery`는 일반 Windows에서 읽기 전용 미리 보기를 엽니다. `--cli` 또는 화면 초기화 실패 시 콘솔을 사용합니다.
WinPE에도 .NET Framework 4.8 호환 실행 환경이 필요합니다.

오류 로그는 `%LOCALAPPDATA%\AsanSidChangeTool\Logs`에 저장됩니다.
**진단 리포트**는 마스킹한 내용을 파일로 저장하고 클립보드에 복사합니다. 외부 전달 전 내용을 확인하세요.

## BIOS 단축키

| 제조사 | BIOS 설정 | 1회 부팅 메뉴 |
| --- | --- | --- |
| HP | `F10` | `F9` ([HP](https://support.hp.com/sk-en/document/ish_6930187-6931079-16)) |
| Dell | `F2` | `F12` ([Dell](https://www.dell.com/support/kbdoc/en-us/000126121/access-uefi-bios-system-setup-from-windows-on-your-dell-system)) |
| 삼성 데스크톱 | `F2` | `F10` · 구형 `Esc` ([삼성전자서비스](https://www.samsungsvc.co.kr/solution/34402)) |
| Lenovo ThinkCentre | `F1` | `F12` ([BIOS](https://support.lenovo.com/us/en/solutions/ht500217) · [부팅 메뉴](https://support.lenovo.com/us/en/solutions/ht104668)) |

## 빌드 및 테스트

C# .NET Framework 4.8 단일 WinExe에 Core 소스를 포함해 컴파일합니다. 구 배치판은 [v2.5.0](https://github.com/nikin78/asan-sid-change-auxiliary-tool/tree/v2.5.0)에 보존했습니다.

Windows PowerShell 5.1에서 저장소 루트를 기준으로 실행합니다. 빌드 결과와 해시 목록은 `dist\`에 생성됩니다.

```powershell
git submodule update --init --recursive
.\tools\Build-Tool.ps1
.\tools\Build-Tool.ps1 -VerifyOnly
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe" .\tests\AsanSidChangeTool.Tests\AsanSidChangeTool.Tests.csproj /p:Configuration=Release
.\tests\AsanSidChangeTool.Tests\bin\Release\AsanSidChangeTool.Tests.exe
$exe = ".\dist\SID_Change_Aux_Tool_v$((Get-Content VERSION -Raw).Trim()).exe"
(Start-Process $exe -ArgumentList '--smoke-exit' -Wait -PassThru).ExitCode
(Start-Process $exe -ArgumentList '--winpe-recovery','--smoke-exit' -Wait -PassThru).ExitCode
```

스모크는 창이 표시되면 장치 조회와 시작 시 RAMDISK 정리를 건너뛰고 종료합니다. 성공 코드는 0입니다.

## 주의사항 및 라이선스

부팅 구성을 변경하기 전에 데이터를 백업하고 복구 매체와 대상 디스크를 확인하세요.
재부팅 전 작업을 저장하세요. 스풀러 초기화로 삭제된 인쇄 작업은 복구할 수 없습니다.

[MIT License](LICENSE) 조건에 따라 보증 없이 현 상태 그대로(AS-IS) 제공합니다.
