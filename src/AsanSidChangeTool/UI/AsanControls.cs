using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using AsanSidChangeTool.Models;
using T = AsanSidChangeTool.UI.AsanTheme;

namespace AsanSidChangeTool.UI
{
    internal enum ButtonKind { Default, Primary, SoftTeal, Orange, SoftOrange, Danger, DangerOutline, HeaderUtil }

    internal sealed class AsanButton : Button
    {
        internal string DisabledReason { get; private set; }
        readonly ButtonKind kind;

        internal AsanButton(string text, int width, int height, EventHandler action, ButtonKind variant = ButtonKind.Default)
        {
            Text = text;
            Size = new Size(width, height);
            Margin = Padding.Empty;
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Font = height <= 30 ? T.SmallB : T.Bold;
            kind = variant;
            Click += action;
            ApplyStyle();
        }

        internal void Allow(bool enabled, string reason)
        {
            DisabledReason = enabled ? "" : reason;
            Enabled = enabled;
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            ApplyStyle();
        }

        void ApplyStyle()
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            FlatAppearance.BorderSize = Enabled ? 1 : 0;
            if (!Enabled)
            {
                SetColors(T.DisabledBg, T.DisabledFg, T.DisabledBorder, T.DisabledBg);
                return;
            }
            switch (kind)
            {
                case ButtonKind.Primary: SetColors(T.AsanGreen, Color.White, T.AsanDeep); break;
                case ButtonKind.SoftTeal: SetColors(T.AsanMint, T.AsanDeep, T.AsanMintBorder, T.AsanMintHover); break;
                case ButtonKind.Orange: SetColors(T.AsanOrange, Color.White, T.AsanOrangeDeep); break;
                case ButtonKind.SoftOrange: SetColors(T.AsanOrangeTint, T.AsanOrangeText, T.AsanOrangeBord); break;
                case ButtonKind.Danger: SetColors(T.DangerRed, Color.White, T.DangerRedDeep); break;
                case ButtonKind.DangerOutline: SetColors(T.DangerRedTint, T.DangerRedDeep, T.DangerRedBord); break;
                case ButtonKind.HeaderUtil: SetColors(T.HeaderUtilBg, Color.White, T.HeaderUtilBord, T.HeaderUtilHov); break;
                default: SetColors(T.CardBg, T.InkPrimary, T.BorderBtn, T.RowAltBg); break;
            }
        }

        void SetColors(Color background, Color text, Color border, Color? hover = null)
        {
            BackColor = background;
            ForeColor = text;
            FlatAppearance.BorderColor = border;
            FlatAppearance.MouseOverBackColor = FlatAppearance.MouseDownBackColor = hover ?? border;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            e.Graphics.Clear(T.DisabledBg);
            using (var pen = new Pen(T.DisabledBorder) { DashStyle = DashStyle.Dash })
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(e.Graphics, Text, Font.Size < 8.8f ? T.Small : T.Base,
                ClientRectangle, T.DisabledFg, LayoutKit.CenterText);
        }
    }

    internal sealed class AsanTabs : TabControl
    {
        internal AsanTabs()
        {
            Dock = DockStyle.Fill;
            DrawMode = TabDrawMode.OwnerDrawFixed;
            SizeMode = TabSizeMode.Fixed;
            ItemSize = new Size(220, 34);
            Padding = new Point(18, 6);
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            var size = ItemSize;
            base.ScaleControl(factor, specified);
            ItemSize = Size.Round(new SizeF(size.Width * factor.Width, size.Height * factor.Height));
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool active = SelectedIndex == e.Index;
            var rect = e.Bounds;
            using (var bg = new SolidBrush(active ? T.CardBg : T.AsanMintSoft))
            using (var bar = new SolidBrush(T.AsanGreen))
            using (var edge = new Pen(T.Border))
            {
                e.Graphics.FillRectangle(bg, rect);
                if (active) e.Graphics.FillRectangle(bar, rect.X, rect.Y, rect.Width, ItemSize.Height * 4 / 34);
                e.Graphics.DrawRectangle(edge, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
            }
            rect.Y += 2;
            rect.Height -= 2;
            TextRenderer.DrawText(e.Graphics, TabPages[e.Index].Text, active ? T.Tab : T.TabIdle,
                rect, active ? T.AsanDeep : T.InkSecondary, LayoutKit.CenterText);
        }
    }

    internal sealed class AsanGrid : DataGridView
    {
        internal AsanGrid()
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            BackgroundColor = T.CardBg;
            BorderStyle = BorderStyle.None;
            GridColor = T.GridLine;
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            EnableHeadersVisualStyles = RowHeadersVisible = false;
            AllowUserToAddRows = AllowUserToDeleteRows = AllowUserToResizeRows = AllowUserToOrderColumns = false;
            ReadOnly = true;
            MultiSelect = false;
            SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            ColumnHeadersHeight = 34;
            RowTemplate.Height = 32;
            ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
                BackColor = T.GridHeadBg, ForeColor = T.GridHeadFg, Font = T.Bold,
                SelectionBackColor = T.GridHeadBg, SelectionForeColor = T.GridHeadFg,
                Alignment = DataGridViewContentAlignment.MiddleLeft, WrapMode = DataGridViewTriState.False };
            DefaultCellStyle = new DataGridViewCellStyle {
                BackColor = T.CardBg, ForeColor = T.InkPrimary, Font = T.Base,
                Alignment = DataGridViewContentAlignment.MiddleLeft, WrapMode = DataGridViewTriState.False,
                SelectionBackColor = T.AsanMint, SelectionForeColor = T.AsanDeep };
            ColumnHeadersDefaultCellStyle.Padding = DefaultCellStyle.Padding = new Padding(8, 2, 8, 2);
            AlternatingRowsDefaultCellStyle.BackColor = T.RowAltBg;
        }

        internal void Column(string name, string caption, int width, int minimum)
        {
            var column = new DataGridViewTextBoxColumn { Name = name, HeaderText = caption,
                SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = minimum };
            if (width == 0) column.AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            else column.Width = width;
            Columns.Add(column);
        }

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            int header = ColumnHeadersHeight, height = RowTemplate.Height;
            base.ScaleControl(factor, specified);
            var pad = DefaultCellStyle.Padding;
            ColumnHeadersDefaultCellStyle.Padding = DefaultCellStyle.Padding = new Padding(
                (int)Math.Round(pad.Left * factor.Width), (int)Math.Round(pad.Top * factor.Height),
                (int)Math.Round(pad.Right * factor.Width), (int)Math.Round(pad.Bottom * factor.Height));
            ColumnHeadersHeight = (int)Math.Round(header * factor.Height);
            RowTemplate.Height = (int)Math.Round(height * factor.Height);
            foreach (DataGridViewRow row in Rows) row.Height = RowTemplate.Height;
            foreach (DataGridViewColumn column in Columns)
            {
                int width = (int)Math.Round(column.Width * factor.Width);
                column.MinimumWidth = (int)Math.Round(column.MinimumWidth * factor.Width);
                if (column.AutoSizeMode != DataGridViewAutoSizeColumnMode.Fill) column.Width = width;
            }
        }

        internal TItem Selected<TItem>() where TItem : class
        {
            return SelectedRows.Count == 1 ? SelectedRows[0].Tag as TItem : null;
        }

        internal DataGridViewRow AddRow(object item, params object[] values)
        {
            var row = Rows[Rows.Add(values)];
            row.Tag = item;
            return row;
        }

        internal static void Badge(DataGridViewCell cell, string kind)
        {
            if (string.IsNullOrEmpty(kind) || kind == "Neutral") return;
            cell.Style.Font = T.Bold;
            cell.Style.BackColor = T.Tint(kind);
            cell.Style.ForeColor = T.Ink(kind);
        }

        internal static AsanGrid DiskGrid()
        {
            var grid = new AsanGrid();
            grid.Column("Disk", "디스크", 68, 64);
            grid.Column("Model", "모델명", 220, 140);
            grid.Column("Size", "용량", 78, 68);
            grid.Column("Style", "방식", 60, 54);
            grid.Column("BootPart", "부트 영역", 100, 86);
            grid.Column("Status", "점검 상태", 0, 150);
            return grid;
        }

        internal void BindDisks(InternalBootloaderReport report)
        {
            Rows.Clear();
            if (report == null) return;
            foreach (var d in report.Items)
            {
                string part = d.TargetPart < 1 ? "-" :
                    (d.BootType == BootloaderTypes.GptEfi ? "EFI #" : "MBR #") + d.TargetPart;
                var row = AddRow(d, "Disk " + d.DiskNumber, d.Model, d.SizeGB.ToString("0.#") + " GB",
                    d.PartitionStyle, part, d.GuiStatusText);
                if (d.GuiSemanticKind == "Error")
                {
                    row.DefaultCellStyle.SelectionBackColor = T.DangerRedTint;
                    row.DefaultCellStyle.SelectionForeColor = T.DangerRedDeep;
                    row.DefaultCellStyle.BackColor = T.DangerRedTint;
                    row.DefaultCellStyle.ForeColor = T.DangerRedDeep;
                }
                Badge(row.Cells[5], d.GuiSemanticKind);
                row.Cells[5].ToolTipText = d.GuiTooltip;
            }
            ClearSelection();
            CurrentCell = null;
        }
    }

    internal static class LayoutKit
    {
        internal const TextFormatFlags CenterText = TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

        internal static Label Note(string text, Font font = null, bool right = false)
        {
            return new Label { Text = text, Font = font ?? T.Small, Dock = DockStyle.Fill,
                AutoEllipsis = true, ForeColor = T.InkSecondary, UseMnemonic = false,
                TextAlign = right ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft };
        }

        internal static Label Pill(string text, string kind = "Neutral")
        {
            var label = new Label { AutoSize = true, Font = T.SmallB, Padding = new Padding(5, 4, 5, 4),
                Margin = Padding.Empty, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter };
            SetPill(label, text, kind);
            return label;
        }

        internal static void SetPill(Label label, string text, string kind)
        {
            label.Text = text;
            label.BackColor = T.Tint(kind);
            label.ForeColor = T.Ink(kind);
        }

        internal static Panel Strip(int height, Color color, Padding pad, params Control[] children)
        {
            var panel = new Panel { Dock = DockStyle.Top, Height = height, BackColor = color, Padding = pad };
            panel.Controls.AddRange(children);
            return panel;
        }

        internal static Panel Card(params Control[] children)
        {
            var card = new Panel { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle,
                BackColor = T.CardBg, Margin = new Padding(0, 0, 0, 6) };
            card.Controls.AddRange(children);
            return card;
        }

        internal static FlowLayoutPanel Flow(bool right, int gap, params Control[] children)
        {
            var panel = new FlowLayoutPanel { Dock = right ? DockStyle.Right : DockStyle.Left,
                WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty, BackColor = Color.Transparent };
            foreach (var child in children)
            {
                child.Margin = new Padding(panel.Controls.Count == 0 ? 0 : gap, 0, 0, 0);
                panel.Controls.Add(child);
            }
            return panel;
        }

        // Fill 컨트롤의 최소 높이는 자동 스크롤 범위에 포함되지 않는다.
        internal static void AddScrollable(ScrollableControl host, Control content)
        {
            host.AutoScroll = true;
            host.Controls.Add(content);
            host.Layout += delegate {
                var size = new Size(0, content.MinimumSize.Height + host.Padding.Vertical);
                if (host.AutoScrollMinSize != size) host.AutoScrollMinSize = size;
            };
            host.PerformLayout();
        }

        internal static TableLayoutPanel Stack(params int[] heights)
        {
            var table = new TableLayoutPanel { ColumnCount = 1, RowCount = heights.Length,
                Dock = DockStyle.Fill, BackColor = T.CanvasBg, Margin = Padding.Empty };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var height in heights)
                table.RowStyles.Add(new RowStyle(height > 0 ? SizeType.Absolute : SizeType.Percent, Math.Abs(height)));
            return table;
        }
    }

    internal sealed class GuidanceBanner : Panel
    {
        readonly Label title = LayoutKit.Note("", T.Bold);
        readonly Label message = LayoutKit.Note("");
        readonly Panel accent = new Panel { Dock = DockStyle.Left, Width = 4 };

        internal GuidanceBanner()
        {
            Dock = DockStyle.Fill;
            BorderStyle = BorderStyle.FixedSingle;
            Margin = new Padding(0, 0, 0, 6);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 5) };
            title.Dock = DockStyle.Top;
            title.Height = 20;
            message.ForeColor = T.InkPrimary;
            body.Controls.AddRange(new Control[] { message, title });
            Controls.AddRange(new Control[] { body, accent });
        }

        internal void Set(string kind, string heading, string detail)
        {
            BackColor = T.Tint(kind);
            accent.BackColor = kind == "OK" ? T.AsanGreen : kind == "Warn" ? T.AsanOrange :
                kind == "Error" ? T.DangerRed : T.AsanLight;
            title.ForeColor = T.Ink(kind);
            title.Text = heading;
            message.Text = detail;
        }
    }
}
