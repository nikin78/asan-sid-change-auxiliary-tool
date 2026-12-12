using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;
using T = AsanSidChangeTool.UI.AsanTheme;
using L = AsanSidChangeTool.UI.LayoutKit;
using AsanSidChangeTool.Models;

namespace AsanSidChangeTool.UI
{
    internal sealed class WinPeRecoveryForm : ToolForm
    {
        internal readonly AsanGrid Disks = AsanGrid.DiskGrid();
        internal readonly ComboBox Windows = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        internal readonly AsanButton Toggle, Repair;
        readonly GuidanceBanner warning = new GuidanceBanner();
        InternalBootloaderReport report;
        bool loading;

        internal WinPeRecoveryForm(Operations ops) : base(ops, "WinPE 비상 복구 모드", true)
        {
            Toggle = new AsanButton("선택 디스크 전환", 138, 34, Execute, ButtonKind.Primary);
            Repair = new AsanButton("EFI 부팅 파일 복구", 160, 34, Execute, ButtonKind.Orange);
            Disks.SelectionChanged += delegate { UpdateActions(); };
            Windows.SelectedIndexChanged += delegate { UpdateActions(); };
            var header = L.Strip(34, T.CardBg, new Padding(12, 4, 12, 4),
                L.Note("내장 디스크   ·   EFI / EFI_OLD / MBR", T.Bold));
            var source = L.Strip(32, T.CardBg, new Padding(0, 4, 0, 0), Windows);
            source.Dock = DockStyle.Bottom;
            var origin = L.Card(L.Note("bcdboot 복구 원본 Windows   ·   선택한 내장 EFI 파티션에 기록합니다.", T.Bold), source);
            origin.Padding = new Padding(12, 4, 12, 4);
            var actions = L.Card(L.Flow(false, 8, Toggle, Repair),
                L.Flow(true, 8, new AsanButton("닫기", 88, 34, delegate { Close(); })));
            actions.Padding = new Padding(12, 9, 12, 9);
            actions.Margin = Padding.Empty;
            var cards = L.Stack(56, -100, 72, 54);
            cards.Controls.Add(warning, 0, 0);
            cards.Controls.Add(L.Card(Disks, header), 0, 1);
            cards.Controls.Add(origin, 0, 2);
            cards.Controls.Add(actions, 0, 3);
            cards.MinimumSize = new System.Drawing.Size(0, 296);
            L.AddScrollable(Body, cards);
            Bind(null, new List<string>());
            ResumeLayout(true);
        }

        protected override async void Reload()
        {
            if (loading || Smoke) return;
            loading = true;
            Bind(null, new List<string>());
            try
            {
                var result = await Task.Run(() => Ops.Disks.ScanInternalBootloaders());
                var paths = await Task.Run(() => Ops.Disks.FindRecoverableWindowsDirectories(result));
                if (!IsDisposed) Bind(result, paths);
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                warning.Set("Error", "조회 실패 · 작업 잠금", "새로고침을 눌러 다시 확인해 주세요.");
                Failure("복구 점검", ex);
            }
            finally { loading = false; }
        }

        internal void Bind(InternalBootloaderReport result, List<string> paths)
        {
            report = result;
            Windows.Items.Clear();
            Disks.BindDisks(result);
            string heading = result == null ? "내장 디스크 확인 중" :
                result.IsWinPE ? "USB와 X: 매체는 보호됩니다" : "미리 보기 · 실제 WinPE에서만 복구할 수 있습니다.";
            warning.Set(result != null && !result.IsWinPE ? "Warn" : "Info", heading,
                "대상 디스크와 파티션을 확인하세요. EFI 복구 시 원본 Windows도 선택해 주세요.");
            foreach (var path in paths) Windows.Items.Add(path);
            Summary = heading + " · 디스크 " + Disks.Rows.Count;
            UpdateActions();
        }

        BootloaderDiskItem Selected { get { return Disks.Selected<BootloaderDiskItem>(); } }

        void UpdateActions()
        {
            bool enabled = report != null && report.IsWinPE;
            Toggle.Allow(enabled && Operations.Eligible(Selected, false), "WinPE에서 보호되지 않은 전환 대상 디스크를 선택하세요.");
            Repair.Allow(enabled && Windows.SelectedIndex >= 0 && Operations.Eligible(Selected, true),
                "WinPE에서 내장 EFI 파티션과 복구할 Windows를 선택하세요.");
        }

        async void Execute(object sender, EventArgs args)
        {
            var d = Selected;
            string source = sender == Repair ? Windows.SelectedItem as string : null;
            string change = source != null ? source + "에서 EFI 부팅 파일을 다시 쓸까요?" :
                d.State == BootloaderStates.Disabled ? "백업 부트로더를 복원할까요?" : "활성 부트로더를 비활성화할까요?";
            await RunConfirmed(Operations.DiskText(d) + " · 파티션 " + d.TargetPart + "\n" + change, () => Ops.Recover(d, source), Reload);
        }
    }
}
