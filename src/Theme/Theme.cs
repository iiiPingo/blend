using System;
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
            Ink = ContrastInk(c);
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

        // ---------------------------------------------------------------- drawing helpers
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
            if (r.Width < 1 || r.Height < 1) return;
            using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p);
        }

        public static void Stroke(Graphics g, RectangleF r, Color c, float rad, float w = 1)
        {
            if (c.IsEmpty) return;
            using (var p = Round(r, rad)) using (var pen = new Pen(c, w)) g.DrawPath(pen, p);
        }

        public static void Disc(Graphics g, PointF c, float r, Color col)
        {
            using (var b = new SolidBrush(col)) g.FillEllipse(b, c.X - r, c.Y - r, 2 * r, 2 * r);
        }

        public static void Glyph(Graphics g, string glyph, Font f, Rectangle r, Color c) => TextRenderer.DrawText(g, glyph, f, r, c, Ux.C);
    }

    enum ThemeMode { Dark, Oled }

    sealed class Palette
    {
        public ThemeMode Mode;
        public Color Bg, Bar, Card, CardSoft, CardHi, CardHover, Border, Hairline, Text, Sub, Dim, Track, Red, MenuBack, MenuHi;

        static Color G(int v) => Color.FromArgb(v, v, v);
        static Color H(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        public static readonly Palette Dark = new Palette
        {
            Mode = ThemeMode.Dark,
            Bg = G(32), Bar = G(27), Card = G(45), CardSoft = G(39), CardHi = G(52), CardHover = G(58), Border = G(62), Hairline = Color.Empty,
            Text = G(242), Sub = G(170), Dim = G(120), Track = G(88), Red = Color.FromArgb(240, 96, 96), MenuBack = G(40), MenuHi = G(60),
        };

        public static readonly Palette Oled = new Palette
        {
            Mode = ThemeMode.Oled,
            Bg = H(0x000000), Bar = H(0x000000), Card = H(0x131316), CardSoft = H(0x0D0D10), CardHi = H(0x1A1A1E), CardHover = H(0x202026),
            Border = H(0x1F1F24), Hairline = H(0x1F1F24), Text = G(242), Sub = G(170), Dim = G(120), Track = H(0x2A2A30),
            Red = Color.FromArgb(240, 96, 96), MenuBack = H(0x0D0D10), MenuHi = H(0x1C1C21),
        };
    }

    // Lexend, built into the exe (same loader as Minibar / Fizz)
    static class AppFonts
    {
        public static FontFamily Medium, Bold;
        static readonly System.Drawing.Text.PrivateFontCollection[] pfc =
            { new System.Drawing.Text.PrivateFontCollection(), new System.Drawing.Text.PrivateFontCollection() };

        [DllImport("gdi32.dll")] static extern IntPtr AddFontMemResourceEx(IntPtr pb, uint cb, IntPtr pdv, ref uint pcFonts);

        static AppFonts()
        {
            try
            {
                bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var names = new[] { "fonts.Lexend-Medium.ttf", "fonts.Lexend-Bold.ttf" };
                for (int i = 0; i < names.Length; i++)
                {
                    byte[] data;
                    using (var st = typeof(AppFonts).Assembly.GetManifestResourceStream(names[i]))
                    {
                        if (st == null) return;
                        data = new byte[st.Length];
                        int read = 0;
                        while (read < data.Length) { int n = st.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                    }
                    IntPtr mem = Marshal.AllocCoTaskMem(data.Length);   // never freed: GDI and GDI+ read from it
                    Marshal.Copy(data, 0, mem, data.Length);
                    pfc[i].AddMemoryFont(mem, data.Length);
                    if (windows)
                    {
                        uint count = 0;
                        if (AddFontMemResourceEx(mem, (uint)data.Length, IntPtr.Zero, ref count) == IntPtr.Zero) return;
                    }
                }
                if (pfc[0].Families.Length == 0 || pfc[1].Families.Length == 0) return;
                Medium = pfc[0].Families[0];
                Bold = pfc[1].Families[0];
            }
            catch { Medium = Bold = null; }
        }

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
