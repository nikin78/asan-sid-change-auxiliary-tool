# AGENTS.md — Asan SID Change Auxiliary Tool (`asan-sid-change-auxiliary-tool`)

## 1. 언어 및 작업 원칙

- 모든 설명, 보고, 계획, 사용자 문서는 **한국어**로 작성한다.
- 사용자가 명시적으로 요청한 범위 외의 정상 동작 코드는 임의로 리팩토링하거나 삭제하지 않는다.
- 수정 전 대상 모듈·서비스와 영향 범위를 분석하며, 승인된 단계별 범위 내에서 자율적으로 구현·검증을 수행한다.

## 2. 실행 환경 및 단일 `.exe` 아키텍처 (`v3.0.0+`)

- `v3.0.0`의 배포 파일은 `dist/SID_Change_Aux_Tool_v3.0.0.exe`다. `tools/Build-Tool.ps1`로 빌드하고 `-VerifyOnly`로 PE GUI 서브시스템, 참조 어셈블리, 버전 및 SHA-256을 재검증한다.

- 대상 환경은 서울아산병원 오프라인·망분리 Windows 10 / Windows 11 데스크톱 및 WinPE(`X:`, PhoenixPE 등) 비상 복구 환경이다. 골든 이미지 복제 환경의 WMI 손상·AD 도메인 지연 가능성을 항상 고려한다.
- 제품 코드는 C# **.NET Framework 4.8** 단일 실행 파일(`OutputType=WinExe`, `PlatformTarget=AnyCPU`, `Prefer32Bit=false`)로 작성하며, 빌드·검증 보조 스크립트는 Windows PowerShell 5.1을 지원한다.
- `app.manifest`에 `requireAdministrator` 권한 상승 및 **Per-Monitor V2 DPI**(`PerMonitorV2, PerMonitor` + `true/PM`) 설정을 내장한다.
- USB 부팅·디스크 분류·Raw FAT 리더·4단계 UEFI BootNext·WinPE `C:` RAMDISK 폴백 엔진은 고정 서브모듈 `vendor/oneclick-usb-booting-helper` (`v2.0.0`, `apiVersion=2.0`, `coreRoot=src/OneClickUsbBoot.Core`)의 C# 소스를 `<Compile Include>`로 직접 포함 컴파일한다.
- 최종 배포 산출물은 **`dist/SID_Change_Aux_Tool_v{VERSION}.exe`** 단일 파일(+ `dist/SHA256SUMS.txt`)이며, **외부 DLL 의존성은 0개**(.NET Framework 4.8 기본 GAC/BCL 어셈블리만 참조)여야 한다.
- GUI는 전역 디자인 규격 `asan-desktop-ui` 토큰(딥 틸 `#005658`/`#0B4F51`, 아산 그린 `#006769`, 오렌지 포인트 `#F68B1F`, 자체 GDI+ 벡터 심볼, 점선 비활성 버튼 + 부모 라우팅 사유 툴팁, 상용 한국어 UX 라이팅)을 준수한다.

## UI 디자인 시스템 보존 규칙

- Asan Desktop UI Design System의 기준은 `v2.5.0:modules/06_Gui_WinForms.ps1`과 같은 태그의 `docs/images/01_pre_sid_ready.png`, `02_pre_sid_conflict.png`, `03_post_sid_spooler.png`다. UI 변경 시 세 화면과 대조하여 디자인 일관성을 유지한다.
- 1040×720(최소 960×640) 4-Zone 고정 셸을 유지한다. 브랜드·오렌지 구분선·메타 바(82px), 조건부 치명 경고(36px), 번호 탭과 카드 패널, 상태바와 접이식 다크 로그 콘솔(38↔114px)을 공통 DPI 기준으로 배치한다.
- `AsanTheme`의 컬러·폰트 토큰과 드라이브·부팅 화살표·오렌지 체크 배지 GDI+ 심볼 및 PNG-in-ICO 창 아이콘을 사용한다. WinPE 비상 복구 창도 같은 테마와 카드를 사용한다.
- 내장 디스크·USB·프린터·복구 대상 목록은 `AsanGrid`(`DataGridView`)의 딥 틸 헤더, 교차 행, 상태별 배지와 선택 동작을 유지한다. `ListBox`로 다운그레이드하지 않는다.
- 8종 버튼 스타일과 점선 비활성 버튼, 부모 컨트롤을 통해 표시하는 비활성 사유 툴팁을 유지한다. UI 변경 후 모의 데이터로 두 탭, 4개 메트릭 타일, RAMDISK 선택, WinPE 복구 창과 DPI별 잘림을 검증한다.

## 3. 절대 준수 운영 안전 가드 및 개발 PC 보호 규칙

### 3.1 개발 PC 절대 보호 (Live Mutation 전면 금지)
- 개발·빌드·테스트 PC에서는 `D:\` 드라이브와 `C:\문제해결` 폴더에 접근하지 않으며, 다음 작업을 **절대 실행하지 않는다**:
  1. 실제 디스크 부트로더 이름 변경(`EFI` → `EFI_OLD`, `bootmgr` → `bootmgr_OLD`, `Boot` → `Boot_OLD`) 및 실제 `diskpart inactive` / `active`
  2. 실제 `Spooler` 서비스 중지·재시작·강제 종료 및 실제 `%SystemRoot%\System32\spool\PRINTERS` 대기열 삭제
  3. 실제 UEFI NVRAM 변수·BCD 저장소 수정, `C:\_OneClickPE_Tmp` RAMDISK 스테이징, `bcdboot` 실행
  4. 실제 시스템 재부팅(`shutdown`, `wpeutil`) 및 **워크스페이스 외부 파일/폴더 삭제**
- 모든 상태 변경 로직은 인터페이스(`IBootloaderFileSystem`, `ISpoolerSystemAdapter`, `IDiagnosticStorage`, `IStorageBackend`, `IProcessRunner`, `IFirmwareProvider`, `IRamdiskFileSystem`) 기반 인메모리 Mock 단위 테스트와 컴파일·읽기 전용 스모크로만 검증한다.

### 3.2 현장 운영 안전 가드 100% 계승
1. **외장 USB 및 WinPE/설치 매체 원천 보호:**
   - 외장 USB(`BusType=USB/SD/MMC/1394`, `Enum\USB|USBSTOR|USB4` `ContainerID`, UASP/외장 NVMe 브리지 컨트롤러 포함)는 내장 부트로더 충돌 탐지·수정 대상에서 원천 제외한다.
   - 내장 버스처럼 인식되는 외장 NVMe 인클로저까지 방어하기 위해, 대상 파티션 또는 동일 디스크 형제 파티션에 `sources\boot.wim`, `sources\install.wim/esd/swm`, `ventoy\ventoy.json`, `ventoy.dat`, `EFI\Ventoy`, `EFI\Rufus`, `PhoenixPE.cfg/ini`, `HBCD_PE.ini`, `boot\boot.sdi`+`sources`, 또는 `EFI\Microsoft` 없이 `EFI\BOOT\BOOTX64.EFI`만 존재하는 디스크는 `WINPE_MEDIA` / `WINPE_BLOCKED`로 강제 잠금한다.
2. **현재 OS 디스크(`C:`) 및 분리 부팅(Split-Boot) 보호 · 비파괴 원칙:**
   - 정상 Windows에서 현재 OS 부팅/시스템 디스크(`C:`, `IsBoot`, `IsSystem`), `Windows\System32\ntoskrnl.exe` 보유 파티션, 가상 디스크(`VHD/VHDX`), 읽기 전용 디스크는 자동 보호한다.
   - `BootDisk != SysDisk` 분리 부팅(`SplitBoot`) 감지 시 자동 조치를 즉시 차단한다.
   - 파티션 삭제(`delete partition`)나 포맷(`format`)은 어떤 경우에도 금지하며, 즉시 원복 가능한 비파괴 이름 변경(`EFI` ↔ `EFI_OLD`, `bootmgr`/`Boot` ↔ `_OLD` + 보조 MBR `inactive`/`active`)만 허용한다.
3. **무확인 재부팅 금지 및 STEP 1 선행 강제:**
   - Pre-SID 작업은 반드시 STEP 1(보조 내장 디스크 잔존 부트로더 점검·정리 또는 명시적 위험 확인 `IGNORE`) 완료 후 STEP 2(USB 직접 부팅 또는 WinPE `C:` RAMDISK 부팅)로 진행하며, 사용자 확인 없이 즉시 재부팅하지 않는다.
4. **Post-SID 프린터 스풀러 안전 복구:**
   - 기존 프린터, 드라이버, 공유 설정은 절대 삭제하지 않는다.
   - `Spooler` 중지 및 대기열 정리 중 예외가 발생하더라도 `try / finally`에서 반드시 `Spooler` 시작 유형(`Disabled` → `Automatic` 복구) 및 서비스 재시작·실행 상태 재검증을 보장한다.
5. **무인 자동 진단 리포트 및 원본 매체 쓰기 차단:**
   - 오류/예외 발생 시 계정·비밀번호·토큰·개인 경로·SID 등 민감정보를 자동 마스킹한 리포트와 실행 로그를 `%LOCALAPPDATA%\AsanSidChangeTool\Logs`에 저장하며, 실행 파일 원본 폴더(읽기 전용 USB·공유폴더)에는 1바이트도 쓰지 않는다.

## 4. 빌드·검증·배포 및 민감정보 감사 정책

- Release 빌드에서 컴파일러 경고 **0건**(`TreatWarningsAsErrors=true`)과 외부 DLL **0개**를 확인한다.
- `tests/AsanSidChangeTool.Tests` 전체 단위 테스트 100% PASS 및 PowerShell 스크립트 `PSScriptAnalyzer` Error/Warning **0건**을 확인한다.
- **민감정보 0건 감사 정책:**
  - 공개 저장소의 현재 **`HEAD` 추적 파일**, **신규 커밋/변경분**, `README.md`, `docs/`(이미지 포함), `tests/`, **신규 릴리즈 노트**에서 실제 직원 실명, 실제 사내 IP, 실제 Machine SID, 계정/비밀번호, 외부 API 토큰이 **0건**인지 감사한다(감사 중 생성한 임시 스크립트는 사용 직후 삭제).
  - **`v3.0.0` 이전 과거 이력 예외 허용:** `v3.0.0` 이전 과거 `v1.*` / `v2.*` 커밋·태그 이력에만 존재하는 내역은 푸시 또는 릴리스 보류 사유에서 제외한다(구 PowerShell 단일 배치판은 `v2.5.0` 태그에 보존).
- `VERSION`, `AssemblyInfo.cs`, `app.manifest`, 서브모듈 `engine-manifest.json`의 버전 정합성을 유지하며, `dist/`, `bin/`, `obj/`는 Git 스테이징에서 제외하고 강제 푸시(`--force`)를 금지한다.

## 5. 대상 PC 기종 · BIOS 매트릭스 요약 (`OneClickUsbBoot.Core` v2.0.0 연동)

- **HP (7,417대+):** `H8`(ProDesk 600 G3/일부 G2), `H2`(Elite Tower 800 G9 계열), `H6`(ProDesk 600 G2 — Legacy Support 활성 시 비활성 Secure Boot 오탐 방지), `H1`(EliteDesk 800 G8), `H4/HS`(ProDesk 600 G1), `H3`(연도·CPU 교차 판별: 2013~14 Compaq Pro 6300 vs 2024 Elite Tower 800 G9), `H0/H7/HD`(혼합·재등록 코드 타 제조사 덮어쓰기 방지).
- **Samsung (2,019대):** `S8`(`DB400T8A`, i5-8500) / `S9`(`DB400T9A`, i5-8500/9500, Fast BIOS Mode 주의), `S4/S5`(구형 Legacy MBR 가능성). WMI 미지원 AMI 보드는 임의 `ON` 추정 금지(`확인 불가` 유지).
- **Dell (기존 1,005대 + 신규 `D8` 4,435대):** `D1`(OptiPlex 3070/5070/7070), `D8`(신규 Win11 교체분, Intel VMD `RAID On` 내장 디스크 오분류 방지, 숨김 FAT32/ESP 최우선 부팅, `UefiBootPathSecurity`·`Microsoft UEFI CA` 점검).
