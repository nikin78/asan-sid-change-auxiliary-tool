using System;
using System.Collections.Generic;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool.Models
{
    public enum UsbBootExecutionMode
    {
        /// <summary>
        /// Attempt 4-stage UEFI Direct Boot first; automatically fall back to WinPE C: RAMDISK when eligible.
        /// </summary>
        Auto = 0,

        /// <summary>
        /// Execute UEFI Direct Boot only (never stage WinPE C: RAMDISK).
        /// </summary>
        UefiDirectOnly = 1,

        /// <summary>
        /// Explicitly stage sources\boot.wim to C:\_OneClickPE_Tmp and schedule {bootmgr} WinPE RAMDISK boot.
        /// </summary>
        WinPeRamdiskExplicit = 2
    }

    public sealed class SidUsbCandidateViewModel
    {
        public int DiskNumber { get; set; }
        public string Model { get; set; }
        public string DisplayLabel { get; set; }
        public string SizeGB { get; set; }
        public string PartitionStyle { get; set; }
        public string DriveSummary { get; set; }
        public string PartitionsSummary { get; set; }

        public string MediaProfileCode { get; set; }
        public string MediaProfileLabel { get; set; }

        public bool IsSelfHostUsb { get; set; }
        public string SelfHostBadgeText { get; set; }
        public bool IsReadOnly { get; set; }
        public bool IsBootable { get; set; }
        public bool IsEfiReady { get; set; }
        public bool IsVentoy { get; set; }
        public bool IsUefiNtfs { get; set; }
        public bool IsMultiBoot { get; set; }

        public bool CanUefiDirectBoot { get; set; }
        public string DirectBootMethodLabel { get; set; }
        public string BestBootTargetDisplay { get; set; }
        public string UefiRestrictionCode { get; set; }

        public bool CanWinPeRamdiskBoot { get; set; }
        public string BootWimSourcePath { get; set; }
        public long BootWimSizeBytes { get; set; }

        public bool HasNvramMatch { get; set; }
        public int MatchTier { get; set; }
        public string MatchTierLabel { get; set; }
        public MatchedNvramEntry MatchedEntry { get; set; }

        public UsbBootExecutionMode RecommendedMode { get; set; }
        public string BootModeSummaryText { get; set; }
        public string StatusText { get; set; }
        public string StatusSemanticKind { get; set; }
        public string TooltipText { get; set; }

        public UsbDiskBootInfo RawUsbInfo { get; set; }

        public SidUsbCandidateViewModel()
        {
            DiskNumber = -1;
            Model = "";
            DisplayLabel = "";
            SizeGB = "";
            PartitionStyle = "Unknown";
            DriveSummary = "";
            PartitionsSummary = "";
            MediaProfileCode = "";
            MediaProfileLabel = "";
            SelfHostBadgeText = "";
            DirectBootMethodLabel = "";
            BestBootTargetDisplay = "";
            UefiRestrictionCode = "";
            BootWimSourcePath = "";
            MatchTierLabel = "";
            BootModeSummaryText = "";
            StatusText = "";
            StatusSemanticKind = "Neutral";
            TooltipText = "";
        }
    }

    public sealed class SidBiosDiagnosticViewModel
    {
        public string ComputerName { get; set; }
        public string Vendor { get; set; }
        public string DisplayVendor { get; set; }
        public string ModelName { get; set; }
        public string AssetCode { get; set; }
        public string CpuName { get; set; }
        public string BiosVersion { get; set; }
        public string OsSummary { get; set; }

        public bool IsUefi { get; set; }
        public string BootModeText { get; set; }
        public string BootModeConfidence { get; set; }

        public string SecureBootState { get; set; }
        public string SecureBootConfidence { get; set; }
        public string SecureBootSummaryText { get; set; }
        public bool IsSecureBootActiveOrConflict { get; set; }

        public string UsbBootState { get; set; }
        public string UsbBootConfidence { get; set; }
        public string UsbBootDetail { get; set; }
        public bool IsConfirmedBlocked { get; set; }

        public bool FastBootWarn { get; set; }
        public string FastBootDetail { get; set; }
        public bool PortWarn { get; set; }
        public string PortDetail { get; set; }
        public bool HasSignalConflict { get; set; }
        public bool CanBootMenu { get; set; }

        public string BiosSetupKey { get; set; }
        public string BootMenuKey { get; set; }
        public string BiosHint { get; set; }
        public string CrossCheckReportText { get; set; }

        public SystemHardwareInfo RawSysInfo { get; set; }
        public BiosDiagnostics RawBiosDiag { get; set; }

        public SidBiosDiagnosticViewModel()
        {
            ComputerName = "";
            Vendor = "Standard";
            DisplayVendor = "";
            ModelName = "Desktop PC";
            AssetCode = "";
            CpuName = "";
            BiosVersion = "";
            OsSummary = "Windows";
            BootModeText = "Unknown";
            BootModeConfidence = "Unverifiable";
            SecureBootState = "Unknown";
            SecureBootConfidence = "Unverifiable";
            SecureBootSummaryText = "";
            UsbBootState = "Unknown";
            UsbBootConfidence = "Unverifiable";
            UsbBootDetail = "";
            FastBootDetail = "";
            PortDetail = "";
            BiosSetupKey = "F2/Del";
            BootMenuKey = "F12";
            BiosHint = "";
            CrossCheckReportText = "";
        }
    }

    public sealed class SidPreSidStep2ViewModel
    {
        public string EngineVersion { get; set; }
        public string ApiVersion { get; set; }
        public SidBiosDiagnosticViewModel Bios { get; set; }
        public List<SidUsbCandidateViewModel> UsbCandidates { get; set; }
        public int RecommendedCandidateIndex { get; set; }

        public bool Step1Locked { get; set; }
        public string GuidanceLevel { get; set; }
        public string GuidanceTitle { get; set; }
        public string GuidanceMessage { get; set; }
        public string RecommendedAction { get; set; }

        public UsbBootSnapshot RawSnapshot { get; set; }

        public SidPreSidStep2ViewModel()
        {
            EngineVersion = BootConstants.EngineVersion;
            ApiVersion = BootConstants.ApiVersion;
            Bios = new SidBiosDiagnosticViewModel();
            UsbCandidates = new List<SidUsbCandidateViewModel>();
            RecommendedCandidateIndex = -1;
            GuidanceLevel = "Info";
            GuidanceTitle = "";
            GuidanceMessage = "";
            RecommendedAction = "";
        }
    }

    public sealed class SidUsbBootExecutionResult
    {
        public bool Success { get; set; }
        public bool BlockedByStep1 { get; set; }
        public bool Registered { get; set; }
        public bool UsedRamdisk { get; set; }
        public string Method { get; set; }
        public string FallbackAction { get; set; }
        public bool UnsafeToReboot { get; set; }
        public bool RebootTriggered { get; set; }
        public int RebootExitCode { get; set; }
        public string Error { get; set; }
        public string UserMessage { get; set; }

        public SidUsbBootExecutionResult()
        {
            Method = "";
            FallbackAction = "";
            Error = "";
            UserMessage = "";
        }
    }
}
