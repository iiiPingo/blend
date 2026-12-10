using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // The pieces the stream window's My List tab and Sources tab share: the poster grid's measurements and card, the search bar, and the
    // filter pills. One drawing each, so the two tabs always look the same.
    static class StreamUi
    {
        public const TextFormatFlags TitleWrapFlags =
            TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak |
            TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
            TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

        const TextFormatFlags SingleClipL =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding |
            TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform;

        static int S(float s, float v) => (int)Math.Round(v * s);

        public static int Measure(string text, Font font) =>
            TextRenderer.MeasureText(text ?? "", font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;

        // two lines of title text, as tall as the title font needs
        public static int TitleLineHeight(Font fTitle, float s) =>
            Math.Max(S(s, 18), TextRenderer.MeasureText("Ay", fTitle, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Height);

        // ---------------------------------------------------------------- the poster grid: 3 to 5 columns, 2:3 pictures
        public struct Grid
        {
            public int Gap, Cols, CardW, CardH, ImgH;
        }

        // areaWidth: the width of the list area. Both tabs call this, so a card is the same size in each.
        public static Grid MeasureGrid(int areaWidth, float s, int titleLineH)
        {
            var g = new Grid { Gap = S(s, 12) };
            int availW = Math.Max(S(s, 240), areaWidth - S(s, 12));
            int target = S(s, 156);
            g.Cols = Math.Max(3, Math.Min(5, (availW + g.Gap) / Math.Max(1, target + g.Gap)));
            g.CardW = Math.Max(S(s, 100), (availW - (g.Cols - 1) * g.Gap) / g.Cols);
            int innerW = Math.Max(S(s, 70), g.CardW - S(s, 12));
            g.ImgH = (int)Math.Round(innerW * 1.5f);
            g.CardH = S(s, 6) + g.ImgH + S(s, 7) + titleLineH * 2 + S(s, 8);
            return g;
        }

        // one card: the picture (or the title's first letters), a slim progress bar, the "watched / total" pill, the title
        public static void DrawPosterCard(Graphics g, float s, Rectangle r, Grid grid, int titleLineH, string title, Image poster,
            string progressLabel, float progressFraction, bool rewatch, bool hover, bool pressed, Font fHeading, Font fTitle, Font fBadge)
        {
            int lift = hover && !pressed ? S(s, 2) : 0;
            var dr = new Rectangle(r.X, r.Y - lift, r.Width, r.Height);
            Surface.DrawElevatedCard(g, dr, S(s, 10), s, hover ? 1f : 0f, pressed ? 1f : 0f);

            var pr = new Rectangle(dr.X + S(s, 6), dr.Y + S(s, 6), Math.Max(S(s, 20), dr.Width - S(s, 12)), grid.ImgH);
            var state = g.Save();
            using (var clipPath = Theme.Round(pr, S(s, 7)))
            {
                g.SetClip(clipPath, CombineMode.Intersect);
                if (poster != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(poster, pr);
                }
                else
                {
                    g.FillRectangle(Theme.Brush(Theme.CardSoft), pr);
                    string t = title ?? "";
                    string abbr = t.Length >= 2 ? t.Substring(0, 2).ToUpperInvariant() : "AN";
                    TextRenderer.DrawText(g, abbr, fHeading, pr, Theme.Dim, Ux.C);
                }

                // slim accent progress bar along the bottom edge of the picture
                if (progressFraction > 0f)
                {
                    int barH = Math.Max(S(s, 3), 3);
                    g.FillRectangle(Theme.Brush(Theme.PosterShade), new Rectangle(pr.X, pr.Bottom - barH, pr.Width, barH));
                    int fillW = Math.Max(barH, (int)Math.Round(pr.Width * Math.Max(0f, Math.Min(1f, progressFraction))));
                    g.FillRectangle(Theme.Brush(Theme.Accent), new Rectangle(pr.X, pr.Bottom - barH, fillW, barH));
                }
            }
            g.Restore(state);

            Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1, pr.Height - 1),
                hover ? Theme.BorderHover : (Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.PosterHairline), S(s, 7), Math.Max(1, s));

            // top-right dark translucent progress pill
            int ph = S(s, 20);
            var progR = Rectangle.Empty;
            if (!string.IsNullOrEmpty(progressLabel))
            {
                int pw = Measure(progressLabel, fBadge) + S(s, 12);
                progR = new Rectangle(pr.Right - S(s, 6) - pw, pr.Y + S(s, 6), pw, ph);
                Theme.Fill(g, progR, Theme.PosterChip, S(s, 5));
                Theme.Stroke(g, new RectangleF(progR.X + 0.5f, progR.Y + 0.5f, progR.Width - 1, progR.Height - 1), Theme.PosterEdge, S(s, 5), 1f);
                TextRenderer.DrawText(g, progressLabel, fBadge, progR, Theme.Text, Ux.C);
            }

            // top-left Rewatch pill when rewatching
            if (rewatch)
            {
                int rw = Measure("Rewatch", fBadge) + S(s, 12);
                var rwR = new Rectangle(pr.X + S(s, 6), pr.Y + S(s, 6), rw, ph);
                if (progR.IsEmpty || rwR.Right + S(s, 4) < progR.X)
                {
                    Theme.Fill(g, rwR, Color.FromArgb(215, Theme.Mix(Theme.Accent, Color.Black, 0.55f)), S(s, 5));
                    Theme.Stroke(g, new RectangleF(rwR.X + 0.5f, rwR.Y + 0.5f, rwR.Width - 1, rwR.Height - 1), Theme.Accent, S(s, 5), 1f);
                    TextRenderer.DrawText(g, "Rewatch", fBadge, rwR, Theme.Text, Ux.C);
                }
            }

            // a clean 2-line wrapped title underneath (Lexend + Noto Sans Arabic safe)
            var titleR = new Rectangle(dr.X + S(s, 8), pr.Bottom + S(s, 6), Math.Max(S(s, 20), dr.Width - S(s, 16)), titleLineH * 2 + S(s, 2));
            Font titleFont = Bidi.HasArabic(title) ? Theme.UiSemiArabic(9.75f, s) : fTitle;
            TextRenderer.DrawText(g, title ?? "", titleFont, titleR, Theme.Text, TitleWrapFlags);
        }

        // Where the text box sits inside its bar. Lexend rides low in a one-line box, so a box exactly one line tall cut the tails
        // off g, j, p, q and y: it gets a little room underneath and is nudged up to keep the text centred in the bar.
        public static void PlaceInput(TextBox box, Rectangle host, int leftPad, int rightPad, float s)
        {
            box.AutoSize = false;                       // a single-line TextBox snaps back to one line tall while AutoSize is on
            int bh = box.PreferredHeight + S(s, 4);
            int bw = Math.Max(S(s, 60), host.Width - leftPad - rightPad);
            var b = new Rectangle(host.X + leftPad, host.Y + (host.Height - bh) / 2 - S(s, 2), bw, bh);
            if (box.Bounds != b) box.SetBounds(b.X, b.Y, b.Width, b.Height);
        }

        // ---------------------------------------------------------------- search bar and pills
        public static void DrawSearchBar(Graphics g, float s, Rectangle r, TextBox box, string placeholder, Font fBody, Rectangle clearRect, bool hoverClear)
        {
            bool focused = box.Focused;
            float focusT = TextInputs.FocusAmount(box);
            Surface.DrawRecessedField(g, r, S(s, 9), s, 0f, focusT);

            float ix = r.X + S(s, 12), iy = r.Y + r.Height / 2f - S(s, 6);
            using (var pen = new Pen(Motion.Lerp(Theme.Sub, Theme.Accent, focusT), Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, ix, iy, S(s, 9.5f), S(s, 9.5f));
                g.DrawLine(pen, ix + S(s, 8.2f), iy + S(s, 8.2f), ix + S(s, 12), iy + S(s, 12));
            }

            if (string.IsNullOrEmpty(box.Text) && !focused)
                TextRenderer.DrawText(g, placeholder, fBody, new Rectangle(r.X + S(s, 32), r.Y, r.Width - S(s, 42), r.Height), Theme.Dim, SingleClipL);

            if (!string.IsNullOrEmpty(box.Text))
            {
                if (hoverClear) Theme.Fill(g, clearRect, Theme.CardHi, clearRect.Height / 2f);
                float cx = clearRect.X + clearRect.Width / 2f, cy = clearRect.Y + clearRect.Height / 2f, rad = S(s, 3.8f);
                using (var pen = new Pen(hoverClear ? Theme.Text : Theme.Sub, Math.Max(1.4f, 1.5f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, cx - rad, cy - rad, cx + rad, cy + rad);
                    g.DrawLine(pen, cx + rad, cy - rad, cx - rad, cy + rad);
                }
            }
        }

        // a rounded tick box, for the season-pack picker's rows
        public static void DrawCheckBox(Graphics g, float s, Rectangle r, bool on, bool hover)
        {
            if (on) Theme.Fill(g, r, Theme.Accent, S(s, 5));
            else
            {
                Theme.Fill(g, r, hover ? Theme.CardHover : Theme.Card, S(s, 5));
                Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1),
                    hover ? Theme.Accent : Theme.Border, S(s, 5), Math.Max(1, s));
                return;
            }
            using (var pen = new Pen(Theme.Ink, Math.Max(1.6f, 1.8f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[]
                {
                    new PointF(r.X + r.Width * 0.26f, r.Y + r.Height * 0.52f),
                    new PointF(r.X + r.Width * 0.43f, r.Y + r.Height * 0.69f),
                    new PointF(r.X + r.Width * 0.75f, r.Y + r.Height * 0.33f),
                });
        }

        // the segmented switcher's pill (MAL / AniList, and the Sources language filter)
        public static void DrawFilterPill(Graphics g, float s, Rectangle r, string text, bool active, bool hover, Font fSmall)
        {
            if (active) Theme.Fill(g, r, Theme.Accent, S(s, 6));
            else if (hover) Theme.Fill(g, r, Theme.CardHi, S(s, 6));
            TextRenderer.DrawText(g, text, fSmall, r, active ? Theme.Ink : Theme.Sub, Ux.C);
        }

        // the status pill (Watching 12 ...) and the source pills
        public static void DrawStatusPill(Graphics g, float s, Rectangle pr, string text, bool active, bool hover, Font fSmall)
        {
            if (active)
                Theme.FillAccent(g, pr, S(s, 7), hover ? 1f : 0f, 0f, topHighlight: true);
            else
            {
                Theme.Fill(g, pr, hover ? Theme.CardHover : Theme.Card, S(s, 7));
                Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1, pr.Height - 1),
                    Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(s, 7), Math.Max(1, s));
            }
            TextRenderer.DrawText(g, text, fSmall, pr, active ? Theme.Ink : Theme.Sub, Ux.C);
        }
    }
}
