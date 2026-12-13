using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using T = AsanSidChangeTool.UI.AsanTheme;
using L = AsanSidChangeTool.UI.LayoutKit;

namespace AsanSidChangeTool.UI
{
    internal sealed class PreSidPage
    {
        internal readonly TableLayoutPanel View = L.Stack(56, -38, -62);
        internal readonly AsanGrid Disks = AsanGrid.DiskGrid();
        internal readonly AsanGrid Media = new AsanGrid();
        internal readonly CheckBox Ram = new CheckBox { AutoSize = true, Font = T.SmallB, ForeColor = T.AsanDeep };
        internal readonly AsanButton Restart, Advanced, Firmware, Clean, Ignore, Toggle, Fold;
        readonly AsanButton scan, detail;
        readonly MainForm host;
        readonly GuidanceBanner banner = new GuidanceBanner();
        readonly Label diskState = L.Pill("확인 중");
        readonly Label lockedState = L.Pill("1단계 정리 후 활성화", "Error");
        readonly Label secure = L.Pill("보안 부팅 확인 중");
        readonly Label usb = L.Pill("USB 부팅 확인 중");
        readonly Label fast = L.Pill("빠른 부팅 확인 중");
        readonly Label summary = L.Note("연결된 USB 확인 중", T.Small, true);
        readonly Label cue = L.Note("", T.Small, true);
        internal readonly Label RamHint = L.Note("체크됨: 재부팅 시 C: 임시 영역에서 WinPE를 실행합니다 (Windows 복귀 후 자동 정리)");
        internal readonly AsanButton RamHelp;
        readonly Label purpose = L.Note("보조 디스크에 예전 Windows 부팅 파일이 남아 있으면, SID 변경·재부팅 시 엉뚱한 디스크로 부팅될 수 있습니다.");
        InternalBootloaderReport report;
        SidPreSidStep2ViewModel model;
        string approved = "";
        bool loading, folded;

        internal PreSidPage(MainForm form)
        {
            host = form;
            Clean = new AsanButton("잔존 부트로더 정리", 138, 26, CleanClick, ButtonKind.Primary);
            Toggle = new AsanButton("선택 디스크 전환", 116, 26, ToggleClick, ButtonKind.SoftTeal);
            Ignore = new AsanButton("위험 확인 건너뛰기", 126, 26, ConfirmRisk, ButtonKind.SoftOrange);
            Fold = new AsanButton("접기", 56, 26, delegate { folded = !folded; ArrangeCards(); });
            scan = new AsanButton("USB 다시 찾기", 104, 26, delegate { Refresh(); });
            detail = new AsanButton("BIOS 진단 상세", 108, 26, ShowBios);
            Restart = new AsanButton("선택한 USB로 재부팅", 166, 32, BootClick, ButtonKind.Primary);
            Advanced = new AsanButton("고급 부팅으로 이동", 146, 32, BootClick);
            Firmware = new AsanButton("BIOS 설정 열기", 122, 32, BootClick);

            Media.Column("Kind", "구분", 88, 82);
            Media.Column("Match", "일치 수준", 110, 104);
            Media.Column("Name", "USB 또는 부팅 항목 이름", 282, 180);
            Media.Column("Device", "연결 정보", 180, 140);
            Media.Column("Guide", "상태 안내", 0, 150);
            const string recovery = "데이터 삭제·포맷 없이 부트로더 폴더 이름만 변경(EFI → EFI_OLD)하므로 필요 시 언제든 원래대로 복구할 수 있습니다.";
            var help = new AsanButton("?", 26, 26, delegate {
                ShowHelp("잔존 부트로더 정리", recovery + "\r\nMBR 디스크는 부팅 파티션의 활성 표시도 해제합니다.");
            }, ButtonKind.SoftTeal) { AccessibleName = "잔존 부트로더 정리 도움말" };
            host.SetTip(help, recovery);
            purpose.ForeColor = T.InkMuted;
            purpose.Dock = DockStyle.Top;
            purpose.Height = 22;
            purpose.Padding = new Padding(10, 0, 10, 3);
            var first = Header("1단계", "내장 디스크 부트로더 점검", diskState, help, Clean, Toggle, Ignore, Fold);
            var second = Header("2단계", "WinPE USB 선택 및 재부팅", lockedState, scan, detail);
            var pills = L.Flow(false, 6, secure, usb, fast);
            var bios = L.Strip(30, T.RowAltBg, new Padding(10, 4, 10, 2), summary, pills);
            Ram.Text = "USB 부팅 우회 (WinPE를 C:에 임시 복사해 실행)";
            RamHelp = new AsanButton("?", 26, 26, ShowRamHelp, ButtonKind.SoftTeal) { AccessibleName = "USB 부팅 우회 도움말" };
            host.SetTip(RamHelp, "USB 직접 부팅이 막히면 WinPE를 C:에 임시 복사합니다.\r\nC: 여유 공간이 필요하며 Ventoy는 지원하지 않습니다.");
            host.SetTip(Restart, "(PC가 재시동됩니다) WinPE가 열리면 SID 변경 도구를 실행하세요.");
            host.SetTip(Advanced, "(PC가 재시동됩니다) 파란색 메뉴에서 [장치 사용]을 누르고 USB를 선택하세요.");
            host.SetTip(Firmware, "(PC가 재시동됩니다) BIOS에서 USB 부팅 설정을 확인하고 저장 후 종료하세요.");
            var actions = L.Flow(false, 8, Restart, Advanced, Firmware, Ram, RamHelp);
            Ram.Margin = new Padding(8, 6, 0, 0);
            RamHelp.Margin = new Padding(2, 3, 0, 0);
            RamHint.ForeColor = T.AsanDeep;
            RamHint.Visible = false;
            cue.Dock = DockStyle.Right;
            cue.Width = 240;
            var hintBar = L.Strip(24, T.CardBg, new Padding(10, 0, 10, 0), RamHint, cue);
            hintBar.Dock = DockStyle.Bottom;
            var bar = L.Strip(46, T.CardBg, new Padding(10, 7, 10, 7), actions);
            bar.Dock = DockStyle.Bottom;
            var mediaCard = L.Card(Media, hintBar, bar, bios, second);
            mediaCard.Margin = new Padding(3);
            View.Controls.Add(banner, 0, 0);
            View.Controls.Add(L.Card(Disks, purpose, first), 0, 1);
            View.Controls.Add(mediaCard, 0, 2);
            View.MinimumSize = new Size(0, 432);
            Disks.SelectionChanged += delegate { UpdateGate(); };
            Media.SelectionChanged += delegate { SelectMedia(); };
            Ram.CheckedChanged += delegate {
                RamHint.Visible = Ram.Checked;
                hintBar.BackColor = Ram.Checked ? T.InfoTint : T.CardBg;
                UpdateGate();
            };
            BindReport(null);
            BindMedia(null);
        }

        static Panel Header(string step, string heading, Label pill, params Control[] buttons)
        {
            var number = L.Pill(step);
            number.BackColor = T.AsanGreen;
            number.ForeColor = Color.White;
            var title = new Label { AutoSize = true, Text = heading, Font = T.Bold, ForeColor = T.InkPrimary };
            var left = L.Flow(false, 8, number, title, pill);
            title.Margin = new Padding(8, 2, 2, 0);
            left.Padding = new Padding(0, 3, 0, 0);
            var right = L.Flow(true, 6, buttons);
            right.Padding = new Padding(0, 1, 0, 0);
            return L.Strip(36, T.CardBg, new Padding(10, 4, 10, 4), left, right);
        }

        SidUsbCandidateViewModel Selected { get { return Media.Selected<SidUsbCandidateViewModel>(); } }

        internal async void Refresh()
        {
            if (loading || host.Smoke) return;
            loading = true;
            scan.Allow(false, "USB를 확인하고 있습니다.");
            BindReport(null);
            BindMedia(null);
            try
            {
                var result = await Task.Run(() => host.Ops.Disks.ScanInternalBootloaders());
                if (host.IsDisposed) return;
                BindReport(result);
                var snapshot = await Task.Run(() => {
                    var cleanup = host.Ops.Usb.EnsureStartupRamdiskCleanupOnce();
                    if (cleanup != null && cleanup.Errors.Count > 0)
                        throw new InvalidOperationException(string.Join(" ", cleanup.Errors));
                    return host.Ops.Usb.BuildStep2ViewModel(result, "", true);
                });
                if (!host.IsDisposed)
                {
                    BindMedia(snapshot);
                    host.Notify(result.HasBlockingRisk ? "내장 디스크 점검 경고 · 1단계 확인 필요" : "사전 점검 완료", result.HasBlockingRisk);
                }
            }
            catch (Exception ex)
            {
                if (host.IsDisposed) return;
                banner.Set("Error", "사전 점검에 실패했습니다", "F5 키를 눌러 다시 시도해 주세요.");
                host.Failure("사전 점검", ex);
            }
            finally
            {
                loading = false;
                if (!host.IsDisposed)
                {
                    scan.Allow(true, "");
                    UpdateGate();
                }
            }
        }

        internal void BindReport(InternalBootloaderReport value)
        {
            report = value;
            approved = "";
            Disks.BindDisks(value);
            if (value != null)
            {
                var conflict = Disks.Rows.Cast<DataGridViewRow>().FirstOrDefault(row =>
                    value.ActionableConflictItems.Contains(row.Tag as BootloaderDiskItem));
                if (conflict != null) Disks.CurrentCell = conflict.Cells[0];
            }
            ArrangeCards();
            UpdateGate();
            Guide();
        }

        void ArrangeCards()
        {
            bool risk = report != null && report.HasBlockingRisk;
            if (risk) folded = false;
            Fold.Visible = !risk;
            Fold.Text = folded ? "펼치기" : "접기";
            Disks.Visible = purpose.Visible = !folded;
            View.RowStyles[1] = folded ? new RowStyle(SizeType.Absolute, host.Pixels(44)) :
                new RowStyle(SizeType.Percent, risk ? 42 : 38);
            View.RowStyles[2] = new RowStyle(SizeType.Percent, folded ? 100 : risk ? 58 : 62);
            View.PerformLayout();
        }

        internal void BindMedia(SidPreSidStep2ViewModel value)
        {
            model = value;
            Media.Rows.Clear();
            detail.Allow(value != null, "BIOS 진단이 끝난 후 확인할 수 있습니다.");
            if (value == null)
            {
                summary.Text = "연결된 USB 확인 중";
                cue.Text = "";
                L.SetPill(secure, "보안 부팅 확인 중", "Neutral");
                L.SetPill(usb, "USB 부팅 확인 중", "Neutral");
                L.SetPill(fast, "빠른 부팅 확인 중", "Neutral");
            }
            else
            {
                BindBios(value.Bios);
                foreach (var u in value.UsbCandidates)
                {
                    if (u.IsSelfHostUsb) host.MarkUsbSource();
                    string match = u.HasNvramMatch ? (u.MatchTier == 1 || u.MatchTier == 2 ? "정확 일치" : u.MatchTierLabel) :
                        u.IsEfiReady ? "EFI 확인" : Operations.CanRam(u) ? "WIM 확인" : "미확인";
                    string name = u.MatchedEntry != null && !string.IsNullOrEmpty(u.MatchedEntry.Description)
                        ? u.MatchedEntry.Description : u.DisplayLabel;
                    string kind = u.IsSelfHostUsb ? "실행 USB" : u.IsVentoy ? "Ventoy" :
                        u.CanUefiDirectBoot || Operations.CanRam(u) ? "부팅 대상" : u.MediaProfileLabel;
                    var row = Media.AddRow(u, kind, match,
                        name, "Disk " + u.DiskNumber + "  " + u.DriveSummary, u.StatusText);
                    AsanGrid.Badge(row.Cells[0], u.IsVentoy ? "Special" : u.StatusSemanticKind);
                    AsanGrid.Badge(row.Cells[1], match == "미확인" ? "Warn" :
                        u.MatchTier >= 3 ? "Info" : "OK");
                    row.Cells[0].ToolTipText = u.MediaProfileLabel;
                    row.Cells[1].ToolTipText = u.MatchTierLabel;
                    row.Cells[2].ToolTipText = Operations.UsbText(u);
                    row.Cells[4].ToolTipText = u.TooltipText;
                }
                if (Media.Rows.Count == 0)
                {
                    Media.AddRow(null, "안내", "미연결", "연결된 WinPE USB가 없습니다", "-", "USB를 연결한 뒤 다시 찾아 주세요.");
                    summary.Text = "연결된 물리 USB 없음";
                    Media.CurrentCell = null;
                }
                else
                {
                    var first = value.UsbCandidates[0];
                    summary.Text = "연결된 USB: " + first.Model + " " + first.SizeGB +
                        (first.IsReadOnly ? " (읽기 전용)" : "") + (Media.Rows.Count > 1 ? " 외 " + (Media.Rows.Count - 1) + "대" : "");
                    Media.CurrentCell = Media.Rows[Math.Max(0, value.RecommendedCandidateIndex)].Cells[0];
                }
                host.Summary = value.Bios.BootModeText + " · BIOS " + value.Bios.BiosVersion +
                    " · " + diskState.Text + " · USB " + value.UsbCandidates.Count;
            }
            SelectMedia();
            Guide();
        }

        void BindBios(SidBiosDiagnosticViewModel bios)
        {
            host.Computer.Text = string.Join("  ·  ", new[] { Environment.MachineName, bios.ModelName,
                bios.OsSummary, bios.BootModeText + " 부팅", "BIOS " + bios.BiosVersion }.Where(x => !string.IsNullOrWhiteSpace(x)));
            L.SetPill(secure, "보안 부팅 " + bios.SecureBootSummaryText,
                bios.SecureBootState == "Off" ? "OK" : bios.SecureBootState == "Conflict" ? "Error" : "Warn");
            bool allowed = bios.UsbBootState == "Enabled";
            L.SetPill(usb, bios.IsConfirmedBlocked ? "USB 부팅 차단됨" : allowed ? "USB 부팅 허용" : "USB 부팅 BIOS 확인",
                bios.IsConfirmedBlocked ? "Error" : allowed ? "OK" : "Warn");
            L.SetPill(fast, bios.FastBootWarn ? "빠른 부팅 주의" :
                string.IsNullOrWhiteSpace(bios.FastBootDetail) ? "빠른 부팅 미확인" : "빠른 부팅 이상 없음",
                bios.FastBootWarn ? "Warn" : "Neutral");
            cue.Text = "BIOS " + bios.BiosSetupKey + " · 부팅 메뉴 " + bios.BootMenuKey;
        }

        void ShowBios(object sender, EventArgs args)
        {
            using (var dialog = new Form { Text = "BIOS 진단 상세", Icon = host.Icon, StartPosition = FormStartPosition.CenterParent,
                Size = new Size(780, 540), AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                BackColor = T.CanvasBg, Padding = new Padding(12) })
            {
                dialog.Controls.Add(new TextBox { Text = model.Bios.CrossCheckReportText,
                    Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Both,
                    Font = T.Mono, WordWrap = false, BackColor = T.LogBg, ForeColor = T.LogFg });
                dialog.ShowDialog(host);
            }
        }

        void ShowRamHelp(object sender, EventArgs args)
        {
            ShowHelp("USB 부팅 우회", "언제 사용하나요?\r\nLegacy PC, Fast Boot, 보안 부팅 등으로 USB 직접 부팅이 막힐 때 사용합니다.\r\n\r\n" +
                "어떻게 동작하나요?\r\nUSB의 boot.wim을 C:\\_OneClickPE_Tmp에 임시 복사하고 재시동 시 WinPE를 실행합니다.\r\n\r\n" +
                "실행 후에는 어떻게 되나요?\r\nWindows로 돌아와 이 도구를 다시 열면 임시 파일과 부팅 항목이 자동 삭제됩니다.\r\nC: 여유 공간 필요 · Ventoy 미지원");
        }

        void ShowHelp(string title, string message)
        {
            using (var dialog = new Form { Text = title, Icon = host.Icon, Font = T.Base, BackColor = T.CardBg,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
                FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false,
                ClientSize = new Size(582, 128 + TextRenderer.MeasureText(message, T.Base, new Size(530, 1000),
                    TextFormatFlags.WordBreak).Height), StartPosition = FormStartPosition.CenterParent })
            {
                var heading = L.Note(title, T.Metric);
                heading.ForeColor = Color.White;
                var close = new AsanButton("닫기", 88, 32, null, ButtonKind.Primary) { DialogResult = DialogResult.Cancel };
                var footer = L.Strip(50, T.MetaBarBg, new Padding(16, 9, 16, 9), L.Flow(true, 0, close));
                footer.Dock = DockStyle.Bottom;
                var body = L.Note(message, T.Base);
                body.Padding = new Padding(18, 0, 18, 0);
                dialog.Controls.AddRange(new Control[] { body, footer, L.Strip(42, T.HeaderBg, new Padding(16, 0, 16, 0), heading) });
                dialog.CancelButton = close;
                if (host.Smoke) { dialog.Opacity = 0; dialog.ShowInTaskbar = false; }
                dialog.ShowDialog(host);
            }
        }

        void SelectMedia()
        {
            var u = Selected;
            Ram.Enabled = model != null && Operations.CanRam(u);
            Ram.Tag = u != null && u.IsVentoy ? "Ventoy는 RAMDISK를 지원하지 않습니다." :
                @"sources\boot.wim이 있는 표준 WinPE가 필요합니다.";
            bool recommend = Ram.Enabled && (!u.CanUefiDirectBoot || !model.Bios.IsUefi ||
                model.Bios.FastBootWarn || model.Bios.IsSecureBootActiveOrConflict);
            Ram.Checked = recommend;
            UpdateGate();
        }

        void Guide()
        {
            if (report == null)
                banner.Set("Info", "내장 디스크를 확인하고 있습니다", "점검이 끝나면 부팅할 USB를 선택해 주세요.");
            else if (approved == "IGNORE")
                banner.Set("Warn", "잔존 부트로더를 정리하지 않고 진행합니다", "부팅 오류가 발생할 수 있습니다. 선택한 디스크와 USB를 다시 확인해 주세요.");
            else if (model != null && model.Step1Locked == Operations.Locked(report, approved) && !string.IsNullOrEmpty(model.GuidanceTitle))
                banner.Set(model.GuidanceLevel, model.GuidanceTitle, model.GuidanceMessage);
            else if (Operations.Locked(report, "IGNORE"))
                banner.Set("Error", "Windows와 부팅 파티션 위치를 확인해 주세요", "안전을 위해 자동 정리와 재부팅을 차단했습니다.");
            else if (report.HasBlockingRisk)
                banner.Set("Error", "먼저 보조 디스크의 잔존 부트로더를 정리해 주세요", "1단계에서 충돌 위험이 표시된 디스크를 확인해 주세요.");
            else if (model == null)
                banner.Set("Info", "부팅 USB를 확인하고 있습니다", "USB와 BIOS 진단이 끝날 때까지 기다려 주세요.");
            else if (Selected == null)
                banner.Set("Info", "WinPE 부팅 USB를 연결해 주세요", "연결 후 USB 다시 찾기를 눌러 주세요.");
            else
                banner.Set("OK", "내장 디스크 점검이 완료되었습니다", "2단계에서 부팅할 USB와 부팅 방식을 확인해 주세요.");
        }

        void UpdateGate()
        {
            bool locked = Operations.Locked(report, approved);
            bool valid = !Operations.Locked(report, "IGNORE");
            bool risk = report != null && report.HasBlockingRisk;
            bool split = report != null && report.SplitBoot;
            host.WarningBar.Visible = split;
            host.Critical.Text = split ? "Split-Boot 감지 · Windows 디스크 " + report.BootDisk +
                "과 시스템 디스크 " + report.SysDisk + "이 서로 달라 자동 작업을 차단했습니다." : "";
            L.SetPill(diskState, report == null ? "확인 중" : !valid ? "수동 확인 필요" :
                !risk ? "이상 없음 · " + report.Items.Count + "대 확인" :
                locked ? "충돌 위험 " + report.ConflictItems.Count + "건 발견" : "위험 확인 완료",
                report == null ? "Neutral" : !valid || (locked && risk) ? "Error" : risk ? "Warn" : "OK");
            lockedState.Visible = locked;
            var disk = Disks.Selected<BootloaderDiskItem>();
            Clean.Allow(!loading && valid && report.CanAutoRemediate,
                !valid ? "Windows와 시스템 디스크 위치를 먼저 확인하세요." : "자동 정리할 수 있는 보조 디스크가 없습니다.");
            Toggle.Allow(!loading && valid && Operations.Eligible(disk, false),
                !valid ? "Windows와 시스템 디스크 위치를 먼저 확인하세요." : "전환 가능한 보조 디스크를 선택하세요.");
            Ignore.Visible = valid && risk && locked;
            Ignore.Allow(!loading && valid && risk && locked, "디스크 점검을 마친 후 위험을 확인해 주세요.");
            bool ready = !loading && !locked && model != null;
            string reason = locked ? "1단계 점검과 위험 확인을 먼저 완료하세요." : "USB와 BIOS 진단을 완료해 주세요.";
            var selected = Selected;
            Restart.Allow(ready && selected != null && (Ram.Checked ? Operations.CanRam(selected) : selected.CanUefiDirectBoot),
                !ready ? reason : "부팅 가능한 USB와 지원되는 부팅 방식을 선택해 주세요.");
            Advanced.Allow(ready, reason);
            Firmware.Allow(ready && model.Bios.IsUefi, ready ? "BIOS 설정은 UEFI에서 열 수 있습니다." : reason);
        }

        void ConfirmRisk(object sender, EventArgs args)
        {
            using (var dialog = new Form { Text = "1단계 위험 확인 후 건너뛰기", Size = new Size(500, 260),
                StartPosition = FormStartPosition.CenterParent, Icon = host.Icon, Font = T.Base,
                AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi, BackColor = T.CardBg,
                FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false })
            {
                var warning = L.Note("잔존 부트로더를 정리하지 않고 진행하면 부팅 오류가 발생할 수 있습니다", T.Bold);
                warning.ForeColor = T.DangerRedDeep;
                var input = new TextBox { Dock = DockStyle.Top, MaxLength = 6, Name = "RiskCode" };
                var ok = new AsanButton("잠금 해제", 104, 32, null, ButtonKind.Danger) { DialogResult = DialogResult.OK };
                var cancel = new AsanButton("취소", 88, 32, null) { DialogResult = DialogResult.Cancel };
                var bar = L.Strip(50, T.MetaBarBg, new Padding(16, 9, 16, 9), L.Flow(true, 8, ok, cancel));
                bar.Dock = DockStyle.Bottom;
                var prompt = L.Note("보조 디스크의 부트로더를 그대로 두고 USB 부팅을 진행합니다.\r\n위험을 확인하셨다면 아래 입력칸에 영문 IGNORE를 입력해 주세요.", T.Base);
                dialog.Controls.AddRange(new Control[] { L.Strip(50, T.CardBg, new Padding(16, 6, 16, 6), input),
                    L.Strip(64, T.CardBg, new Padding(16, 8, 16, 6), prompt),
                    L.Strip(44, T.DangerRedTint, new Padding(16, 4, 16, 4), warning), bar });
                dialog.AcceptButton = ok;
                dialog.CancelButton = cancel;
                ok.Allow(false, "영문 IGNORE를 입력하면 활성화됩니다.");
                input.TextChanged += delegate { ok.Allow(input.Text == "IGNORE", "영문 IGNORE를 입력하면 활성화됩니다."); };
                host.RouteTips(dialog);
                if (host.Smoke) { dialog.Opacity = 0; dialog.ShowInTaskbar = false; }
                if (dialog.ShowDialog(host) != DialogResult.OK || input.Text != "IGNORE") return;
                approved = input.Text;
                host.Notify("1단계 위험 확인 완료 · 잔존 부트로더 유지");
                Guide();
                UpdateGate();
            }
        }

        async void ToggleClick(object sender, EventArgs args)
        {
            var disk = Disks.Selected<BootloaderDiskItem>();
            if (!Operations.Eligible(disk, false) || Operations.Locked(report, "IGNORE")) return;
            string question = disk.State == BootloaderStates.Disabled ?
                "백업 부트로더를 복원할까요? 다시 부팅 충돌이 발생할 수 있습니다." : "선택한 부트로더를 비활성화할까요?";
            await host.RunConfirmed(Operations.DiskText(disk) + "\n" + question, () => {
                var result = host.Ops.Disks.ToggleBootloaderState(disk, true);
                if (!result.Success) throw new InvalidOperationException(result.Message);
                return result.Message + " " + result.Warning;
            }, Refresh);
        }

        async void CleanClick(object sender, EventArgs args)
        {
            var current = report;
            string targets = string.Join(", ", current.ActionableConflictItems.Select(d => "Disk " + d.DiskNumber + " (" + d.Model + ")"));
            var methods = current.ActionableConflictItems.Select(d => d.BootType == BootloaderTypes.MbrActive
                ? "MBR 부팅 파일 이름에 _OLD 추가 및 활성 표시 해제" : "EFI → EFI_OLD").Distinct();
            await host.RunConfirmed("정리 대상  " + targets + "\n" + string.Join(" · ", methods) + " — 데이터 삭제나 포맷 없이 진행할까요?",
                () => host.Ops.Clean(current), Refresh);
        }

        async void BootClick(object sender, EventArgs args)
        {
            var usb = sender == Restart ? Selected : null;
            bool ram = Ram.Checked;
            bool firmware = sender == Firmware;
            var current = report;
            var riskCode = approved;
            if (model == null || Operations.Locked(current, riskCode) || (sender == Restart && usb == null)) return;
            using (var dialog = new RebootCountdownDialog(usb, ram, firmware, model.Bios))
            {
                await host.RunConfirmed(() => dialog.ShowDialog(host) == DialogResult.OK,
                    () => host.Ops.Boot(current, riskCode, usb, ram, firmware), Refresh);
            }
        }
    }
}
