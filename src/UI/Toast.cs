using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Floating smoked-glass notification capsule over libmpv's video (32-bit UpdateLayeredWindow + feathered shadow).
    // Plain toasts let clicks pass through; action toasts ("Skipped intro   Undo") remain interactive and hold while hovered.
    sealed class Toast : Form
    {
        float s;
        readonly bool clickable;
        readonly Timer timer = new Timer { Interval = 12 };
        readonly Surface.LayeredPresenter presenter = new Surface.LayeredPresenter();
        readonly Surface.LayeredPopupWindow shadowWin = new Surface.LayeredPopupWindow(clickThrough: true);

        string text = "", actionText;
        Action action;
        int actionW;
        bool hot, pressedAct, sticky;
        float actionHoverT, actionPressT;
        float currentAlpha = 1f;
        Point restLoc;
        DateTime shownAt;
        const double ActionHoldMs = 5000, FadeMs = 215;
        const int BaseSlidePx = 12;
        public double HoldSeconds { get; set; } = Settings.DefaultOsdSeconds;

        public Toast(float scale, bool clickable = false)
        {
            s = scale;
            this.clickable = clickable;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            timer.Tick += (o, e) => Step();
        }

        int S(float v) => (int)Math.Round(v * s);
        public void SetScale(float scale) { s = scale; }
        protected override bool ShowWithoutActivation => true;
        public float CapsuleRadiusPx => Height * 0.5f;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Surface.WS_EX_TOOLWINDOW | Surface.WS_EX_NOACTIVATE | Surface.WS_EX_LAYERED;
                if (!clickable) cp.ExStyle |= Surface.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        public string Message => text;
        public string ActionText => actionText;
        public Rectangle ActionRect => action == null ? Rectangle.Empty : new Rectangle(Width - actionW - S(7), S(6), actionW, Height - S(12));

        public void Prepare(string message, string actionLabel = null, Action run = null)
        {
            text = message ?? "";
            actionText = actionLabel;
            action = run;
            hot = pressedAct = false;
            int w;
            using (var f = Theme.UiSemi(9.75f, s))
                w = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(56);
            if (run != null)
            {
                using (var f = Theme.UiSemi(9f, s))
                    actionW = Math.Max(S(60), TextRenderer.MeasureText(actionText ?? "", f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(22));
            }
            else actionW = 0;
            Size = new Size(w + (run != null ? actionW + S(12) : 0), S(40));
        }

        public void Pop(Form owner, Rectangle videoScreenRect, string message, string actionLabel = null, Action run = null)
        {
            sticky = false;
            Prepare(message, actionLabel, run);
            restLoc = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Bottom - Height - S(24));
            shownAt = DateTime.UtcNow;
            ShowAnimated(owner);
            timer.Start();
        }

        public void PopSticky(Form owner, Rectangle videoScreenRect, string message, string actionLabel = null, Action run = null)
        {
            sticky = true;
            timer.Stop();
            Prepare(message, actionLabel, run);
            restLoc = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Bottom - Height - S(24));
            ShowAnimated(owner);
        }

        void ShowAnimated(Form owner)
        {
            bool wasVisible = Visible;
            int slidePx = S(BaseSlidePx);
            if (!wasVisible)
            {
                currentAlpha = Motion.AnimationsEnabled ? 0.02f : 1f;
                var startLoc = new Point(restLoc.X, restLoc.Y + (Motion.AnimationsEnabled ? slidePx : 0));
                Location = startLoc;
                Owner = owner;
                Show(owner);
                PresentCapsule(startLoc, currentAlpha);
                if (Motion.AnimationsEnabled)
                {
                    Motion.To(this, "pop", 0f, 1f, Motion.PopupMs, v =>
                    {
                        if (IsDisposed || !Visible) return;
                        currentAlpha = v;
                        var loc = new Point(restLoc.X, restLoc.Y + (int)Math.Round(slidePx * (1f - v)));
                        Location = loc;
                        PresentCapsule(loc, v);
                    }, Motion.EaseOutQuint, allowHidden: true);
                }
            }
            else
            {
                currentAlpha = 1f;
                Location = restLoc;
                PresentCapsule(restLoc, 1f);
            }
        }

        void PresentCapsule(Point loc, float alphaT)
        {
            if (!IsHandleCreated || IsDisposed || Width < 2 || Height < 2) return;
            byte masterA = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(255 * Motion.Clamp01(alphaT))));
            var bmp = presenter.EnsureCanvas(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                PaintCapsule(g);
            }
            presenter.Present(Handle, loc, masterA);

            int pad = S(18);
            var shRect = new Rectangle(loc.X - pad, loc.Y - pad, Width + pad * 2, Height + pad * 2);
            float rad = CapsuleRadiusPx;
            IntPtr ownerHwnd = Owner != null && Owner.IsHandleCreated ? Owner.Handle : IntPtr.Zero;
            shadowWin.RenderAndShow(ownerHwnd, shRect, masterA, (g, sz) =>
            {
                Surface.DrawFeatheredShadow(g, new RectangleF(pad, pad, Width, Height), rad, S(15), S(5), 0.95f);
            }, insertBehindHwnd: Handle);
        }

        public void Invoke_()
        {
            var run = action;
            Dismiss();
            run?.Invoke();
        }

        public void Dismiss()
        {
            sticky = false;
            timer.Stop();
            Motion.Cancel(this, "pop");
            action = null;
            shadowWin.Hide();
            if (Visible) Hide();
        }

        void Step()
        {
            if (sticky) return;
            if (action != null && Bounds.Contains(Cursor.Position))
            {
                shownAt = DateTime.UtcNow;
                if (currentAlpha < 0.99f || Location != restLoc)
                {
                    currentAlpha = 1f;
                    Location = restLoc;
                    PresentCapsule(restLoc, 1f);
                }
                return;
            }
            double holdMs = Math.Max(Settings.MinOsdSeconds, Math.Min(Settings.MaxOsdSeconds, HoldSeconds)) * 1000.0;
            double hold = action != null ? Math.Max(ActionHoldMs, holdMs) : holdMs;
            double ms = (DateTime.UtcNow - shownAt).TotalMilliseconds;
            if (ms < hold) return;
            if (!Motion.AnimationsEnabled) { Dismiss(); return; }
            double t = Math.Min(1.0, (ms - hold) / FadeMs);
            if (t >= 1) { Dismiss(); return; }
            float e = Motion.EaseOutQuint((float)t);
            currentAlpha = 1f - e;
            var loc = new Point(restLoc.X, restLoc.Y + (int)Math.Round(S(BaseSlidePx) * e));
            Location = loc;
            PresentCapsule(loc, currentAlpha);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool now = ActionRect.Contains(e.Location);
            if (now == hot) return;
            hot = now;
            Cursor = hot ? Cursors.Hand : Cursors.Default;
            Motion.To(this, "act", actionHoverT, hot ? 1f : 0f, Motion.HoverMs, v =>
            {
                actionHoverT = v;
                if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                else Invalidate();
            }, Motion.EaseOutQuint, allowHidden: true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot || pressedAct)
            {
                hot = false;
                pressedAct = false;
                Motion.To(this, "act", actionHoverT, 0f, Motion.HoverMs, v =>
                {
                    actionHoverT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                    else Invalidate();
                }, Motion.EaseOutQuint, allowHidden: true);
                Motion.SpringTo(this, "actP", actionPressT, 0f, v =>
                {
                    actionPressT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                }, allowHidden: true);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && ActionRect.Contains(e.Location))
            {
                pressedAct = true;
                Motion.SpringTo(this, "actP", actionPressT, 1f, v =>
                {
                    actionPressT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                }, naturalFreq: 44f, dampingRatio: 0.86f, allowHidden: true);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressedAct = false;
            if (e.Button == MouseButtons.Left && ActionRect.Contains(e.Location)) Log.Safe(Invoke_);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)Native.MA_NOACTIVATE;
                var o = Owner;
                if (o != null && Form.ActiveForm == null) o.BeginInvoke((Action)o.Activate);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Dismiss(); }
            base.OnFormClosing(e);
        }

        public void PaintCapsule(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var surface = new RectangleF(0, 0, Width, Height);
            float rad = CapsuleRadiusPx;
            Surface.DrawSmokedGlass(g, surface, rad, alpha: (byte)(Theme.Mode == ThemeMode.Oled ? 238 : 230), scale: s);

            // Crisp vector icon badge on the left
            float cx = S(21), cy = Height * 0.5f;
            float badgeR = S(11);
            bool isErr = text.IndexOf("Couldn't", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         text.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0;
            Color tint = isErr ? Theme.Red : Theme.Accent;
            Theme.Disc(g, new PointF(cx, cy), badgeR, Color.FromArgb(38, tint));
            Theme.Stroke(g, new RectangleF(cx - badgeR, cy - badgeR, badgeR * 2f, badgeR * 2f), Color.FromArgb(84, tint), badgeR, 1f);
            DrawToastIcon(g, cx, cy, tint, isErr);

            int right = action != null ? actionW + S(12) : 0;
            using (var f = Theme.UiSemi(9.75f, s))
                Surface.DrawText(g, text, f, new RectangleF(S(38), 0, Width - S(46) - right, Height), Theme.Text, Ux.L);

            if (action == null) return;
            var ar = ActionRect;
            float settle = Motion.Clamp01(actionPressT) * 0.8f * s;
            var arF = new RectangleF(ar.X, ar.Y + settle, ar.Width, ar.Height);
            Surface.DrawPrimaryAccent(g, arF, arF.Height * 0.5f, actionHoverT, actionPressT, s, specularRim: true);
            using (var f = Theme.UiSemi(9f, s))
                Surface.DrawText(g, actionText ?? "", f, arF, Theme.Ink, Ux.C);
        }

        void DrawToastIcon(Graphics g, float cx, float cy, Color col, bool isErr)
        {
            using (var pen = new Pen(col, Math.Max(1.4f, 1.55f * s))
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            })
            {
                if (isErr)
                {
                    g.DrawLine(pen, cx, cy - 3.8f * s, cx, cy + 0.8f * s);
                    Theme.Disc(g, new PointF(cx, cy + 3.6f * s), Math.Max(1f, 1.05f * s), col);
                }
                else if (text.StartsWith("Skipped", StringComparison.OrdinalIgnoreCase) ||
                         text.StartsWith("Resumed", StringComparison.OrdinalIgnoreCase) ||
                         text.StartsWith("Playing next", StringComparison.OrdinalIgnoreCase))
                {
                    // Crisp fast-forward double chevron
                    float w = 2.8f * s, h = 3.4f * s;
                    g.DrawLines(pen, new[] { new PointF(cx - 3.4f * s, cy - h), new PointF(cx - 0.4f * s, cy), new PointF(cx - 3.4f * s, cy + h) });
                    g.DrawLines(pen, new[] { new PointF(cx + 0.6f * s, cy - h), new PointF(cx + 3.6f * s, cy), new PointF(cx + 0.6f * s, cy + h) });
                }
                else if (text.IndexOf("copied", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         text.IndexOf("Saved", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         text.IndexOf("Synced", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         text.IndexOf("added", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Crisp checkmark
                    g.DrawLines(pen, new[]
                    {
                        new PointF(cx - 4.0f * s, cy + 0.3f * s),
                        new PointF(cx - 1.1f * s, cy + 3.2f * s),
                        new PointF(cx + 4.2f * s, cy - 2.8f * s),
                    });
                }
                else
                {
                    // Crisp play/spark dot + ring
                    Theme.Disc(g, new PointF(cx, cy), 3.0f * s, col);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Card);
            PaintCapsule(e.Graphics);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                timer.Dispose();
                shadowWin.Dispose();
                presenter.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
