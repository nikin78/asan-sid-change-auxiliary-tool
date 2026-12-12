using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using AsanSidChangeTool.Models;

namespace AsanSidChangeTool.UI
{
    internal sealed class WinPeRecoveryForm : ToolForm
    {
        internal readonly ListBox Disks = LayoutKit.List(205);
        internal readonly ComboBox Windows = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        internal readonly Button Toggle, Repair;
        readonly Label warning = LayoutKit.Note("내장 디스크 확인 중", true);
        InternalBootloaderReport report;
        bool loading;

        internal WinPeRecoveryForm(Operations ops) : base(ops, "WinPE 비상 복구")
        {
            Badge.Text = "WinPE  /  비상 복구";
            Toggle = LayoutKit.Button("선택 디스크 부트로더 복구/전환", Execute, true);
            Repair = LayoutKit.Button("bcdboot로 EFI 부팅 파일 복구", Execute);
            Disks.SelectedIndexChanged += delegate { UpdateActions(); };
            Windows.SelectedIndexChanged += delegate { UpdateActions(); };
            var actions = LayoutKit.Row(Toggle, Repair);
            RouteTips(actions, c => "실제 WinPE에서 보호되지 않은 대상과 복구할 Windows를 확인하세요.");
            Body.Controls.Add(LayoutKit.Stack(warning, LayoutKit.Note("내장 디스크   ·   EFI / EFI_OLD / MBR", true),
                Disks, LayoutKit.Note("bcdboot 복구 원본 Windows   ·   선택한 내장 EFI 파티션에 기록합니다."), Windows, actions));
            UpdateActions();
            ResumeLayout(true);
        }

        protected override async void Reload()
        {
            if (loading) return;
            loading = true;
            Bind(null, new List<string>());
            try
            {
                var result = await Task.Run(() => Ops.Disks.ScanInternalBootloaders());
                var paths = await Task.Run(() => Ops.Disks.FindRecoverableWindowsDirectories(result));
                if (!IsDisposed) Bind(result, paths);
            }
            catch (Exception ex) { if (!IsDisposed) { warning.Text = "조회 실패 · 작업 잠금"; Failure("복구 점검", ex); } }
            finally { loading = false; }
        }

        internal void Bind(InternalBootloaderReport result, List<string> paths)
        {
            Disks.Items.Clear();
            Windows.Items.Clear();
            report = result;
            warning.Text = result == null ? "내장 디스크 확인 중" :
                result.IsWinPE ? "USB와 X: 매체는 보호됩니다. 대상 디스크와 파티션을 확인하세요." :
                "미리 보기 · 실제 WinPE에서만 복구할 수 있습니다.";
            if (result != null)
                foreach (var d in result.Items) Disks.Items.Add(Operations.DiskText(d) + "   ·   파티션 " + d.TargetPart);
            foreach (var path in paths) Windows.Items.Add(path);
            Summary = warning.Text + " · 디스크 " + Disks.Items.Count;
            UpdateActions();
        }

        BootloaderDiskItem Selected
        {
            get { return Disks.SelectedIndex < 0 ? null : report.Items[Disks.SelectedIndex]; }
        }

        void UpdateActions()
        {
            bool enabled = report != null && report.IsWinPE;
            Toggle.Enabled = enabled && Operations.Eligible(Selected, false);
            Repair.Enabled = enabled && Windows.SelectedIndex >= 0 && Operations.Eligible(Selected, true);
        }

        async void Execute(object sender, EventArgs args)
        {
            var d = Selected;
            string source = sender == Repair ? Windows.SelectedItem as string : null;
            string change = source != null ? source + "에서 EFI 부팅 파일을 다시 쓸까요?" :
                d.State == BootloaderStates.Disabled ? "백업 부트로더를 복원할까요?" : "활성 부트로더를 비활성화할까요?";
            await RunConfirmed(Disks.SelectedItem + "\n" + change, () => Ops.Recover(d, source), Reload);
        }
    }
}
