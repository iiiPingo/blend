using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Blend's own title bar, floating over the top of the video: logo, file name, Pin (mini-player / keep on top),
    // Edit video, Settings and the window buttons. Empty space drags the window, a double click maximizes.
    sealed class TopBar : Control
    {
        float s;
        Font fTitle, fIcon, fChrome, fPill;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly HintWindow hint;
        string hover, pressed;
        bool captionDown;
        Point captionOrigin;
        Rectangle downloadPillRect;

        public string Title;                        // null = no video
        public bool Pinned, Mini, Maximized, Fullscreen, StopAfterCurrent;
        public bool ShowEdit = true;                // the film button beside Settings
        public StreamDownloadStatus DownloadStatus = StreamDownloadStatus.Idle;
        public double DownloadPercent;
        public double DownloadBytesPerSec;
        public string DownloadSavedPath;

        public event Action PinToggle, CastScreen, EditVideo, OpenSettings, Minimize, MaximizeToggle, CloseWindow;
        public event Action DownloadCancel, DownloadOpenFolder;
        public event Action<Rectangle> PinMenu;
        public event Action<int> SizeMove;          // a WM_NCHITTEST code: caption drag or a top resize edge
        public event Action<Point> SystemMenu;      // right-click on empty space: screen coords
        public event Action<string> Pressed;        // any press (closes an open popup)

        public TopBar(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = S(BarHeight);
            BuildFonts();
            hint = new HintWindow(scale);
        }

        void BuildFonts()
        {
            fTitle?.Dispose(); fIcon?.Dispose(); fChrome?.Dispose(); fPill?.Dispose();
            fTitle = Theme.UiSemi(9.5f, s);
            fIcon = Theme.Icons(12f, s);
            fChrome = Theme.Icons(7.5f, s);
            fPill = Theme.UiSemi(8.25f, s);
        }

        public void SetDownloadState(StreamDownloadStatus status, double percent, double bytesPerSec, string savedPath = null)
        {
            DownloadStatus = status;
            DownloadPercent = Math.Max(0, Math.Min(100, percent));
            DownloadBytesPerSec = Math.Max(0, bytesPerSec);
            DownloadSavedPath = savedPath;
            Invalidate();
        }

        public void ClearDownloadState()
        {
            if (DownloadStatus == StreamDownloadStatus.Idle && DownloadSavedPath == null) return;
            DownloadStatus = StreamDownloadStatus.Idle;
            DownloadPercent = 0;
            DownloadBytesPerSec = 0;
            DownloadSavedPath = null;
            if (hover == "dl:cancel" || hover == "dl:open") { hover = null; hint.Cancel(); }
            if (pressed == "dl:cancel" || pressed == "dl:open") pressed = null;
            Invalidate();
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            Height = S(BarHeight);
            BuildFonts();
            hint.SetScale(scale);
            Invalidate();
        }

        public const int BarHeight = 44;
        int S(float v) => (int)Math.Round(v * s);

        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }

        void DoLayout()
        {
            hits.Clear();
            downloadPillRect = Rectangle.Empty;
            int w = S(46), r = Width;
            r -= w; hits["close"] = new Rectangle(r, 0, w, Height);
            if (!Mini) { r -= w; hits["max"] = new Rectangle(r, 0, w, Height); }
            r -= w; hits["min"] = new Rectangle(r, 0, w, Height);
            int b = S(36), y = (Height - b) / 2;
            r -= S(8) + b; hits["settings"] = new Rectangle(r, y, b, b);
            if (ShowEdit) { r -= S(2) + b; hits["edit"] = new Rectangle(r, y, b, b); }
            r -= S(2) + b; hits["cast"] = new Rectangle(r, y, b, b);
            r -= S(2) + b; hits["pin"] = new Rectangle(r, y, b, b);

            int pillRightLimit = hits["pin"].X - S(8);
            int minTitleRight = S(44) + S(44);
            int availW = pillRightLimit - minTitleRight;
            int pillH = S(24);
            int pillY = (Height - pillH) / 2;
            const TextFormatFlags MeasureFlags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;

            if (DownloadStatus == StreamDownloadStatus.Downloading && availW >= S(84))
            {
                string txt = StreamDownloader.FormatPillText(DownloadPercent, DownloadBytesPerSec);
                int textW = TextRenderer.MeasureText(txt, fPill, Size.Empty, MeasureFlags).Width;
                int iconW = S(12), cancelSz = S(18);
                int pillW = S(9) + iconW + S(6) + textW + S(5) + cancelSz + S(4);
                if (pillW > availW)
                {
                    txt = ((int)Math.Round(Math.Max(0, Math.Min(100, DownloadPercent)))).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
                    textW = TextRenderer.MeasureText(txt, fPill, Size.Empty, MeasureFlags).Width;
                    pillW = S(9) + iconW + S(6) + textW + S(5) + cancelSz + S(4);
                }
                if (pillW <= availW)
                {
                    downloadPillRect = new Rectangle(pillRightLimit - pillW, pillY, pillW, pillH);
                    hits["dl:cancel"] = new Rectangle(downloadPillRect.Right - S(4) - cancelSz, pillY + (pillH - cancelSz) / 2, cancelSz, cancelSz);
                }
            }
            else if (DownloadStatus == StreamDownloadStatus.Completed && availW >= S(84))
            {
                string txt = "Saved · Open";
                int textW = TextRenderer.MeasureText(txt, fPill, Size.Empty, MeasureFlags).Width;
                int iconW = S(12);
                int pillW = S(10) + iconW + S(6) + textW + S(10);
                if (pillW <= availW)
                {
                    downloadPillRect = new Rectangle(pillRightLimit - pillW, pillY, pillW, pillH);
                    hits["dl:open"] = downloadPillRect;
                }
            }
        }

        public Rectangle DownloadPillRect { get { DoLayout(); return downloadPillRect; } }

        public Rectangle TitleRect
        {
            get
            {
                DoLayout();
                int x = S(44);
                int rightBound = !downloadPillRect.IsEmpty ? downloadPillRect.X - S(8) : hits["pin"].X - S(8);
                return new Rectangle(x, 0, Math.Max(0, rightBound - x), Height);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            DoLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bar);
            if (Theme.Hairline != Color.Empty)
            {
                g.SmoothingMode = SmoothingMode.None;
                using (var p = new Pen(Theme.Hairline)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
                g.SmoothingMode = SmoothingMode.AntiAlias;
            }
            if (DownloadStatus == StreamDownloadStatus.Downloading && Width > 0)
            {
                int stripH = Math.Max(2, S(2));
                g.SmoothingMode = SmoothingMode.None;
                using (var track = new SolidBrush(Color.FromArgb(36, Theme.Accent)))
                    g.FillRectangle(track, 0, 0, Width, stripH);
                double frac = Math.Max(0, Math.Min(100, DownloadPercent)) / 100.0;
                int fillW = frac > 0 ? Math.Max(Math.Max(2, S(3)), (int)Math.Round(Width * frac)) : 0;
                if (fillW > 0)
                {
                    using (var fill = new SolidBrush(Theme.Accent))
                        g.FillRectangle(fill, 0, 0, Math.Min(Width, fillW), stripH);
                }
                g.SmoothingMode = SmoothingMode.AntiAlias;
            }
            int logo = S(22);
            Logo.Draw(g, new RectangleF(S(12), (Height - logo) / 2f, logo, logo));
            var tr = TitleRect;
            if (StopAfterCurrent && tr.Width > S(110))
            {
                using (var fPillStop = Theme.UiSemi(8f, s))
                {
                    string pillText = "Stop after";
                    int pw = TextRenderer.MeasureText(pillText, fPillStop, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(16);
                    var pill = new Rectangle(tr.Right - pw, (Height - S(22)) / 2, pw, S(22));
                    Theme.Fill(g, pill, Theme.AccentSoft, pill.Height / 2f);
                    TextRenderer.DrawText(g, pillText, fPillStop, pill, Theme.Accent, Ux.C);
                    tr = new Rectangle(tr.X, tr.Y, Math.Max(0, tr.Width - pw - S(8)), tr.Height);
                }
            }
            TextRenderer.DrawText(g, Title ?? "Blend", fTitle, tr, Title == null ? Theme.Sub : Theme.Text, Ux.L);

            if (!downloadPillRect.IsEmpty)
                DrawDownloadPill(g, downloadPillRect);

            // Pin: Pour / Pulp's button. Off = dim icon, on = accent gradient fill with a dark icon
            var pr = hits["pin"];
            var box = Rectangle.Inflate(pr, -S(3), -S(3));
            if (Pinned) Theme.FillAccent(g, box, S(8), hover == "pin" ? 1f : 0f, pressed == "pin" ? 1f : 0f, topHighlight: true);
            else if (hover == "pin" || pressed == "pin") Theme.Fill(g, box, pressed == "pin" ? Theme.CardPress : Theme.CardHi, S(8));
            float ib = S(16);
            Theme.DrawOnTopIcon(g, new RectangleF(pr.X + (pr.Width - ib) / 2f, pr.Y + (pr.Height - ib) / 2f, ib, ib), Pinned ? Theme.Ink : hover == "pin" ? Theme.Text : Theme.Sub, s);

            var cr = hits["cast"];
            if (hover == "cast" || pressed == "cast") Theme.Fill(g, Rectangle.Inflate(cr, -S(3), -S(3)), pressed == "cast" ? Theme.CardHover : Theme.CardHi, S(8));
            DrawCastIcon(g, cr, Color.White);

            if (hits.TryGetValue("edit", out var er))
            {
                bool can = Title != null;
                if (can && (hover == "edit" || pressed == "edit")) Theme.Fill(g, Rectangle.Inflate(er, -S(3), -S(3)), pressed == "edit" ? Theme.CardHover : Theme.CardHi, S(8));
                DrawFilmIcon(g, er, can ? Color.White : Theme.Dim);
            }

            var sr = hits["settings"];
            if (hover == "settings" || pressed == "settings") Theme.Fill(g, Rectangle.Inflate(sr, -S(3), -S(3)), pressed == "settings" ? Theme.CardHover : Theme.CardHi, S(8));
            Theme.Glyph(g, Theme.GSettings, fIcon, sr, hover == "settings" ? Theme.Text : Theme.Sub);

            Chrome(g, "min", Theme.GMinimize);
            if (hits.ContainsKey("max")) Chrome(g, "max", Fullscreen ? Theme.GExitFull : Maximized ? Theme.GRestore : Theme.GMaximize);
            Chrome(g, "close", Theme.GClose);
        }

        void DrawDownloadPill(Graphics g, Rectangle pill)
        {
            float rad = pill.Height / 2f;
            var edgeRect = new RectangleF(pill.X + 0.5f, pill.Y + 0.5f, pill.Width - 1f, pill.Height - 1f);

            if (DownloadStatus == StreamDownloadStatus.Downloading)
            {
                Theme.Fill(g, pill, Theme.Card, rad);
                Theme.DrawTopHighlight(g, pill, rad);
                Color border = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, edgeRect, border, rad, Math.Max(1, s));

                int iconSz = S(12);
                var iconBox = new Rectangle(pill.X + S(9), pill.Y + (pill.Height - iconSz) / 2, iconSz, iconSz);
                DrawTinyDownloadIcon(g, iconBox, Theme.Accent);

                Rectangle cancelRect = hits.TryGetValue("dl:cancel", out var cr) ? cr : Rectangle.Empty;
                int textX = iconBox.Right + S(6);
                int textW = Math.Max(0, (cancelRect.IsEmpty ? pill.Right - S(8) : cancelRect.X - S(4)) - textX);
                string fullTxt = StreamDownloader.FormatPillText(DownloadPercent, DownloadBytesPerSec);
                int fullW = TextRenderer.MeasureText(fullTxt, fPill, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                string shownTxt = fullW <= textW + S(2)
                    ? fullTxt
                    : ((int)Math.Round(Math.Max(0, Math.Min(100, DownloadPercent)))).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
                TextRenderer.DrawText(g, shownTxt, fPill, new Rectangle(textX, pill.Y, textW, pill.Height), Theme.Text, Ux.L);

                if (!cancelRect.IsEmpty)
                {
                    bool hot = hover == "dl:cancel" || pressed == "dl:cancel";
                    if (hot)
                        Theme.Fill(g, cancelRect, pressed == "dl:cancel" ? Theme.CardHover : Theme.CardHi, cancelRect.Height / 2f);
                    float cx = cancelRect.X + cancelRect.Width / 2f, cy = cancelRect.Y + cancelRect.Height / 2f, d = 3.1f * s;
                    var stState = g.Save();
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var pen = new Pen(hot ? Theme.Text : Theme.Sub, Math.Max(1.2f, 1.35f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawLine(pen, cx - d, cy - d, cx + d, cy + d);
                        g.DrawLine(pen, cx + d, cy - d, cx - d, cy + d);
                    }
                    g.Restore(stState);
                }
            }
            else if (DownloadStatus == StreamDownloadStatus.Completed)
            {
                bool hot = hover == "dl:open" || pressed == "dl:open";
                Color bg = pressed == "dl:open" ? Color.FromArgb(74, Theme.Accent)
                    : hot ? Color.FromArgb(56, Theme.Accent) : Theme.AccentSoft;
                Theme.Fill(g, pill, bg, rad);
                Theme.Stroke(g, edgeRect, Theme.Accent, rad, Math.Max(1, s));

                int iconSz = S(12);
                var iconBox = new Rectangle(pill.X + S(10), pill.Y + (pill.Height - iconSz) / 2, iconSz, iconSz);
                DrawTinyFolderCheckIcon(g, iconBox, Theme.Accent);

                int textX = iconBox.Right + S(6);
                int textW = Math.Max(0, pill.Right - S(8) - textX);
                TextRenderer.DrawText(g, "Saved · Open", fPill, new Rectangle(textX, pill.Y, textW, pill.Height), Theme.Accent, Ux.L);
            }
        }

        void DrawTinyDownloadIcon(Graphics g, Rectangle box, Color c)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, Math.Max(1.2f, 1.3f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLine(pen, cx, cy - 4.4f * s, cx, cy + 1.5f * s);
                g.DrawLine(pen, cx - 2.6f * s, cy - 0.9f * s, cx, cy + 1.7f * s);
                g.DrawLine(pen, cx + 2.6f * s, cy - 0.9f * s, cx, cy + 1.7f * s);
                g.DrawLines(pen, new[]
                {
                    new PointF(cx - 4.6f * s, cy + 1.8f * s),
                    new PointF(cx - 4.6f * s, cy + 4.3f * s),
                    new PointF(cx + 4.6f * s, cy + 4.3f * s),
                    new PointF(cx + 4.6f * s, cy + 1.8f * s),
                });
            }
            g.Restore(state);
        }

        void DrawTinyFolderCheckIcon(Graphics g, Rectangle box, Color c)
        {
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float l = cx - 5.2f * s, r = cx + 5.2f * s, t = cy - 4.2f * s, b = cy + 4.2f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, Math.Max(1.2f, 1.3f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(l, b),
                    new PointF(l, t),
                    new PointF(l + 3.8f * s, t),
                    new PointF(l + 5.0f * s, t + 1.6f * s),
                    new PointF(r, t + 1.6f * s),
                    new PointF(r, b),
                    new PointF(l, b),
                });
            }
            g.Restore(state);
        }

        // crisp cast screen icon: open rounded screen frame with broadcast arcs in the bottom-left corner
        void DrawCastIcon(Graphics g, Rectangle box, Color c)
        {
            float w = 1.3f * s;
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float l = cx - 7.5f * s, r = cx + 7.5f * s, t = cy - 6.0f * s, b = cy + 6.0f * s;
            float d = 4.0f * s;
            float ox = l + 0.5f * s, oy = b - 0.5f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var path = new GraphicsPath())
            {
                path.AddLine(l, cy - 2.0f * s, l, t + d / 2f);
                path.AddArc(l, t, d, d, 180, 90);
                path.AddArc(r - d, t, d, d, 270, 90);
                path.AddArc(r - d, b - d, d, d, 0, 90);
                path.AddLine(r - d / 2f, b, ox + 8.0f * s, b);
                g.DrawPath(pen, path);

                float r1 = 3.2f * s, r2 = 6.0f * s;
                g.DrawArc(pen, ox - r1, oy - r1, r1 * 2f, r1 * 2f, 270, 90);
                g.DrawArc(pen, ox - r2, oy - r2, r2 * 2f, r2 * 2f, 270, 90);
            }
            float dotR = 1.0f * s;
            using (var brush = new SolidBrush(c))
                g.FillEllipse(brush, ox - dotR, oy - dotR, dotR * 2f, dotR * 2f);
            g.Restore(state);
        }

        // a film strip in vector strokes on the pixel grid: the frame, a sprocket column each side, one cut across
        void DrawFilmIcon(Graphics g, Rectangle box, Color c)
        {
            float w = 1.3f * s;
            float Snap(float v) => (int)Math.Round(w) % 2 == 1 ? (float)Math.Floor(v) + 0.5f : (float)Math.Round(v);
            float cx = box.X + box.Width / 2f, cy = box.Y + box.Height / 2f;
            float l = Snap(cx - 7.5f * s), r = Snap(cx + 7.5f * s), t = Snap(cy - 7f * s), b = Snap(cy + 7f * s);
            float a = Snap(l + 3.8f * s), z = Snap(r - 3.8f * s), mid = Snap(cy), d = 5f * s;
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                using (var path = new GraphicsPath())
                {
                    path.AddArc(l, t, d, d, 180, 90);
                    path.AddArc(r - d, t, d, d, 270, 90);
                    path.AddArc(r - d, b - d, d, d, 0, 90);
                    path.AddArc(l, b - d, d, d, 90, 90);
                    path.CloseFigure();
                    g.DrawPath(pen, path);
                }
                g.DrawLine(pen, a, t, a, b);
                g.DrawLine(pen, z, t, z, b);
                g.DrawLine(pen, l, mid, r, mid);
                foreach (float y in new[] { Snap((t + mid) / 2f), Snap((mid + b) / 2f) })
                {
                    g.DrawLine(pen, l, y, a, y);
                    g.DrawLine(pen, z, y, r, y);
                }
            }
            g.Restore(state);
        }

        void Chrome(Graphics g, string key, string glyph)
        {
            var r = hits[key];
            bool hot = hover == key || pressed == key;
            if (hot)
                using (var b = new SolidBrush(key == "close" ? Theme.CloseRed : pressed == key ? Theme.CardHover : Theme.CardHi)) g.FillRectangle(b, r);
            Theme.Glyph(g, glyph, fChrome, r, hot ? (key == "close" ? Color.White : Theme.Text) : Theme.Sub);
        }

        public string Tip(string key)
        {
            switch (key)
            {
                case "pin": return Pinned ? (Mini ? "Leave the mini-player" : "Stop keeping on top") : "Mini-player, stays on top (right-click for more)";
                case "dl:cancel": return "Cancel download (keeps playing)";
                case "dl:open": return "Show saved file in Explorer";
                case "cast": return "Cast screen (Win+K)";
                case "edit": return "Edit video";
                case "settings": return "Settings";
                case "min": return "Minimize";
                case "max": return Fullscreen ? "Leave fullscreen" : Maximized ? "Restore" : "Maximize";
                case "close": return "Close";
                default: return null;
            }
        }

        string HitAt(Point p)
        {
            DoLayout();
            foreach (var kv in hits) if (kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        // the resize code for a point on the top edge, or 0
        public int EdgeAt(Point p)
        {
            if (Maximized || Fullscreen || p.Y >= S(5)) return 0;
            return p.X < S(8) ? Native.HTTOPLEFT : p.X >= Width - S(8) ? Native.HTTOPRIGHT : Native.HTTOP;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (captionDown)
            {
                if (Math.Abs(e.X - captionOrigin.X) > 3 || Math.Abs(e.Y - captionOrigin.Y) > 3)
                {
                    captionDown = false;
                    Capture = false;
                    if (!Fullscreen) SizeMove?.Invoke(Native.HTCAPTION);
                }
                return;
            }
            int edge = EdgeAt(e.Location);
            string h = edge != 0 ? null : HitAt(e.Location);
            Cursor = edge == Native.HTTOPLEFT ? Cursors.SizeNWSE : edge == Native.HTTOPRIGHT ? Cursors.SizeNESW : edge == Native.HTTOP ? Cursors.SizeNS : h != null ? Cursors.Hand : Cursors.Default;
            if (h != hover)
            {
                hover = h;
                Invalidate();
                if (h != null) hint.Point(this, hits[h], Tip(h), false); else hint.Cancel();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hint.Cancel();
            if (hover != null) { hover = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            hint.Cancel();
            int edge = EdgeAt(e.Location);
            string h = edge != 0 ? null : HitAt(e.Location);
            Pressed?.Invoke(h);
            if (e.Button == MouseButtons.Right)
            {
                if (h == "pin") PinMenu?.Invoke(hits["pin"]);
                else if (h == null) SystemMenu?.Invoke(PointToScreen(e.Location));
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            if (edge != 0) { if (!Fullscreen) SizeMove?.Invoke(edge); return; }
            if (h == null)
            {
                if (Fullscreen) return;
                if (e.Clicks >= 2) { if (!Mini) MaximizeToggle?.Invoke(); }
                else { captionDown = true; captionOrigin = e.Location; Capture = true; }
                return;
            }
            pressed = h;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (captionDown) { captionDown = false; if (Capture) Capture = false; return; }
            string was = pressed;
            pressed = null;
            Invalidate();
            if (e.Button != MouseButtons.Left || was == null || was != HitAt(e.Location)) return;
            switch (was)
            {
                case "pin": PinToggle?.Invoke(); break;
                case "dl:cancel": DownloadCancel?.Invoke(); break;
                case "dl:open": DownloadOpenFolder?.Invoke(); break;
                case "cast": CastScreen?.Invoke(); break;
                case "edit": EditVideo?.Invoke(); break;
                case "settings": OpenSettings?.Invoke(); break;
                case "min": Minimize?.Invoke(); break;
                case "max": MaximizeToggle?.Invoke(); break;
                case "close": CloseWindow?.Invoke(); break;
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) captionDown = false;
        }

        // the window moved or the bar is going away: no leftover hint or highlight
        public void Calm() { hint.Cancel(); hover = pressed = null; captionDown = false; Invalidate(); }

        // what a click on a button does (how the tests press them)
        public void Press(string key)
        {
            if (!Hits.ContainsKey(key)) return;
            switch (key)
            {
                case "pin": PinToggle?.Invoke(); break;
                case "dl:cancel": DownloadCancel?.Invoke(); break;
                case "dl:open": DownloadOpenFolder?.Invoke(); break;
                case "cast": CastScreen?.Invoke(); break;
                case "edit": EditVideo?.Invoke(); break;
                case "settings": OpenSettings?.Invoke(); break;
            }
        }

        // offscreen pictures: draw a button as hovered
        public void HoverForTest(string key) { hover = key; Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hint.Dispose(); fTitle.Dispose(); fIcon.Dispose(); fChrome.Dispose(); fPill.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
