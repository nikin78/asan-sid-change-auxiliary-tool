using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using AsanSidChangeTool.Models;

namespace AsanSidChangeTool.UI
{
    internal sealed class PreSidPage
    {
        internal readonly Control View;
        internal readonly ListBox Media = LayoutKit.List(90);
        internal readonly CheckBox Ram = new CheckBox { AutoSize = true, Padding = new Padding(5) };
        internal readonly Button Restart, Advanced, Firmware, Clean, Ignore;
        internal readonly Label Banner = LayoutKit.Note("내장 디스크 확인 중", true);
        readonly MainForm host;
        readonly ListBox disks = LayoutKit.List(75);
        readonly Label hint = LayoutKit.Note("USB 확인 중");
        internal readonly TextBox risk = new TextBox { Width = 95, MaxLength = 6 };
        readonly Control bypass;
        readonly Button scan;
        InternalBootloaderReport report;
        SidPreSidStep2ViewModel model;
        string approved;
        bool loading;

        internal PreSidPage(MainForm form)
        {
            host = form;
            Clean = LayoutKit.Button("잔존 부트로더 정리 (EFI → EFI_OLD)", CleanClick, true);
            Ignore = LayoutKit.Button("위험 확인", delegate { approved = risk.Text; UpdateGate(); });
            risk.TextChanged += delegate { approved = ""; UpdateGate(); };
            bypass = LayoutKit.Row(LayoutKit.Note("부팅 실패 위험을 감수하려면 IGNORE 입력"), risk, Ignore);
            scan = LayoutKit.Button("USB 다시 찾기", delegate { Refresh(); });
            Restart = LayoutKit.Button("선택한 USB로 재부팅", BootClick, true);
            Advanced = LayoutKit.Button("고급 부팅", BootClick);
            Firmware = LayoutKit.Button("BIOS 셋업 이동", BootClick);
            Media.SelectedIndexChanged += delegate { SelectMedia(); };
            Ram.CheckedChanged += delegate { UpdateGate(); };
            var actions = LayoutKit.Row(Restart, scan, Advanced, Firmware);
            var options = LayoutKit.Row(Ram);
            var cleanup = LayoutKit.Row(Clean);
            host.RouteTips(options, c => Selected != null && Selected.IsVentoy ?
                "Ventoy는 RAMDISK를 지원하지 않습니다." : "sources\\boot.wim이 있는 표준 WinPE가 필요합니다.");
            host.RouteTips(actions, c => Operations.Locked(report, approved) ? "STEP 1 확인을 먼저 완료하세요." :
                "USB와 부팅 방식을 확인하세요. BIOS 셋업은 UEFI에서 사용할 수 있습니다.");
            host.RouteTips(cleanup, c => "자동 정리가 가능한 보조 디스크만 변경할 수 있습니다.");
            View = LayoutKit.Stack(LayoutKit.Row(LayoutKit.Note("STEP 1    내장 디스크 점검", true), Banner),
                disks, cleanup, bypass, LayoutKit.Note("STEP 2    WinPE / Ventoy USB 선택", true),
                Media, options, hint, actions);
            SelectMedia();
        }

        SidUsbCandidateViewModel Selected
        {
            get { return model == null || Media.SelectedIndex < 0 ? null : model.UsbCandidates[Media.SelectedIndex]; }
        }

        internal async void Refresh()
        {
            if (loading || host.Smoke) return;
            loading = true;
            scan.Enabled = false;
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
                if (!host.IsDisposed) BindMedia(snapshot);
            }
            catch (Exception ex)
            {
                if (host.IsDisposed) return;
                hint.Text = "점검 실패 · F5로 다시 시도하세요.";
                if (report == null) host.Badge.Text = "점검 실패";
                host.Failure("사전 점검", ex);
            }
            finally
            {
                loading = false;
                if (!host.IsDisposed)
                {
                    scan.Enabled = true;
                    UpdateGate();
                    if (report == null) Banner.Text = "디스크 확인 실패 · 자동 작업 잠금";
                }
            }
        }

        internal void BindReport(InternalBootloaderReport value)
        {
            report = value;
            approved = "";
            risk.Clear();
            disks.Items.Clear();
            if (value != null)
                foreach (var d in value.Items) disks.Items.Add(Operations.DiskText(d));
            UpdateGate();
        }

        internal void BindMedia(SidPreSidStep2ViewModel value)
        {
            Media.Items.Clear();
            model = value;
            if (value != null)
            {
                host.Badge.Text = "[" + value.Bios.BootModeText + "]   BIOS " + value.Bios.BiosVersion;
                host.Computer.Text = Environment.MachineName + "  ·  " + value.Bios.OsSummary;
                foreach (var u in value.UsbCandidates) Media.Items.Add(Operations.UsbText(u));
                if (Media.Items.Count > 0) Media.SelectedIndex = Math.Max(0, value.RecommendedCandidateIndex);
                host.Summary = host.Badge.Text + " · " + Banner.Text + " · USB " + Media.Items.Count;
            }
            SelectMedia();
        }

        void SelectMedia()
        {
            var u = Selected;
            Ram.Enabled = Operations.CanRam(u);
            bool recommend = Ram.Enabled && (!u.CanUefiDirectBoot || !model.Bios.IsUefi ||
                model.Bios.FastBootWarn || model.Bios.IsSecureBootActiveOrConflict);
            Ram.Text = "BIOS 제한 우회: C: RAMDISK 고속 부팅 사용" + (recommend ? "   [권장]" : "");
            Ram.Checked = recommend;
            hint.Text = model == null ? "USB 확인 중" : u == null ? "부팅 USB를 연결하고 다시 찾기를 누르세요." :
                u.StatusText + "   ·   부팅 메뉴 " + model.Bios.BootMenuKey + "   /   BIOS " + model.Bios.BiosSetupKey;
            UpdateGate();
        }

        void UpdateGate()
        {
            bool locked = Operations.Locked(report, approved);
            bool valid = !Operations.Locked(report, "IGNORE");
            Banner.Text = report == null ? "내장 디스크 확인 중" :
                report.SplitBoot ? "경고  ·  Split-Boot 감지! Windows와 시스템 디스크를 수동 확인하세요." :
                !valid ? "부팅 위치 확인 불가 · 수동 확인 필요" :
                !report.HasBlockingRisk ? "충돌 없음 · STEP 2 진행 가능" :
                "충돌 " + report.ConflictItems.Count + "건 · " + (locked ? "정리 또는 위험 확인 필요" : "위험 확인 완료");
            Banner.BackColor = report == null ? Color.WhiteSmoke : locked ? Color.MistyRose : Color.Honeydew;
            Banner.ForeColor = report == null ? LayoutKit.Teal : locked ? Color.DarkRed : Color.DarkGreen;
            Clean.Enabled = !loading && valid && report.CanAutoRemediate;
            bypass.Visible = valid && report.HasBlockingRisk;
            Ignore.Enabled = risk.Text == "IGNORE" && locked;
            bool ready = !loading && !locked && model != null;
            Restart.Enabled = ready && Selected != null && (Ram.Checked ? Operations.CanRam(Selected) : Selected.CanUefiDirectBoot);
            Advanced.Enabled = ready;
            Firmware.Enabled = ready && model.Bios.IsUefi;
        }

        async void CleanClick(object sender, EventArgs args)
        {
            var current = report;
            string targets = string.Join(Environment.NewLine, current.ActionableConflictItems.Select(Operations.DiskText));
            await host.RunConfirmed(targets + "\nEFI 또는 MBR 부팅 파일을 _OLD로 변경하고 대상 MBR을 비활성화할까요?",
                () => host.Ops.Clean(current), Refresh);
        }

        async void BootClick(object sender, EventArgs args)
        {
            var usb = sender == Restart ? Selected : null;
            bool ram = Ram.Checked;
            bool firmware = sender == Firmware;
            var current = report;
            var riskCode = approved;
            string target = usb == null ? ((Button)sender).Text :
                Operations.UsbText(usb) + (ram ? "\nC: RAMDISK에 복사" : "\nUEFI 직접 부팅");
            await host.RunConfirmed(target + "\n저장하지 않은 작업이 사라질 수 있습니다. 지금 재부팅할까요?",
                () => host.Ops.Boot(current, riskCode, usb, ram, firmware), Refresh);
        }
    }
}
