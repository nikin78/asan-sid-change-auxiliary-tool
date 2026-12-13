using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using AsanSidChangeTool.UI;
using OneClickUsbBoot.Core.Models;

namespace AsanSidChangeTool.Tests
{
    public static class GuiTests
    {
        static GuiTests()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
        }

        static MainForm ShowMain()
        {
            var form = new MainForm(new Operations(new AutoDiagnosticService())) { Smoke = true };
            form.Show();
            Application.DoEvents();
            form.Pre.BindMedia(new SidPreSidStep2ViewModel {
                Bios = new SidBiosDiagnosticViewModel { IsUefi = true, FastBootWarn = true, BootModeText = "UEFI",
                    SecureBootState = "Off", SecureBootSummaryText = "꺼짐", UsbBootState = "Enabled",
                    DisplayVendor = "HP", BiosSetupKey = "F10", BootMenuKey = "F9", BiosVersion = "1.0", OsSummary = "Windows 11" },
                UsbCandidates = {
                    new SidUsbCandidateViewModel { DiskNumber = 2, CanWinPeRamdiskBoot = true, MediaProfileLabel = "WinPE",
                        DisplayLabel = "WinPE USB", Model = "USB SSD", DriveSummary = "E:", HasNvramMatch = true,
                        MatchTier = 1, StatusText = "부팅 준비 완료", StatusSemanticKind = "OK", CanUefiDirectBoot = true },
                    new SidUsbCandidateViewModel { DiskNumber = 3, IsVentoy = true, DisplayLabel = "Ventoy USB", MediaProfileLabel = "Ventoy", CanUefiDirectBoot = true }
                }
            });
            return form;
        }

        static InternalBootloaderReport Report(bool conflict)
        {
            var report = new InternalBootloaderReport { Inventory = new DiskInventory(), BootDisk = 0, SysDisk = 0,
                CanAutoRemediate = conflict, HasBlockingRisk = conflict };
            report.Items.Add(new BootloaderDiskItem { DiskNumber = 0, Model = "System NVMe", SizeGB = 476.9,
                IsProtected = true, TargetPart = 1, BootType = BootloaderTypes.GptEfi, PartitionStyle = "GPT",
                GuiStatusText = "현재 Windows 보호됨", GuiSemanticKind = "OK" });
            if (conflict)
            {
                var disk = new BootloaderDiskItem { DiskNumber = 1, Model = "HDD", SizeGB = 931.5, TargetPart = 1,
                    State = BootloaderStates.Active, BootType = BootloaderTypes.GptEfi, PartitionStyle = "GPT",
                    GuiStatusText = "충돌 위험 · 잔존 EFI", GuiSemanticKind = "Error" };
                report.Items.Add(disk);
                report.ConflictItems.Add(disk);
                report.ActionableConflictItems.Add(disk);
            }
            return report;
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
        public static void ClassicDevicesAndPrintersLaunchRequest()
        {
            var requests = new List<System.Diagnostics.ProcessStartInfo>();
            var ops = new Operations(new AutoDiagnosticService(new InMemoryDiagnosticStorage(), null, null, false, 50), requests.Add);
            ops.OpenDevicesAndPrinters();
            Assert.Equal(1, requests.Count, "첫 요청이 성공하면 추가 실행 없음");
            var target = requests[0].FileName;
            Assert.Equal(@"shell:::{26EE0668-A00A-44D7-9371-BEB064C98683}\0\\::{A8A91A66-3A7D-4424-8D24-04E180695C7A}",
                target, "첫 번째 CLSID 셸 URI");
            Assert.False(target.Contains("\0"), "실제 널 문자 없음");
            Assert.True(target.Contains(@"\0\\::"), "경로 구분 문자열 보존");
            Assert.True(requests[0].UseShellExecute, "Windows Shell 실행");
            Assert.Equal("", requests[0].Arguments, "빈 인자");
        }

        [Fact]
        public static void ClassicDevicesAndPrintersFallsBackOnLaunchFailure()
        {
            var requests = new List<System.Diagnostics.ProcessStartInfo>();
            var log = new AutoDiagnosticService(new InMemoryDiagnosticStorage(), null, null, false, 50);
            var ops = new Operations(log, request => {
                requests.Add(request);
                if (requests.Count == 1) throw new System.ComponentModel.Win32Exception(2);
            });
            ops.OpenDevicesAndPrinters();
            Assert.Equal(2, requests.Count, "첫 요청 예외 후 한 번 재시도");
            var fallback = requests[1];
            Assert.Equal(@"shell:::{A8A91A66-3A7D-4424-8D24-04E180695C7A}", fallback.FileName, "폴백 CLSID 셸 URI");
            Assert.False(fallback.FileName.Contains("\0"), "폴백에 실제 널 문자 없음");
            Assert.True(fallback.UseShellExecute, "폴백도 Windows Shell 실행");
            Assert.Equal("", fallback.Arguments, "폴백도 빈 인자");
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
                bool lockedBeforeConfirm = false;
                form.BeginInvoke(new Action(delegate {
                    var dialog = form.OwnedForms.Single();
                    var code = (TextBox)dialog.Controls.Find("RiskCode", true).Single();
                    var confirm = (Button)dialog.AcceptButton;
                    code.Text = "ignore";
                    bool blocked = !confirm.Enabled;
                    code.Text = "IGNORE";
                    lockedBeforeConfirm = blocked && confirm.Enabled && !p.Restart.Enabled;
                    if (confirm.Enabled) confirm.PerformClick();
                    else dialog.Close();
                }));
                p.Ignore.PerformClick();
                Assert.True(lockedBeforeConfirm, "명시 확인 전 잠금");
                Assert.True(p.Restart.Enabled, "위험 확인");
                var split = Report(true);
                split.SplitBoot = true;
                split.SysDisk = 1;
                p.BindReport(split);
                Assert.True(form.WarningBar.Visible && !p.Toggle.Enabled, "분리 부팅 경고 및 개별 전환 차단");
                Assert.False(p.Clean.Enabled || p.Restart.Enabled || p.Ignore.Enabled, "분리 부팅 보호");
                p.BindReport(Report(false));
                Assert.True(p.Restart.Enabled && p.Ram.Checked && p.Ram.Enabled, "FastBoot 권장");
                p.Ram.Checked = false;
                Assert.True(p.Restart.Enabled && !p.Ram.Checked, "UEFI 직접");
                p.Ram.Checked = true;
                p.Media.CurrentCell = p.Media.Rows[1].Cells[0];
                Assert.False(p.Ram.Checked || p.Ram.Enabled, "Ventoy 보호");
            }
        }

        // Control.Scale은 포인트 단위 글꼴을 확대하지 않으므로 테스트에서도 같은 배율을 적용한다.
        static void ScaleFont(Control parent, float factor)
        {
            if (parent is Label || parent is Button || parent is CheckBox || parent is ComboBox)
            {
                var font = new Font(parent.Font.FontFamily, parent.Font.Size * factor, parent.Font.Style);
                parent.Font = font;
                parent.Disposed += delegate { font.Dispose(); };
            }
            foreach (Control c in parent.Controls) ScaleFont(c, factor);
        }

        static void CheckLayout(Control parent)
        {
            var children = parent.Controls.Cast<Control>().Where(c => c.Visible && !(c is ScrollBar)).ToArray();
            if (parent is FlowLayoutPanel || parent is Panel && !(parent is TabPage))
            {
                for (int i = 0; i < children.Length; i++)
                    for (int j = 0; j < i; j++)
                        Assert.False(children[i].Bounds.IntersectsWith(children[j].Bounds),
                            "컨트롤 겹침 " + children[i].Text + children[i].Bounds + " / " + children[j].Text + children[j].Bounds);
            }
            foreach (Control c in parent.Controls)
            {
                if (!c.Visible) continue;
                if (c is Button || c is CheckBox || c is Label)
                {
                    // 고정 크기 플랫 버튼은 기본 버튼 여백 대신 실제 텍스트와 양쪽 테두리를 측정한다.
                    var preferred = c is AsanButton
                        ? TextRenderer.MeasureText(c.Text, c.Font) + new Size(2, 2)
                        : c.GetPreferredSize(Size.Empty);
                    Assert.True(c.Width >= preferred.Width && c.Height >= preferred.Height,
                        c.Text + " 크기 " + c.Size + " 필요 " + preferred);
                    Assert.True(c.Right <= parent.ClientSize.Width && c.Bottom <= parent.ClientSize.Height,
                        c.Text + " 경계 " + c.Bounds + " 부모 " + parent.ClientSize);
                }
                CheckLayout(c);
            }
        }

        static void CheckCountdown(string command, DialogResult expected)
        {
            int calls = 0;
            bool focused = false;
            var bios = new SidBiosDiagnosticViewModel();
            using (var host = new MainForm(new Operations(new AutoDiagnosticService())))
            using (var dialog = new RebootCountdownDialog(null, false, false, bios, command == "timer" ? 10 : 1000))
            {
                dialog.Opacity = 0;
                dialog.Shown += delegate {
                    focused = dialog.ActiveControl == dialog.CancelButton;
                    if (command == "timer") return;
                    dialog.BeginInvoke(new Action(delegate {
                        if (command == "close") dialog.Close();
                        else if (command == "now") dialog.RestartNow.PerformClick();
                        else if (command == "cancel") dialog.CancelButton.PerformClick();
                        else
                        {
                            var key = typeof(Form).GetMethod("ProcessDialogKey",
                                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                            key.Invoke(dialog, new object[] { Keys.Escape });
                        }
                    }));
                };
                var work = host.RunConfirmed(() => dialog.ShowDialog() == DialogResult.OK,
                    () => { calls++; return "모의 재시동"; }, delegate { });
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while (!work.IsCompleted && watch.ElapsedMilliseconds < 3000) Application.DoEvents();
                Assert.True(work.IsCompleted && !work.IsFaulted, "실행 경로 완료");
                Assert.True(focused, "취소 기본 포커스");
                Assert.Equal(expected, dialog.DialogResult, command);
                Assert.Equal(expected == DialogResult.Cancel ? 0 : 1, calls, "재부팅 게이트웨이 " + command);
            }
        }

        [Fact]
        public static void CountdownCancellationBlocksReboot()
        {
            foreach (var command in new[] { "cancel", "escape", "close" }) CheckCountdown(command, DialogResult.Cancel);
        }

        [Fact]
        public static void CountdownApprovalAndTimeoutRunOnce()
        {
            CheckCountdown("now", DialogResult.OK);
            CheckCountdown("timer", DialogResult.OK);
        }

        [Fact]
        public static void CountdownLayoutAtMultipleScales()
        {
            foreach (float scale in new[] { 1f, 1.25f, 1.5f })
            using (var dialog = new RebootCountdownDialog(null, false, true,
                new SidBiosDiagnosticViewModel { DisplayVendor = "HP", BiosSetupKey = "F10", BootMenuKey = "F9" }))
            {
                dialog.Opacity = 0;
                dialog.Show();
                Application.DoEvents();
                dialog.Scale(new SizeF(scale, scale));
                ScaleFont(dialog, scale);
                CheckLayout(dialog);
                dialog.Close();
            }
        }

        [Fact]
        public static void CountdownDescribesEachDestination()
        {
            var bios = new SidBiosDiagnosticViewModel { DisplayVendor = "HP", BiosSetupKey = "F10", BootMenuKey = "F9" };
            var usb = new SidUsbCandidateViewModel { DisplayLabel = "Test USB", DiskNumber = 2 };
            using (var advanced = new RebootCountdownDialog(null, false, false, bios))
            using (var setup = new RebootCountdownDialog(null, false, true, bios))
            using (var direct = new RebootCountdownDialog(usb, false, false, bios))
            using (var ram = new RebootCountdownDialog(usb, true, false, bios))
            {
                Assert.Contains("[장치 사용]", advanced.Description, "고급 부팅");
                Assert.Contains("BIOS 설정 F10", setup.Description, "BIOS 진입 키");
                Assert.Contains("부팅 메뉴 F9", setup.Description, "부팅 메뉴 키");
                Assert.Contains("Test USB", direct.Description, "대상 이름");
                Assert.Contains("UEFI 직접 부팅", direct.Description, "직접 부팅");
                Assert.Contains("C: 임시 복사 RAMDISK", ram.Description, "우회 부팅");
            }
        }

        [Fact]
        public static void PrinterStatusShowsChangesAndTime()
        {
            var old = new PostSidStatusReport { SpoolerStatus = "Stopped", QueueTotalCount = 3 };
            var current = new PostSidStatusReport { SpoolerStatus = "Running" };
            var time = new DateTime(2026, 12, 13, 14, 22, 5);
            string summary = PostSidPage.StatusSummary(old, current, time);
            Assert.Contains("14:22:05", summary, "완료 시각");
            Assert.Contains("스풀러 중지 → 실행 중", summary, "서비스 전환");
            Assert.Contains("대기열 3건 → 0건", summary, "잔여 작업 변화");
            Assert.Contains("정상", summary, "정상 판정");
            Assert.DoesNotContain("→", PostSidPage.StatusSummary(current, current, time), "변화 없음");
            current.QueueQueryError = true;
            Assert.Contains("대기열 조회 실패", PostSidPage.StatusSummary(null, current, time), "조회 오류");
        }

        [Fact]
        public static void RamHelpExplainsTemporaryFiles()
        {
            using (var form = ShowMain())
            {
                string message = "";
                form.BeginInvoke(new Action(delegate {
                    var popup = form.OwnedForms.Single();
                    message = popup.Controls.OfType<Label>().Single().Text;
                    popup.Close();
                }));
                form.Pre.RamHelp.PerformClick();
                Assert.Contains("Legacy", message, "사용 조건");
                Assert.Contains(@"C:\_OneClickPE_Tmp", message, "임시 복사 위치");
                Assert.Contains("다시 열면", message, "정리 시점");
                Assert.Contains("Ventoy 미지원", message, "제약");
            }
        }

        [Fact]
        public static void CompactShellAndLogDrawer()
        {
            using (var form = ShowMain())
            {
                var page = form.Pre;
                page.BindReport(Report(false));
                Assert.Equal("USB 부팅 우회 (WinPE를 C:에 임시 복사해 실행)", page.Ram.Text, "우회 옵션");
                Assert.True(page.RamHelp.Visible && page.RamHelp.Text == "?" && page.RamHint.Visible, "도움말과 권장 옵션 힌트");
                page.Ram.Checked = false;
                Assert.False(page.RamHint.Visible, "해제 시 힌트 숨김");
                page.Ram.Checked = true;
                Assert.True(page.RamHint.Visible, "선택 시 힌트 표시");
                int workspace = form.Body.Height;
                page.Fold.PerformClick();
                Assert.True(!page.Disks.Visible && page.Media.Visible, "1단계 접기");
                page.Fold.PerformClick();
                Assert.True(page.Disks.Visible, "1단계 펼치기");
                form.Notify("모의 점검 완료");
                form.LogButton.PerformClick();
                Assert.Equal(workspace - form.Pixels(76), form.Body.Height, "로그 펼침 높이");
                var split = Report(true);
                split.SplitBoot = true;
                split.SysDisk = 1;
                page.BindReport(split);
                form.Size = form.MinimumSize;
                Application.DoEvents();
                CheckLayout(form);
                Assert.True(page.Media.Height >= page.Media.ColumnHeadersHeight + page.Media.RowTemplate.Height, "최소 크기 USB 행");
                var tab = form.Tabs.SelectedTab;
                Assert.True(page.View.Bottom <= tab.ClientSize.Height || tab.VerticalScroll.Visible, "최소 크기에서 동작 버튼 접근");
                tab.ScrollControlIntoView(page.Restart);
                var button = tab.RectangleToClient(page.Restart.RectangleToScreen(page.Restart.ClientRectangle));
                Assert.True(tab.ClientRectangle.Contains(button), "최소 크기에서 재부팅 버튼 표시 " + button);
                form.LogButton.PerformClick();
                page.BindReport(Report(false));
                Assert.False(form.WarningBar.Visible, "위험 해소 후 경고 숨김");
                page.BindMedia(new SidPreSidStep2ViewModel());
                Assert.True(!page.Restart.Enabled && !page.Ram.Enabled && !page.Ram.Checked, "빈 USB 목록 안내 행 실행 차단");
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
                Assert.Equal(2, form.Tabs.TabCount, "번호 탭");
                Assert.Equal(TabDrawMode.OwnerDrawFixed, form.Tabs.DrawMode, "탭 그리기");
                Assert.Equal(6, form.Pre.Disks.ColumnCount, "내장 디스크 열");
                Assert.Equal(2, form.Pre.Disks.RowCount, "내장 디스크 행");
                Assert.Equal(5, form.Pre.Media.ColumnCount, "USB 열");
                Assert.Equal(2, form.Pre.Media.RowCount, "USB 행");
                Assert.True(form.Pre.Ram.Visible && form.Pre.Ram.Checked, "RAMDISK 옵션");
                Assert.True(form.Pre.Toggle.Enabled && !string.IsNullOrEmpty(form.Pre.Restart.DisabledReason), "전환 및 잠금 안내");
                Assert.Equal(AsanTheme.DangerRedTint, form.Pre.Disks.Rows[1].Cells[5].Style.BackColor, "충돌 배지");
                form.Scale(new SizeF(scale, scale));
                ScaleFont(form, scale);
                Assert.Equal((int)Math.Round(34 * scale), form.Pre.Disks.ColumnHeadersHeight, "DPI별 표 헤더");
                Assert.Equal((int)Math.Round(32 * scale), form.Pre.Media.Rows[0].Height, "DPI별 USB 행");
                Assert.True(form.Pre.Media.Height >= form.Pre.Media.ColumnHeadersHeight + form.Pre.Media.RowTemplate.Height,
                    "USB 목록 표시 공간");
                CheckLayout(form);
                form.Tabs.SelectedIndex = 1;
                form.Post.Bind(new PostSidStatusReport { SpoolerStatus = "Stopped", QueueTotalCount = 3 });
                form.Post.Bind(new PostSidStatusReport { Role = PcPrinterRoles.Host, SpoolerStatus = "Running",
                    ComputerName = "TEST-PC", SpoolerStartMode = "Auto", GuidanceLevel = "OK",
                    GuidanceTitle = "메인 프린터 PC로 확인되었습니다", GuidanceMessage = "스풀러 초기화를 실행해 주세요.",
                    Printers = { new InstalledPrinterInfo { Name = "Test Printer", Shared = true, ShareName = "Test",
                        PortName = "USB001", DriverName = "Test Driver" } } });
                Assert.Equal(5, form.Post.Printers.ColumnCount, "프린터 열");
                Assert.Equal(1, form.Post.Printers.RowCount, "프린터 행");
                Assert.Equal(4, form.Post.View.GetControlFromPosition(0, 1).Controls.OfType<MetricTile>().Count(), "메트릭 타일");
                CheckLayout(form);
                form.LogButton.PerformClick();
                Assert.True(form.Post.View.Visible && !form.Pre.View.Visible, "사후 작업");
                CheckLayout(form);
                Assert.Equal("장치 및 프린터 열기", form.Post.DevicesAndPrinters.Text, "고전 프린터 버튼");
                Assert.True(form.Post.DevicesAndPrinters.Visible && form.Post.DevicesAndPrinters.Enabled, "기본 활성 상태");
                form.Size = form.MinimumSize;
                CheckLayout(form);
                var postTab = form.Tabs.SelectedTab;
                postTab.ScrollControlIntoView(form.Post.DevicesAndPrinters);
                var button = form.Post.DevicesAndPrinters;
                Assert.True(postTab.ClientRectangle.Contains(postTab.RectangleToClient(button.RectangleToScreen(button.ClientRectangle))),
                    "배율별 최소 크기에서 고전 프린터 버튼 표시 " + scale);
                form.Tabs.SelectedIndex = 0;
                Assert.True(form.Pre.View.Visible && !form.Post.View.Visible, "사전 작업");
                form.Size = form.MinimumSize;
                CheckLayout(form);
                var page = form.Tabs.SelectedTab;
                page.ScrollControlIntoView(form.Pre.Restart);
                Assert.True(page.ClientRectangle.Contains(page.RectangleToClient(form.Pre.Restart.RectangleToScreen(
                    form.Pre.Restart.ClientRectangle))), "배율별 최소 크기에서 재부팅 버튼 표시 " + scale);
                pe.Show();
                Application.DoEvents();
                pe.Scale(new SizeF(scale, scale));
                ScaleFont(pe, scale);
                var report = new InternalBootloaderReport { IsWinPE = true, Items = {
                    new BootloaderDiskItem { State = BootloaderStates.Disabled, TargetPart = 1, BootType = BootloaderTypes.GptEfi },
                    new BootloaderDiskItem { IsWinPEMedia = true, TargetPart = 1, State = BootloaderStates.Active }
                }};
                pe.Bind(report, new List<string> { @"W:\Windows" });
                Assert.Equal(6, pe.Disks.ColumnCount, "비상 복구 열");
                Assert.Equal(2, pe.Disks.RowCount, "비상 복구 행");
                pe.Disks.CurrentCell = pe.Disks.Rows[0].Cells[0];
                Assert.True(pe.Toggle.Enabled && !pe.Repair.Enabled, "복구 원본 필수");
                pe.Windows.SelectedIndex = 0;
                Assert.True(pe.Repair.Enabled, "EFI 복구");
                pe.Disks.CurrentCell = pe.Disks.Rows[1].Cells[0];
                Assert.False(pe.Toggle.Enabled || pe.Repair.Enabled, "매체 잠금");
                CheckLayout(pe);
                pe.Size = pe.MinimumSize;
                pe.LogButton.PerformClick();
                Assert.True(pe.Disks.Height >= pe.Disks.ColumnHeadersHeight + pe.Disks.RowTemplate.Height, "로그 확장 후 복구 대상 표시");
                CheckLayout(pe);
            }
        }
    }
}
