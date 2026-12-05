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
    // used buttons step aside, and the More menu offers them instead. In the editor the row under the seek bar
    // swaps (a short slide and fade) to the editor's own controls, and back when it closes.
    sealed class BottomBar : Control
    {
        public const int BarHeight = 78, MaxWidth = 1120;

        float s;
        Font fText, fSmall, fIcon, fIconBig, fIconSmall;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly HintWindow hint;
        readonly SeekPreviewWindow preview;
        string hover, pressed;
        int hoverX = -1;
        double seekFrac;
        float seekHoverT, volHoverT;

        // what the bar shows (set by the window, then Invalidate)
        public double Position, Duration, Volume = 100, Speed = 1;
        public bool Paused = true, Muted, HasFile, Fullscreen, StopAfterCurrent;
        public Anime4KMode Anime4K;
        public bool Comparing, BlackBars, BlackBarsBusy, CropMode, HasEditCrop, SnapKeyframes = true;
        public EditHistory History;                            // Undo and Redo show whether there is a step to take
        public List<double> Chapters = new List<double>();
        public List<SkipSegment> SkipMarkers = new List<SkipSegment>();
        public double[] Keyframes = new double[0];
        public EditTimeline Timeline = new EditTimeline();
        // what Settings turns on and off
        public bool ShowSkip, ShowAnime4K = true, ShowCompare = true, ShowBarsButton = true, ShowQueue = true, ShowCopy = true, ShowSpeed = true, ChapterTicks = true, ShowSeekPreview = true;
        public SkipKind? ActiveSkip;
        public int WheelStep = 5;
        public ShortcutMap Shortcuts = new ShortcutMap();      // for the keys in the hover hints
        public Func<double, Image> SeekThumbProvider;

        public event Action PlayPause, SkipIntro, MuteToggle, BlackBarsToggle, CopyFrame, FullscreenToggle, OpenFile, CompareDown, CompareUp;
        public event Action<double> Seek, SeekStart, SeekMove, SeekEnd, TrimIn, TrimOut;     // Seek*: 0..1, TrimIn/Out: seconds
        public event Action<int> VolumeChange;                 // 0..150
        public event Action<Rectangle> Anime4KMenu, CopyMenu, AudioMenu, SubsMenu, SpeedMenu, MoreMenu, QueueMenu;   // anchor in client coords
        public event Action<string> Pressed;                   // any press (closes an open popup)
        public event Action<string, Rectangle> EditorAction;   // an editor button: its key and where it sits
        public event Action TrimDone;                          // a Start or End handle let go

        public const double SwapMs = 200;
        readonly Timer swapTimer = new Timer { Interval = 15 };
        readonly System.Diagnostics.Stopwatch swapClock = new System.Diagnostics.Stopwatch();
        Bitmap swapFrom;
        bool editMode;

        // the editor's controls in place of the player's; switching shows a short slide and fade when on screen
        public bool EditMode
        {
            get => editMode;
            set
            {
                if (editMode == value) return;
                var before = IsHandleCreated && Visible && Width > S(40) && Height > S(40) ? RenderRow() : null;
                editMode = value;
                hover = pressed = null;
                hint.Cancel();
                swapFrom?.Dispose();
                swapFrom = before;
                if (before != null) { swapClock.Restart(); swapTimer.Start(); }
                Invalidate();
            }
        }

        public bool Swapping => swapFrom != null;
        bool Editing => editMode && HasFile;

        public BottomBar(float scale)
        {
            s = scale;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Height = S(BarHeight);
            BuildFonts();
            hint = new HintWindow(scale);
            preview = new SeekPreviewWindow(scale);
            swapTimer.Tick += (o, e) =>
            {
                if (swapClock.Elapsed.TotalMilliseconds >= SwapMs) { swapTimer.Stop(); swapFrom?.Dispose(); swapFrom = null; }
                Invalidate();
            };
        }

        void BuildFonts()
        {
            fText?.Dispose(); fSmall?.Dispose(); fIcon?.Dispose(); fIconBig?.Dispose(); fIconSmall?.Dispose();
            fText = Theme.Ui(9.5f, s);
            fSmall = Theme.UiSemi(9f, s);
            fIcon = Theme.Icons(12f, s);
            fIconBig = Theme.Icons(14f, s);
            fIconSmall = Theme.Icons(8f, s);
        }

        public void SetScale(float scale)
        {
            if (Math.Abs(s - scale) < 0.001f) return;
            s = scale;
            Height = S(BarHeight);
            BuildFonts();
            hint.SetScale(scale);
            preview.SetScale(scale);
            Invalidate();
        }

        int S(float v) => (int)Math.Round(v * s);

        public bool Seeking => pressed == "seek";
        public bool Dragging => pressed == "seek" || pressed == "volume" || pressed == "compare" || pressed == "in" || pressed == "out";

        // ---------------------------------------------------------------- layout (also used by the tests)
        public Rectangle SeekRect => new Rectangle(S(16), S(8), Math.Max(S(40), Width - S(32)), S(EditMode ? 20 : 18));
        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }
        public bool Shows(string key) { DoLayout(); return hits.ContainsKey(key); }

        // what gives way first when the window gets narrow (the editor keeps its volume as long as it can)
        static readonly string[] DropOrder = { "volume", "duration", "skiptext", "compare", "copy", "queue", "bars", "speed", "mute", "anime4k", "skip", "audio", "subs" };
        static readonly string[] EditDropOrder = { "edtext", "duration", "snapkf", "redo", "volume", "delpart", "keep", "split", "crop", "undo", "mute", "parts", "time", "setout", "setin" };

        sealed class Slot { public string Key; public int W, Gap; }
        bool shortTime, shortSkip, shortEdit;

        void DoLayout()
        {
            var order = Editing ? EditDropOrder : DropOrder;
            var drop = new HashSet<string>();
            List<Slot> left = null, right = null;
            bool Fits()
            {
                shortTime = drop.Contains("duration");
                shortSkip = drop.Contains("skiptext");
                shortEdit = drop.Contains("edtext");
                left = LeftSide(drop);
                right = RightSide(drop);
                return S(20) + left.Sum(x => x.W + x.Gap) + right.Sum(x => x.W + x.Gap) + S(8) <= Width;
            }
            int next = 0;
            while (!Fits() && next < order.Length) drop.Add(order[next++]);
            // a wide item leaving can free room again: bring back whatever still fits, most wanted first
            for (int i = next - 2; i >= 0; i--)
            {
                drop.Remove(order[i]);
                if (!Fits()) drop.Add(order[i]);
            }
            Fits();
            hits.Clear();
            int y = S(32), h = S(36), px = S(10);
            foreach (var sl in left) { hits[sl.Key] = Place(sl.Key, px, y, sl.W, h); px += sl.W + sl.Gap; }
            int r = Width - S(10);
            foreach (var sl in right) { r -= sl.W; hits[sl.Key] = Place(sl.Key, r, y, sl.W, h); r -= sl.Gap; }
            var sr = SeekRect;
            hits["seek"] = sr;
            if (Editing && Duration > 0 && Timeline?.Current is EditSegment cur)
            {
                int hw = S(14);
                int ix = sr.X + (int)Math.Round(sr.Width * Math.Max(0, Math.Min(1, cur.Start / Duration)));
                int ox = sr.X + (int)Math.Round(sr.Width * Math.Max(0, Math.Min(1, cur.End / Duration)));
                hits["in"] = new Rectangle(ix - hw / 2, sr.Y - S(2), hw, sr.Height + S(4));
                hits["out"] = new Rectangle(ox - hw / 2, sr.Y - S(2), hw, sr.Height + S(4));
            }
        }

        static readonly HashSet<string> PillKeys = new HashSet<string> { "setin", "setout", "split", "keep", "crop", "snapkf", "parts", "export", "done" };

        Rectangle Place(string key, int x, int y, int w, int h) =>
            key == "anime4k" || key == "open" || (key == "skip" && !shortSkip) || (Editing && PillKeys.Contains(key)) ? new Rectangle(x, y + S(4), w, h - S(8)) : new Rectangle(x, y, w, h);

        int Measure(string t, Font f) => TextRenderer.MeasureText(t, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        int PillW(params string[] texts) => texts.Max(t => Measure(t, fSmall)) + S(22);
        string Zeroed(string t) => new string(t.Select(c => char.IsDigit(c) ? '0' : c).ToArray());

        // ---------------------------------------------------------------- the editor's row
        List<Slot> EditRight(HashSet<string> drop)
        {
            var r = new List<Slot>();
            void Add(string k, int w, int gap) { if (!drop.Contains(k)) r.Add(new Slot { Key = k, W = w, Gap = gap }); }
            string t = Zeroed(Time(Duration));
            Add("done", PillW("Done"), S(6));
            Add("export", PillW("Export"), S(10));
            Add("redo", S(34), S(2));
            Add("undo", S(34), S(10));
            Add("parts", PillW("00 parts") + S(10), S(6));
            Add("snapkf", PillW("Snap KF"), S(4));
            Add("crop", PillW("Crop on"), S(4));
            Add("delpart", S(34), S(4));
            Add("keep", PillW("Keep", "Cut"), S(4));
            Add("split", PillW("Split"), S(4));
            Add("setout", shortEdit ? PillW("End") : PillW("End " + t), S(4));
            Add("setin", shortEdit ? PillW("Start") : PillW("Start " + t), S(4));
            return r;
        }

        List<Slot> LeftSide(HashSet<string> drop)
        {
            var l = new List<Slot>();
            void Add(string k, int w, int gap) => l.Add(new Slot { Key = k, W = w, Gap = gap });
            Add("play", S(36), S(4));
            if (Editing)
            {
                if (!drop.Contains("mute")) Add("mute", S(36), 0);
                if (!drop.Contains("volume")) Add("volume", S(100), S(2));
                if (!drop.Contains("time")) Add("time", TimeWidth(), 0);
                return l;
            }
            if (HasFile && (ShowSkip || ActiveSkip.HasValue) && !drop.Contains("skip")) Add("skip", shortSkip ? S(36) : S(92), S(4));
            if (!drop.Contains("mute")) Add("mute", S(36), 0);
            if (!drop.Contains("volume")) Add("volume", S(100), S(2));
            if (HasFile) Add("time", TimeWidth(), 0);
            else Add("open", S(104), 0);
            return l;
        }

        List<Slot> RightSide(HashSet<string> drop)
        {
            if (Editing) return EditRight(drop);
            var r = new List<Slot>();
            void Add(string k, int w, int gap) { if (!drop.Contains(k)) r.Add(new Slot { Key = k, W = w, Gap = gap }); }
            Add("full", S(36), S(2));
            Add("more", S(36), S(2));
            if (ShowSpeed) Add("speed", S(48), S(2));
            if (ShowQueue) Add("queue", S(36), S(2));
            Add("subs", S(36), S(2));
            Add("audio", S(36), S(8));
            if (ShowCopy) Add("copy", S(36), S(2));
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

        public static string SpeedText(double v) => PlaybackSpeed.Format(v);

        // ---------------------------------------------------------------- painting
        int RowTop => S(30);

        protected override void OnPaint(PaintEventArgs e)
        {
            DoLayout();
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Bar);
            Theme.DrawTopHighlight(g, new RectangleF(0, 0, Width, Height), S(8));
            PaintSeek(g);
            if (swapFrom == null) { PaintRow(g); return; }

            // switching rows: the old one rises and fades out, the new one rises into place
            float k = (float)Math.Min(1, swapClock.Elapsed.TotalMilliseconds / SwapMs);
            k = 1 - (1 - k) * (1 - k) * (1 - k);
            using (var now = RenderRow())
            {
                g.SetClip(new Rectangle(0, RowTop, Width, Height - RowTop));
                Fade(g, swapFrom, 1 - k, -(int)Math.Round(S(10) * k));
                Fade(g, now, k, (int)Math.Round(S(10) * (1 - k)));
                g.ResetClip();
            }
        }

        void Fade(Graphics g, Bitmap row, float alpha, int dy)
        {
            if (alpha <= 0.01f || row == null) return;
            int top = RowTop, h = Math.Min(row.Height, Height) - top;
            if (h <= 0) return;
            using (var ia = new System.Drawing.Imaging.ImageAttributes())
            {
                ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha });
                g.DrawImage(row, new Rectangle(0, top + dy, Math.Min(row.Width, Width), h), 0, top, Math.Min(row.Width, Width), h, GraphicsUnit.Pixel, ia);
            }
        }

        // the button row as it looks now, on the bar's colour (for the switch)
        Bitmap RenderRow()
        {
            DoLayout();
            var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Theme.Bar);
                PaintRow(g);
            }
            return bmp;
        }

        void PaintSeek(Graphics g)
        {
            // seek bar: thin track that smoothly grows on hover, accent gradient fill, chapter/edit marks, glowing knob
            var sr = SeekRect;
            float frac = Seeking ? (float)seekFrac : (Duration > 0 ? (float)Math.Max(0, Math.Min(1, Position / Duration)) : 0);
            float sh = HasFile ? (pressed == "seek" ? 1f : seekHoverT) : 0f;
            float th = EditMode ? S(8) : Motion.Lerp(S(4), S(6.5f), sh);
            var track = new RectangleF(sr.X, sr.Y + (sr.Height - th) / 2f, sr.Width, th);
            Theme.Fill(g, track, Theme.Track, th / 2);

            if (Editing && Duration > 0 && Timeline != null && Timeline.Segments.Count > 0)
            {
                var chrono = Timeline.Segments.Select((seg, idx) => new { seg, sel = idx == Timeline.Selected }).OrderBy(x => x.seg.Start).ToList();
                foreach (var item in chrono)
                {
                    var seg = item.seg;
                    float sf = (float)Math.Max(0, Math.Min(1, seg.Start / Duration));
                    float ef = (float)Math.Max(0, Math.Min(1, seg.End / Duration));
                    float sx = track.X + track.Width * sf, sw = Math.Max(3, track.Width * (ef - sf));
                    var segRect = new RectangleF(sx, track.Y, sw, track.Height);
                    if (seg.Keep)
                    {
                        Color fill = item.sel ? Theme.Accent : Theme.Mix(Theme.Accent, Theme.CardHi, 0.25f);
                        Theme.Fill(g, segRect, fill, th / 2);
                    }
                    else
                    {
                        using (var path = Theme.Round(segRect, th / 2))
                        using (var hb = new HatchBrush(HatchStyle.ForwardDiagonal, Color.FromArgb(95, Theme.Dim), Theme.CardSoft))
                            g.FillPath(hb, path);
                    }
                    if (item.sel) Theme.Stroke(g, segRect, Theme.Text, th / 2, Math.Max(1.5f, 1.5f * s));
                }
                // Crisp vertical split dividers between segments
                for (int i = 0; i < chrono.Count - 1; i++)
                {
                    double boundary = chrono[i].seg.End;
                    if (Math.Abs(chrono[i + 1].seg.Start - boundary) > 0.25) continue;
                    float bx = track.X + track.Width * (float)(boundary / Duration);
                    using (var b = new SolidBrush(Theme.Bar)) g.FillRectangle(b, bx - S(1.5f), track.Y - S(2), S(3), track.Height + S(4));
                    using (var p = new Pen(Theme.Text, Math.Max(1, s))) g.DrawLine(p, bx, track.Y - S(2), bx, track.Bottom + S(2));
                }
                if (Keyframes != null && Keyframes.Length > 0)
                {
                    int step = Keyframes.Length > 140 ? (int)Math.Ceiling(Keyframes.Length / 140.0) : 1;
                    // keyframes: faint short ticks under the track, so they never compete with the playhead
                    using (var b = new SolidBrush(Color.FromArgb(120, Theme.Sub)))
                        for (int i = 0; i < Keyframes.Length; i += step)
                        {
                            double kf = Keyframes[i];
                            if (kf <= 0.05 || kf >= Duration - 0.05) continue;
                            float kx = track.X + track.Width * (float)(kf / Duration);
                            g.FillRectangle(b, kx - 0.5f, track.Bottom + S(1.5f), Math.Max(1, s), S(2.5f));
                        }
                }
                if (hits.TryGetValue("in", out var inh) && hits.TryGetValue("out", out var outh))
                {
                    DrawHandle(g, inh, true, hover == "in" || pressed == "in");
                    DrawHandle(g, outh, false, hover == "out" || pressed == "out");
                }
                // the playhead last, on top of everything: a pointer cap above the bar and a needle through it
                DrawPlayhead(g, track.X + track.Width * frac, track);
            }
            else
            {
                if (frac > 0)
                {
                    var fillR = new RectangleF(track.X, track.Y, Math.Max(th, track.Width * frac), th);
                    Theme.FillAccent(g, fillR, th / 2, hoverT: sh * 0.25f, pressT: 0f, topHighlight: true);
                }
                if (Duration > 0 && ChapterTicks)
                    foreach (var c in Chapters)
                        if (c > 0.5 && c < Duration - 0.5)
                        {
                            float cx = track.X + track.Width * (float)(c / Duration);
                            g.FillRectangle(Theme.Brush(Theme.Bar), cx - S(1.5f), track.Y - 1, Math.Max(2, S(3)), track.Height + 2);
                            g.FillRectangle(Theme.Brush(Theme.Sub), cx - 0.5f, track.Bottom + S(2), Math.Max(1, S(1)), S(3));
                        }
                if (Duration > 0 && SkipMarkers != null && SkipMarkers.Count > 0)
                {
                    foreach (var seg in SkipMarkers)
                    {
                        foreach (double t in new[] { seg.Start, seg.End })
                        {
                            if (t <= 0.5 || t >= Duration - 0.5) continue;
                            if (ChapterTicks && Chapters.Any(c => Math.Abs(c - t) < 1.5)) continue;
                            float cx = track.X + track.Width * (float)(t / Duration);
                            g.FillRectangle(Theme.Brush(Theme.Bar), cx - S(1.5f), track.Y - 1, Math.Max(2, S(3)), track.Height + 2);
                            g.FillRectangle(Theme.Brush(Theme.Accent), cx - 0.5f, track.Bottom + S(2), Math.Max(1, S(1)), S(3));
                        }
                    }
                }
                if (sh > 0.01f)
                {
                    var knobPt = new PointF(track.X + track.Width * frac, track.Y + th / 2f);
                    float kr = Motion.Lerp(S(2.5f), S(7f), sh);
                    // Very soft two-ring accent glow behind the knob
                    int g1 = (int)Math.Round(Theme.KnobGlow.A * 0.32f * sh);
                    int g2 = (int)Math.Round(Theme.KnobGlow.A * 0.65f * sh);
                    if (g1 > 1) Theme.Disc(g, knobPt, kr + S(4.5f), Color.FromArgb(g1, Theme.Accent));
                    if (g2 > 1) Theme.Disc(g, knobPt, kr + S(2f), Color.FromArgb(g2, Theme.Accent));
                    Theme.Disc(g, knobPt, kr, Color.FromArgb((int)Math.Round(255 * Math.Min(1f, sh * 1.4f)), Theme.Text));
                }
            }
        }

        void PaintRow(Graphics g)
        {
            Button(g, "play", Paused ? Theme.GPlay : Theme.GPause, fIconBig, false);
            if (hits.TryGetValue("skip", out var skip))
            {
                if (shortSkip) Button(g, "skip", Theme.GSkip, fIcon, false);
                else
                {
                    Theme.Fill(g, skip, pressed == "skip" ? Theme.CardPress : hover == "skip" ? Theme.CardHi : Theme.Card, skip.Height / 2f);
                    Theme.DrawTopHighlight(g, skip, skip.Height / 2f);
                    Outline(g, skip, Theme.Hairline);
                    TextRenderer.DrawText(g, ActiveSkip == SkipKind.Outro ? "Skip outro" : "Skip intro", fSmall, skip, Theme.Text, Ux.C);
                }
            }
            if (hits.ContainsKey("mute")) Button(g, "mute", Muted || Volume <= 0 ? Theme.GMute : Theme.GVolume, fIcon, false);

            // volume slider: 0..150, a mark at 100%
            if (hits.TryGetValue("volume", out var vr))
            {
                float vh = pressed == "volume" ? 1f : volHoverT;
                float vth = Motion.Lerp(S(3), S(4.5f), vh);
                var vt = new RectangleF(vr.X + S(4), vr.Y + (vr.Height - vth) / 2f, vr.Width - S(8), vth);
                Theme.Fill(g, vt, Theme.Track, vth / 2f);
                float vf = (float)Math.Max(0, Math.Min(1, Volume / 150.0));
                float tick = vt.X + vt.Width * (100f / 150f);
                if (!Muted && vf > 0)
                {
                    Theme.FillAccent(g, new RectangleF(vt.X, vt.Y, Math.Max(vth, vt.Width * Math.Min(vf, 100f / 150f)), vt.Height), vth / 2f, topHighlight: false);
                    // past 100% is boost, in a warning colour
                    if (Volume > 100) Theme.Fill(g, new RectangleF(tick, vt.Y, vt.X + vt.Width * vf - tick, vt.Height), Theme.Red, 0);
                }
                g.FillRectangle(Theme.Brush(Theme.Sub), tick - 0.5f, vt.Y - S(3), 1, vt.Height + S(6));
                if (vh > 0.01f)
                {
                    var vp = new PointF(vt.X + vt.Width * vf, vt.Y + vt.Height / 2f);
                    float vkr = Motion.Lerp(S(2f), S(6f), vh);
                    int vg = (int)Math.Round(Theme.KnobGlow.A * 0.45f * vh);
                    if (vg > 1) Theme.Disc(g, vp, vkr + S(2.5f), Color.FromArgb(vg, Theme.Accent));
                    Theme.Disc(g, vp, vkr, Color.FromArgb((int)Math.Round(255 * Math.Min(1f, vh * 1.4f)), Theme.Text));
                }
            }

            // clock; over the seek bar it shows the time under the mouse, over the volume the percentage
            if (hits.TryGetValue("time", out var tr))
            {
                string clock = shortTime ? Time(Position) : Time(Position) + " / " + Time(Duration);
                Color cc = Theme.Text;
                if (Seeking && Duration > 0) { clock = Time(Duration * seekFrac); cc = Theme.Accent; }
                else if (hover == "seek" && Duration > 0 && hoverX >= 0) { clock = Time(Duration * Fraction(hoverX)); cc = Theme.Accent; }
                else if ((hover == "in" || pressed == "in") && Timeline?.Current != null) { clock = "Start " + Time(Timeline.Current.Start); cc = Theme.Accent; }
                else if ((hover == "out" || pressed == "out") && Timeline?.Current != null) { clock = "End " + Time(Timeline.Current.End); cc = Theme.Accent; }
                else if (hover == "volume" || pressed == "volume" || hover == "mute") { clock = "Volume " + (int)Math.Round(Volume) + "%"; cc = Theme.Sub; }
                TextRenderer.DrawText(g, clock, fText, new Rectangle(tr.X + S(8), tr.Y, tr.Width - S(8), tr.Height), cc, Ux.L);
            }

            if (hits.TryGetValue("open", out var or))
            {
                Theme.FillAccent(g, or, or.Height / 2f, hover == "open" ? 1f : 0f, pressed == "open" ? 1f : 0f, topHighlight: true);
                TextRenderer.DrawText(g, "Open video", fSmall, or, Theme.Ink, Ux.C);
            }

            // Anime4K pill: "Anime4K  Off / Fast / Balanced / HQ"
            bool aOn = Anime4K != Anime4KMode.Off;
            if (hits.TryGetValue("anime4k", out var ar))
            {
                Theme.Fill(g, ar, pressed == "anime4k" ? Theme.CardPress : hover == "anime4k" ? Theme.CardHi : Theme.Card, ar.Height / 2f);
                Theme.DrawTopHighlight(g, ar, ar.Height / 2f);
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
            if (hits.ContainsKey("copy")) Button(g, "copy", Theme.GCamera, fIcon, false);
            if (hits.ContainsKey("audio")) Button(g, "audio", Theme.GAudio, fIcon, false, HasFile);
            if (hits.ContainsKey("subs")) Button(g, "subs", Theme.GSubs, fIcon, false, HasFile);
            if (hits.ContainsKey("queue"))
            {
                Button(g, "queue", Theme.GQueue, fIcon, false, HasFile);
                if (StopAfterCurrent) Theme.Disc(g, new PointF(hits["queue"].Right - S(8), hits["queue"].Y + S(8)), S(3), Theme.Accent);
            }
            if (hits.TryGetValue("speed", out var spd))
            {
                bool changed = Math.Abs(Speed - 1) > 0.001;
                var inner = Rectangle.Inflate(spd, -S(2), -S(2));
                if (changed) Theme.Fill(g, inner, Theme.AccentSoft, S(8));
                else if (hover == "speed" || pressed == "speed") Theme.Fill(g, inner, pressed == "speed" ? Theme.CardHover : Theme.CardHi, S(8));
                TextRenderer.DrawText(g, SpeedText(Speed), fSmall, inner, changed ? Theme.Accent : hover == "speed" ? Theme.Text : Theme.Sub, Ux.C);
            }
            if (hits.ContainsKey("more")) Button(g, "more", Theme.GMore, fIcon, false);
            if (hits.ContainsKey("full")) Button(g, "full", Fullscreen ? Theme.GExitFull : Theme.GFull, fIcon, false);
            if (Editing) PaintEditRow(g);
        }

        void PaintEditRow(Graphics g)
        {
            var cur = Timeline?.Current;
            bool can = Timeline != null && Timeline.HasContent;
            string t(double v) => Time(v);
            Pill(g, "setin", shortEdit ? "Start" : "Start " + t(cur?.Start ?? 0), false, false, can);
            Pill(g, "setout", shortEdit ? "End" : "End " + t(cur?.End ?? Duration), false, false, can);
            Pill(g, "split", "Split", false, false, can);
            bool kept = cur == null || cur.Keep;
            Pill(g, "keep", kept ? "Keep" : "Cut", kept, !kept, cur != null);
            if (hits.ContainsKey("delpart")) Button(g, "delpart", Theme.GDelete, fIcon, false, Timeline != null && Timeline.CanRemove());
            Pill(g, "crop", CropMode || HasEditCrop ? "Crop on" : "Crop", CropMode || HasEditCrop, false, true);
            Pill(g, "snapkf", "Snap KF", SnapKeyframes, false, true);
            if (hits.TryGetValue("parts", out var pr))
            {
                int n = Timeline?.Segments.Count ?? 0;
                bool hot = hover == "parts" || pressed == "parts";
                Theme.Fill(g, pr, hot ? Theme.CardHi : Theme.Card, pr.Height / 2f);
                Outline(g, pr, Theme.Hairline);
                var lab = new Rectangle(pr.X + S(12), pr.Y, pr.Width - S(30), pr.Height);
                TextRenderer.DrawText(g, n + (n == 1 ? " part" : " parts"), fSmall, lab, Theme.Text, Ux.L);
                Theme.Glyph(g, Theme.GChevron, fIconSmall, new Rectangle(pr.Right - S(22), pr.Y, S(14), pr.Height), Theme.Sub);
            }
            if (hits.ContainsKey("undo")) Button(g, "undo", Theme.GUndo, fIcon, false, History != null && History.CanUndo);
            if (hits.ContainsKey("redo")) Button(g, "redo", Theme.GRedo, fIcon, false, History != null && History.CanRedo);
            if (hits.TryGetValue("export", out var er))
            {
                bool ok = Timeline != null && Timeline.KeptCount > 0;
                if (!ok) Theme.Fill(g, er, Theme.CardSoft, er.Height / 2f);
                else Theme.FillAccent(g, er, er.Height / 2f, hover == "export" ? 1f : 0f, pressed == "export" ? 1f : 0f, topHighlight: true);
                TextRenderer.DrawText(g, "Export", fSmall, er, ok ? Theme.Ink : Theme.Dim, Ux.C);
            }
            Pill(g, "done", "Done", false, false, true);
        }

        // a text button in the editor row: active (accent), warn (cut, red) or plain
        void Pill(Graphics g, string key, string text, bool active, bool warn, bool enabled)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            bool hot = enabled && (hover == key || pressed == key);
            Color bg = !enabled ? Theme.CardSoft : warn ? Color.FromArgb(hot ? 82 : 48, Theme.Red) : active ? Theme.AccentSoft
                : pressed == key ? Theme.CardPress : hot ? Theme.CardHi : Theme.Card;
            Theme.Fill(g, r, bg, r.Height / 2f);
            if (enabled) Theme.DrawTopHighlight(g, r, r.Height / 2f);
            Outline(g, r, !enabled ? Theme.Border : warn ? Theme.Red : active ? Theme.Accent : Theme.Hairline);
            TextRenderer.DrawText(g, text, fSmall, r, !enabled ? Theme.Dim : warn ? Theme.Red : active ? Theme.Accent : Theme.Text, Ux.C);
        }

        void Outline(Graphics g, Rectangle r, Color c) => Theme.Stroke(g, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), c, r.Height / 2f, Math.Max(1, s));

        // editor playhead: a bright needle taller than the track with an upside-down triangle cap, all behind a dark
        // halo, so it reads on the bright selected part, on dim parts and on the bar alike
        public static readonly Color PlayheadHalo = Color.FromArgb(235, 6, 6, 8);

        public RectangleF PlayheadRect { get; private set; }

        void DrawPlayhead(Graphics g, float x, RectangleF track)
        {
            float capW = S(11), capH = S(6.5f), top = Math.Max(S(2.5f), track.Y - S(9.5f));
            float stemW = S(2), bottom = track.Bottom + S(4);
            using (var path = new GraphicsPath())
            {
                path.AddPolygon(new[]
                {
                    new PointF(x - capW / 2, top), new PointF(x + capW / 2, top), new PointF(x + stemW / 2, top + capH),
                    new PointF(x + stemW / 2, bottom), new PointF(x - stemW / 2, bottom), new PointF(x - stemW / 2, top + capH),
                });
                using (var halo = new Pen(PlayheadHalo, S(3.5f)) { LineJoin = LineJoin.Round })
                    g.DrawPath(halo, path);
                using (var b = new SolidBrush(Theme.Text))
                    g.FillPath(b, path);
            }
            PlayheadRect = RectangleF.FromLTRB(x - capW / 2 - S(1.75f), top - S(1.75f), x + capW / 2 + S(1.75f), bottom + S(1.75f));
        }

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

        void Button(Graphics g, string key, string glyph, Font f, bool active, bool enabled = true)
        {
            var r = hits[key];
            var inner = Rectangle.Inflate(r, -S(2), -S(2));
            if (active) Theme.Fill(g, inner, Theme.AccentSoft, S(8));
            else if (enabled && (hover == key || pressed == key)) Theme.Fill(g, inner, pressed == key ? Theme.CardPress : Theme.CardHi, S(8));
            Color c = !enabled ? Theme.Dim : active ? Theme.Accent : hover == key ? Theme.Text : Theme.Sub;
            if (key == "play") c = Theme.Text;
            Theme.Glyph(g, glyph, f, inner, c);
        }

        // ---------------------------------------------------------------- input
        string HitAt(Point p)
        {
            DoLayout();
            if (Editing)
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
                case "skip": return With(ActiveSkip == SkipKind.Outro ? "Skip outro" : "Skip intro", "skipintro");
                case "mute": return Muted ? "Unmute" : "Mute";
                case "anime4k": return "Anime4K upscaling";
                case "compare": return "Hold to compare with the original";
                case "bars": return BlackBars ? "Show black bars again" : "Remove black bars";
                case "setin": return With("Set start to the playhead", "markin");
                case "setout": return With("Set end to the playhead", "markout");
                case "split": return With("Split at the playhead", "split");
                case "keep": return With(Timeline?.Current?.Keep == false ? "This part is cut: keep it" : "Cut this part", "keep");
                case "delpart": return With(Timeline != null && Timeline.CanRemove() ? "Delete this part" : "Keep at least one part", "delpart");
                case "crop": return With(CropMode ? "Close the crop frame" : "Crop the picture", "crop");
                case "snapkf": return With(SnapKeyframes ? "Cuts snap to keyframes (clean lossless cuts)" : "Cuts land exactly where you put them", "snapkf");
                case "parts": return "Parts: pick, reorder or delete";
                case "undo": return With(History?.UndoName is string u ? "Undo " + u.ToLowerInvariant() : "Nothing to undo", "undo");
                case "redo": return With(History?.RedoName is string rd ? "Redo " + rd.ToLowerInvariant() : "Nothing to redo", "redo");
                case "export": return With(Timeline != null && Timeline.KeptCount > 0 ? "Export or shrink" : "Keep at least one part to export", "export");
                case "done": return With("Done, back to the player", "exitedit");
                case "copy": return "Copy frame (right-click for more)";
                case "audio": return "Audio";
                case "subs": return "Subtitles";
                case "queue": return StopAfterCurrent ? "Up next queue (stopping after this episode)" : "Up next queue";
                case "speed":
                    string reset = Shortcuts.Text("speedreset");
                    return With("Speed", "speedup") + (reset.Length > 0 ? ", " + reset + " for 1x" : "");
                case "more": return "More";
                case "full": return With(Fullscreen ? "Leave fullscreen" : "Fullscreen", "fullscreen");
                case "in": return "Drag start time";
                case "out": return "Drag end time";
                default: return null;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pressed == "seek") { hoverX = e.X; SeekAt(e.X, false); UpdateSeekPreview(e.X); return; }
            if (pressed == "in" || pressed == "out") { hoverX = e.X; TrimAt(pressed == "in", e.X); return; }
            if (pressed == "volume") { VolumeAt(e.X); return; }
            string h = HitAt(e.Location);
            if (h == "seek") { hoverX = e.X; UpdateSeekPreview(e.X); Invalidate(); }
            else preview.HidePreview();
            if (h != hover)
            {
                hover = h;
                AnimateSliderHovers();
                Cursor = (h == "in" || h == "out") ? Cursors.SizeWE : h != null && h != "time" ? Cursors.Hand : Cursors.Default;
                Invalidate();
                if (h != null && pressed == null) hint.Point(this, hits[h], Tip(h), true); else hint.Cancel();
            }
        }

        void AnimateSliderHovers()
        {
            float seekTarget = HasFile && (hover == "seek" || pressed == "seek") ? 1f : 0f;
            Motion.To(this, "seekHover", seekHoverT, seekTarget, Motion.HoverMs, v => { seekHoverT = v; Invalidate(); }, Motion.EaseOut);
            float volTarget = (hover == "volume" || pressed == "volume") ? 1f : 0f;
            Motion.To(this, "volHover", volHoverT, volTarget, Motion.HoverMs, v => { volHoverT = v; Invalidate(); }, Motion.EaseOut);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hint.Cancel();
            preview.HidePreview();
            if (pressed == null && hover != null) { hover = null; hoverX = -1; AnimateSliderHovers(); Invalidate(); }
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
                if (Editing && Duration > 0 && Timeline != null && Timeline.Segments.Count > 1)
                    Timeline.SelectAt(Fraction(e.X) * Duration);
                SeekAt(e.X, true);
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
            if (was == "seek") { FinishSeek(); }
            if (was == "compare") CompareUp?.Invoke();
            if (was == "in" || was == "out") TrimDone?.Invoke();
            if (e.Button == MouseButtons.Left && was != null && was != "seek" && was != "in" && was != "out" && was == HitAt(e.Location)) Press(was);
            AnimateSliderHovers();
            Invalidate();
        }

        // what a click on a button does (also how the tests press them)
        public void Press(string key)
        {
            if (!Shows(key)) return;
            var r = hits[key];
            if (Editing && (PillKeys.Contains(key) || key == "delpart" || key == "undo" || key == "redo"))
            {
                EditorAction?.Invoke(key, r);
                Invalidate();
                return;
            }
            switch (key)
            {
                case "play": PlayPause?.Invoke(); break;
                case "skip": SkipIntro?.Invoke(); break;
                case "mute": MuteToggle?.Invoke(); break;
                case "anime4k": Anime4KMenu?.Invoke(r); break;
                case "bars": BlackBarsToggle?.Invoke(); break;
                case "copy": CopyFrame?.Invoke(); break;
                case "audio": AudioMenu?.Invoke(r); break;
                case "subs": SubsMenu?.Invoke(r); break;
                case "queue": QueueMenu?.Invoke(r); break;
                case "speed": SpeedMenu?.Invoke(r); break;
                case "more": MoreMenu?.Invoke(r); break;
                case "full": FullscreenToggle?.Invoke(); break;
                case "open": OpenFile?.Invoke(); break;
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
                string was = pressed;
                pressed = null;
                if (was == "seek") FinishSeek();
                if (was == "compare") CompareUp?.Invoke();   // never stay stuck on the original
                if (was == "in" || was == "out") TrimDone?.Invoke();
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

        void SeekAt(int x, bool start)
        {
            if (!HasFile || Duration <= 0) return;
            seekFrac = Fraction(x);
            Position = seekFrac * Duration;
            if (start) SeekStart?.Invoke(seekFrac);
            else SeekMove?.Invoke(seekFrac);
            Seek?.Invoke(seekFrac);
            Invalidate();
        }

        void FinishSeek()
        {
            if (!HasFile || Duration <= 0) return;
            Position = seekFrac * Duration;
            SeekEnd?.Invoke(seekFrac);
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

        void UpdateSeekPreview(int mouseX)
        {
            if (!HasFile || Duration <= 0 || !Visible) { preview.HidePreview(); return; }
            double sec = Fraction(mouseX) * Duration;
            Image thumb = ShowSeekPreview ? SeekThumbProvider?.Invoke(sec) : null;
            preview.ShowAt(this, SeekRect, mouseX, sec, thumb);
        }

        public void Calm() { hint.Cancel(); preview.HidePreview(); if (pressed == null) { hover = null; hoverX = -1; AnimateSliderHovers(); } Invalidate(); }

        // offscreen pictures: draw as if the mouse were on a button (x for the seek bar)
        public void HoverForTest(string key, int x = -1)
        {
            hover = key;
            hoverX = x;
            seekHoverT = key == "seek" ? 1f : 0f;
            volHoverT = key == "volume" ? 1f : 0f;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Motion.Cancel(this); swapTimer.Dispose(); swapFrom?.Dispose(); hint.Dispose(); preview.Dispose(); fText.Dispose(); fSmall.Dispose(); fIcon.Dispose(); fIconBig.Dispose(); fIconSmall.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
