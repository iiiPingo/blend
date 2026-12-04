using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // First-run card: logo, what's being fetched, a thin accent progress bar, Retry when something failed.
    sealed class SetupView : Control
    {
        float s;
        SetupProgress progress = new SetupProgress { Text = "Getting ready" };
        string error;
        bool retryHover;
        public event Action Retry;

        public SetupView(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
        }

        int S(float v) => (int)Math.Round(v * s);
        public void SetScale(float scale) { if (Math.Abs(s - scale) < 0.001f) return; s = scale; Invalidate(); }

        public void Show(SetupProgress p) { progress = p ?? progress; error = null; Invalidate(); }
        public void Fail(string message) { error = message; Invalidate(); }
        public string ErrorText => error;

        Rectangle Card => new Rectangle((Width - S(380)) / 2, (Height - S(232)) / 2, S(380), S(232));
        Rectangle RetryRect { get { var c = Card; return new Rectangle(c.X + (c.Width - S(120)) / 2, c.Bottom - S(52), S(120), S(32)); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bg);
            var c = Card;
            Theme.Fill(g, c, Theme.Card, S(12));
            Theme.Stroke(g, new RectangleF(c.X + 0.5f, c.Y + 0.5f, c.Width - 1, c.Height - 1), Theme.Hairline, S(12), Math.Max(1, s));
            Logo.Draw(g, new RectangleF(c.X + (c.Width - S(52)) / 2f, c.Y + S(22), S(52), S(52)));
            using (var fTitle = Theme.UiSemi(12f, s))
                TextRenderer.DrawText(g, error == null ? "Getting Blend ready" : "Setup didn't finish", fTitle,
                    new Rectangle(c.X, c.Y + S(84), c.Width, S(26)), Theme.Text, Ux.C);
            using (var f = Theme.Ui(9.5f, s))
            {
                if (error == null)
                {
                    TextRenderer.DrawText(g, progress.Text ?? "", f, new Rectangle(c.X + S(24), c.Y + S(114), c.Width - S(48), S(22)), Theme.Sub, Ux.C);
                    var track = new RectangleF(c.X + S(40), c.Y + S(150), c.Width - S(80), S(4));
                    Theme.Fill(g, track, Theme.Track, track.Height / 2);
                    if (progress.Fraction >= 0)
                        Theme.Fill(g, new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * (float)Math.Min(1, progress.Fraction)), track.Height), Theme.Accent, track.Height / 2);
                    else
                    {
                        // unknown size: a short sliding segment
                        float t = (Environment.TickCount % 1400) / 1400f, w = track.Width * 0.28f;
                        float x = track.X + (track.Width + w) * t - w;
                        var seg = RectangleF.FromLTRB(Math.Max(track.X, x), track.Y, Math.Min(track.Right, x + w), track.Bottom);
                        if (seg.Width > 1) Theme.Fill(g, seg, Theme.Accent, track.Height / 2);
                    }
                    if (progress.Total > 0)
                        TextRenderer.DrawText(g, Mb(progress.Bytes) + " of " + Mb(progress.Total), f, new Rectangle(c.X, c.Y + S(166), c.Width, S(22)), Theme.Dim, Ux.C);
                }
                else
                {
                    TextRenderer.DrawText(g, error, f, new Rectangle(c.X + S(24), c.Y + S(114), c.Width - S(48), S(44)), Theme.Red,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                    var r = RetryRect;
                    Theme.Fill(g, r, retryHover ? Theme.AccentHover : Theme.Accent, S(6));
                    using (var fb = Theme.UiSemi(10f, s)) TextRenderer.DrawText(g, "Retry", fb, r, Theme.Ink, Ux.C);
                }
            }
        }

        public static string Mb(long b) => (b / 1048576.0).ToString("0.0") + " MB";

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool h = error != null && RetryRect.Contains(e.Location);
            if (h != retryHover) { retryHover = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && error != null && RetryRect.Contains(e.Location)) Retry?.Invoke();
        }
    }
}
