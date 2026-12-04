using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Blend
{
    // Blend's mark, drawn in code from the concept: a play triangle split by an S-shaped wave.
    // The tile follows the accent colour, so the window icon and the in-app logo always match.
    static class Logo
    {
        public static readonly Color Cream = Color.FromArgb(242, 240, 232);

        public static Color TileA => Theme.Mix(Theme.Accent, Color.FromArgb(18, 22, 30), 0.62f);
        public static Color TileB => Theme.Mix(Theme.Accent, Color.FromArgb(12, 14, 19), 0.88f);

        // the glyph inside unit square r (the concept's proportions)
        public static void DrawGlyph(Graphics g, RectangleF r, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF P(float x, float y) => new PointF(r.X + x * r.Width, r.Y + y * r.Height);
            using (var tri = new GraphicsPath())
            {
                // soft-cornered triangle pointing right
                tri.AddLines(new[] { P(0.32f, 0.27f), P(0.32f, 0.24f), P(0.35f, 0.25f), P(0.75f, 0.485f), P(0.77f, 0.5f), P(0.75f, 0.515f), P(0.35f, 0.75f), P(0.32f, 0.76f), P(0.32f, 0.73f) });
                tri.CloseFigure();
                using (var wave = new GraphicsPath())
                using (var pen = new Pen(Color.Black, Math.Max(1f, r.Width * 0.065f)) { StartCap = LineCap.Flat, EndCap = LineCap.Flat })
                using (var region = new Region(tri))
                {
                    wave.AddBezier(P(0.26f, 0.64f), P(0.38f, 0.42f), P(0.46f, 0.72f), P(0.56f, 0.47f));
                    wave.AddBezier(P(0.56f, 0.47f), P(0.59f, 0.41f), P(0.62f, 0.38f), P(0.66f, 0.36f));
                    wave.Widen(pen);
                    region.Exclude(wave);
                    using (var b = new SolidBrush(c)) g.FillRegion(b, region);
                }
            }
            g.SmoothingMode = old;
        }

        // the full logo: rounded tile in the accent's deep shade, cream glyph
        public static void Draw(Graphics g, RectangleF r)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(r, r.Width * 0.24f))
            using (var b = new LinearGradientBrush(new PointF(r.X, r.Y), new PointF(r.Right, r.Bottom), TileA, TileB))
                g.FillPath(b, path);
            var inner = r;
            if (r.Width < 40) inner.Inflate(r.Width * 0.08f, r.Height * 0.08f);   // a little bigger at tiny sizes so it reads
            DrawGlyph(g, inner, Cream);
            g.SmoothingMode = old;
        }

        // supersampled bitmap of the logo
        public static Bitmap Render(int size)
        {
            int big = size * 4;
            using (var hi = new Bitmap(big, big, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(hi)) { g.Clear(Color.Transparent); Draw(g, new RectangleF(0, 0, big, big)); }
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
