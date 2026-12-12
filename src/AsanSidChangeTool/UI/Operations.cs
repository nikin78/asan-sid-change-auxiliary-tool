using System;
using System.Diagnostics;
using System.Linq;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;

namespace AsanSidChangeTool.UI
{
    // 화면과 콘솔에서 같은 대상 및 승인 조건을 적용한다.
    internal sealed class Operations
    {
        internal readonly AutoDiagnosticService Log;
        internal readonly BootloaderConflictService Disks;
        internal readonly SidUsbBootAdapterService Usb;
        internal readonly PostSidSpoolerService Printers;

        readonly Action<ProcessStartInfo> launch;

        internal Operations(AutoDiagnosticService log, Action<ProcessStartInfo> launch = null)
        {
            Log = log;
            this.launch = launch ?? StartProcess;
            Disks = new BootloaderConflictService(null, null, null, log);
            Usb = new SidUsbBootAdapterService(null, null, null, log);
            Printers = new PostSidSpoolerService(null, log);
        }

        internal void OpenDevicesAndPrinters()
        {
            const string target = @"shell:::{26EE0668-A00A-44D7-9371-BEB064C98683}\0\\::{A8A91A66-3A7D-4424-8D24-04E180695C7A}";
            const string fallback = @"shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}";
            try
            {
                OpenShellTarget(target);
            }
            catch (Exception)
            {
                OpenShellTarget(fallback);
            }
        }

        void OpenShellTarget(string target)
        {
            launch(new ProcessStartInfo {
                FileName = target,
                Arguments = "",
                UseShellExecute = true
            });
        }

        static void StartProcess(ProcessStartInfo request)
        {
            using (Process.Start(request)) { }
        }

        internal static string DiskText(BootloaderDiskItem d)
        {
            string type = d.BootType == BootloaderTypes.GptEfi
                ? (d.State == BootloaderStates.Disabled ? "EFI_OLD" : d.State == BootloaderStates.Both ? "EFI + EFI_OLD" : "GPT EFI")
                : d.BootType == BootloaderTypes.MbrActive ? "MBR" : d.PartitionStyle;
            return string.Format("디스크 {0}    [{1}]   {2}   ·   {3:0.#} GB   {4}", d.DiskNumber, type, d.GuiStatusText, d.SizeGB, d.Model);
        }

        internal static string UsbText(SidUsbCandidateViewModel u)
        {
            return "디스크 " + u.DiskNumber + "   [" + u.MediaProfileLabel + "]  " +
                (u.IsSelfHostUsb ? "[실행 중인 USB]  " : "") +
                u.BootModeSummaryText + "  " +
                u.DisplayLabel + "  " + u.DriveSummary;
        }

        internal static bool CanRam(SidUsbCandidateViewModel u)
        {
            return u != null && !u.IsVentoy && u.CanWinPeRamdiskBoot;
        }

        internal static bool Locked(InternalBootloaderReport r, string risk)
        {
            return SidUsbBootAdapterService.Step1Locked(r, risk);
        }

        internal string Clean(InternalBootloaderReport r)
        {
            if (!r.CanAutoRemediate || Locked(r, "IGNORE")) throw new InvalidOperationException("자동 정리 불가");
            var result = Disks.DisableAllActionableConflicts(r);
            return Check(result.Success, result.SummaryMessage, result.SummaryMessage + Environment.NewLine +
                string.Join(Environment.NewLine, result.ItemResults.Where(item => !item.Success).Select(item => item.Message)));
        }

        internal string Reset()
        {
            var result = Printers.ResetSpooler(null);
            return Check(result.Success && result.IsRunning, "Spooler 실행 확인 · 대기열 " + result.QueueResult.DeletedCount + "건 정리",
                "Spooler 복구 실패 · " + result.StopMode + " " + result.QueueCleanupError + " " + result.StartError);
        }

        internal string Boot(InternalBootloaderReport previous, string risk, SidUsbCandidateViewModel usb, bool ram, bool firmware)
        {
            var current = Disks.ScanInternalBootloaders();
            if (Locked(previous, risk) || Locked(current, risk) || current.BootDisk != previous.BootDisk ||
                !current.ConflictItems.Select(DiskText).SequenceEqual(previous.ConflictItems.Select(DiskText)))
                throw new InvalidOperationException("디스크 구성이 바뀌었습니다. STEP 1을 다시 확인하세요.");
            if (usb == null)
            {
                var process = firmware ? Usb.RebootToBiosFirmwareSetup(current, risk, true)
                    : Usb.RebootToAdvancedBootMenu(current, risk, true);
                return Check(process.ExitCode == 0, "재부팅 요청 완료", process.StdErr);
            }
            if (ram ? !CanRam(usb) : !usb.CanUefiDirectBoot) throw new InvalidOperationException("지원하지 않는 부팅 방식입니다.");
            var result = Usb.ExecuteSelectedUsbBoot(usb.DiskNumber,
                ram ? UsbBootExecutionMode.WinPeRamdiskExplicit : UsbBootExecutionMode.UefiDirectOnly, current, risk, true, true);
            return Check(result.Success && !result.UnsafeToReboot && result.RebootTriggered && result.RebootExitCode == 0,
                result.UserMessage, "재부팅 중단 · " + result.UserMessage + " " + result.Error);
        }

        internal static bool Eligible(BootloaderDiskItem d, bool repair)
        {
            if (d == null || d.IsProtected || d.IsReadOnly || d.IsVirtualDisk || d.IsWinPEMedia || d.TargetPart < 1 ||
                string.Equals(d.TargetLetter.TrimEnd(':', '\\'), "X", StringComparison.OrdinalIgnoreCase)) return false;
            if (repair && d.BootType != BootloaderTypes.GptEfi) return false;
            return d.State == BootloaderStates.Active || d.State == BootloaderStates.Disabled ||
                (repair && d.State == BootloaderStates.Empty);
        }

        internal string Recover(BootloaderDiskItem d, string windows)
        {
            if (!Disks.IsWinPeEnvironment() || !Eligible(d, windows != null))
                throw new InvalidOperationException("실제 WinPE에서 보호되지 않은 내장 파티션을 선택하세요.");
            if (windows != null)
            {
                if (!Disks.FindRecoverableWindowsDirectories(Disks.ScanInternalBootloaders()).Contains(windows))
                    throw new InvalidOperationException("Windows 경로를 다시 확인하세요.");
                var repair = Disks.RepairWindowsBootOnEspPartition(windows, d, "UEFI");
                return Check(repair.Success, repair.Message);
            }
            var toggle = Disks.ToggleBootloaderState(d, true);
            return Check(toggle.Success, toggle.Message + " " + toggle.Warning);
        }

        private static string Check(bool success, string message, string error = null)
        {
            if (!success) throw new InvalidOperationException(error ?? message);
            return message;
        }
    }
}
