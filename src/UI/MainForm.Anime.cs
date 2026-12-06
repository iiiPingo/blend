using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Which anime is playing (feature 1) and what uses it: AniSkip, the pop-up when Blend can't tell,
    // the rename tool, the Discord poster and tracker sync.
    sealed partial class MainForm
    {
        AnimeFolderStore animeFolders;
        TrackerSync trackers;
        AnimeResolve currentAnime;
        string currentAnimePath;
        double playedSec;
        long lastPlayMs = -1;
        bool syncedForCurrent, syncBusy, folderMatchPromptActive, malPromptShowing;
        readonly HashSet<string> askedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public AnimeFolderStore AnimeFoldersForTest => animeFolders;
        public TrackerSync TrackersForTest => trackers;
        public AniSkipService AniSkipForTest => aniSkip;
        public DiscordRpc DiscordForTest { set => discordRpc = value; }

        void InitAnime()
        {
            animeFolders = new AnimeFolderStore(Paths.AnimeFolders);
            aniSkip.Folders = animeFolders;
            trackers = new TrackerSync(st, new TokenVault(Paths.Trackers), Paths.TrackQueue) { Folders = animeFolders };
            ((MalTracker)trackers.Get("mal")).ClientId = st.MalClientId;
            if (PlayerFactory == null && trackers.QueuedCount > 0) _ = trackers.FlushQueueAsync(CancellationToken.None);
        }

        // something wants to know the anime: AniSkip, the Discord card (poster, episode title, anime page button), or a connected tracker
        bool WantsIdentity => st.AniSkip || st.DiscordRpc && (st.DiscordPoster || st.DiscordEpisodeTitle || DiscordLinkSite != "none") || trackers.AnyOn;

        // the Discord anime page button: off ("none") unless the user explicitly picks MAL or AniList
        string DiscordLinkSite => st.DiscordLink == "mal" || st.DiscordLink == "anilist" ? st.DiscordLink : "none";

        // the playing episode's own title, once looked up (Discord's second line)
        string epTitle, epTitlePath;
        string EpisodeTitleNow => st.DiscordEpisodeTitle && epTitlePath != null && epTitlePath == player?.State.Path ? epTitle : null;

        async Task LoadEpisodeTitleAsync(string path, AnimeResolve id)
        {
            if (!st.DiscordRpc || !st.DiscordEpisodeTitle || id.Match == null || id.Match.MalId <= 0 || !(id.Parsed.Episode > 0)) return;
            int mal = id.Match.MalId, ep = id.Parsed.Episode.Value;
            string t = animeFolders.GetEpisodeTitle(id.Folder, mal, ep);
            if (t == null)
            {
                t = await aniSkip.EpisodeTitleAsync(mal, ep, CancellationToken.None);
                if (t != null) animeFolders.SetEpisodeTitle(id.Folder, mal, ep, t);   // "" (MAL has none) is kept too; a failed lookup isn't
            }
            if (closing || IsDisposed || Disposing || player?.State.Path != path) return;
            epTitle = string.IsNullOrEmpty(t) ? null : t;
            epTitlePath = path;
            OnState();
        }

        // the anime for the file on screen, or null
        JikanCandidate CurrentMatch => currentAnime != null && currentAnimePath == player?.State.Path ? currentAnime.Match : null;

        void ResetAnimeForFile()
        {
            epTitle = epTitlePath = null;
            currentAnime = null;
            currentAnimePath = null;
            playedSec = 0;
            lastPlayMs = -1;
            syncedForCurrent = false;
            DismissMalStartPrompt();
        }

        void DismissMalStartPrompt()
        {
            if (!malPromptShowing) return;
            malPromptShowing = false;
            skipToast?.Dismiss();
        }

        async void StartAniSkipLookup(string path, double duration)
        {
            CancelAniSkip();
            // a test player stays offline unless the test fakes the network
            bool offlineTest = PlayerFactory != null && aniSkip.FetchOverride == null && aniSkip.PostOverride == null;
            if (closing || offlineTest || string.IsNullOrEmpty(path) || duration < 60 || !WantsIdentity) return;
            aniSkipStartedPath = path;
            // Chapters stay first: skip times are looked up only when the file lacks an OP or ED chapter
            var ch = ChapterSegments();
            bool wantSkips = st.AniSkip && !(ch.Any(x => x.Kind == SkipKind.Intro) && ch.Any(x => x.Kind == SkipKind.Outro));
            var cts = new CancellationTokenSource();
            aniSkipCts = cts;
            string lookupPath = IsStream && !string.IsNullOrEmpty(CurrentDisplayName) ? CurrentDisplayName : path;
            try
            {
                AnimeResolve id;
                if (wantSkips)
                {
                    var found = await aniSkip.LookupFullAsync(lookupPath, duration, cts.Token);
                    if (closing || IsDisposed || Disposing || cts.IsCancellationRequested || player?.State.Path != path) return;
                    id = found.Identity;
                    if (found.Segments.Count > 0)
                    {
                        onlineSkipsPath = path;
                        onlineSkips = found.Segments;
                    }
                }
                else
                {
                    id = await aniSkip.ResolveAsync(lookupPath, cts.Token);
                    if (closing || IsDisposed || Disposing || cts.IsCancellationRequested || player?.State.Path != path) return;
                }
                currentAnime = id;
                currentAnimePath = path;
                OnState();
                if (id == null) return;
                _ = LoadEpisodeTitleAsync(path, id);
                string skip = AskSkipReason(id);
                if (skip == null)
                {
                    askedFolders.Add(id.Folder);
                    BeginInvoke((Action)(() => AskIdentify(id.Folder, path)));
                }
                else if (id.Match != null)
                {
                    if (st.TrackWatching && trackers.AnyOn && animeFolders.IsConfirmed(id.Folder, id.Match))
                        _ = MarkWatchingLogged(id.Match);
                    if (trackers.IsMalOn && id.Match.MalId > 0)
                        _ = StartMalStatusPromptAsync(path, id.Match, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async Task MarkWatchingLogged(JikanCandidate anime)
        {
            try { await trackers.MarkWatchingAsync(anime, CancellationToken.None); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async Task StartMalStatusPromptAsync(string path, JikanCandidate anime, CancellationToken ct)
        {
            if (closing || IsDisposed || Disposing || folderMatchPromptActive || syncBusy) return;
            if (anime == null || anime.MalId <= 0 || !trackers.IsMalOn || trackers.HasPromptedMal(anime.MalId)) return;
            try
            {
                var prompt = await trackers.CheckMalStartPromptAsync(anime, ct);
                if (prompt == null || closing || IsDisposed || Disposing || ct.IsCancellationRequested) return;
                if (folderMatchPromptActive || syncBusy || !Visible) return;
                if (player?.State.Path != path || CurrentMatch?.MalId != prompt.MalId) return;
                if (!trackers.TryMarkMalPrompted(prompt.MalId)) return;
                ShowMalStartPrompt(path, prompt);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { }
        }

        void ShowMalStartPrompt(string path, MalStartPrompt prompt)
        {
            if (closing || IsDisposed || Disposing || folderMatchPromptActive || player?.State.Path != path) return;
            toast.Dismiss();
            malPromptShowing = true;
            skipToast.Pop(
                this,
                ToastArea(true),
                prompt.Message,
                prompt.ActionLabel,
                () =>
                {
                    malPromptShowing = false;
                    ConfirmMalStartPrompt(path, prompt);
                },
                "No",
                () => { malPromptShowing = false; });
        }

        async void ConfirmMalStartPrompt(string path, MalStartPrompt prompt)
        {
            if (closing || IsDisposed || Disposing || player?.State.Path != path) return;
            try
            {
                string err = await trackers.ApplyMalStartPromptAsync(prompt, CancellationToken.None);
                if (closing || IsDisposed || Disposing || player?.State.Path != path) return;
                ShowToast(err ?? prompt.SuccessMessage);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ---------------------------------------------------------------- the pop-up, identify and rename
        // why the "which anime is this?" pop-up stays away, or null to show it (written to the log every time)
        string AskSkipReason(AnimeResolve id)
        {
            if (IsStream) return "streaming has no local folder";
            if (!st.AniSkip) return "AniSkip is off";
            if (!st.AniSkipAsk) return "the pop-up setting is off";
            if (id.Failure == IdFailure.Offline) return "offline or the lookup failed";
            if (!id.NeedsIdentifying) return id.Match != null ? "identified as " + id.Match.Name + " (MAL " + id.Match.MalId + (id.Manual ? ", picked by hand)" : ")") : "nothing to ask";
            if (animeFolders.IsNoAsk(id.Folder)) return "don't ask again was chosen for this folder";
            if (askedFolders.Contains(id.Folder)) return "already asked about this folder this session";
            return null;
        }

        public Action<string, PickerMode> PickerShownForTest { get; set; }
        public void HookPickerForTest(AnimePickerForm f) => HookPicker(f);
        public bool SyncBusyForTest { set => syncBusy = value; }

        void AskIdentify(string folder, string file)
        {
            if (closing || IsDisposed || Disposing || !Visible) return;
            ShowPicker(folder, PickerMode.Ask, null, file);
        }

        // file: the video the window is about (a pick in a mixed folder covers only its title)
        void ShowPicker(string folder, PickerMode mode, string text = null, string file = null)
        {
            if (string.IsNullOrEmpty(folder)) return;
            if (EpisodeRename.Videos(folder).Count == 0) { ShowToast("No video files in this folder"); return; }
            using (var f = new AnimePickerForm(s, aniSkip, st, folder, mode, text, CurrentMatch) { Anchor = file })
            {
                f.TopMost = TopMost;
                HookPicker(f);
                if (PickerShownForTest != null) { PickerShownForTest(folder, mode); return; }
                DismissMalStartPrompt();
                folderMatchPromptActive = true;
                try { WithDialog(() => f.ShowDialog(this)); }
                finally { folderMatchPromptActive = false; }
                if (f.Choice == PickerChoice.Remember || f.Choice == PickerChoice.Renamed || f.Choice == PickerChoice.Picked)
                {
                    if (f.Choice == PickerChoice.Picked) aniSkip.Override(folder, f.Picked, file);
                    ShowToast("This folder is " + f.Picked.Name + " now");
                    var ps = player?.State;
                    if (ps?.HasFile == true) { aniSkipStartedPath = null; StartAniSkipLookup(ps.Path, ps.Duration); }
                }
                else if (f.Choice == PickerChoice.NoAsk) ShowToast("Blend won't ask about this folder again");
            }
        }

        // a rename keeps resume spots and the queue, and lets go of (then reopens) the playing file
        void HookPicker(AnimePickerForm f)
        {
            var hooks = MakeRenameHooks(() => f.RenameFolder);
            f.Moved = hooks.Moved;
            f.BeforeRename = hooks.Before;
            f.AfterRename = hooks.After;
            f.PlayingPath = () => PlayingFile;
        }

        (Action<string, string> Moved, Action Before, Action After) MakeRenameHooks(Func<string> renameFolder)
        {
            string playing = null;
            double at = 0;
            bool wasPaused = false;
            Action<string, string> moved = (o, n) =>
            {
                resumeStore.MovePath(o, n);
                queue.ReplacePath(o, n, 0);
                thumbCache?.Invalidate(o);
                thumbCache?.Invalidate(n);
                prober?.Invalidate(o);
                prober?.Invalidate(n);
                if (string.Equals(playing, o, StringComparison.OrdinalIgnoreCase)) playing = n;
            };
            // Cancel any ffmpeg thumbnail jobs touching this folder and release the playing file handle before renaming
            Action before = () =>
            {
                string folder = renameFolder();
                thumbCts?.Cancel();
                if (!string.IsNullOrEmpty(folder))
                {
                    thumbCache?.CancelFolder(folder, 1500);
                    seekThumbs?.CancelFolder(folder, 1500);
                }
                playing = null;
                if (player?.State.HasFile != true) return;
                var ps = player.State;
                lock (ps) { playing = ps.Path; at = ps.Position; wasPaused = ps.Paused; }
                if (!string.Equals(AnimeFolderStore.FolderOf(playing), AnimeFolderStore.Norm(folder), StringComparison.OrdinalIgnoreCase)) { playing = null; return; }   // the folder being renamed (or put back by Undo)
                CancelSeekThumbs();
                SaveResumeProgress();
                player.Command("stop");
                // Give libmpv a brief moment to release the OS file handle before File.Move runs
                if (PlayerFactory == null)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        if (player.State.Idle) break;
                        System.Threading.Thread.Sleep(50);
                    }
                }
            };
            Action after = () =>
            {
                if (playing == null) { RefreshQueuePopup(); return; }
                string p = playing;
                playing = null;
                if (!System.IO.File.Exists(p)) return;
                // same as after an in-place save: reopen at the exact spot, paused if it was
                pendingSaveReopenPath = p;
                pendingSaveReopenPos = at;
                pendingSaveReopenPaused = wasPaused;
                Open(p);
            };
            return (moved, before, after);
        }

        // ---------------------------------------------------------------- Up next: Rename and Undo
        bool reopenQueueAfterLoad;

        // the local folder Up next's Rename works on, or null while streaming
        string QueueRenameFolder()
        {
            if (IsStream || queue.IsStreamMode || string.IsNullOrEmpty(queue.CurrentPath)) return null;
            string folder = AnimeFolderStore.FolderOf(queue.CurrentPath);
            return !string.IsNullOrEmpty(folder) && System.IO.Directory.Exists(folder) ? folder : null;
        }

        void RenameFromQueue()
        {
            string folder = closing ? null : QueueRenameFolder();
            if (folder == null) return;
            queuePop?.ClosePopup();       // the renamer is a window of its own; the list comes back when it closes
            ShowPicker(folder, PickerMode.Rename, null, PlayingFile);
            if (closing || IsDisposed) return;
            queue.Refresh();
            reopenQueueAfterLoad = true;
            if (fileLoadedForCurrent) ReopenQueueIfAsked();
        }

        void ReopenQueueIfAsked()
        {
            if (!reopenQueueAfterLoad || closing || player?.State.HasFile != true) return;
            reopenQueueAfterLoad = false;
            ShowQueuePopup(bar.Hits.TryGetValue("queue", out var q) ? q : bar.ClientRectangle);
        }

        void UndoRenameFromQueue()
        {
            if (closing) return;
            string folder = EpisodeRename.UndoFolder(Paths.RenameUndo);
            if (folder == null) { RefreshQueuePopup(); return; }
            var hooks = MakeRenameHooks(() => folder);
            hooks.Before();
            int back = 0, failed = 0;
            try { back = EpisodeRename.Undo(Paths.RenameUndo, hooks.Moved, out failed); }
            finally { hooks.After(); }
            queue.Refresh();
            ShowToast("Put back " + back + " file name" + (back == 1 ? "" : "s") + (failed > 0 ? "; " + failed + " couldn't be" : ""));
            RefreshQueuePopup();
        }

        string PlayingFolder => player?.State.HasFile == true ? AnimeFolderStore.FolderOf(player.State.Path) : null;

        string PlayingFile => player?.State.HasFile == true ? player.State.Path : null;

        public void IdentifyCurrent()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return; }
            ShowPicker(PlayingFolder, PickerMode.Pick, "Which anime is " + System.IO.Path.GetFileName(PlayingFolder) + "? Your pick is used for skip times, Discord and your lists.", PlayingFile);
        }
        public void RenameCurrentFolder()
        {
            if (IsStream) { ShowToast("Not available while streaming"); return; }
            ShowPicker(PlayingFolder, PickerMode.Rename, null, PlayingFile);
        }

        List<PopupItem> AnimeMenuItems(Action back)
        {
            var list = new List<PopupItem>
            {
                Title("Anime", back),
                new PopupItem { Text = CurrentMatch != null ? "Wrong anime? (" + CurrentMatch.Name + ")" : "Identify this anime...", Disabled = IsStream, Click = () => BeginInvoke((Action)IdentifyCurrent) },
                new PopupItem { Text = "Rename episodes in this folder...", Disabled = IsStream, Click = () => BeginInvoke((Action)RenameCurrentFolder) },
            };
            if (trackers.AnyOn) list.Add(new PopupItem { Text = "Sync this episode to my list", Click = () => BeginInvoke((Action)(() => SyncCurrent(true))) });
            return list;
        }

        // ---------------------------------------------------------------- tracker sync
        void TrackTick(PlayState ps)
        {
            if (!trackers.AnyOn || syncedForCurrent || !ps.HasFile) { lastPlayMs = -1; return; }
            long now = Now;
            if (ps.Playing && lastPlayMs >= 0) playedSec += Math.Min(1.0, (now - lastPlayMs) / 1000.0);   // a stall or a seek is not watching
            lastPlayMs = ps.Playing ? now : -1;
            var outro = Segments().FirstOrDefault(x => x.Kind == SkipKind.Outro);
            if (CurrentMatch == null || currentAnime.Parsed.Episode == null) return;
            if (!TrackerSync.Due(st, ps.Position, ps.Duration, playedSec, outro?.Start, ps.Eof)) return;
            if (syncBusy) return;
            syncedForCurrent = true;
            BeginInvoke((Action)(() => SyncCurrent(false)));
        }

        async void SyncCurrent(bool manual)
        {
            if (syncBusy || closing) { if (!manual) syncedForCurrent = false; return; }   // busy: try again on the next tick
            if (!trackers.AnyOn) { if (manual) ShowToast("Connect a list in Settings > Tracking first"); return; }
            var id = currentAnime;
            var anime = CurrentMatch;
            // never guess: no confident match, no update
            if (anime == null || id.Parsed.Episode == null)
            {
                if (manual) ShowToast(anime == null ? "Blend isn't sure which anime this is. Identify it first." : "Blend can't find the episode number. Rename the folder's episodes first.");
                return;
            }
            int ep = id.Parsed.Episode.Value;
            // the first update from a folder for this anime shows the match once, to confirm or change
            if (!animeFolders.IsConfirmed(id.Folder, anime))
            {
                DismissMalStartPrompt();
                folderMatchPromptActive = true;
                try
                {
                    using (var f = new AnimePickerForm(s, aniSkip, st, id.Folder, PickerMode.Pick,
                        "Before Blend updates your list: is this folder " + anime.Name + "? Pick it again to confirm, or search for the right one.", anime))
                    {
                        f.TopMost = TopMost;
                        WithDialog(() => f.ShowDialog(this));
                        if (f.Choice != PickerChoice.Picked) { ShowToast("Not synced. Blend will ask again next episode."); return; }
                        if (f.Picked.AniListId != anime.AniListId || f.Picked.MalId != anime.MalId) aniSkip.Override(id.Folder, f.Picked, currentAnimePath);
                        animeFolders.Confirm(id.Folder, f.Picked);
                        anime = f.Picked;
                        id.Match = anime;
                    }
                }
                finally { folderMatchPromptActive = false; }
            }
            // "ep 25" of a 23-episode season is a later season's numbering: marking this one Completed would be wrong
            if (anime.Episodes.HasValue && ep > anime.Episodes.Value)
            {
                if (manual) ShowToast("Not synced: " + anime.Name + " has " + anime.Episodes.Value + " episodes, this file says ep " + ep);
                return;
            }
            syncBusy = true;
            try
            {
                var o = await trackers.SyncAsync(anime, ep, id.Folder, CancellationToken.None);
                if (closing || IsDisposed || Disposing) return;
                string name = anime.Name;
                if (o.Changes.Count > 0)
                {
                    string sites = string.Join(" and ", o.Changes.Select(c => c.Tracker.Name));
                    toast.Dismiss();
                    skipToast.Pop(this, ToastArea(true), "Synced " + name + " ep " + ep + " to " + sites, "Undo", async () =>
                    {
                        try
                        {
                            int n = await trackers.UndoAsync(o, CancellationToken.None);
                            if (closing || IsDisposed || Disposing) return;
                            ShowToast(n > 0 ? "Put your list back" : "Couldn't undo: check your list");
                        }
                        catch (Exception ex) { Log.Crash(ex); }
                    });
                }
                else if (o.Queued.Count > 0) ShowToast("Offline: " + name + " ep " + ep + " will sync to " + string.Join(" and ", o.Queued) + " later");
                else if (o.Failed.Count > 0) ShowToast("Couldn't sync to " + string.Join(", ", o.Failed));
                else if (manual) ShowToast(name + " ep " + ep + " is already on your list");
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally { syncBusy = false; }
        }
    }
}
