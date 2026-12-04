using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Blend's window. Step 1-3 chrome: a dark-titled window, the video, and the control bar under it
    // (Step 4 turns these into the auto-hiding top bar and floating bottom bar).
    sealed class MainForm : Form
    {
        readonly Settings st;
        readonly float s;
        readonly VideoHost video = new VideoHost { Dock = DockStyle.Fill };
        readonly BottomBar bar;
        readonly SetupView setup;
        readonly Toast toast;
        readonly ToolInstaller tools = new ToolInstaller(Paths.Tools);
        readonly System.Windows.Forms.Timer setupAnim = new System.Windows.Forms.Timer { Interval = 30 };
        CancellationTokenSource setupCts;
        IPlayer player;
        Anime4KController anime;
        BlackBars bars;
        Smtc smtc;
        string pendingFile;
        bool closing;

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
            MinimumSize = new Size((int)(560 * s), (int)(360 * s));
            Icon = Logo.MakeIcon(32) ?? Icon;
            bar = new BottomBar(s) { Dock = DockStyle.Bottom, Volume = st.Volume, Muted = st.Muted, Anime4K = st.Anime4K, BlackBars = st.BlackBars };
            setup = new SetupView(s) { Dock = DockStyle.Fill, Visible = false };
            toast = new Toast(s);
            Controls.Add(video);
            Controls.Add(setup);
            Controls.Add(bar);
            PlaceWindow();
            WireBar();
            video.VideoMouseDown += b => BeginInvoke((Action)(() => { if (!closing) { Activate(); bar.Focus(); } }));
            setup.Retry += () => StartAsync();
            setupAnim.Tick += (o, e) => setup.Invalidate();
        }

        void PlaceWindow()
        {
            var r = st.Window;
            bool max = r.Width < 0 || r.Height < 0;
            r = new Rectangle(r.X, r.Y, Math.Abs(r.Width), Math.Abs(r.Height));
            if (r.Width >= MinimumSize.Width && r.Height >= MinimumSize.Height && Screen.AllScreens.Any(sc => sc.WorkingArea.IntersectsWith(r)))
            {
                StartPosition = FormStartPosition.Manual;
                Bounds = r;
                if (max) WindowState = FormWindowState.Maximized;
            }
            else
            {
                StartPosition = FormStartPosition.CenterScreen;
                Size = new Size((int)(1100 * s), (int)(680 * s));
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyTitleBar(Handle);
            Native.SetProp(Handle, Native.MainProp, (IntPtr)1);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            StartAsync();
        }

        // ---------------------------------------------------------------- start: tools, then the player
        async void StartAsync()
        {
            try
            {
                if (!tools.PlayerReady)
                {
                    setup.Visible = true; setup.BringToFront(); setupAnim.Start();
                    setupCts?.Cancel();
                    setupCts = new CancellationTokenSource();
                    var ui = SynchronizationContext.Current;
                    await tools.EnsurePlayerAsync(p => ui.Post(_ => { if (!closing) setup.Show(p); }, null), setupCts.Token);
                }
                setupAnim.Stop();
                setup.Visible = false;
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

        static string Short(Exception ex)
        {
            var e = ex is AggregateException a && a.InnerException != null ? a.InnerException : ex;
            string m = e.Message ?? "error";
            return m.Length > 90 ? m.Substring(0, 90) + "..." : m;
        }

        void StartPlayer()
        {
            var mpv = MpvPlayer.Create(video.Handle, st.Volume, SynchronizationContext.Current, out string error);
            if (mpv == null)
            {
                setup.Visible = true; setup.BringToFront();
                setup.Fail("The player couldn't start: " + error + ". Blend will download it again on Retry.");
                try { if (File.Exists(Paths.LibMpv) && error != null && !error.Contains("64-bit")) File.Delete(Paths.LibMpv); } catch { }
                return;
            }
            player = mpv;
            if (st.Muted) player.Set("mute", "yes");
            anime = new Anime4KController(player, tools.ShaderDir, st.Anime4K);
            anime.Changed += () => { bar.Anime4K = anime.Mode; bar.Comparing = anime.Comparing; bar.Invalidate(); };
            anime.Apply();
            bars = new BlackBars(player, () => tools.EnsureFfmpegAsync(p => { }, CancellationToken.None));
            bars.Changed += () => { bar.BlackBars = bars.On; bar.BlackBarsBusy = bars.Busy; bar.Invalidate(); };
            if (st.BlackBars) _ = bars.SetAsync(true, video.Width, video.Height);   // remembered: applies when a file loads
            player.StateChanged += OnState;
            player.FileLoaded += OnFileLoaded;
            player.EndOfFile += () => { /* keep-open: stays on the last frame; next file comes with Step 4's playlist */ };
            smtc = Smtc.Create(Handle, SynchronizationContext.Current, OnMediaButton);
            if (pendingFile != null) { Open(pendingFile); pendingFile = null; }
        }

        // ---------------------------------------------------------------- player state -> UI
        void OnState()
        {
            if (closing || player == null) return;
            var ps = player.State;
            lock (ps)
            {
                bar.HasFile = ps.HasFile;
                bar.Paused = ps.Paused || ps.Eof;
                bar.Position = ps.Position;
                bar.Duration = ps.Duration;
                bar.Volume = ps.Volume;
                bar.Muted = ps.Muted;
                bar.Chapters = ps.Chapters.ToList();
                Text = ps.HasFile ? (ps.Title ?? Path.GetFileName(ps.Path)) + " - Blend" : "Blend";
                KeepAwake.Set(ps.Playing);
                smtc?.SetStatus(Smtc.StatusFor(ps));
                smtc?.SetTitle(ps.HasFile ? ps.Title ?? Path.GetFileNameWithoutExtension(ps.Path) : null);
            }
            bar.Invalidate();
        }

        async void OnFileLoaded()
        {
            if (bars != null && bars.On)
            {
                // video size arrives just after file-loaded; give it a moment
                await Task.Delay(400);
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
            if (FolderList.IsSubtitle(path))
            {
                if (player.State.HasFile) { player.Command("sub-add", path, "select"); ShowToast("Subtitles added"); }
                return;
            }
            player.Load(path);
            player.Set("pause", "no");
        }

        void OpenPicker()
        {
            using (var d = new OpenFileDialog
            {
                Title = "Open a video",
                Filter = "Videos|" + string.Join(";", FolderList.VideoExts.Select(x => "*" + x)) + "|All files|*.*",
            })
                if (d.ShowDialog(this) == DialogResult.OK) Open(d.FileName);
        }

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0) return;
            var vid = files.FirstOrDefault(FolderList.IsVideo) ?? files.FirstOrDefault(f => !FolderList.IsSubtitle(f));
            if (vid != null) Open(vid);
            foreach (var sub in files.Where(FolderList.IsSubtitle)) Open(sub);
        }

        // ---------------------------------------------------------------- bar actions
        void WireBar()
        {
            bar.PlayPause += TogglePause;
            bar.MuteToggle += () => player?.Set("mute", bar.Muted ? "no" : "yes");
            bar.VolumeChange += v => { player?.Set("volume", v.ToString(CultureInfo.InvariantCulture)); if (bar.Muted && v > 0) player?.Set("mute", "no"); };
            bar.Seek += f => { if (player != null && player.State.Duration > 0) player.Command("seek", (f * 100).ToString("0.###", CultureInfo.InvariantCulture), "absolute-percent+keyframes"); };
            bar.OpenFile += OpenPicker;
            bar.OpenSettings += ShowSettings;
            bar.Anime4KMenu += anchor =>
            {
                if (PopupMenu.ShouldSwallowTrigger(bar, "anime4k")) return;
                var items = Anime4K.All.Select(m => new PopupItem { Text = Anime4K.Label(m), Selected = (anime?.Mode ?? st.Anime4K) == m, Click = () => SetAnime4K(m) });
                new PopupMenu(s, items, 9, anchor.Width).OpenAt(bar, anchor, "anime4k");
            };
            bar.CompareDown += () => anime?.BeginCompare();
            bar.CompareUp += () => anime?.EndCompare();
            bar.BlackBarsToggle += ToggleBlackBars;
            bar.CopyFrame += () => CopyFrame(false);
            bar.CopyMenu += anchor =>
            {
                if (PopupMenu.ShouldSwallowTrigger(bar, "copy")) return;
                new PopupMenu(s, new[]
                {
                    new PopupItem { Text = "Copy frame", Click = () => CopyFrame(false) },
                    new PopupItem { Text = "Copy frame with subtitles", Click = () => CopyFrame(true) },
                }).OpenAt(bar, anchor, "copy");
            };
        }

        void TogglePause()
        {
            if (player == null) return;
            if (!player.State.HasFile) { OpenPicker(); return; }
            if (player.State.Eof) { player.Command("seek", "0", "absolute"); player.Set("pause", "no"); return; }
            player.Command("cycle", "pause");
        }

        void SetAnime4K(Anime4KMode m)
        {
            st.Anime4K = m;
            if (anime == null) { bar.Anime4K = m; bar.Invalidate(); return; }
            if (m != Anime4KMode.Off && !tools.ShadersReady) { ShowToast("Anime4K shaders are missing, restart Blend to get them"); return; }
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
                    if (bmp != null && FrameCopy.ToClipboard(bmp))
                        ShowToast(withSubs ? "Frame copied with subtitles" : up ? "Upscaled frame copied" : "Frame copied");
                    else ShowToast("Couldn't copy this frame");
                }
            }
            catch (Exception ex) { Log.Crash(ex); ShowToast("Couldn't copy this frame"); }
            finally { copying = false; }
        }

        void ShowSettings()
        {
            using (var f = new SettingsForm(s, FileAssoc.IsRegistered, on =>
            {
                if (on) { FileAssoc.Register(Application.ExecutablePath); FileAssoc.OpenDefaultApps(); }
                else FileAssoc.Unregister(Application.ExecutablePath);
                st.RegisteredPlayer = on;
                st.Save();
            }))
                f.ShowDialog(this);
        }

        public void ShowToast(string msg)
        {
            if (closing || !IsHandleCreated) return;
            var r = video.RectangleToScreen(video.ClientRectangle);
            if (setup.Visible) r = setup.RectangleToScreen(setup.ClientRectangle);
            toast.Pop(this, r, msg);
        }

        // ---------------------------------------------------------------- keys (the full set arrives with Step 4)
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (player != null && !setup.Visible)
            {
                switch (keyData)
                {
                    case Keys.Space: TogglePause(); return true;
                    case Keys.Control | Keys.C: CopyFrame(false); return true;
                    case Keys.Control | Keys.O: OpenPicker(); return true;
                    case Keys.Left: player.Command("seek", "-5"); return true;
                    case Keys.Right: player.Command("seek", "5"); return true;
                    case Keys.Up: player.Command("add", "volume", "5"); return true;
                    case Keys.Down: player.Command("add", "volume", "-5"); return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------------------------------------------------------------- window messages
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_COPYDATA)
            {
                string path = Native.ReadOpen(m.LParam);
                if (path != null)
                {
                    m.Result = (IntPtr)1;
                    BeginInvoke((Action)(() =>
                    {
                        if (Native.IsIconic(Handle)) Native.ShowWindow(Handle, 9);   // SW_RESTORE
                        Activate();
                        Open(path);
                    }));
                    return;
                }
            }
            else if (m.Msg == Native.WM_EXIT && Native.WM_EXIT != 0)
            {
                BeginInvoke((Action)Close);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            bars?.Refit(video.Width, video.Height);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            closing = true;
            setupCts?.Cancel();
            try
            {
                st.Window = WindowState == FormWindowState.Normal ? Bounds
                    : new Rectangle(RestoreBounds.X, RestoreBounds.Y, WindowState == FormWindowState.Maximized ? -RestoreBounds.Width : RestoreBounds.Width,
                                    WindowState == FormWindowState.Maximized ? -RestoreBounds.Height : RestoreBounds.Height);
                if (player != null) { st.Volume = (int)Math.Round(player.State.Volume); st.Muted = player.State.Muted; }
                if (anime != null) st.Anime4K = anime.Mode;
                st.Save();
            }
            catch (Exception ex) { Log.Crash(ex); }
            KeepAwake.Set(false);
            Log.Safe(() => smtc?.Dispose());
            Log.Safe(() => player?.Dispose());
            player = null;
            Native.RemoveProp(Handle, Native.MainProp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { setupAnim.Dispose(); toast.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
