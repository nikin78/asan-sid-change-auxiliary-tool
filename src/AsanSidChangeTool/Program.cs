using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using AsanSidChangeTool.UI;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var startup = Stopwatch.StartNew();
            Func<string, bool> has = flag => Array.Exists(args, a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            if (has("--version") || has("-v"))
            {
                Console.WriteLine("AsanSidChangeTool v" + SidToolConstants.ToolVersion + " (OneClickUsbBoot.Core v" + BootConstants.EngineVersion + ")");
                return 0;
            }
            bool smoke = has("--smoke-exit");
            bool recovery = has("--winpe-recovery") || string.Equals(
                (Environment.GetEnvironmentVariable("SystemDrive") ?? "").TrimEnd('\\'), "X:", StringComparison.OrdinalIgnoreCase);
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) {
                new AutoDiagnosticService().CaptureExceptionAndSave("전역 예외", e.ExceptionObject as Exception, "", "");
            };
            if (!has("--cli"))
            {
                bool shown = false;
                try { return RunGui(recovery, smoke, () => {
                    shown = true;
                    if (smoke) Console.WriteLine("GUI shown: {0} ms", startup.ElapsedMilliseconds);
                }); }
                catch (Exception ex)
                {
                    new AutoDiagnosticService().CaptureExceptionAndSave("WinForms", ex, "", "");
                    if (shown || smoke) return 1;
                }
            }
            return smoke ? 1 : ConsoleFallback.Run(recovery);
        }

        // WinForms가 없는 PE에서도 콘솔 진입점은 별도로 JIT 컴파일한다.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunGui(bool recovery, bool smoke, Action shown)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            var ops = new Operations(new AutoDiagnosticService());
            using (ToolForm form = recovery ? (ToolForm)new WinPeRecoveryForm(ops) : new MainForm(ops))
            {
                bool initialized = false;
                Exception startupFailure = null;
                form.Smoke = smoke;
                form.Shown += delegate {
                    initialized = true;
                    shown();
                    if (smoke) form.Close();
                };
                Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e) {
                    if (!initialized)
                    {
                        startupFailure = e.Exception;
                        form.Close();
                        return;
                    }
                    form.Failure("화면 오류", e.Exception);
                    if (smoke) { Environment.ExitCode = 1; form.Close(); }
                };
                Application.Run(form);
                if (startupFailure != null) throw new InvalidOperationException("화면 초기화 실패", startupFailure);
                return initialized ? Environment.ExitCode : 1;
            }
        }
    }
}
