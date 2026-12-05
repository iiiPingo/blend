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

    // The small floating volume bar that shows for a moment when the wheel or a key changes the volume, without
    // bringing up the control bars. Its own click-through window over mpv's video.
    sealed class VolumeHud : Form
    {
        public const int HudWidth = 236, HudHeight = 40;
        const double FadeMs = 220, Full = 0.95;
        public double HoldSeconds { get; set; } = Settings.DefaultOsdSeconds;
        float s;
        readonly Timer timer = new Timer { Interval = 15 };
        Font fText, fIcon;
        DateTime shownAt;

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
            fIcon = Theme.Icons(11.5f, s);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            timer.Tick += (o, e) => Step();
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            fText?.Dispose(); fIcon?.Dispose();
            fText = Theme.UiSemi(9.5f, s);
            fIcon = Theme.Icons(11.5f, s);
            Size = new Size(S(ZoomPercent >= 0 ? 128 : HudWidth), S(HudHeight));
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x20;   // tool window, never active, clicks and wheel pass through
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.RoundCorners(Handle, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
        }

        public void Prepare(double volume, bool muted)
        {
            Volume = volume;
            Muted = muted;
            ZoomPercent = -1;
            Size = new Size(S(HudWidth), S(HudHeight));
        }

        // the zoom: a magnifier and the percentage, in a smaller pill
        public void PrepareZoom(int percent)
        {
            ZoomPercent = Math.Max(0, percent);
            Size = new Size(S(128), S(HudHeight));
        }

        public void PopZoom(Form owner, Rectangle videoScreenRect, int percent)
        {
            BackColor = Theme.Card;
            PrepareZoom(percent);
            Show_(owner, videoScreenRect);
        }

        // centred near the top of the video area (screen rect), below where the top bar sits
        public void Pop(Form owner, Rectangle videoScreenRect, double volume, bool muted)
        {
            BackColor = Theme.Card;
            Prepare(volume, muted);
            Show_(owner, videoScreenRect);
        }

        void Show_(Form owner, Rectangle videoScreenRect)
        {
            Location = new Point(videoScreenRect.X + (videoScreenRect.Width - Width) / 2, videoScreenRect.Y + S(TopBar.BarHeight + 14));
            Opacity = Full;
            shownAt = DateTime.UtcNow;
            if (!Visible) { Owner = owner; Show(owner); }
            if (IsHandleCreated) Theme.RoundCorners(Handle, Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border);
            Invalidate();
            timer.Start();
        }

        public void Dismiss()
        {
            timer.Stop();
            if (Visible) Hide();
        }

        void Step()
        {
            double holdMs = Math.Max(Settings.MinOsdSeconds, Math.Min(Settings.MaxOsdSeconds, HoldSeconds)) * 1000.0;
            double ms = (DateTime.UtcNow - shownAt).TotalMilliseconds;
            if (ms < holdMs) return;
            double t = (ms - holdMs) / FadeMs;
            if (t >= 1) { Dismiss(); return; }
            Opacity = Full * (1 - t);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Card);
            if (ZoomPercent >= 0)
            {
                Theme.Glyph(g, Theme.GZoom, fIcon, new Rectangle(S(10), 0, S(28), Height), ZoomPercent == 100 ? Theme.Sub : Theme.Accent);
                TextRenderer.DrawText(g, ZoomPercent == 100 ? "Zoom 100%" : "Zoom " + ZoomPercent + "%", fText, new Rectangle(S(40), 0, Width - S(52), Height), Theme.Text, Ux.L);
                return;
            }
            bool silent = Muted || Volume <= 0;
            Theme.Glyph(g, silent ? Theme.GMute : Theme.GVolume, fIcon, new Rectangle(S(8), 0, S(28), Height), silent ? Theme.Sub : Theme.Text);

            var track = new RectangleF(S(44), Height / 2f - S(3), Width - S(44) - S(62), S(6));
            Theme.Fill(g, track, Theme.Track, track.Height / 2);
            float f = (float)Math.Max(0, Math.Min(1, Volume / 150.0)), tick = track.X + track.Width * (100f / 150f);
            if (f > 0)
            {
                float upTo = Math.Max(track.Height, track.Width * Math.Min(f, 100f / 150f));
                Theme.Fill(g, new RectangleF(track.X, track.Y, upTo, track.Height), silent ? Theme.Dim : Theme.Accent, track.Height / 2);
                // past 100% is boost, in a warning colour
                if (Volume > 100) Theme.Fill(g, new RectangleF(tick, track.Y, track.X + track.Width * f - tick, track.Height), silent ? Theme.Dim : Theme.Red, 0);
            }
            using (var b = new SolidBrush(Theme.Sub)) g.FillRectangle(b, tick - 0.5f, track.Y - S(3), 1, track.Height + S(6));

            TextRenderer.DrawText(g, Muted ? "Muted" : (int)Math.Round(Volume) + "%", fText, new Rectangle(Width - S(58), 0, S(46), Height), Muted ? Theme.Sub : Theme.Text, Ux.R);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { timer.Dispose(); fText.Dispose(); fIcon.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
