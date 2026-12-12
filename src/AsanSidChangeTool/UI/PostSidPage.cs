using System;
using System.Threading.Tasks;
using System.Windows.Forms;
using AsanSidChangeTool.Models;

namespace AsanSidChangeTool.UI
{
    internal sealed class PostSidPage
    {
        internal readonly Control View;
        readonly MainForm host;
        readonly Label role = LayoutKit.Note("프린터 확인 중", true);
        readonly Label service = LayoutKit.Note("Spooler 확인 중");
        readonly ListBox printers = LayoutKit.List(195);
        readonly Button reset;
        int generation;

        internal PostSidPage(MainForm form)
        {
            host = form;
            role.BackColor = System.Drawing.Color.Honeydew;
            reset = LayoutKit.Button("프린터 스풀러 초기화 실행", Reset, true);
            View = LayoutKit.Stack(LayoutKit.Row(role, service), LayoutKit.Note("설치 및 공유 프린터", true),
                printers, LayoutKit.Note("대기 중인 모든 인쇄 작업을 지웁니다. 프린터와 드라이버, 공유 설정은 유지됩니다."), reset);
        }

        async void Reset(object sender, EventArgs args)
        {
            await host.RunConfirmed("공유 프린터를 포함한 모든 대기열을 비우고 Spooler를 다시 시작할까요?",
                host.Ops.Reset, Refresh);
        }

        internal async void Refresh()
        {
            int request = ++generation;
            role.Text = "프린터 확인 중";
            service.Text = "Spooler 확인 중";
            printers.Items.Clear();
            try
            {
                var result = await Task.Run(() => host.Ops.Printers.GetStatus());
                if (host.IsDisposed || request != generation) return;
                Bind(result);
                if (result.PrinterQueryError) host.Failure("프린터 조회", new InvalidOperationException("설치 목록 확인 실패"));
            }
            catch (Exception ex)
            {
                if (!host.IsDisposed && request == generation)
                {
                    role.Text = "역할 확인 불가";
                    service.Text = "Spooler 조회 실패";
                    host.Failure("사후 점검", ex);
                }
            }
        }

        internal void Bind(PostSidStatusReport result)
        {
            role.Text = result.PrinterQueryError ? "역할 확인 불가" :
                result.Role == PcPrinterRoles.Host ? "공유 프린터 호스트 PC" :
                result.Role == PcPrinterRoles.Client ? "클라이언트 PC" : "역할 확인 불가";
            service.Text = "Spooler  ·  " + result.SpoolerStatus + "  /  " + result.SpoolerStartMode +
                "   ·   대기 파일 " + result.QueueTotalCount + "건";
            host.Summary = role.Text + " · " + service.Text;
            printers.Items.Clear();
            foreach (var p in result.Printers)
                printers.Items.Add((p.Shared ? "[공유]  " + p.ShareName : "[설치]") + "    " + p.Name + "    " + p.DriverName);
            if (printers.Items.Count == 0) printers.Items.Add(result.PrinterQueryError ? "목록 조회 실패" : "설치된 프린터 없음");
        }
    }
}
