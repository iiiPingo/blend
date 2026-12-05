using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Shown when no media is open: centred "No media", a themed "Browse" button, and "or drop a video here".
    // Non-selectable so keyboard keys (Space, Shift, Enter, Arrows) can never accidentally open the file picker.
    sealed class EmptyView : Control
    {
        float s;
        Font fTitle, fBtn, fHint;
        bool hoverBtn, pressedBtn, hoverStream, pressedStream, captionDown;
        Point captionOrigin;

        public bool Fullscreen, Maximized, Mini, ShowStream;

        public event Action BrowseClicked, StreamClicked;
        public event Action<int> TopSizeMove;
        public event Action TopMaximize;
        public event Action<Point> TopSystemMenu, ContextMenuWanted;

        public EmptyView(float scale)
        {
            s = scale;
            TabStop = false;
            AllowDrop = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Bg;
            BuildFonts();
        }

        void BuildFonts()
        {
            fTitle?.Dispose();
            fBtn?.Dispose();
            fHint?.Dispose();
            fTitle = Theme.UiSemi(15f, s);
            fBtn = Theme.UiSemi(10f, s);
            fHint = Theme.Ui(9.5f, s);
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            BuildFonts();
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);

        public Rectangle BrowseRect
        {
            get
            {
                int bw = S(124), bh = S(36);
                int cy = Height / 2;
                if (!ShowStream) return new Rectangle((Width - bw) / 2, cy - S(8), bw, bh);
                int sw = S(112), gap = S(10), total = bw + gap + sw;
                return new Rectangle((Width - total) / 2, cy - S(8), bw, bh);
            }
        }

        public Rectangle StreamRect
        {
            get
            {
                if (!ShowStream) return Rectangle.Empty;
                var br = BrowseRect;
                return new Rectangle(br.Right + S(10), br.Y, S(112), br.Height);
            }
        }

        int TopEdgeAt(Point p)
        {
            if (Maximized || Fullscreen || p.Y >= S(6)) return 0;
            return p.X < S(8) ? Native.HTTOPLEFT : p.X >= Width - S(8) ? Native.HTTOPRIGHT : Native.HTTOP;
        }

        bool InTopStrip(Point p) => p.Y >= 0 && p.Y < S(TopBar.BarHeight);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);

            var br = BrowseRect;
            var titleRect = new Rectangle(S(24), br.Top - S(42), Math.Max(S(100), Width - S(48)), S(30));
            TextRenderer.DrawText(g, "No media", fTitle, titleRect, Theme.Text, Ux.C);

            Color bg = pressedBtn ? Theme.Mix(Theme.Accent, Color.Black, 0.12f) : hoverBtn ? Theme.AccentHover : Theme.Accent;
            Theme.Fill(g, br, bg, br.Height / 2f);
            TextRenderer.DrawText(g, "Browse", fBtn, br, Theme.Ink, Ux.C);

            if (ShowStream)
            {
                var sr = StreamRect;
                Color sbg = pressedStream ? Theme.CardHover : hoverStream ? Theme.CardHi : Theme.Card;
                Theme.Fill(g, sr, sbg, sr.Height / 2f);
                Color edge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
                Theme.Stroke(g, new RectangleF(sr.X + 0.5f, sr.Y + 0.5f, sr.Width - 1, sr.Height - 1), edge, sr.Height / 2f, Math.Max(1, s));
                TextRenderer.DrawText(g, "Stream", fBtn, sr, Theme.Text, Ux.C);
            }

            var hintRect = new Rectangle(S(24), br.Bottom + S(14), Math.Max(S(100), Width - S(48)), S(24));
            TextRenderer.DrawText(g, "or drop a video here", fHint, hintRect, Theme.Dim, Ux.C);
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
                    if (!Fullscreen) TopSizeMove?.Invoke(Native.HTCAPTION);
                }
                return;
            }
            int edge = TopEdgeAt(e.Location);
            bool h = edge == 0 && BrowseRect.Contains(e.Location);
            bool hs = edge == 0 && ShowStream && StreamRect.Contains(e.Location);
            Cursor = edge == Native.HTTOPLEFT ? Cursors.SizeNWSE
                : edge == Native.HTTOPRIGHT ? Cursors.SizeNESW
                : edge == Native.HTTOP ? Cursors.SizeNS
                : (h || hs) ? Cursors.Hand : Cursors.Default;
            if (h != hoverBtn || hs != hoverStream) { hoverBtn = h; hoverStream = hs; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverBtn || pressedBtn || hoverStream || pressedStream) { hoverBtn = pressedBtn = hoverStream = pressedStream = false; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                var pt = PointToScreen(e.Location);
                if (InTopStrip(e.Location)) TopSystemMenu?.Invoke(pt);
                else ContextMenuWanted?.Invoke(pt);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            int edge = TopEdgeAt(e.Location);
            if (edge != 0) { if (!Fullscreen) TopSizeMove?.Invoke(edge); return; }
            if (BrowseRect.Contains(e.Location))
            {
                pressedBtn = true;
                Capture = true;
                Invalidate();
                return;
            }
            if (ShowStream && StreamRect.Contains(e.Location))
            {
                pressedStream = true;
                Capture = true;
                Invalidate();
                return;
            }
            if (InTopStrip(e.Location) && !Fullscreen)
            {
                if (e.Clicks >= 2) { if (!Mini) TopMaximize?.Invoke(); }
                else { captionDown = true; captionOrigin = e.Location; Capture = true; }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            captionDown = false;
            bool wasBtn = pressedBtn, wasStream = pressedStream;
            pressedBtn = pressedStream = false;
            if (Capture) Capture = false;
            if (wasBtn)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && BrowseRect.Contains(e.Location))
                    BrowseClicked?.Invoke();
            }
            else if (wasStream)
            {
                Invalidate();
                if (e.Button == MouseButtons.Left && ShowStream && StreamRect.Contains(e.Location))
                    StreamClicked?.Invoke();
            }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                captionDown = false;
                if (pressedBtn || pressedStream) { pressedBtn = pressedStream = false; Invalidate(); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { fTitle?.Dispose(); fBtn?.Dispose(); fHint?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
