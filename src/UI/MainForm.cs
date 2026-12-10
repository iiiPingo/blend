using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
        float s;
        readonly VideoHost video = new VideoHost { Dock = DockStyle.Fill };
        readonly EmptyView emptyView;
        readonly BottomBar bar;
        readonly TopBar top;
        readonly OverlayWindow barWin, topWin;
        readonly DockBarHost dockBar;
        readonly SetupView setup;
        readonly Toast toast, skipToast;
        readonly VolumeHud volumeHud;
        readonly PlaybackGlyph playbackGlyph;
        readonly VolumeWheel wheel = new VolumeWheel(), zoomWheel = new VolumeWheel();
        readonly VideoZoom zoom = new VideoZoom();
        readonly AutoSkip autoSkip = new AutoSkip();
        readonly EditTimeline timeline = new EditTimeline();
        readonly EditHistory history;
        readonly UpNextQueue queue = new UpNextQueue { NextSeasonLookup = FolderList.NextSeasonFirst };
        readonly StreamFrames streamFrames;
        string streamFrameFor;                  // the stream a player frame was already asked for
        public int StreamFrameDelayMs = 1500;   // after playback starts: the picture is up and a resume seek has landed
        public StreamFrames StreamFramesForTest => streamFrames;
        QueuePopup queuePop;
        string appliedLook, appliedTracks;
        readonly ToolInstaller tools = new ToolInstaller(Paths.Tools);
        readonly System.Windows.Forms.Timer setupAnim = new System.Windows.Forms.Timer { Interval = 30 };
        readonly System.Windows.Forms.Timer ticker = new System.Windows.Forms.Timer { Interval = 50 };
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly AutoHide autoHide = new AutoHide();
        readonly VideoGestures gestures = new VideoGestures();
        readonly SpeedBoost boost = new SpeedBoost();
        readonly SeekScrubber scrubber = new SeekScrubber();
        readonly ResumeStore resumeStore = new ResumeStore();
        readonly RecentMediaStore recentMedia = new RecentMediaStore();
        readonly AniSkipService aniSkip;
        DiscordRpc discordRpc;
        CancellationTokenSource setupCts, probeCts, thumbCts, seekThumbCts, aniSkipCts, recentThumbCts;
        string onlineSkipsPath, aniSkipStartedPath, seekThumbsStartedPath, skipResumeOncePath, recentFrameCapturedFor;
        List<SkipSegment> onlineSkips = new List<SkipSegment>();
        IPlayer player;
        Anime4KController anime;
        Anime4KMode lastAnime4KPreset = Anime4KMode.Balanced;
        BlackBars bars;
        MediaProber prober;
        ThumbCache thumbCache;
        SeekThumbCache seekThumbs;
        CropOverlay cropOverlay;
        Smtc smtc;
        string pendingFile, shownPath, stoppedAfterPath, pendingResumePath, pendingSaveReopenPath;
        string previousPath, loadingPath;
        double pendingResumePos, previousPosition, pendingRecoveryPosition, pendingSaveReopenPos;
        bool fileLoadedForCurrent, playbackRestartedForCurrent, recoveringFromLoadError, pendingResumeFromSave, pendingSaveReopenPaused;
        List<string> pendingSubs = new List<string>();
        PartsPopup partsPop;
        AudioLanesDrawer audioDrawer;
        readonly AudioWaveformScanner waveformScanner = new AudioWaveformScanner();
        readonly EditAudioPreview editAudioPreview = new EditAudioPreview();
        readonly EditAudioStore editAudioStore = new EditAudioStore();
        readonly OriginalsVault originalsVault = new OriginalsVault();
        OriginalsVaultEntry activeOriginalEntry;
        CancellationTokenSource originalLookupCts;
        string editingOriginalReturnPath, editingOriginalEntryId;
        EditRecipe pendingOriginalRecipe;
        readonly Dictionary<string, float[]> layerWaveforms = new Dictionary<string, float[]>(StringComparer.Ordinal);
        string editAudioPath;
        Icon ownedIcon;
        bool closing, setupShowing, assTrack, swallowPress, editMode, cropMode, liveCrop;
        bool appliedSmoothMotion, lastPaused = true, markedFinishedForCurrent, stopAfterCurrent, wasEof;
        double prevEditPos;
        double? pendingSpeed;
        long saveDue = -1, lastResumeSaveMs, pendingSpeedUntilMs;

        // tests: a stand-in player (no downloads, no libmpv, no media controls) and a stand-in clipboard
        public Func<IntPtr, IPlayer> PlayerFactory = null;
        public Func<string, bool> FileExists = File.Exists;
        public UpNextQueue QueueForTest => queue;
        public RecentMediaStore RecentMediaForTest => recentMedia;
        public QueuePopup QueuePopupForTest => QueuePopupOpen ? queuePop : null;
        public Func<Bitmap, bool> ClipboardSink = FrameCopy.ToClipboard;
        public Func<string, bool> ClipboardFileSink = VideoExporter.CopyFileToClipboard;
        public Func<Point> CursorSource = () => System.Windows.Forms.Cursor.Position;      // tests move a stand-in mouse

        long Now => clock.ElapsedMilliseconds;
        int S(float v) => (int)Math.Round(v * s);

        public MainForm(Settings settings, string file)
        {
            st = settings;
            pendingFile = file;
            s = Dpi.Primary;
            Text = "Blend";
            BackColor = Theme.Bg;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            AllowDrop = true;
            MinimumSize = NormalMinimum;
            ApplyIcon();
            zoom.StepPercent = st.ZoomStep;
            history = new EditHistory(timeline);
            resumeStore.Load(Paths.Resume);
            recentMedia.Load(Paths.Recent);
            aniSkip = new AniSkipService(Paths.AniSkip);
            AniSkipService.TitleLanguage = st.AnimeTitle;
            InitAnime();
            emptyView = new EmptyView(s)
            {
                Dock = DockStyle.Fill,
                Visible = true,
                ShowStream = st.Streaming,
                ShowRecentlyPlayed = st.ShowRecentlyPlayed,
                ShowRecentlyPlayedThumbs = st.ShowRecentlyPlayedThumbs,
            };
            bar = new BottomBar(s) { Volume = st.Volume, Muted = st.Muted, Anime4K = st.Anime4K, BlackBars = st.BlackBars, Timeline = timeline, History = history };
            top = new TopBar(s);
            prober = new MediaProber(() => tools.EnsureFfprobeAsync(p => { }, CancellationToken.None));
            Motion.SmoothUi = st.SmoothUi;
            streamFrames = new StreamFrames(queue);
            thumbCache = new ThumbCache(() => tools.FindFfmpeg(), prober, ct => tools.EnsureFfmpegAsync(p => { }, ct));
            seekThumbs = new SeekThumbCache(() => tools.FindFfmpeg(), ct => tools.EnsureFfmpegAsync(p => { }, ct));
            bar.SeekThumbProvider = sec => player?.State.Path is string p ? seekThumbs.GetFrame(p, sec) : null;
            barWin = new OverlayWindow(bar, true, 1.0, slideDir: 1, slidePx: 12);
            topWin = new OverlayWindow(top, false, 1.0, slideDir: -1, slidePx: 10);
            dockBar = new DockBarHost();
            dockBar.Resize += (o, e) => LayoutDockedBar();
            setup = new SetupView(s) { Dock = DockStyle.Fill, Visible = false };
            toast = new Toast(s) { HoldSeconds = st.OsdSeconds };
            skipToast = new Toast(s, true) { HoldSeconds = st.OsdSeconds };
            streamToast = new Toast(s, true);
            volumeHud = new VolumeHud(s) { HoldSeconds = st.OsdSeconds };
            playbackGlyph = new PlaybackGlyph(s);
            Controls.Add(video);
            Controls.Add(emptyView);
            Controls.Add(setup);
            Controls.Add(dockBar);
            dockBar.SendToBack();
            emptyView.BringToFront();
            ApplyBarSettings();
            appliedLook = Look;
            PlaceWindow();
            WireBar();
            WireTop();
            WireVideo();
            WireEmpty();
            RefreshEmptyRecent();
            foreach (Control c in new Control[] { bar, dockBar, top, emptyView })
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
                    CancelAndDispose(ref setupCts);
                    setupCts = new CancellationTokenSource();
                    var ui = SynchronizationContext.Current;
                    await tools.EnsurePlayerAsync(p => ui.Post(_ => { if (!closing) setup.Show(p); }, null), setupCts.Token);
                }
                setupAnim.Stop();
                if (closing) return;
                ShowSetup(false);
                if (player == null) StartPlayer();
                AutoUpdateTaskForTest = CheckForUpdateAtStartupAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Crash(ex);
                setupAnim.Stop();
                if (!closing) setup.Fail("Couldn't download what Blend needs (" + Short(ex) + "). Check your connection and try again.");
            }
        }

        // ---------------------------------------------------------------- the opt-in daily update check
        public Func<DateTime> UtcNow = () => DateTime.UtcNow;
        public Task AutoUpdateTaskForTest;
        WhatsNewDialog whatsNew;
        ReleaseInfo foundUpdate;
        public WhatsNewDialog WhatsNewForTest => whatsNew == null || whatsNew.IsDisposed ? null : whatsNew;

        // off unless switched on in Settings; on a background task, silent when offline, never in the video's way
        async Task CheckForUpdateAtStartupAsync()
        {
            try
            {
                var now = UtcNow();
                if (closing || !AppUpdater.AutoCheckDue(st.AutoCheckUpdates, st.LastUpdateCheckUtc, now)) return;
                st.LastUpdateCheckUtc = now;
                st.Save();
                var info = await Task.Run(() => AppUpdater.FindUpdateAsync(SettingsForm.Version, CancellationToken.None));
                if (info == null || closing || IsDisposed || !st.AutoCheckUpdates) return;
                foundUpdate = info;
                ShowWhatsNew(info);
            }
            catch (Exception ex) { Log.Note("automatic update check: " + ex.Message); }
        }

        void ShowWhatsNew(ReleaseInfo info)
        {
            if (WhatsNewForTest != null) return;
            var ui = SynchronizationContext.Current;
            var dlg = new WhatsNewDialog(s, info, SettingsForm.Version, (progress, ct) =>
                AppUpdater.DownloadAndApplyAsync(info.ZipUrl, SettingsForm.Version, progress,
                    () => ui?.Send(_ => Log.Safe(StopTorrEngineForSettings), null), ct))
            {
                Quiet = true,
                TopMost = TopMost,
                StartPosition = FormStartPosition.Manual,
            };
            dlg.Updated += () => { Close(); Application.Exit(); };
            var area = WindowState == FormWindowState.Minimized || miniMode ? Screen.FromControl(this).WorkingArea : Bounds;
            var work = Screen.FromRectangle(area).WorkingArea;
            dlg.Location = new Point(
                Math.Max(work.Left, Math.Min(work.Right - dlg.Width, area.Left + (area.Width - dlg.Width) / 2)),
                Math.Max(work.Top, Math.Min(work.Bottom - dlg.Height, area.Top + (area.Height - dlg.Height) / 2)));
            dlg.FormClosed += (o, e) => { if (whatsNew == dlg) whatsNew = null; dlg.Dispose(); };
            whatsNew = dlg;
            dlg.Show(this);             // not modal: the video and the controls carry on
        }

        void ShowSetup(bool on)
        {
            setupShowing = on;
            setup.Visible = on;
            if (on) setup.BringToFront();
            SyncBarHost();
            SyncEmptyView();
        }

        void SyncEmptyView()
        {
            if (emptyView == null) return;
            bool show = !setupShowing && (player == null || !player.State.HasFile);
            if (emptyView.Visible != show)
            {
                emptyView.Visible = show;
                if (show)
                {
                    RefreshEmptyRecent();
                    emptyView.BringToFront();
                }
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
            if (st.Anime4K != Anime4KMode.Off) lastAnime4KPreset = st.Anime4K;
            anime = new Anime4KController(player, tools.ShaderDir, st.Anime4K);
            anime.Changed += () => { bar.Anime4K = anime.Mode; bar.Comparing = anime.Comparing; bar.Invalidate(); };
            anime.Apply();
            appliedSmoothMotion = st.SmoothMotion;
            appliedAudioFx = AudioFx.Signature(st);
            appliedLockVideoShape = st.LockVideoShape;
            if (st.SmoothMotion) SmoothMotion.Apply(player, true);
            if (!AudioFx.IsDefault(st)) AudioFx.Apply(player, st);
            ApplyPicture();
            bars = new BlackBars(player, () => tools.EnsureFfmpegAsync(p => { }, CancellationToken.None));
            bars.Changed += () => { bar.BlackBars = bars.On; bar.BlackBarsBusy = bars.Busy; bar.Invalidate(); SyncVideoShape(); };
            if (st.BlackBars) _ = bars.SetAsync(true, video.Width, video.Height);   // remembered: applies when a file loads
            player.StateChanged += OnState;
            player.FileLoaded += OnFileLoaded;
            player.PlaybackRestart += OnPlaybackRestart;
            player.SeekCompleted += OnSeekCompleted;
            player.EndOfFile += OnEndOfFile;
            player.FileFailed += OnFileFailed;
            queue.SetOrder(st.QueueOrder);
            queue.SetShuffle(st.QueueShuffle);
            queue.SetRepeat(st.QueueRepeat);
            ApplyRepeatLoop();
            if (PlayerFactory == null)
            {
                smtc = Smtc.Create(Handle, SynchronizationContext.Current, OnMediaButton);
                discordRpc = new DiscordRpc();
                discordRpc.SetClientId(st.DiscordClientId);
                discordRpc.SetEnabled(st.DiscordRpc);
            }
            if (pendingFile != null) { var f = pendingFile; pendingFile = null; Open(f); }
        }

        // ---------------------------------------------------------------- player state -> UI
        void OnState()
        {
            if (closing || player == null) return;
            var ps = player.State;
            lock (ps)
            {
                if (ps.Path != shownPath) { shownPath = ps.Path; EndBoost(); ResetTimelineForPath(ps.Duration); ResetAnimeForFile(); }
                else if (ps.Duration > 0 && Math.Abs(timeline.TotalDuration - ps.Duration) > 0.5 && !timeline.IsTrimmed)
                    timeline.Reset(ps.Duration);
                string name = ps.HasFile
                    ? (IsStream && !string.IsNullOrEmpty(CurrentDisplayName) ? CurrentDisplayName : (ps.Title ?? Path.GetFileName(ps.Path)))
                    : null;
                bar.HasFile = ps.HasFile;
                bar.Paused = ps.Paused || ps.Eof;
                if (!bar.Seeking && !scrubber.Settling) bar.Position = ps.Position;
                bar.Duration = ps.Duration;
                if (!scrubber.MutedForScrub)
                {
                    bar.Volume = ps.Volume;
                    bar.Muted = ps.Muted;
                }
                if (!pendingSpeed.HasValue || Now > pendingSpeedUntilMs || Math.Abs(ps.Speed - pendingSpeed.Value) < 0.005)
                {
                    pendingSpeed = null;
                    bar.Speed = ps.Speed;
                }
                bar.Chapters = ps.Chapters.ToList();
                Text = name != null ? name + " - Blend" : "Blend";
                if (top.Title != name) { top.Title = name; top.Invalidate(); }
                KeepAwake.Set(ps.Playing);
                smtc?.SetStatus(Smtc.StatusFor(ps));
                thumbs?.Update(ThumbNow());
                thumbs?.UpdateProgress(ProgressNow());
                smtc?.SetTitle(ps.HasFile
                    ? (IsStream && !string.IsNullOrEmpty(CurrentDisplayName) ? Path.GetFileNameWithoutExtension(CurrentDisplayName) : (ps.Title ?? Path.GetFileNameWithoutExtension(ps.Path)))
                    : null);
                if (editMode && ps.Playing && !bar.Dragging)
                {
                    var skipTo = timeline.PreviewSkipTarget(prevEditPos, ps.Position);
                    if (skipTo.HasValue) player.Command("seek", skipTo.Value.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
                }
                if (editMode)
                {
                    if (editAudioPreview.Active)
                    {
                        if (editAudioPreview.MultiLayerGraphActive)
                            SyncEditAudioPreview(ps.Position);
                        else
                            editAudioPreview.UpdatePositionGain(player, timeline, ps.Position);
                    }
                    if (audioDrawer != null && !audioDrawer.IsClosingOrDisposed)
                        audioDrawer.SetPlayback(ps.Position, ps.Duration);
                }
                prevEditPos = ps.Position;
            }
            // switching between a plain and a styled subtitle track changes where the text may sit
            bool ass = Subtitles.AssSelected(ps);
            if (ass != assTrack) { assTrack = ass; Subtitles.Apply(player, st.Subs); }
            var segs = ps.HasFile ? Segments() : new List<SkipSegment>();
            bar.SkipMarkers = segs;
            bar.ActiveSkip = ps.HasFile ? ChapterSkip.At(segs, ps.Position)?.Kind : null;
            bar.Invalidate();
            SyncEmptyView();
            SyncVideoShape();
            TryApplyPendingResume();
            if (fileLoadedForCurrent && ps.HasFile && !string.IsNullOrEmpty(ps.Path))
            {
                if (!IsStream && st.SeekPreview && ps.Duration >= SeekThumbCache.MinDuration &&
                    !string.Equals(seekThumbsStartedPath, ps.Path, StringComparison.OrdinalIgnoreCase) && seekThumbCts == null)
                    StartSeekThumbs(ps.Path, ps.Duration);
                if (WantsIdentity && ps.Duration >= 60 &&
                    !string.Equals(aniSkipStartedPath, ps.Path, StringComparison.OrdinalIgnoreCase) && aniSkipCts == null)
                    StartAniSkipLookup(ps.Path, ps.Duration);
            }
            if (discordRpc != null)
            {
                string dp, dt; bool dh, dpa; double dpos, ddur, dspeed;
                lock (ps) { dp = ps.Path; dt = ps.Title; dh = ps.HasFile; dpa = ps.Paused || ps.Eof; dpos = ps.Position; ddur = ps.Duration; dspeed = ps.Speed; }
                string discordPath = IsStream && !string.IsNullOrEmpty(CurrentDisplayName) ? CurrentDisplayName : dp;
                string discordTitle = IsStream && !string.IsNullOrEmpty(CurrentDisplayName) ? CurrentDisplayName : dt;
                discordRpc.Update(discordPath, discordTitle, dh, dpa, dpos, CurrentMatch, st.DiscordPoster, ddur, dspeed, EpisodeTitleNow, DiscordLinkSite);
            }
            bool nowPaused = ps.Paused || ps.Eof;
            if (!lastPaused && nowPaused && ps.HasFile) SaveResumeProgress();
            lastPaused = nowPaused;
            if (ps.Playing && !markedFinishedForCurrent && ResumeStore.IsFinished(ps.Position, ps.Duration, Segments()))
            {
                markedFinishedForCurrent = true;
                SaveResumeProgress();
            }
            if (!wasEof && ps.Eof && ps.HasFile)
            {
                wasEof = true;
                if (!editMode)
                {
                    SaveResumeProgress(true);
                    if (stopAfterCurrent) DisarmStopAfter(true);
                }
            }
            else if (!ps.Eof) wasEof = false;
            CheckAutoSkip();
            TrackTick(ps);
        }

        void SaveResumeProgress(bool forceFinished = false)
        {
            if (player == null) return;
            var ps = player.State;
            string path; double pos, dur;
            lock (ps) { path = ps.Path; pos = ps.Position; dur = ps.Duration; }
            // between picking a stream and it loading, the player still reports the old video: never file that under the new one
            if (IsStream && !string.Equals(path, loadingPath, StringComparison.OrdinalIgnoreCase)) return;
            string key = IsStream ? ResumeStore.StreamKey(CurrentStreamHash, CurrentStreamFileId) : path;
            if (string.IsNullOrEmpty(key)) return;
            if (forceFinished)
            {
                resumeStore.MarkFinished(key);
                markedFinishedForCurrent = true;
            }
            else if (resumeStore.RecordProgress(key, pos, dur, Segments()))
            {
                markedFinishedForCurrent = true;
            }
            if (!IsStream && !string.IsNullOrEmpty(path))
            {
                recentMedia.UpdateProgress(path, forceFinished ? 0 : pos, dur);
                TryCaptureRecentThumbFromPlayer(path);
            }
            lastResumeSaveMs = Now;
            if (st.RememberZoomInSession && zoom.Zoomed) player.Set("video-zoom", zoom.Mpv);
        }

        async void OnFileLoaded()
        {
            if (closing || player == null) return;
            // For FakePlayer (tests), Refresh populates chapters/tracks; for MpvPlayer, EventLoop already ran Refresh on its background thread
            if (PlayerFactory != null) player.Refresh();
            string loadedPath = player.State.Path;
            fileLoadedForCurrent = true;
            AddSourceSubtitles(loadedPath);
            markedFinishedForCurrent = false;
            wasEof = false;
            bool recovered = recoveringFromLoadError;
            recoveringFromLoadError = false;
            lastResumeSaveMs = Now;
            if (st.RememberZoomInSession && zoom.Zoomed) player.Set("video-zoom", zoom.Mpv);
            if (!IsStream)
            {
                StartSeekThumbs(loadedPath, player.State.Duration);
                if (!string.IsNullOrEmpty(loadedPath))
                    recentMedia.AddOrUpdate(loadedPath, RecentMediaStore.DefaultTitle(loadedPath), player.State.Position, player.State.Duration);
                JumpListGuard.ClearSoon(600);      // Explorer / the open dialog just listed this file on the taskbar menu
            }
            ResetTimelineForPath(player.State.Duration);
            queue.SetCurrent(QueueCur, player.State.Duration);
            streamFrames.Attach();
            RefreshQueuePopup();
            ReopenQueueIfAsked();
            if (editMode && !IsStream)
            {
                _ = LoadKeyframesAsync(loadedPath);
                if (pendingOriginalRecipe != null && !string.IsNullOrEmpty(editingOriginalEntryId))
                {
                    var recipe = pendingOriginalRecipe;
                    pendingOriginalRecipe = null;
                    InitEditAudioOnEnter();
                    recipe.ApplyTo(timeline, out var restoredCrop, out int restoredRot, FileExists);
                    history.Clear();
                    history.Crop = restoredCrop;
                    player.Set("video-rotate", restoredRot.ToString(CultureInfo.InvariantCulture));
                    bar.HasSavedOriginal = true;
                    bar.EditingOriginal = true;
                    EditChanged();
                    ShowToast("Loaded original with saved edits");
                }
                else
                {
                    _ = RefreshSavedOriginalForCurrentAsync(loadedPath);
                }
            }
            autoSkip.Arm(loadedPath);
            var subs = pendingSubs;
            pendingSubs = new List<string>();
            if (!IsStream && subs.Count == 0 && !Tracks("sub").Any(t => t.External))
            {
                string matched = SubtitleMatcher.FindForVideo(loadedPath);
                if (matched != null)
                {
                    bool anySub = Tracks("sub").Count > 0;
                    player.Command("sub-add", matched, anySub ? "auto" : "select");
                    if (!anySub) player.Set("sub-visibility", "yes");
                    if (PlayerFactory != null) player.Refresh();
                }
            }
            int mainSub = ApplyTrackPreference();
            if (subs.Count > 0) AddSubtitles(subs);        // dropped subtitles win over the preference
            CarrySecondarySub(mainSub);
            bool folderOffset = !IsStream && ApplyFolderSubOffset(loadedPath);
            if (st.AutoSyncSubs && !folderOffset) _ = AutoSyncAfterLoad(loadedPath);     // a saved offset is the user's choice
            if (IsStream) _ = AutoLoadStreamSubtitle(loadedPath);     // after the source's own subtitles went in
            pendingResumePath = null;
            pendingResumeFromSave = false;
            if (!string.IsNullOrEmpty(pendingSaveReopenPath) && string.Equals(loadedPath, pendingSaveReopenPath, StringComparison.OrdinalIgnoreCase))
            {
                pendingSaveReopenPath = null;
                pendingResumePath = loadedPath;
                pendingResumePos = pendingSaveReopenPos;
                pendingResumeFromSave = true;
                if (pendingSaveReopenPaused) player.Set("pause", "yes");
                pendingSaveReopenPaused = false;
            }
            else if (recovered && pendingRecoveryPosition > 1 && string.Equals(loadedPath, previousPath, StringComparison.OrdinalIgnoreCase))
            {
                pendingResumePath = loadedPath;
                pendingResumePos = pendingRecoveryPosition;
                pendingRecoveryPosition = 0;
            }
            else if (!string.IsNullOrEmpty(skipResumeOncePath) && string.Equals(loadedPath, skipResumeOncePath, StringComparison.OrdinalIgnoreCase))
            {
                skipResumeOncePath = null;
            }
            else if (st.ResumePlayback && !string.IsNullOrEmpty(loadedPath))
            {
                string rKey = EffectiveResumeKey;
                double? savedPos = !string.IsNullOrEmpty(rKey) ? resumeStore.GetPosition(rKey) : null;
                if (savedPos.HasValue && savedPos.Value >= ResumeStore.MinSaveSeconds &&
                    (player.State.Duration <= 0 || savedPos.Value < player.State.Duration - 1))
                {
                    pendingResumePath = loadedPath;
                    pendingResumePos = savedPos.Value;
                }
            }
            OnState();
            TryApplyPendingResume();
            StartAniSkipLookup(loadedPath, player.State.Duration);
            if (!IsStream && bars != null && bars.On)
            {
                // video size arrives just after file-loaded; give it a moment
                await Task.Delay(400);
                if (closing || player == null) return;
                string msg = await bars.ApplyForCurrentAsync(video.Width, video.Height);
                if (msg != null) ShowToast(msg);
            }
        }

        void OnPlaybackRestart()
        {
            if (closing || player == null) return;
            playbackRestartedForCurrent = true;
            OnStreamPlaybackRestart();
            TryApplyPendingResume();
            if (IsStream) _ = GrabStreamFrameAsync();
            else _ = CaptureRecentThumbDelayedAsync();
        }

        void OnSeekCompleted()
        {
            if (closing || player == null) return;
            scrubber.OnSeekComplete(player, Now);
        }

        void TryApplyPendingResume()
        {
            if (closing || player == null || string.IsNullOrEmpty(pendingResumePath)) return;
            if (!fileLoadedForCurrent || !playbackRestartedForCurrent) return;
            var ps = player.State;
            string curPath; double dur;
            lock (ps) { curPath = ps.Path; dur = ps.Duration; }
            if (!string.Equals(curPath, pendingResumePath, StringComparison.OrdinalIgnoreCase)) return;
            if (dur <= 0) return;

            double target = pendingResumePos;
            string rp = pendingResumePath;
            bool fromSave = pendingResumeFromSave;
            pendingResumePath = null;
            pendingResumeFromSave = false;
            if (fromSave)
            {
                if (target > 0.05 && target < dur - 0.25)
                    player.Command("seek", target.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
                return;
            }
            if (target < ResumeStore.MinSaveSeconds || target >= dur - 1) return;

            player.Command("seek", target.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
            if (IsHandleCreated && Visible)
            {
                toast.Dismiss();
                skipToast.Pop(this, ToastArea(true), "Resumed at " + BottomBar.Time(target), "Start over",
                    () =>
                    {
                        if (player?.State.Path == rp) player.Command("seek", "0", "absolute+exact");
                        string rk = IsStream ? ResumeStore.StreamKey(CurrentStreamHash, CurrentStreamFileId) : rp;
                        if (!string.IsNullOrEmpty(rk)) resumeStore.ClearPosition(rk);
                    });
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

        void ToggleStopAfterCurrent()
        {
            stopAfterCurrent = !stopAfterCurrent;
            bar.StopAfterCurrent = top.StopAfterCurrent = stopAfterCurrent;
            bar.Invalidate(); top.Invalidate();
            ShowToast(stopAfterCurrent ? "Will stop after this episode" : "Stop after this episode off");
        }

        void DisarmStopAfter(bool pauseAndNotify)
        {
            stopAfterCurrent = false;
            bar.StopAfterCurrent = top.StopAfterCurrent = false;
            bar.Invalidate(); top.Invalidate();
            if (pauseAndNotify)
            {
                stoppedAfterPath = player?.State.Path;
                player?.Set("pause", "yes");
                ShowToast("Stopped after this episode");
            }
        }

        void CancelAniSkip()
        {
            var c = aniSkipCts;
            aniSkipCts = null;
            if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
            onlineSkipsPath = null;
            aniSkipStartedPath = null;
            onlineSkips = new List<SkipSegment>();
        }

        void CancelSeekThumbs()
        {
            var c = seekThumbCts;
            seekThumbCts = null;
            if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
            seekThumbsStartedPath = null;
            seekThumbs?.Reset();
        }

        async void StartSeekThumbs(string path, double duration)
        {
            CancelSeekThumbs();
            if (closing || IsStream || PlayerFactory != null || !st.SeekPreview || string.IsNullOrEmpty(path) || duration < SeekThumbCache.MinDuration) return;
            seekThumbsStartedPath = path;
            var cts = new CancellationTokenSource();
            seekThumbCts = cts;
            try
            {
                await Task.Delay(1500, cts.Token);
                if (closing || cts.IsCancellationRequested || player?.State.Path != path) return;
                await seekThumbs.PrepareAsync(path, duration, cts.Token);
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        void ApplyRepeatLoop() => player?.Set("loop-file", !editMode && st.QueueRepeat == RepeatMode.One ? "inf" : "no");

        void SetQueueOrder(QueueOrder order)
        {
            st.QueueOrder = order;
            queue.SetOrder(order);
            SaveSoon();
        }

        void ToggleShuffle()
        {
            st.QueueShuffle = !st.QueueShuffle;
            queue.SetShuffle(st.QueueShuffle);
            SaveSoon();
            ShowToast(st.QueueShuffle ? "Shuffle on" : "Shuffle off");
        }

        void CycleRepeat()
        {
            st.QueueRepeat = queue.CycleRepeat();
            ApplyRepeatLoop();
            SaveSoon();
            ShowToast(QueueMeta.RepeatLabel(st.QueueRepeat));
        }

        void ClearUpNextQueue()
        {
            queue.Clear();
            ShowToast("Queue cleared");
        }

        void OnEndOfFile()
        {
            if (closing || player == null) return;
            if (editMode)
            {
                try { player.Set("pause", "yes"); } catch { }
                return;
            }
            string cur = player.State.Path;
            if (!string.IsNullOrEmpty(cur) && (player.State.Eof || player.State.Duration > 0 && player.State.Position >= player.State.Duration * ResumeStore.FinishedFraction))
                SaveResumeProgress(true);
            if (stopAfterCurrent) { DisarmStopAfter(true); return; }
            if (!string.IsNullOrEmpty(cur) && string.Equals(stoppedAfterPath, cur, StringComparison.OrdinalIgnoreCase)) return;
            if (string.IsNullOrEmpty(cur)) return;
            string qcur = QueueCur;        // the queue row, which for a stream is not always mpv's own path
            if (st.QueueRepeat == RepeatMode.One)
            {
                if (player.State.Eof)
                {
                    player.Command("seek", "0", "absolute");
                    player.Set("pause", "no");
                }
                else if (queue.IsStreamMode) OpenFromQueue(qcur);
                else Open(cur);
                return;
            }
            if (!st.AutoPlayNext && st.QueueRepeat != RepeatMode.All) return;
            queue.SetCurrent(qcur, player.State.Duration);
            var next = queue.Next(qcur);
            if (next == null) { queue.Refresh(); next = queue.Next(qcur); }
            if (next == null) return;
            if (queue.IsStreamMode) OpenFromQueue(next.Path);
            else Open(next.Path);
            ShowToast("Playing next: " + next.Title);
        }

        // what Next (+1) or Previous (-1) would open: the queue's neighbour, else the folder's in Explorer order
        string StepTarget(int dir)
        {
            string cur = QueueCur;
            var target = dir > 0 ? queue.ManualNext(cur) : queue.ManualPrevious(cur);
            return target?.Path ?? (queue.Items.Count > 0 ? null : FolderList.Neighbour(cur, dir));
        }

        void Step(int dir)
        {
            queue.SetCurrent(QueueCur, player.State.Duration);
            string next = StepTarget(dir);
            if (next == null) { queue.Refresh(); next = StepTarget(dir); }
            if (next != null)
            {
                if (queue.IsStreamMode) OpenFromQueue(next);
                else Open(next);
            }
            else ShowToast(dir > 0 ? "This is the last video in the queue" : "This is the first video in the queue");
        }

        void OnFileFailed(string reason)
        {
            if (closing || player == null) return;
            string failed = loadingPath;
            Log.Note("load failed: " + (failed ?? "") + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")") + SourceFailureNote());
            string msg = string.IsNullOrWhiteSpace(reason) ? "Couldn't open video" : "Couldn't open video: " + reason;
            ShowToast(msg);
            if (!recoveringFromLoadError && !string.IsNullOrEmpty(previousPath) &&
                !string.Equals(previousPath, failed, StringComparison.OrdinalIgnoreCase) &&
                (PlayerFactory != null || FileExists(previousPath)))
            {
                recoveringFromLoadError = true;
                pendingRecoveryPosition = previousPosition;
                Open(previousPath);
                return;
            }
            recoveringFromLoadError = false;
            OnState();
        }

        public bool OpenFromQueue(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (queue.IsStreamMode || TorrEngine.IsStreamUrl(path) || IsDebridKey(path) || IsSourceKey(path))
            {
                var item = queue.Items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
                if (item == null) return false;
                if (IsDebridKey(item.Path)) { _ = OpenDebridRowAsync(item); return true; }
                if (IsSourceKey(item.Path)) { _ = OpenSourceRowAsync(item); return true; }
                StartStreamEpisode(item.Path, item.VirtualFileName ?? item.Title, CurrentStreamHash, item.StreamFileId);
                return true;
            }
            if (!FileExists(path))
            {
                queue.Remove(path);
                queue.Rescan();
                ShowToast("That video was moved or deleted");
                return false;
            }
            Open(path);
            return true;
        }

        // ---------------------------------------------------------------- opening files
        public void Open(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (player == null) { pendingFile = path; return; }
            pickedMedia = null;
            if (IsDebridKey(path)) { ShowToast("Open the torrent again to continue"); return; }    // not a real address: mpv never gets it
            if (IsSourceKey(path)) { ShowToast("Open the show again from Sources to continue"); return; }
            if (TorrEngine.IsMagnet(path) || TorrEngine.IsTorrentFile(path) || TorrEngine.IsTorrentUrl(path))
            {
                _ = OpenTorrentAsync(path);
                return;
            }
            if (FolderList.IsSubtitle(path)) { AddSubtitles(new[] { path }); return; }
            if (IsStream) { SaveResumeProgress(); ResetStreamState(dropTorrent: true); }
            ApplyMpvStreamOptions(false);
            OpenInternal(path, isStreamLoad: false);
        }

        void OpenInternal(string path, bool isStreamLoad)
        {
            if (string.IsNullOrEmpty(path) || player == null) return;
            if (!recoveringFromLoadError && player.State.HasFile &&
                !string.Equals(player.State.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                previousPath = player.State.Path;
                previousPosition = player.State.Position;
            }
            ClaimPickedMedia(path, isStreamLoad);
            loadingPath = path;
            streamFrameFor = null;
            recentFrameCapturedFor = null;
            SaveResumeProgress();
            if (isStreamLoad && editMode) SetEditMode(false);
            StopShapeAnim();
            shapeAnimTimer?.Dispose();
            scrubber.Cancel(player);
            CancelSeekThumbs();
            CancelAniSkip();
            pendingResumePath = null;
            fileLoadedForCurrent = false;
            playbackRestartedForCurrent = false;
            stoppedAfterPath = null;
            if (stopAfterCurrent) DisarmStopAfter(false);
            bars?.ResetForFile();
            EndBoost();
            pendingSpeed = null;
            autoSkip.Disarm();
            CancelSubSync();                 // a sync for the old video is no use now
            CancelStreamSubLookup();         // nor is a subtitle being fetched for it
            CancelAndClearStreamDownload();
            skipToast.Dismiss();
            // per-video tweaks start fresh, track picks included
            player.Set("aid", "auto");
            player.Set(PlayerSubs.Secondary, "no");      // carried over after loading, if the new video has it
            player.Set("sid", "auto");
            player.Set("audio-delay", "0");
            player.Set("sub-delay", "0");
            player.Set("video-rotate", "0");
            ApplySessionZoom();              // keep session zoom when enabled, otherwise start at 100%
            ApplyPicture();                  // the picture settings hold for every video
            player.Load(path);
            player.Set("pause", "no");
        }

        public void CloseVideo()
        {
            if (player != null && !player.State.HasFile) StopSourceResolve();
            if (player == null || !player.State.HasFile) return;
            SaveResumeProgress();
            SetEditMode(false);
            CloseCropMode();
            StopShapeAnim();
            scrubber.Cancel(player);
            CancelSeekThumbs();
            CancelAniSkip();
            CancelSubSync();
            CancelStreamSubLookup();
            CancelAndDispose(ref probeCts);
            CancelAndDispose(ref thumbCts);
            CancelAndDispose(ref recentThumbCts);
            if (IsStream) ResetStreamState(dropTorrent: true);
            ApplyMpvStreamOptions(false);
            pendingResumePath = null;
            pendingSaveReopenPath = null;
            fileLoadedForCurrent = false;
            playbackRestartedForCurrent = false;
            stoppedAfterPath = null;
            if (stopAfterCurrent) DisarmStopAfter(false);
            bars?.ResetForFile();
            EndBoost();
            pendingSpeed = null;
            autoSkip.Disarm();
            skipToast.Dismiss();
            if (!st.RememberZoomInSession) ResetZoom(false);
            else player?.Set("video-zoom", "0");
            SetSecondarySub(null);
            lastLockedVideoShape = Size.Empty;
            shownPath = null;
            loadingPath = null;
            queuePop?.ClosePopup();
            queue.Reset();
            player.Command("stop");
            var ps = player.State;
            lock (ps)
            {
                ps.Idle = true;
                ps.Path = null;
                ps.Title = null;
                ps.Position = 0;
                ps.Duration = 0;
                ps.Paused = false;
                ps.Eof = false;
                ps.Chapters.Clear();
                ps.ChapterTitles.Clear();
                ps.Tracks.Clear();
            }
            discordRpc?.Clear();
            OnState();
        }

        static void CancelAndDispose(ref CancellationTokenSource cts)
        {
            var c = cts;
            cts = null;
            if (c != null) { try { c.Cancel(); } catch { } c.Dispose(); }
        }

        // a drop or a pick of several files: the video first, its subtitles once it has loaded
        public void OpenFiles(IList<string> files)
        {
            var tor = files.FirstOrDefault(TorrEngine.IsTorrentFile);
            if (tor != null) { Open(tor); return; }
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

        public void ShowOnlineSubtitlesWindow()
        {
            if (closing || setupShowing || player == null || !player.State.HasFile)
            {
                ShowToast("Open a video first");
                return;
            }
            PopupMenu.CloseCurrent();
            string curName = IsStream && !string.IsNullOrWhiteSpace(CurrentDisplayName)
                ? CurrentDisplayName
                : (player.State.Path ?? "");
            bool wasModal = modal;
            modal = true;
            try
            {
                using (var dlg = new SubtitleSearchForm(s, st, curName, IsStream))
                {
                    dlg.SubtitlePicked += (subPath, friendlyLang, asSecondary) => _ = AttachOnlineSubtitleAsync(subPath, friendlyLang, asSecondary);
                    dlg.ShowDialog(this);
                }
            }
            finally { modal = wasModal; }
        }

        async Task AttachOnlineSubtitleAsync(string subPath, string friendlyLang, bool asSecondary)
        {
            if (closing || player == null || !player.State.HasFile || string.IsNullOrEmpty(subPath)) return;
            try
            {
                if (!asSecondary)
                {
                    player.Command("sub-add", subPath, "select");
                    player.Set("sub-visibility", "yes");
                    if (PlayerFactory != null) player.Refresh();
                }
                else
                {
                    var beforeIds = new HashSet<int>(Tracks("sub").Select(t => t.Id));
                    player.Command("sub-add", subPath, "auto");
                    MediaTrack added = null;
                    for (int attempt = 0; attempt < 10; attempt++)
                    {
                        if (PlayerFactory != null) player.Refresh();
                        added = Tracks("sub").LastOrDefault(t => !beforeIds.Contains(t.Id));
                        if (added != null) break;
                        await Task.Delay(80);
                        if (closing || player == null) return;
                    }
                    if (added != null) SetSecondarySub(added);
                }

                string label = string.IsNullOrWhiteSpace(friendlyLang)
                    ? (asSecondary ? "Loaded secondary subtitle" : "Loaded subtitle")
                    : (asSecondary ? "Loaded " + friendlyLang + " as secondary subtitle" : "Loaded " + friendlyLang + " subtitle");
                var r = new Rectangle(PointToScreen(video.Location), video.Size);
                skipToast.Pop(this, r, label, "Sync", () => _ = SyncSubtitlesNow());
            }
            catch (Exception ex) { Log.Crash(ex); }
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
        void ShowPlaybackGlyph(PlaybackGlyphKind kind)
        {
            if (closing || !IsHandleCreated || !Visible || setupShowing || cropMode || WindowState == FormWindowState.Minimized || !Motion.AnimationsEnabled)
                return;
            playbackGlyph?.Trigger(Handle, RectangleToScreen(ClientRectangle), kind);
        }

        void TogglePause()
        {
            if (player == null || !player.State.HasFile) return;
            bool willPlay = player.State.Paused || player.State.Eof;
            if (player.State.Eof)
            {
                stoppedAfterPath = null;
                player.Command("seek", "0", "absolute");
                player.Set("pause", "no");
            }
            else player.Command("cycle", "pause");
            ShowPlaybackGlyph(willPlay ? PlaybackGlyphKind.Play : PlaybackGlyphKind.Pause);
        }

        void SeekBy(int seconds)
        {
            if (player?.State.HasFile != true) return;
            player.Command("seek", seconds.ToString(CultureInfo.InvariantCulture), "relative+exact");
            ShowPlaybackGlyph(seconds >= 0 ? PlaybackGlyphKind.SeekForward : PlaybackGlyphKind.SeekBack);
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
        // Read cached State (updated by mpv observe) so the UI thread never blocks on mpv_get_property_string
        double CurrentVolume
        {
            get
            {
                if (PlayerFactory != null && double.TryParse(player.Get("volume"), NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return v;
                return player.State.Volume;
            }
        }
        bool CurrentMute
        {
            get
            {
                if (PlayerFactory != null && player.Get("mute") is string m) return m == "yes";
                return player.State.Muted;
            }
        }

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

        // the wheel over the video (the bars and popups are windows of their own and scroll themselves);
        // with Ctrl held it zooms instead of changing the volume
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var menu = PopupMenu.CurrentAny;
            if (menu != null && menu.Bounds.Contains(PointToScreen(e.Location))) { menu.Wheel(e.Delta); return; }
            if (!ClientRectangle.Contains(e.Location)) return;
            if ((ModifierKeys & Keys.Control) != 0 || ZoomWheelForTest) WheelZoom(e.Delta);
            else WheelVolume(e.Delta);
        }

        // ---------------------------------------------------------------- zoom (mpv video-zoom), shown by the same small HUD
        void ZoomBy(int steps)
        {
            if (player?.State.HasFile != true || cropMode) return;
            zoom.Step(steps);
            player.Set("video-zoom", zoom.Mpv);
            ShowZoom();
        }

        void ResetZoom(bool show = true)
        {
            zoomWheel.Notches(0);
            zoom.Reset();
            player?.Set("video-zoom", "0");
            if (show && player?.State.HasFile == true) ShowZoom();
        }

        void ApplySessionZoom()
        {
            zoomWheel.Notches(0);
            if (zoom.OnVideoSwitch(st.RememberZoomInSession))
                player?.Set("video-zoom", "0");
            else
                player?.Set("video-zoom", zoom.Mpv);
        }

        void ToggleRememberZoomInSession()
        {
            st.RememberZoomInSession = !st.RememberZoomInSession;
            st.Save();
            ShowToast(st.RememberZoomInSession ? "Remembering zoom until closed" : "Zoom resets on each video");
        }

        void WheelZoom(int delta)
        {
            if (player == null || setupShowing || modal) return;
            int n = zoomWheel.Notches(delta);
            if (n != 0) ZoomBy(n);
        }

        void ShowZoom()
        {
            if (closing || !IsHandleCreated || !Visible || setupShowing || WindowState == FormWindowState.Minimized) return;
            volumeHud.PopZoom(this, RectangleToScreen(ClientRectangle), zoom.Percent);
        }

        // ---------------------------------------------------------------- intro and outro
        List<SkipSegment> ChapterSegments()
        {
            if (player == null) return new List<SkipSegment>();
            var ps = player.State;
            lock (ps) return ChapterSkip.Detect(ps.Chapters.ToList(), ps.ChapterTitles.ToList(), ps.Duration);
        }

        List<SkipSegment> Segments()
        {
            var ch = ChapterSegments();
            if (st.AniSkip && player != null && string.Equals(onlineSkipsPath, player.State.Path, StringComparison.OrdinalIgnoreCase) && onlineSkips.Count > 0)
                return AniSkipService.MergeSegments(ch, onlineSkips);
            return ch;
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
        // returns the id of the main subtitle track once applied, -1 for none
        int ApplyTrackPreference()
        {
            if (player == null) return -1;
            var ps = player.State;
            List<MediaTrack> tracks;
            lock (ps) tracks = ps.Tracks.ToList();
            var pick = TrackPicker.Pick(st.Watch, st.AudioLang, st.SubLang, tracks);
            if (pick.Audio != null) player.Set("aid", pick.Audio.Id.ToString(CultureInfo.InvariantCulture));
            if (pick.SetSubs)
            {
                SetMainSub(pick.Subs == null ? "no" : pick.Subs.Id.ToString(CultureInfo.InvariantCulture));
                if (pick.Subs != null) player.Set("sub-visibility", "yes");
            }
            if (pick.Note != null) ShowToast(pick.Note);
            return pick.SetSubs ? pick.Subs?.Id ?? -1 : tracks.FirstOrDefault(t => t.Type == "sub" && t.Selected)?.Id ?? -1;
        }

        void SetAnime4K(Anime4KMode m)
        {
            st.Anime4K = m;
            if (m != Anime4KMode.Off) lastAnime4KPreset = m;
            SaveSoon();
            if (anime == null) { bar.Anime4K = m; bar.Invalidate(); return; }
            if (m != Anime4KMode.Off && PlayerFactory == null && !tools.ShadersReady) { ShowToast("Anime4K shaders are missing, restart Blend to get them"); return; }
            anime.SetMode(m);
        }

        void ToggleAnime4K()
        {
            var cur = anime?.Mode ?? st.Anime4K;
            var preset = anime != null ? anime.LastPreset : lastAnime4KPreset;
            if (preset == Anime4KMode.Off) preset = Anime4KMode.Balanced;
            var next = cur == Anime4KMode.Off ? preset : Anime4KMode.Off;
            SetAnime4K(next);
            if ((anime?.Mode ?? st.Anime4K) == next)
                ShowToast("Anime4K: " + Anime4K.Label(next));
        }

        void ToggleBlackBars()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return; }
            if (bars != null) SetBlackBars(!bars.On);
        }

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

        void StepSpeed(int dir)
        {
            if (player?.State.HasFile != true) return;
            EndBoost();
            double cur = (pendingSpeed.HasValue && Now <= pendingSpeedUntilMs) ? pendingSpeed.Value : player.State.Speed;
            ApplySpeed(dir > 0 ? PlaybackSpeed.StepForward(cur) : PlaybackSpeed.StepBackward(cur));
        }

        void ResetSpeed()
        {
            if (player?.State.HasFile != true) return;
            EndBoost();
            ApplySpeed(1.0);
        }

        void ApplySpeed(double next)
        {
            pendingSpeed = next;
            pendingSpeedUntilMs = Now + 500;
            player.Set("speed", PlaybackSpeed.MpvValue(next));
            bar.Speed = next;
            bar.Invalidate();
            ShowToast("Speed " + PlaybackSpeed.Format(next));
        }

        void ToggleSmoothMotion()
        {
            st.SmoothMotion = !st.SmoothMotion;
            appliedSmoothMotion = st.SmoothMotion;
            if (player != null) SmoothMotion.Apply(player, st.SmoothMotion);
            st.Save();
        }

        // ---------------------------------------------------------------- wiring
        void WireBar()
        {
            bar.PlayPause += TogglePause;
            bar.SkipIntro += SkipIntro;
            bar.MuteToggle += () => player?.Set("mute", bar.Muted ? "no" : "yes");
            bar.VolumeChange += v => { player?.Set("volume", v.ToString(CultureInfo.InvariantCulture)); if (bar.Muted && v > 0) player?.Set("mute", "no"); };
            bar.SeekStart += f => { if (player != null && player.State.Duration > 0) scrubber.Begin(player, f, Now); };
            bar.SeekMove += f => { if (player != null && player.State.Duration > 0) scrubber.Move(player, f, Now); };
            bar.SeekEnd += f => { if (player != null && player.State.Duration > 0) scrubber.End(player, f, Now); };
            bar.OpenFile += OpenPicker;
            bar.Anime4KToggle += ToggleAnime4K;
            bar.Anime4KMenu += a => OpenMenu("anime4k", a, go => Anime4KPage(go, null), 160);
            bar.SegmentMoved += (from, to) =>
            {
                if (!editMode) return;
                if (history.Do("Move section", () => timeline.Move(from, to)))
                    EditChanged();
            };
            bar.CompareDown += () => anime?.BeginCompare();
            bar.CompareUp += () => anime?.EndCompare();
            bar.BlackBarsToggle += ToggleBlackBars;
            bar.EditorAction += EditorKey;
            bar.TrimDone += TrimDone;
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
            top.DownloadCancel += CancelStreamDownloadOnly;
            top.DownloadOpenFolder += OpenSavedStreamInExplorer;
            top.DownloadOpenTab += () => ShowStreamWindow(StreamTab.Downloads);
            top.CastScreen += OpenCastFlyout;
            top.OpenSettings += ShowSettings;
            top.EditVideo += ToggleEditMode;
            top.Minimize += () => WindowState = FormWindowState.Minimized;
            top.MaximizeToggle += ToggleMaximize;
            top.CloseWindow += Close;
            top.SizeMove += hit => { if (!fullscreen) { top.Calm(); Activate(); Native.StartSizeMove(Handle, hit); } };
            top.SystemMenu += ShowWindowSystemMenu;
            top.Pressed += key => PopupMenu.CloseUnless(top, key);
        }

        void WireEmpty()
        {
            emptyView.BrowseClicked += OpenPicker;
            emptyView.StreamClicked += ShowStreamWindow;
            emptyView.RecentClicked += path => OpenRecentItem(path, fromBeginning: false);
            emptyView.RecentRemoveClicked += RemoveRecentItem;
            emptyView.RecentClearClicked += ClearRecentItems;
            emptyView.RecentContextMenuWanted += ShowRecentContextMenu;
            emptyView.TopSizeMove += hit => { if (!fullscreen) { Activate(); Native.StartSizeMove(Handle, hit); } };
            emptyView.TopMaximize += ToggleMaximize;
            emptyView.TopSystemMenu += ShowWindowSystemMenu;
            emptyView.ContextMenuWanted += ShowContextMenu;
        }

        void RefreshEmptyRecent()
        {
            if (emptyView == null || closing) return;
            emptyView.ShowRecentlyPlayed = st.ShowRecentlyPlayed;
            emptyView.ShowRecentlyPlayedThumbs = st.ShowRecentlyPlayedThumbs;
            var items = recentMedia.Items;
            emptyView.SetRecentItems(items);
            CancelAndDispose(ref recentThumbCts);
            if (items.Count == 0 || !emptyView.Visible || !st.ShowRecentlyPlayed || !st.ShowRecentlyPlayedThumbs) return;
            var cts = new CancellationTokenSource();
            recentThumbCts = cts;
            _ = LoadRecentThumbsAsync(items, cts.Token);
        }

        async Task LoadRecentThumbsAsync(IReadOnlyList<RecentMediaEntry> items, CancellationToken ct)
        {
            int limit = Math.Min(items.Count, 5);
            for (int i = 0; i < limit; i++)
            {
                if (ct.IsCancellationRequested || closing || emptyView == null || emptyView.IsDisposed) return;
                var entry = items[i];
                if (string.IsNullOrEmpty(entry.Path) || emptyView.HasThumbFor(entry.Path)) continue;
                var cached = recentMedia.LoadThumbSafe(entry.Path, rejectDark: true);
                if (cached != null)
                {
                    if (!ct.IsCancellationRequested && !closing && !emptyView.IsDisposed)
                        emptyView.SetRecentThumb(entry.Path, cached);
                    else cached.Dispose();
                    continue;
                }
                if (PlayerFactory != null) continue; // unit tests: skip spawning ffmpeg
                try
                {
                    var bmp = await recentMedia.EnsureThumbAsync(entry.Path, entry.Position, entry.Duration, () => tools.FindFfmpeg(), ct);
                    if (bmp != null)
                    {
                        if (!ct.IsCancellationRequested && !closing && !emptyView.IsDisposed)
                            BeginInvoke((Action)(() => { if (!closing && !emptyView.IsDisposed) emptyView.SetRecentThumb(entry.Path, bmp); else bmp.Dispose(); }));
                        else bmp.Dispose();
                    }
                }
                catch { }
            }
        }

        async Task CaptureRecentThumbDelayedAsync()
        {
            if (closing || player == null || IsStream || PlayerFactory != null) return;
            string path = player.State.Path;
            if (string.IsNullOrEmpty(path) || string.Equals(recentFrameCapturedFor, path, StringComparison.OrdinalIgnoreCase)) return;
            try { await Task.Delay(900); } catch { return; }
            if (closing || player == null || IsStream) return;
            if (!string.Equals(player.State.Path, path, StringComparison.OrdinalIgnoreCase)) return;
            TryCaptureRecentThumbFromPlayer(path);
        }

        void TryCaptureRecentThumbFromPlayer(string path)
        {
            if (closing || player == null || IsStream || string.IsNullOrEmpty(path)) return;
            if (string.Equals(recentFrameCapturedFor, path, StringComparison.OrdinalIgnoreCase)) return;
            if (!RecentMediaStore.IsSafeLiveCapturePosition(player.State.Position, player.State.Duration)) return;
            var p = player;
            _ = Task.Run(() =>
            {
                try
                {
                    var raw = p.Screenshot("video");
                    if (raw == null) return;
                    using (var bmp = FrameCopy.ToBitmap(raw))
                    {
                        if (bmp != null && recentMedia.SaveThumbFromBitmap(path, bmp, requireUsable: true))
                            recentFrameCapturedFor = path;
                    }
                }
                catch { }
            });
        }

        public bool ResumeLastPlayed()
        {
            if (closing || player == null || player.State.HasFile) return false;
            var target = recentMedia.PickResumeTarget(FileExists);
            if (target == null)
            {
                if (recentMedia.Count > 0) ShowToast("Last played file not found");
                return false;
            }
            OpenRecentItem(target.Path, fromBeginning: false);
            return true;
        }

        void OpenRecentItem(string path, bool fromBeginning)
        {
            if (closing || string.IsNullOrEmpty(path)) return;
            if (!FileExists(path))
            {
                ShowToast("File not found");
                return;
            }
            skipResumeOncePath = fromBeginning ? path : null;
            Open(path);
        }

        void RemoveRecentItem(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            recentMedia.Remove(path);
            RefreshEmptyRecent();
        }

        void ClearRecentItems()
        {
            recentMedia.Clear();
            RefreshEmptyRecent();
        }

        void ShowRecentContextMenu(string path, Point screenPt)
        {
            if (closing || setupShowing || modal || string.IsNullOrEmpty(path)) return;
            PopupMenu.CloseCurrent();
            var items = new List<PopupItem>
            {
                new PopupItem { Text = "Resume", Click = () => OpenRecentItem(path, fromBeginning: false) },
                new PopupItem { Text = "Start from beginning", Click = () => OpenRecentItem(path, fromBeginning: true) },
                PopupItem.Line(),
                new PopupItem { Text = "Open folder", Click = () => OpenContainingFolder(path) },
                new PopupItem { Text = "Remove from recent", Click = () => RemoveRecentItem(path) },
            };
            var menu = new PopupMenu(s, items, items.Count, S(210));
            menu.OpenAt(this, new Rectangle(PointToClient(screenPt), new Size(1, 1)), "recent");
        }

        void OpenContainingFolder(string path)
        {
            try
            {
                if (File.Exists(path))
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                else
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                    else ShowToast("Folder not found");
                }
            }
            catch { ShowToast("Couldn't open folder"); }
        }

        void ShowWindowSystemMenu(Point screenPt)
        {
            PopupMenu.CloseCurrent();
            Activate();
            Native.ShowSystemMenu(Handle, screenPt, WindowState == FormWindowState.Maximized, fullscreen, miniMode);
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
            if (button == MouseButtons.Right) { swallowPress = true; ShowContextMenu(video.PointToScreen(p)); return; }
            if (player?.State.HasFile != true) return;
            if (button == MouseButtons.Left) gestures.LeftDown(Now, p, clicks);
            else if (button == MouseButtons.XButton1 || button == MouseButtons.XButton2) gestures.SideDown();
        }

        void VideoUp(MouseButtons button)
        {
            if (swallowPress) { swallowPress = false; return; }
            if (button == MouseButtons.Left) gestures.LeftUp(Now);
            else if (button == MouseButtons.XButton1 || button == MouseButtons.XButton2) gestures.SideUp();
        }

        // ---------------------------------------------------------------- the editor: in the bar, with undo, crop and export
        // The editor is never saved: Blend always opens as the player. Its parts, crop and history belong to the
        // video they were made on and start fresh with the next one.
        void ResetTimelineForPath(double duration)
        {
            if (editMode) SaveEditAudioForCurrent();
            probeCts?.Cancel();
            thumbCts?.Cancel();
            waveformScanner.CancelAll();
            layerWaveforms.Clear();
            editAudioPath = null;
            CloseAudioDrawer(instant: true);
            if (editAudioPreview.Active)
            {
                editAudioPreview.Exit(player);
                ApplyAudioFx();
            }
            CloseCropMode();
            partsPop?.ClosePopup();
            history.Clear();
            bar.HasEditCrop = false;
            bar.Keyframes = new double[0];
            timeline.Reset(duration);
            prevEditPos = 0;
            ApplyLiveCrop();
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
            if (on && IsStream) { ShowToast("Not available while streaming"); return; }
            if (editMode == on) return;
            if (on && player?.State.HasFile != true) return;
            editMode = on;
            string returnToEditedPath = null;
            if (editMode)
            {
                PopupMenu.CloseCurrent();
                EnsureTimelineInitialized();
                InitEditAudioOnEnter();
                _ = LoadKeyframesAsync(player.State.Path);
                if (string.IsNullOrEmpty(editingOriginalReturnPath))
                    _ = RefreshSavedOriginalForCurrentAsync(player.State.Path);
            }
            else
            {
                SaveEditAudioForCurrent();
                CloseCropMode();
                partsPop?.ClosePopup();
                CloseAudioDrawer(instant: false);
                waveformScanner.CancelAll();
                layerWaveforms.Clear();
                if (editAudioPreview.Active)
                {
                    editAudioPreview.Exit(player);
                    ApplyAudioFx();
                }
                history.End();
                CancelAndDispose(ref originalLookupCts);
                returnToEditedPath = editingOriginalReturnPath;
                editingOriginalReturnPath = null;
                editingOriginalEntryId = null;
                pendingOriginalRecipe = null;
                activeOriginalEntry = null;
                bar.HasSavedOriginal = false;
                bar.EditingOriginal = false;
            }
            bar.EditMode = editMode;     // the row under the seek bar slides over to the editor's controls (or back)
            ApplyRepeatLoop();
            ApplyLiveCrop();
            LayoutOverlays();
            bar.Invalidate();
            if (!editMode && !string.IsNullOrEmpty(returnToEditedPath) && File.Exists(returnToEditedPath))
                Open(returnToEditedPath);
        }

        void ToggleEditMode()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return; }
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            SetEditMode(!editMode);
        }

        // something in the edit changed: the bar, the parts list, the crop frame and the live crop follow
        void EditChanged()
        {
            bar.HasEditCrop = history.Crop.HasValue;
            bar.AudioDrawerOpen = audioDrawer != null && !audioDrawer.IsClosingOrDisposed && audioDrawer.Visible;
            bar.Invalidate();
            if (partsPop != null && !partsPop.IsClosingOrDisposed) partsPop.RefreshView();
            if (audioDrawer != null && !audioDrawer.IsClosingOrDisposed) audioDrawer.RefreshView(animateHeight: true);
            if (cropMode && cropOverlay != null) cropOverlay.SetCrop(FrameToShown(history.Crop ?? EditCrop.Full));
            ApplyLiveCrop();
            if (editMode && player != null)
            {
                SyncEditAudioPreview(player.State.Position);
                if (!history.InGesture) SaveEditAudioForCurrent();
            }
        }

        // one press in the editor's row of the bar
        void EditorKey(string key, Rectangle anchor)
        {
            switch (key)
            {
                case "setin": MarkIn(); break;
                case "setout": MarkOut(); break;
                case "split": SplitAtPlayhead(); break;
                case "keep": ToggleKeepSegment(); break;
                case "delpart": DeleteSelectedPart(); break;
                case "crop": ToggleCropMode(); break;
                case "snapkf": ToggleSnapKeyframes(); break;
                case "edaudio": ToggleAudioDrawer(); break;
                case "addaudio": BeginInvoke((Action)AddExternalAudioFile); break;
                case "parts": OpenPartsPopup(anchor); break;
                case "original": OpenOriginalMenu(anchor); break;
                case "undo": UndoEdit(); break;
                case "redo": RedoEdit(); break;
                case "export": BeginInvoke((Action)OpenExport); break;
                case "done": SetEditMode(false); break;
            }
        }

        void SaveEditAudioForCurrent()
        {
            if (IsStream) return;
            string path = !string.IsNullOrEmpty(editAudioPath) ? editAudioPath : player?.State.Path;
            if (string.IsNullOrWhiteSpace(path)) return;
            double dur = timeline.TotalDuration > 0 ? timeline.TotalDuration : (player?.State.Duration ?? 0);
            editAudioStore.Save(path, dur, timeline.Audio, timeline.Segments);
        }

        void InitEditAudioOnEnter()
        {
            if (player == null) return;
            string path = player.State.Path;
            editAudioPath = path;
            bool hasCustom = timeline.Audio.HasCustomAudioEdits;
            if (!hasCustom)
            {
                var cached = prober?.TryCachedInfo(path);
                if (cached != null && cached.AudioStreams != null && cached.AudioStreams.Count > 0)
                {
                    timeline.Audio.ResetFromStreams(cached.AudioStreams);
                }
                else
                {
                    var embTracks = Tracks("audio").Where(t => !t.External).OrderBy(t => t.Id).ToList();
                    if (embTracks.Count > 0)
                    {
                        var streams = new List<AudioStreamInfo>();
                        for (int i = 0; i < embTracks.Count; i++)
                        {
                            var tr = embTracks[i];
                            streams.Add(new AudioStreamInfo
                            {
                                StreamIndex = tr.FfIndex >= 0 ? tr.FfIndex : i,
                                AudioIndex = i,
                                Codec = tr.Codec,
                                Title = tr.Title,
                                Language = tr.Lang,
                                Label = MediaProbe.AudioStreamLabel(i, tr.Title, tr.Lang, 0),
                            });
                        }
                        timeline.Audio.ResetFromStreams(streams);
                    }
                    else
                    {
                        timeline.Audio.ResetDefault(true);
                    }
                }
                if (!IsStream && !string.IsNullOrEmpty(path) && string.IsNullOrEmpty(editingOriginalEntryId))
                    editAudioStore.TryRestore(path, player.State.Duration, timeline.Audio, timeline.Segments, FileExists);
            }

            editAudioPreview.Enter(player);
            SyncEditAudioPreview(player.State.Position);
            if (timeline.Audio.Layers.Count > 1) OpenAudioDrawer();
            _ = ProbeAndScanWaveformsAsync(path);
        }

        async Task RefreshSavedOriginalForCurrentAsync(string path)
        {
            CancelAndDispose(ref originalLookupCts);
            if (closing || !editMode || IsStream || string.IsNullOrEmpty(path))
            {
                activeOriginalEntry = null;
                bar.HasSavedOriginal = false;
                bar.EditingOriginal = false;
                bar.Invalidate();
                return;
            }
            var cts = new CancellationTokenSource();
            originalLookupCts = cts;
            var ct = cts.Token;
            try
            {
                var found = await Task.Run(() => originalsVault.FindForVideo(path), ct);
                if (closing || ct.IsCancellationRequested || !editMode || player == null) return;
                if (!string.Equals(player.State.Path, path, StringComparison.OrdinalIgnoreCase)) return;
                activeOriginalEntry = found;
                bar.HasSavedOriginal = found != null;
                bar.EditingOriginal = !string.IsNullOrEmpty(editingOriginalEntryId);
                bar.Invalidate();
            }
            catch { }
        }

        void OpenOriginalMenu(Rectangle anchor)
        {
            if (!editMode || activeOriginalEntry == null || PopupMenu.ShouldSwallowTrigger(bar, "original")) return;
            var items = new List<PopupItem>
            {
                PopupItem.Header("Saved original"),
                new PopupItem
                {
                    Text = "Edit original again",
                    Detail = "Load uncut video with saved edits",
                    Disabled = !string.IsNullOrEmpty(editingOriginalEntryId),
                    Click = () => Log.Safe(BeginEditOriginalAgain),
                },
                new PopupItem
                {
                    Text = "Revert to original",
                    Detail = "Restore uncut file and recycle edit",
                    Click = () => Log.Safe(() => { _ = RevertCurrentToOriginalAsync(); }),
                },
                new PopupItem { Kind = PopupKind.Separator },
                new PopupItem
                {
                    Text = "Delete saved original",
                    Detail = "Free disk space, keep edited video",
                    Click = () => Log.Safe(DeleteSavedOriginalForCurrent),
                },
            };
            var menu = new PopupMenu(s, items, 9, S(248)) { PreferAbove = true };
            menu.OpenAt(bar, anchor, "original");
        }

        void BeginEditOriginalAgain()
        {
            if (closing || !editMode || player == null || activeOriginalEntry == null) return;
            string backupPath = activeOriginalEntry.BackupPath(originalsVault.VaultDir);
            if (!File.Exists(backupPath))
            {
                originalsVault.RemoveEntry(activeOriginalEntry.Id, deleteBackup: false);
                activeOriginalEntry = null;
                bar.HasSavedOriginal = false;
                bar.Invalidate();
                ShowToast("Saved original was not found");
                return;
            }
            var recipe = originalsVault.LoadRecipe(activeOriginalEntry) ?? new EditRecipe();
            editingOriginalReturnPath = player.State.Path;
            editingOriginalEntryId = activeOriginalEntry.Id;
            pendingOriginalRecipe = recipe;
            bar.HasSavedOriginal = true;
            bar.EditingOriginal = true;
            Open(backupPath);
        }

        async Task RevertCurrentToOriginalAsync()
        {
            if (closing || player == null || activeOriginalEntry == null) return;
            var entry = activeOriginalEntry;
            string editedPath = !string.IsNullOrEmpty(editingOriginalReturnPath) ? editingOriginalReturnPath : player.State.Path;
            if (string.IsNullOrEmpty(editedPath)) return;

            Action unload = () =>
            {
                void DoUnload()
                {
                    if (closing || player == null) return;
                    probeCts?.Cancel();
                    thumbCts?.Cancel();
                    CancelSeekThumbs();
                    CancelAniSkip();
                    CancelSubSync();
                    player.Command("stop");
                }
                if (InvokeRequired) Invoke((Action)DoUnload);
                else DoUnload();
            };

            var res = await originalsVault.RevertToOriginalAsync(entry, editedPath, unload, Native.SendToRecycleBin);
            if (closing) return;

            if (!res.Ok)
            {
                if (res.UnloadedCurrent && File.Exists(editedPath)) Open(editedPath);
                ShowToast(res.Error ?? "Couldn't revert to original");
                return;
            }

            prober?.Invalidate(editedPath);
            prober?.Invalidate(res.RestoredPath);
            thumbCache?.Invalidate(editedPath);
            thumbCache?.Invalidate(res.RestoredPath);
            seekThumbs?.Reset();
            resumeStore.RemoveAllForPath(editedPath);
            if (!string.Equals(editedPath, res.RestoredPath, StringComparison.OrdinalIgnoreCase))
                resumeStore.RemoveAllForPath(res.RestoredPath);
            queue.ReplacePath(editedPath, res.RestoredPath, 0);

            editingOriginalReturnPath = null;
            editingOriginalEntryId = null;
            pendingOriginalRecipe = null;
            activeOriginalEntry = null;
            bar.HasSavedOriginal = false;
            bar.EditingOriginal = false;
            SetEditMode(false);
            Open(res.RestoredPath);
            ShowToast("Reverted to original");
        }

        void DeleteSavedOriginalForCurrent()
        {
            if (closing || activeOriginalEntry == null) return;
            var entry = activeOriginalEntry;
            string returnPath = editingOriginalReturnPath;
            editingOriginalReturnPath = null;
            editingOriginalEntryId = null;
            pendingOriginalRecipe = null;
            activeOriginalEntry = null;
            bar.HasSavedOriginal = false;
            bar.EditingOriginal = false;

            if (!string.IsNullOrEmpty(returnPath) && player != null)
            {
                // Unload the vault backup before deleting it, then reload the edited video cleanly
                player.Command("stop");
                originalsVault.RemoveEntry(entry.Id, deleteBackup: true);
                if (File.Exists(returnPath)) Open(returnPath);
            }
            else
            {
                originalsVault.RemoveEntry(entry.Id, deleteBackup: true);
            }
            bar.Invalidate();
            ShowToast("Removed saved original");
        }

        void SyncEditAudioPreview(double posSec)
        {
            if (!editMode || player == null || !editAudioPreview.Active) return;
            editAudioPreview.Sync(player, timeline, posSec, out string fallbackToast);
            if (!string.IsNullOrEmpty(fallbackToast)) ShowToast(fallbackToast);
        }

        async Task ProbeAndScanWaveformsAsync(string path)
        {
            if (string.IsNullOrEmpty(path) || PlayerFactory != null || closing || !editMode) return;
            try
            {
                // Probe embedded audio streams if not yet cached, and refresh untouched layer labels
                if (prober != null && prober.TryCachedInfo(path) == null)
                {
                    var info = await prober.ProbeInfoAsync(path, CancellationToken.None);
                    if (closing || !editMode || !string.Equals(player?.State.Path, path, StringComparison.OrdinalIgnoreCase)) return;
                    if (info != null && info.AudioStreams != null && info.AudioStreams.Count > 0 && !timeline.Audio.HasCustomAudioEdits)
                    {
                        int prevCount = timeline.Audio.Layers.Count;
                        timeline.Audio.ResetFromStreams(info.AudioStreams);
                        if (!IsStream && !string.IsNullOrEmpty(path))
                            editAudioStore.TryRestore(path, info.Duration > 0 ? info.Duration : (player?.State.Duration ?? 0), timeline.Audio, timeline.Segments, FileExists);
                        if (timeline.Audio.Layers.Count > 1 && prevCount <= 1) OpenAudioDrawer();
                        EditChanged();
                    }
                }

                string ffmpeg = tools.FindFfmpeg();
                if (string.IsNullOrEmpty(ffmpeg))
                    ffmpeg = await tools.EnsureFfmpegAsync(p => { }, CancellationToken.None);
                if (string.IsNullOrEmpty(ffmpeg) || closing || !editMode || !string.Equals(player?.State.Path, path, StringComparison.OrdinalIgnoreCase)) return;

                var layersSnapshot = timeline.Audio.Layers.ToList();
                foreach (var layer in layersSnapshot)
                {
                    if (closing || !editMode) return;
                    _ = ScanLayerWaveformAsync(ffmpeg, path, layer);
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async Task ScanLayerWaveformAsync(string ffmpegExe, string videoPath, AudioLayer layer)
        {
            if (layer == null || string.IsNullOrEmpty(ffmpegExe) || closing || !editMode) return;
            string srcPath = layer.Kind == AudioLayerKind.External ? layer.FilePath : videoPath;
            int streamIdx = layer.Kind == AudioLayerKind.External ? 0 : layer.EmbeddedStreamIndex;
            if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return;

            if (audioDrawer != null && !audioDrawer.IsClosingOrDisposed)
                audioDrawer.SetLayerScanning(layer.Id, true);

            try
            {
                var wf = await waveformScanner.ScanAsync(ffmpegExe, srcPath, streamIdx, AudioWaveform.DefaultBuckets);
                if (closing || !editMode || timeline.Audio.FindLayer(layer.Id) == null) return;
                if (layer.Kind == AudioLayerKind.External && wf.DurationSec > 0.05 && layer.SourceDurationSec <= 0.05)
                    layer.SourceDurationSec = wf.DurationSec;
                layerWaveforms[layer.Id] = wf.Peaks;
                if (audioDrawer != null && !audioDrawer.IsClosingOrDisposed)
                {
                    audioDrawer.SetWaveform(layer.Id, wf.Peaks);
                    audioDrawer.Invalidate();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void ToggleAudioDrawer()
        {
            if (!editMode) return;
            if (audioDrawer != null && !audioDrawer.IsClosingOrDisposed && audioDrawer.Visible)
                CloseAudioDrawer(instant: false);
            else
                OpenAudioDrawer();
        }

        void OpenAudioDrawer()
        {
            if (!editMode || closing) return;
            EnsureTimelineInitialized();
            if (audioDrawer == null || audioDrawer.IsClosingOrDisposed)
            {
                var drawer = new AudioLanesDrawer(s, timeline, history);
                drawer.AudioChanged += EditChanged;
                drawer.AddAudioRequested += () => BeginInvoke((Action)AddExternalAudioFile);
                drawer.RemoveLayerRequested += RemoveExternalAudioLayer;
                drawer.DrawerClosed += () =>
                {
                    if (audioDrawer == drawer) audioDrawer = null;
                    bar.AudioDrawerOpen = false;
                    bar.Invalidate();
                };
                foreach (var kv in layerWaveforms) drawer.SetWaveform(kv.Key, kv.Value);
                audioDrawer = drawer;
            }
            if (player != null) audioDrawer.SetPlayback(player.State.Position, player.State.Duration);
            audioDrawer.OpenAbove(this, BarScreenBounds);
            bar.AudioDrawerOpen = true;
            bar.Invalidate();
        }

        void CloseAudioDrawer(bool instant)
        {
            var d = audioDrawer;
            audioDrawer = null;
            bar.AudioDrawerOpen = false;
            if (d != null && !d.IsClosingOrDisposed) d.CloseDrawer(instant);
            bar.Invalidate();
        }

        void AddExternalAudioFile()
        {
            if (!editMode || closing || player?.State.HasFile != true) return;
            using (var ofd = new OpenFileDialog
            {
                Title = "Add audio layer",
                Filter = "Audio files|*.mp3;*.wav;*.m4a;*.aac;*.flac;*.ogg;*.opus|All files|*.*",
                CheckFileExists = true,
            })
            {
                modal = true;
                DialogResult res;
                try { res = ofd.ShowDialog(this); }
                finally { modal = false; }
                if (res != DialogResult.OK || string.IsNullOrWhiteSpace(ofd.FileName)) return;
                if (!EditAudio.IsSupportedAudioFile(ofd.FileName))
                {
                    ShowToast("Unsupported audio format");
                    return;
                }
                AudioLayer added = null;
                if (history.Do("Add audio", () => { added = timeline.Audio.AddExternalLayer(ofd.FileName); return added != null; }) && added != null)
                {
                    OpenAudioDrawer();
                    EditChanged();
                    ShowToast("Added " + added.DisplayName);
                    string ffmpeg = tools.FindFfmpeg();
                    if (!string.IsNullOrEmpty(ffmpeg) && PlayerFactory == null)
                        _ = ScanLayerWaveformAsync(ffmpeg, player.State.Path, added);
                }
            }
        }

        void RemoveExternalAudioLayer(string layerId)
        {
            if (!editMode || string.IsNullOrEmpty(layerId)) return;
            if (history.Do("Remove audio", () => timeline.Audio.RemoveLayer(layerId)))
            {
                layerWaveforms.Remove(layerId);
                EditChanged();
            }
        }

        void OpenPartsPopup(Rectangle anchor)
        {
            if (!editMode || PopupMenu.ShouldSwallowTrigger(bar, "parts")) return;
            EnsureTimelineInitialized();
            var pop = new PartsPopup(s, timeline, history);
            pop.SelectPart += idx =>
            {
                timeline.SelectIndex(idx);
                if (timeline.Current != null && player != null)
                    player.Command("seek", timeline.Current.Start.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
                bar.Invalidate();
            };
            pop.TimelineChanged += EditChanged;
            pop.FormClosed += (o, e) => { if (partsPop == pop) partsPop = null; };
            partsPop = pop;
            // where the bar settles, shown or not, even while it is still sliding in (opened by its key)
            // (above the whole bar, so the seek bar and its handles stay in view)
            var barRect = barDocked ? BarScreenBounds : barWin.RestBounds;
            var screen = new Rectangle(barRect.Left + (barDocked ? 0 : bar.Left) + anchor.X, barRect.Top, anchor.Width, barRect.Height);
            pop.OpenAt(bar, anchor, "parts", screen);
            if (pop.Owner == null) pop.Owner = this;     // the bar's window gets its owner once it first shows
        }

        void OpenQueuePopup(Rectangle anchor)
        {
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            if (PopupMenu.ShouldSwallowTrigger(bar, "queue")) return;
            ShowQueuePopup(anchor);
        }

        void ShowQueuePopup(Rectangle anchor)
        {
            queue.SetOrder(st.QueueOrder);
            queue.SetShuffle(st.QueueShuffle);
            queue.SetRepeat(st.QueueRepeat);
            queue.SetCurrent(QueueCur, player.State.Duration);
            queue.Rescan();
            streamFrames.Attach();
            foreach (var it in queue.Items)
            {
                string rk = ResumeKeyForQueueItem(it);
                it.Watched = !string.IsNullOrEmpty(rk) && resumeStore.IsWatched(rk);
            }

            var pop = new QueuePopup(s, queue, () => st.AutoPlayNext, () => { st.AutoPlayNext = !st.AutoPlayNext; SaveSoon(); })
            {
                ShuffleShortcut = st.Shortcuts.Text("shuffle"),
                RepeatShortcut = st.Shortcuts.Text("repeat"),
            };
            pop.PlayVideo += path => OpenFromQueue(path);
            pop.RemoveVideo += path => { queue.Remove(path); };
            pop.MarkUnwatched += path =>
            {
                var it = queue.Items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
                string rk = ResumeKeyForQueueItem(it) ?? path;
                resumeStore.MarkUnwatched(rk);
            };
            pop.OrderChanged += SetQueueOrder;
            pop.ShuffleToggled += ToggleShuffle;
            pop.RepeatCycled += CycleRepeat;
            pop.ClearQueue += ClearUpNextQueue;
            pop.RenameFolder = QueueRenameFolder;
            pop.RenameRequested += () => BeginInvoke((Action)RenameFromQueue);
            pop.UndoRequested += () => BeginInvoke((Action)UndoRenameFromQueue);
            pop.FormClosed += (o, e) => { if (queuePop == pop) { queuePop = null; thumbCts?.Cancel(); } };
            queuePop = pop;
            pop.OpenAt(bar, anchor, "queue");

            StartQueueThumbs(pop);
        }

        bool QueuePopupOpen => queuePop != null && !queuePop.IsClosingOrDisposed;

        // a new video while the queue is up (picked from it, or played on): the popup follows
        void RefreshQueuePopup()
        {
            if (!QueuePopupOpen) return;
            foreach (var it in queue.Items)
            {
                string rk = ResumeKeyForQueueItem(it);
                it.Watched = !string.IsNullOrEmpty(rk) && resumeStore.IsWatched(rk);
            }
            streamFrames.Attach();
            queuePop.CurrentChanged();
            StartQueueThumbs(queuePop);
        }

        // the bars moved or changed width: keep the popup on the queue button
        void FollowQueueButton()
        {
            if (!QueuePopupOpen) return;
            var r = bar.Hits.TryGetValue("queue", out var q) ? q : bar.ClientRectangle;
            var screen = barDocked && bar.IsHandleCreated
                ? bar.RectangleToScreen(r)
                : new Rectangle(barWin.Left + bar.Left + r.X, barWin.Top + bar.Top + r.Y, r.Width, r.Height);
            queuePop.Follow(screen);
        }

        void StartQueueThumbs(QueuePopup pop)
        {
            if (PlayerFactory != null || thumbCache == null || pop == null) return;
            thumbCts?.Cancel();
            thumbCts?.Dispose();
            thumbCts = new CancellationTokenSource();
            _ = QueueThumbs.FillAsync(queue, QueueThumbSource, thumbCache.EnsureAsync, pop.RefreshView,
                () => closing || pop.IsClosingOrDisposed, thumbCts.Token);
        }

        // a stream has no file to take a picture from: ask the player for the frame on screen, once per load
        async Task GrabStreamFrameAsync()
        {
            string url = loadingPath;
            string key = QueueCur ?? url;       // the picture belongs to the queue row, whatever address mpv was given
            if (!IsStream || string.IsNullOrEmpty(url) || streamFrameFor == key) return;
            streamFrameFor = key;
            try
            {
                await Task.Delay(Math.Max(0, StreamFrameDelayMs));
                if (!StillStreaming(url) || HasFilePicture(key)) return;
                var frame = await StreamFrames.GrabAsync(player.SaveFrameAsync);
                if (frame == null) return;
                if (!StillStreaming(url)) { frame.Dispose(); return; }
                streamFrames.Put(key, frame);
                if (QueuePopupOpen) queuePop.RefreshView();
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        bool StillStreaming(string url) => !closing && !IsDisposed && player != null && IsStream && loadingPath == url &&
            string.Equals(player.State.Path, url, StringComparison.OrdinalIgnoreCase);

        // the row already has, or can decode, a picture from a file
        bool HasFilePicture(string url)
        {
            var it = queue.Items.FirstOrDefault(x => string.Equals(x.Path, url, StringComparison.OrdinalIgnoreCase));
            if (it == null) return false;
            if (it.Thumbnail != null && !ReferenceEquals(it.Thumbnail, streamFrames.Get(url))) return true;
            return QueueThumbSource(it) != null;
        }

        // the file a queue row's picture comes from: the video itself, or a stream that has finished saving to disk
        string QueueThumbSource(QueueItem it)
        {
            if (it == null || string.IsNullOrEmpty(it.Path)) return null;
            if (!UpNextQueue.IsUrl(it.Path)) return it.Path;
            if (IsStream && it.IsCurrent && streamDownloader != null && streamDownloader.IsCompleted &&
                System.IO.File.Exists(streamDownloader.SavedFilePath)) return streamDownloader.SavedFilePath;
            return null;
        }

        // ---------------------------------------------------------------- undo and redo
        void UndoEdit()
        {
            if (!editMode) return;
            string name = history.UndoName;
            if (!history.Undo()) { ShowToast("Nothing to undo"); return; }
            EditChanged();
            ShowToast("Undo " + name.ToLowerInvariant());
        }

        void RedoEdit()
        {
            if (!editMode) return;
            string name = history.RedoName;
            if (!history.Redo()) { ShowToast("Nothing to redo"); return; }
            EditChanged();
            ShowToast("Redo " + name.ToLowerInvariant());
        }

        // ---------------------------------------------------------------- the picture's sizes and the crop
        static int Int(string v) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) ? i : 0;

        // the video as stored (mpv's video-params) and the rotation its file asks for
        void Stored(out int w, out int h, out int rotation)
        {
            w = Int(player?.Get("video-params/w"));
            h = Int(player?.Get("video-params/h"));
            rotation = MediaProbe.NormalizeRotation(Int(player?.Get("video-params/rotate")));
            if (w > 1 && h > 1) return;
            // not known yet: what is shown, already turned
            w = Math.Max(2, player?.State.VideoW ?? 0);
            h = Math.Max(2, player?.State.VideoH ?? 0);
            rotation = 0;
        }

        Size FramePixels() { Stored(out int w, out int h, out int r); return EditCrop.FrameSize(w, h, r); }

        // the picture as it is on screen, in export pixels (Blend's own Rotate turns it)
        Size ShownPixels()
        {
            var f = FramePixels();
            int r = Rotation;
            return r == 90 || r == 270 ? new Size(f.Height, f.Width) : f;
        }

        RectangleF FrameToShown(RectangleF n) => EditCrop.Rotate(n, Rotation);
        RectangleF ShownToFrame(RectangleF n) => EditCrop.Rotate(n, 360 - Rotation);

        RectangleF CurrentVideoDisplayRect()
        {
            var host = video.Size;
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
            int vw = player?.State.VideoW ?? 0, vh = player?.State.VideoH ?? 0;
            if (vw <= 0 || vh <= 0) { var p = ShownPixels(); vw = p.Width; vh = p.Height; }
            return EditCrop.FitRect(host, vw, vh);
        }

        // What mpv shows. Cropping: the whole picture (no crop, no zoom) under the frame. In the editor with a crop:
        // the crop itself, so Done shows the result. Otherwise whatever Remove black bars wants.
        void ApplyLiveCrop()
        {
            if (player == null) return;
            if (editMode && (cropMode || history.Crop.HasValue))
            {
                string want = "";
                if (!cropMode)
                {
                    Stored(out int w, out int h, out int r);
                    want = EditCrop.ForMpv(history.Crop.Value, w, h, r).ToMpv();
                }
                player.Set("video-crop", want);
                player.Set("panscan", "0");
                liveCrop = true;
                return;
            }
            if (!liveCrop) return;
            liveCrop = false;
            if (bars != null && bars.On && bars.Current.HasValue)
            {
                player.Set("video-crop", bars.Current.Value.ToMpv());
                bars.Refit(video.Width, video.Height);
            }
            else { player.Set("video-crop", ""); player.Set("panscan", "0"); }
        }

        void ConfigureCropOverlay()
        {
            if (cropOverlay == null || player == null) return;
            var shown = ShownPixels();
            var screenClient = video.RectangleToScreen(video.ClientRectangle);
            cropOverlay.Configure(screenClient, CurrentVideoDisplayRect(), shown.Width, shown.Height, FrameToShown(history.Crop ?? EditCrop.Full));
        }

        void RaiseBarsAboveCrop()
        {
            if (topWin.IsHandleCreated && topWin.Visible) Native.SetWindowPos(topWin.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
            if (!barDocked && barWin.IsHandleCreated && barWin.Visible) Native.SetWindowPos(barWin.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0013);
        }

        void SetCrop(string name, RectangleF? frameCrop)
        {
            RectangleF? val = frameCrop.HasValue && !EditCrop.IsFull(frameCrop.Value) ? frameCrop : null;
            history.Do(name, () => { history.Crop = val; return true; });
            EditChanged();
        }

        void ToggleCropMode()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return; }
            if (player?.State.HasFile != true) return;
            if (cropMode) { CloseCropMode(); return; }
            if (!editMode) SetEditMode(true);
            PopupMenu.CloseCurrent();
            cropMode = true;
            bar.CropMode = true;
            ResetZoom(false);    // the frame maps to the whole, unzoomed picture
            ApplyLiveCrop();     // the whole picture under the frame

            if (cropOverlay == null)
            {
                cropOverlay = new CropOverlay(s);
                cropOverlay.CropChanged += (n, final) =>
                {
                    var frame = ShownToFrame(n);
                    RectangleF? val = EditCrop.IsFull(frame) ? (RectangleF?)null : frame;
                    if (!final)
                    {
                        if (!history.InGesture) history.Begin("Crop");
                        history.Crop = val;
                    }
                    else if (history.InGesture) { history.Crop = val; history.End(); }
                    else history.Do("Crop", () => { history.Crop = val; return true; });
                    bar.HasEditCrop = history.Crop.HasValue;
                    bar.Invalidate();
                };
                cropOverlay.MatchBlackBars += async () =>
                {
                    if (bars == null || player == null) return;
                    var frame = FramePixels();
                    ShowToast("Looking for black bars");
                    var det = await bars.DetectForFileAsync(player.State.Path, player.State.Duration, frame.Width, frame.Height);
                    if (closing || player == null) return;
                    if (det.HasValue) { SetCrop("Crop", EditCrop.FromPixels(det.Value, frame.Width, frame.Height)); ShowToast("Matched the black bars"); }
                    else ShowToast("No black bars found");
                };
                cropOverlay.ResetCrop += () => SetCrop("Crop", null);
                cropOverlay.CloseCrop += CloseCropMode;
                cropOverlay.MenuWanted += ShowContextMenu;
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
            ApplyLiveCrop();     // the crop itself now, or back to the black bars
            bar.Invalidate();
        }

        // ---------------------------------------------------------------- the edits (each one undoable)
        bool ReadyToEdit()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return false; }
            if (player?.State.HasFile != true) return false;
            if (!editMode) SetEditMode(true);
            EnsureTimelineInitialized();
            return timeline.HasContent;
        }

        void MarkIn()
        {
            if (!ReadyToEdit()) return;
            if (history.Do("Start", () => timeline.SetIn(player.State.Position, bar.Keyframes, st.SnapKeyframes)))
                ShowToast("Start " + BottomBar.Time(timeline.Current.Start));
            EditChanged();
        }

        void MarkOut()
        {
            if (!ReadyToEdit()) return;
            if (history.Do("End", () => timeline.SetOut(player.State.Position, bar.Keyframes, st.SnapKeyframes)))
                ShowToast("End " + BottomBar.Time(timeline.Current.End));
            EditChanged();
        }

        void SplitAtPlayhead()
        {
            if (!ReadyToEdit()) return;
            if (history.Do("Split", () => timeline.SplitAt(player.State.Position))) ShowToast("Split at " + BottomBar.Time(player.State.Position));
            else ShowToast("Move the playhead inside a part to split");
            EditChanged();
        }

        void ToggleKeepSegment()
        {
            if (!editMode || timeline.Current == null) return;
            if (history.Do("Keep or cut", () => timeline.ToggleKeep())) ShowToast(timeline.Current.Keep ? "Keeping this part" : "Cutting this part");
            EditChanged();
        }

        void DeleteSelectedPart()
        {
            if (!editMode) return;
            if (history.Do("Delete part", () => timeline.RemoveSegment())) ShowToast("Part deleted");
            else ShowToast(timeline.Segments.Count <= 1 ? "Split first to delete a part" : "Keep at least one part");
            EditChanged();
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
            if (!editMode) return;
            double d = player?.State.Duration ?? timeline.TotalDuration;
            if (history.Do("Reset", () => { timeline.Reset(d); history.Crop = null; return true; })) ShowToast("Cuts and crop cleared");
            EditChanged();
        }

        // dragging a Start or End handle on the seek bar: one undo step for the whole drag
        void TrimHandle(bool isIn, double sec)
        {
            EnsureTimelineInitialized();
            if (!history.InGesture) history.Begin(isIn ? "Start" : "End");
            bool ok = isIn
                ? timeline.SetIn(sec, bar.Keyframes, st.SnapKeyframes)
                : timeline.SetOut(sec, bar.Keyframes, st.SnapKeyframes);
            if (!ok || timeline.Current == null || player == null) return;
            double preview = isIn ? timeline.Current.Start : timeline.Current.End;
            player.Command("seek", preview.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
        }

        void TrimDone()
        {
            history.End();
            EditChanged();
        }

        public Func<bool> CastOpener { get; set; }     // tests: stands in for launching Windows Cast

        void OpenCastFlyout()
        {
            try
            {
                if (CastOpener != null)
                {
                    if (!CastOpener()) ShowToast("Couldn't open Cast");
                    return;
                }
                if (TryOpenCastUri() || TrySendWinK()) return;
                ShowToast("Couldn't open Cast");
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                ShowToast("Couldn't open Cast");
            }
        }

        static bool TryOpenCastUri()
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings-connectabledevices:devicediscovery") { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CastInput { public uint type; public CastInputUnion u; }

        [StructLayout(LayoutKind.Explicit)]
        struct CastInputUnion
        {
            [FieldOffset(0)] public CastMouseInput mi;
            [FieldOffset(0)] public CastKeybdInput ki;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct CastMouseInput { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        struct CastKeybdInput { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint nInputs, CastInput[] pInputs, int cbSize);

        static bool TrySendWinK()
        {
            try
            {
                const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 2;
                const ushort VK_LWIN = 0x5B, VK_K = 0x4B;
                var inputs = new[]
                {
                    new CastInput { type = INPUT_KEYBOARD, u = new CastInputUnion { ki = new CastKeybdInput { wVk = VK_LWIN } } },
                    new CastInput { type = INPUT_KEYBOARD, u = new CastInputUnion { ki = new CastKeybdInput { wVk = VK_K } } },
                    new CastInput { type = INPUT_KEYBOARD, u = new CastInputUnion { ki = new CastKeybdInput { wVk = VK_K, dwFlags = KEYEVENTF_KEYUP } } },
                    new CastInput { type = INPUT_KEYBOARD, u = new CastInputUnion { ki = new CastKeybdInput { wVk = VK_LWIN, dwFlags = KEYEVENTF_KEYUP } } },
                };
                return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(CastInput))) == inputs.Length;
            }
            catch { return false; }
        }

        // ---------------------------------------------------------------- export
        bool exportPreparing;            // a second click while the video is still being probed opens nothing more
        public Action ExportOpener { get; set; }      // tests: stands in for the export window

        async void OpenExport()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return; }
            if (player?.State.HasFile != true) { ShowToast("Open a video first"); return; }
            if (exportPreparing) return;
            if (ExportOpener != null) { ExportOpener(); return; }
            EnsureTimelineInitialized();
            if (timeline.KeptCount == 0) { ShowToast("Keep at least one part to export"); return; }
            CloseCropMode();
            partsPop?.ClosePopup();
            history.End();
            var ps = player.State;
            string path = ps.Path;
            var shownFrame = FramePixels();
            double dur = ps.Duration;
            bool hasAudio = ps.Tracks.Count == 0 || ps.Tracks.Any(t => t.Type == "audio");

            MediaInfo info = prober?.TryCachedInfo(path);
            if (info == null)
            {
                Stored(out int sw, out int sh, out int srot);
                info = new MediaInfo { Path = path, Duration = dur, Width = sw, Height = sh, SourceRotation = srot, HasVideo = true, HasAudio = hasAudio };
                if (PlayerFactory == null && prober != null)
                {
                    exportPreparing = true;
                    try
                    {
                        var probed = await prober.ProbeInfoAsync(path, CancellationToken.None);
                        if (probed.Duration > 0 || probed.Width > 0) info = probed;
                    }
                    catch { }
                    finally { exportPreparing = false; }
                }
            }
            if (closing || player == null) return;
            var kf = prober?.TryCachedKeyframes(path) ?? bar.Keyframes;
            // the crop in the pixels ffmpeg will see (it turns the picture by the file's rotation first)
            var crop = EditCrop.ForExport(history.Crop, info.Width, info.Height, info.SourceRotation);
            var frame = EditCrop.FrameSize(info.Width, info.Height, info.SourceRotation);

            double preSavePos = ps.Position;
            bool preSavePaused = ps.Paused;

            Action unloadForSave = () =>
            {
                void DoUnload()
                {
                    if (closing || player == null) return;
                    if (player.State.HasFile && string.Equals(player.State.Path, path, StringComparison.OrdinalIgnoreCase))
                    {
                        preSavePos = player.State.Position;
                        preSavePaused = player.State.Paused;
                        probeCts?.Cancel();
                        thumbCts?.Cancel();
                        CancelSeekThumbs();
                        CancelAniSkip();
                        CancelSubSync();
                        player.Command("stop");
                    }
                }
                if (InvokeRequired) Invoke((Action)DoUnload);
                else DoUnload();
            };

            string replaceTarget = editingOriginalReturnPath;
            string replaceEntryId = editingOriginalEntryId;
            Func<EditRecipe> captureRecipe = () => EditRecipe.Capture(timeline, history.Crop, Rotation);

            Action<SafeReplaceResult, List<EditSegment>> handleSaved = (res, kept) =>
            {
                if (closing || res == null || !res.Ok) return;
                string logicalOldPath = !string.IsNullOrEmpty(replaceTarget) ? replaceTarget : path;
                editingOriginalReturnPath = null;
                editingOriginalEntryId = null;
                pendingOriginalRecipe = null;
                activeOriginalEntry = null;
                bar.HasSavedOriginal = false;
                bar.EditingOriginal = false;

                prober?.Invalidate(path);
                prober?.Invalidate(logicalOldPath);
                prober?.Invalidate(res.FinalPath);
                thumbCache?.Invalidate(path);
                thumbCache?.Invalidate(logicalOldPath);
                thumbCache?.Invalidate(res.FinalPath);
                seekThumbs?.Reset();

                double newPos = SafeReplace.AdjustPosition(preSavePos, kept, res.NewDuration);
                resumeStore.RemoveAllForPath(logicalOldPath);
                if (!string.Equals(logicalOldPath, res.FinalPath, StringComparison.OrdinalIgnoreCase))
                    resumeStore.RemoveAllForPath(res.FinalPath);
                if (newPos >= ResumeStore.MinSaveSeconds && res.NewDuration > 0)
                    resumeStore.RecordProgress(res.FinalPath, newPos, res.NewDuration, null);

                queue.ReplacePath(logicalOldPath, res.FinalPath, res.NewDuration);
                pendingSaveReopenPath = res.FinalPath;
                pendingSaveReopenPos = newPos;
                pendingSaveReopenPaused = preSavePaused;
                Open(res.FinalPath);
                if (res.OriginalKept) ShowToast("Saved (original kept)");
            };

            Action handleSaveFailedAfterUnload = () =>
            {
                if (closing || !File.Exists(path)) return;
                pendingSaveReopenPath = path;
                pendingSaveReopenPos = preSavePos;
                pendingSaveReopenPaused = preSavePaused;
                Open(path);
            };

            Func<string, CancellationToken, Task<MediaInfo>> probeTemp = async (tempPath, ct) =>
            {
                if (prober != null)
                {
                    prober.Invalidate(tempPath);
                    var probed = await prober.ProbeInfoAsync(tempPath, ct);
                    prober.Invalidate(tempPath);
                    return probed;
                }
                return null;
            };

            bool exported;
            using (var f = new EditExportForm(
                s, st, path, timeline, info, kf, bars?.Current, Rotation,
                () => tools.EnsureFfmpegAsync(p => { }, CancellationToken.None),
                (p, d) => bars != null ? bars.DetectForFileAsync(p, d, frame.Width > 0 ? frame.Width : shownFrame.Width, frame.Height > 0 ? frame.Height : shownFrame.Height) : Task.FromResult<CropRect?>(null),
                ClipboardFileSink, crop, probeTemp, unloadForSave, handleSaved, handleSaveFailedAfterUnload,
                timeline.Audio, originalsVault, captureRecipe, replaceTarget, replaceEntryId))
            {
                if (miniMode) f.StartPosition = FormStartPosition.CenterScreen;
                f.TopMost = TopMost;
                WithDialog(() => f.ShowDialog(this));
                exported = f.Exported;
            }
            // a finished export closes the editor; the parts stay for this video if it is opened again
            if (exported && !closing) SetEditMode(false);
        }

        // the video area on screen, less the room the bottom bar takes when asked
        Rectangle ToastArea(bool aboveBar)
        {
            var r = RectangleToScreen(ClientRectangle);
            if (aboveBar && !setupShowing)
            {
                if (barDocked && dockBar != null && dockBar.Visible)
                    r.Height = Math.Max(S(60), r.Height - dockBar.Height);
                else
                {
                    OverlayLayout(r, s, out _, out var b);
                    r.Height = Math.Max(S(60), b.Top - r.Top + S(14));
                }
            }
            return r;
        }

        public void ShowToast(string msg)
        {
            if (closing || !IsHandleCreated || !Visible) return;
            var r = ToastArea(BottomBarShown);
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

        // Esc: closes the crop frame, then leaves fullscreen, then closes the editor
        public bool HandleKey(Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (cropMode) { CloseCropMode(); return true; }
                if (fullscreen) { ToggleFullscreen(); return true; }
                if (editMode) { SetEditMode(false); return true; }
                return false;
            }
            if (editMode && keyData == Keys.Back && player != null && !setupShowing)
            {
                DeleteSelectedPart();
                return true;
            }
            if (keyData == (Keys.Control | Keys.V) && TryOpenClipboardStream()) return true;
            string action = st.Shortcuts.Find(keyData);
            if (action == null) return false;
            if (action == "fullscreen") { ToggleFullscreen(); return true; }
            if (action == "pin") { SetPin(!st.KeepOnTop, false); return true; }
            if (action == "cast") { BeginInvoke((Action)OpenCastFlyout); return true; }
            if (player == null || setupShowing) return false;
            // Spacebar on EmptyView resumes the most recently played existing local video
            if (keyData == Keys.Space && !player.State.HasFile && !modal && !PopupMenu.IsOpen && !(ActiveControl is TextBoxBase) && recentMedia.Count > 0)
            {
                ResumeLastPlayed();
                return true;
            }
            // With no media open, ONLY window/open/settings shortcuts work; playback/seek/volume keys do nothing
            if (!player.State.HasFile && action != "open" && action != "openstream" && action != "settings") return false;
            // editor keys only mean something while it is open (Ctrl+Z in the player does nothing)
            if (!editMode && EditorOnly.Contains(action)) return false;
            RunAction(action);
            return true;
        }

        static readonly HashSet<string> EditorOnly = new HashSet<string> { "keep", "delpart", "undo", "redo", "crop", "snapkf", "exitedit" };

        public void RunAction(string action)
        {
            switch (action)
            {
                case "keep": ToggleKeepSegment(); break;
                case "delpart": DeleteSelectedPart(); break;
                case "undo": UndoEdit(); break;
                case "redo": RedoEdit(); break;
                case "crop": ToggleCropMode(); break;
                case "snapkf": ToggleSnapKeyframes(); break;
                case "exitedit": SetEditMode(false); break;
                case "reset": ResetEdits(); break;
                case "queue": if (player.State.HasFile) BeginInvoke((Action)(() => OpenQueuePopup(bar.Hits.TryGetValue("queue", out var q) ? q : bar.ClientRectangle))); break;
                case "shuffle": ToggleShuffle(); break;
                case "repeat": CycleRepeat(); break;
                case "settings": BeginInvoke((Action)ShowSettings); break;
                case "zoomin": ZoomBy(1); break;
                case "zoomout": ZoomBy(-1); break;
                case "zoomreset": ResetZoom(); break;
                case "speedup": StepSpeed(+1); break;
                case "speeddown": StepSpeed(-1); break;
                case "speedreset": ResetSpeed(); break;
                case "speedmenu":
                    if (player.State.HasFile) BeginInvoke((Action)(() => OpenMenu("speed", bar.Hits.TryGetValue("speed", out var sp) ? sp : bar.ClientRectangle, t => SpeedPage(t, null), 170)));
                    break;
                case "stopafter": ToggleStopAfterCurrent(); break;
                case "fullscreen": ToggleFullscreen(); break;
                case "pin": SetPin(!st.KeepOnTop, false); break;
                case "lockshape": ToggleLockVideoShape(); break;
                case "cast": BeginInvoke((Action)OpenCastFlyout); break;
                case "play": TogglePause(); break;
                case "skipintro": SkipIntro(); break;
                case "back": SeekBy(-st.SeekShort); break;
                case "forward": SeekBy(st.SeekShort); break;
                case "back30": SeekBy(-st.SeekLong); break;
                case "forward30": SeekBy(st.SeekLong); break;
                case "nextchapter": Jump(+1); break;
                case "prevchapter": Jump(-1); break;
                case "framenext": FrameStep(+1); break;
                case "frameprev": FrameStep(-1); break;
                case "volup": NudgeVolume(5); break;
                case "voldown": NudgeVolume(-5); break;
                case "mute": ToggleMute(); break;
                case "audiomenu":
                    if (player.State.HasFile) BeginInvoke((Action)(() => OpenMenu("audio", bar.Hits.TryGetValue("audio", out var ar) ? ar : bar.ClientRectangle, t => AudioPage(t, null), 260)));
                    break;
                case "dialogueboost":
                    ToggleDialogueBoost();
                    ShowToast("Dialogue boost: " + AudioFx.DialogueLabel(st.DialogueBoost));
                    break;
                case "anime4k":
                {
                    var cur = anime?.Mode ?? st.Anime4K;
                    int idx = Array.IndexOf(Anime4K.All, cur);
                    var next = Anime4K.All[(idx + 1) % Anime4K.All.Length];
                    SetAnime4K(next);
                    ShowToast("Anime4K: " + Anime4K.Label(next));
                    break;
                }
                case "anime4kmenu":
                    if (player.State.HasFile) BeginInvoke((Action)(() => OpenMenu("anime4k", bar.Hits.TryGetValue("anime4k", out var a4) ? a4 : bar.ClientRectangle, t => Anime4KPage(t, null), 220)));
                    break;
                case "smoothmotion":
                    ToggleSmoothMotion();
                    ShowToast(st.SmoothMotion ? "Smooth motion on" : "Smooth motion off");
                    break;
                case "rotate":
                    if (player.State.HasFile)
                    {
                        int nextRot = (Rotation + 90) % 360;
                        player.Set("video-rotate", nextRot.ToString(CultureInfo.InvariantCulture));
                        SyncVideoShape();
                        ShowToast("Rotated " + nextRot + "\u00B0");
                    }
                    break;
                case "submenu":
                    if (player.State.HasFile) BeginInvoke((Action)OpenSubtitleMenuFromShortcut);
                    break;
                case "subsecondary":
                    if (player.State.HasFile) BeginInvoke((Action)(() => OpenMenu("subs", bar.Hits.TryGetValue("subs", out var sr) ? sr : bar.ClientRectangle, t => SecondarySubsPage(null), 260)));
                    break;
                case "subsync":
                    if (player.State.HasFile) _ = SyncSubtitlesNow();
                    break;
                case "subload":
                    if (player.State.HasFile) BeginInvoke((Action)PickSubtitle);
                    break;
                case "subonline":
                    if (player.State.HasFile) BeginInvoke((Action)ShowOnlineSubtitlesWindow);
                    break;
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
                case "openstream": ShowStreamWindow(); break;
                case "closevideo": CloseVideo(); break;
            }
        }

        // ---------------------------------------------------------------- the heartbeat: gestures, bars, cursor
        void Tick()
        {
            if (closing) return;
            long now = Now;
            gestures.Tick(now);
            scrubber.Tick(player, now);
            video.PassThrough();
            // the picture can move under the crop frame (mpv settles its layout a moment after a change)
            if (cropMode && cropOverlay != null && cropOverlay.Visible) cropOverlay.SetVideoBox(CurrentVideoDisplayRect());
            UpdateBars(now);
            if (player != null && player.State.Playing && now - lastResumeSaveMs >= 10000) SaveResumeProgress();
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
            if (e.CloseReason == CloseReason.UserClosing && !ConfirmCloseWithActiveDownload())
            {
                e.Cancel = true;
                return;
            }
            SaveResumeProgress();
            StopShapeAnim();
            shapeAnimTimer?.Dispose();
            scrubber.Cancel(player);
            gestures.Cancel();
            EndBoost();
            CancelSubSync();
            CancelStreamSubLookup();
            closing = true;
            ticker.Stop();
            CancelAndDispose(ref setupCts);
            CancelAndDispose(ref probeCts);
            CancelAndDispose(ref thumbCts);
            CancelAndDispose(ref recentThumbCts);
            CancelSeekThumbs();
            CancelAniSkip();
            bars?.Dispose();
            SetEditMode(false);      // never saved: Blend always opens as the player
            waveformScanner.Dispose();
            CloseAudioDrawer(instant: true);
            CloseCropMode();
            PopupMenu.CloseCurrent();
            toast.Dismiss(); skipToast.Dismiss(); streamToast?.Dismiss(); volumeHud.Dismiss(); playbackGlyph?.Dismiss();
            DisposeStreaming();
            OnlineSubtitles.CleanupTempDir();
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
            Log.Safe(() => thumbs?.Dispose());
            Log.Safe(() => discordRpc?.Dispose());
            discordRpc = null;
            Log.Safe(() => player?.Dispose());
            player = null;
            Native.RemoveProp(Handle, Native.MainProp);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (sideFilter != null) { Application.RemoveMessageFilter(sideFilter); sideFilter = null; }
                CancelAndDispose(ref setupCts);
                CancelAndDispose(ref probeCts);
                CancelAndDispose(ref thumbCts);
            CancelAndDispose(ref recentThumbCts);
                CancelAndDispose(ref seekThumbCts);
                CancelAndDispose(ref aniSkipCts);
                DisposeBlankCursor();
                bars?.Dispose();
                waveformScanner.Dispose();
                audioDrawer?.Dispose();
                streamFrames?.Dispose();
                thumbCache?.Dispose();
                setupAnim.Dispose(); ticker.Dispose(); toast.Dispose(); skipToast.Dispose(); streamToast?.Dispose(); volumeHud.Dispose(); playbackGlyph?.Dispose(); topWin.Dispose(); barWin.Dispose(); cropOverlay?.Dispose(); seekThumbs?.Dispose();
                DisposeStreaming();
            OnlineSubtitles.CleanupTempDir();
            }
            base.Dispose(disposing);
            if (disposing && ownedIcon != null) { try { ownedIcon.Dispose(); } catch { } ownedIcon = null; }
        }

        // what the window tests look at
        public BottomBar BarForTest => bar;
        public TopBar TopForTest => top;
        public EmptyView EmptyForTest => emptyView;
        public VideoHost VideoForTest => video;
        public OverlayWindow BarWindowForTest => barWin;
        public OverlayWindow TopWindowForTest => topWin;
        public bool BarDockedForTest => barDocked;
        public Control DockBarForTest => dockBar;
        public bool FullscreenForTest => fullscreen;
        public bool MiniForTest => miniMode;
        public void VideoDownForTest(MouseButtons b, int clicks) => VideoDown(b, new Point(10, 80), clicks);
        public void VideoUpForTest(MouseButtons b) => VideoUp(b);
        public void ToggleFullscreenForTest() => ToggleFullscreen();
        public void ToggleMaximizeForTest() => ToggleMaximize();
        public void SetPinForTest(bool pinned, bool mini) => SetPin(pinned, mini);
        public void ApplySettingsForTest() => ApplySettings();
        public bool ModalForTest { get => modal; set => modal = value; }
        public Toast SkipToastForTest => skipToast;
        public VolumeHud VolumeHudForTest => volumeHud;
        public PlaybackGlyph PlaybackGlyphForTest => playbackGlyph;
        public void WheelForTest(int delta) => OnMouseWheel(new MouseEventArgs(MouseButtons.None, 0, ClientSize.Width / 2, ClientSize.Height / 2, delta));
        public bool EditModeForTest => editMode;
        public bool ZoomWheelForTest { get; set; }        // tests can't hold Ctrl: this stands in for it
        public VideoZoom ZoomForTest => zoom;
        public bool CropModeForTest => cropMode;
        public EditHistory HistoryForTest => history;
        public EditTimeline TimelineForTest => timeline;
        public CropOverlay CropOverlayForTest => cropOverlay;
        public PartsPopup PartsForTest => partsPop;
        public void SetEditModeForTest(bool on) => SetEditMode(on);
        public void EditorKeyForTest(string key) => EditorKey(key, bar.Hits.TryGetValue(key, out var r) ? r : bar.ClientRectangle);
        public CropRect? ExportCropForTest(int w, int h, int rotation) => EditCrop.ForExport(history.Crop, w, h, rotation);
        public ResumeStore ResumeForTest => resumeStore;
        public bool StopAfterCurrentForTest => stopAfterCurrent;
    }
}
