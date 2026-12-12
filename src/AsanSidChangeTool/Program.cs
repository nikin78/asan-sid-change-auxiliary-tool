using System;
using AsanSidChangeTool.Services;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = (args[i] ?? "").Trim();
                    if (string.Equals(a, "--version", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a, "-v", StringComparison.OrdinalIgnoreCase))
                    {
                        Console.WriteLine("AsanSidChangeTool v3.0.0 (OneClickUsbBoot.Core v" + BootConstants.EngineVersion + ")");
                        return 0;
                    }
                }
            }

            // 2-1단계 시작 처리만 연결한다. 버전 조회 시에는 실행하지 않는다.
            try
            {
                new SidUsbBootAdapterService().EnsureStartupRamdiskCleanupOnce();
                return 0;
            }
            catch (Exception ex)
            {
                new AutoDiagnosticService().CaptureExceptionAndSave("STARTUP", ex, "", "");
                return 1;
            }
        }
    }
}
