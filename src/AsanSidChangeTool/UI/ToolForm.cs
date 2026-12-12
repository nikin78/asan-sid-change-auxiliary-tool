using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using AsanSidChangeTool.Services;

namespace AsanSidChangeTool.UI
{
    internal static class LayoutKit
    {
        internal static readonly Color Teal = Color.FromArgb(0, 103, 105);
        internal static readonly Color Dark = Color.FromArgb(0, 86, 88);
        internal static readonly Color Accent = Color.FromArgb(246, 139, 31);

        internal static Label Note(string text, bool bold = false)
        {
            var label = new Label { Text = text, AutoSize = true, Padding = new Padding(5, 7, 5, 7),
                ForeColor = Dark, UseMnemonic = false };
            if (bold) label.Font = new Font("Malgun Gothic", 10, FontStyle.Bold);
            return label;
        }

        internal static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, Margin = Padding.Empty };
            row.Controls.AddRange(controls);
            return row;
        }

        internal static TableLayoutPanel Stack(params Control[] controls)
        {
            var stack = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Top,
                Padding = new Padding(12, 6, 12, 8), BackColor = Color.White };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var c in controls) stack.Controls.Add(c);
            return stack;
        }

        internal static ListBox List(int height)
        {
            return new ListBox { Dock = DockStyle.Top, Height = height, IntegralHeight = false,
                HorizontalScrollbar = true, BorderStyle = BorderStyle.FixedSingle };
        }

        internal static Button Button(string text, EventHandler action, bool primary = false)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, Padding = new Padding(9, 4, 9, 4),
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Cursor = Cursors.Hand };
            Style(b, primary);
            b.Click += action;
            b.Paint += delegate(object sender, PaintEventArgs e) {
                if (b.Enabled) return;
                using (var pen = new Pen(Color.Gray) { DashStyle = DashStyle.Dot })
                    e.Graphics.DrawRectangle(pen, 1, 1, b.Width - 3, b.Height - 3);
            };
            b.EnabledChanged += delegate { Style(b, b.Tag as string == "primary"); };
            return b;
        }

        internal static void Style(Button b, bool primary)
        {
            b.Tag = primary ? "primary" : "";
            b.BackColor = !b.Enabled ? Color.WhiteSmoke : primary ? Teal : Color.White;
            b.ForeColor = primary ? Color.White : Dark;
            b.FlatAppearance.BorderColor = primary ? Teal : Color.LightGray;
            b.FlatAppearance.BorderSize = b.Enabled ? 1 : 0;
        }
    }

    internal abstract class ToolForm : Form
    {
        internal readonly Operations Ops;
        internal readonly Panel Body = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        internal readonly Label Computer = LayoutKit.Note(Environment.MachineName + "  ·  " + Environment.OSVersion.VersionString, true);
        internal readonly Label Badge = LayoutKit.Note("BIOS 확인 중");
        readonly Label status = LayoutKit.Note("준비");
        readonly TextBox history = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Bottom,
            ScrollBars = ScrollBars.Vertical, Visible = false, Height = 90 };
        readonly ToolTip tips = new ToolTip { ShowAlways = true };
        readonly Button open;
        readonly Button refresh;
        string path;
        bool writing;
        internal string Summary = "";
        internal bool Smoke;

        protected ToolForm(Operations ops, string title)
        {
            Ops = ops;
            SuspendLayout();
            Text = title;
            Font = new Font("Malgun Gothic", 10);
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(240, 246, 246);
            ClientSize = new Size(940, 705);
            MinimumSize = new Size(540, 400);
            refresh = LayoutKit.Button("새로고침  F5", delegate { if (!Smoke) Reload(); });
            var symbol = new Panel { Width = 34, Height = 34 };
            symbol.Paint += delegate(object sender, PaintEventArgs e) {
                int unit = symbol.Width / 8;
                e.Graphics.FillRectangle(Brushes.White, unit, unit * 3, unit * 6, unit * 2);
                e.Graphics.FillRectangle(Brushes.White, unit * 3, unit, unit * 2, unit * 6);
                using (var brush = new SolidBrush(LayoutKit.Accent))
                    e.Graphics.FillEllipse(brush, unit * 5, 0, unit * 3, unit * 3);
            };
            Computer.ForeColor = Color.White;
            Badge.BackColor = Color.FromArgb(11, 79, 81);
            Badge.ForeColor = Color.White;
            var head = LayoutKit.Row(symbol, Computer, Badge, refresh);
            head.Padding = new Padding(10, 6, 6, 6);
            head.BackColor = LayoutKit.Dark;
            open = LayoutKit.Button("열기", delegate {
                try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
                catch (Exception ex) { Failure("로그 열기", ex); }
            });
            open.Visible = false;
            var footer = LayoutKit.Row(LayoutKit.Button("실행 로그", delegate { history.Visible = !history.Visible; }),
                LayoutKit.Button("진단 리포트", Report), open, status);
            footer.Dock = DockStyle.Bottom;
            Controls.AddRange(new Control[] { Body, head, history, footer });
            Ops.Log.FailureSaved += OnFailureSaved;
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (writing) e.Cancel = true; };
            Shown += delegate {
                if (Smoke) return;
                BeginInvoke(new Action(Reload));
            };
        }

        protected abstract void Reload();

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.F5) return base.ProcessCmdKey(ref msg, keyData);
            if (!Smoke && !writing) Reload();
            return true;
        }

        internal void RouteTips(Control parent, Func<Control, string> reason)
        {
            parent.MouseMove += delegate(object sender, MouseEventArgs e) {
                var child = parent.GetChildAtPoint(e.Location);
                var text = child == null || child.Enabled ? "" : reason(child);
                if (tips.GetToolTip(parent) != text) tips.SetToolTip(parent, text);
            };
        }

        internal void Notify(string message)
        {
            if (IsDisposed) return;
            history.AppendText(DateTime.Now.ToString("HH:mm:ss  ") + message + Environment.NewLine);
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
                history.Visible = true;
                Notify(step + " · " + AutoDiagnosticService.MaskSensitiveText(ex.Message));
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
            var context = new DiagnosticContext { OperationName = "수동 진단", ComputerName = "[PC]",
                StepContext = Text, ExtraDetails = Summary + Environment.NewLine + history.Text };
            var saved = await Task.Run(() => Ops.Log.SaveReport(context));
            if (IsDisposed) return;
            try { Clipboard.SetText(saved.MaskedReportText); ShowFile(saved, "진단 리포트 저장 및 복사 완료"); }
            catch (System.Runtime.InteropServices.ExternalException) { ShowFile(saved, "진단 리포트 저장 완료 · 복사 실패"); }
        }

        internal async Task RunConfirmed(string question, Func<string> action, Action reload)
        {
            if (writing || Smoke || MessageBox.Show(this, question, "작업 확인", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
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
            }
            base.Dispose(disposing);
        }
    }
}
