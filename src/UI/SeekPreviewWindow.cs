using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Floating 16:9 smoked-glass thumbnail + anchored dark translucent timestamp pill above the seekbar.
    // Non-activating and click-through (32-bit premultiplied UpdateLayeredWindow + feathered shadow).
    // Glides horizontally across the seekbar with a snappy spring and fades/rises 8px on enter/leave.
    sealed class SeekPreviewWindow : Form
    {
        float s;
        Font fTime;
        Image thumb;
        string timeText = "";
        readonly Surface.LayeredPresenter presenter = new Surface.LayeredPresenter();
        readonly Surface.LayeredPopupWindow shadowWin = new Surface.LayeredPopupWindow(clickThrough: true);

        bool wantVisible;
        float enterT;
        float currentX;
        int targetX;
        int restY;
        bool hasInitialX;

        public SeekPreviewWindow(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            // on top through WS_EX_TOPMOST, not TopMost = true: that takes focus when the window shows, which closed popups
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
        public float CardRadiusPx => thumb != null ? S(12f) : Height * 0.5f;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Surface.WS_EX_TOOLWINDOW | Surface.WS_EX_NOACTIVATE | Surface.WS_EX_TRANSPARENT | Surface.WS_EX_LAYERED | Surface.WS_EX_TOPMOST;
                return cp;
            }
        }

        public void ShowAt(Control bar, Rectangle seekRect, int mouseX, double seconds, Image image)
        {
            if (bar == null || bar.IsDisposed || !bar.Visible) { HidePreview(); return; }
            thumb = image;
            timeText = BottomBar.Time(seconds);

            Size want;
            if (thumb != null)
                want = new Size(S(184), S(106));
            else
            {
                int tw = TextRenderer.MeasureText(timeText, fTime, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                want = new Size(Math.Max(S(58), tw + S(22)), S(28));
            }
            if (Size != want) Size = want;

            Control coordHost = bar.Parent is OverlayWindow ow && ow.IsHandleCreated ? (Control)ow : bar;
            var barScreen = coordHost.RectangleToScreen(coordHost.ClientRectangle);
            int screenX = coordHost.PointToScreen(new Point(mouseX, 0)).X;
            var wa = Screen.FromRectangle(barScreen).WorkingArea;

            int minX = Math.Max(wa.Left + S(6), barScreen.Left);
            int maxX = Math.Min(wa.Right - Width - S(6), barScreen.Right - Width);
            if (maxX < minX) { minX = wa.Left + S(6); maxX = Math.Max(minX, wa.Right - Width - S(6)); }

            targetX = Math.Max(minX, Math.Min(maxX, screenX - Width / 2));
            restY = Math.Max(wa.Top + S(6), barScreen.Top - Height - S(10));

            bool entering = !wantVisible || !Visible;
            wantVisible = true;

            if (entering || !hasInitialX || !Motion.AnimationsEnabled)
            {
                currentX = targetX;
                hasInitialX = true;
            }
            else if (Math.Abs(currentX - targetX) > 0.4f)
            {
                Motion.SpringTo(this, "glideX", currentX, targetX, v =>
                {
                    currentX = v;
                    if (Visible && !IsDisposed) PresentPreview();
                }, naturalFreq: 38f, dampingRatio: 0.88f, epsilon: 0.25f, allowHidden: true);
            }

            if (entering)
            {
                enterT = Motion.AnimationsEnabled ? 0.02f : 1f;
                if (!Visible) { Show(); Native.RaiseTopMost(Handle); }
                PresentPreview();
                if (Motion.AnimationsEnabled)
                {
                    Motion.To(this, "enter", enterT, 1f, 185, v =>
                    {
                        enterT = v;
                        if (Visible && !IsDisposed) PresentPreview();
                    }, Motion.EaseOutQuint, allowHidden: true);
                }
            }
            else
            {
                PresentPreview();
            }
        }

        public void HidePreview()
        {
            if (!wantVisible && !Visible) return;
            wantVisible = false;
            Motion.Cancel(this, "glideX");

            if (!Visible || !Motion.AnimationsEnabled)
            {
                Motion.Cancel(this, "enter");
                hasInitialX = false;
                thumb = null;
                shadowWin.Hide();
                if (Visible) Hide();
                return;
            }

            Motion.To(this, "enter", enterT, 0f, 145, v =>
            {
                enterT = v;
                if (Visible && !IsDisposed) PresentPreview();
            }, Motion.EaseOutQuint, () =>
            {
                if (!wantVisible && !IsDisposed)
                {
                    hasInitialX = false;
                    thumb = null;
                    shadowWin.Hide();
                    Hide();
                }
            }, allowHidden: true);
        }

        void PresentPreview()
        {
            if (!IsHandleCreated || IsDisposed || Width < 2 || Height < 2) return;
            float k = Motion.Clamp01(enterT);
            int riseDy = Motion.AnimationsEnabled ? (int)Math.Round(S(8) * (1f - k)) : 0;
            var loc = new Point((int)Math.Round(currentX), restY + riseDy);
            if (Location != loc) Location = loc;

            byte masterA = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(255 * k)));
            var bmp = presenter.EnsureCanvas(Width, Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.Clear(Color.Transparent);
                g.CompositingMode = CompositingMode.SourceOver;
                PaintCard(g);
            }
            presenter.Present(Handle, loc, masterA);

            int pad = S(18);
            var shRect = new Rectangle(loc.X - pad, loc.Y - pad, Width + pad * 2, Height + pad * 2);
            float rad = CardRadiusPx;
            shadowWin.RenderAndShow(IntPtr.Zero, shRect, masterA, (g, sz) =>
            {
                Surface.DrawFeatheredShadow(g, new RectangleF(pad, pad, Width, Height), rad, S(15), S(5), 0.95f);
            }, insertBehindHwnd: Handle);
        }

        public void PaintCard(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var card = new RectangleF(0, 0, Width, Height);
            float rad = CardRadiusPx;
            Surface.DrawSmokedGlass(g, card, rad, alpha: (byte)(Theme.Mode == ThemeMode.Oled ? 240 : 234), scale: s);

            if (thumb != null)
            {
                int pad = S(4);
                var ir = new Rectangle(pad, pad, Width - pad * 2, Height - pad * 2);
                float irRad = Math.Max(S(4), rad - pad);
                using (var clip = Theme.Round(ir, irRad))
                {
                    var prev = g.Clip;
                    g.SetClip(clip, CombineMode.Intersect);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(thumb, ir);

                    // Subtle bottom scrim inside thumbnail so the anchored timestamp capsule pops over bright frames
                    int vigH = S(34);
                    Surface.DrawCinematicScrim(g, new Rectangle(ir.X, ir.Bottom - vigH, ir.Width, vigH), fromTop: false, maxAlpha: 135);
                    g.Clip = prev;
                }

                // Subtle 1px inner frame highlight around thumbnail
                Theme.Stroke(g, new RectangleF(ir.X + 0.5f, ir.Y + 0.5f, ir.Width - 1f, ir.Height - 1f), Color.FromArgb(26, 255, 255, 255), irRad, 1f);

                // Crisp dark translucent timestamp pill anchored cleanly at bottom center
                int tw = TextRenderer.MeasureText(timeText, fTime, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
                int pw = Math.Max(S(48), tw + S(16));
                int ph = S(21);
                var pill = new RectangleF(ir.X + (ir.Width - pw) * 0.5f, ir.Bottom - ph - S(5), pw, ph);
                float pillRad = ph * 0.5f;
                Theme.Fill(g, pill, Color.FromArgb(212, 10, 11, 14), pillRad);
                Surface.DrawSpecularRim(g, pill, pillRad, Color.FromArgb(46, 255, 255, 255), Color.FromArgb(14, 255, 255, 255), 1f);
                Surface.DrawText(g, timeText, fTime, pill, Color.White, Ux.C);
            }
            else
            {
                Surface.DrawText(g, timeText, fTime, card, Theme.Text, Ux.C);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.MenuBack);
            PaintCard(e.Graphics);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                shadowWin.Dispose();
                presenter.Dispose();
                fTime.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
