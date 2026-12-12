using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;

namespace AsanSidChangeTool.UI
{
    internal static class ConsoleFallback
    {
        [DllImport("kernel32.dll")]
        static extern bool AllocConsole();

        internal static int Run(bool recovery)
        {
            if (!AllocConsole() && Console.IsInputRedirected) return 1;
            return RunMenu(recovery, new Operations(new AutoDiagnosticService()));
        }

        internal static int RunMenu(bool recovery, Operations ops)
        {
            while (true)
            {
                Console.WriteLine(recovery ? "1 부트로더 전환   2 bcdboot 복구   0 종료" :
                    "1 내장 디스크 점검 및 정리   2 USB 부팅   3 프린터 복구   0 종료");
                string key = Console.ReadLine();
                if (key == null || key == "0") return 0;
                try
                {
                    if (recovery) Recovery(ops, key);
                    else if (key == "3")
                    {
                        if (Confirm("인쇄 대기열을 비우고 Spooler를 재시작합니다.")) Console.WriteLine(ops.Reset());
                    }
                    else if (key == "1" || key == "2") Before(ops, key);
                }
                catch (Exception ex)
                {
                    var saved = ops.Log.CaptureExceptionAndSave("콘솔 작업", ex, "", "");
                    Console.WriteLine(AutoDiagnosticService.MaskSensitiveText(ex.Message));
                    Console.WriteLine(saved.Success ? "오류 로그 자동 저장됨" : "로그 저장 실패");
                }
            }
        }

        static bool Confirm(string action)
        {
            Console.WriteLine(action + " 실행하려면 YES를 입력하세요.");
            return Console.ReadLine() == "YES";
        }

        static T Pick<T>(IList<T> list, Func<T, string> label) where T : class
        {
            for (int i = 0; i < list.Count; i++) Console.WriteLine((i + 1) + ". " + label(list[i]));
            if (list.Count == 0) { Console.WriteLine("선택 대상 없음"); return null; }
            Console.WriteLine("목록 번호를 선택하세요. 취소는 Enter");
            int index;
            return int.TryParse(Console.ReadLine(), out index) && index > 0 && index <= list.Count ? list[index - 1] : null;
        }

        static void Before(Operations ops, string key)
        {
            var report = ops.Disks.ScanInternalBootloaders();
            foreach (var disk in report.Items) Console.WriteLine(Operations.DiskText(disk));
            if (Operations.Locked(report, "IGNORE"))
            {
                Console.WriteLine("Split-Boot 또는 부팅 위치 확인 불가 · 수동 확인 필요");
                return;
            }
            if (key == "1")
            {
                if (report.CanAutoRemediate && Confirm("보조 디스크의 활성 부트로더를 _OLD로 변경하고 대상 MBR을 비활성화합니다."))
                    Console.WriteLine(ops.Clean(report));
                else Console.WriteLine("충돌 " + report.ConflictItems.Count + "건");
                return;
            }
            string risk = "";
            if (report.HasBlockingRisk)
            {
                Console.WriteLine("부팅 실패 위험을 감수하고 계속하려면 IGNORE를 입력하세요.");
                risk = Console.ReadLine();
                if (Operations.Locked(report, risk)) return;
            }
            var cleanup = ops.Usb.EnsureStartupRamdiskCleanupOnce();
            if (cleanup != null && cleanup.Errors.Count > 0) throw new InvalidOperationException(string.Join(" ", cleanup.Errors));
            var model = ops.Usb.BuildStep2ViewModel(report, risk, true);
            var usb = Pick(model.UsbCandidates, Operations.UsbText);
            if (usb == null) return;
            bool ram = Operations.CanRam(usb) && Confirm("C: RAMDISK 부팅을 사용합니다.");
            if (!ram && !usb.CanUefiDirectBoot) { Console.WriteLine("UEFI 직접 부팅 불가"); return; }
            if (Confirm(Operations.UsbText(usb) + (ram ? " RAMDISK" : " UEFI") + "로 지금 재부팅합니다."))
                Console.WriteLine(ops.Boot(report, risk, usb, ram, false));
        }

        static void Recovery(Operations ops, string key)
        {
            if (key != "1" && key != "2") return;
            var report = ops.Disks.ScanInternalBootloaders();
            if (!report.IsWinPE) { Console.WriteLine("실제 WinPE에서만 복구할 수 있습니다."); return; }
            var disk = Pick(report.Items, Operations.DiskText);
            if (!Operations.Eligible(disk, key == "2")) { Console.WriteLine("작업 대상이 아닙니다."); return; }
            string source = null;
            string action = disk.State == BootloaderStates.Disabled ? "복원" : "비활성화";
            if (key == "2")
            {
                source = Pick(ops.Disks.FindRecoverableWindowsDirectories(report), s => s);
                if (source == null) return;
                action = source + " bcdboot 복구";
            }
            if (Confirm(Operations.DiskText(disk) + " 파티션 " + disk.TargetPart + " " + action))
                Console.WriteLine(ops.Recover(disk, source));
        }
    }
}
