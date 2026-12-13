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
    internal sealed class MetricTile : Panel
    {
        readonly Label value = L.Note("-", T.Metric);
        readonly Label sub = L.Note("");

        internal MetricTile(string caption)
        {
            Dock = DockStyle.Fill;
            BorderStyle = BorderStyle.FixedSingle;
            Padding = new Padding(12, 7, 12, 6);
            BackColor = T.CardBg;
            var title = L.Note(caption);
            title.Dock = value.Dock = DockStyle.Top;
            title.Height = 16;
            value.Height = 22;
            Controls.AddRange(new Control[] { sub, value, title });
        }

        internal void Set(string text, string detail, string kind = "OK")
        {
            value.Text = text;
            value.ForeColor = T.Ink(kind);
            sub.Text = detail;
        }
    }

    internal sealed class PostSidPage
    {
        internal readonly TableLayoutPanel View = L.Stack(56, 76, -100, 56);
        internal readonly AsanGrid Printers = new AsanGrid();
        readonly MainForm host;
        readonly GuidanceBanner banner = new GuidanceBanner();
        readonly MetricTile role = new MetricTile("PC 역할");
        readonly MetricTile installed = new MetricTile("설치 프린터");
        readonly MetricTile shared = new MetricTile("공유 프린터");
        readonly MetricTile service = new MetricTile("스풀러 상태");
        readonly AsanButton reset, refresh;
        internal readonly AsanButton DevicesAndPrinters;
        int generation;
        PostSidStatusReport previous;

        internal PostSidPage(MainForm form)
        {
            host = form;
            var tiles = new TableLayoutPanel { ColumnCount = 4, RowCount = 1, Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 6) };
            tiles.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (var tile in new[] { role, installed, shared, service })
            {
                tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
                tile.Margin = new Padding(0, 0, tile == service ? 0 : 6, 0);
                tiles.Controls.Add(tile);
            }
            Printers.Column("Type", "구분", 94, 84);
            Printers.Column("Name", "프린터 이름", 230, 150);
            Printers.Column("Share", "공유 경로", 216, 130);
            Printers.Column("Port", "포트", 114, 90);
            Printers.Column("Driver", "드라이버", 0, 130);
            var heading = L.Note("설치된 프린터 목록", T.Bold);
            heading.Dock = DockStyle.Left;
            heading.Width = 170;
            var header = L.Strip(32, T.CardBg, new Padding(12, 6, 12, 4),
                L.Note("초기화를 실행해도 기존 프린터, 드라이버, 공유 설정은 삭제되지 않습니다.", T.Small, true), heading);
            reset = new AsanButton("프린터 스풀러 초기화", 176, 34, Reset, ButtonKind.Primary);
            refresh = new AsanButton("상태 다시 확인", 116, 34, delegate { Refresh(); });
            host.SetTip(refresh, "스풀러 서비스(실행 중), 밀린 인쇄 대기열(0건), 설치·공유 프린터 목록을 최신 상태로 다시 조회해 정상 복구 여부를 확인합니다.");
            DevicesAndPrinters = new AsanButton("장치 및 프린터 열기", 156, 34, OpenDevicesAndPrinters, ButtonKind.SoftTeal);
            host.SetTip(DevicesAndPrinters, "Windows 설정으로 이동하지 않고 고전 장치 및 프린터(프린터 추가·포트 관리) 창을 바로 엽니다.");
            var actions = L.Card(L.Note("메인 프린터 PC와 클라이언트 PC 각각에서 한 번씩 실행해 주세요.", T.Small, true),
                L.Flow(false, 8, reset, DevicesAndPrinters, refresh));
            actions.Margin = Padding.Empty;
            actions.Padding = new Padding(12, 10, 12, 10);
            View.Controls.Add(banner, 0, 0);
            View.Controls.Add(tiles, 0, 1);
            View.Controls.Add(L.Card(Printers, header), 0, 2);
            View.Controls.Add(actions, 0, 3);
            View.MinimumSize = new Size(0, 306);
            ShowGuide("Info");
        }

        void ShowGuide(string kind)
        {
            banner.Set(kind, "SID 변경 후 공유 프린터가 연결되지 않거나 인쇄가 멈출 때 사용합니다.",
                "① 스풀러 초기화 → ② 필요 시 [장치 및 프린터 열기]로 포트 확인 → ③ [상태 다시 확인]으로 정상 기준(스풀러 '실행 중' · 대기열 '0건') 검증");
        }

        void OpenDevicesAndPrinters(object sender, EventArgs args)
        {
            if (host.Smoke) return;
            try
            {
                host.Ops.OpenDevicesAndPrinters();
                host.Notify("장치 및 프린터 열기 요청을 보냈습니다.");
            }
            catch (Exception ex)
            {
                host.Failure("장치 및 프린터 열기 실패", ex);
            }
        }

        async void Reset(object sender, EventArgs args)
        {
            await host.RunConfirmed("공유 프린터를 포함한 모든 대기열을 비우고 Spooler를 다시 시작할까요?",
                host.Ops.Reset, Refresh);
        }

        internal async void Refresh()
        {
            if (host.Smoke) return;
            int request = ++generation;
            ShowGuide("Info");
            host.Notify("프린터 상태를 확인하고 있습니다.");
            Printers.Rows.Clear();
            foreach (var tile in new[] { role, installed, shared, service }) tile.Set("-", "");
            try
            {
                var result = await Task.Run(() => host.Ops.Printers.GetStatus());
                if (host.IsDisposed || request != generation) return;
                Bind(result);
                if (result.PrinterQueryError) host.Failure("프린터 조회", new InvalidOperationException("설치 목록 확인 실패"));
            }
            catch (Exception ex)
            {
                if (host.IsDisposed || request != generation) return;
                ShowGuide("Error");
                host.Failure("사후 점검", ex);
            }
        }

        internal void Bind(PostSidStatusReport result)
        {
            bool running = result.SpoolerStatus == "Running";
            bool unknown = !running || result.PrinterQueryError;
            bool main = result.Role == PcPrinterRoles.Host;
            string roleName = unknown ? "역할 확인 불가" : main ? "메인 프린터 PC" :
                result.Role == PcPrinterRoles.Client ? "클라이언트 PC" : "역할 확인 불가";
            int shares = result.Printers.Count(p => p.Shared && !p.IsNetwork);
            int network = result.Printers.Count(p => p.IsNetwork);
            role.Set(roleName, unknown ? "프린터 상태 확인 필요" : main ? "공유 프린터 " + shares + "대 호스팅" : "네트워크 프린터 " + network + "대", unknown ? "Warn" : "Info");
            installed.Set(unknown ? "확인 불가" : result.Printers.Count + "대", "인쇄 대기열 " + QueueText(result),
                unknown || result.QueueQueryError || result.QueueTotalCount > 0 ? "Warn" : "OK");
            bool blocked = result.FirewallInboundTotal > 0 && result.FirewallInboundEnabled == 0;
            string sharing = unknown ? "공유 상태 확인 필요" : result.HasPublicProfile ? "공용 네트워크 주의" :
                blocked ? "방화벽 차단 주의" : result.FirewallInboundTotal > 0 ?
                "공유 규칙 " + result.FirewallInboundEnabled + "/" + result.FirewallInboundTotal :
                shares > 0 ? "이 PC에서 공유 중" : "이 PC에서 공유하지 않음";
            shared.Set(unknown ? "확인 불가" : shares + "대", sharing,
                unknown || blocked || result.HasPublicProfile ? "Warn" : "OK");
            string start = result.SpoolerStartMode;
            service.Set(ServiceText(result),
                "시작 유형 " + (start == "Auto" || start == "Automatic" ? "자동 시작" :
                start == "Disabled" ? "사용 안 함" : start == "Manual" ? "수동" : "확인 불가"), running ? "OK" : "Error");
            host.Summary = roleName + " · Spooler " + result.SpoolerStatus + " / " + start + " · 대기 파일 " + QueueText(result);
            Printers.Rows.Clear();
            foreach (var p in result.Printers)
            {
                bool hosted = p.Shared && !p.IsNetwork;
                string share = hosted ? @"\\" + result.ComputerName + @"\" + p.ShareName :
                    p.IsNetwork ? (p.PortName.StartsWith(@"\\", StringComparison.Ordinal) ? p.PortName : p.Name) : "-";
                var row = Printers.AddRow(p, hosted ? "공유 호스트" : p.IsNetwork ? "네트워크" : "로컬",
                    p.Name, share, p.PortName, p.DriverName);
                AsanGrid.Badge(row.Cells[0], hosted ? "OK" : p.IsNetwork ? "Info" : "Neutral");
            }
            if (Printers.Rows.Count == 0)
            {
                var row = Printers.AddRow(null, unknown ? "확인 필요" : "안내",
                    !running ? "스풀러 실행 상태를 확인해 주세요" : result.PrinterQueryError ? "프린터 목록 조회 실패" : "설치된 프린터가 없습니다",
                    "-", "-", unknown ? "프린터 스풀러 초기화를 실행해 주세요." : "-");
                AsanGrid.Badge(row.Cells[0], unknown ? "Warn" : "Info");
            }
            Printers.CurrentCell = null;
            bool warning = StatusIssue(result).Length > 0;
            ShowGuide(unknown ? "Error" : warning ? "Warn" : result.GuidanceLevel);
            host.Notify(StatusSummary(previous, result, DateTime.Now), warning);
            previous = result;
        }

        static string QueueText(PostSidStatusReport report)
        {
            return report.QueueQueryError ? "확인 불가" : report.QueueTotalCount + "건";
        }

        static string ServiceText(PostSidStatusReport report)
        {
            if (report.SpoolerStatus == "Running") return "실행 중";
            return report.SpoolerStatus == "Stopped" ? "중지" : "확인 불가";
        }

        static string StatusIssue(PostSidStatusReport report)
        {
            if (report.SpoolerStatus != "Running") return "스풀러 확인 필요";
            if (report.QueueQueryError) return "대기열 조회 실패";
            if (report.QueueTotalCount > 0) return "인쇄 대기 중";
            if (report.PrinterQueryError) return "목록 조회 실패";
            if (report.RemoteHostChecks.Any(check => !check.Reachable)) return "메인 PC 응답 없음";
            if (report.HasPublicProfile) return "공용 네트워크 주의";
            if (report.FirewallInboundTotal > 0 && report.FirewallInboundEnabled == 0) return "방화벽 확인 필요";
            return "";
        }

        static string Change(PostSidStatusReport previous, PostSidStatusReport current, Func<PostSidStatusReport, string> value)
        {
            string now = value(current);
            if (previous == null) return now;
            string before = value(previous);
            return before == now ? now : before + " → " + now;
        }

        internal static string StatusSummary(PostSidStatusReport previous, PostSidStatusReport current, DateTime time)
        {
            string issue = StatusIssue(current);
            return "상태 확인 완료 (" + time.ToString("HH:mm:ss") + ") · 스풀러 " + Change(previous, current, ServiceText) +
                " · 대기열 " + Change(previous, current, QueueText) + " · 프린터 " +
                Change(previous, current, r => r.PrinterQueryError ? "확인 불가" : r.Printers.Count + "대") +
                " — " + (issue.Length == 0 ? "정상" : issue);
        }
    }
}
