using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;
using T = AsanSidChangeTool.UI.AsanTheme;
using L = AsanSidChangeTool.UI.LayoutKit;

namespace AsanSidChangeTool.UI
{
    internal abstract class ToolForm : Form
    {
        internal readonly Operations Ops;
        internal readonly Panel Body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 8, 12, 8) };
        internal readonly Label Computer = L.Note(Environment.MachineName + "  ·  " + Environment.OSVersion.VersionString);
        internal readonly Label Critical = L.Note("", T.Bold);
        internal readonly Panel WarningBar;
        internal readonly AsanButton LogButton;
        readonly Label status = L.Note("준비 완료", T.SmallB);
        readonly Label badge = L.Pill("로컬 PC 실행");
        readonly Label sid = L.Pill("SID 확인 중");
        readonly TextBox history = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, BackColor = T.LogBg, ForeColor = T.LogFg, Font = T.Mono,
            BorderStyle = BorderStyle.None };
        readonly ToolTip tips = new ToolTip { ShowAlways = true };
        readonly AsanButton open, refresh, copy;
        readonly Panel footer, drawer, header;
        readonly PictureBox logo = new PictureBox { Size = new Size(40, 40), SizeMode = PictureBoxSizeMode.Zoom };
        readonly Icon symbol = T.WindowIcon();
        Control tipTarget;
        string path, machineSid;
        bool writing, expanded;
        internal string Summary = "";
        internal bool Smoke
        {
            get { return smoke; }
            set
            {
                smoke = value;
                ShowInTaskbar = !value;
                Opacity = value ? 0 : 1;
            }
        }
        bool smoke;

        protected ToolForm(Operations ops, string title, bool recovery = false)
        {
            Ops = ops;
            SuspendLayout();
            Text = title + " v" + SidToolConstants.ToolVersion;
            Icon = symbol;
            Font = T.Base;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = T.CanvasBg;
            Size = recovery ? new Size(920, 520) : new Size(1040, 720);
            MinimumSize = recovery ? new Size(840, 480) : new Size(960, 640);

            refresh = new AsanButton("새로고침", 82, 30, delegate { if (!Smoke) Reload(); }, ButtonKind.HeaderUtil);
            var report = new AsanButton("진단 리포트", 96, 30, Report, ButtonKind.HeaderUtil);
            badge.BackColor = T.BadgeOnlineBg;
            badge.ForeColor = Color.White;
            badge.Padding = new Padding(5, 7, 5, 7);
            if (recovery) badge.Text = "WinPE";
            var tools = L.Flow(true, 8, badge, refresh, report);
            tools.Padding = new Padding(0, 4, 0, 0);
            badge.Margin = new Padding(0, 2, 0, 0);
            logo.Image = T.Symbol(40);
            logo.SizeChanged += delegate {
                if (logo.Width < 1) return;
                var old = logo.Image;
                logo.Image = T.Symbol(logo.Width);
                old.Dispose();
            };
            var brand = new Panel { Dock = DockStyle.Fill };
            brand.Controls.AddRange(new Control[] { logo,
                new Label { Text = title, Font = T.Title, Location = new Point(50, 0), AutoSize = true, ForeColor = Color.White },
                new Label { Text = (recovery ? "내장 디스크의 GPT EFI 및 MBR 부트로더를 복구합니다" :
                    "WinPE 부팅 준비와 프린터 복구를 안내합니다") + " · v" + SidToolConstants.ToolVersion,
                    Font = T.Subtitle, Location = new Point(51, 24), AutoSize = true, ForeColor = T.HeaderSubFg } });
            var bar = L.Strip(52, T.HeaderBg, new Padding(16, 6, 16, 4), brand, tools);
            var line = L.Strip(2, T.AsanOrangeLine, Padding.Empty);
            header = L.Strip(recovery ? 54 : 82, T.HeaderBg, Padding.Empty);
            if (!recovery)
            {
                copy = new AsanButton("SID 복사", 68, 22, CopySid);
                copy.Allow(false, "Machine SID를 확인한 후 복사할 수 있습니다.");
                sid.Font = T.Small;
                sid.Padding = new Padding(0, 3, 8, 0);
                header.Controls.Add(L.Strip(28, T.MetaBarBg, new Padding(16, 3, 16, 2),
                    Computer, L.Flow(true, 6, sid, copy)));
            }
            header.Controls.AddRange(new Control[] { line, bar });

            Critical.ForeColor = Color.White;
            WarningBar = L.Strip(36, T.DangerRed, new Padding(16, 5, 16, 4), Critical,
                L.Flow(true, 0, new AsanButton("진단 상세 보기", 104, 26, Report)));
            WarningBar.Visible = false;

            open = new AsanButton("로그 위치 열기", 100, 26, delegate {
                try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
                catch (Exception ex) { Failure("로그 열기", ex); }
            }) { Visible = false };
            LogButton = new AsanButton("상세 로그 보기", 108, 26, delegate { ExpandLog(!expanded); });
            status.ForeColor = T.AsanDeep;
            var strip = L.Strip(37, T.CardBg, new Padding(16, 5, 16, 5), status,
                L.Flow(true, 8, open, new AsanButton("진단 리포트", 96, 26, Report), LogButton));
            drawer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 16, 6), Visible = false };
            var console = L.Card(history);
            console.BackColor = T.LogBg;
            console.Padding = new Padding(10, 5, 8, 5);
            drawer.Controls.Add(console);
            footer = L.Strip(38, T.CardBg, Padding.Empty, drawer, strip, L.Strip(1, T.Border, Padding.Empty));
            footer.Dock = DockStyle.Bottom;
            Controls.AddRange(new Control[] { Body, WarningBar, header, footer });
            Ops.Log.FailureSaved += OnFailureSaved;
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (writing) e.Cancel = true; };
            Shown += delegate {
                RouteTips(this);
                if (Smoke) return;
                if (!recovery) ReadSystemInfo();
                BeginInvoke(new Action(Reload));
            };
        }

        internal int Pixels(int logical)
        {
            return (int)Math.Round(logical * header.Height / (copy == null ? 54.0 : 82.0));
        }

        async void ReadSystemInfo()
        {
            try
            {
                string root = Path.GetPathRoot(Application.ExecutablePath);
                var type = root.StartsWith(@"\\", StringComparison.Ordinal) ? DriveType.Network : new DriveInfo(root).DriveType;
                if (type == DriveType.Removable) MarkUsbSource();
                if (type == DriveType.Network)
                {
                    badge.Text = "네트워크 실행";
                    badge.BackColor = T.AsanLight;
                }
            }
            catch (IOException) { badge.Text = "실행 위치 미확인"; }
            var value = await Task.Run(() => new Win32SpoolerSystemAdapter().GetLocalMachineSid());
            if (IsDisposed) return;
            machineSid = value;
            sid.Text = "SID  " + value;
            copy.Allow(value != null && value.StartsWith("S-1-5-21-", StringComparison.Ordinal), "Machine SID를 확인할 수 없습니다.");
        }

        internal void MarkUsbSource()
        {
            badge.Text = "USB 실행";
            badge.BackColor = T.AsanGreen;
        }

        void CopySid(object sender, EventArgs args)
        {
            try { Clipboard.SetText(machineSid); Notify("Machine SID를 복사했습니다."); }
            catch (System.Runtime.InteropServices.ExternalException) { Notify("클립보드를 사용할 수 없습니다."); }
        }

        void ExpandLog(bool show)
        {
            expanded = show;
            footer.Height = Pixels(show ? 114 : 38);
            drawer.Visible = show;
            LogButton.Text = show ? "상세 로그 접기" : "상세 로그 보기";
            if (show) history.ScrollToCaret();
        }

        protected abstract void Reload();

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.F5) return base.ProcessCmdKey(ref msg, keyData);
            if (!Smoke && !writing) Reload();
            return true;
        }

        void HideTip()
        {
            if (tipTarget != null && !tipTarget.IsDisposed && tipTarget.Parent != null) tips.Hide(tipTarget.Parent);
            tipTarget = null;
        }

        internal void SetTip(Control target, string text)
        {
            tips.SetToolTip(target, text);
        }

        internal void RouteTips(Control parent)
        {
            bool route = false;
            foreach (Control child in parent.Controls)
            {
                if (child is AsanButton || child is CheckBox)
                {
                    route = true;
                    child.EnabledChanged += delegate(object sender, EventArgs e) { if (sender == tipTarget) HideTip(); };
                }
                else if (child.HasChildren) RouteTips(child);
            }
            if (!route) return;
            parent.MouseMove += delegate(object sender, MouseEventArgs e) {
                var hit = parent.GetChildAtPoint(e.Location);
                if (hit != null && hit == tipTarget) return;
                HideTip();
                if (hit == null || hit.Enabled) return;
                var button = hit as AsanButton;
                string reason = button != null ? button.DisabledReason : hit.Tag as string;
                if (string.IsNullOrEmpty(reason)) reason = "현재 작업을 마친 후 다시 시도해 주세요.";
                tips.Show(reason, parent, hit.Left + 4, hit.Bottom + 4, 7000);
                tipTarget = hit;
            };
            parent.MouseLeave += delegate { if (tipTarget != null && tipTarget.Parent == parent) HideTip(); };
        }

        internal void Notify(string message, bool warning = false)
        {
            if (IsDisposed) return;
            history.AppendText(DateTime.Now.ToString("[HH:mm:ss]  ") + message + Environment.NewLine);
            status.ForeColor = warning ? T.AsanOrangeText : T.AsanDeep;
            status.Text = message;
        }

        void OnFailureSaved(DiagnosticReportSaveResult result)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => ShowFile(result, "오류 로그 자동 저장됨"))); }
            catch (InvalidOperationException) { /* 창이 닫힌 경우 파일만 보존한다. */ }
        }

        internal async void Failure(string step, Exception ex)
        {
            if (!IsDisposed)
            {
                ExpandLog(true);
                Notify(step + " · " + AutoDiagnosticService.MaskSensitiveText(ex.Message), true);
            }
            string context = Summary;
            await Task.Run(() => Ops.Log.CaptureExceptionAndSave(step, ex, context, ""));
        }

        void ShowFile(DiagnosticReportSaveResult saved, string message)
        {
            path = saved.ReportFilePath;
            open.Visible = saved.Success;
            Notify(saved.Success ? message : "로그 저장 실패 · 로컬 폴더 권한을 확인하세요.");
        }

        async void Report(object sender, EventArgs args)
        {
            if (Smoke) return;
            var context = new DiagnosticContext { OperationName = "수동 진단", ComputerName = "[PC]",
                StepContext = Text, ExtraDetails = Summary + Environment.NewLine + history.Text };
            var saved = await Task.Run(() => Ops.Log.SaveReport(context));
            if (IsDisposed) return;
            try { Clipboard.SetText(saved.MaskedReportText); ShowFile(saved, "진단 리포트 저장 및 복사 완료"); }
            catch (System.Runtime.InteropServices.ExternalException) { ShowFile(saved, "진단 리포트 저장 완료 · 복사 실패"); }
        }

        internal Task RunConfirmed(string question, Func<string> action, Action reload)
        {
            return RunConfirmed(() => MessageBox.Show(this, question, "작업 확인", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes, action, reload);
        }

        internal async Task RunConfirmed(Func<bool> confirm, Func<string> action, Action reload)
        {
            if (writing || Smoke || !confirm()) return;
            writing = true;
            Body.Enabled = refresh.Enabled = false;
            Notify("작업 중입니다. 완료될 때까지 기다려 주세요.");
            try { Notify(await Task.Run(action)); }
            catch (Exception ex) { Failure("작업 실패", ex); }
            finally
            {
                writing = false;
                Body.Enabled = refresh.Enabled = true;
                reload();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Ops.Log.FailureSaved -= OnFailureSaved;
                tips.Dispose();
                symbol.Dispose();
                logo.Image.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
