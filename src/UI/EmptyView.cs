using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Atmospheric "No media" welcome screen:
    // whisper-soft radial accent ambient glow behind an elevated Blend emblem, refined typography,
    // luminous-gradient "Browse" pill (with ambient hover bloom + spring press compression),
    // frosted-glass secondary "Stream" button, and quiet muted shortcut hints below.
    // Non-selectable so keyboard keys never accidentally trigger the file picker.
    sealed class EmptyView : Control
    {
        float s;
        Font fTitle, fSub, fBtn, fKey;
        bool hoverBtn, pressedBtn, hoverStream, pressedStream, captionDown;
        float browseHoverT, browsePressT, streamHoverT, streamPressT;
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
            fSub?.Dispose();
            fBtn?.Dispose();
            fKey?.Dispose();
            fTitle = Theme.UiSemi(16f, s);
            fSub = Theme.Ui(9.75f, s);
            fBtn = Theme.UiSemi(10f, s);
            fKey = Theme.Ui(8.25f, s);
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            BuildFonts();
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);
        bool Compact => Height < S(320) || Width < S(460);

        int ButtonRowY
        {
            get
            {
                if (Compact) return Height / 2 + S(6);
                return Height / 2 + S(32);
            }
        }

        public Rectangle BrowseRect
        {
            get
            {
                int bw = S(132), bh = S(38);
                int by = ButtonRowY;
                if (!ShowStream) return new Rectangle((Width - bw) / 2, by, bw, bh);
                int sw = S(118), gap = S(12), total = bw + gap + sw;
                return new Rectangle((Width - total) / 2, by, bw, bh);
            }
        }

        public Rectangle StreamRect
        {
            get
            {
                if (!ShowStream) return Rectangle.Empty;
                var br = BrowseRect;
                return new Rectangle(br.Right + S(12), br.Y, S(118), br.Height);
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
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Theme.Bg);

            bool compact = Compact;
            var br = BrowseRect;
            float cx = Width * 0.5f;

            // 1. Whisper-soft radial accent ambient glow centered behind the Blend emblem
            float emblemSize = compact ? S(40) : S(62);
            float emblemTop = compact ? br.Top - S(78) : br.Top - S(148);
            var emblemRect = new RectangleF(cx - emblemSize * 0.5f, emblemTop, emblemSize, emblemSize);
            var glowCenter = new PointF(cx, emblemRect.Y + emblemRect.Height * 0.65f);

            byte ambientAlpha = Theme.Mode == ThemeMode.Oled ? (byte)22 : (byte)32;
            Surface.DrawAmbientBloom(g, glowCenter, S(compact ? 140 : 250), S(compact ? 100 : 175), Theme.Accent, ambientAlpha);

            // 2. Elevated Blend logo emblem with soft multi-pass shadow + subtle specular catch-light
            float emblemRad = emblemSize * Logo.TileRadius / 100f;
            Surface.DrawFeatheredShadow(g, emblemRect, emblemRad, S(16), S(6), 1.0f);
            Logo.Draw(g, emblemRect);
            Surface.DrawSpecularRim(g, emblemRect, emblemRad,
                Color.FromArgb(58, 255, 255, 255),
                Color.FromArgb(12, 255, 255, 255),
                Math.Max(1f, 0.95f * s));

            // 3. Refined title & subtitle typography
            int titleTop = (int)Math.Round(emblemRect.Bottom) + S(compact ? 8 : 16);
            var titleRect = new RectangleF(S(24), titleTop, Math.Max(S(100), Width - S(48)), S(28));
            Surface.DrawText(g, "No media", fTitle, titleRect, Theme.Text, Ux.C);

            if (!compact)
            {
                var subRect = new RectangleF(S(24), titleTop + S(29), Math.Max(S(100), Width - S(48)), S(22));
                string subText = Width < S(560) ? "or drop a video here" : "Drop a video or subtitle file anywhere to start playing";
                Surface.DrawText(g, subText, fSub, subRect, Theme.Sub, Ux.C);
            }

            // 4. Luminous-gradient "Browse" pill button with soft ambient hover bloom + spring press compression
            float bHov = Motion.Clamp01(browseHoverT);
            float bPrs = Motion.Clamp01(browsePressT);
            float bScale = 1f - 0.025f * bPrs;
            float bSettle = bPrs * 1.0f * s;
            float bwScaled = br.Width * bScale, bhScaled = br.Height * bScale;
            var brAnim = new RectangleF(br.X + (br.Width - bwScaled) * 0.5f, br.Y + (br.Height - bhScaled) * 0.5f + bSettle, bwScaled, bhScaled);
            float brRad = brAnim.Height * 0.5f;

            byte btnBloomA = (byte)Math.Round(Motion.Lerp(18f, 44f, bHov) * (1f - 0.3f * bPrs));
            Surface.DrawAmbientBloom(g, new PointF(brAnim.X + brAnim.Width * 0.5f, brAnim.Y + brAnim.Height * 0.55f),
                brAnim.Width * 0.82f, brAnim.Height * 1.15f, Theme.Accent, btnBloomA);
            Surface.DrawFeatheredShadow(g, brAnim, brRad, S(10), S(3.5f), 0.75f);
            Surface.DrawPrimaryAccent(g, brAnim, brRad, bHov, bPrs, s, specularRim: true);
            Surface.DrawText(g, "Browse", fBtn, brAnim, Theme.Ink, Ux.C);

            // 5. Frosted-glass secondary "Stream" button (when enabled)
            if (ShowStream)
            {
                var sr = StreamRect;
                float sHov = Motion.Clamp01(streamHoverT);
                float sPrs = Motion.Clamp01(streamPressT);
                float sScale = 1f - 0.025f * sPrs;
                float sSettle = sPrs * 1.0f * s;
                float swScaled = sr.Width * sScale, shScaled = sr.Height * sScale;
                var srAnim = new RectangleF(sr.X + (sr.Width - swScaled) * 0.5f, sr.Y + (sr.Height - shScaled) * 0.5f + sSettle, swScaled, shScaled);
                float srRad = srAnim.Height * 0.5f;

                Surface.DrawFeatheredShadow(g, srAnim, srRad, S(10), S(3.5f), 0.7f);
                Surface.DrawFrostedPill(g, srAnim, srRad, sHov, sPrs, s, baseAlpha: 215);
                Surface.DrawText(g, "Stream", fBtn, srAnim, Theme.Text, Ux.C);
            }

            // 6. Quiet muted shortcut hints below
            if (!compact && Height >= S(380) && Width >= S(480))
            {
                DrawShortcutHints(g, br.Bottom + S(26));
            }
            else if (compact)
            {
                var hintRect = new RectangleF(S(16), br.Bottom + S(8), Math.Max(S(80), Width - S(32)), S(20));
                Surface.DrawText(g, "or drop a video here", fKey, hintRect, Theme.Dim, Ux.C);
            }
        }

        void DrawShortcutHints(Graphics g, int topY)
        {
            var items = ShowStream
                ? new[] { ("Ctrl+O", "Open"), ("Ctrl+V", "Paste stream"), ("Space", "Play / Pause") }
                : new[] { ("Ctrl+O", "Open file"), ("Space", "Play / Pause") };

            const TextFormatFlags MF = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            int capPadX = S(14), capGap = S(6), groupGap = S(18), capH = S(21);
            int totalW = 0;
            var widths = new (int capW, int lblW)[items.Length];

            for (int i = 0; i < items.Length; i++)
            {
                int cw = TextRenderer.MeasureText(items[i].Item1, fKey, Size.Empty, MF).Width + capPadX;
                int lw = TextRenderer.MeasureText(items[i].Item2, fKey, Size.Empty, MF).Width + S(4);
                widths[i] = (cw, lw);
                totalW += cw + capGap + lw + (i < items.Length - 1 ? groupGap : 0);
            }

            if (totalW > Width - S(40)) return;
            float x = (Width - totalW) * 0.5f;
            Color capBg = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(220, 15, 15, 19) : Color.FromArgb(200, Theme.CardSoft);
            Color capRim = Theme.Mode == ThemeMode.Oled ? Color.FromArgb(180, Theme.Border) : Color.FromArgb(140, Theme.Border);

            for (int i = 0; i < items.Length; i++)
            {
                var capRect = new RectangleF(x, topY, widths[i].capW, capH);
                Theme.Fill(g, capRect, capBg, S(5.5f));
                Theme.Stroke(g, new RectangleF(capRect.X + 0.5f, capRect.Y + 0.5f, capRect.Width - 1f, capRect.Height - 1f), capRim, S(5.5f), 1f);
                Surface.DrawText(g, items[i].Item1, fKey, capRect, Theme.Sub, Ux.C);

                x += widths[i].capW + capGap;
                var lblRect = new RectangleF(x, topY, widths[i].lblW, capH);
                Surface.DrawText(g, items[i].Item2, fKey, lblRect, Theme.Dim, Ux.L);
                x += widths[i].lblW + groupGap;
            }
        }

        void AnimateButtonStates()
        {
            Motion.To(this, "bHov", browseHoverT, hoverBtn ? 1f : 0f, Motion.HoverMs, v => { browseHoverT = v; Invalidate(); }, Motion.EaseOutQuint);
            Motion.SpringTo(this, "bPrs", browsePressT, pressedBtn ? 1f : 0f, v => { browsePressT = v; Invalidate(); }, naturalFreq: pressedBtn ? 46f : 38f, dampingRatio: 0.84f);
            Motion.To(this, "sHov", streamHoverT, hoverStream ? 1f : 0f, Motion.HoverMs, v => { streamHoverT = v; Invalidate(); }, Motion.EaseOutQuint);
            Motion.SpringTo(this, "sPrs", streamPressT, pressedStream ? 1f : 0f, v => { streamPressT = v; Invalidate(); }, naturalFreq: pressedStream ? 46f : 38f, dampingRatio: 0.84f);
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
            if (h != hoverBtn || hs != hoverStream)
            {
                hoverBtn = h;
                hoverStream = hs;
                AnimateButtonStates();
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverBtn || pressedBtn || hoverStream || pressedStream)
            {
                hoverBtn = pressedBtn = hoverStream = pressedStream = false;
                AnimateButtonStates();
                Invalidate();
            }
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
                AnimateButtonStates();
                Invalidate();
                return;
            }
            if (ShowStream && StreamRect.Contains(e.Location))
            {
                pressedStream = true;
                Capture = true;
                AnimateButtonStates();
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
            AnimateButtonStates();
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
                if (pressedBtn || pressedStream)
                {
                    pressedBtn = pressedStream = false;
                    AnimateButtonStates();
                    Invalidate();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                fTitle?.Dispose(); fSub?.Dispose(); fBtn?.Dispose(); fKey?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
