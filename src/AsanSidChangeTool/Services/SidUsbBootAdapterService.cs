using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using AsanSidChangeTool.Models;
using OneClickUsbBoot.Core.Models;
using OneClickUsbBoot.Core.Native;
using OneClickUsbBoot.Core.Services;

namespace AsanSidChangeTool.Services
{
    public interface ISidEnvironmentInfoProvider
    {
        string GetOsSummary();
        bool? IsDeviceGuardSecureBootAvailable();
        bool? IsWindowsFastStartupEnabled();
    }

    public sealed class Win32SidEnvironmentInfoProvider : ISidEnvironmentInfoProvider
    {
        public string GetOsSummary()
        {
            try
            {
                using (RegistryKey ntKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (ntKey != null)
                    {
                        string prodName = Regex.Replace(Convert.ToString(ntKey.GetValue("ProductName")) ?? "", @"^Microsoft\s+", "").Trim();
                        string buildStr = Convert.ToString(ntKey.GetValue("CurrentBuildNumber")) ?? "";
                        int buildNum;
                        if (int.TryParse(buildStr, out buildNum) && buildNum >= 22000 &&
                            Regex.IsMatch(prodName, @"^Windows 10\b", RegexOptions.IgnoreCase))
                        {
                            prodName = Regex.Replace(prodName, @"^Windows 10\b", "Windows 11", RegexOptions.IgnoreCase);
                        }
                        string dispVer = (Convert.ToString(ntKey.GetValue("DisplayVersion")) ?? "").Trim();
                        if (!string.IsNullOrEmpty(prodName))
                        {
                            return string.IsNullOrEmpty(dispVer) ? prodName : (prodName + " " + dispVer);
                        }
                    }
                }
            }
            catch
            {
            }
            return "Windows";
        }

        public bool? IsDeviceGuardSecureBootAvailable()
        {
            try
            {
                EnumerationOptions opts = new EnumerationOptions();
                opts.Timeout = TimeSpan.FromSeconds(3);
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    @"root\Microsoft\Windows\DeviceGuard",
                    "SELECT AvailableSecurityProperties FROM Win32_DeviceGuard",
                    opts))
                using (ManagementObjectCollection col = searcher.Get())
                {
                    foreach (ManagementBaseObject obj in col)
                    {
                        using (obj)
                        {
                            Array arr = obj["AvailableSecurityProperties"] as Array;
                            if (arr != null)
                            {
                                foreach (object elem in arr)
                                {
                                    if (elem != null && Convert.ToInt32(elem) == 2)
                                        return true;
                                }
                                return false;
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return null;
        }

        public bool? IsWindowsFastStartupEnabled()
        {
            try
            {
                using (RegistryKey pwrKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power"))
                {
                    if (pwrKey != null)
                    {
                        object val = pwrKey.GetValue("HiberbootEnabled");
                        if (val != null) return Convert.ToInt32(val) == 1;
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }

    /// <summary>
    /// Pre-SID STEP 2 Adapter over OneClickBootFacade v2.0.0.
    /// Transforms physical bootable USB inventory (Ventoy, WinPE, Rufus, Direct UEFI / C: RAMDISK
    /// eligibility, IsSelfHostUsb marker) and hospital OEM BIOS cross-check diagnostics into GUI view
    /// models, delegates UEFI Direct or WinPE C: RAMDISK (auto-fallback or explicit) execution, and
    /// triggers CleanupStaleStartupArtifacts() on normal Windows startup.
    /// </summary>
    public sealed class SidUsbBootAdapterService
    {
        private readonly OneClickBootFacade _facade;
        private readonly IProcessRunner _processRunner;
        private readonly ISidEnvironmentInfoProvider _envProvider;
        private readonly AutoDiagnosticService _diagnostics;
        private bool _startupCleanupCompleted;

        public SidUsbBootAdapterService()
            : this(new OneClickBootFacade(), new Win32ProcessRunner(), new Win32SidEnvironmentInfoProvider(), new AutoDiagnosticService())
        {
        }

        public SidUsbBootAdapterService(
            OneClickBootFacade facade,
            IProcessRunner processRunner,
            ISidEnvironmentInfoProvider envProvider,
            AutoDiagnosticService diagnostics)
        {
            _facade = facade ?? new OneClickBootFacade();
            _processRunner = processRunner ?? new Win32ProcessRunner();
            _envProvider = envProvider ?? new Win32SidEnvironmentInfoProvider();
            _diagnostics = diagnostics;
        }

        internal static bool Step1Locked(InternalBootloaderReport report, string riskConfirmation)
        {
            return report == null || report.Inventory == null || report.IsWinPE || report.SplitBoot ||
                !report.BootDisk.HasValue || !report.SysDisk.HasValue || report.BootDisk != report.SysDisk ||
                (report.HasBlockingRisk && riskConfirmation != "IGNORE");
        }

        /// <summary>
        /// Cleans up leftover OneClick WinPE RAMDISK BCD entries and C:\_OneClickPE_Tmp on normal
        /// Windows startup (automatically skipped inside WinPE X:).
        /// </summary>
        public RamdiskCleanupResult CleanupStartupRamdiskArtifacts()
        {
            RamdiskCleanupResult res = _facade.CleanupStaleStartupArtifacts();
            _startupCleanupCompleted = true;

            if (_diagnostics != null && res != null && res.Executed)
            {
                if (res.RemovedBcdGuids.Count > 0 || res.RemovedTempFolder)
                {
                    _diagnostics.LogInfo(
                        "STARTUP_RAMDISK_CLEANUP",
                        string.Format("Removed {0} stale RAMDISK BCD entries, tempFolderRemoved={1}", res.RemovedBcdGuids.Count, res.RemovedTempFolder));
                }
                for (int i = 0; i < res.Errors.Count; i++)
                {
                    _diagnostics.LogError("STARTUP_RAMDISK_CLEANUP", res.Errors[i]);
                }
            }

            return res;
        }

        public RamdiskCleanupResult EnsureStartupRamdiskCleanupOnce()
        {
            if (_startupCleanupCompleted)
            {
                return new RamdiskCleanupResult { Executed = false };
            }
            return CleanupStartupRamdiskArtifacts();
        }

        public SidPreSidStep2ViewModel BuildStep2ViewModel(
            InternalBootloaderReport step1Report,
            string riskConfirmation,
            bool probeHiddenPartitions)
        {
            BootExecutionOptions snapOptions = new BootExecutionOptions();
            snapOptions.ProbeHiddenPartitions = probeHiddenPartitions;
            snapOptions.StatusOnly = !probeHiddenPartitions;

            UsbBootSnapshot snapshot;
            try { snapshot = _facade.CaptureSnapshot(snapOptions); }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("STEP2_SCAN", ex, "USB 점검", "");
                throw;
            }
            return BuildStep2ViewModelFromSnapshot(snapshot, step1Report, riskConfirmation);
        }

        public SidPreSidStep2ViewModel BuildStep2ViewModelFromSnapshot(
            UsbBootSnapshot snapshot,
            InternalBootloaderReport step1Report,
            string riskConfirmation)
        {
            if (snapshot == null) snapshot = new UsbBootSnapshot();

            SidPreSidStep2ViewModel vm = new SidPreSidStep2ViewModel();
            vm.EngineVersion = snapshot.EngineVersion ?? BootConstants.EngineVersion;
            vm.ApiVersion = snapshot.ApiVersion ?? BootConstants.ApiVersion;
            vm.RawSnapshot = snapshot;
            vm.Step1Locked = Step1Locked(step1Report, riskConfirmation);
            vm.Bios = BuildBiosViewModel(snapshot);

            List<UsbDiskBootInfo> usbList = (snapshot.UsbInfo != null && snapshot.UsbInfo.PhysicalUsbList != null)
                ? snapshot.UsbInfo.PhysicalUsbList
                : new List<UsbDiskBootInfo>();

            for (int i = 0; i < usbList.Count; i++)
            {
                SidUsbCandidateViewModel candidate = BuildUsbCandidateViewModel(
                    usbList[i],
                    usbList,
                    snapshot.MatchedEntries,
                    snapshot.SysInfo,
                    snapshot.BiosDiag);
                if (candidate.IsBootable || candidate.IsEfiReady || candidate.CanWinPeRamdiskBoot)
                    vm.UsbCandidates.Add(candidate);
            }

            vm.RecommendedCandidateIndex = SelectRecommendedCandidateIndex(vm.UsbCandidates);
            PopulatePreSidGuidance(vm, step1Report, riskConfirmation);
            return vm;
        }

        public SidUsbBootExecutionResult ExecuteSelectedUsbBoot(
            int selectedDiskNumber,
            UsbBootExecutionMode mode,
            InternalBootloaderReport step1Report,
            string riskConfirmation,
            bool userConfirmed,
            bool triggerReboot)
        {
            SidUsbBootExecutionResult outRes = new SidUsbBootExecutionResult();

            if (Step1Locked(step1Report, riskConfirmation))
            {
                outRes.Success = false;
                outRes.BlockedByStep1 = true;
                outRes.Error = "STEP1_CONFLICT_UNRESOLVED";
                outRes.UserMessage = "1단계 보조 디스크 잔존 부트로더 정리를 먼저 완료해 주세요.";
                return outRes;
            }

            if (!userConfirmed)
            {
                outRes.Error = "CONFIRMATION_REQUIRED";
                outRes.UserMessage = "부팅 방식을 선택한 뒤 실행을 확인해 주세요.";
                return outRes;
            }

            if (!Enum.IsDefined(typeof(UsbBootExecutionMode), mode) || selectedDiskNumber < 0)
            {
                outRes.Success = false;
                outRes.Error = "NO_USB_SELECTED";
                outRes.UserMessage = "부팅할 USB를 목록에서 먼저 선택해 주세요.";
                return outRes;
            }

            BootExecutionOptions execOptions = new BootExecutionOptions();
            execOptions.TargetDisk = selectedDiskNumber;
            execOptions.ProbeHiddenPartitions = true;
            execOptions.Reboot = triggerReboot;
            execOptions.ForceRamdisk = (mode == UsbBootExecutionMode.WinPeRamdiskExplicit);
            execOptions.DisableRamdisk = (mode == UsbBootExecutionMode.UefiDirectOnly);

            OneClickBootExecutionResult coreRes;
            try
            {
                var snapshot = _facade.CaptureSnapshot(execOptions);
                coreRes = _facade.ExecuteFromSnapshot(snapshot, execOptions);
            }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("STEP2_USB_BOOT", ex, "USB 부팅 등록", "");
                outRes.Error = AutoDiagnosticService.MaskSensitiveText(ex.Message);
                outRes.UserMessage = "USB 부팅 등록 중 오류가 발생했습니다.";
                return outRes;
            }

            outRes.Success = coreRes.Success;
            outRes.Registered = coreRes.Registered;
            outRes.UsedRamdisk = coreRes.UsedRamdisk;
            outRes.Method = coreRes.Method ?? "";
            outRes.FallbackAction = coreRes.FallbackAction ?? "";
            outRes.UnsafeToReboot = coreRes.UnsafeToReboot;
            outRes.RebootTriggered = coreRes.RebootTriggered;
            outRes.RebootExitCode = coreRes.RebootExitCode;
            outRes.Error = coreRes.Error ?? "";

            if (coreRes.Registered && coreRes.Success)
            {
                outRes.UserMessage = coreRes.UsedRamdisk
                    ? "WinPE C: RAMDISK 1회성 부팅 구성이 완료되었습니다."
                    : ("UEFI 1회성 USB 직접 부팅 등록이 완료되었습니다 (" + outRes.Method + ").");
                if (_diagnostics != null)
                {
                    _diagnostics.LogInfo("STEP2_USB_BOOT", "Disk " + selectedDiskNumber + " -> " + outRes.UserMessage);
                }
            }
            else if (coreRes.UnsafeToReboot)
            {
                outRes.UserMessage = "펌웨어 또는 BCD 부팅 변수 검증에 실패하여 자동 재부팅을 중단했습니다.";
                if (_diagnostics != null)
                {
                    _diagnostics.LogError("STEP2_USB_BOOT", "UnsafeToReboot Disk " + selectedDiskNumber + ": " + outRes.Error);
                }
            }
            else
            {
                outRes.UserMessage = "USB 1회성 부팅 등록에 실패했습니다: " + outRes.Error;
                if (_diagnostics != null)
                {
                    _diagnostics.LogError("STEP2_USB_BOOT", "Disk " + selectedDiskNumber + " failed: " + outRes.Error);
                }
            }

            return outRes;
        }

        public ProcessRunResult RebootToAdvancedBootMenu(InternalBootloaderReport report, string riskConfirmation, bool userConfirmed)
        {
            if (!userConfirmed || Step1Locked(report, riskConfirmation))
                return new ProcessRunResult { ExitCode = -1, StdErr = "STEP 1 점검과 재부팅 확인이 필요합니다." };
            return TriggerShutdown("/r /o /f /t 0");
        }

        public ProcessRunResult RebootToBiosFirmwareSetup(InternalBootloaderReport report, string riskConfirmation, bool userConfirmed)
        {
            if (!userConfirmed || Step1Locked(report, riskConfirmation))
                return new ProcessRunResult { ExitCode = -1, StdErr = "STEP 1 점검과 재부팅 확인이 필요합니다." };
            return TriggerShutdown("/r /fw /f /t 0");
        }

        public static string FormatMediaProfileLabel(UsbDiskBootInfo usb)
        {
            if (usb == null) return "외장 USB";

            string prof = usb.BootMediaProfile ?? "";
            switch (prof)
            {
                case BootMediaProfiles.Ventoy:
                    return "Ventoy";
                case BootMediaProfiles.StandardWinPE:
                    return "WinPE";
                case BootMediaProfiles.RufusUefiNtfs:
                    return "Rufus";
                case BootMediaProfiles.LinuxLiveOrGrub:
                    return "Linux";
                case BootMediaProfiles.WindowsToGo:
                    return "Windows To Go";
                case BootMediaProfiles.MultiOsBootManager:
                    return "멀티 부팅";
                case BootMediaProfiles.LegacyMbrOnly:
                    return "레거시 MBR";
                default:
                    if (usb.IsVentoy) return "Ventoy";
                    if (usb.IsUefiNtfs) return "Rufus";
                    if (usb.IsEfiReady) return "WinPE";
                    return "외장 USB";
            }
        }

        public static string FormatNvramMatchTierLabel(int tier, string fallbackTag)
        {
            switch (tier)
            {
                case 1: return "정확 일치 · 드라이브";
                case 2: return "정확 일치 · 모델명";
                case 3: return "파티션 일치";
                case 4: return "범용 UEFI 항목";
                default: return fallbackTag ?? "";
            }
        }

        public static UsbDiskBootInfo FindOwnerUsbDiskForNvramEntry(MatchedNvramEntry entry, IList<UsbDiskBootInfo> usbList)
        {
            if (entry == null || usbList == null || usbList.Count == 0) return null;

            string devStr = (entry.Device ?? "").Trim();
            string descStr = entry.Description ?? "";

            if (!string.IsNullOrEmpty(devStr))
            {
                List<UsbDiskBootInfo> devOwners = new List<UsbDiskBootInfo>();
                for (int i = 0; i < usbList.Count; i++)
                {
                    UsbDiskBootInfo u = usbList[i];
                    string devRe = JoinSafeDevicePatterns(u.DevicePatterns);
                    if (!string.IsNullOrEmpty(devRe) && Regex.IsMatch(devStr, devRe, RegexOptions.IgnoreCase))
                    {
                        devOwners.Add(u);
                    }
                }
                if (devOwners.Count == 1) return devOwners[0];
                if (devOwners.Count > 1 || Regex.IsMatch(devStr, @"^(?i)(partition=|unknown$)"))
                    return null;
            }

            if (!string.IsNullOrEmpty(descStr) && entry.IsExact)
            {
                List<UsbDiskBootInfo> modOwners = new List<UsbDiskBootInfo>();
                for (int i = 0; i < usbList.Count; i++)
                {
                    UsbDiskBootInfo u = usbList[i];
                    string modRe = JoinWordBoundaryModelPatterns(u.ModelPatterns);
                    bool matched = (!string.IsNullOrEmpty(modRe) && Regex.IsMatch(descStr, modRe, RegexOptions.IgnoreCase)) ||
                                   (!string.IsNullOrEmpty(u.Model) && descStr.IndexOf(u.Model, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (matched) modOwners.Add(u);
                }
                if (modOwners.Count == 1) return modOwners[0];
                if (modOwners.Count > 1) return null;
            }

            List<UsbDiskBootInfo> bootableOnly = usbList
                .Where(delegate(UsbDiskBootInfo u) { return u != null && (u.IsBootable || u.IsEfiReady); })
                .ToList();
            return bootableOnly.Count == 1 ? bootableOnly[0] : null;
        }

        private SidBiosDiagnosticViewModel BuildBiosViewModel(UsbBootSnapshot snapshot)
        {
            SystemHardwareInfo sys = snapshot.SysInfo ?? new SystemHardwareInfo();
            BiosDiagnostics diag = snapshot.BiosDiag ?? new BiosDiagnostics();

            string modelName = sys.ModelName ?? "Desktop PC";
            if (string.Equals(sys.AssetCode, "S8", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(modelName, "Samsung Desktop (S8)", StringComparison.Ordinal))
            {
                modelName = "Samsung DB400T8A (S8)";
            }

            string ven = sys.Vendor ?? "Standard";
            string hintVen = !string.IsNullOrEmpty(sys.HintVendor) ? sys.HintVendor : ven;
            string effectiveVen = ven != "Standard" ? ven : (hintVen != "Standard" ? hintVen : "");
            string displayVendor = (!string.IsNullOrEmpty(effectiveVen) &&
                                    !Regex.IsMatch(modelName, "^(?i)" + Regex.Escape(effectiveVen) + @"\b"))
                ? effectiveVen
                : "";

            bool? dgAvail = (diag.BootMode != null && diag.BootMode.IsUefi) ? _envProvider.IsDeviceGuardSecureBootAvailable() : null;
            bool? fastStartup = _envProvider.IsWindowsFastStartupEnabled();

            List<string> enrichedEvidence = new List<string>(diag.Evidence ?? new List<string>());
            if (dgAvail.HasValue)
            {
                string dgLine = "SecureBoot: Win32_DeviceGuard Secure Boot available = " + dgAvail.Value;
                if (!enrichedEvidence.Contains(dgLine)) enrichedEvidence.Add(dgLine);
            }
            if (fastStartup.HasValue)
            {
                string fsLine = "Windows Fast Startup (HiberbootEnabled) = " + fastStartup.Value;
                if (!enrichedEvidence.Contains(fsLine)) enrichedEvidence.Add(fsLine);
            }

            SidBiosDiagnosticViewModel bvm = new SidBiosDiagnosticViewModel();
            bvm.ComputerName = sys.ComputerName ?? "";
            bvm.Vendor = ven;
            bvm.DisplayVendor = displayVendor;
            bvm.ModelName = modelName;
            bvm.AssetCode = sys.AssetCode ?? "";
            bvm.CpuName = sys.CpuName ?? "";
            bvm.BiosVersion = sys.BiosVersion ?? "";
            bvm.OsSummary = _envProvider.GetOsSummary();

            bvm.IsUefi = diag.BootMode != null && diag.BootMode.IsUefi;
            bvm.BootModeText = diag.BootMode != null ? (diag.BootMode.Mode ?? "Unknown") : "Unknown";
            bvm.BootModeConfidence = diag.BootMode != null ? (diag.BootMode.Confidence ?? "Unverifiable") : "Unverifiable";

            bvm.SecureBootState = diag.SecureBootState ?? "Unknown";
            bvm.SecureBootConfidence = diag.SecureBootConfidence ?? "Unverifiable";
            bvm.IsSecureBootActiveOrConflict = bvm.SecureBootState == "On" || bvm.SecureBootState == "Conflict";
            bvm.SecureBootSummaryText = bvm.SecureBootState == "On"
                ? "켜짐"
                : (bvm.SecureBootState == "Off"
                    ? "꺼짐"
                    : (bvm.SecureBootState == "Conflict" ? "신호 불일치" : "확인 불가"));

            bvm.UsbBootState = diag.UsbBootState ?? "Unknown";
            bvm.UsbBootConfidence = diag.UsbBootConfidence ?? "Unverifiable";
            bvm.UsbBootDetail = diag.UsbBootDetail ?? "";
            bvm.IsConfirmedBlocked = diag.IsConfirmedBlocked;
            bvm.FastBootWarn = diag.FastBootWarn;
            bvm.FastBootDetail = diag.FastBootDetail ?? "";
            bvm.PortWarn = diag.PortWarn;
            bvm.PortDetail = diag.PortDetail ?? "";
            bvm.HasSignalConflict = diag.HasSignalConflict;
            bvm.CanBootMenu = diag.CanBootMenu;
            bvm.BiosSetupKey = sys.BiosSetupKey ?? "F2/Del";
            bvm.BootMenuKey = sys.BootMenuKey ?? "F12";
            bvm.BiosHint = !string.IsNullOrEmpty(diag.BiosHint) ? diag.BiosHint : (sys.BiosHint ?? "");
            bvm.RawSysInfo = sys;
            bvm.RawBiosDiag = diag;
            bvm.CrossCheckReportText = FormatBiosCrossCheckReport(bvm, enrichedEvidence, snapshot.UsbInfo, snapshot.MatchedEntries);
            return bvm;
        }

        private static SidUsbCandidateViewModel BuildUsbCandidateViewModel(
            UsbDiskBootInfo usb,
            IList<UsbDiskBootInfo> allUsbs,
            IList<MatchedNvramEntry> allMatches,
            SystemHardwareInfo sysInfo,
            BiosDiagnostics biosDiag)
        {
            SidUsbCandidateViewModel item = new SidUsbCandidateViewModel();
            if (usb == null) return item;

            List<MatchedNvramEntry> ownerMatches = new List<MatchedNvramEntry>();
            if (allMatches != null)
            {
                for (int i = 0; i < allMatches.Count; i++)
                {
                    MatchedNvramEntry m = allMatches[i];
                    UsbDiskBootInfo owner = FindOwnerUsbDiskForNvramEntry(m, allUsbs);
                    if (owner != null && owner.DiskNumber == usb.DiskNumber)
                    {
                        ownerMatches.Add(m);
                    }
                }
            }

            MatchedNvramEntry preferredMatch = UefiBootService.SelectPreferredNativeNvramEntry(usb, ownerMatches, sysInfo);
            if (preferredMatch == null && ownerMatches.Count > 0)
            {
                preferredMatch = ownerMatches[0];
            }

            PhysicalUsbInspectionResult singleInspect = new PhysicalUsbInspectionResult();
            singleInspect.PhysicalUsbList.Add(usb);
            singleInspect.AnyEfiReadyUsb = usb.IsEfiReady;
            singleInspect.AnyDirectBootUsb = usb.CanDirectEfiBoot;
            singleInspect.IsVentoy = usb.IsVentoy;
            singleInspect.IsUefiNtfs = usb.IsUefiNtfs;

            UsbBootDecision singleDecision = UsbBootDecisionEngine.Resolve(
                sysInfo,
                biosDiag,
                singleInspect,
                ownerMatches,
                1,
                new BootExecutionOptions());

            DirectUsbBootPlan directPlan = UefiBootService.GetDirectUsbBootPlan(sysInfo, usb, ownerMatches);
            bool canRamdisk = RamdiskBootService.IsEligibleWinPeUsb(usb);
            bool canUefiDirect = singleDecision.Rule == 2 && !string.IsNullOrEmpty(directPlan.Method);

            item.DiskNumber = usb.DiskNumber;
            item.Model = usb.Model ?? "USB Disk";
            item.DisplayLabel = !string.IsNullOrWhiteSpace(usb.DisplayLabel) ? usb.DisplayLabel : item.Model;
            item.SizeGB = usb.SizeGB ?? "";
            item.PartitionStyle = usb.PartitionStyle ?? "Unknown";
            item.DriveSummary = usb.DriveSummary ?? "";
            item.PartitionsSummary = usb.Partitions ?? "";
            item.MediaProfileCode = usb.BootMediaProfile ?? "";
            item.MediaProfileLabel = FormatMediaProfileLabel(usb);
            item.IsSelfHostUsb = usb.IsSelfHostUsb;
            item.SelfHostBadgeText = usb.IsSelfHostUsb ? "실행 중인 USB" : "";
            item.IsReadOnly = usb.IsReadOnly;
            item.IsBootable = usb.IsBootable;
            item.IsEfiReady = usb.IsEfiReady;
            item.IsVentoy = usb.IsVentoy;
            item.IsUefiNtfs = usb.IsUefiNtfs;
            item.IsMultiBoot = usb.IsMultiBoot;

            item.CanUefiDirectBoot = canUefiDirect;
            item.DirectBootMethodLabel = canUefiDirect ? directPlan.Method : "";
            item.BestBootTargetDisplay = !string.IsNullOrEmpty(usb.BestEfiRelPath)
                ? ((usb.BestBootPartDisplay ?? "") + usb.BestEfiRelPath)
                : (usb.BestBootPartDisplay ?? "");
            item.UefiRestrictionCode = singleDecision.Rule == 4 ? (singleDecision.ReasonCode ?? "") : "";

            item.CanWinPeRamdiskBoot = canRamdisk;
            item.BootWimSourcePath = usb.BootWimSourcePath ?? "";
            item.BootWimSizeBytes = usb.BootWimSizeBytes;

            if (preferredMatch != null)
            {
                item.HasNvramMatch = true;
                item.MatchedEntry = preferredMatch;
                item.MatchTier = preferredMatch.MatchTier;
                item.MatchTierLabel = FormatNvramMatchTierLabel(preferredMatch.MatchTier, preferredMatch.MatchTag);
            }

            if (canUefiDirect)
            {
                item.RecommendedMode = UsbBootExecutionMode.Auto;
                item.BootModeSummaryText = canRamdisk
                    ? "[UEFI 직접] [C: RAMDISK 가능]"
                    : "[UEFI 직접] " + directPlan.Method;
                item.StatusText = "부팅 준비 완료";
                item.StatusSemanticKind = "OK";
                item.TooltipText = "1회성 UEFI 직접 부팅을 즉시 예약할 수 있습니다.";
            }
            else if (canRamdisk)
            {
                item.RecommendedMode = UsbBootExecutionMode.WinPeRamdiskExplicit;
                item.BootModeSummaryText = "[C: RAMDISK 가능]";
                item.StatusText = "RAMDISK 부팅 준비";
                item.StatusSemanticKind = "Info";
                item.TooltipText = "UEFI 직접 부팅이 제한된 환경이지만 WinPE C: RAMDISK 방식으로 바로 부팅할 수 있습니다.";
            }
            else if (singleDecision.Action == BootActions.BootMenu)
            {
                item.RecommendedMode = UsbBootExecutionMode.UefiDirectOnly;
                item.BootModeSummaryText = "[고급 부팅]";
                item.StatusText = "멀티 부팅 매체";
                item.StatusSemanticKind = "Info";
                item.TooltipText = usb.MultiBootReason ?? "복수 부팅 영역이 감지되어 Windows 고급 부팅 선택을 권장합니다.";
            }
            else if (usb.IsBootable)
            {
                item.RecommendedMode = UsbBootExecutionMode.UefiDirectOnly;
                item.BootModeSummaryText = "[BIOS 셋업]";
                item.StatusText = "BIOS 확인 필요";
                item.StatusSemanticKind = "Warn";
                item.TooltipText = singleDecision.Detail ?? "BIOS 보안 부팅 또는 Fast Boot 설정을 확인해 주세요.";
            }
            else
            {
                item.RecommendedMode = UsbBootExecutionMode.Auto;
                item.BootModeSummaryText = "일반 저장장치";
                item.StatusText = "부팅 파일 미확인";
                item.StatusSemanticKind = "Warn";
                item.TooltipText = "이 USB에서 UEFI 부팅 파일이나 sources\\boot.wim이 확인되지 않았습니다.";
            }

            item.RawUsbInfo = usb;
            return item;
        }

        private static int SelectRecommendedCandidateIndex(IList<SidUsbCandidateViewModel> candidates)
        {
            if (candidates == null || candidates.Count == 0) return -1;

            int bestIdx = 0;
            int bestScore = -1;
            for (int i = 0; i < candidates.Count; i++)
            {
                SidUsbCandidateViewModel c = candidates[i];
                int score = 0;
                if (c.IsSelfHostUsb && (c.CanUefiDirectBoot || c.CanWinPeRamdiskBoot || c.IsBootable)) score += 1000;
                else if (c.IsSelfHostUsb) score += 200;
                if (c.CanUefiDirectBoot) score += 500;
                if (c.CanWinPeRamdiskBoot) score += 300;
                if (c.IsBootable) score += 100;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }
            return bestIdx;
        }

        private static void PopulatePreSidGuidance(
            SidPreSidStep2ViewModel vm,
            InternalBootloaderReport step1Report,
            string riskConfirmation)
        {
            if (Step1Locked(step1Report, riskConfirmation))
            {
                if (step1Report == null || step1Report.IsWinPE || step1Report.Inventory == null ||
                    !step1Report.BootDisk.HasValue || !step1Report.SysDisk.HasValue)
                {
                    vm.GuidanceLevel = "Warn";
                    vm.GuidanceTitle = "Windows와 부팅 파티션 위치를 먼저 확인해 주세요.";
                    vm.RecommendedAction = "STEP1_SCAN";
                    return;
                }
                if (step1Report.SplitBoot)
                {
                    vm.GuidanceLevel = "Error";
                    vm.GuidanceTitle = "Windows와 부팅 파티션이 서로 다른 디스크에 나뉘어 있습니다";
                    vm.GuidanceMessage = string.Format(
                        "Disk {0}과 Disk {1}에 부팅 구성이 분리되어 자동 정리를 중단했습니다. 디스크 구성을 먼저 확인해 주세요.",
                        step1Report.BootDisk.HasValue ? step1Report.BootDisk.Value.ToString() : "?",
                        step1Report.SysDisk.HasValue ? step1Report.SysDisk.Value.ToString() : "?");
                    vm.RecommendedAction = "STEP1_SPLIT";
                    return;
                }

                string diskLabels = string.Join(", ", step1Report.ConflictItems.Select(delegate(BootloaderDiskItem x) { return "Disk " + x.DiskNumber; }));
                if (step1Report.ActionableConflictItems.Count > 0)
                {
                    vm.GuidanceLevel = "Error";
                    vm.GuidanceTitle = "먼저 보조 디스크의 잔존 부트로더를 정리해 주세요";
                    vm.GuidanceMessage = diskLabels + "에 이전 부트로더가 남아 있습니다. SID 변경 후 부팅 오류를 막기 위해 1단계 잔존 부트로더 정리를 먼저 실행해 주세요.";
                    vm.RecommendedAction = "STEP1_FIX";
                    return;
                }

                vm.GuidanceLevel = "Warn";
                vm.GuidanceTitle = "보조 디스크에 직접 확인이 필요한 항목이 있습니다";
                vm.GuidanceMessage = diskLabels + "의 경고 상태를 먼저 확인해 주세요.";
                vm.RecommendedAction = "STEP1_MANUAL";
                return;
            }

            if (vm.UsbCandidates.Count == 0)
            {
                vm.GuidanceLevel = "Info";
                vm.GuidanceTitle = "WinPE 부팅 USB를 연결해 주세요";
                vm.GuidanceMessage = "내장 디스크 점검을 통과했습니다. WinPE USB를 PC에 꽂은 뒤 USB 다시 찾기를 눌러 주세요.";
                vm.RecommendedAction = "PLUG_USB";
                return;
            }

            SidUsbCandidateViewModel primary = vm.RecommendedCandidateIndex >= 0
                ? vm.UsbCandidates[vm.RecommendedCandidateIndex]
                : vm.UsbCandidates[0];

            if (primary.CanUefiDirectBoot)
            {
                vm.GuidanceLevel = vm.Bios.IsSecureBootActiveOrConflict && primary.IsVentoy ? "Warn" : "OK";
                vm.GuidanceTitle = primary.MediaProfileLabel + " USB로 재부팅할 준비가 완료되었습니다";
                vm.GuidanceMessage = "2단계 목록에서 부팅할 USB를 확인한 뒤 선택한 USB로 재부팅을 눌러 주세요.";
                vm.RecommendedAction = "USB_REBOOT";
                return;
            }

            if (primary.CanWinPeRamdiskBoot)
            {
                vm.GuidanceLevel = "Info";
                vm.GuidanceTitle = "WinPE C: RAMDISK 방식으로 바로 부팅할 수 있습니다";
                vm.GuidanceMessage = "BIOS 또는 레거시 제약이 감지되었지만 WinPE boot.wim RAMDISK 방식으로 안전하게 1회성 부팅할 수 있습니다.";
                vm.RecommendedAction = "USB_RAMDISK_REBOOT";
                return;
            }

            if (vm.Bios.IsConfirmedBlocked)
            {
                vm.GuidanceLevel = "Error";
                vm.GuidanceTitle = "BIOS에서 USB 부팅이 차단되어 있습니다";
                vm.GuidanceMessage = "BIOS 설정 열기를 눌러 USB 부팅 옵션을 허용으로 변경한 뒤 다시 시도해 주세요.";
                vm.RecommendedAction = "BIOS_SETUP";
                return;
            }

            if (!vm.Bios.IsUefi)
            {
                vm.GuidanceLevel = "Warn";
                vm.GuidanceTitle = "레거시 부팅 방식입니다 · 부트 메뉴 단축키를 사용해 주세요";
                vm.GuidanceMessage = "재부팅할 때 제조사 부트 메뉴 단축키로 USB를 직접 선택하거나 단독 WinPE USB를 연결해 RAMDISK 부팅을 사용해 주세요.";
                vm.RecommendedAction = "LEGACY_INFO";
                return;
            }

            vm.GuidanceLevel = "Warn";
            vm.GuidanceTitle = "부팅 디스크 상태를 확인해 주세요";
            vm.GuidanceMessage = "Windows 고급 부팅 또는 BIOS 설정을 확인해 주세요.";
            vm.RecommendedAction = "ADV_BOOT";
        }

        private static string FormatBiosCrossCheckReport(
            SidBiosDiagnosticViewModel bios,
            IList<string> evidence,
            PhysicalUsbInspectionResult usbInfo,
            IList<MatchedNvramEntry> matchedEntries)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("==================================================================");
            sb.AppendLine(" [BIOS 교차 검증 상세 보고서]");
            sb.AppendLine("==================================================================");
            sb.AppendLine("Tool Version : v" + SidToolConstants.ToolVersion);
            sb.AppendLine("Engine       : OneClickUsbBoot.Core v" + BootConstants.EngineVersion + " (API " + BootConstants.ApiVersion + ")");
            string codeSuffix = !string.IsNullOrEmpty(bios.AssetCode) ? (" (Code: " + bios.AssetCode + ")") : "";
            sb.AppendLine("System       : [" + bios.Vendor + "] " + bios.ModelName + codeSuffix);
            if (!string.IsNullOrEmpty(bios.CpuName)) sb.AppendLine("CPU          : " + bios.CpuName);
            if (!string.IsNullOrEmpty(bios.BiosVersion)) sb.AppendLine("BIOS Version : " + bios.BiosVersion);
            sb.AppendLine("OS Summary   : " + bios.OsSummary);
            sb.AppendLine("Boot Mode    : " + bios.BootModeText + " (" + bios.BootModeConfidence + ")");
            sb.AppendLine("Secure Boot  : " + bios.SecureBootState + " (" + bios.SecureBootConfidence + ")");
            sb.AppendLine("USB Boot     : " + bios.UsbBootState + " (" + bios.UsbBootConfidence + ") - " + bios.UsbBootDetail);
            if (bios.FastBootWarn) sb.AppendLine("Fast Boot    : WARNING - " + bios.FastBootDetail);
            if (bios.PortWarn) sb.AppendLine("USB Ports    : WARNING - " + bios.PortDetail);
            sb.AppendLine("BIOS Hint    : " + bios.BiosHint);
            sb.AppendLine("");
            sb.AppendLine("--- [수집된 교차 검증 신호 (Raw Evidence)] ---");
            if (evidence != null)
            {
                for (int i = 0; i < evidence.Count; i++)
                {
                    sb.AppendLine(" * " + evidence[i]);
                }
            }

            sb.AppendLine("");
            sb.AppendLine("--- [물리 USB 및 NVRAM / RAMDISK 요약] ---");
            if (usbInfo != null && usbInfo.PhysicalUsbList != null && usbInfo.PhysicalUsbList.Count > 0)
            {
                for (int i = 0; i < usbInfo.PhysicalUsbList.Count; i++)
                {
                    UsbDiskBootInfo u = usbInfo.PhysicalUsbList[i];
                    string sh = u.IsSelfHostUsb ? " [SelfHost]" : "";
                    string ro = u.IsReadOnly ? " [ReadOnly]" : "";
                    string prof = !string.IsNullOrEmpty(u.BootMediaProfile) ? (" | Profile=" + u.BootMediaProfile) : "";
                    string ram = RamdiskBootService.IsEligibleWinPeUsb(u) ? " | WinPE-RAMDISK=Yes" : "";
                    string dEfi = !string.IsNullOrEmpty(u.BestEfiRelPath) ? (" | DirectEFI=" + u.BestBootPartDisplay + u.BestEfiRelPath) : "";
                    sb.AppendLine(string.Format(
                        " * Disk {0}: {1} [{2}]{3}{4}{5} | {6} | Ready={7}{8}{9}",
                        u.DiskNumber,
                        !string.IsNullOrEmpty(u.DisplayLabel) ? u.DisplayLabel : u.Model,
                        u.SizeGB,
                        sh,
                        ro,
                        prof,
                        u.Partitions,
                        u.IsEfiReady,
                        dEfi,
                        ram));
                }
            }
            else
            {
                sb.AppendLine(" * (No physical USB disk connected)");
            }

            if (matchedEntries != null && matchedEntries.Count > 0)
            {
                for (int i = 0; i < matchedEntries.Count; i++)
                {
                    MatchedNvramEntry m = matchedEntries[i];
                    sb.AppendLine(string.Format(" -> MATCH [{0}] {1} | Device={2} | GUID={3}", m.MatchTag, m.Description, m.Device, m.Identifier));
                }
            }
            else
            {
                sb.AppendLine(" -> (0 NVRAM USB matches)");
            }

            return sb.ToString();
        }

        private ProcessRunResult TriggerShutdown(string arguments)
        {
            string sysRoot = Environment.GetEnvironmentVariable("SystemRoot");
            if (string.IsNullOrEmpty(sysRoot)) sysRoot = @"C:\Windows";
            string shutdownExe = Path.Combine(sysRoot, @"System32\shutdown.exe");
            return _processRunner.Run(shutdownExe, arguments, null, 30000, null);
        }

        private static string JoinSafeDevicePatterns(IList<string> tokens)
        {
            if (tokens == null || tokens.Count == 0) return "";
            List<string> list = new List<string>();
            for (int i = 0; i < tokens.Count; i++)
            {
                string conv = UsbClassifierService.ConvertToSafeDeviceRegex(tokens[i]);
                if (!string.IsNullOrEmpty(conv) && !list.Contains(conv, StringComparer.OrdinalIgnoreCase))
                    list.Add(conv);
            }
            return string.Join("|", list);
        }

        private static string JoinWordBoundaryModelPatterns(IList<string> patterns)
        {
            if (patterns == null || patterns.Count == 0) return "";
            List<string> list = new List<string>();
            for (int i = 0; i < patterns.Count; i++)
            {
                string p = patterns[i];
                if (!string.IsNullOrEmpty(p))
                {
                    string bounded = "(?<![A-Za-z0-9])(?:" + p + ")(?![A-Za-z0-9])";
                    if (!list.Contains(bounded, StringComparer.OrdinalIgnoreCase))
                        list.Add(bounded);
                }
            }
            return string.Join("|", list);
        }
    }
}
