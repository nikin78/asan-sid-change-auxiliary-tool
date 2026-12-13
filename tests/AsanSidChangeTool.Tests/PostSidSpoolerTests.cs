using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;

namespace AsanSidChangeTool.Tests
{
    internal sealed class MockSpoolerSystemAdapter : ISpoolerSystemAdapter
    {
        public string ComputerName = "CLINIC-PC01";
        public string LocalMachineSid = "S-1-5-21-" + "1-2-3";
        public bool SpoolerExists = true;
        public string SpoolerStatus = "Running";
        public string SpoolerStartMode = "Auto";
        public string QueueDir = @"MockSpool:\Windows\System32\spool\PRINTERS";
        public bool QueueDirExists = true;
        public List<string> QueueFiles = new List<string>();
        public List<string> RunningDependents = new List<string>();
        public List<InstalledPrinterInfo> Printers = new List<InstalledPrinterInfo>();
        public bool PrinterQueryError = false;
        public int FirewallTotal = 4;
        public int FirewallEnabled = 4;
        public List<NetworkProfileInfo> NetworkProfiles = new List<NetworkProfileInfo>();
        public Dictionary<string, bool> RemoteSmbReachable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public bool StopServiceShouldTimeout = false;
        public bool ForceKillSucceeds = true;
        public bool ThrowOnStartMode;
        public bool ThrowOnGetQueueFiles = false;
        public bool ThrowOnDeleteQueueFile = false;

        public int StartSpoolerCallCount;
        public int StopSpoolerCallCount;
        public int ForceKillCallCount;
        public List<string> TestedSmbHosts = new List<string>();
        public List<string> StartedDependents = new List<string>();

        public string GetComputerName() { return ComputerName; }
        public string GetLocalMachineSid() { return LocalMachineSid; }
        public bool ServiceExists(string serviceName)
        {
            return string.Equals(serviceName, "Spooler", StringComparison.OrdinalIgnoreCase) && SpoolerExists;
        }
        public string GetServiceStatus(string serviceName)
        {
            return string.Equals(serviceName, "Spooler", StringComparison.OrdinalIgnoreCase) ? SpoolerStatus : "Running";
        }
        public string GetServiceStartMode(string serviceName) { if (ThrowOnStartMode) throw new IOException("모의 조회 실패"); return SpoolerStartMode; }
        public void SetServiceStartModeAutomatic(string serviceName)
        {
            SpoolerStartMode = "Auto";
        }
        public List<string> GetRunningDependentServices(string serviceName)
        {
            return new List<string>(RunningDependents);
        }
        public bool StopService(string serviceName, int timeoutMs)
        {
            if (string.Equals(serviceName, "Spooler", StringComparison.OrdinalIgnoreCase))
            {
                StopSpoolerCallCount++;
                if (StopServiceShouldTimeout) return false;
                SpoolerStatus = "Stopped";
                return true;
            }
            return true;
        }
        public bool ForceKillSpoolerProcess(int waitAfterKillMs)
        {
            ForceKillCallCount++;
            if (ForceKillSucceeds)
            {
                SpoolerStatus = "Stopped";
                return true;
            }
            return false;
        }
        public void StartService(string serviceName, int timeoutMs)
        {
            if (string.Equals(serviceName, "Spooler", StringComparison.OrdinalIgnoreCase))
            {
                StartSpoolerCallCount++;
                SpoolerStatus = "Running";
            }
            else
            {
                StartedDependents.Add(serviceName);
            }
        }
        public string GetSpoolerQueueDirectory() { return QueueDir; }
        public bool QueueDirectoryExists(string queueDirectory) { return QueueDirExists; }
        public string[] GetQueueFiles(string queueDirectory)
        {
            if (ThrowOnGetQueueFiles)
                throw new IOException("Simulated disk I/O error reading spooler queue directory");
            return QueueFiles.ToArray();
        }
        public void DeleteQueueFile(string filePath)
        {
            if (ThrowOnDeleteQueueFile)
                throw new UnauthorizedAccessException("Simulated unexpected fatal queue file lock");
            QueueFiles.Remove(filePath);
        }
        public List<InstalledPrinterInfo> QueryInstalledPrinters(out bool queryError)
        {
            queryError = PrinterQueryError;
            return new List<InstalledPrinterInfo>(Printers);
        }
        public void QueryFileAndPrinterSharingFirewall(out int totalInboundRules, out int enabledInboundRules)
        {
            totalInboundRules = FirewallTotal;
            enabledInboundRules = FirewallEnabled;
        }
        public List<NetworkProfileInfo> QueryNetworkProfiles()
        {
            return new List<NetworkProfileInfo>(NetworkProfiles);
        }
        public bool TestRemoteTcpPort(string hostName, int port, int timeoutMs)
        {
            TestedSmbHosts.Add(hostName);
            bool ok;
            return RemoteSmbReachable.TryGetValue(hostName ?? "", out ok) && ok;
        }
    }

    public sealed class PostSidSpoolerTests
    {
        [Fact]
        public void QueueFailureIsNotAnEmptyQueue()
        {
            var mock = new MockSpoolerSystemAdapter { ThrowOnGetQueueFiles = true };
            var service = new PostSidSpoolerService(mock, null);
            Assert.True(service.GetStatus().QueueQueryError, "목록 조회 예외");
            mock.ThrowOnGetQueueFiles = false;
            Assert.False(service.GetStatus().QueueQueryError, "빈 대기열 조회 성공");
        }

        [Fact]
        public void GetStatus_DistinguishesHostVsClient_ChecksPublicFirewallWarnings_AndNeverTestsSelfSmb()
        {
            // 1) Host PC hosting a shared local printer on a Public network
            MockSpoolerSystemAdapter hostMock = new MockSpoolerSystemAdapter();
            hostMock.ComputerName = "PRINT-HOST01";
            hostMock.Printers.Add(new InstalledPrinterInfo
            {
                Name = "HP LaserJet M404dn",
                Shared = true,
                ShareName = "Ward3_HP",
                PortName = "USB001",
                IsNetwork = false
            });
            hostMock.NetworkProfiles.Add(new NetworkProfileInfo { Name = "HospitalVLAN", InterfaceAlias = "Ethernet", Category = "Public" });
            hostMock.FirewallEnabled = 0;

            PostSidSpoolerService hostSvc = new PostSidSpoolerService(hostMock, null);
            PostSidStatusReport hostRep = hostSvc.GetStatus();
            Assert.Equal(PcPrinterRoles.Host, hostRep.Role, "Shared local printer PC classified as Host");
            Assert.Equal(1, hostRep.SharedPrinters.Count, "1 shared printer reported");
            Assert.True(hostRep.HasPublicProfile, "Public network profile warning detected");
            Assert.Equal("Warn", hostRep.GuidanceLevel, "Host with Public profile / disabled firewall shows Warn guidance");

            // 2) Client PC connected to remote network printer + a loopback self reference
            MockSpoolerSystemAdapter clientMock = new MockSpoolerSystemAdapter();
            clientMock.ComputerName = "NURSE-CL02";
            clientMock.Printers.Add(new InstalledPrinterInfo
            {
                Name = @"\\PRINT-HOST01\Ward3_HP",
                PortName = @"\\PRINT-HOST01\Ward3_HP",
                IsNetwork = true,
                RemoteServer = "PRINT-HOST01"
            });
            clientMock.Printers.Add(new InstalledPrinterInfo
            {
                Name = @"\\NURSE-CL02\SelfShare",
                PortName = @"\\NURSE-CL02\SelfShare",
                IsNetwork = true,
                RemoteServer = "NURSE-CL02"
            });
            clientMock.RemoteSmbReachable["PRINT-HOST01"] = true;

            PostSidSpoolerService clientSvc = new PostSidSpoolerService(clientMock, null);
            PostSidStatusReport clientRep = clientSvc.GetStatus();
            Assert.Equal(PcPrinterRoles.Client, clientRep.Role, "PC without shared local printers classified as Client");
            Assert.Equal(1, clientMock.TestedSmbHosts.Count, "Only remote server tested via SMB 445 (self skipped)");
            Assert.Equal("PRINT-HOST01", clientMock.TestedSmbHosts[0], "Tested PRINT-HOST01");
            Assert.True(clientRep.RemoteHostChecks[0].Reachable, "Remote host SMB 445 reachable");
        }

        [Fact]
        public void ResetSpooler_StopsDepsAndSpooler_ClearsSplShdPreservingFolder_RestoresDisabledToAuto_AndRestarts()
        {
            MockSpoolerSystemAdapter mock = new MockSpoolerSystemAdapter();
            mock.SpoolerStatus = "Running";
            mock.SpoolerStartMode = "Disabled";
            mock.RunningDependents.Add("PrintNotify");
            mock.QueueFiles.Add(@"MockSpool:\Windows\System32\spool\PRINTERS\00001.SPL");
            mock.QueueFiles.Add(@"MockSpool:\Windows\System32\spool\PRINTERS\00001.SHD");
            mock.QueueFiles.Add(@"MockSpool:\Windows\System32\spool\PRINTERS\orphan.tmp");

            List<string> progressLogs = new List<string>();
            PostSidSpoolerService svc = new PostSidSpoolerService(mock, null);
            SpoolerResetResult res = svc.ResetSpooler(delegate(string msg) { progressLogs.Add(msg); });

            Assert.True(res.Success, "Spooler reset succeeded");
            Assert.Equal(SpoolerStopModes.Normal, res.StopMode, "Normal stop mode");
            Assert.Equal(3, res.QueueResult.DeletedCount, "All 3 queue files deleted");
            Assert.Equal(2, res.QueueResult.SplShdDeletedCount, "2 SPL/SHD job files tracked");
            Assert.Equal(0, res.QueueResult.RemainingCount, "0 remaining files in PRINTERS");
            Assert.True(mock.QueueDirExists, "PRINTERS folder itself preserved");
            Assert.True(res.StartRestoredToAutomatic, "Disabled start mode restored to Automatic");
            Assert.Equal("Auto", res.StartMode, "Final start mode is Auto");
            Assert.True(res.RestartAttemptedInFinally, "Finally restart block executed");
            Assert.True(res.IsRunning, "Spooler verified Running after restart");
            Assert.Equal(1, res.RestartedDependentServices.Count, "Dependent service PrintNotify restarted");
            Assert.True(progressLogs.Count >= 4, "Progress callback received step messages");
        }

        [Fact]
        public void ResetSpooler_GuaranteedFinallyRestart_RestartsSpoolerAndReverifiesEvenWhenQueueCleanupThrows()
        {
            MockSpoolerSystemAdapter mock = new MockSpoolerSystemAdapter();
            mock.SpoolerStatus = "Running";
            mock.SpoolerStartMode = "Disabled";
            mock.ThrowOnGetQueueFiles = true; // Throws IOException mid-reset while Spooler is Stopped!

            InMemoryDiagnosticStorage diagStore = new InMemoryDiagnosticStorage();
            AutoDiagnosticService diagSvc = new AutoDiagnosticService(diagStore, null, null, false, 100);
            PostSidSpoolerService svc = new PostSidSpoolerService(mock, diagSvc);

            SpoolerResetResult res = svc.ResetSpooler(null);

            Assert.False(res.Success, "Overall result marks failure because queue enumeration threw");
            Assert.Contains("Simulated disk I/O error", res.QueueCleanupError, "Captured queue exception");
            Assert.True(res.RestartAttemptedInFinally, "finally block still executed");
            Assert.Equal(1, mock.StartSpoolerCallCount, "StartService('Spooler') called inside finally");
            Assert.True(res.StartRestoredToAutomatic, "Disabled -> Automatic still restored inside finally");
            Assert.True(res.IsRunning, "Spooler is back to Running and re-verified despite mid-reset exception");
            Assert.Equal("Running", mock.SpoolerStatus, "Underlying Spooler status is Running");
            Assert.Equal(1, diagStore.WrittenFiles.Count, "Exception automatically logged to AutoDiagnosticService");
        }

        [Fact]
        public void FailedStop_PreservesQueueAndStillVerifiesService()
        {
            var mock = new MockSpoolerSystemAdapter { StopServiceShouldTimeout = true, ForceKillSucceeds = false };
            mock.QueueFiles.Add(mock.QueueDir + @"\test.SPL");
            var result = new PostSidSpoolerService(mock, null).ResetSpooler(null);
            Assert.False(result.Success, "중지 실패");
            Assert.Equal(1, mock.QueueFiles.Count, "실행 중인 대기열 보존");
            Assert.True(result.IsRunning && result.RestartAttemptedInFinally, "재시작 확인");
        }

        [Fact]
        public void FailedDeletionAndProgressCallback_CannotPreventRestart()
        {
            var mock = new MockSpoolerSystemAdapter { ThrowOnDeleteQueueFile = true, ThrowOnStartMode = true };
            mock.QueueFiles.Add(mock.QueueDir + @"\test.SHD");
            var result = new PostSidSpoolerService(mock, null).ResetSpooler(delegate { throw new IOException(); });
            Assert.False(result.Success, "정리 실패가 성공으로 표시되지 않음");
            Assert.Equal(1, result.QueueResult.FailedFiles.Count, "잠긴 파일 확인");
            Assert.Equal(1, mock.StartSpoolerCallCount, "시작 유형 조회 실패 후에도 재시작");
            Assert.True(result.IsRunning, "실행 상태 재검증");
        }

        [Fact]
        public void ResetSpooler_StopTimeout_UsesForcedSpoolsvKillAndRestartsCleanly()
        {
            MockSpoolerSystemAdapter mock = new MockSpoolerSystemAdapter();
            mock.StopServiceShouldTimeout = true;
            mock.ForceKillSucceeds = true;
            mock.QueueFiles.Add(@"MockSpool:\Windows\System32\spool\PRINTERS\00009.SPL");

            PostSidSpoolerService svc = new PostSidSpoolerService(mock, null);
            SpoolerResetResult res = svc.ResetSpooler(null);

            Assert.True(res.Success, "Reset succeeds via forced spoolsv fallback");
            Assert.Equal(SpoolerStopModes.Forced, res.StopMode, "StopMode is FORCED");
            Assert.Equal(1, mock.ForceKillCallCount, "ForceKillSpoolerProcess called once");
            Assert.Equal(1, res.QueueResult.DeletedCount, "Queue file deleted after forced stop");
            Assert.True(res.IsRunning, "Spooler restarted to Running");
        }
    }
}
