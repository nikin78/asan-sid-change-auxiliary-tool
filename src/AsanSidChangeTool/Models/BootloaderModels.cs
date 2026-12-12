using System;
using System.Collections.Generic;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool.Models
{
    public static class SidToolConstants
    {
        public const string ToolVersion = "3.0.0";
        public const string ProductDisplayName = "SID 변경 사전·사후 보조 툴";
    }

    public static class BootloaderTypes
    {
        public const string None = "NONE";
        public const string GptEfi = "GPT_EFI";
        public const string MbrActive = "MBR_ACTIVE";
    }

    public static class BootloaderStates
    {
        public const string Protected = "PROTECTED";
        public const string ProtectedOs = "PROTECTED_OS";
        public const string WinPeMedia = "WINPE_MEDIA";
        public const string VirtualProtected = "VIRTUAL_PROTECTED";
        public const string ReadOnlyProtected = "READONLY_PROTECTED";
        public const string Active = "ACTIVE";
        public const string ManualCheck = "MANUAL_CHECK";
        public const string Both = "BOTH";
        public const string MbrOsBlocked = "MBR_OS_BLOCKED";
        public const string Disabled = "DISABLED";
        public const string OsBlocked = "OS_BLOCKED";
        public const string WinPeBlocked = "WINPE_BLOCKED";
        public const string Empty = "EMPTY";
        public const string NoBootloader = "NO_BOOTLOADER";
        public const string MountFail = "MOUNT_FAIL";
    }

    public static class BootloaderActionModes
    {
        public const string Disable = "DISABLE";
        public const string Restore = "RESTORE";
    }

    public sealed class PartitionMediaGuardResult
    {
        public bool HasOs { get; set; }
        public bool HasWinPE { get; set; }
        public bool HasMicrosoftEfiBoot { get; set; }
        public string Reason { get; set; }

        public PartitionMediaGuardResult()
        {
            Reason = "";
        }
    }

    public sealed class BootloaderPartitionProbeResult
    {
        public string State { get; set; }
        public bool HasMicrosoftEfiBoot { get; set; }
        public bool HasFullMbrBootloader { get; set; }
        public string GuardReason { get; set; }

        public BootloaderPartitionProbeResult()
        {
            State = BootloaderStates.NoBootloader;
            GuardReason = "";
        }
    }

    public sealed class BootloaderRenameResult
    {
        public bool Success { get; set; }
        public string Status { get; set; }
        public string Error { get; set; }

        public BootloaderRenameResult()
        {
            Status = "";
            Error = "";
        }
    }

    public sealed class BootloaderGuiStatusInfo
    {
        public string Text { get; set; }
        public string Kind { get; set; }
        public string Tooltip { get; set; }

        public BootloaderGuiStatusInfo()
        {
            Text = "";
            Kind = "Neutral";
            Tooltip = "";
        }
    }

    public sealed class BootloaderDiskItem
    {
        public int DiskNumber { get; set; }
        public string Model { get; set; }
        public double SizeGB { get; set; }
        public string PartitionStyle { get; set; }
        public bool IsProtected { get; set; }
        public bool IsWinPEMedia { get; set; }
        public bool IsReadOnly { get; set; }
        public bool IsVirtualDisk { get; set; }
        public string BootType { get; set; }
        public int TargetPart { get; set; }
        public string TargetLetter { get; set; }
        public string State { get; set; }
        public bool HasMicrosoftEfiBoot { get; set; }
        public string GuiStatusText { get; set; }
        public string GuiSemanticKind { get; set; }
        public string GuiTooltip { get; set; }

        public BootloaderDiskItem()
        {
            DiskNumber = -1;
            Model = "";
            PartitionStyle = "Unknown";
            BootType = BootloaderTypes.None;
            TargetLetter = "";
            State = BootloaderStates.NoBootloader;
            GuiStatusText = "";
            GuiSemanticKind = "Neutral";
            GuiTooltip = "";
        }
    }

    public sealed class InternalBootloaderReport
    {
        public bool IsWinPE { get; internal set; }
        public bool UsedFallback { get; set; }
        public DiskInventory Inventory { get; set; }
        public ClassifiedDisksResult ClassifiedDisks { get; set; }
        public int? BootDisk { get; internal set; }
        public int? SysDisk { get; internal set; }
        public bool SplitBoot { get; internal set; }
        public List<BootloaderDiskItem> Items { get; set; }
        public List<BootloaderDiskItem> ActionableConflictItems { get; set; }
        public List<BootloaderDiskItem> ManualWarningItems { get; set; }
        public List<BootloaderDiskItem> ConflictItems { get; set; }
        public bool HasBlockingRisk { get; internal set; }
        public bool CanAutoRemediate { get; set; }

        internal InternalBootloaderReport()
        {
            Items = new List<BootloaderDiskItem>();
            ActionableConflictItems = new List<BootloaderDiskItem>();
            ManualWarningItems = new List<BootloaderDiskItem>();
            ConflictItems = new List<BootloaderDiskItem>();
        }
    }

    public sealed class BootloaderActionResult
    {
        public bool Success { get; set; }
        public string Status { get; set; }
        public int DiskNumber { get; set; }
        public string Mode { get; set; }
        public string Message { get; set; }
        public string Warning { get; set; }

        public BootloaderActionResult()
        {
            Status = "";
            DiskNumber = -1;
            Mode = "";
            Message = "";
            Warning = "";
        }
    }

    public sealed class BootloaderBatchActionResult
    {
        public bool Success { get; set; }
        public bool BlockedBySplitBoot { get; set; }
        public int ChangedCount { get; set; }
        public int FailedCount { get; set; }
        public List<BootloaderActionResult> ItemResults { get; set; }
        public string SummaryMessage { get; set; }

        public BootloaderBatchActionResult()
        {
            ItemResults = new List<BootloaderActionResult>();
            SummaryMessage = "";
        }
    }

    public sealed class BcdbootRecoveryResult
    {
        public bool Success { get; set; }
        public bool Blocked { get; set; }
        public int ExitCode { get; set; }
        public string WindowsDirectory { get; set; }
        public string TargetEspLetter { get; set; }
        public string FirmwareType { get; set; }
        public string Message { get; set; }
        public List<string> OutputLines { get; set; }

        public BcdbootRecoveryResult()
        {
            ExitCode = -1;
            WindowsDirectory = "";
            TargetEspLetter = "";
            FirmwareType = "UEFI";
            Message = "";
            OutputLines = new List<string>();
        }
    }
}
