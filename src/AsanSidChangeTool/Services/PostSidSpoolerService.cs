using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Sockets;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;
using AsanSidChangeTool.Models;
using OneClickUsbBoot.Core.Models;
using OneClickUsbBoot.Core.Native;

namespace AsanSidChangeTool.Services
{
    public interface ISpoolerSystemAdapter
    {
        string GetComputerName();
        string GetLocalMachineSid();
        bool ServiceExists(string serviceName);
        string GetServiceStatus(string serviceName);
        string GetServiceStartMode(string serviceName);
        void SetServiceStartModeAutomatic(string serviceName);
        List<string> GetRunningDependentServices(string serviceName);
        bool StopService(string serviceName, int timeoutMs);
        bool ForceKillSpoolerProcess(int waitAfterKillMs);
        void StartService(string serviceName, int timeoutMs);
        string GetSpoolerQueueDirectory();
        bool QueueDirectoryExists(string queueDirectory);
        string[] GetQueueFiles(string queueDirectory);
        void DeleteQueueFile(string filePath);
        List<InstalledPrinterInfo> QueryInstalledPrinters(out bool queryError);
        void QueryFileAndPrinterSharingFirewall(out int totalInboundRules, out int enabledInboundRules);
        List<NetworkProfileInfo> QueryNetworkProfiles();
        bool TestRemoteTcpPort(string hostName, int port, int timeoutMs);
    }

    public sealed class Win32SpoolerSystemAdapter : ISpoolerSystemAdapter
    {
        private static readonly Regex UserSidRegex = new Regex(@"^(S-1-5-21-\d+-\d+-\d+)-\d+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex ConnectionKeyRegex = new Regex(@"^,,([^,]+),(.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IProcessRunner _processRunner;

        public Win32SpoolerSystemAdapter()
            : this(new Win32ProcessRunner())
        {
        }

        public Win32SpoolerSystemAdapter(IProcessRunner processRunner)
        {
            _processRunner = processRunner ?? new Win32ProcessRunner();
        }

        public string GetComputerName()
        {
            return Environment.GetEnvironmentVariable("COMPUTERNAME") ?? Environment.MachineName ?? "";
        }

        public string GetLocalMachineSid()
        {
            string comp = GetComputerName();
            try
            {
                using (RegistryKey profRoot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                {
                    if (profRoot != null)
                    {
                        string[] subNames = profRoot.GetSubKeyNames();
                        for (int i = 0; i < subNames.Length; i++)
                        {
                            Match m = UserSidRegex.Match(subNames[i]);
                            if (!m.Success) continue;
                            try
                            {
                                SecurityIdentifier sid = new SecurityIdentifier(subNames[i]);
                                NTAccount acct = sid.Translate(typeof(NTAccount)) as NTAccount;
                                if (acct != null && !string.IsNullOrEmpty(comp) &&
                                    acct.Value.StartsWith(comp + @"\", StringComparison.OrdinalIgnoreCase))
                                {
                                    return m.Groups[1].Value;
                                }
                            }
                            catch
                            {
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            try
            {
                string safeDom = (comp ?? "").Replace("'", "''");
                string filter = !string.IsNullOrEmpty(safeDom)
                    ? string.Format("SELECT SID FROM Win32_UserAccount WHERE LocalAccount=True AND Domain='{0}'", safeDom)
                    : "SELECT SID FROM Win32_UserAccount WHERE LocalAccount=True";
                EnumerationOptions opts = new EnumerationOptions();
                opts.Timeout = TimeSpan.FromSeconds(3);
                opts.ReturnImmediately = true;
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\CIMV2", filter, opts))
                using (ManagementObjectCollection col = searcher.Get())
                {
                    foreach (ManagementBaseObject obj in col)
                    {
                        using (obj)
                        {
                            object rawSid = obj["SID"];
                            if (rawSid != null)
                            {
                                Match m = UserSidRegex.Match(rawSid.ToString());
                                if (m.Success) return m.Groups[1].Value;
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            return "확인 불가";
        }

        public bool ServiceExists(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    ServiceControllerStatus unused = sc.Status;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public string GetServiceStatus(string serviceName)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    sc.Refresh();
                    return sc.Status.ToString();
                }
            }
            catch
            {
                return "NotFound";
            }
        }

        public string GetServiceStartMode(string serviceName)
        {
            try
            {
                using (RegistryKey svcKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName))
                {
                    if (svcKey != null)
                    {
                        object startRaw = svcKey.GetValue("Start");
                        if (startRaw != null)
                        {
                            int startVal = Convert.ToInt32(startRaw);
                            if (startVal == 2) return "Auto";
                            if (startVal == 3) return "Manual";
                            if (startVal == 4) return "Disabled";
                        }
                    }
                }
            }
            catch
            {
            }

            try
            {
                string q = string.Format("SELECT StartMode FROM Win32_Service WHERE Name='{0}'", (serviceName ?? "").Replace("'", "''"));
                EnumerationOptions opts = new EnumerationOptions();
                opts.Timeout = TimeSpan.FromSeconds(3);
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(@"root\CIMV2", q, opts))
                using (ManagementObjectCollection col = searcher.Get())
                {
                    foreach (ManagementBaseObject obj in col)
                    {
                        using (obj)
                        {
                            object sm = obj["StartMode"];
                            if (sm != null && !string.IsNullOrWhiteSpace(sm.ToString()))
                                return sm.ToString().Trim();
                        }
                    }
                }
            }
            catch
            {
            }

            return "Unknown";
        }

        public void SetServiceStartModeAutomatic(string serviceName)
        {
            ProcessRunResult res = _processRunner.Run("sc.exe", "config \"" + serviceName + "\" start= auto", null, 15000, null);
            if (res.ExitCode != 0)
            {
                throw new InvalidOperationException("sc config Automatic failed (ExitCode=" + res.ExitCode + ")");
            }
        }

        public List<string> GetRunningDependentServices(string serviceName)
        {
            List<string> running = new List<string>();
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    ServiceController[] deps = sc.DependentServices;
                    if (deps != null)
                    {
                        for (int i = 0; i < deps.Length; i++)
                        {
                            using (ServiceController d = deps[i])
                            {
                                if (d.Status == ServiceControllerStatus.Running)
                                {
                                    running.Add(d.ServiceName);
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            return running;
        }

        public bool StopService(string serviceName, int timeoutMs)
        {
            try
            {
                using (ServiceController sc = new ServiceController(serviceName))
                {
                    sc.Refresh();
                    if (sc.Status == ServiceControllerStatus.Stopped)
                        return true;

                    if (sc.Status != ServiceControllerStatus.StopPending)
                    {
                        sc.Stop();
                    }
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromMilliseconds(Math.Max(500, timeoutMs)));
                    sc.Refresh();
                    return sc.Status == ServiceControllerStatus.Stopped;
                }
            }
            catch
            {
                return string.Equals(GetServiceStatus(serviceName), "Stopped", StringComparison.OrdinalIgnoreCase);
            }
        }

        public bool ForceKillSpoolerProcess(int waitAfterKillMs)
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("spoolsv");
                for (int i = 0; i < procs.Length; i++)
                {
                    using (Process p = procs[i])
                    {
                        try { p.Kill(); } catch { }
                    }
                }
            }
            catch
            {
            }

            int steps = Math.Max(1, waitAfterKillMs / 250);
            for (int i = 0; i < steps; i++)
            {
                if (string.Equals(GetServiceStatus("Spooler"), "Stopped", StringComparison.OrdinalIgnoreCase))
                    return true;
                Thread.Sleep(250);
            }
            return string.Equals(GetServiceStatus("Spooler"), "Stopped", StringComparison.OrdinalIgnoreCase);
        }

        public void StartService(string serviceName, int timeoutMs)
        {
            using (ServiceController sc = new ServiceController(serviceName))
            {
                sc.Refresh();
                if (sc.Status == ServiceControllerStatus.Running)
                    return;

                if (sc.Status != ServiceControllerStatus.StartPending)
                {
                    sc.Start();
                }
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromMilliseconds(Math.Max(500, timeoutMs)));
            }
        }

        public string GetSpoolerQueueDirectory()
        {
            string defaultDir = Path.Combine(Environment.SystemDirectory, @"spool\PRINTERS");
            using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Print\Printers"))
            {
                string custom = key == null ? "" : Convert.ToString(key.GetValue("DefaultSpoolDirectory")).Trim();
                if (string.IsNullOrEmpty(custom)) return defaultDir;
                if (!Regex.IsMatch(custom, @"^[A-Za-z]:\\") || !Directory.Exists(custom))
                    throw new IOException("사용자 지정 대기열 경로를 확인할 수 없습니다.");
                var dir = new DirectoryInfo(custom);
                if (dir.Parent == null || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("대기열 경로가 안전하지 않습니다.");
                return dir.FullName;
            }
        }

        public bool QueueDirectoryExists(string queueDirectory)
        {
            return !string.IsNullOrWhiteSpace(queueDirectory) && Directory.Exists(queueDirectory);
        }

        public string[] GetQueueFiles(string queueDirectory)
        {
            if (string.IsNullOrWhiteSpace(queueDirectory) || !Directory.Exists(queueDirectory))
                return new string[0];
            var dir = new DirectoryInfo(queueDirectory);
            if (dir.Parent == null || (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("대기열 폴더를 확인할 수 없습니다.");
            string[] files = Directory.GetFiles(dir.FullName);
            if (string.Equals(dir.FullName.TrimEnd('\\'), Path.Combine(Environment.SystemDirectory, @"spool\PRINTERS"),
                StringComparison.OrdinalIgnoreCase)) return files;
            // 사용자 지정 대기열 폴더에서는 인쇄 작업 파일만 허용한다.
            return files.Where(f => Regex.IsMatch(f, @"\.(spl|shd)$", RegexOptions.IgnoreCase)).ToArray();
        }

        public void DeleteQueueFile(string filePath)
        {
            if ((File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("연결 파일은 삭제할 수 없습니다.");
            try
            {
                File.Delete(filePath);
            }
            catch
            {
                File.SetAttributes(filePath, FileAttributes.Normal);
                File.Delete(filePath);
            }
        }

        public List<InstalledPrinterInfo> QueryInstalledPrinters(out bool queryError)
        {
            queryError = false;
            List<InstalledPrinterInfo> printers = new List<InstalledPrinterInfo>();

            if (string.Equals(GetServiceStatus("Spooler"), "Running", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    EnumerationOptions opts = new EnumerationOptions();
                    opts.Timeout = TimeSpan.FromSeconds(5);
                    using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                        @"root\CIMV2",
                        "SELECT Name, Shared, ShareName, PortName, DriverName, Network, ServerName FROM Win32_Printer",
                        opts))
                    using (ManagementObjectCollection col = searcher.Get())
                    {
                        foreach (ManagementBaseObject obj in col)
                        {
                            using (obj)
                            {
                                string name = GetStringProp(obj, "Name");
                                string port = GetStringProp(obj, "PortName");
                                string server = GetStringProp(obj, "ServerName");
                                bool isNet = GetBoolProp(obj, "Network") ||
                                             name.StartsWith(@"\\", StringComparison.Ordinal) ||
                                             port.StartsWith(@"\\", StringComparison.Ordinal);

                                InstalledPrinterInfo pi = new InstalledPrinterInfo();
                                pi.Name = name;
                                pi.Shared = GetBoolProp(obj, "Shared");
                                pi.ShareName = GetStringProp(obj, "ShareName");
                                pi.PortName = port;
                                pi.DriverName = GetStringProp(obj, "DriverName");
                                pi.IsNetwork = isNet;
                                pi.RemoteServer = PostSidSpoolerService.ParseNetworkPrinterServer(name, port, server);
                                printers.Add(pi);
                            }
                        }
                    }
                }
                catch
                {
                    queryError = true;
                }
            }

            // Also scan HKCU and loaded HKU user hives (Over-the-Shoulder UAC network printers)
            HashSet<string> seenNet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < printers.Count; i++)
            {
                if (printers[i].IsNetwork && !string.IsNullOrEmpty(printers[i].Name))
                    seenNet.Add(printers[i].Name);
            }

            CollectConnectionsFromHive(Registry.CurrentUser, @"Printers\Connections", printers, seenNet);
            try
            {
                string[] userSids = Registry.Users.GetSubKeyNames();
                for (int i = 0; i < userSids.Length; i++)
                {
                    if (UserSidRegex.IsMatch(userSids[i]))
                    {
                        CollectConnectionsFromHive(Registry.Users, userSids[i] + @"\Printers\Connections", printers, seenNet);
                    }
                }
            }
            catch
            {
            }

            return printers;
        }

        public void QueryFileAndPrinterSharingFirewall(out int totalInboundRules, out int enabledInboundRules)
        {
            totalInboundRules = -1;
            enabledInboundRules = -1;
            try
            {
                using (RegistryKey fwKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules"))
                {
                    if (fwKey == null) return;
                    string[] names = fwKey.GetValueNames();
                    int total = 0;
                    int enabled = 0;
                    for (int i = 0; i < names.Length; i++)
                    {
                        object valRaw = fwKey.GetValue(names[i]);
                        string rule = valRaw != null ? valRaw.ToString() : "";
                        if (string.IsNullOrEmpty(rule)) continue;
                        if (rule.IndexOf("EmbedCtxt=@FirewallAPI.dll,-28502", StringComparison.OrdinalIgnoreCase) < 0 &&
                            rule.IndexOf("FPS-", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        if (rule.IndexOf("Dir=In", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;

                        total++;
                        if (rule.IndexOf("Active=TRUE", StringComparison.OrdinalIgnoreCase) >= 0)
                            enabled++;
                    }
                    if (total > 0)
                    {
                        totalInboundRules = total;
                        enabledInboundRules = enabled;
                    }
                }
            }
            catch
            {
            }
        }

        public List<NetworkProfileInfo> QueryNetworkProfiles()
        {
            List<NetworkProfileInfo> list = new List<NetworkProfileInfo>();
            try
            {
                using (RegistryKey profRoot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\Profiles"))
                {
                    if (profRoot == null) return list;
                    string[] guids = profRoot.GetSubKeyNames();
                    for (int i = 0; i < guids.Length; i++)
                    {
                        using (RegistryKey pk = profRoot.OpenSubKey(guids[i]))
                        {
                            if (pk == null) continue;
                            object pName = pk.GetValue("ProfileName");
                            object catObj = pk.GetValue("Category");
                            if (pName == null || catObj == null) continue;
                            int catInt = Convert.ToInt32(catObj);
                            string cat = catInt == 0 ? "Public" : (catInt == 1 ? "Private" : (catInt == 2 ? "DomainAuthenticated" : catInt.ToString()));
                            NetworkProfileInfo npi = new NetworkProfileInfo();
                            npi.Name = pName.ToString();
                            npi.InterfaceAlias = "Network";
                            npi.Category = cat;
                            list.Add(npi);
                        }
                    }
                }
            }
            catch
            {
            }
            return list;
        }

        public bool TestRemoteTcpPort(string hostName, int port, int timeoutMs)
        {
            if (string.IsNullOrWhiteSpace(hostName)) return false;
            TcpClient client = null;
            IAsyncResult iar = null;
            try
            {
                client = new TcpClient();
                iar = client.BeginConnect(hostName, port, null, null);
                if (!iar.AsyncWaitHandle.WaitOne(Math.Max(100, timeoutMs), false))
                    return false;
                client.EndConnect(iar);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (iar != null && iar.AsyncWaitHandle != null)
                {
                    try { iar.AsyncWaitHandle.Close(); } catch { }
                }
                if (client != null)
                {
                    try { client.Close(); } catch { }
                }
            }
        }

        private static void CollectConnectionsFromHive(RegistryKey rootHive, string subPath, List<InstalledPrinterInfo> target, HashSet<string> seenNet)
        {
            try
            {
                using (RegistryKey connRoot = rootHive.OpenSubKey(subPath))
                {
                    if (connRoot == null) return;
                    string[] subNames = connRoot.GetSubKeyNames();
                    for (int i = 0; i < subNames.Length; i++)
                    {
                        Match m = ConnectionKeyRegex.Match(subNames[i]);
                        if (!m.Success) continue;
                        string unc = @"\\" + m.Groups[1].Value + @"\" + m.Groups[2].Value;
                        if (seenNet.Add(unc))
                        {
                            InstalledPrinterInfo pi = new InstalledPrinterInfo();
                            pi.Name = unc;
                            pi.PortName = unc;
                            pi.IsNetwork = true;
                            pi.RemoteServer = m.Groups[1].Value;
                            target.Add(pi);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static string GetStringProp(ManagementBaseObject obj, string name)
        {
            try
            {
                object v = obj[name];
                return v != null ? v.ToString().Trim() : "";
            }
            catch
            {
                return "";
            }
        }

        private static bool GetBoolProp(ManagementBaseObject obj, string name)
        {
            try
            {
                object v = obj[name];
                return v != null && Convert.ToBoolean(v);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Post-SID Printer Spooler diagnostics & reset service.
    /// Identifies Shared Printer Host PC vs Client PC, inspects installed/shared/network printers,
    /// stops Spooler, clears %SystemRoot%\System32\spool\PRINTERS\* queue files without touching
    /// printer drivers or shares, and guarantees Spooler restart + state re-verification in try/finally.
    /// </summary>
    public sealed class PostSidSpoolerService
    {
        private readonly ISpoolerSystemAdapter _adapter;
        private readonly AutoDiagnosticService _diagnostics;

        public PostSidSpoolerService()
            : this(new Win32SpoolerSystemAdapter(), new AutoDiagnosticService())
        {
        }

        public PostSidSpoolerService(ISpoolerSystemAdapter adapter, AutoDiagnosticService diagnostics)
        {
            _adapter = adapter ?? new Win32SpoolerSystemAdapter();
            _diagnostics = diagnostics;
        }

        public static string ParseNetworkPrinterServer(string printerName, string portName, string serverName)
        {
            if (!string.IsNullOrWhiteSpace(serverName))
            {
                string trimmed = serverName.Trim().TrimStart('\\');
                if (!string.IsNullOrEmpty(trimmed)) return trimmed;
            }

            Match mp = Regex.Match(printerName ?? "", @"^\\\\([^\\]+)\\");
            if (mp.Success) return mp.Groups[1].Value;

            Match mPort = Regex.Match(portName ?? "", @"^\\\\([^\\]+)\\");
            if (mPort.Success) return mPort.Groups[1].Value;

            return "";
        }

        public PostSidStatusReport GetStatus()
        {
            PostSidStatusReport report = new PostSidStatusReport();
            report.ComputerName = _adapter.GetComputerName();
            report.MachineSid = _adapter.GetLocalMachineSid();
            report.SpoolerStatus = _adapter.GetServiceStatus("Spooler");
            report.SpoolerStartMode = _adapter.GetServiceStartMode("Spooler");
            try { report.QueueDirectory = _adapter.GetSpoolerQueueDirectory(); }
            catch (Exception ex)
            {
                if (_diagnostics != null) _diagnostics.CaptureExceptionAndSave("POST_SID_STATUS", ex, "대기열 경로", "");
            }

            report.QueueQueryError = true;
            if (_adapter.QueueDirectoryExists(report.QueueDirectory))
            {
                try
                {
                    string[] qFiles = _adapter.GetQueueFiles(report.QueueDirectory) ?? new string[0];
                    report.QueueTotalCount = qFiles.Length;
                    int splShd = 0;
                    for (int i = 0; i < qFiles.Length; i++)
                    {
                        if (IsSplOrShdFile(qFiles[i])) splShd++;
                    }
                    report.QueueSplShdCount = splShd;
                    report.QueueQueryError = false;
                }
                catch
                {
                }
            }

            bool prnErr;
            List<InstalledPrinterInfo> printers = _adapter.QueryInstalledPrinters(out prnErr) ?? new List<InstalledPrinterInfo>();
            report.PrinterQueryError = prnErr;
            report.Printers = printers;
            report.SharedPrinters = printers.Where(delegate(InstalledPrinterInfo p) { return p.Shared && !p.IsNetwork; }).ToList();
            report.NetworkPrinters = printers.Where(delegate(InstalledPrinterInfo p) { return p.IsNetwork; }).ToList();

            bool spoolerRunning = string.Equals(report.SpoolerStatus, "Running", StringComparison.OrdinalIgnoreCase);
            if (!spoolerRunning)
            {
                report.Role = PcPrinterRoles.Unknown;
                report.RoleDisplayText = "판별 보류 · Spooler 중지됨";
            }
            else if (prnErr && report.SharedPrinters.Count == 0)
            {
                report.Role = PcPrinterRoles.Unknown;
                report.RoleDisplayText = "판별 보류 · 프린터 조회 실패";
            }
            else if (report.SharedPrinters.Count > 0)
            {
                report.Role = PcPrinterRoles.Host;
                report.RoleDisplayText = "메인 프린터 PC";
            }
            else
            {
                report.Role = PcPrinterRoles.Client;
                report.RoleDisplayText = "클라이언트 PC";
            }

            if (report.Role == PcPrinterRoles.Host)
            {
                int fwTotal;
                int fwEnabled;
                _adapter.QueryFileAndPrinterSharingFirewall(out fwTotal, out fwEnabled);
                report.FirewallInboundTotal = fwTotal;
                report.FirewallInboundEnabled = fwEnabled;
                report.NetworkProfiles = _adapter.QueryNetworkProfiles() ?? new List<NetworkProfileInfo>();
                report.HasPublicProfile = report.NetworkProfiles.Any(delegate(NetworkProfileInfo np)
                {
                    return string.Equals(np.Category, "Public", StringComparison.OrdinalIgnoreCase);
                });
            }

            HashSet<string> checkedServers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < report.NetworkPrinters.Count; i++)
            {
                string srv = (report.NetworkPrinters[i].RemoteServer ?? "").Trim();
                if (string.IsNullOrEmpty(srv)) continue;
                if (string.Equals(srv, report.ComputerName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(srv, "localhost", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(srv, "127.0.0.1", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (checkedServers.Add(srv))
                {
                    RemotePrintHostCheck chk = new RemotePrintHostCheck();
                    chk.Server = srv;
                    chk.Reachable = _adapter.TestRemoteTcpPort(srv, 445, 600);
                    report.RemoteHostChecks.Add(chk);
                }
            }

            PopulateGuidance(report);
            return report;
        }

        private SpoolerQueueCleanResult ClearQueueDirectory(string queueDirectory)
        {
            SpoolerQueueCleanResult qRes = new SpoolerQueueCleanResult();
            qRes.QueueDirectory = queueDirectory ?? "";

            if (string.IsNullOrWhiteSpace(queueDirectory) || !_adapter.QueueDirectoryExists(queueDirectory))
            {
                return qRes;
            }

            string[] files = _adapter.GetQueueFiles(queueDirectory) ?? new string[0];
            qRes.BeforeCount = files.Length;

            for (int i = 0; i < files.Length; i++)
            {
                string fp = files[i];
                bool isJob = IsSplOrShdFile(fp);
                try
                {
                    _adapter.DeleteQueueFile(fp);
                    qRes.DeletedCount++;
                    if (isJob) qRes.SplShdDeletedCount++;
                }
                catch
                {
                    qRes.FailedFiles.Add(Path.GetFileName(fp));
                }
            }

            qRes.RemainingCount = (_adapter.GetQueueFiles(queueDirectory) ?? new string[0]).Length;
            return qRes;
        }

        public SpoolerResetResult ResetSpooler(Action<string> onProgress)
        {
            SpoolerResetResult result = new SpoolerResetResult();

            if (!_adapter.ServiceExists("Spooler"))
            {
                string missingMsg = "이 PC에서 Spooler 서비스를 찾을 수 없습니다.";
                Emit(result, onProgress, missingMsg);
                result.ServiceMissing = true;
                result.Success = false;
                result.StartMode = "NotFound";
                result.StartError = missingMsg;
                if (_diagnostics != null) _diagnostics.LogError("POST_SID_SPOOLER", missingMsg);
                return result;
            }

            try
            {
                Emit(result, onProgress, "1/4. Spooler 서비스 중지 중...");
                try
                {
                    List<string> deps = _adapter.GetRunningDependentServices("Spooler") ?? new List<string>();
                    for (int i = 0; i < deps.Count; i++)
                    {
                        result.RunningDependentServices.Add(deps[i]);
                        _adapter.StopService(deps[i], 5000);
                    }
                }
                catch
                {
                }

                if (string.Equals(_adapter.GetServiceStatus("Spooler"), "Stopped", StringComparison.OrdinalIgnoreCase))
                {
                    result.StopMode = SpoolerStopModes.Normal;
                }
                else if (_adapter.StopService("Spooler", 10000))
                {
                    result.StopMode = SpoolerStopModes.Normal;
                }
                else
                {
                    Emit(result, onProgress, "Spooler 중지 지연 감지 · spoolsv 프로세스를 안전 종료합니다.");
                    if (_adapter.ForceKillSpoolerProcess(5000))
                    {
                        result.StopMode = SpoolerStopModes.Forced;
                    }
                    else
                    {
                        result.StopMode = SpoolerStopModes.Failed;
                    }
                }

                if (result.StopMode == SpoolerStopModes.Failed ||
                    !string.Equals(_adapter.GetServiceStatus("Spooler"), "Stopped", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Spooler 중지를 확인하지 못해 대기열을 보존했습니다.");

                Emit(result, onProgress, "2/4. 인쇄 대기열 폴더 정리 중...");
                string queueDir = _adapter.GetSpoolerQueueDirectory();
                result.QueueResult = ClearQueueDirectory(queueDir);
                if (result.QueueResult.FailedFiles.Count > 0 || result.QueueResult.RemainingCount > 0)
                    throw new IOException("일부 인쇄 대기열 파일이 남아 있습니다.");
            }
            catch (Exception ex)
            {
                result.QueueCleanupError = ex.Message;
                Emit(result, onProgress, "대기열 정리 중 예외 발생: " + ex.Message);
                if (_diagnostics != null)
                {
                    _diagnostics.CaptureExceptionAndSave("PostSidSpoolerService.ResetSpooler", ex, "SpoolerStopAndQueueClean", "");
                }
            }
            finally
            {
                // MANDATORY INVARIANT: Always restore Disabled -> Automatic, restart Spooler, and re-verify Running state!
                result.RestartAttemptedInFinally = true;

                Emit(result, onProgress, "3/4. Spooler 시작 유형 점검 중...");
                string curStartMode = "Unknown";
                try { curStartMode = _adapter.GetServiceStartMode("Spooler"); }
                catch (Exception ex) { result.StartError = ex.Message; }
                if (string.Equals(curStartMode, "Disabled", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        _adapter.SetServiceStartModeAutomatic("Spooler");
                        result.StartRestoredToAutomatic = true;
                        curStartMode = "Auto";
                        Emit(result, onProgress, "시작 유형이 사용 안 함 상태여서 자동으로 복구했습니다.");
                    }
                    catch (Exception startModeEx)
                    {
                        result.StartError = startModeEx.Message;
                    }
                }
                result.StartMode = curStartMode;

                Emit(result, onProgress, "4/4. Spooler 서비스 재시작 및 상태 재검증 중...");
                try
                {
                    _adapter.StartService("Spooler", 10000);
                }
                catch (Exception startEx)
                {
                    result.StartError = startEx.Message;
                }

                bool verifiedRunning = false;
                try { verifiedRunning = string.Equals(_adapter.GetServiceStatus("Spooler"), "Running", StringComparison.OrdinalIgnoreCase); }
                catch (Exception ex) { result.StartError = ex.Message; }
                result.IsRunning = verifiedRunning;

                if (verifiedRunning && result.RunningDependentServices.Count > 0)
                {
                    for (int i = 0; i < result.RunningDependentServices.Count; i++)
                    {
                        string dep = result.RunningDependentServices[i];
                        try
                        {
                            _adapter.StartService(dep, 5000);
                            result.RestartedDependentServices.Add(dep);
                        }
                        catch
                        {
                        }
                    }
                }
            }

            if (result.StopMode == SpoolerStopModes.Failed && string.IsNullOrEmpty(result.StartError))
            {
                result.StartError = "Spooler 프로세스를 중지하지 못해 초기화를 완료하지 못했습니다.";
            }

            result.Success = result.IsRunning &&
                             result.StopMode != SpoolerStopModes.Failed &&
                             string.IsNullOrEmpty(result.StartError) &&
                             string.IsNullOrEmpty(result.QueueCleanupError);
            if (!result.Success && _diagnostics != null && string.IsNullOrEmpty(result.QueueCleanupError))
                _diagnostics.LogError("POST_SID_SPOOLER", "Spooler 재시작 확인 실패 " + result.StartError);
            return result;
        }

        private static bool IsSplOrShdFile(string filePath)
        {
            string ext = Path.GetExtension(filePath ?? "") ?? "";
            return string.Equals(ext, ".SPL", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".SHD", StringComparison.OrdinalIgnoreCase);
        }

        private void Emit(SpoolerResetResult result, Action<string> onProgress, string message)
        {
            result.LogLines.Add(message);
            if (_diagnostics != null) _diagnostics.LogInfo("POST_SID_SPOOLER", message);
            if (onProgress != null)
            {
                try { onProgress(message); }
                catch (Exception ex) { result.LogLines.Add(AutoDiagnosticService.MaskSensitiveText(ex.Message)); }
            }
        }

        private static void PopulateGuidance(PostSidStatusReport st)
        {
            if (!string.Equals(st.SpoolerStatus, "Running", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(st.SpoolerStartMode, "Disabled", StringComparison.OrdinalIgnoreCase))
            {
                st.GuidanceLevel = "Error";
                st.GuidanceTitle = "프린터 스풀러 서비스가 중지되어 있습니다";
                st.GuidanceMessage = "아래 프린터 스풀러 초기화를 눌러 서비스를 자동으로 복구해 주세요. 기존 프린터와 공유 설정은 그대로 유지됩니다.";
                return;
            }

            if (st.PrinterQueryError)
            {
                st.GuidanceLevel = "Error";
                st.GuidanceTitle = "프린터 목록 응답 오류가 발생했습니다";
                st.GuidanceMessage = "SID 변경 직후 자주 발생하는 일시적 오류입니다. 아래 프린터 스풀러 초기화를 한 번 실행해 주세요.";
                return;
            }

            if (st.Role == PcPrinterRoles.Host)
            {
                if (st.HasPublicProfile || st.FirewallInboundEnabled == 0)
                {
                    st.GuidanceLevel = "Warn";
                    st.GuidanceTitle = "메인 프린터 PC입니다 · 스풀러 초기화와 공유 설정을 확인해 주세요";
                    st.GuidanceMessage = "먼저 프린터 스풀러 초기화를 실행해 주세요. 공용 네트워크나 방화벽 차단이 감지되었으므로 공유 보안 상태도 함께 확인해 주세요.";
                    return;
                }

                st.GuidanceLevel = "OK";
                st.GuidanceTitle = "메인 프린터 PC로 확인되었습니다";
                st.GuidanceMessage = "SID 변경을 마치셨다면 아래 프린터 스풀러 초기화를 한 번 실행해 주세요. 이후 각 클라이언트 PC에서도 한 번씩 실행하면 공유 프린터가 정상 연결됩니다.";
                return;
            }

            List<RemotePrintHostCheck> unreachable = st.RemoteHostChecks
                .Where(delegate(RemotePrintHostCheck c) { return !c.Reachable; })
                .ToList();
            if (unreachable.Count > 0)
            {
                string names = string.Join(", ", unreachable.Select(delegate(RemotePrintHostCheck c) { return @"\\" + c.Server; }));
                st.GuidanceLevel = "Warn";
                st.GuidanceTitle = "클라이언트 PC입니다 · 메인 PC 연결 상태를 확인해 주세요";
                st.GuidanceMessage = "이 PC에서 프린터 스풀러 초기화를 실행해 주세요. 메인 PC " + names + " 응답이 없으므로 전원과 네트워크 연결도 함께 확인해 주세요.";
                return;
            }

            st.GuidanceLevel = "Info";
            st.GuidanceTitle = "클라이언트 PC로 확인되었습니다";
            st.GuidanceMessage = "메인 프린터 PC와 이 PC에서 각각 프린터 스풀러 초기화를 한 번 실행한 뒤 테스트 인쇄로 연결을 확인해 주세요.";
        }
    }
}
