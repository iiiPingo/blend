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

        string text = "", actionText, dismissText;
        Action action, onDismiss;
        int actionW, dismissW;
        bool hot, pressedAct, hotDismiss, pressedDismiss, sticky;
        float actionHoverT, actionPressT, dismissHoverT, dismissPressT;
        float currentAlpha = 1f;
        Point restLoc;
        DateTime shownAt;
        const double ActionHoldMs = 5000, PromptHoldMs = 8000, FadeMs = 215;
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
        public string DismissText => dismissText;
        public Rectangle DismissRect => dismissW <= 0 ? Rectangle.Empty : new Rectangle(Width - dismissW - S(7), S(6), dismissW, Height - S(12));
        public Rectangle ActionRect => action == null ? Rectangle.Empty : new Rectangle(Width - actionW - S(7) - (dismissW > 0 ? dismissW + S(6) : 0), S(6), actionW, Height - S(12));

        public void Prepare(string message, string actionLabel = null, Action run = null, string dismissLabel = null, Action dismiss = null)
        {
            text = message ?? "";
            actionText = actionLabel;
            action = run;
            dismissText = string.IsNullOrEmpty(dismissLabel) ? null : dismissLabel;
            onDismiss = dismiss;
            hot = pressedAct = hotDismiss = pressedDismiss = false;
            actionHoverT = actionPressT = dismissHoverT = dismissPressT = 0f;
            int w;
            using (var f = Theme.UiSemi(9.75f, s))
                w = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(56);
            if (run != null)
            {
                using (var f = Theme.UiSemi(9f, s))
                    actionW = Math.Max(S(60), TextRenderer.MeasureText(actionText ?? "", f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(22));
            }
            else actionW = 0;
            if (dismissText != null)
            {
                using (var f = Theme.UiSemi(9f, s))
                    dismissW = Math.Max(S(38), TextRenderer.MeasureText(dismissText, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(20));
            }
            else dismissW = 0;
            int buttonsW = (run != null ? actionW + S(12) : 0) + (dismissW > 0 ? dismissW + (run != null ? S(6) : S(12)) : 0);
            Size = new Size(w + buttonsW, S(40));
        }

        public void Pop(Form owner, Rectangle videoScreenRect, string message, string actionLabel = null, Action run = null, string dismissLabel = null, Action dismiss = null)
        {
            sticky = false;
            Prepare(message, actionLabel, run, dismissLabel, dismiss);
            if (videoScreenRect.Width > 0)
            {
                int maxW = Math.Max(S(240), videoScreenRect.Width - S(24));
                if (Width > maxW) Size = new Size(maxW, Height);
            }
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

        public void DismissAction_()
        {
            var run = onDismiss;
            Dismiss();
            run?.Invoke();
        }

        public void Dismiss()
        {
            sticky = false;
            timer.Stop();
            Motion.Cancel(this, "pop");
            action = null;
            onDismiss = null;
            dismissText = null;
            dismissW = 0;
            hot = pressedAct = hotDismiss = pressedDismiss = false;
            shadowWin.Hide();
            if (Visible) Hide();
        }

        void Step()
        {
            if (sticky) return;
            if ((action != null || dismissW > 0) && Bounds.Contains(Cursor.Position))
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
            double hold = dismissW > 0 ? Math.Max(PromptHoldMs, holdMs) : action != null ? Math.Max(ActionHoldMs, holdMs) : holdMs;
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
            bool nowAct = ActionRect.Contains(e.Location);
            bool nowDis = DismissRect.Contains(e.Location);
            Cursor = (nowAct || nowDis) ? Cursors.Hand : Cursors.Default;
            if (nowAct != hot)
            {
                hot = nowAct;
                Motion.To(this, "act", actionHoverT, hot ? 1f : 0f, Motion.HoverMs, v =>
                {
                    actionHoverT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                    else Invalidate();
                }, Motion.EaseOutQuint, allowHidden: true);
            }
            if (nowDis != hotDismiss)
            {
                hotDismiss = nowDis;
                Motion.To(this, "dis", dismissHoverT, hotDismiss ? 1f : 0f, Motion.HoverMs, v =>
                {
                    dismissHoverT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                    else Invalidate();
                }, Motion.EaseOutQuint, allowHidden: true);
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Cursor = Cursors.Default;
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
            if (hotDismiss || pressedDismiss)
            {
                hotDismiss = false;
                pressedDismiss = false;
                Motion.To(this, "dis", dismissHoverT, 0f, Motion.HoverMs, v =>
                {
                    dismissHoverT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                    else Invalidate();
                }, Motion.EaseOutQuint, allowHidden: true);
                Motion.SpringTo(this, "disP", dismissPressT, 0f, v =>
                {
                    dismissPressT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                }, allowHidden: true);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (ActionRect.Contains(e.Location))
            {
                pressedAct = true;
                Motion.SpringTo(this, "actP", actionPressT, 1f, v =>
                {
                    actionPressT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                }, naturalFreq: 44f, dampingRatio: 0.86f, allowHidden: true);
            }
            else if (DismissRect.Contains(e.Location))
            {
                pressedDismiss = true;
                Motion.SpringTo(this, "disP", dismissPressT, 1f, v =>
                {
                    dismissPressT = v;
                    if (Visible && IsHandleCreated) PresentCapsule(Location, currentAlpha);
                }, naturalFreq: 44f, dampingRatio: 0.86f, allowHidden: true);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            bool wasAct = pressedAct, wasDis = pressedDismiss;
            pressedAct = pressedDismiss = false;
            if (e.Button == MouseButtons.Left && wasAct && ActionRect.Contains(e.Location)) Log.Safe(Invoke_);
            else if (e.Button == MouseButtons.Left && wasDis && DismissRect.Contains(e.Location)) Log.Safe(DismissAction_);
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

            int right = (action != null ? actionW + S(12) : 0) + (dismissW > 0 ? dismissW + (action != null ? S(6) : S(12)) : 0);
            using (var f = Theme.UiSemi(9.75f, s))
                Surface.DrawText(g, text, f, new RectangleF(S(38), 0, Math.Max(0, Width - S(46) - right), Height), Theme.Text, Ux.L);

            if (action != null)
            {
                var ar = ActionRect;
                float settle = Motion.Clamp01(actionPressT) * 0.8f * s;
                var arF = new RectangleF(ar.X, ar.Y + settle, ar.Width, ar.Height);
                Surface.DrawPrimaryAccent(g, arF, arF.Height * 0.5f, actionHoverT, actionPressT, s, specularRim: true);
                using (var f = Theme.UiSemi(9f, s))
                    Surface.DrawText(g, actionText ?? "", f, arF, Theme.Ink, Ux.C);
            }
            if (dismissW > 0)
            {
                var dr = DismissRect;
                float dSettle = Motion.Clamp01(dismissPressT) * 0.8f * s;
                var drF = new RectangleF(dr.X, dr.Y + dSettle, dr.Width, dr.Height);
                Color fill = dismissPressT > 0.02f
                    ? Theme.Mix(Theme.CardHi, Theme.CardPress, Motion.Clamp01(dismissPressT))
                    : Theme.Mix(Theme.CardHi, Theme.CardHover, Motion.Clamp01(dismissHoverT));
                Color edge = Theme.Mix(Theme.Border, Theme.BorderHover, Motion.Clamp01(dismissHoverT));
                Color ink = Theme.Mix(Theme.Sub, Theme.Text, Motion.Clamp01(dismissHoverT));
                Theme.Fill(g, drF, fill, drF.Height * 0.5f);
                Theme.Stroke(g, drF, edge, drF.Height * 0.5f, 1f);
                using (var f = Theme.UiSemi(9f, s))
                    Surface.DrawText(g, dismissText ?? "", f, drF, ink, Ux.C);
            }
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
                         text.IndexOf("added", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         text.IndexOf("set to ", StringComparison.OrdinalIgnoreCase) >= 0)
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
