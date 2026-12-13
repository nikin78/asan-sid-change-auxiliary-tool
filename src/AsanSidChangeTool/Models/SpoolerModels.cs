using System;
using System.Collections.Generic;

namespace AsanSidChangeTool.Models
{
    public static class PcPrinterRoles
    {
        public const string Host = "Host";
        public const string Client = "Client";
        public const string Unknown = "Unknown";
    }

    public static class SpoolerStopModes
    {
        public const string Normal = "NORMAL";
        public const string Forced = "FORCED";
        public const string Failed = "FAILED";
    }

    public sealed class InstalledPrinterInfo
    {
        public string Name { get; set; }
        public bool Shared { get; set; }
        public string ShareName { get; set; }
        public string PortName { get; set; }
        public string DriverName { get; set; }
        public bool IsNetwork { get; set; }
        public string RemoteServer { get; set; }

        public InstalledPrinterInfo()
        {
            Name = "";
            ShareName = "";
            PortName = "";
            DriverName = "";
            RemoteServer = "";
        }
    }

    public sealed class NetworkProfileInfo
    {
        public string Name { get; set; }
        public string InterfaceAlias { get; set; }
        public string Category { get; set; }

        public NetworkProfileInfo()
        {
            Name = "";
            InterfaceAlias = "";
            Category = "";
        }
    }

    public sealed class RemotePrintHostCheck
    {
        public string Server { get; set; }
        public bool Reachable { get; set; }

        public RemotePrintHostCheck()
        {
            Server = "";
        }
    }

    public sealed class SpoolerQueueCleanResult
    {
        public string QueueDirectory { get; set; }
        public int BeforeCount { get; set; }
        public int DeletedCount { get; set; }
        public int SplShdDeletedCount { get; set; }
        public int RemainingCount { get; set; }
        public List<string> FailedFiles { get; set; }

        public SpoolerQueueCleanResult()
        {
            QueueDirectory = "";
            FailedFiles = new List<string>();
        }
    }

    public sealed class PostSidStatusReport
    {
        public string ComputerName { get; set; }
        public string MachineSid { get; set; }
        public string Role { get; set; }
        public string RoleDisplayText { get; set; }
        public string SpoolerStatus { get; set; }
        public string SpoolerStartMode { get; set; }
        public string QueueDirectory { get; set; }
        public int QueueTotalCount { get; set; }
        public bool QueueQueryError { get; set; }
        public int QueueSplShdCount { get; set; }
        public bool PrinterQueryError { get; set; }
        public List<InstalledPrinterInfo> Printers { get; set; }
        public List<InstalledPrinterInfo> SharedPrinters { get; set; }
        public List<InstalledPrinterInfo> NetworkPrinters { get; set; }
        public int FirewallInboundTotal { get; set; }
        public int FirewallInboundEnabled { get; set; }
        public List<NetworkProfileInfo> NetworkProfiles { get; set; }
        public bool HasPublicProfile { get; set; }
        public List<RemotePrintHostCheck> RemoteHostChecks { get; set; }

        public string GuidanceLevel { get; set; }
        public string GuidanceTitle { get; set; }
        public string GuidanceMessage { get; set; }
        public string RecommendedAction { get; set; }

        public PostSidStatusReport()
        {
            ComputerName = "";
            MachineSid = "";
            Role = PcPrinterRoles.Unknown;
            RoleDisplayText = "";
            SpoolerStatus = "Unknown";
            SpoolerStartMode = "Unknown";
            QueueDirectory = "";
            Printers = new List<InstalledPrinterInfo>();
            SharedPrinters = new List<InstalledPrinterInfo>();
            NetworkPrinters = new List<InstalledPrinterInfo>();
            FirewallInboundTotal = -1;
            FirewallInboundEnabled = -1;
            NetworkProfiles = new List<NetworkProfileInfo>();
            RemoteHostChecks = new List<RemotePrintHostCheck>();
            GuidanceLevel = "Info";
            GuidanceTitle = "";
            GuidanceMessage = "";
            RecommendedAction = "SPOOLER_RESET";
        }
    }

    public sealed class SpoolerResetResult
    {
        public bool Success { get; set; }
        public bool ServiceMissing { get; set; }
        public string StopMode { get; set; }
        public SpoolerQueueCleanResult QueueResult { get; set; }
        public bool StartRestoredToAutomatic { get; set; }
        public string StartMode { get; set; }
        public List<string> RunningDependentServices { get; set; }
        public List<string> RestartedDependentServices { get; set; }
        public bool RestartAttemptedInFinally { get; set; }
        public bool IsRunning { get; set; }
        public string QueueCleanupError { get; set; }
        public string StartError { get; set; }
        public List<string> LogLines { get; set; }

        public SpoolerResetResult()
        {
            StopMode = SpoolerStopModes.Failed;
            QueueResult = new SpoolerQueueCleanResult();
            StartMode = "Unknown";
            RunningDependentServices = new List<string>();
            RestartedDependentServices = new List<string>();
            QueueCleanupError = "";
            StartError = "";
            LogLines = new List<string>();
        }
    }
}
