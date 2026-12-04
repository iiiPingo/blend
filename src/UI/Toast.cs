using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // A small rounded "Frame copied" note that fades out. Its own non-activating top-level window,
    // so it can float over mpv's video and never takes focus.
    sealed class Toast : Form
    {
        readonly float s;
        readonly Timer timer = new Timer { Interval = 15 };
        string text = "";
        DateTime shownAt;
        const double HoldMs = 900, FadeMs = 350;

        public Toast(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            timer.Tick += (o, e) => Step();
        }

        int S(float v) => (int)Math.Round(v * s);
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT (clicks pass through)
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCorners(Handle, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
        }

        public string Message => text;

        // text and size (tests render it without showing it)
        public void Prepare(string message)
        {
            text = message ?? "";
            int w;
            using (var f = Theme.UiSemi(10f))
                w = TextRenderer.MeasureText(text, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(52);
            Size = new Size(w, S(38));
        }

        // show near the bottom centre of the video area (screen rect)
        public void Pop(Form owner, Rectangle videoScreenRect, string message)
        {
            Prepare(message);
            Location = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Bottom - Height - S(24));
            Opacity = 0.97;
            shownAt = DateTime.UtcNow;
            if (!Visible) { Owner = owner; Show(owner); }
            Invalidate();
            timer.Start();
        }

        void Step()
        {
            double ms = (DateTime.UtcNow - shownAt).TotalMilliseconds;
            if (ms < HoldMs) return;
            double t = (ms - HoldMs) / FadeMs;
            if (t >= 1) { timer.Stop(); Hide(); return; }
            Opacity = 0.97 * (1 - t);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Card);
            var dot = new PointF(S(20), Height / 2f);
            Theme.Disc(g, dot, S(4), Theme.Accent);
            using (var f = Theme.UiSemi(10f))
                TextRenderer.DrawText(g, text, f, new Rectangle(S(32), 0, Width - S(40), Height), Theme.Text, Ux.L);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
