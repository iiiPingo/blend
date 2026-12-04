using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Blend
{
    // The control bar: one custom-drawn control with hit areas (Pour-style), so every button is crisp and anti-aliased.
    // Stage 1 Steps 1-3: play/pause, seek, time, volume to 150%, Anime4K pill, Hold to compare, Remove black bars,
    // Copy frame, Settings. Step 4 grows this into the floating auto-hiding bar.
    sealed class BottomBar : Control
    {
        readonly float s;
        readonly Font fText, fSmall, fIcon, fIconBig;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        string hover, pressed;

        // what the bar shows (set by the window, then Invalidate)
        public double Position, Duration, Volume = 100;
        public bool Paused = true, Muted, HasFile;
        public Anime4KMode Anime4K;
        public bool Comparing, BlackBars, BlackBarsBusy;
        public List<double> Chapters = new List<double>();

        public event Action PlayPause, MuteToggle, BlackBarsToggle, CopyFrame, OpenSettings, OpenFile, CompareDown, CompareUp;
        public event Action<double> Seek;              // 0..1
        public event Action<int> VolumeChange;         // 0..150
        public event Action<Rectangle> Anime4KMenu, CopyMenu;   // anchor in client coords

        public BottomBar(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = S(68);
            fText = Theme.Ui(9.5f);
            fSmall = Theme.UiSemi(9f);
            fIcon = Theme.Icons(12f);
            fIconBig = Theme.Icons(14f);
        }

        int S(float v) => (int)Math.Round(v * s);

        // ---------------------------------------------------------------- layout (also used by the tests)
        public Rectangle SeekRect => new Rectangle(S(16), S(4), Math.Max(S(40), Width - S(32)), S(16));
        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }

        void DoLayout()
        {
            hits.Clear();
            int y = S(24), h = S(36), x = S(10);
            hits["play"] = new Rectangle(x, y, h, h); x += h + S(4);
            hits["mute"] = new Rectangle(x, y, h, h); x += h;
            hits["volume"] = new Rectangle(x + S(4), y, S(96), h); x += S(104);
            hits["time"] = new Rectangle(x + S(8), y, S(150), h);
            int r = Width - S(10);
            r -= h; hits["settings"] = new Rectangle(r, y, h, h); r -= S(4);
            r -= h; hits["copy"] = new Rectangle(r, y, h, h); r -= S(4);
            r -= h; hits["bars"] = new Rectangle(r, y, h, h); r -= S(4);
            r -= h; hits["compare"] = new Rectangle(r, y, h, h); r -= S(6);
            int pillW = S(126);
            r -= pillW; hits["anime4k"] = new Rectangle(r, y + S(4), pillW, h - S(8));
            if (!HasFile) hits["open"] = new Rectangle(hits["time"].Right + S(4), y + S(4), S(96), h - S(8));
            hits["seek"] = SeekRect;
        }

        public static string Time(double sec)
        {
            if (double.IsNaN(sec) || sec < 0) sec = 0;
            var t = TimeSpan.FromSeconds(Math.Floor(sec));
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00");
        }

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            DoLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bar);
            if (Theme.Hairline != Color.Empty)
                using (var p = new Pen(Theme.Hairline)) { g.SmoothingMode = SmoothingMode.None; g.DrawLine(p, 0, 0, Width, 0); g.SmoothingMode = SmoothingMode.AntiAlias; }

            // seek bar: thin track, accent fill, chapter ticks, knob on hover/drag
            var sr = SeekRect;
            float frac = Duration > 0 ? (float)Math.Max(0, Math.Min(1, Position / Duration)) : 0;
            bool seekHot = hover == "seek" || pressed == "seek";
            float th = seekHot ? S(5) : S(3);
            var track = new RectangleF(sr.X, sr.Y + (sr.Height - th) / 2f, sr.Width, th);
            Theme.Fill(g, track, Theme.Track, th / 2);
            if (frac > 0) Theme.Fill(g, new RectangleF(track.X, track.Y, Math.Max(th, track.Width * frac), th), Theme.Accent, th / 2);
            if (Duration > 0)
                foreach (var c in Chapters)
                    if (c > 0.5 && c < Duration - 0.5)
                    {
                        float cx = track.X + track.Width * (float)(c / Duration);
                        using (var b = new SolidBrush(Theme.Bar)) g.FillRectangle(b, cx - S(1), track.Y, S(2), track.Height);
                    }
            if (seekHot && HasFile) Theme.Disc(g, new PointF(track.X + track.Width * frac, track.Y + th / 2), S(7), Theme.Text);

            Button(g, "play", Paused ? Theme.GPlay : Theme.GPause, fIconBig, false);
            Button(g, "mute", Muted || Volume <= 0 ? Theme.GMute : Theme.GVolume, fIcon, false);

            // volume slider: 0..150, a tick at 100%
            var vr = hits["volume"];
            var vt = new RectangleF(vr.X + S(4), vr.Y + vr.Height / 2f - S(1.5f), vr.Width - S(8), S(3));
            Theme.Fill(g, vt, Theme.Track, S(1.5f));
            float vf = (float)Math.Max(0, Math.Min(1, Volume / 150.0));
            Color vc = Volume > 100 ? Theme.Mix(Theme.Accent, Theme.Red, 0.35f) : Theme.Accent;
            if (!Muted && vf > 0) Theme.Fill(g, new RectangleF(vt.X, vt.Y, Math.Max(S(3), vt.Width * vf), vt.Height), vc, S(1.5f));
            float tick = vt.X + vt.Width * (100f / 150f);
            using (var b = new SolidBrush(Theme.Sub)) g.FillRectangle(b, tick - 0.5f, vt.Y - S(3), 1, vt.Height + S(6));
            if (hover == "volume" || pressed == "volume") Theme.Disc(g, new PointF(vt.X + vt.Width * vf, vt.Y + vt.Height / 2), S(6), Theme.Text);

            var tr = hits["time"];
            string time = HasFile ? Time(Position) + " / " + Time(Duration) : "No video";
            TextRenderer.DrawText(g, time, fText, tr, HasFile ? Theme.Text : Theme.Dim, Ux.L);
            if (hover == "volume" || pressed == "volume")
                TextRenderer.DrawText(g, (int)Math.Round(Volume) + "%", fSmall, tr, Theme.Sub, Ux.R);

            if (hits.TryGetValue("open", out var or))
            {
                Theme.Fill(g, or, hover == "open" ? Theme.AccentHover : Theme.Accent, or.Height / 2f);
                TextRenderer.DrawText(g, "Open video", fSmall, or, Theme.Ink, Ux.C);
            }

            // Anime4K pill: "Anime4K  Off / Fast / Balanced / HQ"
            var ar = hits["anime4k"];
            bool aOn = Anime4K != Anime4KMode.Off;
            Theme.Fill(g, ar, hover == "anime4k" ? Theme.CardHi : Theme.Card, ar.Height / 2f);
            Theme.Stroke(g, new RectangleF(ar.X + 0.5f, ar.Y + 0.5f, ar.Width - 1, ar.Height - 1), aOn && !Comparing ? Theme.Accent : Theme.Hairline, ar.Height / 2f, Math.Max(1, s));
            Theme.Disc(g, new PointF(ar.X + S(14), ar.Y + ar.Height / 2f), S(3.5f), aOn ? (Comparing ? Theme.Sub : Theme.Accent) : Theme.Dim);
            var lab = new Rectangle(ar.X + S(24), ar.Y, ar.Width - S(30), ar.Height);
            TextRenderer.DrawText(g, "Anime4K", fText, lab, Theme.Sub, Ux.L);
            TextRenderer.DrawText(g, Comparing ? "Original" : Blend.Anime4K.Label(Anime4K), fSmall, lab, aOn ? Theme.Text : Theme.Dim, Ux.R);

            Button(g, "compare", Theme.GCompare, fIcon, Comparing, aOn);
            Button(g, "bars", Theme.GCrop, fIcon, BlackBars);
            if (BlackBarsBusy) Theme.Disc(g, new PointF(hits["bars"].Right - S(8), hits["bars"].Y + S(8)), S(3), Theme.Accent);
            Button(g, "copy", Theme.GCamera, fIcon, false);
            Button(g, "settings", Theme.GSettings, fIcon, false);
        }

        void Button(Graphics g, string key, string glyph, Font f, bool active, bool enabled = true)
        {
            var r = hits[key];
            var inner = Rectangle.Inflate(r, -S(2), -S(2));
            if (active) Theme.Fill(g, inner, Theme.AccentSoft, S(8));
            else if (enabled && (hover == key || pressed == key)) Theme.Fill(g, inner, pressed == key ? Theme.CardHover : Theme.CardHi, S(8));
            Color c = !enabled ? Theme.Dim : active ? Theme.Accent : hover == key ? Theme.Text : Theme.Sub;
            if (key == "play") c = enabled ? Theme.Text : Theme.Dim;
            Theme.Glyph(g, glyph, f, inner, c);
        }

        // ---------------------------------------------------------------- input
        string HitAt(Point p)
        {
            DoLayout();
            foreach (var kv in hits) if (kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        public string Tip(string key)
        {
            switch (key)
            {
                case "play": return Paused ? "Play" : "Pause";
                case "mute": return Muted ? "Unmute" : "Mute";
                case "anime4k": return "Anime4K upscaling";
                case "compare": return "Hold to compare with the original";
                case "bars": return BlackBars ? "Show black bars again" : "Remove black bars";
                case "copy": return "Copy frame (right-click for more)";
                case "settings": return "Settings";
                default: return null;
            }
        }

        readonly ToolTip tip = new ToolTip { InitialDelay = 500, ReshowDelay = 100 };
        string tipFor;

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed == "seek") { SeekAt(e.X); return; }
            if (pressed == "volume") { VolumeAt(e.X); return; }
            string h = HitAt(e.Location);
            if (h != hover)
            {
                hover = h;
                Cursor = h != null && h != "time" ? Cursors.Hand : Cursors.Default;
                Invalidate();
                string t = Tip(h);
                if (t != tipFor) { tipFor = t; tip.SetToolTip(this, t); }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (pressed == null && hover != null) { hover = null; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            string h = HitAt(e.Location);
            if (e.Button == MouseButtons.Right)
            {
                if (h == "copy") CopyMenu?.Invoke(hits["copy"]);
                return;
            }
            if (e.Button != MouseButtons.Left || h == null) return;
            pressed = h;
            Capture = true;
            if (h == "seek") SeekAt(e.X);
            else if (h == "volume") VolumeAt(e.X);
            else if (h == "compare") CompareDown?.Invoke();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            string was = pressed;
            pressed = null;
            Capture = false;
            if (was == "compare") CompareUp?.Invoke();
            if (e.Button == MouseButtons.Left && was != null && was == HitAt(e.Location))
                switch (was)
                {
                    case "play": PlayPause?.Invoke(); break;
                    case "mute": MuteToggle?.Invoke(); break;
                    case "anime4k": Anime4KMenu?.Invoke(hits["anime4k"]); break;
                    case "bars": BlackBarsToggle?.Invoke(); break;
                    case "copy": CopyFrame?.Invoke(); break;
                    case "settings": OpenSettings?.Invoke(); break;
                    case "open": OpenFile?.Invoke(); break;
                }
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && pressed != null)
            {
                if (pressed == "compare") CompareUp?.Invoke();   // never stay stuck on the original
                pressed = null;
                Invalidate();
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (HitAt(e.Location) is string h && (h == "volume" || h == "mute"))
                VolumeChange?.Invoke((int)Math.Max(0, Math.Min(150, Math.Round(Volume + 5 * Math.Sign(e.Delta)))));
        }

        void SeekAt(int x)
        {
            var r = SeekRect;
            if (!HasFile || Duration <= 0) return;
            double f = Math.Max(0, Math.Min(1, (x - r.X) / (double)Math.Max(1, r.Width)));
            Position = f * Duration;
            Seek?.Invoke(f);
            Invalidate();
        }

        void VolumeAt(int x)
        {
            var r = hits["volume"];
            double f = Math.Max(0, Math.Min(1, (x - r.X - S(4)) / (double)Math.Max(1, r.Width - S(8))));
            int v = (int)Math.Round(f * 150);
            if (Math.Abs(v - 100) <= 3) v = 100;   // a little snap at 100%
            Volume = v;
            VolumeChange?.Invoke(v);
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tip.Dispose(); fText.Dispose(); fSmall.Dispose(); fIcon.Dispose(); fIconBig.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
