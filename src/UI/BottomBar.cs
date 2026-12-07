using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Floating smoked-glass transport dock over libmpv's video (or docked in DockBarHost for screen share).
    // Features a spring-inflating solid-accent seekbar with cursor hover ghost-fill and zero-lag crisp knob,
    // blooming transport hover halos, tactile spring press compression, and in-bar editor row transition.
    sealed class BottomBar : Control, ILayeredOverlayContent
    {
        public const int BarHeight = 78, MaxWidth = 1120;

        float s;
        Font fText, fSmall, fIcon, fIconBig, fIconSmall;
        readonly Dictionary<string, Rectangle> hits = new Dictionary<string, Rectangle>();
        readonly Dictionary<string, float> btnHoverT = new Dictionary<string, float>();
        readonly Dictionary<string, float> btnPressT = new Dictionary<string, float>();
        readonly HintWindow hint;
        readonly SeekPreviewWindow preview;
        string hover, pressed;
        int hoverX = -1;
        double seekFrac;
        float seekHotT, ghostFrac, volHoverT;
        bool hasGhostPos;
        int segDragIdx = -1, segDragStartX, segDragTarget = -1;
        bool segDragMoved;
        float segDropX;
        readonly Dictionary<string, float[]> waveforms = new Dictionary<string, float[]>(StringComparer.Ordinal);
        float wfAlpha;
        int envHoverPt = -1;
        int envDragPt = -1;
        AudioEnvelopePoint envDragRef;
        double envHoverTime;
        double envHoverGain = EditAudio.DefaultGain;
        bool envHoverActive;

        public bool IsLayeredHosted { get; set; }
        public float DpiScale => s;
        public float CornerRadiusPx => !IsLayeredHosted ? 0f : (Width < S(520) ? S(14f) : S(18f));
        public bool AudioDrawerOpen { get; set; }
        public bool WaveformScanning { get; set; }

        public event Action LayeredInvalidated;
        public event Action AudioChanged;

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
        public bool ShowSkip, ShowAnime4K = true, ShowAnime4KOnBar, ShowCompare = true, ShowBarsButton = true, ShowQueue = true, ShowCopy = true, ShowSpeed = true, ChapterTicks = true, ShowSeekPreview = true;
        public SkipKind? ActiveSkip;
        public int WheelStep = 5;
        public ShortcutMap Shortcuts = new ShortcutMap();      // for the keys in the hover hints
        public Func<double, Image> SeekThumbProvider;

        public event Action PlayPause, SkipIntro, MuteToggle, BlackBarsToggle, CopyFrame, FullscreenToggle, OpenFile, CompareDown, CompareUp, Anime4KToggle;
        public event Action<double> Seek, SeekStart, SeekMove, SeekEnd, TrimIn, TrimOut;     // Seek*: 0..1, TrimIn/Out: seconds
        public event Action<int> VolumeChange;                 // 0..150
        public event Action<Rectangle> Anime4KMenu, CopyMenu, AudioMenu, SubsMenu, SpeedMenu, MoreMenu, QueueMenu;   // anchor in client coords
        public event Action<string> Pressed;                   // any press (closes an open popup)
        public event Action<string, Rectangle> EditorAction;   // an editor button: its key and where it sits
        public event Action TrimDone;                          // a Start or End handle let go
        public event Action<int, int> SegmentMoved;            // direct timeline drag-reorder: fromIndex, toIndex

        public const double SwapMs = 200;
        readonly Timer swapTimer = new Timer { Interval = 12 };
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
                bool onScreen = IsHandleCreated && (Visible || (Parent != null && Parent.Visible)) && Width > S(40) && Height > S(40);
                var before = onScreen ? RenderRow() : null;
                editMode = value;
                CancelSegmentDrag();
                CancelEnvelopeDrag(commit: false);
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

        protected override void OnInvalidated(InvalidateEventArgs e)
        {
            base.OnInvalidated(e);
            LayeredInvalidated?.Invoke();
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
        public bool Dragging => pressed == "seek" || pressed == "volume" || pressed == "compare" || pressed == "in" || pressed == "out" || pressed == "segdrag" || pressed == "envpt";

        public void SetWaveform(string layerId, float[] peaks)
        {
            if (string.IsNullOrEmpty(layerId)) return;
            waveforms[layerId] = peaks ?? new float[0];
            if (PrimaryAudioLayer != null && string.Equals(PrimaryAudioLayer.Id, layerId, StringComparison.Ordinal))
            {
                WaveformScanning = false;
                if (peaks != null && peaks.Length > 0)
                {
                    if (!Motion.AnimationsEnabled) { wfAlpha = 1f; Invalidate(); }
                    else Motion.To(this, "wfAlpha", wfAlpha, 1f, 260, v => { wfAlpha = v; Invalidate(); }, Motion.EaseOutQuint, allowHidden: true);
                }
                else
                {
                    wfAlpha = 0f;
                    Invalidate();
                }
            }
        }

        public void ClearWaveforms()
        {
            waveforms.Clear();
            WaveformScanning = false;
            wfAlpha = 0f;
            Motion.Cancel(this, "wfAlpha");
            Invalidate();
        }

        AudioLayer PrimaryAudioLayer => Timeline?.Audio?.Layers != null && Timeline.Audio.Layers.Count > 0 ? Timeline.Audio.Layers[0] : null;

        RectangleF EditTrackRect()
        {
            var sr = SeekRect;
            float th = EditMode ? S(16) : Motion.Lerp(4f * s, 7f * s, HasFile ? Motion.Clamp01(seekHotT) : 0f);
            return new RectangleF(sr.X, sr.Y + (sr.Height - th) / 2f, sr.Width, th);
        }

        // ---------------------------------------------------------------- layout (also used by the tests)
        public Rectangle SeekRect => new Rectangle(S(18), S(8), Math.Max(S(40), Width - S(36)), S(EditMode ? 20 : 18));
        public IReadOnlyDictionary<string, Rectangle> Hits { get { DoLayout(); return hits; } }
        public bool Shows(string key) { DoLayout(); return hits.ContainsKey(key); }

        static readonly string[] DropOrder = { "volume", "duration", "skiptext", "compare", "copy", "queue", "bars", "speed", "mute", "anime4k", "anime4kbar", "skip", "audio", "subs" };
        static readonly string[] EditDropOrder = { "addaudio", "edtext", "duration", "snapkf", "redo", "volume", "delpart", "keep", "split", "crop", "undo", "mute", "edaudio", "parts", "time", "setout", "setin" };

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
                return S(24) + left.Sum(x => x.W + x.Gap) + right.Sum(x => x.W + x.Gap) + S(8) <= Width;
            }
            int next = 0;
            while (!Fits() && next < order.Length) drop.Add(order[next++]);
            for (int i = next - 2; i >= 0; i--)
            {
                drop.Remove(order[i]);
                if (!Fits()) drop.Add(order[i]);
            }
            Fits();
            hits.Clear();
            int y = S(32), h = S(36), px = S(12);
            foreach (var sl in left) { hits[sl.Key] = Place(sl.Key, px, y, sl.W, h); px += sl.W + sl.Gap; }
            int r = Width - S(12);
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

        static readonly HashSet<string> PillKeys = new HashSet<string> { "setin", "setout", "split", "keep", "crop", "snapkf", "edaudio", "addaudio", "parts", "export", "done" };

        Rectangle Place(string key, int x, int y, int w, int h) =>
            key == "anime4k" || key == "anime4kbar" || key == "open" || (key == "skip" && !shortSkip) || (Editing && PillKeys.Contains(key)) ? new Rectangle(x, y + S(4), w, h - S(8)) : new Rectangle(x, y, w, h);

        int Measure(string t, Font f) => TextRenderer.MeasureText(t, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
        int PillW(params string[] texts) => texts.Max(t => Measure(t, fSmall)) + S(16);
        string Zeroed(string t) => new string(t.Select(c => char.IsDigit(c) ? '0' : c).ToArray());

        List<Slot> EditRight(HashSet<string> drop)
        {
            var r = new List<Slot>();
            void Add(string k, int w, int gap) { if (!drop.Contains(k)) r.Add(new Slot { Key = k, W = w, Gap = gap }); }
            string t = Zeroed(Time(Duration));
            int audioCount = Timeline?.Audio?.Layers?.Count ?? 0;
            int segCount = Timeline?.Segments?.Count ?? 0;
            Add("done", PillW("Done"), S(4));
            Add("export", PillW("Export"), S(6));
            Add("redo", S(32), S(2));
            Add("undo", S(32), S(6));
            Add("parts", PillW(segCount > 1 ? "Sections (" + segCount + ")" : "Sections") + S(10), S(4));
            Add("edaudio", PillW(audioCount > 1 ? "Audio (" + audioCount + ")" : "Audio"), S(4));
            Add("addaudio", PillW("+ Audio"), S(4));
            Add("snapkf", PillW("Snap KF"), S(4));
            Add("crop", PillW("Crop on"), S(4));
            Add("delpart", S(32), S(4));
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
            if (ShowAnime4KOnBar)
            {
                if (!drop.Contains("anime4kbar"))
                {
                    if (ShowCompare) Add("compare", S(36), S(4));
                    Add("anime4kbar", CompactAnime4KWidth(), 0);
                }
            }
            else if (!drop.Contains("anime4k"))
            {
                if (ShowCompare) Add("compare", S(36), S(4));
                if (ShowAnime4K) Add("anime4k", PillWidth(), 0);
            }
            return r;
        }

        int PillWidth()
        {
            int Measure_(string t, Font f) => TextRenderer.MeasureText(t, f, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding).Width;
            int widest = new[] { "Off", "Fast", "Balanced", "HQ", "Original" }.Max(t => Measure_(t, fSmall));
            return Math.Max(S(126), S(24) + Measure_("Anime4K", fText) + S(10) + widest + S(14));
        }

        int CompactAnime4KWidth() => Math.Max(S(82), S(24) + Measure("Anime4K", fSmall) + S(12));

        int TimeWidth()
        {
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

        float HoverVal(string key) => btnHoverT.TryGetValue(key, out float v) ? Motion.Clamp01(v) : (hover == key ? 1f : 0f);
        float PressVal(string key) => btnPressT.TryGetValue(key, out float v) ? Motion.Clamp01(v) : (pressed == key ? 1f : 0f);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!IsLayeredHosted)
            {
                Theme.FillGradient(g, new RectangleF(0, 0, Width, Height), Theme.GlassTop, Theme.GlassBottom, 0f);
                PaintLayered(g, floating: false);
            }
            else
            {
                g.Clear(Theme.Bar);
                PaintLayered(g, floating: true);
            }
        }

        public void PaintLayered(Graphics g, bool floating)
        {
            DoLayout();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            if (floating)
            {
                float rad = Width < S(520) ? S(14f) : S(18f);
                byte glassA = (byte)(Theme.Mode == ThemeMode.Oled ? 236 : 228);
                Surface.DrawSmokedGlass(g, new RectangleF(0, 0, Width, Height), rad, glassA, s);
            }

            PaintSeek(g);
            if (swapFrom == null) { PaintRow(g); return; }

            float k = (float)Math.Min(1, swapClock.Elapsed.TotalMilliseconds / SwapMs);
            k = Motion.EaseOutQuint(k);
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

        Bitmap RenderRow()
        {
            DoLayout();
            var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                PaintRow(g);
            }
            return bmp;
        }

        void PaintSeek(Graphics g)
        {
            // Crisp fluid seekbar (honoring de44cd8):
            // - Solid razor-sharp Theme.Accent played fill (NO gradient, NO fuzzy glow).
            // - Idle sleek 4px track spring-inflating smoothly to 7px on hover.
            // - Subtle translucent cursor hover ghost-fill following the mouse along the unplayed track.
            // - Crisp circular knob blooming cleanly on hover/drag with 1:1 zero scrub lag.
            var sr = SeekRect;
            float frac = Seeking ? (float)seekFrac : (Duration > 0 ? (float)Math.Max(0, Math.Min(1, Position / Duration)) : 0);
            float hot = HasFile ? Motion.Clamp01(seekHotT) : 0f;
            float th = EditMode ? S(16) : Motion.Lerp(4f * s, 7f * s, hot);
            var track = new RectangleF(sr.X, sr.Y + (sr.Height - th) / 2f, sr.Width, th);

            // Sleek translucent unplayed track
            Color trackCol = Color.FromArgb(Theme.Mode == ThemeMode.Oled ? 185 : 165, Theme.Track);
            Theme.Fill(g, track, trackCol, th / 2f);

            if (Editing && Duration > 0 && Timeline != null && Timeline.Segments.Count > 0)
            {
                var chrono = Timeline.Segments.Select((seg, idx) => new { seg, idx, sel = idx == Timeline.Selected }).OrderBy(x => x.seg.Start).ToList();
                foreach (var item in chrono)
                {
                    var seg = item.seg;
                    bool lifting = segDragMoved && item.idx == segDragIdx;
                    float sf = (float)Math.Max(0, Math.Min(1, seg.Start / Duration));
                    float ef = (float)Math.Max(0, Math.Min(1, seg.End / Duration));
                    float sx = track.X + track.Width * sf, sw = Math.Max(3, track.Width * (ef - sf));
                    var segRect = lifting
                        ? new RectangleF(sx, track.Y - S(2f), sw, track.Height + S(2f))
                        : new RectangleF(sx, track.Y, sw, track.Height);
                    if (seg.Keep)
                    {
                        Color fill = lifting ? Theme.AccentHover : item.sel ? Color.FromArgb(175, Theme.Accent) : Color.FromArgb(125, Theme.Mix(Theme.Accent, Theme.CardHi, 0.35f));
                        Theme.Fill(g, segRect, fill, S(4f));
                    }
                    else
                    {
                        using (var path = Theme.Round(segRect, S(4f)))
                        using (var hb = new HatchBrush(HatchStyle.ForwardDiagonal, Color.FromArgb(lifting ? 140 : 85, Theme.Dim), Color.FromArgb(140, Theme.CardSoft)))
                            g.FillPath(hb, path);
                    }
                    if (lifting)
                    {
                        Theme.Fill(g, segRect, Color.FromArgb(46, 255, 255, 255), S(4f));
                        Theme.Stroke(g, segRect, Theme.Text, S(4f), Math.Max(1.6f, 1.8f * s));
                    }
                    else if (item.sel) Theme.Stroke(g, segRect, Color.FromArgb(200, Theme.Text), S(4f), Math.Max(1.2f, 1.25f * s));
                }
                PaintTimelineWaveformAndEnvelope(g, track);
                for (int i = 0; i < chrono.Count - 1; i++)
                {
                    double boundary = chrono[i].seg.End;
                    if (Math.Abs(chrono[i + 1].seg.Start - boundary) > 0.25) continue;
                    float bx = track.X + track.Width * (float)(boundary / Duration);
                    g.FillRectangle(Theme.Brush(Color.FromArgb(230, 14, 15, 18)), bx - S(1.5f), track.Y - S(2), S(3), track.Height + S(4));
                    g.DrawLine(Theme.CachedPen(Theme.Text, Math.Max(1f, s)), bx, track.Y - S(2), bx, track.Bottom + S(2));
                }
                if (segDragMoved && segDragTarget >= 0)
                {
                    float dx = Math.Max(track.X, Math.Min(track.Right, segDropX));
                    var glowR = new RectangleF(dx - S(3f), track.Y - S(5f), S(6f), track.Height + S(10f));
                    Theme.Fill(g, glowR, Color.FromArgb(72, Theme.Accent), S(3f));
                    var barR = new RectangleF(dx - S(1.25f), track.Y - S(4f), S(2.5f), track.Height + S(8f));
                    Theme.Fill(g, barR, Theme.Accent, S(1.25f));
                    Theme.Disc(g, new PointF(dx, track.Y - S(4.5f)), S(3f), Theme.Accent);
                }
                if (Keyframes != null && Keyframes.Length > 0)
                {
                    int step = Keyframes.Length > 140 ? (int)Math.Ceiling(Keyframes.Length / 140.0) : 1;
                    var kfBrush = Theme.Brush(Color.FromArgb(120, Theme.Sub));
                    for (int i = 0; i < Keyframes.Length; i += step)
                    {
                        double kf = Keyframes[i];
                        if (kf <= 0.05 || kf >= Duration - 0.05) continue;
                        float kx = track.X + track.Width * (float)(kf / Duration);
                        g.FillRectangle(kfBrush, kx - 0.5f, track.Bottom + S(1.5f), Math.Max(1, s), S(2.5f));
                    }
                }
                if (hits.TryGetValue("in", out var inh) && hits.TryGetValue("out", out var outh))
                {
                    DrawHandle(g, inh, true, hover == "in" || pressed == "in");
                    DrawHandle(g, outh, false, hover == "out" || pressed == "out");
                }
                DrawPlayhead(g, track.X + track.Width * frac, track);
            }
            else
            {
                // Subtle translucent cursor hover ghost-fill along the unplayed bar
                if (hot > 0.01f && hasGhostPos && !Seeking && Duration > 0)
                {
                    float gf = Motion.Clamp01(ghostFrac);
                    if (gf > 0.002f)
                    {
                        int ghostA = (int)Math.Round(54f * hot);
                        float gw = Math.Max(th, track.Width * gf);
                        Theme.Fill(g, new RectangleF(track.X, track.Y, gw, th), Color.FromArgb(ghostA, 255, 255, 255), th / 2f);
                    }
                }

                // Razor-sharp solid Theme.Accent played fill (NO gradient, NO glow)
                if (frac > 0)
                    Theme.Fill(g, new RectangleF(track.X, track.Y, Math.Max(th, track.Width * frac), th), Theme.Accent, th / 2f);

                // Crisp chapter & AniSkip markers
                Color notchBg = Color.FromArgb(220, Theme.Mode == ThemeMode.Oled ? 10 : 20, Theme.Mode == ThemeMode.Oled ? 10 : 21, Theme.Mode == ThemeMode.Oled ? 13 : 24);
                if (Duration > 0 && ChapterTicks)
                {
                    foreach (var c in Chapters)
                        if (c > 0.5 && c < Duration - 0.5)
                        {
                            float cx = track.X + track.Width * (float)(c / Duration);
                            g.FillRectangle(Theme.Brush(notchBg), cx - S(1.2f), track.Y - 0.5f, Math.Max(2f, 2.4f * s), track.Height + 1f);
                            g.FillRectangle(Theme.Brush(Theme.Sub), cx - 0.5f, track.Bottom + S(2), Math.Max(1, S(1)), S(3));
                        }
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
                            g.FillRectangle(Theme.Brush(notchBg), cx - S(1.2f), track.Y - 0.5f, Math.Max(2f, 2.4f * s), track.Height + 1f);
                            g.FillRectangle(Theme.Brush(Theme.Accent), cx - 0.5f, track.Bottom + S(2), Math.Max(1, S(1)), S(3));
                        }
                    }
                }

                // Crisp circular knob blooming cleanly on hover/drag (1:1 zero scrub lag, no fuzzy neon glow)
                if (hot > 0.01f)
                {
                    float targetKr = (pressed == "seek" ? 7.6f : 6.6f) * s;
                    float kr = targetKr * hot;
                    if (kr >= 0.8f)
                    {
                        var kp = new PointF(track.X + track.Width * frac, track.Y + th / 2f);
                        Theme.Disc(g, new PointF(kp.X, kp.Y + 1.0f * s), kr + 0.5f * s, Color.FromArgb((int)Math.Round(90 * hot), 0, 0, 0));
                        Theme.Disc(g, kp, kr, Color.White);
                    }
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
                    float hT = HoverVal("skip"), pT = PressVal("skip");
                    float settle = pT * 0.9f * s;
                    var sr = new RectangleF(skip.X, skip.Y + settle, skip.Width, skip.Height);
                    Surface.DrawFrostedPill(g, sr, sr.Height / 2f, hT, pT, s, baseAlpha: 185);
                    Surface.DrawText(g, ActiveSkip == SkipKind.Outro ? "Skip outro" : "Skip intro", fSmall, sr, Theme.Text, Ux.C);
                }
            }
            if (hits.ContainsKey("mute")) Button(g, "mute", Muted || Volume <= 0 ? Theme.GMute : Theme.GVolume, fIcon, false);

            // volume slider: 0..150, a mark at 100%
            if (hits.TryGetValue("volume", out var vr))
            {
                float vh = pressed == "volume" ? 1f : Motion.Clamp01(volHoverT);
                float vth = Motion.Lerp(3.2f * s, 5.0f * s, vh);
                var vt = new RectangleF(vr.X + S(4), vr.Y + (vr.Height - vth) / 2f, vr.Width - S(8), vth);
                Theme.Fill(g, vt, Color.FromArgb(165, Theme.Track), vth / 2f);
                float vf = (float)Math.Max(0, Math.Min(1, Volume / 150.0));
                float tick = vt.X + vt.Width * (100f / 150f);
                if (!Muted && vf > 0)
                {
                    Surface.DrawPrimaryAccent(g, new RectangleF(vt.X, vt.Y, Math.Max(vth, vt.Width * Math.Min(vf, 100f / 150f)), vt.Height), vth / 2f, vh, 0f, s, specularRim: false);
                    if (Volume > 100) Theme.Fill(g, new RectangleF(tick, vt.Y, vt.X + vt.Width * vf - tick, vt.Height), Theme.Red, 0);
                }
                g.FillRectangle(Theme.Brush(Theme.Sub), tick - 0.5f, vt.Y - S(3), 1, vt.Height + S(6));
                if (vh > 0.01f)
                {
                    var vp = new PointF(vt.X + vt.Width * vf, vt.Y + vt.Height / 2f);
                    float vkr = Motion.Lerp(2f * s, 6.2f * s, vh);
                    int vg = (int)Math.Round(Theme.KnobGlow.A * 0.4f * vh);
                    if (vg > 1) Theme.Disc(g, vp, vkr + 2.4f * s, Color.FromArgb(vg, Theme.Accent));
                    Theme.Disc(g, new PointF(vp.X, vp.Y + 0.8f * s), vkr, Color.FromArgb((int)Math.Round(70 * vh), 0, 0, 0));
                    Theme.Disc(g, vp, vkr, Color.FromArgb((int)Math.Round(255 * Math.Min(1f, vh * 1.4f)), Color.White));
                }
            }

            if (hits.TryGetValue("time", out var tr))
            {
                string clock = shortTime ? Time(Position) : Time(Position) + " / " + Time(Duration);
                Color cc = Theme.Text;
                if (Seeking && Duration > 0) { clock = Time(Duration * seekFrac); cc = Theme.Accent; }
                else if (hover == "seek" && Duration > 0 && hoverX >= 0) { clock = Time(Duration * Fraction(hoverX)); cc = Theme.Accent; }
                else if ((hover == "in" || pressed == "in") && Timeline?.Current != null) { clock = "Start " + Time(Timeline.Current.Start); cc = Theme.Accent; }
                else if ((hover == "out" || pressed == "out") && Timeline?.Current != null) { clock = "End " + Time(Timeline.Current.End); cc = Theme.Accent; }
                else if (pressed == "envpt" || hover == "envpt" || hover == "envline") { clock = AudioEnvelopeMath.FormatTooltip(envHoverTime, envHoverGain); cc = Theme.Accent; }
                else if (hover == "volume" || pressed == "volume" || hover == "mute") { clock = "Volume " + (int)Math.Round(Volume) + "%"; cc = Theme.Sub; }
                Surface.DrawText(g, clock, fText, new RectangleF(tr.X + S(8), tr.Y, tr.Width - S(8), tr.Height), cc, Ux.L);
            }

            if (hits.TryGetValue("open", out var or))
            {
                float hT = HoverVal("open"), pT = PressVal("open");
                float settle = pT * 0.9f * s;
                var obr = new RectangleF(or.X, or.Y + settle, or.Width, or.Height);
                Surface.DrawPrimaryAccent(g, obr, obr.Height / 2f, hT, pT, s, specularRim: true);
                Surface.DrawText(g, "Open video", fSmall, obr, Theme.Ink, Ux.C);
            }

            bool aOn = Anime4K != Anime4KMode.Off;
            if (hits.TryGetValue("anime4k", out var ar))
            {
                float hT = HoverVal("anime4k"), pT = PressVal("anime4k");
                float settle = pT * 0.8f * s;
                var abr = new RectangleF(ar.X, ar.Y + settle, ar.Width, ar.Height);
                Surface.DrawFrostedPill(g, abr, abr.Height / 2f, hT, pT, s, baseAlpha: 180);
                if (aOn && !Comparing)
                    Theme.Stroke(g, new RectangleF(abr.X + 0.5f, abr.Y + 0.5f, abr.Width - 1f, abr.Height - 1f), Color.FromArgb(190, Theme.Accent), abr.Height / 2f, Math.Max(1f, s));
                Theme.Disc(g, new PointF(abr.X + S(14), abr.Y + abr.Height / 2f), S(3.5f), aOn ? (Comparing ? Theme.Sub : Theme.Accent) : Theme.Dim);
                var lab = new RectangleF(abr.X + S(24), abr.Y, abr.Width - S(34), abr.Height);
                Surface.DrawText(g, "Anime4K", fText, lab, Theme.Sub, Ux.L);
                Surface.DrawText(g, Comparing ? "Original" : Blend.Anime4K.Label(Anime4K), fSmall, lab, aOn ? Theme.Text : Theme.Dim, Ux.R);
            }

            if (hits.TryGetValue("anime4kbar", out var ab))
            {
                float hT = HoverVal("anime4kbar"), pT = PressVal("anime4kbar");
                float settle = pT * 0.8f * s;
                var abr = new RectangleF(ab.X, ab.Y + settle, ab.Width, ab.Height);
                float rad = abr.Height / 2f;
                if (aOn && !Comparing)
                {
                    Surface.DrawFrostedPill(g, abr, rad, hT, pT, s, baseAlpha: 185);
                    int topA = (int)Math.Round(Motion.Lerp(56f, 82f, hT) * (1f - 0.25f * pT));
                    int botA = (int)Math.Round(Motion.Lerp(28f, 44f, hT) * (1f - 0.25f * pT));
                    Theme.FillGradient(g, abr, Color.FromArgb(topA, Theme.Accent), Color.FromArgb(botA, Theme.Accent), rad);
                    Surface.DrawSpecularRim(g, abr, rad, Color.FromArgb(145, 255, 255, 255), Color.FromArgb(40, Theme.Accent), Math.Max(1f, s));
                    Theme.Stroke(g, new RectangleF(abr.X + 0.5f, abr.Y + 0.5f, abr.Width - 1f, abr.Height - 1f), Color.FromArgb(185, Theme.Accent), rad, Math.Max(1f, s));
                }
                else
                {
                    Surface.DrawFrostedPill(g, abr, rad, hT, pT, s, baseAlpha: 170);
                    if (hT > 0.01f || pT > 0.01f) DrawHoverHalo(g, abr, hT, pT, rad);
                }
                Theme.Disc(g, new PointF(abr.X + S(13), abr.Y + abr.Height / 2f), S(3.5f), aOn ? (Comparing ? Theme.Sub : Theme.Accent) : Theme.Dim);
                var lab = new RectangleF(abr.X + S(21), abr.Y, abr.Width - S(29), abr.Height);
                Surface.DrawText(g, "Anime4K", fSmall, lab, aOn && !Comparing ? Theme.Text : Motion.Lerp(Theme.Sub, Theme.Text, hT), Ux.C);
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
                float hT = HoverVal("speed"), pT = PressVal("speed");
                float settle = pT * 0.8f * s;
                var inner = new RectangleF(spd.X + S(2), spd.Y + S(2) + settle, spd.Width - S(4), spd.Height - S(4));
                if (changed)
                {
                    Theme.Fill(g, inner, Color.FromArgb((int)Math.Round(Motion.Lerp(44, 68, hT)), Theme.Accent), S(9));
                    Theme.Stroke(g, new RectangleF(inner.X + 0.5f, inner.Y + 0.5f, inner.Width - 1f, inner.Height - 1f), Color.FromArgb(120, Theme.Accent), S(9), 1f);
                }
                else if (hT > 0.01f || pT > 0.01f)
                {
                    DrawHoverHalo(g, inner, hT, pT, S(9));
                }
                Surface.DrawText(g, SpeedText(Speed), fSmall, inner, changed ? Theme.Accent : Motion.Lerp(Theme.Sub, Theme.Text, hT), Ux.C);
            }
            if (hits.ContainsKey("more")) Button(g, "more", Theme.GMore, fIcon, false);
            if (hits.ContainsKey("full")) Button(g, "full", Fullscreen ? Theme.GExitFull : Theme.GFull, fIcon, false);
            if (Editing) PaintEditRow(g);
        }

        void DrawHoverHalo(Graphics g, RectangleF box, float hoverT, float pressT, float rad)
        {
            float scaleF = Motion.Lerp(0.86f, 1f, hoverT) * (1f - 0.05f * pressT);
            float w = box.Width * scaleF, h = box.Height * scaleF;
            var hr = new RectangleF(box.X + (box.Width - w) * 0.5f, box.Y + (box.Height - h) * 0.5f, w, h);
            float r = rad >= box.Height * 0.48f ? hr.Height * 0.5f : rad * scaleF;
            int fillA = (int)Math.Round(Motion.Lerp(0f, 38f, hoverT) + 18f * pressT);
            if (fillA > 1)
            {
                Theme.Fill(g, hr, Color.FromArgb(fillA, 255, 255, 255), r);
                int rimA = (int)Math.Round(28f * hoverT * (1f - 0.4f * pressT));
                if (rimA > 1)
                    Surface.DrawSpecularRim(g, hr, r, Color.FromArgb(rimA, 255, 255, 255), Color.FromArgb(rimA / 3, 255, 255, 255), 1f);
            }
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
            int audioCount = Timeline?.Audio?.Layers?.Count ?? 0;
            bool audioActive = AudioDrawerOpen || (Timeline?.Audio?.HasCustomAudioEdits == true);
            Pill(g, "edaudio", audioCount > 1 ? "Audio (" + audioCount + ")" : "Audio", audioActive, false, true);
            Pill(g, "addaudio", "+ Audio", false, false, true);
            if (hits.TryGetValue("parts", out var pr))
            {
                int n = Timeline?.Segments.Count ?? 0;
                float hT = HoverVal("parts"), pT = PressVal("parts");
                var pbr = new RectangleF(pr.X, pr.Y + pT * 0.8f * s, pr.Width, pr.Height);
                Surface.DrawFrostedPill(g, pbr, pbr.Height / 2f, hT, pT, s, baseAlpha: 180);
                var lab = new RectangleF(pbr.X + S(12), pbr.Y, pbr.Width - S(30), pbr.Height);
                string label = n > 1 ? "Sections (" + n + ")" : "Sections";
                Surface.DrawText(g, label, fSmall, lab, Theme.Text, Ux.L);
                Surface.DrawGlyph(g, Theme.GChevron, fIconSmall, new RectangleF(pbr.Right - S(22), pbr.Y, S(14), pbr.Height), Theme.Sub);
            }
            if (hits.ContainsKey("undo")) Button(g, "undo", Theme.GUndo, fIcon, false, History != null && History.CanUndo);
            if (hits.ContainsKey("redo")) Button(g, "redo", Theme.GRedo, fIcon, false, History != null && History.CanRedo);
            if (hits.TryGetValue("export", out var er))
            {
                bool ok = Timeline != null && Timeline.KeptCount > 0;
                float hT = HoverVal("export"), pT = PressVal("export");
                var ebr = new RectangleF(er.X, er.Y + (ok ? pT * 0.8f * s : 0f), er.Width, er.Height);
                if (!ok) Theme.Fill(g, ebr, Theme.CardSoft, ebr.Height / 2f);
                else Surface.DrawPrimaryAccent(g, ebr, ebr.Height / 2f, hT, pT, s, specularRim: true);
                Surface.DrawText(g, "Export", fSmall, ebr, ok ? Theme.Ink : Theme.Dim, Ux.C);
            }
            Pill(g, "done", "Done", false, false, true);
        }

        void Pill(Graphics g, string key, string text, bool active, bool warn, bool enabled)
        {
            if (!hits.TryGetValue(key, out var r)) return;
            float hT = enabled ? HoverVal(key) : 0f;
            float pT = enabled ? PressVal(key) : 0f;
            var pr = new RectangleF(r.X, r.Y + pT * 0.8f * s, r.Width, r.Height);
            float rad = pr.Height / 2f;

            if (!enabled)
            {
                Theme.Fill(g, pr, Color.FromArgb(140, Theme.CardSoft), rad);
                Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1f, pr.Height - 1f), Theme.Border, rad, Math.Max(1f, s));
            }
            else if (warn)
            {
                Theme.Fill(g, pr, Color.FromArgb((int)Math.Round(Motion.Lerp(48, 84, hT)), Theme.Red), rad);
                Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1f, pr.Height - 1f), Theme.Red, rad, Math.Max(1f, s));
            }
            else if (active)
            {
                Theme.Fill(g, pr, Color.FromArgb((int)Math.Round(Motion.Lerp(44, 68, hT)), Theme.Accent), rad);
                Theme.Stroke(g, new RectangleF(pr.X + 0.5f, pr.Y + 0.5f, pr.Width - 1f, pr.Height - 1f), Theme.Accent, rad, Math.Max(1f, s));
            }
            else
            {
                Surface.DrawFrostedPill(g, pr, rad, hT, pT, s, baseAlpha: 180);
            }

            Surface.DrawText(g, text, fSmall, pr, !enabled ? Theme.Dim : warn ? Theme.Red : active ? Theme.Accent : Theme.Text, Ux.C);
        }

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
                g.FillPath(Theme.Brush(Theme.Text), path);
            }
            PlayheadRect = RectangleF.FromLTRB(x - capW / 2 - S(1.75f), top - S(1.75f), x + capW / 2 + S(1.75f), bottom + S(1.75f));
        }

        void PaintTimelineWaveformAndEnvelope(Graphics g, RectangleF track)
        {
            var layer = PrimaryAudioLayer;
            if (layer == null || Duration <= 0 || track.Width < 8f) return;

            // 1. Audio level lines (waveform) or subtle scanning baseline
            float[] peaks = null;
            if (!string.IsNullOrEmpty(layer.Id)) waveforms.TryGetValue(layer.Id, out peaks);
            float midY = track.Y + track.Height * 0.5f;

            if (peaks != null && peaks.Length > 0 && wfAlpha > 0.01f)
            {
                float step = Math.Max(2f * s, 2.4f * s);
                int bars = Math.Max(1, (int)Math.Floor(track.Width / step));
                float barW = Math.Max(1f, 1.25f * s);
                float maxHalfH = Math.Max(1.5f, track.Height * 0.42f);
                bool muted = layer.Muted || (Timeline.Audio.Layers.Any(l => l.Solo) && !layer.Solo);

                int keepA = (int)Math.Round((muted ? 34 : 112) * wfAlpha);
                int cutA = (int)Math.Round((muted ? 18 : 42) * wfAlpha);
                using (var keepPen = new Pen(Color.FromArgb(Math.Max(1, Math.Min(255, keepA)), 255, 255, 255), barW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var cutPen = new Pen(Color.FromArgb(Math.Max(1, Math.Min(255, cutA)), 220, 224, 232), barW) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    for (int i = 0; i < bars; i++)
                    {
                        float x = track.X + (i + 0.5f) * (track.Width / bars);
                        double t = ((i + 0.5) / bars) * Duration;
                        int pIdx = Math.Max(0, Math.Min(peaks.Length - 1, (int)((i / (double)bars) * peaks.Length)));
                        float amp = Math.Max(0.06f, peaks[pIdx]);
                        float halfH = Math.Max(1f, amp * maxHalfH);
                        bool inKept = IsTimeInKeptSegment(t);
                        g.DrawLine(inKept ? keepPen : cutPen, x, midY - halfH, x, midY + halfH);
                    }
                }
            }
            else if (WaveformScanning)
            {
                using (var scanPen = new Pen(Color.FromArgb(44, 255, 255, 255), Math.Max(1f, 0.9f * s)))
                    g.DrawLine(scanPen, track.X + S(2), midY, track.Right - S(2), midY);
            }

            // 2. Area-specific volume envelope line (100% center baseline)
            float pad = Math.Max(1.5f, 1.5f * s);
            var pts = new List<PointF>(layer.Envelope.Count + 2);
            pts.Add(new PointF(track.X, AudioEnvelopeMath.GainToY(layer.EvaluateGain(0), track, pad)));
            for (int i = 0; i < layer.Envelope.Count; i++)
            {
                var ep = layer.Envelope[i];
                pts.Add(new PointF(AudioEnvelopeMath.TimeToX(ep.TimeSec, Duration, track), AudioEnvelopeMath.GainToY(ep.Gain, track, pad)));
            }
            pts.Add(new PointF(track.Right, AudioEnvelopeMath.GainToY(layer.EvaluateGain(Duration), track, pad)));

            bool hotLine = hover == "envline" || hover == "envpt" || pressed == "envpt";
            bool hasEdits = layer.HasEnvelopeEdits;
            Color lineCol = hotLine
                ? Color.FromArgb(245, 255, 255, 255)
                : hasEdits
                    ? Color.FromArgb(220, Color.White)
                    : Color.FromArgb(128, 232, 236, 244);

            if (pts.Count >= 2)
            {
                using (var shadowPen = new Pen(Color.FromArgb(hotLine ? 120 : 75, 0, 0, 0), Math.Max(2.2f, 2.6f * s)) { LineJoin = LineJoin.Round })
                using (var envPen = new Pen(lineCol, Math.Max(1.2f, (hotLine ? 1.85f : 1.35f) * s)) { LineJoin = LineJoin.Round })
                {
                    g.DrawLines(shadowPen, pts.ToArray());
                    g.DrawLines(envPen, pts.ToArray());
                }
            }

            // Control point dots
            for (int i = 0; i < layer.Envelope.Count; i++)
            {
                var ep = layer.Envelope[i];
                var pt = new PointF(AudioEnvelopeMath.TimeToX(ep.TimeSec, Duration, track), AudioEnvelopeMath.GainToY(ep.Gain, track, pad));
                bool isHot = (pressed == "envpt" && envDragPt == i) || (hover == "envpt" && envHoverPt == i);
                float r = (isHot ? 4.2f : 3.0f) * s;
                if (isHot) Theme.Disc(g, pt, r + 3.2f * s, Color.FromArgb(90, Theme.Accent));
                Theme.Disc(g, pt, r + 0.8f * s, Color.FromArgb(165, 10, 10, 14));
                Theme.Disc(g, pt, r, isHot ? Color.White : Theme.Accent);
            }

            // Subtle blooming handle when hovering the envelope line (not on an existing point)
            if (hover == "envline" && pressed == null && envHoverActive)
            {
                var hp = new PointF(AudioEnvelopeMath.TimeToX(envHoverTime, Duration, track), AudioEnvelopeMath.GainToY(envHoverGain, track, pad));
                Theme.Disc(g, hp, 6.2f * s, Color.FromArgb(72, Theme.Accent));
                Theme.Disc(g, hp, 3.0f * s, Color.White);
            }
        }

        bool IsTimeInKeptSegment(double t)
        {
            if (Timeline == null || Timeline.Segments.Count == 0) return true;
            for (int i = 0; i < Timeline.Segments.Count; i++)
            {
                var seg = Timeline.Segments[i];
                if (t >= seg.Start - 0.001 && t <= seg.End + 0.001) return seg.Keep;
            }
            return true;
        }

        void DrawHandle(Graphics g, Rectangle hit, bool isIn, bool hot)
        {
            float w = S(8), h = hit.Height - S(2);
            float x = hit.X + (hit.Width - w) / 2f, y = hit.Y + S(1);
            Color fill = hot ? Theme.AccentHover : Theme.Text;
            Theme.Fill(g, new RectangleF(x, y, w, h), fill, S(3));
            float notch = S(2);
            float nx = x + w / 2f + (isIn ? notch * 0.3f : -notch * 0.3f);
            g.DrawLine(Theme.CachedPen(Theme.Ink, Math.Max(1f, s)), nx, y + S(4), nx, y + h - S(4));
        }

        void Button(Graphics g, string key, string glyph, Font f, bool active, bool enabled = true)
        {
            var r = hits[key];
            float hT = enabled ? HoverVal(key) : 0f;
            float pT = enabled ? PressVal(key) : 0f;
            float settle = pT * 0.9f * s;
            var inner = new RectangleF(r.X + S(2), r.Y + S(2) + settle, r.Width - S(4), r.Height - S(4));
            float haloRad = key == "play" ? inner.Height * 0.5f : S(9.5f);

            if (active)
            {
                Theme.Fill(g, inner, Color.FromArgb((int)Math.Round(Motion.Lerp(46, 72, hT)), Theme.Accent), haloRad);
                Theme.Stroke(g, new RectangleF(inner.X + 0.5f, inner.Y + 0.5f, inner.Width - 1f, inner.Height - 1f), Color.FromArgb(115, Theme.Accent), haloRad, 1f);
            }
            else if (enabled && (hT > 0.01f || pT > 0.01f))
            {
                DrawHoverHalo(g, inner, hT, pT, haloRad);
            }
            else if (key == "play")
            {
                // Subtle resting glass disc behind Play/Pause so primary transport anchor reads immediately
                Theme.Fill(g, inner, Color.FromArgb(20, 255, 255, 255), haloRad);
            }

            Color c = !enabled ? Theme.Dim : active ? Theme.Accent : Motion.Lerp(Theme.Sub, Theme.Text, hT);
            if (key == "play") c = Color.White;
            Surface.DrawGlyph(g, glyph, f, inner, c);
        }

        // ---------------------------------------------------------------- input & spring micro-animations
        void SetHoverKey(string next)
        {
            if (hover == next) return;
            string prev = hover;
            hover = next;
            if (prev != null && prev != "seek" && prev != "volume")
                AnimateBtnHover(prev, 0f);
            if (next != null && next != "seek" && next != "volume")
                AnimateBtnHover(next, 1f);
            AnimateSliderHovers();
        }

        void AnimateBtnHover(string key, float target)
        {
            float cur = btnHoverT.TryGetValue(key, out float v) ? v : 0f;
            Motion.To(this, "bh:" + key, cur, target, Motion.HoverMs, val =>
            {
                btnHoverT[key] = val;
                Invalidate();
            }, Motion.EaseOutQuint, allowHidden: true);
        }

        void AnimateBtnPress(string key, float target)
        {
            if (key == null || key == "seek" || key == "volume" || key == "in" || key == "out") return;
            float cur = btnPressT.TryGetValue(key, out float v) ? v : 0f;
            Motion.SpringTo(this, "bp:" + key, cur, target, val =>
            {
                btnPressT[key] = val;
                Invalidate();
            }, naturalFreq: target > 0.5f ? 46f : 38f, dampingRatio: 0.84f, allowHidden: true);
        }

        void AnimateSliderHovers()
        {
            float volTarget = (hover == "volume" || pressed == "volume") ? 1f : 0f;
            Motion.SpringTo(this, "volHover", volHoverT, volTarget, v => { volHoverT = v; Invalidate(); }, naturalFreq: 34f, dampingRatio: 0.86f, allowHidden: true);

            float seekTarget = HasFile && (hover == "seek" || pressed == "seek") ? 1f : 0f;
            Motion.SpringTo(this, "seekHot", seekHotT, seekTarget, v =>
            {
                seekHotT = v;
                if (v <= 0.005f) hasGhostPos = false;
                Invalidate();
            }, naturalFreq: 36f, dampingRatio: 0.86f, allowHidden: true);
        }

        void UpdateGhostTarget(int x)
        {
            if (!HasFile || Duration <= 0) return;
            float target = (float)Fraction(x);
            if (!hasGhostPos || !Motion.AnimationsEnabled)
            {
                hasGhostPos = true;
                ghostFrac = target;
                Motion.Cancel(this, "seekGhost");
                return;
            }
            Motion.SpringTo(this, "seekGhost", ghostFrac, target, v =>
            {
                ghostFrac = v;
                Invalidate();
            }, naturalFreq: 48f, dampingRatio: 0.92f, epsilon: 0.0005f, allowHidden: true);
        }

        public string HitAtForTest(Point p) => HitAt(p);

        string HitAt(Point p)
        {
            DoLayout();
            if (Editing)
            {
                Rectangle? ri = hits.TryGetValue("in", out var inR) ? inR : (Rectangle?)null;
                Rectangle? ro = hits.TryGetValue("out", out var outR) ? outR : (Rectangle?)null;
                var sr = SeekRect;
                var track = EditTrackRect();
                var layer = PrimaryAudioLayer;
                var hit = AudioEnvelopeMath.HitTest(p, sr, track, ri, ro, layer, Duration, s, allowEnvelope: layer != null && Duration > 0);
                if (hit.Kind == TimelineHitKind.TrimIn) return "in";
                if (hit.Kind == TimelineHitKind.TrimOut) return "out";
                if (hit.Kind == TimelineHitKind.EnvelopePoint) { envHoverPt = hit.PointIndex; return "envpt"; }
                if (hit.Kind == TimelineHitKind.EnvelopeLine) { envHoverPt = -1; return "envline"; }
            }
            envHoverPt = -1;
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
                case "anime4kbar": return "Anime4K: " + Blend.Anime4K.Label(Anime4K) + " (click to toggle, right-click for presets)";
                case "compare": return "Hold to compare with the original";
                case "bars": return BlackBars ? "Show black bars again" : "Remove black bars";
                case "setin": return With("Set start to the playhead", "markin");
                case "setout": return With("Set end to the playhead", "markout");
                case "split": return With("Split at the playhead", "split");
                case "keep": return With(Timeline?.Current?.Keep == false ? "This part is cut: keep it" : "Cut this part", "keep");
                case "delpart": return With(Timeline != null && Timeline.CanRemove() ? "Delete this part" : "Keep at least one part", "delpart");
                case "crop": return With(CropMode ? "Close the crop frame" : "Crop the picture", "crop");
                case "snapkf": return With(SnapKeyframes ? "Cuts snap to keyframes (clean lossless cuts)" : "Cuts land exactly where you put them", "snapkf");
                case "edaudio": return "Audio layers, volume curve and mute/solo";
                case "addaudio": return "Add an external audio file (.mp3, .wav, .m4a, .flac)";
                case "envpt": return AudioEnvelopeMath.FormatTooltip(envHoverTime, envHoverGain);
                case "envline": return AudioEnvelopeMath.FormatTooltip(envHoverTime, envHoverGain);
                case "parts": return "Sections: pick, reorder or delete";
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
            if (pressed == "envpt")
            {
                UpdateEnvelopeDrag(e.Location);
                return;
            }
            if (pressed == "segdrag")
            {
                if (!segDragMoved && Math.Abs(e.X - segDragStartX) > S(6))
                {
                    segDragMoved = true;
                    preview.HidePreview();
                }
                if (segDragMoved) UpdateSegmentDrag(e.X);
                return;
            }
            if (pressed == "seek") { hoverX = e.X; UpdateGhostTarget(e.X); SeekAt(e.X, false); UpdateSeekPreview(e.X); return; }
            if (pressed == "in" || pressed == "out") { hoverX = e.X; TrimAt(pressed == "in", e.X); return; }
            if (pressed == "volume") { VolumeAt(e.X); return; }
            string h = HitAt(e.Location);
            if (h == "envpt" || h == "envline")
            {
                preview.HidePreview();
                UpdateEnvelopeHover(e.Location, h == "envpt" ? envHoverPt : -1);
                var tipAnchor = new Rectangle(e.X - S(6), SeekRect.Y, S(12), SeekRect.Height);
                hint.Point(this, tipAnchor, AudioEnvelopeMath.FormatTooltip(envHoverTime, envHoverGain), true);
                Invalidate();
            }
            else
            {
                envHoverActive = false;
                if (h == "seek") { hoverX = e.X; UpdateGhostTarget(e.X); UpdateSeekPreview(e.X); Invalidate(); }
                else preview.HidePreview();
            }
            if (h != hover)
            {
                SetHoverKey(h);
                Cursor = (h == "in" || h == "out") ? Cursors.SizeWE : h == "envpt" ? Cursors.SizeNS : h != null && h != "time" ? Cursors.Hand : Cursors.Default;
                Invalidate();
                if (h != null && h != "envpt" && h != "envline" && pressed == null && hits.TryGetValue(h, out var hr)) hint.Point(this, hr, Tip(h), true);
                else if (h != "envpt" && h != "envline") hint.Cancel();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hint.Cancel();
            preview.HidePreview();
            if (pressed == null && hover != null)
            {
                hoverX = -1;
                SetHoverKey(null);
                Invalidate();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            hint.Cancel();
            string h = HitAt(e.Location);
            Pressed?.Invoke(h);
            if (e.Button == MouseButtons.Right)
            {
                if (h == "envpt" && Editing && PrimaryAudioLayer != null && envHoverPt >= 0)
                {
                    var layer = PrimaryAudioLayer;
                    int idx = envHoverPt;
                    bool changed = History != null ? History.Do("Remove audio point", () => layer.RemovePoint(idx)) : layer.RemovePoint(idx);
                    if (changed) { AudioChanged?.Invoke(); Invalidate(); }
                    return;
                }
                if (h == "edaudio" && Editing)
                {
                    EditorAction?.Invoke("addaudio", hits.TryGetValue("edaudio", out var er) ? er : ClientRectangle);
                    return;
                }
                if (h == "copy") CopyMenu?.Invoke(hits["copy"]);
                else if (h == "anime4kbar") Anime4KMenu?.Invoke(hits["anime4kbar"]);
                else if (h == "anime4k") Anime4KMenu?.Invoke(hits["anime4k"]);
                return;
            }
            if (e.Button != MouseButtons.Left || h == null || h == "time") return;
            if ((h == "envpt" || h == "envline") && Editing && PrimaryAudioLayer != null && Duration > 0)
            {
                StartEnvelopeDrag(e.Location, h == "envpt" ? envHoverPt : -1);
                return;
            }
            if (h == "seek" && Editing && Duration > 0 && Timeline != null && Timeline.Segments.Count > 1)
            {
                var sr = SeekRect;
                float curFrac = (float)Math.Max(0, Math.Min(1, Position / Duration));
                float playheadX = sr.X + sr.Width * curFrac;
                if (Math.Abs(e.X - playheadX) > S(10))
                {
                    int segIdx = FindSegmentIndexAt(Fraction(e.X) * Duration);
                    if (segIdx >= 0)
                    {
                        pressed = "segdrag";
                        segDragIdx = segIdx;
                        segDragStartX = e.X;
                        segDragMoved = false;
                        segDragTarget = -1;
                        segDropX = e.X;
                        Capture = true;
                        Invalidate();
                        return;
                    }
                }
            }
            pressed = h;
            AnimateBtnPress(h, 1f);
            AnimateSliderHovers();
            Capture = true;
            if (h == "seek")
            {
                hoverX = e.X;
                UpdateGhostTarget(e.X);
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
            AnimateBtnPress(was, 0f);
            Capture = false;
            if (was == "envpt")
            {
                CancelEnvelopeDrag(commit: true);
                AnimateSliderHovers();
                Invalidate();
                return;
            }
            if (was == "segdrag")
            {
                FinishSegmentDrag(e.X, commit: e.Button == MouseButtons.Left);
                AnimateSliderHovers();
                Invalidate();
                return;
            }
            if (was == "seek") FinishSeek();
            if (was == "compare") CompareUp?.Invoke();
            if (was == "in" || was == "out") TrimDone?.Invoke();
            if (e.Button == MouseButtons.Left && was != null && was != "seek" && was != "in" && was != "out" && was == HitAt(e.Location)) Press(was);
            AnimateSliderHovers();
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && pressed != null)
            {
                string was = pressed;
                pressed = null;
                AnimateBtnPress(was, 0f);
                if (was == "envpt") CancelEnvelopeDrag(commit: true);
                if (was == "segdrag") CancelSegmentDrag();
                if (was == "seek") FinishSeek();
                if (was == "compare") CompareUp?.Invoke();
                if (was == "in" || was == "out") TrimDone?.Invoke();
                AnimateSliderHovers();
                Invalidate();
            }
        }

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
                case "anime4kbar": Anime4KToggle?.Invoke(); break;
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

        int FindSegmentIndexAt(double time)
        {
            if (Timeline == null) return -1;
            for (int i = 0; i < Timeline.Segments.Count; i++)
                if (time >= Timeline.Segments[i].Start - 0.001 && time <= Timeline.Segments[i].End + 0.001) return i;
            return -1;
        }

        void UpdateSegmentDrag(int mouseX)
        {
            if (Timeline == null || Duration <= 0 || Timeline.Segments.Count <= 1 || segDragIdx < 0 || segDragIdx >= Timeline.Segments.Count) return;
            var sr = SeekRect;
            var chrono = Timeline.Segments.Select((seg, idx) => new { seg, idx }).OrderBy(x => x.seg.Start).ToList();
            int dropSlot = chrono.Count;
            for (int i = 0; i < chrono.Count; i++)
            {
                double mid = (chrono[i].seg.Start + chrono[i].seg.End) * 0.5;
                float midX = sr.X + sr.Width * (float)Math.Max(0, Math.Min(1, mid / Duration));
                if (mouseX < midX) { dropSlot = i; break; }
            }
            float indicatorX = dropSlot >= chrono.Count
                ? sr.X + sr.Width * (float)Math.Max(0, Math.Min(1, chrono[chrono.Count - 1].seg.End / Duration))
                : sr.X + sr.Width * (float)Math.Max(0, Math.Min(1, chrono[dropSlot].seg.Start / Duration));

            int targetIdx;
            if (dropSlot == 0) targetIdx = 0;
            else if (dropSlot >= chrono.Count) targetIdx = Timeline.Segments.Count - 1;
            else
            {
                int anchorIdx = chrono[dropSlot].idx;
                targetIdx = segDragIdx < anchorIdx ? Math.Max(0, anchorIdx - 1) : anchorIdx;
            }
            segDragTarget = Math.Max(0, Math.Min(Timeline.Segments.Count - 1, targetIdx));
            if (!Motion.AnimationsEnabled)
            {
                segDropX = indicatorX;
                Invalidate();
            }
            else
            {
                Motion.SpringTo(this, "segDropX", segDropX, indicatorX, v => { segDropX = v; Invalidate(); }, naturalFreq: 42f, dampingRatio: 0.85f, epsilon: 0.5f, allowHidden: true);
            }
        }

        void FinishSegmentDrag(int mouseX, bool commit)
        {
            int from = segDragIdx;
            int to = segDragTarget;
            bool wasDrag = segDragMoved;
            CancelSegmentDrag();
            if (!wasDrag)
            {
                if (commit && from >= 0 && Timeline != null)
                {
                    Timeline.SelectIndex(from);
                    hoverX = mouseX;
                    UpdateGhostTarget(mouseX);
                    SeekAt(mouseX, true);
                    FinishSeek();
                }
                return;
            }
            if (commit && from >= 0 && to >= 0 && from != to)
                SegmentMoved?.Invoke(from, to);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left || !Editing || PrimaryAudioLayer == null) return;
            string h = HitAt(e.Location);
            if (h == "envpt" || h == "envline")
            {
                var layer = PrimaryAudioLayer;
                bool changed = History != null ? History.Do("Reset audio levels", () => layer.ResetEnvelope()) : layer.ResetEnvelope();
                if (changed) { AudioChanged?.Invoke(); Invalidate(); }
            }
        }

        void UpdateEnvelopeHover(Point p, int ptIdx)
        {
            var layer = PrimaryAudioLayer;
            if (layer == null || Duration <= 0) { envHoverActive = false; return; }
            var track = EditTrackRect();
            envHoverActive = true;
            if (ptIdx >= 0 && ptIdx < layer.Envelope.Count)
            {
                envHoverTime = layer.Envelope[ptIdx].TimeSec;
                envHoverGain = layer.Envelope[ptIdx].Gain;
            }
            else
            {
                envHoverTime = AudioEnvelopeMath.XToTime(p.X, Duration, track);
                envHoverGain = layer.EvaluateGain(envHoverTime);
            }
        }

        void StartEnvelopeDrag(Point p, int existingIdx)
        {
            var layer = PrimaryAudioLayer;
            if (layer == null || Duration <= 0) return;
            var track = EditTrackRect();
            float pad = Math.Max(1.5f, 1.5f * s);
            History?.Begin("Audio levels");

            if (existingIdx >= 0 && existingIdx < layer.Envelope.Count)
            {
                envDragPt = existingIdx;
                envDragRef = layer.Envelope[existingIdx];
            }
            else
            {
                double t = AudioEnvelopeMath.XToTime(p.X, Duration, track);
                double g = AudioEnvelopeMath.YToGain(p.Y, track, pad, softSnap: true);
                layer.AddOrUpdatePoint(t, g, mergeToleranceSec: 0.01);
                int idx = 0;
                double best = double.MaxValue;
                for (int i = 0; i < layer.Envelope.Count; i++)
                {
                    double d = Math.Abs(layer.Envelope[i].TimeSec - t);
                    if (d < best) { best = d; idx = i; }
                }
                envDragPt = idx;
                envDragRef = idx < layer.Envelope.Count ? layer.Envelope[idx] : null;
                AudioChanged?.Invoke();
            }

            if (envDragRef != null)
            {
                envHoverTime = envDragRef.TimeSec;
                envHoverGain = envDragRef.Gain;
                envHoverActive = true;
            }
            pressed = "envpt";
            Capture = true;
            preview.HidePreview();
            var tipAnchor = new Rectangle(p.X - S(6), SeekRect.Y, S(12), SeekRect.Height);
            hint.Point(this, tipAnchor, AudioEnvelopeMath.FormatTooltip(envHoverTime, envHoverGain), true);
            Invalidate();
        }

        void UpdateEnvelopeDrag(Point p)
        {
            var layer = PrimaryAudioLayer;
            if (layer == null || envDragRef == null || Duration <= 0) return;
            var track = EditTrackRect();
            float pad = Math.Max(1.5f, 1.5f * s);
            double t = AudioEnvelopeMath.XToTime(p.X, Duration, track);
            double g = AudioEnvelopeMath.YToGain(p.Y, track, pad, softSnap: true);
            envDragRef.TimeSec = Math.Max(0, Math.Min(Duration, t));
            envDragRef.Gain = g;
            layer.Envelope.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            envDragPt = layer.Envelope.IndexOf(envDragRef);
            envHoverTime = envDragRef.TimeSec;
            envHoverGain = envDragRef.Gain;
            envHoverActive = true;
            var tipAnchor = new Rectangle(Math.Max(SeekRect.X, Math.Min(SeekRect.Right, p.X)) - S(6), SeekRect.Y, S(12), SeekRect.Height);
            hint.Point(this, tipAnchor, AudioEnvelopeMath.FormatTooltip(envHoverTime, envHoverGain), true);
            AudioChanged?.Invoke();
            Invalidate();
        }

        void CancelEnvelopeDrag(bool commit)
        {
            bool wasDragging = envDragRef != null;
            envDragPt = -1;
            envDragRef = null;
            if (wasDragging)
            {
                hint.Cancel();
                if (commit && History != null)
                {
                    if (History.End()) AudioChanged?.Invoke();
                }
                else
                {
                    History?.End();
                }
            }
        }

        void CancelSegmentDrag()
        {
            segDragIdx = -1;
            segDragTarget = -1;
            segDragMoved = false;
            Motion.Cancel(this, "segDropX");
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
            if (Math.Abs(v - 100) <= 3) v = 100;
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

        public void Calm()
        {
            hint.Cancel();
            preview.HidePreview();
            if (pressed == null)
            {
                hoverX = -1;
                SetHoverKey(null);
            }
            Invalidate();
        }

        public void HoverForTest(string key, int x = -1)
        {
            btnHoverT.Clear();
            btnPressT.Clear();
            hover = key;
            hoverX = x;
            if (key != null) btnHoverT[key] = 1f;
            volHoverT = key == "volume" ? 1f : 0f;
            seekHotT = key == "seek" ? 1f : 0f;
            if (key == "seek" && x >= 0)
            {
                hasGhostPos = true;
                ghostFrac = (float)Fraction(x);
            }
            else
            {
                hasGhostPos = false;
                ghostFrac = 0f;
            }
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Motion.Cancel(this);
                swapTimer.Dispose();
                swapFrom?.Dispose();
                hint.Dispose();
                preview.Dispose();
                fText.Dispose(); fSmall.Dispose(); fIcon.Dispose(); fIconBig.Dispose(); fIconSmall.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
