using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Blend
{
    // The three drawings of the liquid-swirl play triangle (see logo/options-sheet.svg)
    enum LogoStyle { Wave, TwoPour, Swirl }

    // Blend's mark as real vector paths (SVG syntax on a 100 x 100 grid), so the window icon, the in-app logo and
    // the .svg files all come from the same numbers. The tile follows the accent colour.
    static class Logo
    {
        public const LogoStyle Current = LogoStyle.Swirl;
        public const float TileRadius = 24;      // on the 100 grid

        public static readonly Color Cream = Color.FromArgb(242, 240, 232);

        // Original Blend default tile gradient (#284D73 -> #13202F); kept untouched on the default accent
        public static readonly Color DefaultTileA = Color.FromArgb(40, 77, 115);
        public static readonly Color DefaultTileB = Color.FromArgb(19, 32, 47);

        public static Color LogoA { get; private set; } = DefaultTileA;
        public static Color LogoB { get; private set; } = DefaultTileB;
        public static Color TileA => LogoA;
        public static Color TileB => LogoB;
        public static Color Tint => Theme.Mix(Theme.Accent, Color.White, 0.18f);
        public static bool IsDefaultAccent { get; private set; } = true;

        static readonly object cacheGate = new object();
        static readonly Dictionary<int, Bitmap> sizeCache = new Dictionary<int, Bitmap>();
        static Icon cachedIcon;

        public static int CacheCount { get { lock (cacheGate) return sizeCache.Count; } }

        public static void SetColours(Color accent)
        {
            bool isDef = accent.ToArgb() == Theme.DefaultAccent.ToArgb();
            IsDefaultAccent = isDef;
            if (isDef)
            {
                LogoA = DefaultTileA;
                LogoB = DefaultTileB;
            }
            else
            {
                LogoA = Theme.Mix(accent, Color.Black, 0.55f);
                LogoB = Theme.Mix(accent, Color.White, 0.08f);
            }
            ClearCache();
        }

        public static void ClearCache()
        {
            lock (cacheGate)
            {
                foreach (var bmp in sizeCache.Values) { try { bmp.Dispose(); } catch { } }
                sizeCache.Clear();
                if (cachedIcon != null) { try { cachedIcon.Dispose(); } catch { } cachedIcon = null; }
            }
        }

        public sealed class Part
        {
            public readonly string Data;
            public readonly bool Tinted;          // drawn in the accent instead of cream
            public Part(string data, bool tinted = false) { Data = data; Tinted = tinted; }
        }

        // the soft-cornered play triangle: top corner, tip and bottom corner
        const string TopCorner = "L 33 30 C 33 26 34.7 25 38.2 26.95 ";
        const string Tip = "L 72.9 46.55 C 77 48.85 77 51.15 72.9 53.45 ";
        const string BottomCorner = "L 38.2 73.05 C 34.7 75 33 74 33 70 ";

        static readonly Dictionary<LogoStyle, Part[]> parts = new Dictionary<LogoStyle, Part[]>
        {
            // A: the triangle split by one S-shaped pour
            { LogoStyle.Wave, new[]
            {
                new Part("M 33 56.5 " + TopCorner + "L 61.5 40.1 C 60.5 42 59.5 45.5 57 50 C 50 62.5 42.3 43.5 33 56.5 Z"),
                new Part("M 33 63.8 C 42 51.5 52 73.5 62 55.5 C 65 50 68 47 71 45.47 " + Tip + BottomCorner + "Z"),
            } },
            // B: two liquids meeting along the same S, with one bubble crossing over
            { LogoStyle.TwoPour, new[]
            {
                new Part("M 33 60 " + TopCorner + "L 66 42.65 C 63.5 45 62 47.4 59 53 C 51 68 42 47 33 60 Z"),
                new Part("M 33 60 C 42 47 51 68 59 53 C 62 47.4 63.5 45 66 42.65 " + Tip + BottomCorner + "Z", true),
                new Part("M 41.5 63.2 C 43.3 63.2 44.7 64.6 44.7 66.4 C 44.7 68.2 43.3 69.6 41.5 69.6 C 39.7 69.6 38.3 68.2 38.3 66.4 C 38.3 64.6 39.7 63.2 41.5 63.2 Z"),
            } },
            // C: one shape with a curl poured into it
            { LogoStyle.Swirl, new[]
            {
                new Part("M 33 54 " + TopCorner + Tip + BottomCorner + "L 33 62.5 C 39.5 49 54.5 45.5 54.5 54 C 54.5 59.5 48.5 59.5 48.5 55.5 "
                    + "C 48.5 53.3 44.4 53.3 44 55.5 C 43.5 65 60 66.5 62.5 53 C 65 38 40 37 33 54 Z"),
            } },
        };

        public static Part[] Parts(LogoStyle style) => parts[style];

        public static string Label(LogoStyle style) => style == LogoStyle.Wave ? "A  Split wave" : style == LogoStyle.TwoPour ? "B  Two pour" : "C  Swirl";

        // M, L, C and Z with absolute numbers, mapped from the 100 grid onto box
        public static GraphicsPath Parse(string data, RectangleF box)
        {
            var path = new GraphicsPath(FillMode.Winding);
            var t = data.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int i = 0;
            PointF at = PointF.Empty;
            float Num() => float.Parse(t[i++], CultureInfo.InvariantCulture);
            PointF Pt() { float x = Num(), y = Num(); return new PointF(box.X + x / 100f * box.Width, box.Y + y / 100f * box.Height); }
            while (i < t.Length)
            {
                string cmd = t[i++];
                if (cmd == "M") { at = Pt(); path.StartFigure(); }
                else if (cmd == "L") { var p = Pt(); path.AddLine(at, p); at = p; }
                else if (cmd == "C") { var a = Pt(); var b = Pt(); var p = Pt(); path.AddBezier(at, a, b, p); at = p; }
                else if (cmd == "Z") path.CloseFigure();
                else throw new FormatException("logo path command " + cmd);
            }
            return path;
        }

        // the glyph inside the square r
        public static void DrawGlyph(Graphics g, RectangleF r, Color c, LogoStyle style = Current) => DrawGlyph(g, r, c, Color.FromArgb(c.A * MonoTint / 255, c), style);

        public const int MonoTint = 140;          // in one colour, the tinted part is the same colour, fainter

        static void DrawGlyph(Graphics g, RectangleF r, Color main, Color tinted, LogoStyle style)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (var p in Parts(style))
                using (var path = Parse(p.Data, r))
                using (var b = new SolidBrush(p.Tinted ? tinted : main))
                    g.FillPath(b, path);
            g.SmoothingMode = old;
        }

        // tiny sizes get a slightly larger glyph so it still reads
        static float Grow(float size) => size <= 20 ? 0.15f : size < 40 ? 0.08f : 0;

        // the full logo: drawn at 4x, downscaled, cached per pixel size (cleared on accent change)
        public static void Draw(Graphics g, RectangleF r, LogoStyle style = Current)
        {
            if (style == Current)
            {
                int px = Math.Max(8, (int)Math.Ceiling(Math.Max(r.Width, r.Height)));
                Bitmap bmp;
                lock (cacheGate)
                {
                    if (!sizeCache.TryGetValue(px, out bmp))
                        sizeCache[px] = bmp = Render(px, Current);
                }
                var oldInterp = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(bmp, r);
                g.InterpolationMode = oldInterp;
                return;
            }
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(r, r.Width * TileRadius / 100f))
            using (var b = new LinearGradientBrush(new PointF(r.X, r.Y), new PointF(r.Right, r.Bottom), TileA, TileB))
                g.FillPath(b, path);
            var inner = r;
            inner.Inflate(r.Width * Grow(r.Width), r.Height * Grow(r.Width));
            DrawGlyph(g, inner, Cream, Tint, style);
            g.SmoothingMode = old;
        }

        // the same logo as an SVG fragment on the 100 grid; size picks the tiny-size tweak, id keeps gradients apart
        public static string SvgBody(LogoStyle style, float size, string id)
        {
            var b = new StringBuilder();
            b.Append("<linearGradient id=\"").Append(id).Append("\" x1=\"0\" y1=\"0\" x2=\"1\" y2=\"1\"><stop offset=\"0\" stop-color=\"").Append(Theme.Hex(TileA))
             .Append("\"/><stop offset=\"1\" stop-color=\"").Append(Theme.Hex(TileB)).Append("\"/></linearGradient>");
            b.Append("<rect width=\"100\" height=\"100\" rx=\"").Append(N(TileRadius)).Append("\" fill=\"url(#").Append(id).Append(")\"/>");
            float k = 1 + 2 * Grow(size), shift = -100 * Grow(size);
            b.Append("<g transform=\"translate(").Append(N(shift)).Append(' ').Append(N(shift)).Append(") scale(").Append(N(k)).Append(")\">");
            foreach (var p in Parts(style)) b.Append("<path fill=\"").Append(Theme.Hex(p.Tinted ? Tint : Cream)).Append("\" d=\"").Append(p.Data).Append("\"/>");
            return b.Append("</g>").ToString();
        }

        public static string Svg(LogoStyle style) =>
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\" width=\"512\" height=\"512\">" + SvgBody(style, 512, "tile") + "</svg>\n";

        static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        // supersampled bitmap of the logo
        public static Bitmap Render(int size, LogoStyle style = Current)
        {
            int big = size * 4;
            using (var hi = new Bitmap(big, big, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(hi))
                {
                    g.Clear(Color.Transparent);
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    var r = new RectangleF(0, 0, big, big);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var path = Theme.Round(r, big * TileRadius / 100f))
                    using (var b = new LinearGradientBrush(new PointF(0, 0), new PointF(big, big), TileA, TileB))
                        g.FillPath(b, path);
                    var inner = r;
                    inner.Inflate(big * Grow(size), big * Grow(size));
                    DrawGlyph(g, inner, Cream, Tint, style);
                }
                var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(hi, new Rectangle(0, 0, size, size));
                }
                return bmp;
            }
        }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        static Icon EnsureIconLocked()
        {
            if (cachedIcon != null) return cachedIcon;
            if (IsDefaultAccent)
            {
                try
                {
                    string exe = System.Windows.Forms.Application.ExecutablePath;
                    if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                        cachedIcon = Icon.ExtractAssociatedIcon(exe);
                }
                catch { }
            }
            if (cachedIcon == null) cachedIcon = MakeIcon(64);
            return cachedIcon;
        }

        // window icon: built-in .ico on default accent; 64px accent-tinted render otherwise (cached per accent)
        public static Icon AppIcon
        {
            get
            {
                lock (cacheGate) return EnsureIconLocked();
            }
        }

        // per-window owned copy so Theme.SetAccent / ClearCache never disposes an Icon still held by an open Form
        public static Icon CloneAppIcon()
        {
            lock (cacheGate)
            {
                var ic = EnsureIconLocked();
                if (ic == null) return null;
                try { return (Icon)ic.Clone(); }
                catch { return MakeIcon(64); }
            }
        }

        // window icon that follows the accent
        public static Icon MakeIcon(int size)
        {
            try
            {
                using (var bmp = Render(size))
                {
                    IntPtr h = bmp.GetHicon();
                    try { using (var tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone(); }
                    finally { DestroyIcon(h); }
                }
            }
            catch { return null; }
        }

        // multi-size .ico (16..256, PNG-compressed entries): used by the tests to write src\blend.ico
        public static void WriteIco(string path, params int[] sizes)
        {
            var pngs = new byte[sizes.Length][];
            for (int i = 0; i < sizes.Length; i++)
                using (var bmp = Render(sizes[i])) using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); pngs[i] = ms.ToArray(); }
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }
}
