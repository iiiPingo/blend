using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Windows.Forms;

namespace Blend
{
    // The logo options sheet: every option large, at the sizes Windows uses, in the top bar, and across accents.
    // One layout drives both outputs: a real vector .svg and a .png with true pixel sizes.
    sealed class LogoSheet : IDisposable
    {
        const int W = 1320, H = 1130, Col = 440;

        readonly Bitmap bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb);
        readonly Graphics g;
        readonly StringBuilder svg = new StringBuilder();
        int ids;

        LogoSheet()
        {
            bmp.SetResolution(96, 96);
            g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        }

        static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        void Box(float x, float y, float w, float h, Color c, float radius = 0)
        {
            Theme.Fill(g, new RectangleF(x, y, w, h), c, radius);
            svg.Append("<rect x=\"" + N(x) + "\" y=\"" + N(y) + "\" width=\"" + N(w) + "\" height=\"" + N(h) + "\" rx=\"" + N(radius) + "\" fill=\"" + Theme.Hex(c) + "\"/>\n");
        }

        void Text(float x, float y, string text, float px, Color c, bool bold = false)
        {
            using (var f = bold ? Theme.UiSemi(px * 0.75f) : Theme.Ui(px * 0.75f))
            using (var b = new SolidBrush(c))
                g.DrawString(text, f, b, new PointF(x, y), StringFormat.GenericTypographic);
            svg.Append("<text x=\"" + N(x) + "\" y=\"" + N(y + px) + "\" font-family=\"Lexend, Segoe UI, sans-serif\" font-size=\"" + N(px) + "\" font-weight=\"" + (bold ? 700 : 500) + "\" fill=\"" + Theme.Hex(c) + "\">" + SecurityElement.Escape(text) + "</text>\n");
        }

        void Tile(float x, float y, int size, LogoStyle style)
        {
            using (var logo = Logo.Render(size, style)) g.DrawImageUnscaled(logo, (int)x, (int)y);
            svg.Append("<svg x=\"" + N(x) + "\" y=\"" + N(y) + "\" width=\"" + size + "\" height=\"" + size + "\" viewBox=\"0 0 100 100\">" + Logo.SvgBody(style, size, "t" + ids++) + "</svg>\n");
        }

        // the shape alone, as a one-colour mark; the box is the glyph's own bounds
        void Glyph(float x, float y, float size, LogoStyle style, Color c)
        {
            float full = size / 0.56f;
            var r = new RectangleF(x - 0.28f * full, y - 0.22f * full, full, full);
            Logo.DrawGlyph(g, r, c, style);
            svg.Append("<svg x=\"" + N(r.X) + "\" y=\"" + N(r.Y) + "\" width=\"" + N(full) + "\" height=\"" + N(full) + "\" viewBox=\"0 0 100 100\">");
            foreach (var p in Logo.Parts(style)) svg.Append("<path fill=\"" + Theme.Hex(c) + "\"" + (p.Tinted ? " fill-opacity=\"" + N(Logo.MonoTint / 255f) + "\"" : "") + " d=\"" + p.Data + "\"/>");
            svg.Append("</svg>\n");
        }

        void Draw()
        {
            var styles = (LogoStyle[])Enum.GetValues(typeof(LogoStyle));
            Box(0, 0, W, H, Color.FromArgb(18, 18, 20));
            Text(32, 24, "Blend logo options", 26, Color.White, true);
            Text(32, 62, "Liquid-swirl play triangle, drawn as vectors. The tile follows the accent colour. " + "ABC"[(int)Logo.Current] + " is in the app.", 14, Color.FromArgb(170, 170, 170));

            float y = 100;
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
            {
                Theme.SetMode(mode);
                Box(16, y, W - 32, 392, Theme.Bg, 14);
                Text(32, y + 12, mode == ThemeMode.Dark ? "Dark" : "OLED", 13, Theme.Dim, true);
                for (int i = 0; i < styles.Length; i++)
                {
                    float x = 16 + i * (Col - 11) + 32;
                    var s = styles[i];
                    Text(x, y + 38, Logo.Label(s) + (s == Logo.Current ? "  (current)" : ""), 16, Theme.Text, true);
                    Tile(x, y + 70, 176, s);
                    Glyph(x + 232, y + 108, 96, s, Theme.Text);
                    float sx = x;
                    foreach (int size in new[] { 64, 48, 32, 24, 20, 16 })
                    {
                        Tile(sx, y + 262 + (64 - size) / 2f, size, s);
                        Text(sx, y + 330, size.ToString(), 11, Theme.Dim);
                        sx += size + 20;
                    }
                    // as it sits in Blend's top bar
                    Box(x, y + 350, 340, 34, Theme.Bar, 6);
                    if (Theme.Hairline != Color.Empty) Box(x, y + 383, 340, 1, Theme.Hairline);
                    Tile(x + 10, y + 356, 22, s);
                    Text(x + 40, y + 359, "Frieren - 12.mkv", 13, Theme.Text, true);
                }
                y += 408;
            }

            Theme.SetMode(ThemeMode.Dark);
            Box(16, y, W - 32, 200, Theme.Bg, 14);
            Text(32, y + 12, "With the family accents", 13, Theme.Dim, true);
            var accent = Theme.Accent;
            for (int i = 0; i < styles.Length; i++)
                for (int a = 0; a < Theme.Presets.Length; a++)
                {
                    Theme.SetAccent(Theme.Presets[a]);
                    Tile(48 + a * 114, y + 40 + i * 52, 44, styles[i]);
                }
            Theme.SetAccent(accent);
            for (int i = 0; i < styles.Length; i++) Text(30, y + 54 + i * 52, "ABC"[i].ToString(), 13, Theme.Sub, true);
        }

        public static void Write(string dir)
        {
            Directory.CreateDirectory(dir);
            var mode = Theme.Mode;
            var accent = Theme.Accent;
            Theme.SetAccent(Theme.DefaultAccent);
            try
            {
                foreach (LogoStyle s in Enum.GetValues(typeof(LogoStyle)))
                    File.WriteAllText(Path.Combine(dir, "blend-" + (char)('a' + (int)s) + "-" + s.ToString().ToLowerInvariant() + ".svg"), Logo.Svg(s));
                using (var sheet = new LogoSheet())
                {
                    sheet.Draw();
                    File.WriteAllText(Path.Combine(dir, "options-sheet.svg"),
                        "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"" + W + "\" height=\"" + H + "\" viewBox=\"0 0 " + W + " " + H + "\">\n" + sheet.svg + "</svg>\n");
                    sheet.bmp.Save(Path.Combine(dir, "options-sheet.png"), ImageFormat.Png);
                }
            }
            finally { Theme.SetMode(mode); Theme.SetAccent(accent); }
        }

        // Renders default, blue, mint, pink and silver at 96, 30 and 16 px on Dark + OLED strips
        public static void WriteAccentPreview(string outPath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var mode = Theme.Mode;
            var accent = Theme.Accent;
            var samples = new (string Name, Color Col)[]
            {
                ("Default", Theme.DefaultAccent),
                ("Blue", Color.FromArgb(76, 168, 255)),
                ("Mint", Color.FromArgb(61, 219, 176)),
                ("Pink", Color.FromArgb(255, 92, 158)),
                ("Silver", Color.FromArgb(200, 200, 200)),
            };
            int[] sizes = { 96, 30, 16 };
            int w = 900, h = 420;
            try
            {
                Theme.SetMode(ThemeMode.Dark);
                using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.FromArgb(24, 24, 26));
                    using (var fH = Theme.UiSemi(13f, 1f))
                    using (var fL = Theme.UiSemi(9.5f, 1f))
                    using (var fS = Theme.Ui(8.5f, 1f))
                    {
                        TextRenderer.DrawText(g, "Blend logo — default & accent previews (96, 30, 16 px)", fH, new Rectangle(24, 16, w - 48, 28), Theme.Text, Ux.L);
                        int colW = (w - 48) / samples.Length;
                        for (int i = 0; i < samples.Length; i++)
                        {
                            var sp = samples[i];
                            Theme.SetAccent(sp.Col);
                            int cx = 24 + i * colW;
                            var card = new Rectangle(cx + 6, 56, colW - 12, h - 76);
                            Theme.Fill(g, card, Theme.Card, 10);
                            TextRenderer.DrawText(g, sp.Name, fL, new Rectangle(card.X, card.Y + 12, card.Width, 22), Theme.Text, Ux.C);
                            TextRenderer.DrawText(g, Theme.Hex(sp.Col), fS, new Rectangle(card.X, card.Y + 34, card.Width, 18), Theme.Dim, Ux.C);
                            // Accent swatch pill with contrast ink sample
                            var pill = new Rectangle(card.X + (card.Width - 68) / 2, card.Y + 58, 68, 22);
                            Theme.Fill(g, pill, Theme.Accent, 11);
                            TextRenderer.DrawText(g, "Accent", fS, pill, Theme.Ink, Ux.C);

                            int y = card.Y + 96;
                            foreach (int sz in sizes)
                            {
                                using (var tile = Logo.Render(sz))
                                    g.DrawImageUnscaled(tile, card.X + (card.Width - sz) / 2, y);
                                TextRenderer.DrawText(g, sz + " px", fS, new Rectangle(card.X, y + sz + 4, card.Width, 16), Theme.Dim, Ux.C);
                                y += sz + 28;
                            }
                        }
                    }
                    bmp.Save(outPath, ImageFormat.Png);
                }
            }
            finally { Theme.SetMode(mode); Theme.SetAccent(accent); }
        }

        public void Dispose() { g.Dispose(); bmp.Dispose(); }
    }
}
