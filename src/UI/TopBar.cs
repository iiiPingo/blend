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
        Font fTitle, fIcon, fChrome;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly HintWindow hint;
        string hover, pressed;
        bool captionDown;
        Point captionOrigin;

        public string Title;                        // null = no video
        public bool Pinned, Mini, Maximized, Fullscreen, StopAfterCurrent;
        public bool ShowEdit = true;                // the film button beside Settings

        public event Action PinToggle, CastScreen, EditVideo, OpenSettings, Minimize, MaximizeToggle, CloseWindow;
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
            fTitle?.Dispose(); fIcon?.Dispose(); fChrome?.Dispose();
            fTitle = Theme.UiSemi(9.5f, s);
            fIcon = Theme.Icons(12f, s);
            fChrome = Theme.Icons(7.5f, s);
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
            int w = S(46), r = Width;
            r -= w; hits["close"] = new Rectangle(r, 0, w, Height);
            if (!Mini) { r -= w; hits["max"] = new Rectangle(r, 0, w, Height); }
            r -= w; hits["min"] = new Rectangle(r, 0, w, Height);
            int b = S(36), y = (Height - b) / 2;
            r -= S(8) + b; hits["settings"] = new Rectangle(r, y, b, b);
            if (ShowEdit) { r -= S(2) + b; hits["edit"] = new Rectangle(r, y, b, b); }
            r -= S(2) + b; hits["cast"] = new Rectangle(r, y, b, b);
            r -= S(2) + b; hits["pin"] = new Rectangle(r, y, b, b);
        }

        public Rectangle TitleRect { get { DoLayout(); int x = S(44); return new Rectangle(x, 0, Math.Max(0, hits["pin"].X - S(8) - x), Height); } }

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
            int logo = S(22);
            Logo.Draw(g, new RectangleF(S(12), (Height - logo) / 2f, logo, logo));
            var tr = TitleRect;
            if (StopAfterCurrent && tr.Width > S(110))
            {
                using (var fPill = Theme.UiSemi(8f, s))
                {
                    string pillText = "Stop after";
                    int pw = TextRenderer.MeasureText(pillText, fPill, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(16);
                    var pill = new Rectangle(tr.Right - pw, (Height - S(22)) / 2, pw, S(22));
                    Theme.Fill(g, pill, Theme.AccentSoft, pill.Height / 2f);
                    TextRenderer.DrawText(g, pillText, fPill, pill, Theme.Accent, Ux.C);
                    tr = new Rectangle(tr.X, tr.Y, Math.Max(0, tr.Width - pw - S(8)), tr.Height);
                }
            }
            TextRenderer.DrawText(g, Title ?? "Blend", fTitle, tr, Title == null ? Theme.Sub : Theme.Text, Ux.L);

            // Pin: Pour / Pulp's button. Off = dim icon, on = accent fill with a dark icon
            var pr = hits["pin"];
            var box = Rectangle.Inflate(pr, -S(3), -S(3));
            if (Pinned) Theme.Fill(g, box, hover == "pin" ? Theme.AccentHover : Theme.Accent, S(8));
            else if (hover == "pin" || pressed == "pin") Theme.Fill(g, box, pressed == "pin" ? Theme.CardHover : Theme.CardHi, S(8));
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
                case "cast": CastScreen?.Invoke(); break;
                case "edit": EditVideo?.Invoke(); break;
                case "settings": OpenSettings?.Invoke(); break;
            }
        }

        // offscreen pictures: draw a button as hovered
        public void HoverForTest(string key) { hover = key; Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hint.Dispose(); fTitle.Dispose(); fIcon.Dispose(); fChrome.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
