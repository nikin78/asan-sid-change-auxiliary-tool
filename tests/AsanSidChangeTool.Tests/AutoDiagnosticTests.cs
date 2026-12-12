using System;
using System.Collections.Generic;
using System.Linq;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;

namespace AsanSidChangeTool.Tests
{
    internal sealed class InMemoryDiagnosticStorage : IDiagnosticStorage
    {
        public string DefaultDirectory = @"C:\Users\TestUser\AppData\Local\AsanSidChangeTool\Logs";
        public HashSet<string> Directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> WrittenFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> AppendedFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string GetDefaultLogDirectory()
        {
            return DefaultDirectory;
        }

        public void EnsureDirectory(string directoryPath)
        {
            Directories.Add(directoryPath);
        }

        public void WriteAllTextUtf8(string filePath, string content)
        {
            WrittenFiles[filePath] = content ?? "";
        }

        public void AppendTextUtf8(string filePath, string content)
        {
            string prev;
            if (!AppendedFiles.TryGetValue(filePath, out prev)) prev = "";
            AppendedFiles[filePath] = prev + (content ?? "");
        }
    }

    public sealed class AutoDiagnosticTests
    {
        [Fact]
        public void MaskSensitiveText_RedactsCredentials_Accounts_UserPaths_Sids_Emails_AndSerials()
        {
            string raw = string.Join("\r\n", new string[]
            {
                @"JSON: {""password"": ""fake-value-001"", ""api_key"": ""dummy-api-key""}",
                @"Escaped: {\""secret\"":\""TopSecretValue\""}",
                @"ConnStr: Server=db01;User Id=mock-admin;Password=SuperSecret1!;",
                @"Auth: Authorization: Bearer example-token.payload.sig",
                @"NetUse1: net use \\192.0.2.1\share MySharePass99 /user:EXAMPLE\mock-user-a",
                @"NetUse2: net use Z: /user:EXAMPLE\mock-user-b PassWord777",
                @"ProfilePath: Failed reading C:\Users\mock-profile\AppData\Local\AsanSidChangeTool\config.json",
                @"PublicPath: Staged via C:\Users\Public\Documents\stage.tmp",
                @"MachineSid: S-1-5-21-" + "111-222-333-1001 and S-1-5-21-" + "111-222-333",
                @"Contact: mock@example.invalid | SerialNumber=CND3456ABC | UUID: 12345678-ABCD-EF00-1111-222233334444",
                @"SafeTech: Disk 1 Partition 1 GPT_EFI EFI_OLD Spooler ExitCode=0x80070005"
            });

            string masked = AutoDiagnosticService.MaskSensitiveText(raw);

            Assert.DoesNotContain("fake-value-001", masked, "JSON password redacted");
            Assert.DoesNotContain("dummy-api-key", masked, "JSON api_key redacted");
            Assert.DoesNotContain("TopSecretValue", masked, "Escaped JSON secret redacted");
            Assert.DoesNotContain("mock-admin", masked, "Connection string User Id redacted");
            Assert.DoesNotContain("SuperSecret1!", masked, "Connection string Password redacted");
            Assert.DoesNotContain("example-token", masked, "Bearer JWT redacted");
            Assert.DoesNotContain("MySharePass99", masked, "net use password redacted");
            Assert.DoesNotContain("mock-user-a", masked, "net use /user account redacted");
            Assert.DoesNotContain("mock-user-b", masked, "reverse net use /user account redacted");
            Assert.DoesNotContain("PassWord777", masked, "reverse net use password redacted");
            Assert.DoesNotContain("mock-profile", masked, "User profile folder name redacted");
            Assert.Contains(@"C:\Users\[USER]\AppData\Local", masked, "User profile path replaced with [USER]");
            Assert.Contains(@"C:\Users\Public\Documents\stage.tmp", masked, "Public profile path preserved");
            Assert.DoesNotContain("111-222-333", masked, "Windows SID authority sub-IDs redacted");
            Assert.Contains("S-1-5-21-[REDACTED_SID]", masked, "Windows SID replaced with S-1-5-21-[REDACTED_SID]");
            Assert.DoesNotContain("mock@example.invalid", masked, "Email redacted");
            Assert.DoesNotContain("CND3456ABC", masked, "SerialNumber redacted");
            Assert.DoesNotContain("12345678-ABCD-EF00-1111-222233334444", masked, "UUID redacted");

            // Technical diagnostic tokens must remain intact for troubleshooting
            Assert.Contains("Disk 1 Partition 1 GPT_EFI EFI_OLD Spooler ExitCode=0x80070005", masked, "Technical tokens preserved");
        }

        [Fact]
        public void QuotedArgumentsAndJson_AreRedactedInBothAutomaticOutputs()
        {
            var store = new InMemoryDiagnosticStorage();
            var service = new AutoDiagnosticService(store, null, null, false, 50);
            service.LogError("MOCK", string.Join("\r\n", new[] {
                @"net use Z: ""\\example.invalid\test folder"" ""fake pass A"" /user:""TEST\fake account""",
                @"net.exe use \\example.invalid\path /user:'fake account' 'fake pass B'",
                @"user=""fake login"" password='fake pass C' credential=""fake credential""",
                @"{""username"":""fake user"", ""token"":""fake token""}",
                @"-Credential ""fake domain"" -Password ""fake value""",
                "응답 없음 " + "10." + "0.0.1"
            }));
            foreach (string content in new[] { store.WrittenFiles.Values.Single(), store.AppendedFiles.Values.Single() })
            {
                Assert.DoesNotContain("fake", content, "자격증명 마스킹");
                Assert.Contains("[REDACTED_IP]", content, "내부 주소 마스킹");
            }
        }

        [Fact]
        public void Storage_RejectsOriginalFolderAndNetworkDestination()
        {
            Assert.False(Win32DiagnosticStorage.IsSafeDestination(@"C:\App\Logs", @"C:\APP\"), "원본 경로 하위 차단");
            Assert.False(Win32DiagnosticStorage.IsSafeDestination(@"C:\App", @"C:\App\"), "원본 폴더 쓰기 차단");
            Assert.False(Win32DiagnosticStorage.IsSafeDestination(@"\\example.invalid\share", @"C:\App\"), "공유 폴더 차단");
            Assert.True(Win32DiagnosticStorage.IsSafeDestination(@"C:\Local\Logs", @"C:\App\"), "별도 로그 폴더");
        }

        [Fact]
        public void Win32DiagnosticStorage_ResolvesUnderLocalAppDataAsanSidChangeToolLogs()
        {
            Win32DiagnosticStorage winStore = new Win32DiagnosticStorage();
            string resolved = winStore.GetDefaultLogDirectory();
            Assert.Contains(@"AsanSidChangeTool\Logs", resolved, "Default log path ends with AsanSidChangeTool\\Logs");
        }

        [Fact]
        public void CaptureFailureAndSave_AutoSavesMaskedReportAndExecLog_ForOneClickCopyAndSave()
        {
            InMemoryDiagnosticStorage store = new InMemoryDiagnosticStorage();
            DateTime fixedNow = new DateTime(2026, 12, 11, 22, 50, 15, 320);
            AutoDiagnosticService svc = new AutoDiagnosticService(
                store,
                null,
                delegate() { return fixedNow; },
                false,
                50);

            svc.LogInfo("STEP1", @"Scanning Disk 1 for user C:\Users\mock-operator\Desktop with SID S-1-5-21-" + "444-555-666-500");

            InvalidOperationException boom = new InvalidOperationException(
                @"Failed mounting share with net use \\192.0.2.2\pe SecretPw! /user:EXAMPLE\mock-tech (token=abc123xyz)");

            DiagnosticContext ctx = new DiagnosticContext
            {
                OperationName = "SidUsbBootAdapterService.ExecuteSelectedUsbBoot",
                StepContext = "STEP 2 WinPE RAMDISK Staging",
                ComputerName = "TEST-MACHINE",
                OsSummary = "Windows 11 24H2",
                VendorModel = "HP Elite Tower 800 G9 (H2)",
                BootMode = "UEFI",
                Exception = boom,
                ExtraDetails = "SerialNumber=5CG4123XYZ; account=mock-operator"
            };

            DiagnosticReportSaveResult res = svc.CaptureFailureAndSave(ctx);

            Assert.True(res.Success, "Report and execution log saved cleanly");
            Assert.Contains(@"AsanSidChangeTool\Logs", res.LogDirectory, "Saved under AsanSidChangeTool\\Logs");
            Assert.Contains("AsanSidTool_Diag_20261211_225015_320.txt", res.ReportFilePath, "Timestamped diagnostic report filename");
            Assert.Contains("AsanSidTool_Exec_20261211.log", res.ExecutionLogPath, "Daily execution log filename");
            Assert.Equal(1, store.WrittenFiles.Count, "1 report file written");
            Assert.Equal(1, store.AppendedFiles.Count, "1 execution log file appended");

            string reportText = res.MaskedReportText;
            Assert.Contains("[Asan SID Change Auxiliary Tool - Masked Diagnostic Report]", reportText, "Report header generated");
            Assert.Contains("v" + SidToolConstants.ToolVersion + " (OneClick Core v2.0.0)", reportText, "Tool and OneClick Core versions recorded");
            Assert.DoesNotContain("mock-operator", reportText, "Username redacted everywhere in report");
            Assert.DoesNotContain("SecretPw!", reportText, "Password redacted in exception section");
            Assert.DoesNotContain("mock-tech", reportText, "Domain account redacted in exception section");
            Assert.DoesNotContain("abc123xyz", reportText, "Token redacted in exception section");
            Assert.DoesNotContain("444-555-666", reportText, "SID redacted in execution log history");
            Assert.DoesNotContain("5CG4123XYZ", reportText, "SerialNumber redacted in extra details");

            string persistedExecLog = store.AppendedFiles.Values.First();
            Assert.DoesNotContain("mock-operator", persistedExecLog, "Persisted execution log is also masked");
            Assert.DoesNotContain("SecretPw!", persistedExecLog, "Persisted execution log masks exception password");
        }

        [Fact]
        public void SingleWinExeAssembly_TargetsNet48_EmbedsOneClickCoreV2_AndHasZeroExternalDllReferences()
        {
            System.Reflection.Assembly appAsm = typeof(BootloaderConflictService).Assembly;
            System.Reflection.Assembly coreAsm = typeof(OneClickUsbBoot.Core.Services.OneClickBootFacade).Assembly;

            // OneClickUsbBoot.Core must be compiled directly into AsanSidChangeTool.exe (same Assembly!)
            Assert.Equal(appAsm.FullName, coreAsm.FullName, "OneClickUsbBoot.Core is compiled directly inside AsanSidChangeTool.exe");
            Assert.Equal("2.0.0", OneClickUsbBoot.Core.Models.BootConstants.EngineVersion, "Embedded OneClick EngineVersion is 2.0.0");
            Assert.Equal("2.0", OneClickUsbBoot.Core.Models.BootConstants.ApiVersion, "Embedded OneClick ApiVersion is 2.0");

            object[] tfmAttrs = appAsm.GetCustomAttributes(typeof(System.Runtime.Versioning.TargetFrameworkAttribute), false);
            Assert.Equal(1, tfmAttrs.Length, "TargetFrameworkAttribute present");
            System.Runtime.Versioning.TargetFrameworkAttribute tfm = (System.Runtime.Versioning.TargetFrameworkAttribute)tfmAttrs[0];
            Assert.Equal(".NETFramework,Version=v4.8", tfm.FrameworkName, "Targets .NET Framework 4.8");

            HashSet<string> allowedBclRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "mscorlib",
                "System",
                "System.Core",
                "System.Drawing",
                "System.Management",
                "System.ServiceProcess",
                "System.Web.Extensions",
                "System.Windows.Forms"
            };

            System.Reflection.AssemblyName[] refs = appAsm.GetReferencedAssemblies();
            for (int i = 0; i < refs.Length; i++)
            {
                System.Reflection.AssemblyName rn = refs[i];
                Assert.True(allowedBclRefs.Contains(rn.Name), "Reference '" + rn.Name + "' must be a built-in .NET Framework 4.8 BCL assembly");
                byte[] pkt = rn.GetPublicKeyToken();
                Assert.True(pkt != null && pkt.Length > 0, "Reference '" + rn.Name + "' must have a signed BCL public key token");
            }
        }
    }
}
