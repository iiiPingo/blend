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
    // Blend's window: the video fills it, Blend's own top and bottom bars float over it and hide while you watch.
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
        readonly Toast toast;
        readonly ToolInstaller tools = new ToolInstaller(Paths.Tools);
        readonly System.Windows.Forms.Timer setupAnim = new System.Windows.Forms.Timer { Interval = 30 };
        readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 50 };
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly AutoHide autoHide = new AutoHide();
        readonly VideoGestures gestures = new VideoGestures();
        readonly SpeedBoost boost = new SpeedBoost();
        CancellationTokenSource setupCts;
        IPlayer player;
        Anime4KController anime;
        BlackBars bars;
        Smtc smtc;
        string pendingFile, shownPath;
        List<string> pendingSubs = new List<string>();
        bool closing, setupShowing, assTrack, swallowPress;
        long saveDue = -1;

        // tests: a stand-in player (no downloads, no libmpv, no media controls) and a stand-in clipboard
        public Func<IntPtr, IPlayer> PlayerFactory = null;
        public Func<Bitmap, bool> ClipboardSink = FrameCopy.ToClipboard;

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
            bar = new BottomBar(s) { Volume = st.Volume, Muted = st.Muted, Anime4K = st.Anime4K, BlackBars = st.BlackBars };
            top = new TopBar(s);
            barWin = new OverlayWindow(bar, true, 0.96);
            topWin = new OverlayWindow(top, false, 0.94);
            setup = new SetupView(s) { Dock = DockStyle.Fill, Visible = false };
            toast = new Toast(s);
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
            Languages.Apply(player, st.AudioLang, st.SubLang);
            anime = new Anime4KController(player, tools.ShaderDir, st.Anime4K);
            anime.Changed += () => { bar.Anime4K = anime.Mode; bar.Comparing = anime.Comparing; bar.Invalidate(); };
            anime.Apply();
            bars = new BlackBars(player, () => tools.EnsureFfmpegAsync(p => { }, CancellationToken.None));
            bars.Changed += () => { bar.BlackBars = bars.On; bar.BlackBarsBusy = bars.Busy; bar.Invalidate(); };
            if (st.BlackBars) _ = bars.SetAsync(true, video.Width, video.Height);   // remembered: applies when a file loads
            player.StateChanged += OnState;
            player.FileLoaded += OnFileLoaded;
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
                if (ps.Path != shownPath) { shownPath = ps.Path; EndBoost(); autoHide.Activity(Now); }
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
            }
            // switching between a plain and a styled subtitle track changes where the text may sit
            bool ass = Subtitles.AssSelected(ps);
            if (ass != assTrack) { assTrack = ass; Subtitles.Apply(player, st.Subs); }
            bar.Invalidate();
        }

        async void OnFileLoaded()
        {
            if (closing || player == null) return;
            var subs = pendingSubs;
            pendingSubs = new List<string>();
            if (subs.Count > 0) AddSubtitles(subs);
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

        void Step(int dir)
        {
            string next = FolderList.Neighbour(player.State.Path, dir);
            if (next != null) Open(next);
            else ShowToast(dir > 0 ? "This is the last video in the folder" : "This is the first video in the folder");
        }

        // ---------------------------------------------------------------- opening files
        public void Open(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (player == null) { pendingFile = path; return; }
            if (FolderList.IsSubtitle(path)) { AddSubtitles(new[] { path }); return; }
            EndBoost();
            // per-video tweaks start fresh
            player.Set("audio-delay", "0");
            player.Set("sub-delay", "0");
            player.Set("video-rotate", "0");
            player.Load(path);
            player.Set("pause", "no");
        }

        // a drop or a pick of several files: the video first, its subtitles once it has loaded
        public void OpenFiles(IList<string> files)
        {
            var vid = files.FirstOrDefault(FolderList.IsVideo) ?? files.FirstOrDefault(f => !FolderList.IsSubtitle(f));
            var subs = files.Where(FolderList.IsSubtitle).ToList();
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
            autoHide.Activity(Now);
        }

        void Jump(int dir)
        {
            if (player?.State.HasFile != true) return;
            ShowToast(Navigation.Jump(player, dir));
            autoHide.Activity(Now);
        }

        void FrameStep(int dir)
        {
            if (player?.State.HasFile != true) return;
            player.Command(dir > 0 ? "frame-step" : "frame-back-step");
        }

        void NudgeVolume(int by)
        {
            if (player == null) return;
            player.Command("add", "volume", by.ToString(CultureInfo.InvariantCulture));
            autoHide.Activity(Now);
        }

        void SetAnime4K(Anime4KMode m)
        {
            st.Anime4K = m;
            if (anime == null) { bar.Anime4K = m; bar.Invalidate(); return; }
            if (m != Anime4KMode.Off && PlayerFactory == null && !tools.ShadersReady) { ShowToast("Anime4K shaders are missing, restart Blend to get them"); return; }
            anime.SetMode(m);
        }

        async void ToggleBlackBars()
        {
            if (bars == null) return;
            bool on = !bars.On;
            st.BlackBars = on;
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
            bar.SkipIntro += () => Jump(+1);
            bar.MuteToggle += () => player?.Set("mute", bar.Muted ? "no" : "yes");
            bar.VolumeChange += v => { player?.Set("volume", v.ToString(CultureInfo.InvariantCulture)); if (bar.Muted && v > 0) player?.Set("mute", "no"); };
            bar.Seek += f => { if (player != null && player.State.Duration > 0) player.Command("seek", (f * 100).ToString("0.###", CultureInfo.InvariantCulture), "absolute-percent+keyframes"); };
            bar.OpenFile += OpenPicker;
            bar.Anime4KMenu += a => OpenMenu("anime4k", a, go => Anime4KPage(go, null), 160);
            bar.CompareDown += () => anime?.BeginCompare();
            bar.CompareUp += () => anime?.EndCompare();
            bar.BlackBarsToggle += ToggleBlackBars;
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

        public void ShowToast(string msg)
        {
            if (closing || !IsHandleCreated || !Visible) return;
            var r = RectangleToScreen(ClientRectangle);
            if (!setupShowing && barWin.Wanted) r.Height = Math.Max(S(60), barWin.Top - r.Top + S(14));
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
            switch (keyData)
            {
                case Keys.F: ToggleFullscreen(); return true;
                case Keys.Escape: if (fullscreen) { ToggleFullscreen(); return true; } return false;
            }
            if (player == null || setupShowing) return false;
            switch (keyData)
            {
                case Keys.Space: TogglePause(); return true;
                case Keys.Control | Keys.C: CopyFrame(false); return true;
                case Keys.Control | Keys.O: OpenPicker(); return true;
                case Keys.Left: SeekBy(-5); return true;
                case Keys.Right: SeekBy(5); return true;
                case Keys.Shift | Keys.Left: case Keys.J: SeekBy(-30); return true;
                case Keys.Shift | Keys.Right: case Keys.L: SeekBy(30); return true;
                case Keys.PageDown: case Keys.Tab: Jump(+1); return true;
                case Keys.PageUp: case Keys.Shift | Keys.Tab: Jump(-1); return true;
                case Keys.OemPeriod: FrameStep(+1); return true;
                case Keys.Oemcomma: FrameStep(-1); return true;
                case Keys.Up: NudgeVolume(5); return true;
                case Keys.Down: NudgeVolume(-5); return true;
                default: return false;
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
            PopupMenu.CloseCurrent();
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
            if (disposing) { setupAnim.Dispose(); ticker.Dispose(); toast.Dispose(); topWin.Dispose(); barWin.Dispose(); }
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
    }
}
