using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Blend
{
    // Splits text into runs for drawing with two fonts: Arabic letters in Noto Sans Arabic,
    // everything else in Lexend (Noto Sans Arabic has no Latin letters). Each run also gets a
    // direction, and VisualOrder puts the runs left to right the way Windows' bidi algorithm would
    // for one line of plain text. Pure logic, tested off Windows.
    static class Bidi
    {
        public struct Run
        {
            public int Start, Length;
            public bool Arabic;   // draw with the Arabic font
            public bool Rtl;      // reads right to left
            public string Of(string t) => t.Substring(Start, Length);
            public override string ToString() => (Arabic ? "A" : "L") + (Rtl ? "<" : ">") + Start + "+" + Length;
        }

        // Drawn with Noto Sans Arabic (Unicode Arabic blocks + Presentation Forms)
        public static bool IsArabic(char c) =>
            (c >= '\u0600' && c <= '\u06FF') || (c >= '\u0750' && c <= '\u077F') || (c >= '\u08A0' && c <= '\u08FF')
            || (c >= '\uFB50' && c <= '\uFDFF') || (c >= '\uFE70' && c <= '\uFEFF');

        static bool IsRtlLetter(char c) => IsArabic(c) || (c >= '\u0590' && c <= '\u05FF') || (c >= '\uFB1D' && c <= '\uFB4F');

        // 1 = strong left to right, -1 = strong right to left, 0 = neutral (spaces, punctuation, symbols)
        static int Strong(char c)
        {
            if (IsRtlLetter(c)) return IsArabic(c) && !char.IsLetterOrDigit(c) && !IsArabicMark(c) ? 0 : -1;
            if (char.IsLetterOrDigit(c)) return 1;
            return 0;
        }

        static bool IsArabicMark(char c) => char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;

        public static bool HasArabic(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            foreach (char c in t) if (IsArabic(c)) return true;
            return false;
        }

        public static bool HasRtl(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            foreach (char c in t) if (IsRtlLetter(c)) return true;
            return false;
        }

        // The paragraph reads right to left when its first strong letter does
        public static bool RtlParagraph(string t)
        {
            if (string.IsNullOrEmpty(t)) return false;
            foreach (char c in t)
            {
                if (IsRtlLetter(c) && Strong(c) < 0) return true;
                if (char.IsLetter(c)) return false;
            }
            return false;
        }

        public static List<Run> Runs(string t, out bool rtl)
        {
            rtl = RtlParagraph(t);
            var runs = new List<Run>();
            if (string.IsNullOrEmpty(t)) return runs;
            int n = t.Length;
            var dir = new int[n];
            for (int i = 0; i < n; i++) dir[i] = Strong(t[i]);
            int para = rtl ? -1 : 1;
            for (int i = 0; i < n;)
            {
                if (dir[i] != 0) { i++; continue; }
                int j = i;
                while (j < n && dir[j] == 0) j++;
                int before = i > 0 ? dir[i - 1] : para, after = j < n ? dir[j] : para;
                int d = before == after ? before : para;
                for (int k = i; k < j; k++) dir[k] = d;
                i = j;
            }
            var arabic = new bool[n];
            for (int i = 0; i < n; i++)
            {
                char c = t[i];
                if (IsArabic(c)) arabic[i] = true;
                else if (c == ' ' && dir[i] < 0) arabic[i] = true;
            }
            int start = 0;
            for (int i = 1; i <= n; i++)
            {
                bool cut = i == n || arabic[i] != arabic[start] || (dir[i] < 0) != (dir[start] < 0);
                if (!cut) continue;
                if (i < n && char.IsLowSurrogate(t[i])) continue;
                runs.Add(new Run { Start = start, Length = i - start, Arabic = arabic[start], Rtl = dir[start] < 0 });
                start = i;
            }
            return runs;
        }

        // The runs from left to right on screen (Unicode bidi rule L2 with levels 0-2)
        public static List<Run> VisualOrder(List<Run> logical, bool rtl)
        {
            var runs = new List<Run>(logical);
            var lv = new List<int>(runs.Count);
            foreach (var r in runs) lv.Add(rtl ? (r.Rtl ? 1 : 2) : (r.Rtl ? 1 : 0));
            int max = 0;
            foreach (int l in lv) max = Math.Max(max, l);
            for (int level = max; level >= 1; level--)
            {
                for (int i = 0; i < runs.Count;)
                {
                    if (lv[i] < level) { i++; continue; }
                    int j = i;
                    while (j < runs.Count && lv[j] >= level) j++;
                    runs.Reverse(i, j - i);
                    lv.Reverse(i, j - i);
                    i = j;
                }
            }
            return runs;
        }

        // The first n characters, never splitting a surrogate pair, without trailing spaces
        public static string Prefix(string t, int n)
        {
            n = Math.Max(0, Math.Min(n, t.Length));
            if (n > 0 && n < t.Length && char.IsLowSurrogate(t[n])) n--;
            return t.Substring(0, n).TrimEnd();
        }
    }

    // Grayscale antialiased text on native controls (TextBox) via ANTIALIASED_QUALITY HFONT, matching Pulp.
    static class Crisp
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public class LOGFONT
        {
            public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
            public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName;
        }

        [DllImport("gdi32.dll", CharSet = CharSet.Auto)] static extern IntPtr CreateFontIndirect([In] LOGFONT lf);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        const int WM_SETFONT = 0x0030;
        const byte ANTIALIASED_QUALITY = 4;

        public static void ApplyFont(Control c, ref IntPtr hfont)
        {
            if (c == null || c.IsDisposed || !c.IsHandleCreated || c.Font == null) return;
            try
            {
                var lf = new LOGFONT();
                c.Font.ToLogFont(lf);
                lf.lfQuality = ANTIALIASED_QUALITY;
                IntPtr h = CreateFontIndirect(lf);
                if (h == IntPtr.Zero) return;
                SendMessage(c.Handle, WM_SETFONT, h, (IntPtr)1);
                Free(ref hfont);
                hfont = h;
            }
            catch { }
        }

        public static void Free(ref IntPtr hfont)
        {
            if (hfont == IntPtr.Zero) return;
            try { DeleteObject(hfont); } catch { }
            hfont = IntPtr.Zero;
        }
    }

    // One line of mixed Latin + Arabic text drawn with grayscale antialiasing, Noto Sans Arabic for Arabic runs,
    // and NoClipping so tall glyphs and diacritics never clip.
    static class MixedText
    {
        const TextFormatFlags Base = TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform
            | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding
            | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping;
        const TextFormatFlags Measure = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        sealed class Piece { public string Text; public bool Arabic, Rtl; public int X, W; }
        sealed class Line { public readonly List<Piece> Pieces = new List<Piece>(); public bool Rtl; public int Width; }

        static readonly Dictionary<string, Line> cache = new Dictionary<string, Line>();

        public static void Draw(Graphics g, string text, Font latinFont, Rectangle r, Color c, bool rightAlignWhenLtr = false)
        {
            if (g == null || string.IsNullOrEmpty(text) || latinFont == null || r.Width <= 0) return;
            Theme.Crisp(g);
            if (!Bidi.HasRtl(text))
            {
                var align = rightAlignWhenLtr ? TextFormatFlags.Right : TextFormatFlags.Left;
                TextRenderer.DrawText(g, text, latinFont, r, c, Base | align | TextFormatFlags.EndEllipsis);
                return;
            }
            float px = latinFont.Unit == GraphicsUnit.Pixel ? latinFont.Size : latinFont.SizeInPoints * 96f / 72f;
            var ar = Theme.UiArabicPx(px, latinFont.Bold);
            var line = Get(g, text, latinFont, ar, r.Width);
            int x0 = (line.Rtl || rightAlignWhenLtr) ? Math.Max(r.X, r.Right - line.Width) : r.X;
            foreach (var p in line.Pieces)
            {
                var pr = new Rectangle(x0 + p.X, r.Y, p.W, r.Height);
                TextRenderer.DrawText(g, p.Text, p.Arabic ? ar : latinFont, pr, c,
                    Base | (p.Rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left));
            }
        }

        static Line Get(Graphics g, string text, Font lat, Font ar, int width)
        {
            string key = text + "\u0001" + lat.Name + lat.Size.ToString("0.##", CultureInfo.InvariantCulture) + (lat.Bold ? "b" : "r") + "\u0001" + width;
            if (cache.TryGetValue(key, out var hit)) return hit;
            var line = Build(g, text, lat, ar);
            if (line.Width > width)
            {
                int lo = 0, hi = text.Length - 1;
                Line best = Build(g, "\u2026", lat, ar);
                while (lo <= hi)
                {
                    int mid = (lo + hi) / 2;
                    var l = Build(g, Bidi.Prefix(text, mid) + "\u2026", lat, ar);
                    if (l.Width <= width) { best = l; lo = mid + 1; } else hi = mid - 1;
                }
                best.Rtl = line.Rtl;
                line = best;
            }
            if (cache.Count > 600) cache.Clear();
            cache[key] = line;
            return line;
        }

        static Line Build(Graphics g, string text, Font lat, Font ar)
        {
            var line = new Line();
            var runs = Bidi.VisualOrder(Bidi.Runs(text, out bool rtl), rtl);
            line.Rtl = rtl;
            int x = 0;
            foreach (var run in runs)
            {
                string s = run.Of(text);
                var f = run.Arabic ? ar : lat;
                int w = TextRenderer.MeasureText(g, s, f, new Size(int.MaxValue, int.MaxValue), Measure | (run.Rtl ? TextFormatFlags.RightToLeft : 0)).Width;
                if (s.Trim().Length == 0)
                    w = Math.Max(w, TextRenderer.MeasureText(g, "x" + s + "x", f, Size.Empty, Measure).Width - TextRenderer.MeasureText(g, "xx", f, Size.Empty, Measure).Width);
                line.Pieces.Add(new Piece { Text = s, Arabic = run.Arabic, Rtl = run.Rtl, X = x, W = w });
                x += w;
            }
            line.Width = x;
            return line;
        }
    }
}
