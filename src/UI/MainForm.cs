using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Blend's window: the video fills it, Blend's own top and bottom bars float over it and show only while the mouse asks.
    // This part runs the player; MainForm.Window.cs does the window itself, MainForm.Menus.cs the popups.
    sealed partial class MainForm : Form
    {
        readonly Settings st;
        readonly float s;
        readonly VideoHost video = new VideoHost { Dock = DockStyle.Fill };
        readonly BottomBar bar;
        readonly TopBar top;
        readonly OverlayWindow barWin, topWin;
        readonly SetupView setup;
        readonly Toast toast, skipToast;
        readonly VolumeHud volumeHud;
        readonly VolumeWheel wheel = new VolumeWheel();
        readonly AutoSkip autoSkip = new AutoSkip();
        readonly EditTimeline timeline = new EditTimeline();
        readonly UpNextQueue queue = new UpNextQueue();
        string appliedLook, appliedTracks;
        readonly ToolInstaller tools = new ToolInstaller(Paths.Tools);
        readonly System.Windows.Forms.Timer setupAnim = new System.Windows.Forms.Timer { Interval = 30 };
        readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 50 };
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly AutoHide autoHide = new AutoHide();
        readonly VideoGestures gestures = new VideoGestures();
        readonly SpeedBoost boost = new SpeedBoost();
        CancellationTokenSource setupCts, probeCts, thumbCts;
        IPlayer player;
        Anime4KController anime;
        BlackBars bars;
        MediaProber prober;
        ThumbCache thumbCache;
        CropOverlay cropOverlay;
        Smtc smtc;
        string pendingFile, shownPath;
        List<string> pendingSubs = new List<string>();
        CropRect? editCrop;
        bool closing, setupShowing, assTrack, swallowPress, editMode, cropMode;
        double prevEditPos;
        long saveDue = -1;

        // tests: a stand-in player (no downloads, no libmpv, no media controls) and a stand-in clipboard
        public Func<IntPtr, IPlayer> PlayerFactory = null;
        public Func<Bitmap, bool> ClipboardSink = FrameCopy.ToClipboard;
        public Func<string, bool> ClipboardFileSink = VideoExporter.CopyFileToClipboard;
        public Func<Point> CursorSource = () => System.Windows.Forms.Cursor.Position;      // tests move a stand-in mouse

        long Now => clock.ElapsedMilliseconds;
        int S(float v) => (int)Math.Round(v * s);

        public MainForm(Settings settings, string file)
        {
            st = settings;
            pendingFile = file;
            using (var g = CreateGraphics()) s = g.DpiX / 96f;
            Text = "Blend";
            BackColor = Theme.Bg;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            AllowDrop = true;
            MinimumSize = NormalMinimum;
            Icon = Logo.MakeIcon(S(32)) ?? Icon;
            bar = new BottomBar(s) { Volume = st.Volume, Muted = st.Muted, Anime4K = st.Anime4K, BlackBars = st.BlackBars, Timeline = timeline };
            top = new TopBar(s);
            prober = new MediaProber(() => tools.EnsureFfprobeAsync(p => { }, CancellationToken.None));
            thumbCache = new ThumbCache(() => tools.FindFfmpeg(), prober);
            barWin = new OverlayWindow(bar, true, 0.96);
            topWin = new OverlayWindow(top, false, 0.94);
            setup = new SetupView(s) { Dock = DockStyle.Fill, Visible = false };
            toast = new Toast(s);
            skipToast = new Toast(s, true);
            volumeHud = new VolumeHud(s);
            ApplyBarSettings();
            appliedLook = Look;
            Controls.Add(video);
            Controls.Add(setup);
            PlaceWindow();
            WireBar();
            WireTop();
            WireVideo();
            foreach (Control c in new Control[] { bar, top })
            {
                c.AllowDrop = true;
                c.DragEnter += (o, e) => OnDragEnter(e);
                c.DragDrop += (o, e) => OnDragDrop(e);
            }
            setup.Retry += () => StartAsync();
            setupAnim.Tick += (o, e) => setup.Invalidate();
            ticker.Tick += (o, e) => Log.Safe(Tick);
        }

        // ---------------------------------------------------------------- start: tools, then the player
        async void StartAsync()
        {
            try
            {
                if (PlayerFactory == null && !tools.PlayerReady)
                {
                    ShowSetup(true); setupAnim.Start();
                    setupCts?.Cancel();
                    setupCts = new CancellationTokenSource();
                    var ui = SynchronizationContext.Current;
                    await tools.EnsurePlayerAsync(p => ui.Post(_ => { if (!closing) setup.Show(p); }, null), setupCts.Token);
                }
                setupAnim.Stop();
                if (closing) return;
                ShowSetup(false);
                if (player == null) StartPlayer();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Crash(ex);
                setupAnim.Stop();
                if (!closing) setup.Fail("Couldn't download what Blend needs (" + Short(ex) + "). Check your connection and try again.");
            }
        }

        void ShowSetup(bool on)
        {
            setupShowing = on;
            setup.Visible = on;
            if (on) setup.BringToFront();
        }

        static string Short(Exception ex)
        {
            var e = ex is AggregateException a && a.InnerException != null ? a.InnerException : ex;
            string m = e.Message ?? "error";
            return m.Length > 90 ? m.Substring(0, 90) + "..." : m;
        }

        void StartPlayer()
        {
            if (PlayerFactory != null) player = PlayerFactory(video.Handle);
            else
            {
                var mpv = MpvPlayer.Create(video.Handle, st.Volume, SynchronizationContext.Current, out string error);
                if (mpv == null)
                {
                    ShowSetup(true);
                    setup.Fail("The player couldn't start: " + error + ". Blend will download it again on Retry.");
                    try { if (File.Exists(Paths.LibMpv) && error != null && !error.Contains("64-bit")) File.Delete(Paths.LibMpv); } catch { }
                    return;
                }
                player = mpv;
            }
            if (st.Muted) player.Set("mute", "yes");
            Subtitles.Apply(player, st.Subs);
            Languages.Apply(player, st.Watch, st.AudioLang, st.SubLang);
            appliedTracks = TrackPrefs;
            anime = new Anime4KController(player, tools.ShaderDir, st.Anime4K);
            anime.Changed += () => { bar.Anime4K = anime.Mode; bar.Comparing = anime.Comparing; bar.Invalidate(); };
            anime.Apply();
            bars = new BlackBars(player, () => tools.EnsureFfmpegAsync(p => { }, CancellationToken.None));
            bars.Changed += () => { bar.BlackBars = bars.On; bar.BlackBarsBusy = bars.Busy; bar.Invalidate(); };
            if (st.BlackBars) _ = bars.SetAsync(true, video.Width, video.Height);   // remembered: applies when a file loads
            player.StateChanged += OnState;
            player.FileLoaded += OnFileLoaded;
            player.EndOfFile += OnEndOfFile;
            if (PlayerFactory == null) smtc = Smtc.Create(Handle, SynchronizationContext.Current, OnMediaButton);
            if (pendingFile != null) { var f = pendingFile; pendingFile = null; Open(f); }
        }

        // ---------------------------------------------------------------- player state -> UI
        void OnState()
        {
            if (closing || player == null) return;
            var ps = player.State;
            lock (ps)
            {
                if (ps.Path != shownPath) { shownPath = ps.Path; EndBoost(); ResetTimelineForPath(ps.Duration); }
                else if (ps.Duration > 0 && Math.Abs(timeline.TotalDuration - ps.Duration) > 0.5 && !timeline.IsTrimmed)
                    timeline.Reset(ps.Duration);
                string name = ps.HasFile ? ps.Title ?? Path.GetFileName(ps.Path) : null;
                bar.HasFile = ps.HasFile;
                bar.Paused = ps.Paused || ps.Eof;
                bar.Position = ps.Position;
                bar.Duration = ps.Duration;
                bar.Volume = ps.Volume;
                bar.Muted = ps.Muted;
                bar.Speed = ps.Speed;
                bar.Chapters = ps.Chapters.ToList();
                Text = name != null ? name + " - Blend" : "Blend";
                if (top.Title != name) { top.Title = name; top.Invalidate(); }
                KeepAwake.Set(ps.Playing);
                smtc?.SetStatus(Smtc.StatusFor(ps));
                smtc?.SetTitle(ps.HasFile ? ps.Title ?? Path.GetFileNameWithoutExtension(ps.Path) : null);
                if (editMode && ps.Playing && !bar.Dragging)
                {
                    var skipTo = timeline.PreviewSkipTarget(prevEditPos, ps.Position);
                    if (skipTo.HasValue) player.Command("seek", skipTo.Value.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
                }
                prevEditPos = ps.Position;
            }
            // switching between a plain and a styled subtitle track changes where the text may sit
            bool ass = Subtitles.AssSelected(ps);
            if (ass != assTrack) { assTrack = ass; Subtitles.Apply(player, st.Subs); }
            bar.Invalidate();
            CheckAutoSkip();
        }

        async void OnFileLoaded()
        {
            if (closing || player == null) return;
            // read the new file's chapters and tracks now; their change notices may still be on the way
            player.Refresh();
            ResetTimelineForPath(player.State.Duration);
            queue.SetCurrent(player.State.Path, player.State.Duration);
            if (editMode) _ = LoadKeyframesAsync(player.State.Path);
            autoSkip.Arm(player.State.Path);
            ApplyTrackPreference();
            var subs = pendingSubs;
            pendingSubs = new List<string>();
            if (subs.Count > 0) AddSubtitles(subs);        // dropped subtitles win over the preference
            OnState();
            if (bars != null && bars.On)
            {
                // video size arrives just after file-loaded; give it a moment
                await Task.Delay(400);
                if (closing || player == null) return;
                string msg = await bars.ApplyForCurrentAsync(video.Width, video.Height);
                if (msg != null) ShowToast(msg);
            }
        }

        void OnMediaButton(SmtcButton b)
        {
            if (player == null) return;
            switch (b)
            {
                case SmtcButton.Play: player.Set("pause", "no"); break;
                case SmtcButton.Pause: case SmtcButton.Stop: player.Set("pause", "yes"); break;
                case SmtcButton.Next: Step(+1); break;
                case SmtcButton.Previous:
                    if (player.State.Position > 5) player.Command("seek", "0", "absolute");
                    else Step(-1);
                    break;
            }
        }

        void OnEndOfFile()
        {
            if (closing || player == null || !st.AutoPlayNext) return;
            string cur = player.State.Path;
            if (string.IsNullOrEmpty(cur)) return;
            queue.SetCurrent(cur, player.State.Duration);
            var next = queue.Next(cur);
            if (next == null) return;
            Open(next.Path);
            ShowToast("Playing next: " + next.Title);
        }

        void Step(int dir)
        {
            string cur = player.State.Path;
            queue.SetCurrent(cur, player.State.Duration);
            var target = dir > 0 ? queue.Next(cur) : queue.Previous(cur);
            string next = target?.Path ?? FolderList.Neighbour(cur, dir);
            if (next != null) Open(next);
            else ShowToast(dir > 0 ? "This is the last video in the queue" : "This is the first video in the queue");
        }

        // ---------------------------------------------------------------- opening files
        public void Open(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (player == null) { pendingFile = path; return; }
            if (FolderList.IsSubtitle(path)) { AddSubtitles(new[] { path }); return; }
            EndBoost();
            autoSkip.Disarm();
            skipToast.Dismiss();
            // per-video tweaks start fresh, track picks included
            player.Set("aid", "auto");
            player.Set("sid", "auto");
            player.Set("audio-delay", "0");
            player.Set("sub-delay", "0");
            player.Set("video-rotate", "0");
            player.Load(path);
            player.Set("pause", "no");
        }

        // a drop or a pick of several files: the video first, its subtitles once it has loaded
        public void OpenFiles(IList<string> files)
        {
            var vids = files.Where(FolderList.IsVideo).ToList();
            var vid = vids.FirstOrDefault() ?? files.FirstOrDefault(f => !FolderList.IsSubtitle(f));
            var subs = files.Where(FolderList.IsSubtitle).ToList();
            if (vids.Count > 1) queue.Enqueue(vids);
            if (vid != null) { pendingSubs = subs; Open(vid); }
            else if (subs.Count > 0) AddSubtitles(subs);
        }

        void AddSubtitles(IList<string> files)
        {
            if (player == null || !player.State.HasFile) { ShowToast("Open a video first"); return; }
            for (int i = 0; i < files.Count; i++) player.Command("sub-add", files[i], i == files.Count - 1 ? "select" : "auto");
            player.Set("sub-visibility", "yes");
            ShowToast("Subtitles added");
        }

        void OpenPicker()
        {
            using (var d = new OpenFileDialog
            {
                Title = "Open a video",
                Filter = "Videos|" + string.Join(";", FolderList.VideoExts.Select(x => "*" + x)) + "|All files|*.*",
            })
                if (WithDialog(() => d.ShowDialog(this)) == DialogResult.OK) Open(d.FileName);
        }

        void PickSubtitle()
        {
            using (var d = new OpenFileDialog { Title = "Load subtitles", Filter = "Subtitles|*.srt;*.ass;*.ssa;*.vtt;*.sub|All files|*.*", Multiselect = true })
            {
                try { var p = player?.State.Path; if (p != null) d.InitialDirectory = Path.GetDirectoryName(p); } catch { }
                if (WithDialog(() => d.ShowDialog(this)) == DialogResult.OK) AddSubtitles(d.FileNames);
            }
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) OpenFiles(files);
        }

        // ---------------------------------------------------------------- playback actions
        void TogglePause()
        {
            if (player == null) return;
            if (!player.State.HasFile) { OpenPicker(); return; }
            if (player.State.Eof) { player.Command("seek", "0", "absolute"); player.Set("pause", "no"); return; }
            player.Command("cycle", "pause");
        }

        void SeekBy(int seconds)
        {
            if (player?.State.HasFile != true) return;
            player.Command("seek", seconds.ToString(CultureInfo.InvariantCulture), "relative+exact");
        }

        void Jump(int dir)
        {
            if (player?.State.HasFile != true) return;
            ShowToast(Navigation.Jump(player, dir, st.SkipSeconds));
        }

        void FrameStep(int dir)
        {
            if (player?.State.HasFile != true) return;
            player.Command(dir > 0 ? "frame-step" : "frame-back-step");
        }

        // ---------------------------------------------------------------- volume: keys and the wheel, shown by the small HUD
        double CurrentVolume => double.TryParse(player.Get("volume"), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : player.State.Volume;
        bool CurrentMute => player.Get("mute") is string m ? m == "yes" : player.State.Muted;

        void ShowVolume(double volume, bool muted)
        {
            if (closing || !IsHandleCreated || !Visible || setupShowing || WindowState == FormWindowState.Minimized) return;
            volumeHud.Pop(this, RectangleToScreen(ClientRectangle), volume, muted);
        }

        void NudgeVolume(int by)
        {
            if (player == null) return;
            int target = VolumeWheel.Level(CurrentVolume, 1, by);
            player.Command("add", "volume", by.ToString(CultureInfo.InvariantCulture));
            ShowVolume(target, CurrentMute);
        }

        void ToggleMute()
        {
            if (player == null) return;
            bool muted = !CurrentMute;
            player.Set("mute", muted ? "yes" : "no");
            ShowVolume(CurrentVolume, muted);
        }

        void WheelVolume(int delta)
        {
            if (player == null || setupShowing || modal) return;
            int notches = wheel.Notches(delta);
            if (notches == 0) return;
            int target = VolumeWheel.Level(CurrentVolume, notches, st.ScrollStep);
            bool muted = CurrentMute;
            player.Set("volume", target.ToString(CultureInfo.InvariantCulture));
            if (muted && notches > 0) { player.Set("mute", "no"); muted = false; }
            ShowVolume(target, muted);
        }

        // the wheel over the video (the bars and popups are windows of their own and scroll themselves)
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var menu = PopupMenu.CurrentAny;
            if (menu != null && menu.Bounds.Contains(PointToScreen(e.Location))) { menu.Wheel(e.Delta); return; }
            if (ClientRectangle.Contains(e.Location)) WheelVolume(e.Delta);
        }

        // ---------------------------------------------------------------- intro and outro
        List<SkipSegment> Segments()
        {
            if (player == null) return new List<SkipSegment>();
            var ps = player.State;
            lock (ps) return ChapterSkip.Detect(ps.Chapters.ToList(), ps.ChapterTitles.ToList(), ps.Duration);
        }

        void SkipPast(SkipSegment segment)
        {
            double target = segment.End;
            if (player.State.Duration > 0) target = Math.Min(target, player.State.Duration - 0.5);
            player.Command("seek", target.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
        }

        // the Skip intro key and button: out of the intro or outro when inside one, else the next chapter or the set seconds
        void SkipIntro()
        {
            if (player?.State.HasFile != true) return;
            var inside = ChapterSkip.At(Segments(), player.State.Position);
            if (inside == null) { Jump(+1); return; }
            SkipPast(inside);
            ShowToast(inside.Kind == SkipKind.Intro ? "Skipped intro" : "Skipped outro");
        }

        void CheckAutoSkip()
        {
            if (player == null || !(st.AutoSkipIntro || st.AutoSkipOutro) || bar.Dragging) return;
            var ps = player.State;
            string path; double position; bool playing;
            lock (ps) { path = ps.Path; position = ps.Position; playing = ps.Playing; }
            var segment = autoSkip.Check(path, position, playing, Segments(), st.AutoSkipIntro, st.AutoSkipOutro);
            if (segment == null) return;
            SkipPast(segment);
            if (closing || !IsHandleCreated || !Visible) return;
            toast.Dismiss();
            string back = position.ToString("0.###", CultureInfo.InvariantCulture);
            // above where the bottom bar comes up, so moving the mouse to Undo never covers it
            skipToast.Pop(this, ToastArea(true), segment.Kind == SkipKind.Intro ? "Skipped intro" : "Skipped outro", "Undo",
                () => { if (player?.State.Path == path) player.Command("seek", back, "absolute+exact"); });
        }

        // ---------------------------------------------------------------- preferred tracks
        string TrackPrefs => TrackPicker.ModeName(st.Watch) + "|" + st.AudioLang + "|" + st.SubLang;

        // on every new video (and when the preference changes); picking a track in a popup afterwards stays
        void ApplyTrackPreference()
        {
            if (player == null) return;
            var ps = player.State;
            List<MediaTrack> tracks;
            lock (ps) tracks = ps.Tracks.ToList();
            var pick = TrackPicker.Pick(st.Watch, st.AudioLang, st.SubLang, tracks);
            if (pick.Audio != null) player.Set("aid", pick.Audio.Id.ToString(CultureInfo.InvariantCulture));
            if (pick.SetSubs)
            {
                player.Set("sid", pick.Subs == null ? "no" : pick.Subs.Id.ToString(CultureInfo.InvariantCulture));
                if (pick.Subs != null) player.Set("sub-visibility", "yes");
            }
            if (pick.Note != null) ShowToast(pick.Note);
        }

        void SetAnime4K(Anime4KMode m)
        {
            st.Anime4K = m;
            SaveSoon();
            if (anime == null) { bar.Anime4K = m; bar.Invalidate(); return; }
            if (m != Anime4KMode.Off && PlayerFactory == null && !tools.ShadersReady) { ShowToast("Anime4K shaders are missing, restart Blend to get them"); return; }
            anime.SetMode(m);
        }

        void ToggleBlackBars() { if (bars != null) SetBlackBars(!bars.On); }

        async void SetBlackBars(bool on)
        {
            if (bars == null) return;
            st.BlackBars = on;
            SaveSoon();
            if (on && tools.FindFfmpeg() == null) ShowToast("Getting ffmpeg for black-bar detection");
            string msg = await bars.SetAsync(on, video.Width, video.Height);
            if (msg != null) ShowToast(msg);
        }

        bool copying;
        async void CopyFrame(bool withSubs)
        {
            if (player == null || !player.State.HasFile || copying) { if (player?.State.HasFile != true) ShowToast("Open a video first"); return; }
            copying = true;
            try
            {
                bool up = anime != null && anime.Active;
                var p = player;
                using (var bmp = await Task.Run(() => FrameCopy.Capture(p, withSubs, up)))
                {
                    if (closing) return;
                    if (bmp != null && ClipboardSink(bmp))
                        ShowToast(withSubs ? "Frame copied with subtitles" : up ? "Upscaled frame copied" : "Frame copied");
                    else ShowToast("Couldn't copy this frame");
                }
            }
            catch (Exception ex) { Log.Crash(ex); ShowToast("Couldn't copy this frame"); }
            finally { copying = false; }
        }

        void StartBoost()
        {
            if (boost.Begin(player)) ShowToast("2x speed");
        }

        void EndBoost() => boost.End();

        // ---------------------------------------------------------------- wiring
        void WireBar()
        {
            bar.PlayPause += TogglePause;
            bar.SkipIntro += SkipIntro;
            bar.MuteToggle += () => player?.Set("mute", bar.Muted ? "no" : "yes");
            bar.VolumeChange += v => { player?.Set("volume", v.ToString(CultureInfo.InvariantCulture)); if (bar.Muted && v > 0) player?.Set("mute", "no"); };
            bar.Seek += f => { if (player != null && player.State.Duration > 0) player.Command("seek", (f * 100).ToString("0.###", CultureInfo.InvariantCulture), "absolute-percent+keyframes"); };
            bar.OpenFile += OpenPicker;
            bar.Anime4KMenu += a => OpenMenu("anime4k", a, go => Anime4KPage(go, null), 160);
            bar.CompareDown += () => anime?.BeginCompare();
            bar.CompareUp += () => anime?.EndCompare();
            bar.BlackBarsToggle += ToggleBlackBars;
            bar.EditorMenu += OpenEditorPopup;
            bar.QueueMenu += OpenQueuePopup;
            bar.TrimIn += sec => TrimHandle(true, sec);
            bar.TrimOut += sec => TrimHandle(false, sec);
            bar.CopyFrame += () => CopyFrame(false);
            bar.CopyMenu += a => OpenMenu("copy", a, go => CopyPage(), 200);
            bar.AudioMenu += a => OpenMenu("audio", a, go => AudioPage(go, null), 280);
            bar.SubsMenu += a => OpenMenu("subs", a, go => SubsPage(go, null), 290);
            bar.SpeedMenu += a => OpenMenu("speed", a, go => SpeedPage(go, null), 160);
            bar.MoreMenu += a => OpenMenu("more", a, go => MorePage(go), 290);
            bar.FullscreenToggle += ToggleFullscreen;
            bar.Pressed += key => PopupMenu.CloseUnless(bar, key);
        }

        void WireTop()
        {
            top.PinToggle += () => { if (PopupMenu.ShouldSwallowTrigger(top, "pin")) return; SetPin(!st.KeepOnTop, !st.KeepOnTop); };
            top.PinMenu += OpenPinMenu;
            top.OpenSettings += ShowSettings;
            top.Minimize += () => WindowState = FormWindowState.Minimized;
            top.MaximizeToggle += ToggleMaximize;
            top.CloseWindow += Close;
            top.SizeMove += hit => { if (!fullscreen) { top.Calm(); Native.StartSizeMove(Handle, hit); } };
            top.Pressed += key => PopupMenu.CloseUnless(top, key);
        }

        void WireVideo()
        {
            gestures.HoldEnabled = st.Hold2x;
            gestures.DragSlack = SystemInformation.DragSize;
            gestures.CanDrag = () => miniMode && !fullscreen;
            gestures.Click = TogglePause;
            gestures.DoubleClick = ToggleFullscreen;
            gestures.BoostStart = StartBoost;
            gestures.BoostEnd = EndBoost;
            gestures.Drag = () => Native.StartSizeMove(Handle, Native.HTCAPTION);
            video.TopGrip = p => !fullscreen && !Native.IsZoomed(Handle) && p.Y < S(6);
            video.MouseDown += (o, e) => VideoDown(e.Button, e.Location, e.Clicks);
            video.MouseMove += (o, e) => gestures.Move(Now, e.Location);
            video.MouseUp += (o, e) => VideoUp(e.Button);
            // capture taken away mid-press (a dialog, another window): never stay stuck at 2x
            video.MouseCaptureChanged += (o, e) => { if (!closing && IsHandleCreated) BeginInvoke((Action)(() => { if (!video.Capture) gestures.Cancel(); })); };
        }

        void VideoDown(MouseButtons button, Point p, int clicks)
        {
            if (setupShowing) return;
            if (PopupMenu.IsOpen || PopupMenu.JustClosed())
            {
                // that click was to dismiss the popup, nothing more
                PopupMenu.CloseCurrent();
                swallowPress = true;
                return;
            }
            swallowPress = false;
            if (button == MouseButtons.Left) gestures.LeftDown(Now, p, clicks);
            else if (button == MouseButtons.XButton1 || button == MouseButtons.XButton2) gestures.SideDown();
        }

        void VideoUp(MouseButtons button)
        {
            if (swallowPress) { swallowPress = false; return; }
            if (button == MouseButtons.Left) gestures.LeftUp(Now);
            else if (button == MouseButtons.XButton1 || button == MouseButtons.XButton2) gestures.SideUp();
        }

        // ---------------------------------------------------------------- edit mode, crop, queue & export
        void ResetTimelineForPath(double duration)
        {
            probeCts?.Cancel();
            thumbCts?.Cancel();
            CloseCropMode();
            editCrop = null;
            bar.HasEditCrop = false;
            bar.Keyframes = new double[0];
            timeline.Reset(duration);
            prevEditPos = 0;
        }

        async Task LoadKeyframesAsync(string path)
        {
            if (string.IsNullOrEmpty(path) || prober == null || PlayerFactory != null) return;
            probeCts?.Cancel();
            probeCts?.Dispose();
            probeCts = new CancellationTokenSource();
            var ct = probeCts.Token;
            try
            {
                var kf = await prober.ProbeKeyframesAsync(path, ct);
                if (!closing && !ct.IsCancellationRequested && player?.State.Path == path)
                {
                    bar.Keyframes = kf;
                    bar.Invalidate();
                }
            }
            catch { }
        }

        void EnsureTimelineInitialized()
        {
            if (player == null) return;
            if (!timeline.HasContent && player.State.Duration > 0) timeline.Reset(player.State.Duration);
        }

        void SetEditMode(bool on)
        {
            if (editMode == on) return;
            editMode = on;
            bar.EditMode = editMode;
            if (editMode)
            {
                EnsureTimelineInitialized();
                _ = LoadKeyframesAsync(player.State.Path);
            }
            else CloseCropMode();
            LayoutOverlays();
            bar.Invalidate();
        }

        void ToggleEditMode()
        {
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            SetEditMode(!editMode);
        }

        void OpenEditorPopup(Rectangle anchor)
        {
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            if (PopupMenu.ShouldSwallowTrigger(bar, "edit")) return;
            if (!editMode) SetEditMode(true);
            else EnsureTimelineInitialized();

            var pop = new EditorPopup(s, timeline, () => player?.State.Duration ?? 0, () => st.SnapKeyframes, () => cropMode || editCrop.HasValue);
            pop.MarkIn += MarkIn;
            pop.MarkOut += MarkOut;
            pop.SplitSegment += SplitAtPlayhead;
            pop.ToggleKeepCurrent += ToggleKeepSegment;
            pop.DeleteCurrent += DeleteSelectedPart;
            pop.CropToggle += ToggleCropMode;
            pop.SnapToggle += ToggleSnapKeyframes;
            pop.ResetAll += ResetEdits;
            pop.ExitEditor += () => SetEditMode(false);
            pop.OpenExport += () => BeginInvoke((Action)OpenExport);
            pop.SelectPart += idx =>
            {
                timeline.SelectIndex(idx);
                if (timeline.Current != null && player != null)
                    player.Command("seek", timeline.Current.Start.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
                bar.Invalidate();
            };
            pop.TimelineChanged += () => bar.Invalidate();
            pop.OpenAt(bar, anchor, "edit");
        }

        void OpenQueuePopup(Rectangle anchor)
        {
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            if (PopupMenu.ShouldSwallowTrigger(bar, "queue")) return;
            queue.SetCurrent(player.State.Path, player.State.Duration);

            QueuePopup pop = null;
            pop = new QueuePopup(s, queue, () => st.AutoPlayNext, () => { st.AutoPlayNext = !st.AutoPlayNext; SaveSoon(); });
            pop.PlayVideo += path => Open(path);
            pop.RemoveVideo += path => { queue.Remove(path); };
            pop.FormClosed += (o, e) => thumbCts?.Cancel();
            pop.OpenAt(bar, anchor, "queue");

            if (PlayerFactory == null && thumbCache != null) _ = FillQueueThumbsAsync(pop);
        }

        async Task FillQueueThumbsAsync(QueuePopup pop)
        {
            thumbCts?.Cancel();
            thumbCts?.Dispose();
            thumbCts = new CancellationTokenSource();
            var ct = thumbCts.Token;
            var snapshot = queue.Items.ToList();
            foreach (var it in snapshot)
            {
                if (ct.IsCancellationRequested || closing || pop.IsClosingOrDisposed) return;
                if (it.Thumbnail != null && it.Duration > 0) continue;
                try
                {
                    var res = await thumbCache.EnsureAsync(it.Path, it.Duration, ct);
                    if (ct.IsCancellationRequested || closing || pop.IsClosingOrDisposed) return;
                    if (res.Thumb != null || res.Duration > 0)
                    {
                        queue.UpdateMetadata(it.Path, res.Duration, res.Thumb);
                        pop.RefreshView();
                    }
                }
                catch { }
            }
        }

        RectangleF CurrentVideoDisplayRect()
        {
            var host = video.Size;
            int vw = player?.State.VideoW ?? 0, vh = player?.State.VideoH ?? 0;
            if (player != null && int.TryParse(player.Get("osd-dimensions/w"), out int ow) && ow > 0 &&
                int.TryParse(player.Get("osd-dimensions/h"), out int oh) && oh > 0)
            {
                int.TryParse(player.Get("osd-dimensions/ml"), out int ml);
                int.TryParse(player.Get("osd-dimensions/mt"), out int mt);
                int.TryParse(player.Get("osd-dimensions/mr"), out int mr);
                int.TryParse(player.Get("osd-dimensions/mb"), out int mb);
                float sx = host.Width / (float)ow, sy = host.Height / (float)oh;
                return new RectangleF(ml * sx, mt * sy, (ow - ml - mr) * sx, (oh - mt - mb) * sy);
            }
            return EditCrop.FitRect(host, vw, vh);
        }

        void ConfigureCropOverlay()
        {
            if (cropOverlay == null || player == null) return;
            int vw = Math.Max(2, player.State.VideoW), vh = Math.Max(2, player.State.VideoH);
            var screenClient = video.RectangleToScreen(video.ClientRectangle);
            cropOverlay.Configure(screenClient, CurrentVideoDisplayRect(), vw, vh, editCrop ?? bars?.Current);
        }

        void RaiseBarsAboveCrop()
        {
            if (topWin.IsHandleCreated && topWin.Visible) Native.SetWindowPos(topWin.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
            if (barWin.IsHandleCreated && barWin.Visible) Native.SetWindowPos(barWin.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
        }

        void ToggleCropMode()
        {
            if (player?.State.HasFile != true) return;
            if (cropMode) { CloseCropMode(); return; }
            if (!editMode) SetEditMode(true);
            PopupMenu.CloseCurrent();
            cropMode = true;
            bar.CropMode = true;
            // Temporarily clear live mpv crop so user sees the full frame behind the darkened mask
            if (bars != null && bars.On) player.Set("video-crop", "");

            if (cropOverlay == null)
            {
                cropOverlay = new CropOverlay(s);
                cropOverlay.CropChanged += r =>
                {
                    editCrop = EditCrop.IsFullFrame(r, Math.Max(2, player?.State.VideoW ?? 0), Math.Max(2, player?.State.VideoH ?? 0)) ? (CropRect?)null : r;
                    bar.HasEditCrop = editCrop.HasValue;
                    bar.Invalidate();
                };
                cropOverlay.MatchBlackBars += async () =>
                {
                    if (bars == null || player == null) return;
                    var det = await bars.DetectForFileAsync(player.State.Path, player.State.Duration, player.State.VideoW, player.State.VideoH);
                    if (det.HasValue && cropOverlay != null && !cropOverlay.IsDisposed) cropOverlay.SetCrop(det.Value);
                    else ShowToast("No black bars found");
                };
                cropOverlay.ResetCrop += () =>
                {
                    if (player == null) return;
                    editCrop = null;
                    bar.HasEditCrop = false;
                    cropOverlay.SetCrop(new CropRect(Math.Max(2, player.State.VideoW), Math.Max(2, player.State.VideoH), 0, 0));
                    bar.Invalidate();
                };
                cropOverlay.CloseCrop += CloseCropMode;
            }
            ConfigureCropOverlay();
            cropOverlay.ShowOverlay(this);
            RaiseBarsAboveCrop();
            bar.Invalidate();
        }

        void CloseCropMode()
        {
            if (!cropMode) return;
            cropMode = false;
            bar.CropMode = false;
            cropOverlay?.HideOverlay();
            if (bars != null && bars.On && bars.Current.HasValue && player != null)
                player.Set("video-crop", bars.Current.Value.ToMpv());
            bar.Invalidate();
        }

        void MarkIn()
        {
            if (player?.State.HasFile != true) return;
            if (!editMode) SetEditMode(true);
            EnsureTimelineInitialized();
            if (timeline.SetIn(player.State.Position, bar.Keyframes, st.SnapKeyframes))
            {
                ShowToast("Start " + BottomBar.Time(timeline.Current.Start));
                bar.Invalidate();
            }
        }

        void MarkOut()
        {
            if (player?.State.HasFile != true) return;
            if (!editMode) SetEditMode(true);
            EnsureTimelineInitialized();
            if (timeline.SetOut(player.State.Position, bar.Keyframes, st.SnapKeyframes))
            {
                ShowToast("End " + BottomBar.Time(timeline.Current.End));
                bar.Invalidate();
            }
        }

        void SplitAtPlayhead()
        {
            if (player?.State.HasFile != true) return;
            if (!editMode) SetEditMode(true);
            EnsureTimelineInitialized();
            if (timeline.SplitAt(player.State.Position))
            {
                ShowToast("Split at " + BottomBar.Time(player.State.Position));
                bar.Invalidate();
            }
            else ShowToast("Move playhead inside a part to split");
        }

        void ToggleKeepSegment()
        {
            if (timeline.ToggleKeep())
            {
                ShowToast(timeline.Current.Keep ? "Keeping part" : "Cutting part");
                bar.Invalidate();
            }
        }

        void DeleteSelectedPart()
        {
            if (timeline.RemoveSegment())
            {
                ShowToast("Part deleted");
                bar.Invalidate();
            }
            else ShowToast(timeline.Segments.Count <= 1 ? "Split first to delete a part" : "Keep at least one part");
        }

        void ToggleSnapKeyframes()
        {
            st.SnapKeyframes = !st.SnapKeyframes;
            bar.SnapKeyframes = st.SnapKeyframes;
            SaveSoon();
            bar.Invalidate();
            ShowToast(st.SnapKeyframes ? "Snap to keyframes on" : "Free cut timing");
        }

        void ResetEdits()
        {
            timeline.Reset(player?.State.Duration ?? timeline.TotalDuration);
            editCrop = null;
            bar.HasEditCrop = false;
            bar.Invalidate();
            ShowToast("Cuts cleared");
        }

        void TrimHandle(bool isIn, double sec)
        {
            EnsureTimelineInitialized();
            bool ok = isIn
                ? timeline.SetIn(sec, bar.Keyframes, st.SnapKeyframes)
                : timeline.SetOut(sec, bar.Keyframes, st.SnapKeyframes);
            if (!ok || timeline.Current == null || player == null) return;
            double preview = isIn ? timeline.Current.Start : timeline.Current.End;
            player.Command("seek", preview.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
        }

        async void OpenExport()
        {
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            EnsureTimelineInitialized();
            if (timeline.KeptCount == 0) { ShowToast("Keep at least one part to export"); return; }
            CloseCropMode();
            var ps = player.State;
            string path = ps.Path;
            int vw = ps.VideoW, vh = ps.VideoH;
            double dur = ps.Duration;
            bool hasAudio = ps.Tracks.Count == 0 || ps.Tracks.Any(t => t.Type == "audio");

            MediaInfo info = prober?.TryCachedInfo(path);
            if (info == null)
            {
                info = new MediaInfo { Path = path, Duration = dur, Width = vw, Height = vh, HasVideo = true, HasAudio = hasAudio };
                if (PlayerFactory == null && prober != null)
                {
                    try
                    {
                        var probed = await prober.ProbeInfoAsync(path, CancellationToken.None);
                        if (probed.Duration > 0 || probed.Width > 0) info = probed;
                    }
                    catch { }
                }
            }
            if (closing || player == null) return;
            var kf = prober?.TryCachedKeyframes(path) ?? bar.Keyframes;

            using (var f = new EditExportForm(
                s, st, path, timeline, info, kf, bars?.Current, Rotation,
                () => tools.EnsureFfmpegAsync(p => { }, CancellationToken.None),
                (p, d) => bars != null ? bars.DetectForFileAsync(p, d, info.Width > 0 ? info.Width : vw, info.Height > 0 ? info.Height : vh) : Task.FromResult<CropRect?>(null),
                ClipboardFileSink, editCrop))
            {
                if (miniMode) f.StartPosition = FormStartPosition.CenterScreen;
                f.TopMost = TopMost;
                WithDialog(() => f.ShowDialog(this));
            }
        }

        // the video area on screen, less the room the bottom bar takes when asked
        Rectangle ToastArea(bool aboveBar)
        {
            var r = RectangleToScreen(ClientRectangle);
            if (aboveBar && !setupShowing)
            {
                OverlayLayout(r, s, out _, out var b);
                r.Height = Math.Max(S(60), b.Top - r.Top + S(14));
            }
            return r;
        }

        public void ShowToast(string msg)
        {
            if (closing || !IsHandleCreated || !Visible) return;
            var r = ToastArea(barWin.Wanted);
            // stack above a waiting "Undo" rather than on it
            if (skipToast.Visible) r.Height = Math.Max(S(60), ToastArea(true).Height - S(46));
            toast.Pop(this, r, msg);
        }

        // ---------------------------------------------------------------- keys (only while Blend is focused)
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (HandleKey(keyData)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public bool HandleKey(Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (cropMode) { CloseCropMode(); return true; }
                if (fullscreen) { ToggleFullscreen(); return true; }
                return false;
            }
            if (editMode && (keyData == Keys.Delete || keyData == Keys.Back) && player != null && !setupShowing && !PopupMenu.IsOpen)
            {
                DeleteSelectedPart();
                return true;
            }
            string action = st.Shortcuts.Find(keyData);
            if (action == null) return false;
            if (action == "fullscreen") { ToggleFullscreen(); return true; }
            if (player == null || setupShowing) return false;
            RunAction(action);
            return true;
        }

        void RunAction(string action)
        {
            switch (action)
            {
                case "play": TogglePause(); break;
                case "skipintro": SkipIntro(); break;
                case "back": SeekBy(-5); break;
                case "forward": SeekBy(5); break;
                case "back30": SeekBy(-30); break;
                case "forward30": SeekBy(30); break;
                case "nextchapter": Jump(+1); break;
                case "prevchapter": Jump(-1); break;
                case "framenext": FrameStep(+1); break;
                case "frameprev": FrameStep(-1); break;
                case "volup": NudgeVolume(5); break;
                case "voldown": NudgeVolume(-5); break;
                case "mute": ToggleMute(); break;
                case "nextvideo": if (player.State.HasFile) Step(+1); break;
                case "prevvideo": if (player.State.HasFile) Step(-1); break;
                case "blackbars": ToggleBlackBars(); break;
                case "edit": ToggleEditMode(); break;
                case "markin": MarkIn(); break;
                case "markout": MarkOut(); break;
                case "split": SplitAtPlayhead(); break;
                case "export": OpenExport(); break;
                case "copy": CopyFrame(false); break;
                case "copysubs": CopyFrame(true); break;
                case "open": OpenPicker(); break;
            }
        }

        // ---------------------------------------------------------------- the heartbeat: gestures, bars, cursor
        void Tick()
        {
            if (closing) return;
            long now = Now;
            gestures.Tick(now);
            video.PassThrough();
            UpdateBars(now);
            if (saveDue >= 0 && now >= saveDue) { saveDue = -1; st.Save(); }
        }

        void SaveSoon() => saveDue = Now + 600;

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            gestures.Cancel();
            anime?.EndCompare();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            gestures.Cancel();
            EndBoost();
            closing = true;
            ticker.Stop();
            setupCts?.Cancel();
            probeCts?.Cancel();
            thumbCts?.Cancel();
            CloseCropMode();
            PopupMenu.CloseCurrent();
            toast.Dismiss(); skipToast.Dismiss(); volumeHud.Dismiss();
            try
            {
                SaveWindow();
                if (player != null) { st.Volume = (int)Math.Round(player.State.Volume); st.Muted = player.State.Muted; }
                if (anime != null) st.Anime4K = anime.Mode;
                st.Save();
            }
            catch (Exception ex) { Log.Crash(ex); }
            topWin.SetShown(this, false, true);
            barWin.SetShown(this, false, true);
            KeepAwake.Set(false);
            Log.Safe(() => smtc?.Dispose());
            Log.Safe(() => player?.Dispose());
            player = null;
            Native.RemoveProp(Handle, Native.MainProp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { setupAnim.Dispose(); ticker.Dispose(); toast.Dispose(); skipToast.Dispose(); volumeHud.Dispose(); topWin.Dispose(); barWin.Dispose(); cropOverlay?.Dispose(); }
            base.Dispose(disposing);
        }

        // what the window tests look at
        public BottomBar BarForTest => bar;
        public TopBar TopForTest => top;
        public VideoHost VideoForTest => video;
        public OverlayWindow BarWindowForTest => barWin;
        public OverlayWindow TopWindowForTest => topWin;
        public bool FullscreenForTest => fullscreen;
        public bool MiniForTest => miniMode;
        public void VideoDownForTest(MouseButtons b, int clicks) => VideoDown(b, new Point(10, 80), clicks);
        public void VideoUpForTest(MouseButtons b) => VideoUp(b);
        public void ToggleFullscreenForTest() => ToggleFullscreen();
        public void ToggleMaximizeForTest() => ToggleMaximize();
        public void SetPinForTest(bool pinned, bool mini) => SetPin(pinned, mini);
        public void ApplySettingsForTest() => ApplySettings();
        public Toast SkipToastForTest => skipToast;
        public VolumeHud VolumeHudForTest => volumeHud;
        public void WheelForTest(int delta) => OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, ClientSize.Width / 2, ClientSize.Height / 2, delta));
    }
}
