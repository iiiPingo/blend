using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // Scroll wheel volume (pure, tested): wheel and touchpad deltas to whole notches, and the new level.
    sealed class VolumeWheel
    {
        int rest;

        public int Notches(int delta)
        {
            if (Math.Sign(delta) != Math.Sign(rest)) rest = 0;     // turned round: start clean
            rest += delta;
            int n = rest / 120;
            rest -= n * 120;
            return n;
        }

        public static int Level(double volume, int notches, int step) => (int)Math.Max(0, Math.Min(150, Math.Round(volume) + notches * step));
    }

    // Floating smoked-glass volume & zoom capsule over libmpv's video (32-bit UpdateLayeredWindow + feathered shadow).
    // Click-through, non-activating, glides 12px on Quintic ease-out without waking the main control bars.
    sealed class VolumeHud : Form
    {
        public const int HudWidth = 236, HudHeight = 40;
        const double FadeMs = 215;
        const int BaseSlidePx = 12;
        public double HoldSeconds { get; set; } = Settings.DefaultOsdSeconds;

        float s;
        readonly Timer timer = new Timer { Interval = 12 };
        readonly Surface.LayeredPresenter presenter = new Surface.LayeredPresenter();
        readonly Surface.LayeredPopupWindow shadowWin = new Surface.LayeredPopupWindow(clickThrough: true);
        Font fText;
        DateTime shownAt;
        Point restLoc;
        float currentAlpha = 1f;

        public double Volume { get; private set; } = 100;
        public bool Muted { get; private set; }
        public int ZoomPercent { get; private set; } = -1;     // >= 0: showing the zoom, not the volume

        public VolumeHud(float scale)
        {
            s = scale;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Card;
            Size = new Size(S(HudWidth), S(HudHeight));
            fText = Theme.UiSemi(9.5f, s);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            timer.Tick += (o, e) => Step();
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            fText?.Dispose();
            fText = Theme.UiSemi(9.5f, s);
            Size = new Size(S(ZoomPercent >= 0 ? 136 : HudWidth), S(HudHeight));
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);
        protected override bool ShowWithoutActivation => true;
        public float CapsuleRadiusPx => Height * 0.5f;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Surface.WS_EX_TOOLWINDOW | Surface.WS_EX_NOACTIVATE | Surface.WS_EX_TRANSPARENT | Surface.WS_EX_LAYERED;
                return cp;
            }
        }

        public void Prepare(double volume, bool muted)
        {
            Volume = volume;
            Muted = muted;
            ZoomPercent = -1;
            Size = new Size(S(HudWidth), S(HudHeight));
        }

        public void PrepareZoom(int percent)
        {
            ZoomPercent = Math.Max(0, percent);
            Size = new Size(S(136), S(HudHeight));
        }

        public void PopZoom(Form owner, Rectangle videoScreenRect, int percent)
        {
            PrepareZoom(percent);
            Show_(owner, videoScreenRect);
        }

        public void Pop(Form owner, Rectangle videoScreenRect, double volume, bool muted)
        {
            Prepare(volume, muted);
            Show_(owner, videoScreenRect);
        }

        void Show_(Form owner, Rectangle videoScreenRect)
        {
            restLoc = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Y + S(TopBar.BarHeight + 14));
            shownAt = DateTime.UtcNow;
            bool wasVisible = Visible;
            int slidePx = S(BaseSlidePx);

            if (!wasVisible)
            {
                currentAlpha = Motion.AnimationsEnabled ? 0.02f : 1f;
                var startLoc = new Point(restLoc.X, restLoc.Y - (Motion.AnimationsEnabled ? slidePx : 0));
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
                        var loc = new Point(restLoc.X, restLoc.Y - (int)Math.Round(slidePx * (1f - v)));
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
            timer.Start();
        }

        void PresentCapsule(Point loc, float alphaT)
        {
            if (!IsHandleCreated || IsDisposed || Width < 2 || Height < 2) return;
            byte masterA = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(250 * Motion.Clamp01(alphaT))));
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

        public void Dismiss()
        {
            timer.Stop();
            Motion.Cancel(this, "pop");
            shadowWin.Hide();
            if (Visible) Hide();
        }

        void Step()
        {
            double holdMs = Math.Max(Settings.MinOsdSeconds, Math.Min(Settings.MaxOsdSeconds, HoldSeconds)) * 1000.0;
            double ms = (DateTime.UtcNow - shownAt).TotalMilliseconds;
            if (ms < holdMs) return;
            if (!Motion.AnimationsEnabled) { Dismiss(); return; }
            double t = Math.Min(1.0, (ms - holdMs) / FadeMs);
            if (t >= 1) { Dismiss(); return; }
            float e = Motion.EaseOutQuint((float)t);
            currentAlpha = 1f - e;
            var loc = new Point(restLoc.X, restLoc.Y - (int)Math.Round(S(BaseSlidePx) * e));
            Location = loc;
            PresentCapsule(loc, currentAlpha);
        }

        public void PaintCapsule(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            var surface = new RectangleF(0, 0, Width, Height);
            float rad = CapsuleRadiusPx;
            Surface.DrawSmokedGlass(g, surface, rad, alpha: (byte)(Theme.Mode == ThemeMode.Oled ? 238 : 230), scale: s);

            if (ZoomPercent >= 0)
            {
                DrawVectorZoom(g, S(22), Height * 0.5f, ZoomPercent == 100 ? Theme.Sub : Theme.Accent);
                Surface.DrawText(g, ZoomPercent == 100 ? "Zoom 100%" : "Zoom " + ZoomPercent + "%", fText,
                    new RectangleF(S(38), 0, Width - S(48), Height), Theme.Text, Ux.L);
                return;
            }

            bool silent = Muted || Volume <= 0;
            DrawVectorSpeaker(g, S(22), Height * 0.5f, silent, Volume, silent ? Theme.Sub : Theme.Text);

            var track = new RectangleF(S(42), Height / 2f - 2.8f * s, Width - S(42) - S(60), 5.6f * s);
            Theme.Fill(g, track, Color.FromArgb(165, Theme.Track), track.Height / 2f);
            float f = (float)Math.Max(0, Math.Min(1, Volume / 150.0));
            float tick = track.X + track.Width * (100f / 150f);
            if (f > 0)
            {
                float upTo = Math.Max(track.Height, track.Width * Math.Min(f, 100f / 150f));
                var fillR = new RectangleF(track.X, track.Y, upTo, track.Height);
                if (silent) Theme.Fill(g, fillR, Theme.Dim, track.Height / 2f);
                else Surface.DrawPrimaryAccent(g, fillR, track.Height / 2f, 0.25f, 0f, s, specularRim: false);

                if (Volume > 100)
                    Theme.Fill(g, new RectangleF(tick, track.Y, track.X + track.Width * f - tick, track.Height), silent ? Theme.Dim : Theme.Red, track.Height / 2f);
            }
            g.FillRectangle(Theme.Brush(Color.FromArgb(190, Theme.Sub)), tick - 0.5f, track.Y - S(2.5f), Math.Max(1f, s * 0.9f), track.Height + S(5f));

            Surface.DrawText(g, Muted ? "Muted" : (int)Math.Round(Volume) + "%", fText,
                new RectangleF(Width - S(58), 0, S(44), Height), Muted ? Theme.Sub : Theme.Text, Ux.R);
        }

        void DrawVectorSpeaker(Graphics g, float cx, float cy, bool silent, double vol, Color col)
        {
            using (var path = new GraphicsPath())
            {
                float lx = cx - 6.8f * s;
                path.AddPolygon(new[]
                {
                    new PointF(lx, cy - 2.4f * s),
                    new PointF(lx + 3.2f * s, cy - 2.4f * s),
                    new PointF(lx + 7.2f * s, cy - 5.8f * s),
                    new PointF(lx + 7.2f * s, cy + 5.8f * s),
                    new PointF(lx + 3.2f * s, cy + 2.4f * s),
                    new PointF(lx, cy + 2.4f * s),
                });
                g.FillPath(Theme.Brush(col), path);
                using (var penJoin = new Pen(col, 1.2f * s) { LineJoin = LineJoin.Round })
                    g.DrawPath(penJoin, path);
            }

            using (var pen = new Pen(col, Math.Max(1.3f, 1.45f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (silent)
                {
                    float x0 = cx + 2.6f * s, d = 2.6f * s;
                    g.DrawLine(pen, x0, cy - d, x0 + d * 1.8f, cy + d);
                    g.DrawLine(pen, x0 + d * 1.8f, cy - d, x0, cy + d);
                }
                else
                {
                    if (vol > 2)
                    {
                        float r1 = 3.8f * s;
                        g.DrawArc(pen, cx - 1.2f * s - r1, cy - r1, r1 * 2f, r1 * 2f, -42f, 84f);
                    }
                    if (vol >= 55)
                    {
                        float r2 = 6.8f * s;
                        g.DrawArc(pen, cx - 1.2f * s - r2, cy - r2, r2 * 2f, r2 * 2f, -45f, 90f);
                    }
                }
            }
        }

        void DrawVectorZoom(Graphics g, float cx, float cy, Color col)
        {
            using (var pen = new Pen(col, Math.Max(1.4f, 1.6f * s)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                float r = 4.8f * s;
                g.DrawEllipse(pen, cx - r - 1.2f * s, cy - r - 1.2f * s, r * 2f, r * 2f);
                g.DrawLine(pen, cx + 2.3f * s, cy + 2.3f * s, cx + 6.0f * s, cy + 6.0f * s);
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
                fText.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
