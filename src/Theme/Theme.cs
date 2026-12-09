using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // Dark and OLED only (no Light mode). Values match Minibar's palettes so the family looks the same.
    static class Theme
    {
        public static Palette P { get; private set; } = Palette.Dark;
        public static ThemeMode Mode => P.Mode;

        public static Color Bg => P.Bg;
        public static Color Bar => P.Bar;             // the control bar under the video
        public static Color Card => P.Card;
        public static Color CardSoft => P.CardSoft;
        public static Color CardHi => P.CardHi;
        public static Color CardHover => P.CardHover;
        public static Color Border => P.Border;
        public static Color Hairline => P.Hairline;   // empty on Dark

        // overlays drawn on top of posters and thumbnails: the same in Dark and OLED, since they sit on a picture, not on the theme
        public static readonly Color PosterShade = Color.FromArgb(160, 0, 0, 0);        // the strip behind a poster's text
        public static readonly Color PosterHoverShade = Color.FromArgb(72, 0, 0, 0);    // a hovered poster or thumbnail
        public static readonly Color PosterChip = Color.FromArgb(204, 14, 14, 18);      // a small pill on a poster (progress, badge)
        public static readonly Color PosterPlay = Color.FromArgb(140, 14, 14, 18);      // the round play button before hover
        public static readonly Color PosterEdge = Color.FromArgb(48, 255, 255, 255);    // the thin outline of a pill on a poster
        public static readonly Color PosterHairline = Color.FromArgb(40, 255, 255, 255); // a poster's outline where the theme has no hairline
        public static Color Text => P.Text;
        public static Color Sub => P.Sub;
        public static Color Dim => P.Dim;
        public static Color Track => P.Track;
        public static Color Red => P.Red;
        public static Color MenuBack => P.MenuBack;
        public static Color MenuHi => P.MenuHi;
        public static Color Video => Color.Black;     // behind the picture, both themes
        public static readonly Color CloseRed = Color.FromArgb(196, 43, 28);   // the close button under the mouse
        public static Color Ink { get; private set; } = ContrastInk(DefaultAccent);   // readable text on an accent fill

        // Blend's default accent is dark grey-blue to match its existing logo; sky blue and the other presets stay available
        public static readonly Color DefaultAccent = Color.FromArgb(107, 130, 158);   // #6B829E
        public static Color Accent { get; private set; } = DefaultAccent;
        public static Color AccentHover { get; private set; } = Mix(DefaultAccent, Color.White, 0.22f);
        public static Color AccentSoft { get; private set; } = Color.FromArgb(40, DefaultAccent);

        // Depth & smoked-glass tokens derived from the active accent and theme surface
        public static Color TopHighlight => P.TopHighlight;
        public static Color GlassTop => P.GlassTop;
        public static Color GlassBottom => P.GlassBottom;
        public static Color GlassRimTop => P.GlassRimTop;
        public static Color GlassRimBottom => P.GlassRimBottom;
        public static Color CardTop => P.CardTop;
        public static Color CardBottom => P.CardBottom;
        public static Color FieldTop => P.FieldTop;
        public static Color FieldBottom => P.FieldBottom;
        public static Color TopHighlightAccent { get; private set; } = Color.FromArgb(48, 255, 255, 255);
        public static Color Shadow => P.Shadow;
        public static Color ShadowSoft => P.ShadowSoft;
        public static Color CardPress => P.CardPress;
        public static Color BorderHover => P.BorderHover;
        public static Color AccentTop { get; private set; } = Mix(DefaultAccent, Color.White, 0.15f);
        public static Color AccentBottom { get; private set; } = Mix(DefaultAccent, Color.Black, 0.10f);
        public static Color AccentHoverTop { get; private set; } = Mix(Mix(DefaultAccent, Color.White, 0.22f), Color.White, 0.10f);
        public static Color AccentHoverBottom { get; private set; } = Mix(Mix(DefaultAccent, Color.White, 0.22f), Color.Black, 0.08f);
        public static Color AccentPress { get; private set; } = Mix(DefaultAccent, Color.Black, 0.13f);
        public static Color AccentPressTop { get; private set; } = Mix(Mix(DefaultAccent, Color.Black, 0.13f), Color.White, 0.05f);
        public static Color AccentPressBottom { get; private set; } = Mix(Mix(DefaultAccent, Color.Black, 0.13f), Color.Black, 0.11f);
        public static Color AccentGlow { get; private set; } = Color.FromArgb(56, DefaultAccent);
        public static Color FocusGlow { get; private set; } = Color.FromArgb(68, DefaultAccent);
        public static Color KnobGlow { get; private set; } = Color.FromArgb(84, DefaultAccent);
        public static bool IsWin11 => Environment.OSVersion.Version.Build >= 22000;

        public static readonly Color[] Presets =
        {
            DefaultAccent,                      // slate grey-blue (Blend default)
            Color.FromArgb(76, 168, 255),       // sky blue
            Color.FromArgb(242, 193, 78),       // honey
            Color.FromArgb(217, 154, 98),       // Echoa cocoa
            Color.FromArgb(61, 219, 176),       // mint
            Color.FromArgb(95, 208, 104),       // Juice green
            Color.FromArgb(255, 138, 61),       // Pulp tangerine
            Color.FromArgb(208, 100, 74),       // Pour terracotta
            Color.FromArgb(242, 95, 92),        // cherry red
            Color.FromArgb(255, 92, 158),       // Fizz pink
            Color.FromArgb(176, 124, 255),      // ube
            Color.FromArgb(200, 200, 200),      // silver
        };

        public static ThemeMode ParseMode(string s) => (s ?? "").Trim().Equals("oled", StringComparison.OrdinalIgnoreCase) ? ThemeMode.Oled : ThemeMode.Dark;
        public static string ModeName(ThemeMode m) => m == ThemeMode.Oled ? "oled" : "dark";
        public static void SetMode(ThemeMode m) => P = m == ThemeMode.Oled ? Palette.Oled : Palette.Dark;

        // Picks dark or light ink with the highest WCAG contrast ratio on top of bg
        public static Color ContrastInk(Color bg)
        {
            double Lin(int ch)
            {
                double v = ch / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            double lum = 0.2126 * Lin(bg.R) + 0.7152 * Lin(bg.G) + 0.0722 * Lin(bg.B);
            return lum > 0.179 ? Color.FromArgb(22, 22, 22) : Color.FromArgb(245, 245, 245);
        }

        public static void SetAccent(Color c)
        {
            c = Color.FromArgb(255, c.R, c.G, c.B);
            Accent = c;
            AccentHover = Mix(c, Color.White, 0.22f);
            AccentSoft = Color.FromArgb(40, c);
            AccentTop = Mix(c, Color.White, 0.15f);
            AccentBottom = Mix(c, Color.Black, 0.10f);
            AccentHoverTop = Mix(AccentHover, Color.White, 0.10f);
            AccentHoverBottom = Mix(AccentHover, Color.Black, 0.08f);
            AccentPress = Mix(c, Color.Black, 0.13f);
            AccentPressTop = Mix(AccentPress, Color.White, 0.05f);
            AccentPressBottom = Mix(AccentPress, Color.Black, 0.11f);
            AccentGlow = Color.FromArgb(56, c);
            FocusGlow = Color.FromArgb(68, c);
            KnobGlow = Color.FromArgb(84, c);
            Ink = ContrastInk(c);
            TopHighlightAccent = Color.FromArgb(Ink.R < 128 ? 56 : 44, 255, 255, 255);
            Logo.SetColours(c);
        }

        public static Color Mix(Color a, Color b, float t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        public static string Hex(Color c) => "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2");

        public static bool TryHex(string s, out Color c)
        {
            c = DefaultAccent;
            s = (s ?? "").Trim().TrimStart('#');
            if (s.Length != 6 || !int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out int v)) return false;
            c = Color.FromArgb(255, (v >> 16) & 255, (v >> 8) & 255, v & 255);
            return true;
        }

        public static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

        // Windows 11 title bar: dark caption buttons, caption colour, border
        public static void ApplyTitleBar(IntPtr h)
        {
            if (h == IntPtr.Zero) return;
            try
            {
                int dark = 1;
                Dwm(h, 20, ref dark, 4);
                int cap = Mode == ThemeMode.Oled ? 0 : ColorRef(Bar);
                int border = Mode == ThemeMode.Oled ? ColorRef(Hairline) : unchecked((int)0xFFFFFFFF);
                int text = unchecked((int)0xFFFFFFFF);
                Dwm(h, 35, ref cap, 4);
                Dwm(h, 34, ref border, 4);
                Dwm(h, 36, ref text, 4);
            }
            catch { }
        }

        public static void RoundCorners(IntPtr h, Color border)
        {
            try
            {
                int round = 2;   // DWMWCP_ROUND
                Dwm(h, 33, ref round, 4);
                int b = ColorRef(border);
                Dwm(h, 34, ref b, 4);
            }
            catch { }
        }

        // Floating surface chrome: Windows 11 DWM rounded corners + soft native shadow,
        // with a clean rounded Region fallback on Windows 10.
        public static void ApplyFloatingSurface(Form form, Color border, float radiusPx)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            RoundCorners(form.Handle, border);
            if (!IsWin11)
            {
                try
                {
                    if (form.Width > 0 && form.Height > 0)
                    {
                        using (var p = Round(new RectangleF(0, 0, form.Width, form.Height), radiusPx))
                            form.Region = new Region(p);
                    }
                }
                catch { }
            }
        }

        // the main window's edge: square with no border in fullscreen, Windows 11 rounding otherwise
        public static void WindowEdge(IntPtr h, bool fullscreen)
        {
            if (h == IntPtr.Zero) return;
            try
            {
                int corner = fullscreen ? 1 : 0;   // DWMWCP_DONOTROUND : DWMWCP_DEFAULT
                Dwm(h, 33, ref corner, 4);
                int border = fullscreen ? unchecked((int)0xFFFFFFFE) : Mode == ThemeMode.Oled ? ColorRef(Hairline) : ColorRef(Border);
                Dwm(h, 34, ref border, 4);
            }
            catch { }
        }

        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")] static extern int Dwm(IntPtr h, int attr, ref int value, int size);

        // ---------------------------------------------------------------- fonts
        public static readonly string IconFont = FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
        static readonly string UiFamily = FontExists("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

        public static Font Ui(float size) => Ui(size, Dpi.Primary);
        public static Font UiSemi(float size) => UiSemi(size, Dpi.Primary);
        public static Font Icons(float size) => Icons(size, Dpi.Primary);

        public static Font Ui(float pt, float scale)
        {
            float px = Math.Max(6f, pt * 96f / 72f * scale);
            return AppFonts.MakePx(AppFonts.Medium, px, false) ?? new Font(UiFamily, px, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        public static Font UiSemi(float pt, float scale)
        {
            float px = Math.Max(6f, pt * 96f / 72f * scale);
            return AppFonts.MakePx(AppFonts.Bold, px, true) ?? new Font(UiFamily, px, FontStyle.Bold, GraphicsUnit.Pixel);
        }

        public static Font Icons(float pt, float scale)
        {
            float px = Math.Max(6f, pt * 96f / 72f * scale);
            return new Font(IconFont, px, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        // Shared cached Noto Sans Arabic fonts (never dispose what this returns)
        static readonly Dictionary<string, Font> arabicCache = new Dictionary<string, Font>();

        public static Font UiArabic(float pt, float scale) => UiArabicPx(Math.Max(6f, pt * 96f / 72f * scale), false);
        public static Font UiSemiArabic(float pt, float scale) => UiArabicPx(Math.Max(6f, pt * 96f / 72f * scale), true);

        public static Font UiArabicPx(float px, bool bold)
        {
            float qpx = Math.Max(6f, (float)Math.Round(px * 4f) / 4f);
            string key = (bold ? "b" : "m") + qpx.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            lock (arabicCache)
            {
                if (arabicCache.TryGetValue(key, out var cached)) return cached;
                var fam = bold ? AppFonts.ArabicBold : AppFonts.ArabicMedium;
                var f = AppFonts.MakePx(fam, qpx, bold) ?? new Font(UiFamily, qpx, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                arabicCache[key] = f;
                return f;
            }
        }

        // Grayscale antialiased text (no ClearType colour fringes on dark surfaces)
        public static void Crisp(Graphics g)
        {
            if (g != null) g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }

        // Segoe Fluent Icons glyphs
        public const string GPlay = "", GPause = "", GVolume = "", GMute = "", GCamera = "",
            GSettings = "", GCrop = "", GCompare = "", GOpen = "", GRefresh = "", GCheck = "",
            GCut = "\uE8C6";

        public const string GMinimize = "", GMaximize = "", GRestore = "", GClose = "",
            GFull = "", GExitFull = "", GAudio = "", GSubs = "", GMore = "", GSkip = "",
            GBack = "", GChevron = "", GQueue = "\uE8FD",
            GUndo = "\uE7A7", GRedo = "\uE7A6", GDelete = "\uE74D", GChevronUp = "\uE70E", GChevronDown = "\uE70D", GZoom = "\uE71E";

        // Keep on top / mini-player: the same two-window mark Pour and Pulp draw (16-unit grid)
        public static void DrawOnTopIcon(Graphics g, RectangleF box, Color c, float scale)
        {
            float u = Math.Min(box.Width, box.Height) / 16f;
            float x = box.X + (box.Width - 16 * u) / 2, y = box.Y + (box.Height - 16 * u) / 2;
            float w = Math.Max(1f, 1.4f * scale);
            Stroke(g, new RectangleF(x + 5.5f * u, y + 1.5f * u, 9 * u, 9 * u), c, 2 * u, w);
            Fill(g, new RectangleF(x + 1.5f * u, y + 5.5f * u, 9 * u, 9 * u), c, 2 * u);
        }

        static bool FontExists(string name)
        {
            try { using (var f = new Font(name, 10)) return f.Name == name; } catch { return false; }
        }

        // ---------------------------------------------------------------- cached GDI+ resources & drawing helpers
        struct GradKey : IEquatable<GradKey>
        {
            public readonly int Top, Bottom, Height;
            public GradKey(int top, int bottom, int height) { Top = top; Bottom = bottom; Height = height; }
            public bool Equals(GradKey o) => Top == o.Top && Bottom == o.Bottom && Height == o.Height;
            public override bool Equals(object obj) => obj is GradKey o && Equals(o);
            public override int GetHashCode()
            {
                unchecked { return ((Top * 397) ^ Bottom) * 397 ^ Height; }
            }
        }

        sealed class CachedGrad : IDisposable
        {
            public readonly LinearGradientBrush Brush;
            public readonly Matrix BaseMatrix;
            public CachedGrad(LinearGradientBrush brush, Matrix baseMatrix) { Brush = brush; BaseMatrix = baseMatrix; }
            public void Dispose() { BaseMatrix.Dispose(); Brush.Dispose(); }
        }

        static readonly Dictionary<int, SolidBrush> brushCache = new Dictionary<int, SolidBrush>();
        static readonly Dictionary<long, Pen> penCache = new Dictionary<long, Pen>();
        static readonly Dictionary<GradKey, CachedGrad> gradCache = new Dictionary<GradKey, CachedGrad>();

        public static SolidBrush Brush(Color c)
        {
            int key = c.ToArgb();
            if (!brushCache.TryGetValue(key, out var b))
            {
                if (brushCache.Count > 128)
                {
                    foreach (var v in brushCache.Values) v.Dispose();
                    brushCache.Clear();
                }
                b = new SolidBrush(c);
                brushCache[key] = b;
            }
            return b;
        }

        public static Pen CachedPen(Color c, float w = 1f)
        {
            int w10 = Math.Max(1, (int)Math.Round(w * 10f));
            long key = ((long)(uint)c.ToArgb() << 16) | (uint)(w10 & 0xFFFF);
            if (!penCache.TryGetValue(key, out var p))
            {
                if (penCache.Count > 128)
                {
                    foreach (var v in penCache.Values) v.Dispose();
                    penCache.Clear();
                }
                p = new Pen(c, w10 / 10f);
                penCache[key] = p;
            }
            return p;
        }

        internal static LinearGradientBrush CachedVerticalGrad(Color top, Color bottom, float y, float h)
        {
            int ih = Math.Max(2, (int)Math.Round(h));
            var key = new GradKey(top.ToArgb(), bottom.ToArgb(), ih);
            if (!gradCache.TryGetValue(key, out var entry))
            {
                if (gradCache.Count > 192)
                {
                    foreach (var v in gradCache.Values) v.Dispose();
                    gradCache.Clear();
                }
                var lgb = new LinearGradientBrush(new PointF(0, 0), new PointF(0, ih), top, bottom)
                {
                    WrapMode = WrapMode.TileFlipXY,
                };
                entry = new CachedGrad(lgb, lgb.Transform);
                gradCache[key] = entry;
            }
            entry.Brush.Transform = entry.BaseMatrix;
            entry.Brush.TranslateTransform(0, y, MatrixOrder.Append);
            return entry.Brush;
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d < 1) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Fill(Graphics g, RectangleF r, Color c, float rad)
        {
            if (r.Width < 1 || r.Height < 1 || c.IsEmpty || c.A == 0) return;
            using (var p = Round(r, rad)) g.FillPath(Brush(c), p);
        }

        public static void FillGradient(Graphics g, RectangleF r, Color top, Color bottom, float rad)
        {
            if (r.Width < 1 || r.Height < 1) return;
            if (top.ToArgb() == bottom.ToArgb()) { Fill(g, r, top, rad); return; }
            using (var p = Round(r, rad))
                g.FillPath(CachedVerticalGrad(top, bottom, r.Y, r.Height), p);
        }

        /// <summary>
        /// Fills a rounded rect with Blend's luminous primary accent gradient and directional top specular catch-light,
        /// smoothly blending hover and press states (never used on the seekbar).
        /// </summary>
        public static void FillAccent(Graphics g, RectangleF r, float rad, float hoverT = 0f, float pressT = 0f, bool topHighlight = true)
        {
            Surface.DrawPrimaryAccent(g, r, rad, hoverT, pressT, 1f, topHighlight);
        }

        /// <summary>
        /// Draws a subtle 1px inner top highlight along the top edge of a card, popup, or pill.
        /// </summary>
        public static void DrawTopHighlight(Graphics g, RectangleF r, float rad, Color? color = null)
        {
            if (r.Width < 4 || r.Height < 4) return;
            Color hi = color ?? TopHighlight;
            if (hi.IsEmpty || hi.A == 0) return;
            float inset = Math.Min(rad * 0.65f, r.Width * 0.25f);
            float x1 = r.X + Math.Max(1.5f, inset);
            float x2 = r.Right - Math.Max(1.5f, inset);
            if (x2 <= x1) return;
            var prevMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;
            float y = (float)Math.Round(r.Y + 1f);
            g.DrawLine(CachedPen(hi, 1f), x1, y, x2, y);
            g.SmoothingMode = prevMode;
        }

        /// <summary>
        /// Draws a soft accent focus ring (subtle outer glow + crisp accent border) faded by focusT (0..1).
        /// </summary>
        public static void DrawFocusRing(Graphics g, RectangleF r, float rad, float focusT, float scale)
        {
            if (focusT <= 0.01f || r.Width < 2 || r.Height < 2) return;
            float clamped = Motion.Clamp01(focusT);
            int glowA = (int)Math.Round(FocusGlow.A * clamped);
            if (glowA > 1)
            {
                var outer = RectangleF.Inflate(r, Math.Max(1f, 1.2f * scale), Math.Max(1f, 1.2f * scale));
                Stroke(g, outer, Color.FromArgb(glowA, Accent), rad + Math.Max(1f, 1.2f * scale), Math.Max(2f, 2.4f * scale));
            }
            int edgeA = (int)Math.Round(235 * clamped);
            Stroke(g, r, Color.FromArgb(edgeA, Accent), rad, Math.Max(1f, scale));
        }

        public static void Stroke(Graphics g, RectangleF r, Color c, float rad, float w = 1)
        {
            if (c.IsEmpty || c.A == 0 || r.Width < 1 || r.Height < 1) return;
            using (var p = Round(r, rad)) g.DrawPath(CachedPen(c, w), p);
        }

        public static void Disc(Graphics g, PointF c, float r, Color col)
        {
            if (r <= 0 || col.IsEmpty || col.A == 0) return;
            g.FillEllipse(Brush(col), c.X - r, c.Y - r, 2 * r, 2 * r);
        }

        public static void Glyph(Graphics g, string glyph, Font f, Rectangle r, Color c) => TextRenderer.DrawText(g, glyph, f, r, c, Ux.C);
    }

    enum ThemeMode { Dark, Oled }

    sealed class Palette
    {
        public ThemeMode Mode;
        public Color Bg, Bar, Card, CardSoft, CardHi, CardHover, CardPress, Border, BorderHover, Hairline, Text, Sub, Dim, Track, Red, MenuBack, MenuHi;
        public Color TopHighlight, Shadow, ShadowSoft;
        public Color GlassTop, GlassBottom, GlassRimTop, GlassRimBottom;
        public Color CardTop, CardBottom, FieldTop, FieldBottom;

        static Color G(int v) => Color.FromArgb(v, v, v);
        static Color H(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        public static readonly Palette Dark = new Palette
        {
            Mode = ThemeMode.Dark,
            Bg = G(32), Bar = G(27), Card = G(45), CardSoft = G(39), CardHi = G(52), CardHover = G(58), CardPress = G(37),
            Border = G(62), BorderHover = G(84), Hairline = Color.Empty,
            Text = G(242), Sub = G(170), Dim = G(120), Track = G(88), Red = Color.FromArgb(240, 96, 96), MenuBack = G(40), MenuHi = G(60),
            TopHighlight = Color.FromArgb(20, 255, 255, 255),
            Shadow = Color.FromArgb(136, 0, 0, 0),
            ShadowSoft = Color.FromArgb(48, 0, 0, 0),
            GlassTop = Color.FromArgb(255, 40, 41, 46),
            GlassBottom = Color.FromArgb(255, 22, 23, 27),
            GlassRimTop = Color.FromArgb(45, 255, 255, 255),
            GlassRimBottom = Color.FromArgb(12, 255, 255, 255),
            CardTop = Color.FromArgb(255, 48, 48, 51),
            CardBottom = Color.FromArgb(255, 42, 42, 44),
            FieldTop = Color.FromArgb(255, 26, 26, 28),
            FieldBottom = Color.FromArgb(255, 32, 32, 34),
        };

        public static readonly Palette Oled = new Palette
        {
            Mode = ThemeMode.Oled,
            Bg = H(0x000000), Bar = H(0x000000), Card = H(0x131316), CardSoft = H(0x0D0D10), CardHi = H(0x1A1A1E), CardHover = H(0x202026), CardPress = H(0x0E0E11),
            Border = H(0x1F1F24), BorderHover = H(0x34343D), Hairline = H(0x1F1F24), Text = G(242), Sub = G(170), Dim = G(120), Track = H(0x2A2A30),
            Red = Color.FromArgb(240, 96, 96), MenuBack = H(0x0D0D10), MenuHi = H(0x1C1C21),
            TopHighlight = Color.FromArgb(17, 255, 255, 255),
            Shadow = Color.FromArgb(178, 0, 0, 0),
            ShadowSoft = Color.FromArgb(68, 0, 0, 0),
            GlassTop = Color.FromArgb(255, 23, 23, 28),
            GlassBottom = Color.FromArgb(255, 9, 9, 12),
            GlassRimTop = Color.FromArgb(42, 255, 255, 255),
            GlassRimBottom = Color.FromArgb(11, 255, 255, 255),
            CardTop = Color.FromArgb(255, 22, 22, 27),
            CardBottom = Color.FromArgb(255, 15, 15, 18),
            FieldTop = Color.FromArgb(255, 8, 8, 11),
            FieldBottom = Color.FromArgb(255, 13, 13, 16),
        };
    }

    // Lexend + lazy-loaded Noto Sans Arabic, built into the exe (never installed on Windows)
    static class AppFonts
    {
        public static FontFamily Medium, Bold;
        static readonly System.Drawing.Text.PrivateFontCollection[] pfc =
            { new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection() };

        static readonly object arabicGate = new object();
        static bool arabicLoaded;
        static FontFamily arabicMedium, arabicBold;
        static readonly System.Drawing.Text.PrivateFontCollection[] arabicPfc =
            { new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection() };

        [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pb, uint cb, IntPtr pdv, ref uint pcFonts);

        static FontFamily LoadResource(string resourceName, System.Drawing.Text.PrivateFontCollection target)
        {
            bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            byte[] data;
            using (var st = typeof(AppFonts).Assembly.GetManifestResourceStream(resourceName))
            {
                if (st == null) return null;
                data = new byte[st.Length];
                int read = 0;
                while (read < data.Length) { int n = st.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
            }
            IntPtr mem = Marshal.AllocCoTaskMem(data.Length);   // never freed: GDI and GDI+ read from it
            Marshal.Copy(data, 0, mem, data.Length);
            target.AddMemoryFont(mem, data.Length);
            if (windows)
            {
                uint count = 0;
                try { if (AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, ref count) == IntPtr.Zero) return null; }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
            }
            return target.Families.Length > 0 ? target.Families[0] : null;
        }

        static AppFonts()
        {
            try
            {
                Medium = LoadResource("fonts.Lexend-Medium.ttf", pfc[0]);
                Bold = LoadResource("fonts.Lexend-Bold.ttf", pfc[1]);
                if (Medium == null || Bold == null) Medium = Bold = null;
            }
            catch { Medium = Bold = null; }
        }

        static void EnsureArabic()
        {
            if (arabicLoaded) return;
            lock (arabicGate)
            {
                if (arabicLoaded) return;
                arabicLoaded = true;
                try
                {
                    arabicMedium = LoadResource("fonts.NotoSansArabic-Medium.ttf", arabicPfc[0]);
                    arabicBold = LoadResource("fonts.NotoSansArabic-Bold.ttf", arabicPfc[1]);
                }
                catch { arabicMedium = arabicBold = null; }
            }
        }

        public static FontFamily ArabicMedium { get { EnsureArabic(); return arabicMedium; } }
        public static FontFamily ArabicBold { get { EnsureArabic(); return arabicBold; } }

        public static Font Make(FontFamily f, float size, bool bold)
        {
            if (f == null) return null;
            try
            {
                var want = bold ? FontStyle.Bold : FontStyle.Regular;
                var other = bold ? FontStyle.Regular : FontStyle.Bold;
                var style = f.IsStyleAvailable(want) ? want : f.IsStyleAvailable(other) ? other : (FontStyle?)null;
                return style == null ? null : new Font(f, size, style.Value);
            }
            catch { return null; }
        }

        public static Font MakePx(FontFamily f, float px, bool bold)
        {
            if (f == null) return null;
            try
            {
                var want = bold ? FontStyle.Bold : FontStyle.Regular;
                var other = bold ? FontStyle.Regular : FontStyle.Bold;
                var style = f.IsStyleAvailable(want) ? want : f.IsStyleAvailable(other) ? other : (FontStyle?)null;
                return style == null ? null : new Font(f, px, style.Value, GraphicsUnit.Pixel);
            }
            catch { return null; }
        }
    }
}
