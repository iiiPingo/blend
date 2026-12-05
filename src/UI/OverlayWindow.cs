using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Blend
{
    // A bar floating over the video. mpv owns its own surface, so the bars are small owned windows on top of it:
    // never activated (keys stay with the main window), gone when hidden so nothing sits over the picture.
    sealed class OverlayWindow : Form
    {
        readonly Control content;
        readonly bool rounded;
        readonly double full;
        readonly int slideDir;       // -1 = slide down from top, +1 = slide up from bottom, 0 = fade only
        public const double FadeInMs = 80, FadeOutMs = 180 / 1.38;   // ~130 ms: out 1.38x quicker than before
        const int SlidePx = 5;
        Rectangle restBounds;
        float animT;
        bool wanted;

        public OverlayWindow(Control content, bool rounded, double opacity, int slideDir = 0)
        {
            this.content = content;
            this.rounded = rounded;
            full = opacity;
            this.slideDir = slideDir;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bar;
            content.Dock = DockStyle.Fill;
            Controls.Add(content);
            Opacity = 0.01;
        }

        public bool Wanted => wanted;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE
                if (rounded) cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW for floating bottom bar
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyEdge();
        }

        public void ApplyEdge()
        {
            if (!IsHandleCreated) return;
            if (rounded) Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, 8f);
        }

        public void SetTargetBounds(Rectangle r)
        {
            if (restBounds == r && Bounds.Size == r.Size) return;
            restBounds = r;
            ApplyAnim(animT);
        }

        void ApplyAnim(float t)
        {
            animT = Motion.Clamp01(t);
            Opacity = Math.Max(0.01, full * animT);
            if (!restBounds.IsEmpty)
            {
                int dy = slideDir != 0 && Motion.AnimationsEnabled ? (int)Math.Round(slideDir * SlidePx * (1f - animT)) : 0;
                var want = new Rectangle(restBounds.X, restBounds.Y + dy, restBounds.Width, restBounds.Height);
                if (Bounds != want) Bounds = want;
            }
        }

        public void Retheme()
        {
            BackColor = Theme.Bar;
            ApplyEdge();
            if (content != null && !content.IsDisposed) content.Invalidate();
        }

        public void DetachContent()
        {
            if (content != null && Controls.Contains(content)) Controls.Remove(content);
        }

        public void AttachContent()
        {
            if (content == null || content.IsDisposed) return;
            content.Dock = DockStyle.Fill;
            if (!Controls.Contains(content)) Controls.Add(content);
        }

        public void SetShown(Form owner, bool show, bool instant = false)
        {
            if (show == wanted && !instant) return;
            wanted = show;
            if (show && !Visible)
            {
                animT = instant || !Motion.AnimationsEnabled ? 1f : 0f;
                ApplyAnim(animT);
                if (Owner == null) Show(owner); else Visible = true;
            }
            if (instant || !Motion.AnimationsEnabled)
            {
                Motion.Cancel(this, "show");
                if (show) ApplyAnim(1f);
                else { animT = 0f; Hide(); }
            }
            else if (Visible)
            {
                double ms = show ? Motion.BarInMs : FadeOutMs;
                Motion.To(this, "show", animT, show ? 1f : 0f, ms, ApplyAnim, show ? (Func<float, float>)Motion.EaseOut : Motion.EaseInOut, () =>
                {
                    if (!wanted && !IsDisposed) Hide();
                }, allowHidden: true);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)Native.MA_NOACTIVATE;
                // a click on a bar still brings Blend forward, without the bar itself taking focus
                var o = Owner;
                if (o != null && Form.ActiveForm == null) o.BeginInvoke((Action)o.Activate);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Alt+F4 never reaches a window that can't be active; closing comes only from the owner
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Motion.Cancel(this);
            base.Dispose(disposing);
        }
    }

    // In-window bottom container for BottomBar when "Show progress bar in screen share" is enabled.
    // Sits docked below VideoHost (zero overlap with mpv's DXGI surface) so window capture (Discord/OBS)
    // includes the playback bar cleanly with no flicker or mouse-input interference.
    sealed class DockBarHost : Control
    {
        public DockBarHost()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Dock = DockStyle.Bottom;
            BackColor = Theme.Bar;
            Visible = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bar);
            var edge = Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border;
            using (var pen = new Pen(edge))
                e.Graphics.DrawLine(pen, 0, 0, Width, 0);
        }
    }

    // A small dark label for the button under the mouse (the native tooltip is a light box)
    sealed class HintWindow : Form
    {
        float s;
        readonly Timer delay = new Timer { Interval = 450 };
        Control target;
        Rectangle anchor;
        string text;
        bool above;

        public HintWindow(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            delay.Tick += (o, e) => { delay.Stop(); Log.Safe(Pop); };
        }

        int S(float v) => (int)Math.Round(v * s);
        public void SetScale(float scale) { s = scale; }
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20;   // tool window, never active, clicks pass through
                cp.ClassStyle |= 0x20000;                  // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(6));
        }

        // show text beside a client rectangle of a control after a short rest; null text hides it
        public void Point(Control c, Rectangle clientRect, string message, bool showAbove)
        {
            Cancel();
            if (c == null || string.IsNullOrEmpty(message)) return;
            target = c; anchor = clientRect; text = message; above = showAbove;
            delay.Start();
        }

        public void Cancel()
        {
            delay.Stop();
            Motion.Cancel(this, "fade");
            if (Visible) Hide();
        }

        void Pop()
        {
            if (target == null || target.IsDisposed || !target.Visible) return;
            var r = target.RectangleToScreen(anchor);
            var wa = Screen.FromRectangle(r).WorkingArea;
            using (var f = Theme.Ui(9f, s))
            {
                int w = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(20);
                Size = new Size(Math.Min(w, Math.Max(S(120), wa.Width - S(16))), S(28));
            }
            int x = Math.Max(wa.Left + S(4), Math.Min(wa.Right - Width - S(4), r.X + (r.Width - Width) / 2));
            int restY = above ? r.Top - Height - S(8) : r.Bottom + S(6);
            int slide = above ? S(4) : -S(4);
            Opacity = Motion.AnimationsEnabled ? 0.01 : 0.98;
            Location = new Point(x, Motion.AnimationsEnabled ? restY + slide : restY);
            Show();
            if (IsHandleCreated) Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(6));
            Invalidate();
            Motion.To(this, "fade", 0f, 1f, Motion.HoverMs, v =>
            {
                if (IsDisposed || !Visible) return;
                Opacity = Math.Max(0.01, 0.98 * v);
                Location = new Point(x, restY + (int)Math.Round(slide * (1f - v)));
            }, Motion.EaseOut, allowHidden: true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.MenuBack);
            Theme.DrawTopHighlight(e.Graphics, new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), S(6));
            using (var f = Theme.Ui(9f, s)) TextRenderer.DrawText(e.Graphics, text ?? "", f, ClientRectangle, Theme.Text, Ux.C);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); delay.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // Ultra-slim click-through 2px accent progress strip flush along the top edge of Blend while
    // downloading a stream and TopBar is auto-hidden. Never activates and never blocks resize/drag.
    sealed class TopProgressStrip : Form
    {
        double percent;

        public TopProgressStrip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bar;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                return cp;
            }
        }

        public void SetProgress(double pct)
        {
            double clamped = Math.Max(0, Math.Min(100, pct));
            if (Math.Abs(clamped - percent) < 0.05) return;
            percent = clamped;
            if (Visible) Invalidate();
        }

        public void SetShown(Form owner, bool show)
        {
            if (show)
            {
                if (!Visible)
                {
                    if (Owner == null && owner != null) Show(owner);
                    else Visible = true;
                }
                Invalidate();
            }
            else if (Visible)
            {
                Hide();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bar);
            using (var track = new SolidBrush(Color.FromArgb(40, Theme.Accent)))
                g.FillRectangle(track, 0, 0, Width, Height);
            double frac = Math.Max(0, Math.Min(100, percent)) / 100.0;
            int fillW = frac > 0 ? Math.Max(2, (int)Math.Round(Width * frac)) : 0;
            if (fillW > 0)
            {
                using (var fill = new SolidBrush(Theme.Accent))
                    g.FillRectangle(fill, 0, 0, Math.Min(Width, fillW), Height);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            base.OnFormClosing(e);
        }
    }
}
