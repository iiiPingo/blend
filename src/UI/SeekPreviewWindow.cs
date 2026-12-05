using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Floating 16:9 thumbnail + timestamp preview shown above the seek bar on hover.
    // Non-activating and click-through; shows only the timestamp until frames are ready.
    sealed class SeekPreviewWindow : Form
    {
        float s;
        Font fTime;
        Image thumb;
        string timeText = "";

        public SeekPreviewWindow(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = true;
            BackColor = Theme.MenuBack;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            fTime = Theme.UiSemi(8.75f, s);
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            fTime?.Dispose();
            fTime = Theme.UiSemi(8.75f, s);
        }

        int S(float v) => (int)Math.Round(v * s);
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT
                cp.ClassStyle |= 0x20000;                  // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (IsHandleCreated && !Theme.IsWin11)
                Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8));
        }

        public void ShowAt(Control bar, Rectangle seekRect, int mouseX, double seconds, Image image)
        {
            if (bar == null || bar.IsDisposed || !bar.Visible) { HidePreview(); return; }
            thumb = image;
            timeText = BottomBar.Time(seconds);

            Size want;
            if (thumb != null)
                want = new Size(S(168), S(90 + 28));
            else
            {
                int tw = TextRenderer.MeasureText(timeText, fTime, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                want = new Size(Math.Max(S(50), tw + S(18)), S(26));
            }
            if (Size != want) Size = want;

            var sr = bar.RectangleToScreen(seekRect);
            var barScreen = bar.RectangleToScreen(bar.ClientRectangle);
            int screenX = bar.PointToScreen(new Point(mouseX, 0)).X;
            var wa = Screen.FromRectangle(barScreen).WorkingArea;
            int minX = Math.Max(wa.Left + S(6), barScreen.Left);
            int maxX = Math.Min(wa.Right - Width - S(6), barScreen.Right - Width);
            if (maxX < minX) { minX = wa.Left + S(6); maxX = Math.Max(minX, wa.Right - Width - S(6)); }
            int x = Math.Max(minX, Math.Min(maxX, screenX - Width / 2));
            int y = Math.Max(wa.Top + S(6), barScreen.Top - Height - S(8));
            Location = new Point(x, y);
            BackColor = Theme.MenuBack;
            if (!Visible) Show();
            if (IsHandleCreated) Theme.ApplyFloatingSurface(this, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, S(8));
            Invalidate();
        }

        public void HidePreview()
        {
            thumb = null;
            if (Visible) Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.MenuBack);

            var surface = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float rad = S(8);
            Theme.Fill(g, surface, Theme.MenuBack, rad);
            Theme.DrawTopHighlight(g, surface, rad);

            if (thumb != null)
            {
                var ir = new Rectangle(S(4), S(4), Width - S(8), S(90));
                using (var clip = Theme.Round(ir, S(5)))
                {
                    var prev = g.Clip;
                    g.SetClip(clip, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(thumb, ir);
                    g.Clip = prev;
                }
                Theme.Stroke(g, new RectangleF(ir.X + 0.5f, ir.Y + 0.5f, ir.Width - 1f, ir.Height - 1f), Theme.TopHighlight, S(5), 1f);
                TextRenderer.DrawText(g, timeText, fTime, new Rectangle(0, ir.Bottom + S(2), Width, Height - ir.Bottom - S(4)), Theme.Text, Ux.C);
            }
            else
            {
                TextRenderer.DrawText(g, timeText, fTime, ClientRectangle, Theme.Text, Ux.C);
            }

            Theme.Stroke(g, surface, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border, rad, Math.Max(1, s));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) fTime.Dispose();
            base.Dispose(disposing);
        }
    }
}
