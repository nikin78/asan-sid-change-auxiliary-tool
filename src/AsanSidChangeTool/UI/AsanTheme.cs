using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace AsanSidChangeTool.UI
{
    // v2.5.0 Get-AsanTheme / New-AsanFontSet
    internal static class AsanTheme
    {
        internal static readonly Color AsanGreen = Color.FromArgb(0, 103, 105);
        internal static readonly Color AsanDeep = Color.FromArgb(0, 77, 79);
        internal static readonly Color HeaderBg = Color.FromArgb(0, 86, 88);
        internal static readonly Color HeaderSubFg = Color.FromArgb(202, 232, 231);
        internal static readonly Color HeaderUtilBg = Color.FromArgb(16, 112, 114);
        internal static readonly Color HeaderUtilHov = Color.FromArgb(24, 132, 134);
        internal static readonly Color HeaderUtilBord = Color.FromArgb(95, 170, 169);
        internal static readonly Color GridHeadBg = Color.FromArgb(11, 79, 81);
        internal static readonly Color GridHeadFg = Color.White;
        internal static readonly Color AsanLight = Color.FromArgb(2, 128, 168);
        internal static readonly Color InfoTint = Color.FromArgb(226, 243, 249);
        internal static readonly Color InfoBord = Color.FromArgb(124, 192, 214);
        internal static readonly Color AsanMint = Color.FromArgb(228, 242, 241);
        internal static readonly Color AsanMintSoft = Color.FromArgb(217, 231, 230);
        internal static readonly Color AsanMintHover = Color.FromArgb(204, 229, 227);
        internal static readonly Color AsanMintBorder = Color.FromArgb(95, 160, 158);
        internal static readonly Color MetaBarBg = Color.FromArgb(237, 243, 243);
        internal static readonly Color BadgeOnlineBg = Color.FromArgb(20, 138, 94);
        internal static readonly Color AsanOrange = Color.FromArgb(224, 112, 8);
        internal static readonly Color AsanOrangeDeep = Color.FromArgb(191, 90, 4);
        internal static readonly Color AsanOrangeLine = Color.FromArgb(246, 139, 31);
        internal static readonly Color AsanOrangeText = Color.FromArgb(154, 71, 0);
        internal static readonly Color AsanOrangeTint = Color.FromArgb(255, 241, 222);
        internal static readonly Color AsanOrangeBord = Color.FromArgb(224, 156, 82);
        internal static readonly Color DangerRed = Color.FromArgb(192, 57, 43);
        internal static readonly Color DangerRedDeep = Color.FromArgb(158, 38, 28);
        internal static readonly Color DangerRedTint = Color.FromArgb(253, 236, 234);
        internal static readonly Color DangerRedBord = Color.FromArgb(217, 130, 121);
        internal static readonly Color SpecialPurple = Color.FromArgb(98, 36, 198);
        internal static readonly Color SpecialTint = Color.FromArgb(242, 236, 255);
        internal static readonly Color CanvasBg = Color.FromArgb(231, 238, 238);
        internal static readonly Color CardBg = Color.White;
        internal static readonly Color RowAltBg = Color.FromArgb(244, 248, 248);
        internal static readonly Color Border = Color.FromArgb(198, 212, 211);
        internal static readonly Color GridLine = Color.FromArgb(211, 223, 223);
        internal static readonly Color BorderBtn = Color.FromArgb(142, 165, 164);
        internal static readonly Color InkPrimary = Color.FromArgb(20, 34, 35);
        internal static readonly Color InkSecondary = Color.FromArgb(47, 66, 68);
        internal static readonly Color InkMuted = Color.FromArgb(80, 99, 101);
        internal static readonly Color DisabledBg = Color.FromArgb(241, 243, 243);
        internal static readonly Color DisabledFg = Color.FromArgb(148, 160, 162);
        internal static readonly Color DisabledBorder = Color.FromArgb(192, 204, 204);
        internal static readonly Color LogBg = Color.FromArgb(22, 34, 35);
        internal static readonly Color LogFg = Color.FromArgb(226, 236, 235);
        internal static readonly Font Base = new Font("Malgun Gothic", 9f, FontStyle.Regular);
        internal static readonly Font Bold = new Font("Malgun Gothic", 9f, FontStyle.Bold);
        internal static readonly Font Tab = new Font("Malgun Gothic", 9.5f, FontStyle.Bold);
        internal static readonly Font TabIdle = new Font("Malgun Gothic", 9.5f, FontStyle.Regular);
        internal static readonly Font Title = new Font("Malgun Gothic", 12.5f, FontStyle.Bold);
        internal static readonly Font Subtitle = new Font("Malgun Gothic", 8.5f, FontStyle.Regular);
        internal static readonly Font Small = new Font("Malgun Gothic", 8.5f, FontStyle.Regular);
        internal static readonly Font SmallB = new Font("Malgun Gothic", 8.5f, FontStyle.Bold);
        internal static readonly Font Metric = new Font("Malgun Gothic", 10f, FontStyle.Bold);
        internal static readonly Font Mono = new Font("Consolas", 8.5f, FontStyle.Regular);

        internal static Color Tint(string kind)
        {
            switch (kind)
            {
                case "OK": return AsanMint;
                case "Info": return InfoTint;
                case "Warn": return AsanOrangeTint;
                case "Error": return DangerRedTint;
                case "Special": return SpecialTint;
                default: return MetaBarBg;
            }
        }

        internal static Color Ink(string kind)
        {
            switch (kind)
            {
                case "OK": return AsanDeep;
                case "Info": return AsanLight;
                case "Warn": return AsanOrangeText;
                case "Error": return DangerRedDeep;
                case "Special": return SpecialPurple;
                default: return InkMuted;
            }
        }

        static GraphicsPath RoundedRect(float x, float y, float w, float h, float radius)
        {
            float d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        static Pen WhitePen(float width)
        {
            return new Pen(Color.White, Math.Max(1.5f, width)) {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        }

        internal static Bitmap Symbol(int size)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            float s = size;
            using (var g = Graphics.FromImage(bitmap))
            using (var bg = RoundedRect(.05f*s, .05f*s, .9f*s, .9f*s, .22f*s))
            using (var panel = new SolidBrush(HeaderUtilBg))
            using (var edge = new Pen(HeaderUtilBord, Math.Max(1, .03f*s)))
            using (var drive = RoundedRect(.20f*s, .50f*s, .54f*s, .24f*s, .06f*s))
            using (var led = new SolidBrush(HeaderBg))
            using (var arrow = WhitePen(.055f*s))
            using (var badge = new SolidBrush(AsanOrangeLine))
            using (var ring = new Pen(HeaderBg, Math.Max(1.2f, .035f*s)))
            using (var check = WhitePen(.05f*s))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                g.FillPath(panel, bg);
                g.DrawPath(edge, bg);
                g.FillPath(Brushes.White, drive);
                g.FillEllipse(led, .27f*s, .59f*s, .07f*s, .07f*s);
                g.DrawLine(arrow, .47f*s, .44f*s, .47f*s, .22f*s);
                g.DrawLine(arrow, .34f*s, .34f*s, .47f*s, .21f*s);
                g.DrawLine(arrow, .60f*s, .34f*s, .47f*s, .21f*s);
                float b = .34f*s, p = .62f*s;
                g.FillEllipse(badge, p, p, b, b);
                g.DrawEllipse(ring, p, p, b, b);
                g.DrawLine(check, p + b*.26f, p + b*.52f, p + b*.45f, p + b*.70f);
                g.DrawLine(check, p + b*.45f, p + b*.70f, p + b*.74f, p + b*.34f);
            }
            return bitmap;
        }

        internal static Icon WindowIcon()
        {
            using (var image = Symbol(64))
            using (var png = new MemoryStream())
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                image.Save(png, ImageFormat.Png);
                // ICO 디렉터리와 단일 PNG 항목. 별도 HICON을 만들지 않는다.
                writer.Write(new byte[] { 0, 0, 1, 0, 1, 0, 64, 64, 0, 0, 1, 0, 32, 0 });
                writer.Write((int)png.Length);
                writer.Write(22);
                png.WriteTo(stream);
                stream.Position = 0;
                return new Icon(stream);
            }
        }
    }
}
