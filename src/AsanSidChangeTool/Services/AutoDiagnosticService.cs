using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AsanSidChangeTool.Models;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool.Services
{
    public interface IDiagnosticStorage
    {
        string GetDefaultLogDirectory();
        void EnsureDirectory(string directoryPath);
        void WriteAllTextUtf8(string filePath, string content);
        void AppendTextUtf8(string filePath, string content);
    }

    public sealed class Win32DiagnosticStorage : IDiagnosticStorage
    {
        public string GetDefaultLogDirectory()
        {
            string baseDir = "";
            try
            {
                baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
            catch
            {
            }

            if (string.IsNullOrWhiteSpace(baseDir))
            {
                baseDir = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
            }

            if (string.IsNullOrWhiteSpace(baseDir))
            {
                return "";
            }

            return Path.Combine(baseDir, @"AsanSidChangeTool\Logs");
        }

        internal static bool IsSafeDestination(string directory, string sourceDirectory)
        {
            if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(sourceDirectory))
                return false;
            string logRoot = Path.GetFullPath(directory).TrimEnd('\\') + @"\";
            string source = Path.GetFullPath(sourceDirectory).TrimEnd('\\') + @"\";
            return Regex.IsMatch(logRoot, @"^[A-Za-z]:\\") &&
                !logRoot.StartsWith(source, StringComparison.OrdinalIgnoreCase);
        }

        private void ValidateDestination(string directoryPath)
        {
            if (!IsSafeDestination(directoryPath, AppDomain.CurrentDomain.BaseDirectory) ||
                !string.Equals(Path.GetFullPath(directoryPath), GetDefaultLogDirectory(), StringComparison.OrdinalIgnoreCase))
                throw new IOException("진단 파일은 로컬 앱 데이터의 전용 로그 폴더에만 저장할 수 있습니다.");
            for (var dir = new DirectoryInfo(directoryPath); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("진단 폴더에서 연결 경로를 감지했습니다.");
        }

        public void EnsureDirectory(string directoryPath)
        {
            ValidateDestination(directoryPath);
            if (!string.IsNullOrWhiteSpace(directoryPath) && !Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }
        }

        public void WriteAllTextUtf8(string filePath, string content)
        {
            ValidateDestination(Path.GetDirectoryName(filePath));
            if (File.Exists(filePath) && (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("진단 파일의 연결 경로를 사용할 수 없습니다.");
            File.WriteAllText(filePath, content ?? "", new UTF8Encoding(false));
        }

        public void AppendTextUtf8(string filePath, string content)
        {
            ValidateDestination(Path.GetDirectoryName(filePath));
            if (File.Exists(filePath) && (File.GetAttributes(filePath) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("진단 파일의 연결 경로를 사용할 수 없습니다.");
            File.AppendAllText(filePath, content ?? "", new UTF8Encoding(false));
        }
    }

    /// <summary>
    /// Unattended automatic error logger and sensitive-data masking diagnostic report builder.
    /// Automatically persists masked diagnostic reports and execution logs under
    /// %LOCALAPPDATA%\AsanSidChangeTool\Logs (never writing to the executable directory).
    /// </summary>
    public sealed class AutoDiagnosticService
    {
        internal event Action<DiagnosticReportSaveResult> FailureSaved;
        private const int DefaultMaxLogEntries = 500;

        private static readonly Regex JsonSecretRegex = new Regex(
            @"(?i)(\\?""?(?:password|passwd|pwd|secret|token|apikey|api_key|access_token|refresh_token|client_secret|authorization|credential|user|username|account|login|user_id)\\?""?\s*:\s*\\?"")([^""\\]*(?:\\.[^""\\]*)*)(\\?"")",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex QuotedSecretKeyValRegex = new Regex(
            @"(?i)(\b(?:password|passwd|pwd|secret|token|apikey|api_key|access_token|refresh_token|client_secret|credential)\s*[:=]\s*)([""'])([^""'\r\n]*)\2",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UnquotedSecretKeyValRegex = new Regex(
            @"(?i)(\b(?:password|passwd|pwd|secret|token|apikey|api_key|access_token|refresh_token|client_secret|credential)\s*[:=]\s*)([^\r\n\s,;""']+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex BearerTokenRegex = new Regex(
            @"(?i)(\bBearer\s+)([A-Za-z0-9\-._~+/]+=*)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        // 공유 경로, 매핑 문자, 인자 순서와 따옴표가 달라도 명령 인자를 통째로 제거한다.
        private static readonly Regex NetUseCommandRegex = new Regex(
            @"(?i)\bnet(?:\.exe)?[ \t]+use\b[^\r\n]*", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex NetUseUserSwitchRegex = new Regex(
            @"(?i)(/user:)(""[^""]+""|'[^']+'|\S+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex QuotedAccountKeyValRegex = new Regex(
            @"(?i)(\b(?:user|user\s*name|username|user_name|user\s*id|userid|user_id|account|login)\s*[:=]\s*)([""'])([^""'\r\n]*)\2",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UnquotedAccountKeyValRegex = new Regex(
            @"(?i)(\b(?:user|user\s*name|username|user_name|user\s*id|userid|user_id|account|login)\s*[:=]\s*)([^\r\n\s,;""']+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex UserProfilePathRegex = new Regex(
            @"(?i)(\b[A-Za-z]:\\Users\\)(?!(?:Public|Default(?:\s+User)?|All\s+Users|\[USER\])(?:\\|$))([^\\/:*?""<>|\r\n]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex WindowsSidRegex = new Regex(
            @"\bS-1-5-21-\d+-\d+-\d+(?:-\d+)?\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex EmailRegex = new Regex(
            @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SerialOrUuidKeyValRegex = new Regex(
            @"(?i)(\b(?:serialnumber|serial_number|bios_serial|serial|uuid)\s*[:=]\s*)([""']?)([^""'\r\n\s,;]+)(\2)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly IDiagnosticStorage _storage;
        private readonly Func<DateTime> _clock;
        private readonly string _customLogDirectory;
        private readonly bool _persistExecutionLogsImmediately;
        private readonly int _maxLogEntries;
        private readonly object _syncRoot = new object();
        private readonly List<string> _executionLogs = new List<string>();

        public AutoDiagnosticService()
            : this(new Win32DiagnosticStorage(), null, null, false, DefaultMaxLogEntries)
        {
        }

        public AutoDiagnosticService(
            IDiagnosticStorage storage,
            string customLogDirectory,
            Func<DateTime> clock,
            bool persistExecutionLogsImmediately,
            int maxLogEntries)
        {
            _storage = storage ?? new Win32DiagnosticStorage();
            _customLogDirectory = customLogDirectory ?? "";
            _clock = clock ?? delegate() { return DateTime.Now; };
            _persistExecutionLogsImmediately = persistExecutionLogsImmediately;
            _maxLogEntries = maxLogEntries > 10 ? maxLogEntries : DefaultMaxLogEntries;
        }

        public string GetLogDirectory()
        {
            if (!string.IsNullOrWhiteSpace(_customLogDirectory))
            {
                return _customLogDirectory.Trim();
            }
            return _storage.GetDefaultLogDirectory();
        }

        public static string MaskSensitiveText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";

            string masked = JsonSecretRegex.Replace(raw, "$1[REDACTED]$3");
            masked = QuotedSecretKeyValRegex.Replace(masked, "$1$2[REDACTED]$2");
            masked = UnquotedSecretKeyValRegex.Replace(masked, "$1[REDACTED]");
            masked = BearerTokenRegex.Replace(masked, "$1[REDACTED]");
            masked = NetUseCommandRegex.Replace(masked, "net use [REDACTED]");
            masked = NetUseUserSwitchRegex.Replace(masked, "$1[REDACTED_USER]");
            masked = QuotedAccountKeyValRegex.Replace(masked, "$1$2[REDACTED_USER]$2");
            masked = UnquotedAccountKeyValRegex.Replace(masked, "$1[REDACTED_USER]");
            masked = UserProfilePathRegex.Replace(masked, "$1[USER]");
            masked = WindowsSidRegex.Replace(masked, "S-1-5-21-[REDACTED_SID]");
            masked = EmailRegex.Replace(masked, "[REDACTED_EMAIL]");
            masked = SerialOrUuidKeyValRegex.Replace(masked, "$1$2[REDACTED_ID]$4");
            masked = Regex.Replace(masked, @"(?i)(?:^|(?<=\s))[-/](?:user(?:name)?|pass(?:word)?|pwd|token|credential)\b[^\r\n]*", "[REDACTED]");
            masked = Regex.Replace(masked, @"\b(?:10|192\.168|172\.(?:1[6-9]|2\d|3[01]))(?:\.\d{1,3}){2,3}\b", "[REDACTED_IP]");
            return masked;
        }

        public void LogInfo(string step, string message)
        {
            AppendLog("INFO", step, message);
        }

        public void LogWarning(string step, string message)
        {
            AppendLog("WARN", step, message);
        }

        public void LogError(string step, string message)
        {
            CaptureFailureAndSave(new DiagnosticContext { OperationName = step, ErrorSummary = message });
        }

        public void AppendLog(string level, string step, string message)
        {
            DateTime now = _clock();
            string stamp = now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            string lvl = string.IsNullOrWhiteSpace(level) ? "INFO" : MaskSensitiveText(level.Trim().ToUpperInvariant());
            string stp = string.IsNullOrWhiteSpace(step) ? "GENERAL" : MaskSensitiveText(step.Trim());
            string msg = MaskSensitiveText(message ?? "");
            string formatted = string.Format("[{0}] [{1}] [{2}] {3}", stamp, lvl, stp, msg);

            lock (_syncRoot)
            {
                _executionLogs.Add(formatted);
                while (_executionLogs.Count > _maxLogEntries)
                {
                    _executionLogs.RemoveAt(0);
                }
            }

            if (_persistExecutionLogsImmediately)
            {
                try
                {
                    string logDir = GetLogDirectory();
                    _storage.EnsureDirectory(logDir);
                    string execPath = Path.Combine(logDir, string.Format("AsanSidTool_Exec_{0:yyyyMMdd}.log", now));
                    _storage.AppendTextUtf8(execPath, formatted + "\r\n");
                }
                catch
                {
                }
            }
        }

        public List<string> GetExecutionLogSnapshot()
        {
            lock (_syncRoot)
            {
                return new List<string>(_executionLogs);
            }
        }

        public string BuildMaskedReportText(DiagnosticContext context)
        {
            if (context == null) context = new DiagnosticContext();
            DateTime now = _clock();

            string toolVer = string.IsNullOrWhiteSpace(context.ToolVersion) ? SidToolConstants.ToolVersion : context.ToolVersion.Trim();
            string engVer = string.IsNullOrWhiteSpace(context.EngineVersion) ? BootConstants.EngineVersion : context.EngineVersion.Trim();
            string opName = string.IsNullOrWhiteSpace(context.OperationName) ? "UnknownOperation" : MaskSensitiveText(context.OperationName.Trim());
            string stepCtx = string.IsNullOrWhiteSpace(context.StepContext) ? "-" : MaskSensitiveText(context.StepContext.Trim());
            string compName = string.IsNullOrWhiteSpace(context.ComputerName)
                ? "[PC]"
                : MaskSensitiveText(context.ComputerName.Trim());
            string osSum = string.IsNullOrWhiteSpace(context.OsSummary) ? Environment.OSVersion.VersionString : MaskSensitiveText(context.OsSummary.Trim());
            string venMod = string.IsNullOrWhiteSpace(context.VendorModel) ? "-" : MaskSensitiveText(context.VendorModel.Trim());
            string bootMd = string.IsNullOrWhiteSpace(context.BootMode) ? "-" : MaskSensitiveText(context.BootMode.Trim());
            string errSum = !string.IsNullOrWhiteSpace(context.ErrorSummary)
                ? MaskSensitiveText(context.ErrorSummary.Trim())
                : (context.Exception != null ? MaskSensitiveText(context.Exception.Message) : "-");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("==================================================================");
            sb.AppendLine(" [Asan SID Change Auxiliary Tool - Masked Diagnostic Report]");
            sb.AppendLine("==================================================================");
            sb.AppendLine("Timestamp    : " + now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture));
            sb.AppendLine("Tool Version : v" + toolVer + " (OneClick Core v" + engVer + ")");
            sb.AppendLine("Computer     : " + compName);
            sb.AppendLine("OS Summary   : " + osSum);
            sb.AppendLine("System Model : " + venMod);
            sb.AppendLine("Boot Mode    : " + bootMd);
            sb.AppendLine("Operation    : " + opName);
            sb.AppendLine("Step Context : " + stepCtx);
            sb.AppendLine("Error Summary: " + errSum);

            if (context.Exception != null)
            {
                sb.AppendLine("");
                sb.AppendLine("--- [Exception Details (Masked)] ---");
                sb.AppendLine("Type   : " + context.Exception.GetType().FullName);
                sb.AppendLine("Message: " + MaskSensitiveText(context.Exception.Message ?? ""));
                if (!string.IsNullOrWhiteSpace(context.Exception.StackTrace))
                {
                    sb.AppendLine("Stack  :");
                    sb.AppendLine(MaskSensitiveText(context.Exception.StackTrace));
                }
                if (context.Exception.InnerException != null)
                {
                    sb.AppendLine("Inner  : " + context.Exception.InnerException.GetType().FullName + " - " +
                                  MaskSensitiveText(context.Exception.InnerException.Message ?? ""));
                }
            }

            if (!string.IsNullOrWhiteSpace(context.ExtraDetails))
            {
                sb.AppendLine("");
                sb.AppendLine("--- [Diagnostic Context (Masked)] ---");
                sb.AppendLine(MaskSensitiveText(context.ExtraDetails.TrimEnd()));
            }

            List<string> logs = GetExecutionLogSnapshot();
            sb.AppendLine("");
            sb.AppendLine("--- [Execution Log History (" + logs.Count + " lines)] ---");
            if (logs.Count == 0)
            {
                sb.AppendLine("(no execution log entries)");
            }
            else
            {
                for (int i = 0; i < logs.Count; i++)
                {
                    sb.AppendLine(MaskSensitiveText(logs[i]));
                }
            }

            sb.AppendLine("==================================================================");
            return MaskSensitiveText(sb.ToString());
        }

        public DiagnosticReportSaveResult CaptureExceptionAndSave(string operationName, Exception exception, string stepContext, string extraDetails)
        {
            DiagnosticContext ctx = new DiagnosticContext();
            ctx.OperationName = operationName ?? "UnhandledException";
            ctx.StepContext = stepContext ?? "";
            ctx.ErrorSummary = exception != null ? exception.Message : "Unknown failure";
            ctx.Exception = exception;
            ctx.ExtraDetails = extraDetails ?? "";
            return CaptureFailureAndSave(ctx);
        }

        public DiagnosticReportSaveResult CaptureFailureAndSave(DiagnosticContext context)
        {
            if (context == null) context = new DiagnosticContext();

            string errMsg = !string.IsNullOrWhiteSpace(context.ErrorSummary)
                ? context.ErrorSummary
                : (context.Exception != null ? context.Exception.Message : "Failure");
            AppendLog("ERROR", string.IsNullOrWhiteSpace(context.OperationName) ? "DIAG" : context.OperationName, errMsg);

            var result = SaveReport(context);
            var handler = FailureSaved;
            if (handler != null) handler(result);
            return result;
        }

        public DiagnosticReportSaveResult SaveReport(DiagnosticContext context)
        {
            DateTime now = _clock();
            string maskedReport = BuildMaskedReportText(context);
            DiagnosticReportSaveResult res = new DiagnosticReportSaveResult();
            res.MaskedReportText = maskedReport;

            try
            {
                string logDir = GetLogDirectory();
                res.LogDirectory = logDir;
                _storage.EnsureDirectory(logDir);

                string execLogFile = Path.Combine(logDir, string.Format("AsanSidTool_Exec_{0:yyyyMMdd}.log", now));
                string reportFile = Path.Combine(logDir, string.Format("AsanSidTool_Diag_{0:yyyyMMdd_HHmmss_fff}.txt", now));

                List<string> logs = GetExecutionLogSnapshot();
                StringBuilder execPayload = new StringBuilder();
                execPayload.AppendLine(string.Format("--- Session Flush ({0:yyyy-MM-dd HH:mm:ss.fff}) ---", now));
                for (int i = 0; i < logs.Count; i++)
                {
                    execPayload.AppendLine(MaskSensitiveText(logs[i]));
                }

                if (!_persistExecutionLogsImmediately)
                {
                    _storage.AppendTextUtf8(execLogFile, execPayload.ToString());
                }
                _storage.WriteAllTextUtf8(reportFile, maskedReport);

                res.ExecutionLogPath = execLogFile;
                res.ReportFilePath = reportFile;
                res.Success = true;
            }
            catch (Exception saveEx)
            {
                res.Success = false;
                res.SaveError = MaskSensitiveText(saveEx.Message);
            }

            return res;
        }
    }
}
