using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // The floating control bar: one custom-drawn control with hit areas (Pour-style), so every button is crisp and
    // anti-aliased. Seek bar with chapter marks on top, buttons under it. In a narrow window (mini-player) the less
    // used buttons step aside, and the More menu offers them instead.
    sealed class BottomBar : Control
    {
        public const int BarHeight = 78, BarHeightEdit = 114, MaxWidth = 1120;

        readonly float s;
        readonly Font fText, fSmall, fIcon, fIconBig;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly HintWindow hint;
        string hover, pressed;
        int hoverX = -1;

        // what the bar shows (set by the window, then Invalidate)
        public double Position, Duration, Volume = 100, Speed = 1;
        public bool Paused = true, Muted, HasFile, Fullscreen;
        public Anime4KMode Anime4K;
        public bool Comparing, BlackBars, BlackBarsBusy, EditMode, SnapKeyframes = true;
        public List<double> Chapters = new List<double>();
        public double[] Keyframes = new double[0];
        public EditTimeline Timeline = new EditTimeline();
        // what Settings turns on and off
        public bool ShowSkip, ShowAnime4K = true, ShowCompare = true, ShowBarsButton = true, ShowEdit = true, ShowCopy = true, ShowSpeed = true, ChapterTicks = true;
        public int WheelStep = 5;
        public ShortcutMap Shortcuts = new ShortcutMap();      // for the keys in the hover hints

        public event Action PlayPause, SkipIntro, MuteToggle, BlackBarsToggle, EditToggle, CopyFrame, FullscreenToggle, OpenFile, CompareDown, CompareUp;
        public event Action MarkIn, MarkOut, SplitSegment, ToggleKeepSegment, CycleSegment, SnapKeyframesToggle, ResetEdits, OpenExport;
        public event Action<double> Seek, TrimIn, TrimOut;     // Seek: 0..1, TrimIn/Out: seconds
        public event Action<int> VolumeChange;                 // 0..150
        public event Action<Rectangle> Anime4KMenu, CopyMenu, AudioMenu, SubsMenu, SpeedMenu, MoreMenu;   // anchor in client coords
        public event Action<string> Pressed;                   // any press (closes an open popup)

        public BottomBar(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = S(BarHeight);
            fText = Theme.Ui(9.5f);
            fSmall = Theme.UiSemi(9f);
            fIcon = Theme.Icons(12f);
            fIconBig = Theme.Icons(14f);
            hint = new HintWindow(scale);
        }

        int S(float v) => (int)Math.Round(v * s);
        public int DesiredHeight => S(EditMode ? BarHeightEdit : BarHeight);

        public bool Dragging => pressed == "seek" || pressed == "volume" || pressed == "compare" || pressed == "in" || pressed == "out";

        // ---------------------------------------------------------------- layout (also used by the tests)
        public Rectangle SeekRect => new Rectangle(S(16), S(8), Math.Max(S(40), Width - S(32)), S(EditMode ? 22 : 18));
        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }
        public bool Shows(string key) { DoLayout(); return hits.ContainsKey(key); }

        // what gives way first when the window gets narrow
        static readonly string[] DropOrder = { "volume", "duration", "skiptext", "compare", "copy", "edit", "bars", "speed", "mute", "anime4k", "skip", "audio", "subs" };

        sealed class Slot { public string Key; public int W, Gap; }
        bool shortTime, shortSkip;

        void DoLayout()
        {
            var drop = new HashSet<string>();
            List<Slot> left = null, right = null;
            bool Fits()
            {
                shortTime = drop.Contains("duration");
                shortSkip = drop.Contains("skiptext");
                left = LeftSide(drop);
                right = RightSide(drop);
                return S(20) + left.Sum(x => x.W + x.Gap) + right.Sum(x => x.W + x.Gap) + S(8) <= Width;
            }
            int next = 0;
            while (!Fits() && next < DropOrder.Length) drop.Add(DropOrder[next++]);
            // a wide item leaving can free room again: bring back whatever still fits, most wanted first
            for (int i = next - 2; i >= 0; i--)
            {
                drop.Remove(DropOrder[i]);
                if (!Fits()) drop.Add(DropOrder[i]);
            }
            Fits();
            hits.Clear();
            int y = S(EditMode ? 68 : 32), h = S(36), px = S(10);
            foreach (var sl in left) { hits[sl.Key] = Place(sl.Key, px, y, sl.W, h); px += sl.W + sl.Gap; }
            int r = Width - S(10);
            foreach (var sl in right) { r -= sl.W; hits[sl.Key] = Place(sl.Key, r, y, sl.W, h); r -= sl.Gap; }
            hits["seek"] = SeekRect;
            if (EditMode) LayoutEdit();
        }

        static readonly string[] EditDropOrder = { "snapkf", "editreset", "seg", "editdone", "keep", "setin", "setout", "split" };

        void LayoutEdit()
        {
            var sr = SeekRect;
            if (HasFile && Duration > 0 && Timeline?.Current is EditSegment cur)
            {
                int hw = S(14);
                int ix = sr.X + (int)Math.Round(sr.Width * Math.Max(0, Math.Min(1, cur.Start / Duration)));
                int ox = sr.X + (int)Math.Round(sr.Width * Math.Max(0, Math.Min(1, cur.End / Duration)));
                hits["in"] = new Rectangle(ix - hw / 2, sr.Y - S(2), hw, sr.Height + S(4));
                hits["out"] = new Rectangle(ox - hw / 2, sr.Y - S(2), hw, sr.Height + S(4));
            }
            var drop = new HashSet<string>();
            List<Slot> BuildLeft()
            {
                var l = new List<Slot>();
                void Add(string k, int w) { if (!drop.Contains(k)) l.Add(new Slot { Key = k, W = w, Gap = S(6) }); }
                if (!HasFile) return l;
                var seg = Timeline?.Current;
                Add("setin", S(74));
                Add("setout", S(74));
                Add("split", S(52));
                Add("keep", S(seg != null && !seg.Keep ? 68 : 56));
                if (Timeline != null && Timeline.Segments.Count > 1) Add("seg", S(58));
                Add("snapkf", S(66));
                Add("editreset", S(54));
                return l;
            }
            List<Slot> BuildRight()
            {
                var rr = new List<Slot>();
                if (HasFile) rr.Add(new Slot { Key = "export", W = S(84), Gap = S(6) });
                if (!drop.Contains("editdone")) rr.Add(new Slot { Key = "editdone", W = S(58), Gap = S(6) });
                return rr;
            }
            bool Fits(out List<Slot> el, out List<Slot> er)
            {
                el = BuildLeft(); er = BuildRight();
                return S(20) + el.Sum(x => x.W + x.Gap) + er.Sum(x => x.W + x.Gap) <= Width;
            }
            int d = 0;
            List<Slot> left, right;
            while (!Fits(out left, out right) && d < EditDropOrder.Length) drop.Add(EditDropOrder[d++]);
            int ey = S(35), eh = S(28), ex = S(14);
            foreach (var sl in left) { hits[sl.Key] = new Rectangle(ex, ey, sl.W, eh); ex += sl.W + sl.Gap; }
            int erx = Width - S(14);
            foreach (var sl in right) { erx -= sl.W; hits[sl.Key] = new Rectangle(erx, ey, sl.W, eh); erx -= sl.Gap; }
        }

        Rectangle Place(string key, int x, int y, int w, int h) =>
            key == "anime4k" || key == "open" || (key == "skip" && !shortSkip) ? new Rectangle(x, y + S(4), w, h - S(8)) : new Rectangle(x, y, w, h);

        List<Slot> LeftSide(HashSet<string> drop)
        {
            var l = new List<Slot>();
            void Add(string k, int w, int gap) => l.Add(new Slot { Key = k, W = w, Gap = gap });
            Add("play", S(36), S(4));
            if (HasFile && ShowSkip && !drop.Contains("skip")) Add("skip", shortSkip ? S(36) : S(92), S(4));
            if (!drop.Contains("mute")) Add("mute", S(36), 0);
            if (!drop.Contains("volume")) Add("volume", S(100), S(2));
            if (HasFile) Add("time", TimeWidth(), 0);
            else Add("open", S(104), 0);
            return l;
        }

        List<Slot> RightSide(HashSet<string> drop)
        {
            var r = new List<Slot>();
            void Add(string k, int w, int gap) { if (!drop.Contains(k)) r.Add(new Slot { Key = k, W = w, Gap = gap }); }
            Add("full", S(36), S(2));
            Add("more", S(36), S(2));
            if (ShowSpeed) Add("speed", S(44), S(2));
            Add("subs", S(36), S(2));
            Add("audio", S(36), S(8));
            if (ShowCopy) Add("copy", S(36), S(2));
            if (ShowEdit) Add("edit", S(36), S(2));
            if (ShowBarsButton) Add("bars", S(36), S(2));
            // Compare gives way together with the pill in a narrow bar
            if (!drop.Contains("anime4k"))
            {
                if (ShowCompare) Add("compare", S(36), S(4));
                if (ShowAnime4K) Add("anime4k", PillWidth(), 0);
            }
            return r;
        }

        // wide enough for the longest label beside "Anime4K", so the pill never changes size or overlaps itself
        int PillWidth()
        {
            int Measure(string t, Font f) => TextRenderer.MeasureText(t, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            int widest = new[] { "Off", "Fast", "Balanced", "HQ", "Original" }.Max(t => Measure(t, fSmall));
            return Math.Max(S(126), S(24) + Measure("Anime4K", fText) + S(10) + widest + S(14));
        }

        int TimeWidth()
        {
            // measured with every digit as 0, so the buttons never shuffle while the clock runs
            string end = Time(Duration);
            string widest = new string((shortTime ? end : end + " / " + end).Select(c => char.IsDigit(c) ? '0' : c).ToArray());
            return TextRenderer.MeasureText(widest, fText, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width + S(18);
        }

        public static string Time(double sec)
        {
            if (double.IsNaN(sec) || sec < 0) sec = 0;
            var t = TimeSpan.FromSeconds(Math.Floor(sec));
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00");
        }

        public static string SpeedText(double v) => v.ToString("0.##", CultureInfo.InvariantCulture) + "x";

        // ---------------------------------------------------------------- painting
        protected override void OnPaint(PaintEventArgs e)
        {
            DoLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bar);

            // seek bar: thin track, accent fill, chapter/edit marks, knob on hover / drag
            var sr = SeekRect;
            float frac = Duration > 0 ? (float)Math.Max(0, Math.Min(1, Position / Duration)) : 0;
            bool seekHot = HasFile && (hover == "seek" || pressed == "seek");
            float th = EditMode ? S(8) : (seekHot ? S(6) : S(4));
            var track = new RectangleF(sr.X, sr.Y + (sr.Height - th) / 2f, sr.Width, th);
            Theme.Fill(g, track, Theme.Track, th / 2);

            if (EditMode && HasFile && Duration > 0 && Timeline != null && Timeline.Segments.Count > 0)
            {
                for (int i = 0; i < Timeline.Segments.Count; i++)
                {
                    var seg = Timeline.Segments[i];
                    float sf = (float)Math.Max(0, Math.Min(1, seg.Start / Duration));
                    float ef = (float)Math.Max(0, Math.Min(1, seg.End / Duration));
                    float sx = track.X + track.Width * sf, sw = Math.Max(2, track.Width * (ef - sf));
                    bool sel = i == Timeline.Selected;
                    Color fill = seg.Keep
                        ? (sel ? Theme.Accent : Theme.Mix(Theme.Accent, Theme.Track, 0.55f))
                        : (sel ? Theme.CardHover : Theme.Card);
                    Theme.Fill(g, new RectangleF(sx, track.Y, sw, track.Height), fill, th / 2);
                    if (sel) Theme.Stroke(g, new RectangleF(sx, track.Y, sw, track.Height), Theme.Text, th / 2, Math.Max(1, s));
                }
                if (Keyframes != null && Keyframes.Length > 0)
                {
                    int step = Keyframes.Length > 140 ? (int)Math.Ceiling(Keyframes.Length / 140.0) : 1;
                    using (var b = new SolidBrush(Theme.Sub))
                        for (int i = 0; i < Keyframes.Length; i += step)
                        {
                            double kf = Keyframes[i];
                            if (kf <= 0.05 || kf >= Duration - 0.05) continue;
                            float kx = track.X + track.Width * (float)(kf / Duration);
                            g.FillRectangle(b, kx - 0.5f, track.Bottom + S(1), Math.Max(1, s), S(3));
                        }
                }
                // playhead vertical marker inside edit timeline
                float pxPos = track.X + track.Width * frac;
                using (var b = new SolidBrush(Theme.Text)) g.FillRectangle(b, pxPos - S(1), track.Y - S(3), S(2), track.Height + S(6));
                if (hits.TryGetValue("in", out var inh) && hits.TryGetValue("out", out var outh))
                {
                    DrawHandle(g, inh, true, hover == "in" || pressed == "in");
                    DrawHandle(g, outh, false, hover == "out" || pressed == "out");
                }
                PaintEditStrip(g);
            }
            else
            {
                if (frac > 0) Theme.Fill(g, new RectangleF(track.X, track.Y, Math.Max(th, track.Width * frac), th), Theme.Accent, th / 2);
                if (Duration > 0 && ChapterTicks)
                    foreach (var c in Chapters)
                        if (c > 0.5 && c < Duration - 0.5)
                        {
                            float cx = track.X + track.Width * (float)(c / Duration);
                            using (var b = new SolidBrush(Theme.Bar)) g.FillRectangle(b, cx - S(1.5f), track.Y - 1, Math.Max(2, S(3)), track.Height + 2);
                            using (var b = new SolidBrush(Theme.Sub)) g.FillRectangle(b, cx - 0.5f, track.Bottom + S(2), Math.Max(1, S(1)), S(3));
                        }
                if (seekHot) Theme.Disc(g, new PointF(track.X + track.Width * frac, track.Y + th / 2), S(7), Theme.Text);
            }

            Button(g, "play", Paused ? Theme.GPlay : Theme.GPause, fIconBig, false);
            if (hits.TryGetValue("skip", out var skip))
            {
                if (shortSkip) Button(g, "skip", Theme.GSkip, fIcon, false);
                else
                {
                    Theme.Fill(g, skip, pressed == "skip" ? Theme.CardHover : hover == "skip" ? Theme.CardHi : Theme.Card, skip.Height / 2f);
                    Outline(g, skip, Theme.Hairline);
                    TextRenderer.DrawText(g, "Skip intro", fSmall, skip, Theme.Text, Ux.C);
                }
            }
            if (hits.ContainsKey("mute")) Button(g, "mute", Muted || Volume <= 0 ? Theme.GMute : Theme.GVolume, fIcon, false);

            // volume slider: 0..150, a mark at 100%
            if (hits.TryGetValue("volume", out var vr))
            {
                var vt = new RectangleF(vr.X + S(4), vr.Y + vr.Height / 2f - S(1.5f), vr.Width - S(8), S(3));
                Theme.Fill(g, vt, Theme.Track, S(1.5f));
                float vf = (float)Math.Max(0, Math.Min(1, Volume / 150.0));
                float tick = vt.X + vt.Width * (100f / 150f);
                if (!Muted && vf > 0)
                {
                    Theme.Fill(g, new RectangleF(vt.X, vt.Y, Math.Max(S(3), vt.Width * Math.Min(vf, 100f / 150f)), vt.Height), Theme.Accent, S(1.5f));
                    // past 100% is boost, in a warning colour
                    if (Volume > 100) Theme.Fill(g, new RectangleF(tick, vt.Y, vt.X + vt.Width * vf - tick, vt.Height), Theme.Red, 0);
                }
                using (var b = new SolidBrush(Theme.Sub)) g.FillRectangle(b, tick - 0.5f, vt.Y - S(3), 1, vt.Height + S(6));
                if (hover == "volume" || pressed == "volume") Theme.Disc(g, new PointF(vt.X + vt.Width * vf, vt.Y + vt.Height / 2), S(6), Theme.Text);
            }

            // clock; over the seek bar it shows the time under the mouse, over the volume the percentage
            if (hits.TryGetValue("time", out var tr))
            {
                string clock = shortTime ? Time(Position) : Time(Position) + " / " + Time(Duration);
                Color cc = Theme.Text;
                if ((hover == "seek" || pressed == "seek") && Duration > 0 && hoverX >= 0) { clock = Time(Duration * Fraction(hoverX)); cc = Theme.Accent; }
                else if ((hover == "in" || pressed == "in") && Timeline?.Current != null) { clock = "In " + Time(Timeline.Current.Start); cc = Theme.Accent; }
                else if ((hover == "out" || pressed == "out") && Timeline?.Current != null) { clock = "Out " + Time(Timeline.Current.End); cc = Theme.Accent; }
                else if (hover == "volume" || pressed == "volume" || hover == "mute") { clock = "Volume " + (int)Math.Round(Volume) + "%"; cc = Theme.Sub; }
                TextRenderer.DrawText(g, clock, fText, new Rectangle(tr.X + S(8), tr.Y, tr.Width - S(8), tr.Height), cc, Ux.L);
            }

            if (hits.TryGetValue("open", out var or))
            {
                Theme.Fill(g, or, hover == "open" ? Theme.AccentHover : Theme.Accent, or.Height / 2f);
                TextRenderer.DrawText(g, "Open video", fSmall, or, Theme.Ink, Ux.C);
            }

            // Anime4K pill: "Anime4K  Off / Fast / Balanced / HQ"
            bool aOn = Anime4K != Anime4KMode.Off;
            if (hits.TryGetValue("anime4k", out var ar))
            {
                Theme.Fill(g, ar, hover == "anime4k" ? Theme.CardHi : Theme.Card, ar.Height / 2f);
                Outline(g, ar, aOn && !Comparing ? Theme.Accent : Theme.Hairline);
                Theme.Disc(g, new PointF(ar.X + S(14), ar.Y + ar.Height / 2f), S(3.5f), aOn ? (Comparing ? Theme.Sub : Theme.Accent) : Theme.Dim);
                var lab = new Rectangle(ar.X + S(24), ar.Y, ar.Width - S(34), ar.Height);
                TextRenderer.DrawText(g, "Anime4K", fText, lab, Theme.Sub, Ux.L);
                TextRenderer.DrawText(g, Comparing ? "Original" : Blend.Anime4K.Label(Anime4K), fSmall, lab, aOn ? Theme.Text : Theme.Dim, Ux.R);
            }

            if (hits.ContainsKey("compare")) Button(g, "compare", Theme.GCompare, fIcon, Comparing, aOn);
            if (hits.ContainsKey("bars"))
            {
                Button(g, "bars", Theme.GCrop, fIcon, BlackBars);
                if (BlackBarsBusy) Theme.Disc(g, new PointF(hits["bars"].Right - S(8), hits["bars"].Y + S(8)), S(3), Theme.Accent);
            }
            if (hits.ContainsKey("edit")) Button(g, "edit", Theme.GCut, fIcon, EditMode, HasFile);
            if (hits.ContainsKey("copy")) Button(g, "copy", Theme.GCamera, fIcon, false);
            if (hits.ContainsKey("audio")) Button(g, "audio", Theme.GAudio, fIcon, false, HasFile);
            if (hits.ContainsKey("subs")) Button(g, "subs", Theme.GSubs, fIcon, false, HasFile);
            if (hits.TryGetValue("speed", out var spd))
            {
                bool changed = Math.Abs(Speed - 1) > 0.001;
                var inner = Rectangle.Inflate(spd, -S(2), -S(2));
                if (changed) Theme.Fill(g, inner, Theme.AccentSoft, S(8));
                else if (hover == "speed" || pressed == "speed") Theme.Fill(g, inner, pressed == "speed" ? Theme.CardHover : Theme.CardHi, S(8));
                TextRenderer.DrawText(g, SpeedText(Speed), fSmall, inner, changed ? Theme.Accent : hover == "speed" ? Theme.Text : Theme.Sub, Ux.C);
            }
            Button(g, "more", Theme.GMore, fIcon, false);
            Button(g, "full", Fullscreen ? Theme.GExitFull : Theme.GFull, fIcon, false);
        }

        void Outline(Graphics g, Rectangle r, Color c) => Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), c, r.Height / 2f, Math.Max(1, s));

        void DrawHandle(Graphics g, Rectangle hit, bool isIn, bool hot)
        {
            float w = S(8), h = hit.Height - S(2);
            float x = hit.X + (hit.Width - w) / 2f, y = hit.Y + S(1);
            Color fill = hot ? Theme.AccentHover : Theme.Text;
            Theme.Fill(g, new RectangleF(x, y, w, h), fill, S(3));
            float notch = S(2);
            using (var p = new Pen(Theme.Ink, Math.Max(1, s)))
            {
                float nx = x + w / 2f + (isIn ? notch * 0.3f : -notch * 0.3f);
                g.DrawLine(p, nx, y + S(4), nx, y + h - S(4));
            }
        }

        void PaintEditStrip(Graphics g)
        {
            var cur = Timeline?.Current;
            void Pill(string key, string text, bool active = false, bool primary = false, bool warn = false)
            {
                if (!hits.TryGetValue(key, out var r)) return;
                bool hot = hover == key || pressed == key;
                Color bg = primary ? (hot ? Theme.AccentHover : Theme.Accent)
                    : warn ? (hot ? Color.FromArgb(80, Theme.Red) : Color.FromArgb(48, Theme.Red))
                    : active ? Theme.AccentSoft
                    : (pressed == key ? Theme.CardHover : hot ? Theme.CardHi : Theme.Card);
                Color fg = primary ? Theme.Ink : warn ? Theme.Red : active ? Theme.Accent : Theme.Text;
                Theme.Fill(g, r, bg, r.Height / 2f);
                if (!primary) Outline(g, r, active ? Theme.Accent : warn ? Theme.Red : Theme.Hairline);
                TextRenderer.DrawText(g, text, fSmall, r, fg, Ux.C);
            }
            Pill("setin", "[ " + Time(cur?.Start ?? 0));
            Pill("setout", "] " + Time(cur?.End ?? Duration));
            Pill("split", "Split");
            bool kept = cur == null || cur.Keep;
            Pill("keep", kept ? "Keep" : "Drop", active: kept, warn: !kept);
            if (Timeline != null && Timeline.Segments.Count > 1)
                Pill("seg", (Timeline.Selected + 1) + "/" + Timeline.Segments.Count);
            Pill("snapkf", "Snap KF", active: SnapKeyframes);
            Pill("editreset", "Reset");
            Pill("editdone", "Done");
            Pill("export", "Export...", primary: true);
        }

        void Button(Graphics g, string key, string glyph, Font f, bool active, bool enabled = true)
        {
            var r = hits[key];
            var inner = Rectangle.Inflate(r, -S(2), -S(2));
            if (active) Theme.Fill(g, inner, Theme.AccentSoft, S(8));
            else if (enabled && (hover == key || pressed == key)) Theme.Fill(g, inner, pressed == key ? Theme.CardHover : Theme.CardHi, S(8));
            Color c = !enabled ? Theme.Dim : active ? Theme.Accent : hover == key ? Theme.Text : Theme.Sub;
            if (key == "play") c = Theme.Text;
            Theme.Glyph(g, glyph, f, inner, c);
        }

        // ---------------------------------------------------------------- input
        string HitAt(Point p)
        {
            DoLayout();
            if (EditMode && HasFile)
            {
                bool hitIn = hits.TryGetValue("in", out var ri) && ri.Contains(p);
                bool hitOut = hits.TryGetValue("out", out var ro) && ro.Contains(p);
                if (hitIn && hitOut) return Math.Abs(p.X - (ri.X + ri.Width / 2)) <= Math.Abs(p.X - (ro.X + ro.Width / 2)) ? "in" : "out";
                if (hitIn) return "in";
                if (hitOut) return "out";
            }
            foreach (var kv in hits)
                if (kv.Key != "in" && kv.Key != "out" && kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        string With(string text, string action)
        {
            string keys = Shortcuts.Text(action);
            return keys.Length > 0 ? text + " (" + keys + ")" : text;
        }

        public string Tip(string key)
        {
            switch (key)
            {
                case "play": return With(Paused ? "Play" : "Pause", "play");
                case "skip": return With("Skip intro", "skipintro");
                case "mute": return Muted ? "Unmute" : "Mute";
                case "anime4k": return "Anime4K upscaling";
                case "compare": return "Hold to compare with the original";
                case "bars": return BlackBars ? "Show black bars again" : "Remove black bars";
                case "edit": return With(EditMode ? "Close trim & cut timeline" : "Cut, trim, crop & shrink", "edit");
                case "copy": return "Copy frame (right-click for more)";
                case "audio": return "Audio";
                case "subs": return "Subtitles";
                case "speed": return "Speed";
                case "more": return "More";
                case "full": return With(Fullscreen ? "Leave fullscreen" : "Fullscreen", "fullscreen");
                case "in": return "Drag trim In";
                case "out": return "Drag trim Out";
                case "setin": return With("Set In to playhead", "markin");
                case "setout": return With("Set Out to playhead", "markout");
                case "split": return With("Split segment at playhead", "split");
                case "keep": return "Toggle keeping or dropping this segment";
                case "seg": return "Next segment";
                case "snapkf": return "Snap cuts to keyframes for clean lossless copy";
                case "editreset": return "Reset cuts";
                case "editdone": return "Hide edit bar";
                case "export": return With("Export or shrink video", "export");
                default: return null;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed == "seek") { hoverX = e.X; SeekAt(e.X); return; }
            if (pressed == "in" || pressed == "out") { hoverX = e.X; TrimAt(pressed == "in", e.X); return; }
            if (pressed == "volume") { VolumeAt(e.X); return; }
            string h = HitAt(e.Location);
            if (h == "seek") { hoverX = e.X; Invalidate(); }
            if (h != hover)
            {
                hover = h;
                Cursor = (h == "in" || h == "out") ? Cursors.SizeWE : h != null && h != "time" ? Cursors.Hand : Cursors.Default;
                Invalidate();
                if (h != null && pressed == null) hint.Point(this, hits[h], Tip(h), true); else hint.Cancel();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hint.Cancel();
            if (pressed == null && hover != null) { hover = null; hoverX = -1; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            hint.Cancel();
            string h = HitAt(e.Location);
            Pressed?.Invoke(h);
            if (e.Button == MouseButtons.Right)
            {
                if (h == "copy") CopyMenu?.Invoke(hits["copy"]);
                return;
            }
            if (e.Button != MouseButtons.Left || h == null || h == "time") return;
            pressed = h;
            Capture = true;
            if (h == "seek")
            {
                hoverX = e.X;
                if (EditMode && Duration > 0 && Timeline != null && Timeline.Segments.Count > 1)
                    Timeline.SelectAt(Fraction(e.X) * Duration);
                SeekAt(e.X);
            }
            else if (h == "in" || h == "out") { hoverX = e.X; TrimAt(h == "in", e.X); }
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
            if (e.Button == MouseButtons.Left && was != null && was != "in" && was != "out" && was == HitAt(e.Location)) Press(was);
            Invalidate();
        }

        // what a click on a button does (also how the tests press them)
        public void Press(string key)
        {
            if (!Shows(key)) return;
            var r = hits[key];
            switch (key)
            {
                case "play": PlayPause?.Invoke(); break;
                case "skip": SkipIntro?.Invoke(); break;
                case "mute": MuteToggle?.Invoke(); break;
                case "anime4k": Anime4KMenu?.Invoke(r); break;
                case "bars": BlackBarsToggle?.Invoke(); break;
                case "edit": case "editdone": EditToggle?.Invoke(); break;
                case "copy": CopyFrame?.Invoke(); break;
                case "audio": AudioMenu?.Invoke(r); break;
                case "subs": SubsMenu?.Invoke(r); break;
                case "speed": SpeedMenu?.Invoke(r); break;
                case "more": MoreMenu?.Invoke(r); break;
                case "full": FullscreenToggle?.Invoke(); break;
                case "open": OpenFile?.Invoke(); break;
                case "setin": MarkIn?.Invoke(); break;
                case "setout": MarkOut?.Invoke(); break;
                case "split": SplitSegment?.Invoke(); break;
                case "keep": ToggleKeepSegment?.Invoke(); break;
                case "seg": CycleSegment?.Invoke(); break;
                case "snapkf": SnapKeyframesToggle?.Invoke(); break;
                case "editreset": ResetEdits?.Invoke(); break;
                case "export": OpenExport?.Invoke(); break;
            }
        }

        void TrimAt(bool isIn, int x)
        {
            if (!HasFile || Duration <= 0) return;
            double sec = Fraction(x) * Duration;
            if (isIn) TrimIn?.Invoke(sec);
            else TrimOut?.Invoke(sec);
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

        readonly VolumeWheel wheel = new VolumeWheel();

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!(HitAt(e.Location) is string h && (h == "volume" || h == "mute"))) return;
            int n = wheel.Notches(e.Delta);
            if (n == 0) return;
            Volume = VolumeWheel.Level(Volume, n, WheelStep);
            VolumeChange?.Invoke((int)Volume);
            Invalidate();
        }

        double Fraction(int x)
        {
            var r = SeekRect;
            return Math.Max(0, Math.Min(1, (x - r.X) / (double)Math.Max(1, r.Width)));
        }

        void SeekAt(int x)
        {
            if (!HasFile || Duration <= 0) return;
            double f = Fraction(x);
            Position = f * Duration;
            Seek?.Invoke(f);
            Invalidate();
        }

        void VolumeAt(int x)
        {
            DoLayout();
            if (!hits.TryGetValue("volume", out var r)) return;
            double f = Math.Max(0, Math.Min(1, (x - r.X - S(4)) / (double)Math.Max(1, r.Width - S(8))));
            int v = (int)Math.Round(f * 150);
            if (Math.Abs(v - 100) <= 3) v = 100;   // a little snap at 100%
            Volume = v;
            VolumeChange?.Invoke(v);
            Invalidate();
        }

        public void Calm() { hint.Cancel(); if (pressed == null) { hover = null; hoverX = -1; } Invalidate(); }

        // offscreen pictures: draw as if the mouse were on a button (x for the seek bar)
        public void HoverForTest(string key, int x = -1) { hover = key; hoverX = x; Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { hint.Dispose(); fText.Dispose(); fSmall.Dispose(); fIcon.Dispose(); fIconBig.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
