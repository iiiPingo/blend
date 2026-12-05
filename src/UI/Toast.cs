using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // A small rounded "Frame copied" note that fades out. Its own non-activating top-level window,
    // so it can float over mpv's video and never takes focus. A plain one lets clicks through; a clickable one
    // carries an action ("Skipped intro   Undo") and stays longer, and while the mouse is on it.
    sealed class Toast : Form
    {
        float s;
        readonly bool clickable;
        readonly Timer timer = new Timer { Interval = 15 };
        string text = "", actionText;
        Action action;
        int actionW;
        bool hot, sticky;
        float actionHoverT;
        Point restLoc;
        DateTime shownAt;
        const double ActionHoldMs = 5000, FadeMs = 180;
        const int SlidePx = 5;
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

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000;                 // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                if (!clickable) cp.ExStyle |= 0x20;              // WS_EX_TRANSPARENT (clicks pass through)
                cp.ClassStyle |= 0x20000;                        // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated && !Theme.IsWin11)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
        }

        public string Message => text;
        public string ActionText => actionText;
        public Rectangle ActionRect => action == null ? Rectangle.Empty : new Rectangle(Width - actionW - S(8), S(6), actionW, Height - S(12));

        // text and size (tests render it without showing it)
        public void Prepare(string message, string actionLabel = null, Action run = null)
        {
            text = message ?? "";
            actionText = actionLabel;
            action = run;
            hot = false;
            int w;
            using (var f = Theme.UiSemi(10f, s))
                w = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(52);
            if (run != null)
            {
                using (var f = Theme.UiSemi(9f, s))
                    actionW = Math.Max(S(58), TextRenderer.MeasureText(actionText ?? "", f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(20));
            }
            else actionW = 0;
            Size = new Size(w + (run != null ? actionW + S(12) : 0), S(38));
        }

        // show near the bottom centre of the video area (screen rect)
        public void Pop(Form owner, Rectangle videoScreenRect, string message, string actionLabel = null, Action run = null)
        {
            sticky = false;
            BackColor = Theme.Card;
            Prepare(message, actionLabel, run);
            restLoc = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Bottom - Height - S(24));
            shownAt = DateTime.UtcNow;
            bool wasVisible = Visible;
            if (!wasVisible)
            {
                Opacity = Motion.AnimationsEnabled ? 0.01 : 0.97;
                Location = new Point(restLoc.X, restLoc.Y + (Motion.AnimationsEnabled ? SlidePx : 0));
                Owner = owner;
                Show(owner);
            }
            else
            {
                Location = restLoc;
                Opacity = 0.97;
            }
            if (IsHandleCreated) Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
            Invalidate();
            if (!wasVisible)
            {
                Motion.To(this, "pop", 0f, 1f, Motion.PopupMs, v =>
                {
                    if (IsDisposed || !Visible) return;
                    Opacity = Math.Max(0.01, 0.97 * v);
                    Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(SlidePx * (1f - v)));
                }, Motion.EaseOut, allowHidden: true);
            }
            timer.Start();
        }

        // stays visible without auto-fading until Dismiss() or action click (used for stream buffering status)
        public void PopSticky(Form owner, Rectangle videoScreenRect, string message, string actionLabel = null, Action run = null)
        {
            sticky = true;
            timer.Stop();
            BackColor = Theme.Card;
            Prepare(message, actionLabel, run);
            restLoc = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Bottom - Height - S(24));
            bool wasVisible = Visible;
            if (!wasVisible)
            {
                Opacity = Motion.AnimationsEnabled ? 0.01 : 0.97;
                Location = new Point(restLoc.X, restLoc.Y + (Motion.AnimationsEnabled ? SlidePx : 0));
                Owner = owner;
                Show(owner);
            }
            else
            {
                Location = restLoc;
                Opacity = 0.97;
            }
            if (IsHandleCreated) Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(10));
            Invalidate();
            if (!wasVisible)
            {
                Motion.To(this, "pop", 0f, 1f, Motion.PopupMs, v =>
                {
                    if (IsDisposed || !Visible) return;
                    Opacity = Math.Max(0.01, 0.97 * v);
                    Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(SlidePx * (1f - v)));
                }, Motion.EaseOut, allowHidden: true);
            }
        }

        // run the action, as a click on it does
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
            if (Visible) Hide();
        }

        void Step()
        {
            if (sticky) return;
            if (action != null && Bounds.Contains(Cursor.Position)) { shownAt = DateTime.UtcNow; Opacity = 0.97; Location = restLoc; return; }
            double holdMs = Math.Max(Settings.MinOsdSeconds, Math.Min(Settings.MaxOsdSeconds, HoldSeconds)) * 1000.0;
            double hold = action != null ? Math.Max(ActionHoldMs, holdMs) : holdMs;
            double ms = (DateTime.UtcNow - shownAt).TotalMilliseconds;
            if (ms < hold) return;
            if (!Motion.AnimationsEnabled) { Dismiss(); return; }
            double t = Math.Min(1.0, (ms - hold) / FadeMs);
            if (t >= 1) { Dismiss(); return; }
            float e = Motion.EaseOut((float)t);
            Opacity = Math.Max(0.01, 0.97 * (1f - e));
            Location = new Point(restLoc.X, restLoc.Y + (int)Math.Round(SlidePx * e));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool now = ActionRect.Contains(e.Location);
            if (now == hot) return;
            hot = now;
            Cursor = hot ? Cursors.Hand : Cursors.Default;
            Motion.To(this, "act", actionHoverT, hot ? 1f : 0f, Motion.HoverMs, v => { actionHoverT = v; Invalidate(); }, Motion.EaseOut);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot)
            {
                hot = false;
                Motion.To(this, "act", actionHoverT, 0f, Motion.HoverMs, v => { actionHoverT = v; Invalidate(); }, Motion.EaseOut);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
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

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Card);
            var surface = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float rad = S(10);
            Theme.Fill(g, surface, Theme.Card, rad);
            Theme.DrawTopHighlight(g, surface, rad);
            Theme.Stroke(g, surface, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, rad, Math.Max(1, s));

            var dot = new PointF(S(20), Height / 2f);
            Theme.Disc(g, dot, S(6), Color.FromArgb(40, Theme.Accent));
            Theme.Disc(g, dot, S(4), Theme.Accent);
            int right = action != null ? actionW + S(12) : 0;
            using (var f = Theme.UiSemi(10f, s))
                TextRenderer.DrawText(g, text, f, new Rectangle(S(32), 0, Width - S(40) - right, Height), Theme.Text, Ux.L);
            if (action == null) return;
            var r = ActionRect;
            Theme.FillAccent(g, r, r.Height / 2f, actionHoverT, 0f, topHighlight: true);
            using (var f = Theme.UiSemi(9f, s)) TextRenderer.DrawText(g, actionText ?? "", f, r, Theme.Ink, Ux.C);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); timer.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
