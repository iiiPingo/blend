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
        bool syncedForCurrent, syncBusy;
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

        // the Discord anime page button: the dropdown, or by default the tracker that's connected (AniList if neither or both)
        string DiscordLinkSite => st.DiscordLink == "mal" || st.DiscordLink == "anilist" || st.DiscordLink == "none" ? st.DiscordLink
            : trackers.Get("mal").Connected && !trackers.Get("anilist").Connected ? "mal" : "anilist";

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
                Log.Note("discord episode title: " + (t == null ? "no answer from Jikan (offline, or MAL has no page for this episode yet)" : t.Length == 0 ? "MAL has none for ep " + ep : "\"" + t + "\"") + ", MAL " + mal);
            }
            if (closing || player?.State.Path != path) return;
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
            syncNote = null;
        }

        // why the automatic sync waits or skips, written once per file and reason
        string syncNote;
        void NoteSync(string key, string text)
        {
            if (syncNote == key) return;
            syncNote = key;
            Log.Note("tracker sync: " + text + ", file = " + System.IO.Path.GetFileName(player?.State.Path ?? ""));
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
            try
            {
                AnimeResolve id;
                if (wantSkips)
                {
                    var found = await aniSkip.LookupFullAsync(path, duration, cts.Token);
                    if (closing || cts.IsCancellationRequested || player?.State.Path != path) return;
                    id = found.Identity;
                    if (found.Segments.Count > 0)
                    {
                        onlineSkipsPath = path;
                        onlineSkips = found.Segments;
                    }
                }
                else
                {
                    id = await aniSkip.ResolveAsync(path, cts.Token);
                    if (closing || cts.IsCancellationRequested || player?.State.Path != path) return;
                }
                currentAnime = id;
                currentAnimePath = path;
                OnState();
                if (id == null) return;
                _ = LoadEpisodeTitleAsync(path, id);
                string skip = AskSkipReason(id);
                Log.Note("identify popup: " + (skip == null ? "shown" : "skipped, reason = " + skip) + ", file = " + path);
                if (skip == null)
                {
                    askedFolders.Add(id.Folder);
                    BeginInvoke((Action)(() => AskIdentify(id.Folder, path)));
                }
                else if (st.TrackWatching && trackers.AnyOn && id.Match != null)
                {
                    if (animeFolders.IsConfirmed(id.Folder, id.Match)) _ = MarkWatchingLogged(id.Match);
                    else Log.Note("tracker watching: skipped, " + id.Match.Name + " isn't confirmed for this folder yet (the first sync of an episode asks)");
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Crash(ex); }
        }

        async Task MarkWatchingLogged(JikanCandidate anime)
        {
            try { Log.Note("tracker watching: " + anime.Name + ": " + string.Join("; ", await trackers.MarkWatchingAsync(anime, CancellationToken.None))); }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // ---------------------------------------------------------------- the pop-up, identify and rename
        // why the "which anime is this?" pop-up stays away, or null to show it (written to the log every time)
        string AskSkipReason(AnimeResolve id)
        {
            if (!st.AniSkip) return "AniSkip is off";
            if (!st.AniSkipAsk) return "the pop-up setting is off";
            if (id.Failure == IdFailure.Offline) return "offline or the lookup failed";
            if (!id.NeedsIdentifying) return id.Match != null ? "identified as " + id.Match.Name + " (MAL " + id.Match.MalId + (id.Manual ? ", picked by hand)" : ")") : "nothing to ask";
            if (animeFolders.IsNoAsk(id.Folder)) return "don't ask again was chosen for this folder";
            if (askedFolders.Contains(id.Folder)) return "already asked about this folder this session";
            return null;
        }

        public Action<string, PickerMode> PickerShownForTest;
        public void HookPickerForTest(AnimePickerForm f) => HookPicker(f);
        public bool SyncBusyForTest { set => syncBusy = value; }

        void AskIdentify(string folder, string file)
        {
            if (closing || !Visible) { Log.Note("identify popup: not opened, the player window is closing or hidden"); return; }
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
                WithDialog(() => f.ShowDialog(this));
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
            string playing = null;
            double at = 0;
            bool wasPaused = false;
            f.Moved = (o, n) =>
            {
                resumeStore.MovePath(o, n);
                queue.ReplacePath(o, n, 0);
                if (string.Equals(playing, o, StringComparison.OrdinalIgnoreCase)) playing = n;
            };
            // the playing file is locked by the player: let it go for the rename, then pick it up where it was
            f.BeforeRename = () =>
            {
                if (player?.State.HasFile != true) return;
                var ps = player.State;
                lock (ps) { playing = ps.Path; at = ps.Position; wasPaused = ps.Paused; }
                if (!string.Equals(AnimeFolderStore.FolderOf(playing), AnimeFolderStore.Norm(f.RenameFolder), StringComparison.OrdinalIgnoreCase)) { playing = null; return; }   // the folder being renamed (or put back by Undo)
                SaveResumeProgress();
                player.Command("stop");
            };
            f.AfterRename = () =>
            {
                if (playing == null) return;
                string p = playing;
                playing = null;
                if (!System.IO.File.Exists(p)) return;
                // same as after an in-place save: reopen at the exact spot, paused if it was
                pendingSaveReopenPath = p;
                pendingSaveReopenPos = at;
                pendingSaveReopenPaused = wasPaused;
                Open(p);
            };
        }

        string PlayingFolder => player?.State.HasFile == true ? AnimeFolderStore.FolderOf(player.State.Path) : null;

        string PlayingFile => player?.State.HasFile == true ? player.State.Path : null;

        public void IdentifyCurrent() => ShowPicker(PlayingFolder, PickerMode.Pick, "Which anime is " + System.IO.Path.GetFileName(PlayingFolder) + "? Your pick is used for skip times, Discord and your lists.", PlayingFile);
        public void RenameCurrentFolder() => ShowPicker(PlayingFolder, PickerMode.Rename, null, PlayingFile);

        List<PopupItem> AnimeMenuItems(Action back)
        {
            var list = new List<PopupItem>
            {
                Title("Anime", back),
                new PopupItem { Text = CurrentMatch != null ? "Wrong anime? (" + CurrentMatch.Name + ")" : "Identify this anime...", Click = () => BeginInvoke((Action)IdentifyCurrent) },
                new PopupItem { Text = "Rename episodes in this folder...", Click = () => BeginInvoke((Action)RenameCurrentFolder) },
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
            bool past = TrackerSync.Due(st, ps.Position, ps.Duration, double.MaxValue, outro?.Start, ps.Eof);   // at the sync point, watch time aside
            if (CurrentMatch == null || currentAnime.Parsed.Episode == null)
            {
                if (past) NoteSync("unknown", CurrentMatch == null ? "skipped, Blend isn't sure which anime this is" : "skipped, no episode number in the file name");
                return;
            }
            if (!TrackerSync.Due(st, ps.Position, ps.Duration, playedSec, outro?.Start, ps.Eof))
            {
                if (past) NoteSync("wait", "waiting, at the sync point but only " + (int)playedSec + " s were really played (needs " + (int)Math.Min(st.TrackMinMinutes * 60.0, ps.Duration * 0.5) + "; seeking doesn't count)");
                return;
            }
            if (syncBusy) return;
            syncedForCurrent = true;
            NoteSync("due", "due, " + CurrentMatch.Name + " ep " + currentAnime.Parsed.Episode.Value + " after " + (int)playedSec + " s watched");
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
                using (var f = new AnimePickerForm(s, aniSkip, st, id.Folder, PickerMode.Pick,
                    "Before Blend updates your list: is this folder " + anime.Name + "? Pick it again to confirm, or search for the right one.", anime))
                {
                    f.TopMost = TopMost;
                    WithDialog(() => f.ShowDialog(this));
                    if (f.Choice != PickerChoice.Picked) { Log.Note("tracker sync: not synced, the confirm window was closed without a pick"); ShowToast("Not synced. Blend will ask again next episode."); return; }
                    if (f.Picked.AniListId != anime.AniListId || f.Picked.MalId != anime.MalId) aniSkip.Override(id.Folder, f.Picked, currentAnimePath);
                    animeFolders.Confirm(id.Folder, f.Picked);
                    anime = f.Picked;
                    id.Match = anime;
                }
            }
            // "ep 25" of a 23-episode season is a later season's numbering: marking this one Completed would be wrong
            if (anime.Episodes.HasValue && ep > anime.Episodes.Value)
            {
                if (manual) ShowToast("Not synced: " + anime.Name + " has " + anime.Episodes.Value + " episodes, this file says ep " + ep);
                Log.Note("tracker sync: skipped, ep " + ep + " is past the last episode (" + anime.Episodes.Value + ") of " + anime.Name);
                return;
            }
            syncBusy = true;
            try
            {
                var o = await trackers.SyncAsync(anime, ep, id.Folder, CancellationToken.None);
                Log.Note("tracker sync: " + (manual ? "by hand" : "automatic") + ", " + anime.Name + " ep " + ep + ": updated [" + string.Join(", ", o.Changes.Select(c => c.Tracker.Name)) +
                    "], already had it [" + string.Join(", ", o.Already) + "], queued [" + string.Join(", ", o.Queued) + "], failed [" + string.Join(", ", o.Failed) + "]");
                if (closing) return;
                string name = anime.Name;
                if (o.Changes.Count > 0)
                {
                    string sites = string.Join(" and ", o.Changes.Select(c => c.Tracker.Name));
                    toast.Dismiss();
                    skipToast.Pop(this, ToastArea(true), "Synced " + name + " ep " + ep + " to " + sites, "Undo", async () =>
                    {
                        int n = await trackers.UndoAsync(o, CancellationToken.None);
                        ShowToast(n > 0 ? "Put your list back" : "Couldn't undo: check your list");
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
