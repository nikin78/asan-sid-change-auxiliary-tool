using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using AsanSidChangeTool.UI;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool.Tests
{
    public static class GuiTests
    {
        static MainForm ShowMain()
        {
            var form = new MainForm(new Operations(new AutoDiagnosticService())) { Smoke = true };
            form.Show();
            Application.DoEvents();
            form.Pre.BindMedia(new SidPreSidStep2ViewModel {
                Bios = new SidBiosDiagnosticViewModel { IsUefi = true, FastBootWarn = true, BootModeText = "UEFI" },
                UsbCandidates = {
                    new SidUsbCandidateViewModel { CanWinPeRamdiskBoot = true, MediaProfileLabel = "WinPE", CanUefiDirectBoot = true },
                    new SidUsbCandidateViewModel { IsVentoy = true, MediaProfileLabel = "Ventoy", CanUefiDirectBoot = true }
                }
            });
            return form;
        }

        static InternalBootloaderReport Report(bool conflict)
        {
            return new InternalBootloaderReport { Inventory = new DiskInventory(), BootDisk = 0, SysDisk = 0,
                CanAutoRemediate = conflict, HasBlockingRisk = conflict };
        }

        [Fact]
        public static void ConsoleExitWithoutDeviceAccess()
        {
            var input = System.Console.In;
            try
            {
                foreach (bool pe in new[] { false, true })
                {
                    System.Console.SetIn(new System.IO.StringReader("0\n"));
                    Assert.Equal(0, ConsoleFallback.RunMenu(pe, null), "장치 접근 없이 메뉴 종료");
                }
            }
            finally { System.Console.SetIn(input); }
        }

        [Fact]
        public static void ReportAndFailureNotification()
        {
            var storage = new InMemoryDiagnosticStorage();
            var log = new AutoDiagnosticService(storage, null, null, false, 50);
            DiagnosticReportSaveResult failure = null;
            log.FailureSaved += result => failure = result;
            var manual = log.SaveReport(new DiagnosticContext { OperationName = "수동 진단",
                ExtraDetails = @"C:\Users\mock-profile\Desktop" });
            Assert.True(manual.Success && failure == null && log.GetExecutionLogSnapshot().Count == 0, "수동 진단 분리");
            Assert.DoesNotContain("mock-profile", manual.MaskedReportText, "개인 경로 마스킹");
            log.LogError("TEST", "모의 오류");
            Assert.True(failure != null && failure.Success && storage.AppendedFiles.Count == 1, "상태바 저장 알림");
        }

        [Fact]
        public static void GateAndModes()
        {
            using (var form = ShowMain())
            {
                var p = form.Pre;
                Assert.False(p.Restart.Enabled, "조회 전 잠금");
                p.BindReport(Report(true));
                Assert.True(p.Clean.Enabled && !p.Advanced.Enabled && !p.Firmware.Enabled && !p.Restart.Enabled, "충돌 잠금");
                p.risk.Text = "IGNORE";
                Assert.False(p.Restart.Enabled, "명시 확인 전 잠금");
                p.Ignore.PerformClick();
                Assert.True(p.Restart.Enabled, "위험 확인");
                var split = Report(true);
                split.SplitBoot = true;
                split.SysDisk = 1;
                p.BindReport(split);
                Assert.False(p.Clean.Enabled || p.Restart.Enabled || p.Ignore.Enabled, "분리 부팅 보호");
                p.BindReport(Report(false));
                Assert.True(p.Restart.Enabled && p.Ram.Checked && p.Ram.Enabled, "FastBoot 권장");
                p.Ram.Checked = false;
                Assert.True(p.Restart.Enabled && !p.Ram.Checked, "UEFI 직접");
                p.Ram.Checked = true;
                p.Media.SelectedIndex = 1;
                Assert.False(p.Ram.Checked || p.Ram.Enabled, "Ventoy 보호");
            }
        }

        static void CheckLayout(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (!c.Visible) continue;
                if (c is Button || c is CheckBox || c is Label)
                {
                    var preferred = c.GetPreferredSize(Size.Empty);
                    Assert.True(c.Width >= preferred.Width && c.Height >= preferred.Height,
                        c.Text + " 크기 " + c.Size + " 필요 " + preferred);
                    Assert.True(c.Right <= parent.ClientSize.Width && c.Bottom <= parent.ClientSize.Height,
                        c.Text + " 경계 " + c.Bounds + " 부모 " + parent.ClientSize);
                }
                CheckLayout(c);
            }
        }

        [Fact]
        public static void PagesAndRecoveryAtMultipleScales()
        {
            foreach (float scale in new float[] { 1, 1.25f, 1.5f, 2 })
            using (var form = ShowMain())
            using (var pe = new WinPeRecoveryForm(new Operations(new AutoDiagnosticService())) { Smoke = true })
            {
                form.Pre.BindReport(Report(true));
                form.Scale(new SizeF(scale, scale));
                CheckLayout(form);
                form.After.PerformClick();
                form.Post.Bind(new PostSidStatusReport { Role = PcPrinterRoles.Host, SpoolerStatus = "Running" });
                Assert.True(form.Post.View.Visible && !form.Pre.View.Visible, "사후 작업");
                CheckLayout(form);
                form.Before.PerformClick();
                Assert.True(form.Pre.View.Visible && !form.Post.View.Visible, "사전 작업");
                pe.Show();
                Application.DoEvents();
                pe.Scale(new SizeF(scale, scale));
                var report = new InternalBootloaderReport { IsWinPE = true, Items = {
                    new BootloaderDiskItem { State = BootloaderStates.Disabled, TargetPart = 1, BootType = BootloaderTypes.GptEfi },
                    new BootloaderDiskItem { IsWinPEMedia = true, TargetPart = 1, State = BootloaderStates.Active }
                }};
                pe.Bind(report, new List<string> { @"W:\Windows" });
                pe.Disks.SelectedIndex = 0;
                Assert.True(pe.Toggle.Enabled && !pe.Repair.Enabled, "복구 원본 필수");
                pe.Windows.SelectedIndex = 0;
                Assert.True(pe.Repair.Enabled, "EFI 복구");
                pe.Disks.SelectedIndex = 1;
                Assert.False(pe.Toggle.Enabled || pe.Repair.Enabled, "매체 잠금");
                CheckLayout(pe);
            }
        }
    }
}
