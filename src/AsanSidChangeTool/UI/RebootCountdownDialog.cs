using System;
using System.Drawing;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using L = AsanSidChangeTool.UI.LayoutKit;
using T = AsanSidChangeTool.UI.AsanTheme;

namespace AsanSidChangeTool.UI
{
    internal sealed class RebootCountdownDialog : Form
    {
        const int Seconds = 7;
        readonly Timer timer = new Timer();
        readonly Label countdown = L.Note("", T.Metric);
        readonly ProgressBar progress = new ProgressBar { Maximum = Seconds, Height = 8, Dock = DockStyle.Bottom };
        internal readonly AsanButton RestartNow;
        internal readonly string Description;
        int remaining = Seconds;

        internal RebootCountdownDialog(SidUsbCandidateViewModel usb, bool ram, bool firmware,
            SidBiosDiagnosticViewModel bios, int tickMilliseconds = 1000)
        {
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = T.Base;
            BackColor = T.CardBg;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            Text = "재시동 확인";
            string title;
            if (usb != null)
            {
                title = "선택한 USB로 1회 부팅 재시동";
                string name = string.IsNullOrWhiteSpace(usb.DisplayLabel) ? usb.Model : usb.DisplayLabel;
                Description = "대상 USB  ·  Disk " + usb.DiskNumber + "  " + name +
                    "\r\n부팅 방식  ·  " + (ram ? "C: 임시 복사 RAMDISK" : "UEFI 직접 부팅");
            }
            else if (firmware)
            {
                title = "BIOS(UEFI) 설정 화면으로 재시동";
                Description = "PC를 재시동하여 메인보드 BIOS 설정 화면으로 바로 진입합니다.\r\n" +
                    "USB 부팅·Fast Boot·보안 부팅 설정을 바꿀 때 사용하세요.\r\n" +
                    bios.DisplayVendor + "  BIOS 설정 " + bios.BiosSetupKey + "  /  부팅 메뉴 " + bios.BootMenuKey;
            }
            else
            {
                title = "Windows 고급 부팅 메뉴로 재시동";
                Description = "PC를 재시동하여 파란색 Windows 고급 부팅 메뉴로 이동합니다.\r\n" +
                    "화면이 열리면 [장치 사용]에서 연결된 USB를 선택하세요.";
            }
            var heading = L.Note(title, T.Title);
            heading.ForeColor = Color.White;
            var message = L.Note(Description, T.Base);
            message.Padding = new Padding(20, 0, 20, 0);
            var save = L.Note("작업 중인 문서를 모두 저장했는지 확인하세요.", T.Bold);
            save.ForeColor = T.AsanOrangeText;
            var warning = L.Strip(32, T.AsanOrangeTint, new Padding(20, 0, 20, 0), save);
            warning.Dock = DockStyle.Bottom;
            countdown.ForeColor = T.AsanDeep;
            var clock = L.Strip(60, T.CardBg, new Padding(20, 4, 20, 10), countdown, progress);
            clock.Dock = DockStyle.Bottom;
            var cancel = new AsanButton("취소 (Esc)", 118, 34, delegate { Finish(DialogResult.Cancel); });
            RestartNow = new AsanButton("지금 바로 재시동", 150, 34, delegate { Finish(DialogResult.OK); }, ButtonKind.Orange);
            var footer = L.Strip(58, T.MetaBarBg, new Padding(20, 12, 20, 12), L.Flow(true, 8, cancel, RestartNow));
            footer.Dock = DockStyle.Bottom;
            int height = TextRenderer.MeasureText(Description, T.Base, new Size(490, 1000), TextFormatFlags.WordBreak).Height;
            ClientSize = new Size(550, 232 + Math.Max(60, height));
            Controls.AddRange(new Control[] { message, warning, clock, footer, L.Strip(2, T.AsanOrangeLine, Padding.Empty),
                L.Strip(48, T.HeaderBg, new Padding(20, 0, 20, 0), heading) });
            CancelButton = cancel;
            ActiveControl = cancel;
            timer.Interval = tickMilliseconds;
            timer.Tick += delegate {
                if (--remaining == 0) Finish(DialogResult.OK);
                else DisplayTime();
            };
            DisplayTime();
            Shown += delegate { cancel.Focus(); timer.Start(); };
            FormClosing += delegate { timer.Stop(); };
        }

        void DisplayTime()
        {
            countdown.Text = remaining + "초 후 자동으로 재시동합니다...";
            progress.Value = remaining;
        }

        void Finish(DialogResult result)
        {
            timer.Stop();
            DialogResult = result;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
