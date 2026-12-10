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
    // Experimental Stremio-style torrent streaming (off by default, RAM-only TorrServer on 127.0.0.1).
    sealed partial class MainForm
    {
        TorrEngine torrEngine;
        CancellationTokenSource streamCts;
        CancellationTokenSource bgDownloadCts;
        Toast streamToast;
        TorrInfo activeTorrent;
        StreamDownloader streamDownloader;
        DownloadManager downloadManager;
        TopProgressStrip topProgressWin;
        bool forceExitFromCommand;

        public bool IsStream { get; private set; }
        public string CurrentDisplayName { get; private set; }
        public string CurrentStreamHash { get; private set; }
        public int CurrentStreamFileId { get; private set; }
        // the queue row the stream was started from: mpv's own path can differ (escaping, a stale value while buffering, a debrid link)
        string streamQueuePath;
        DebridTorrent activeDebrid;
        public Func<DebridTorrent, DebridFile, Task<DebridResult<string>>> DebridLinkForTest { get; set; }
        string QueueCur => IsStream && streamQueuePath != null ? streamQueuePath : player?.State.Path;

        // a debrid row is listed by torrent and file; its link is fetched only when the row is played
        const string DebridScheme = "debrid://";
        static string DebridKey(DebridTorrent t, DebridFile f) => DebridScheme + t.TorrentId + "/" + f.Id.ToString(CultureInfo.InvariantCulture);
        static bool IsDebridKey(string p) => p != null && p.StartsWith(DebridScheme, StringComparison.OrdinalIgnoreCase);
        static bool TryParseDebridKey(string key, out string torrentId, out int fileId)
        {
            torrentId = null; fileId = 0;
            if (!IsDebridKey(key)) return false;
            string rest = key.Substring(DebridScheme.Length);
            int slash = rest.LastIndexOf('/');
            if (slash <= 0) return false;
            torrentId = rest.Substring(0, slash);
            return int.TryParse(rest.Substring(slash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out fileId);
        }
        // TorBox file ids start at 0 and resume rows need an id above 0
        static int DebridResumeId(DebridFile f) => f.Id + 1;
        static string DebridResumeHash(DebridTorrent t) =>
            !string.IsNullOrWhiteSpace(t.Hash) ? t.Hash
            : !string.IsNullOrWhiteSpace(t.TorrentId) ? "debrid-" + t.Provider + "-" + t.TorrentId : null;

        public Toast StreamToastForTest => streamToast;
        public StreamDownloader StreamDownloaderForTest => streamDownloader;
        public DownloadManager DownloadManagerForTest => downloadManager;
        public bool IsStreamDownloadActive =>
            (streamDownloader != null && streamDownloader.IsActive) ||
            (downloadManager != null && downloadManager.ActiveCount > 0);
        public Func<StreamDownloader> StreamDownloaderFactory { get; set; }
        public Action<string> OpenSavedFolderOverride { get; set; }

        DownloadManager EnsureDownloadManager()
        {
            if (downloadManager != null) return downloadManager;
            downloadManager = new DownloadManager();
            downloadManager.Changed += OnDownloadManagerChanged;
            downloadManager.Completed += OnDownloadManagerCompleted;
            return downloadManager;
        }

        void OnDownloadManagerChanged()
        {
            if (closing || IsDisposed) return;
            void Apply()
            {
                if (closing || IsDisposed || downloadManager == null) return;
                var sum = downloadManager.GetAggregateSummary();
                if (sum.ActiveCount > 0)
                {
                    top?.SetDownloadState(StreamDownloadStatus.Downloading, sum.Percent, sum.BytesPerSec, null,
                        sum.PrimaryTitle, sum.EtaSeconds, sum.ActiveCount, downloadManager.GetBatchPillText());
                    topProgressWin?.SetProgress(sum.Percent);
                    SyncTopProgressStrip();
                }
                else if (streamDownloader == null || !streamDownloader.IsActive)
                {
                    if (top != null && top.DownloadStatus == StreamDownloadStatus.Downloading)
                        top.ClearDownloadState();
                    SyncTopProgressStrip();
                }
            }

            if (IsHandleCreated && InvokeRequired)
            {
                try { BeginInvoke((Action)Apply); } catch { }
            }
            else
            {
                Apply();
            }
        }

        void OnDownloadManagerCompleted(DownloadItem item)
        {
            if (closing || IsDisposed || item == null) return;
            void Apply()
            {
                if (closing || IsDisposed) return;
                RefreshQueuePopup();
                if (downloadManager == null || downloadManager.ActiveCount == 0)
                {
                    top?.SetDownloadState(StreamDownloadStatus.Completed, 100, 0, item.FinalPath);
                    SyncTopProgressStrip();
                }
                ShowToast(!item.IsBatch ? "Download finished"
                    : item.BatchFinished ? "All " + item.BatchTotal.ToString(CultureInfo.InvariantCulture) + " episodes saved"
                    : "Episode " + item.BatchIndex.ToString(CultureInfo.InvariantCulture) + " of " + item.BatchTotal.ToString(CultureInfo.InvariantCulture) + " is ready to play");
                if (item.IsBatch && item.BatchFinished && !string.Equals(item.TorrentHash, CurrentStreamHash, StringComparison.OrdinalIgnoreCase))
                    DropTorrentUnlessDownloading(item.TorrentHash);
            }

            if (IsHandleCreated && InvokeRequired)
            {
                try { BeginInvoke((Action)Apply); } catch { }
            }
            else
            {
                Apply();
            }
        }

        string EffectiveNamePath => IsStream && !string.IsNullOrEmpty(CurrentDisplayName) ? CurrentDisplayName : player?.State.Path;
        string EffectiveResumeKey => IsStream ? ResumeStore.StreamKey(CurrentStreamHash, CurrentStreamFileId) : player?.State.Path;

        string ResumeKeyForQueueItem(QueueItem it)
        {
            if (it == null) return null;
            if (IsStream && it.StreamFileId > 0) return ResumeStore.StreamKey(CurrentStreamHash, it.StreamFileId);
            return it.Path;
        }

        void ApplyMpvStreamOptions(bool streaming)
        {
            if (player == null) return;
            if (sourceHeadersSet) ClearSourceHeaders();
            if (streaming)
            {
                player.Set("cache", "yes");
                player.Set("demuxer-max-bytes", TorrEngine.MpvStreamCacheMb(st.StreamCacheMb).ToString(CultureInfo.InvariantCulture) + "MiB");
                player.Set("force-seekable", "yes");
            }
            else
            {
                player.Set("cache", "auto");
                player.Set("demuxer-max-bytes", "150MiB");
                player.Set("force-seekable", "no");
            }
        }

        void ShowStreamStatus(string text, bool withCancel = true)
        {
            if (closing || !IsHandleCreated || !Visible || streamToast == null) return;
            streamToast.PopSticky(this, ToastArea(BottomBarShown), text, withCancel ? "Cancel" : null, withCancel ? (Action)CancelActiveStream : null);
        }

        void HideStreamStatus() => streamToast?.Dismiss();

        void CancelActiveStream()
        {
            CancelAndDispose(ref streamCts);
            HideStreamStatus();
            if (IsStream && !playbackRestartedForCurrent)
            {
                string hash = CurrentStreamHash;
                ResetStreamState(dropTorrent: false);
                DropTorrentUnlessDownloading(hash);
                if (player != null) player.Command("stop");
            }
            ShowToast("Streaming cancelled");
        }

        void ResetStreamState(bool dropTorrent = true)
        {
            CancelAndDispose(ref streamCts);
            HideStreamStatus();
            CancelAndClearStreamDownload();
            CancelSubSync();
            CancelStreamSubLookup();
            string oldHash = CurrentStreamHash;
            IsStream = false;
            CurrentDisplayName = null;
            CurrentStreamHash = null;
            CurrentStreamFileId = 0;
            activeTorrent = null;
            activeDebrid = null;
            activeSource = null;
            aniSkip.StreamMalHint = 0;
            if (sourceHeadersSet) ClearSourceHeaders();
            streamQueuePath = null;
            if (dropTorrent) DropTorrentUnlessDownloading(oldHash);
        }

        public void StartStreamEpisode(string streamUrl, string displayName, string infoHash, int fileId,
            IEnumerable<(string Url, string FileName, int FileId)> pack) =>
            StartStreamEpisode(streamUrl, displayName, infoHash, fileId,
                pack?.Select(f => (f.Url, f.FileName, f.FileId, (string)null)).ToList());

        // queueKey: the queue row this plays when it is not the URL itself (a debrid row)
        public void StartStreamEpisode(string streamUrl, string displayName, string infoHash, int fileId,
            IEnumerable<(string Url, string FileName, int FileId, string SortKey)> pack = null, string queueKey = null)
        {
            if (string.IsNullOrEmpty(streamUrl) || player == null) return;
            SaveResumeProgress();             // while the state still describes the video being left
            IsStream = true;
            CurrentDisplayName = displayName;
            CurrentStreamHash = infoHash;
            CurrentStreamFileId = fileId;
            streamQueuePath = queueKey ?? streamUrl;
            if (pack != null) queue.SyncStream(streamUrl, pack);
            ApplyMpvStreamOptions(true);
            OpenInternal(streamUrl, isStreamLoad: true);
        }

        public void OpenDirectStream(string url, string displayName, bool downloadAndSave = false, long knownSizeBytes = 0,
            string suggestedFileName = null, string packFolderName = null, DebridTorrent debrid = null, DebridFile debridFile = null)
        {
            if (closing || string.IsNullOrWhiteSpace(url)) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            if (player == null) { pendingFile = url; return; }

            SaveResumeProgress();
            ResetStreamState(dropTorrent: true);
            IsStream = true;
            CurrentDisplayName = string.IsNullOrWhiteSpace(displayName) ? url : displayName.Trim();
            CurrentStreamHash = null;
            CurrentStreamFileId = 0;
            if (debrid != null && debridFile != null && debrid.VideoFiles.Count > 1 && !string.IsNullOrEmpty(debrid.TorrentId))
            {
                // a whole torrent: every video is a row, only the one picked has a link so far
                activeDebrid = debrid;
                streamQueuePath = DebridKey(debrid, debridFile);
                CurrentDisplayName = debridFile.FileName;
                CurrentStreamHash = DebridResumeHash(debrid);
                CurrentStreamFileId = DebridResumeId(debridFile);
                queue.SyncStream(streamQueuePath, debrid.VideoFiles
                    .Select(f => (DebridKey(debrid, f), f.FileName, DebridResumeId(f), f.Path ?? f.FileName)).ToList());
            }
            else
            {
                streamQueuePath = url.Trim();
                queue.SyncSingleStream(streamQueuePath, CurrentDisplayName);
            }
            ApplyMpvStreamOptions(true);
            OpenInternal(url.Trim(), isStreamLoad: true);
            if (downloadAndSave)
            {
                string saveName = !string.IsNullOrWhiteSpace(suggestedFileName) ? suggestedFileName : CurrentDisplayName;
                if (StreamDownloaderFactory != null)
                    StartStreamDownload(url.Trim(), saveName, knownSizeBytes);
                else
                    EnsureDownloadManager().StartDownload(url.Trim(), st.EffectiveStreamDownloadDir, saveName,
                        DownloadMode.StreamAndDownload, knownSizeBytes, CurrentDisplayName, packFolderName, isP2P: false);
            }
        }

        public async Task OpenTorrentAsync(string magnetOrPath, int? preferredFileId = null, string displayTitleOverride = null,
            bool downloadAndSave = false, string suggestedFileName = null, bool forceP2p = false,
            string packFolderName = null, bool cleanName = false, ICollection<int> onlyFileIds = null)
        {
            if (closing || string.IsNullOrWhiteSpace(magnetOrPath)) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            if (player == null) { pendingFile = magnetOrPath; return; }

            NyaaClient.ExtraTrackers = st.StreamTrackers;

            CancelAndDispose(ref streamCts);
            var cts = new CancellationTokenSource();
            streamCts = cts;
            var ct = cts.Token;
            var ui = SynchronizationContext.Current;

            try
            {
                if (!forceP2p && st.HasDebrid && (TorrEngine.IsMagnet(magnetOrPath) || TorrEngine.IsTorrentFile(magnetOrPath)))
                {
                    string provName = DebridClient.ProviderDisplayName(st.DebridProvider);
                    ShowStreamStatus("Resolving via " + provName + "...");
                    using (var dc = new DebridClient())
                    {
                        var res = await dc.ResolveTorrentAsync(st.DebridProvider, st.DebridApiKey, magnetOrPath.Trim(), ct);
                        if (ct.IsCancellationRequested || closing) return;
                        if (!res.IsOk || res.Value == null)
                        {
                            HideStreamStatus();
                            string msg = !string.IsNullOrWhiteSpace(res.Message) ? res.Message : (provName + " could not resolve this torrent");
                            if (streamToast != null && IsHandleCreated && Visible)
                                streamToast.Pop(this, ToastArea(BottomBarShown), msg, "Use P2P",
                                    () => _ = OpenTorrentAsync(magnetOrPath, preferredFileId, displayTitleOverride, downloadAndSave, suggestedFileName, forceP2p: true, packFolderName: packFolderName, cleanName: cleanName));
                            else
                                ShowToast(msg);
                            return;
                        }

                        var torrent = res.Value;
                        DebridFile chosen = null;
                        if (torrent.VideoFiles.Count == 1)
                            chosen = torrent.VideoFiles[0];
                        else if (preferredFileId.HasValue)
                            chosen = torrent.VideoFiles.FirstOrDefault(x => x.Id == preferredFileId.Value);

                        if (chosen != null)
                        {
                            ShowStreamStatus("Getting direct link...");
                            var linkRes = await dc.ResolveFileLinkAsync(st.DebridProvider, st.DebridApiKey, torrent, chosen, ct);
                            if (ct.IsCancellationRequested || closing) return;
                            HideStreamStatus();
                            if (!linkRes.IsOk || string.IsNullOrWhiteSpace(linkRes.Value))
                            {
                                ShowToast(!string.IsNullOrWhiteSpace(linkRes.Message) ? linkRes.Message : "Could not get direct link");
                                return;
                            }
                            string disp = !string.IsNullOrWhiteSpace(displayTitleOverride) ? displayTitleOverride.Trim() : chosen.FileName;
                            OpenDirectStream(linkRes.Value, disp, downloadAndSave, chosen.SizeBytes,
                                cleanName ? MediaNaming.FileName(disp, chosen.FileName, linkRes.Value) : chosen.FileName,
                                MediaNaming.Subfolder(cleanName, packFolderName, torrent.VideoFiles.Count > 1, torrent.Title), torrent, chosen);
                            return;
                        }

                        HideStreamStatus();
                        var rows = torrent.VideoFiles.Select(file =>
                        {
                            string sz = DebridClient.FormatFileSize(file.SizeBytes);
                            string lbl = string.IsNullOrEmpty(sz) ? file.FileName : file.FileName + " · " + sz;
                            return new PopupItem
                            {
                                Text = lbl,
                                Click = () => _ = OpenDebridChosenFileAsync(torrent, file, displayTitleOverride, downloadAndSave, packFolderName: packFolderName, cleanName: cleanName),
                            };
                        }).ToList();
                        var anchor = new Rectangle(Math.Max(S(16), (ClientSize.Width - S(420)) / 2), S(56), S(420), S(1));
                        new PopupMenu(s, rows, 12, S(420)).OpenAt(this, anchor, "debridmain");
                        return;
                    }
                }

                if (!tools.TorrServerReady)
                {
                    ShowStreamStatus("Downloading streaming engine...");
                    await tools.EnsureTorrServerAsync(p =>
                    {
                        if (ct.IsCancellationRequested || closing) return;
                        string msg = p.Fraction >= 0
                            ? "Downloading streaming engine · " + ((int)Math.Round(p.Fraction * 100)).ToString(CultureInfo.InvariantCulture) + "%"
                            : (p.Text ?? "Downloading streaming engine...");
                        ui?.Post(_ => { if (!closing && !ct.IsCancellationRequested) ShowStreamStatus(msg); }, null);
                    }, ct);
                }

                if (ct.IsCancellationRequested || closing) return;
                if (torrEngine == null) torrEngine = new TorrEngine(tools.TorrServerPath);
                if (!torrEngine.IsRunning) ShowStreamStatus("Starting streaming engine...");
                await torrEngine.EnsureRunningAsync(st.StreamCacheMb, ct);
                if (ct.IsCancellationRequested || closing) return;

                string prevHash = CurrentStreamHash;
                ShowStreamStatus("Connecting to peers...");
                string linkToOpen = TorrEngine.IsMagnet(magnetOrPath)
                    ? NyaaClient.AppendTrackersToMagnet(magnetOrPath.Trim(), st.StreamTrackers)
                    : magnetOrPath.Trim();
                TorrInfo info = TorrEngine.IsTorrentFile(magnetOrPath)
                    ? await torrEngine.AddTorrentFileAsync(magnetOrPath.Trim().Trim('"'), ct)
                    : await torrEngine.AddMagnetOrUrlAsync(linkToOpen, ct);
                if (ct.IsCancellationRequested || closing) return;

                if (info == null || info.VideoFiles.Count == 0)
                {
                    HideStreamStatus();
                    ShowToast("No playable video files found in this torrent");
                    return;
                }

                if (!string.IsNullOrEmpty(prevHash) && !string.Equals(prevHash, info.Hash, StringComparison.OrdinalIgnoreCase))
                    DropTorrentUnlessDownloading(prevHash);

                activeTorrent = info;
                TorrFile pick = preferredFileId.HasValue
                    ? info.VideoFiles.FirstOrDefault(f => f.Id == preferredFileId.Value) ?? info.VideoFiles[0]
                    : info.VideoFiles[0];

                // the episode picker queues only what was ticked
                var pack = info.VideoFiles.Where(f => onlyFileIds == null || f.Id == pick.Id || onlyFileIds.Contains(f.Id))
                    .Select(f => (torrEngine.GetStreamUrl(info.Hash, f.Id, f.FileName), f.FileName, f.Id, f.Path ?? f.FileName)).ToList();
                string url = torrEngine.GetStreamUrl(info.Hash, pick.Id, pick.FileName);
                string displayName = !string.IsNullOrWhiteSpace(displayTitleOverride) ? displayTitleOverride.Trim() : pick.FileName;
                StartStreamEpisode(url, displayName, info.Hash, pick.Id, pack);
                if (downloadAndSave)
                {
                    string ext = Path.GetExtension(pick.FileName ?? "");
                    string saveName = cleanName
                        ? MediaNaming.FileName(displayName, pick.FileName, url)
                        : !string.IsNullOrWhiteSpace(displayTitleOverride)
                            ? displayTitleOverride.Trim() + (string.IsNullOrWhiteSpace(ext) ? ".mkv" : ext)
                            : (!string.IsNullOrWhiteSpace(pick.FileName) ? pick.FileName : suggestedFileName);
                    string packSub = cleanName ? MediaNaming.Folder(packFolderName) : (info.VideoFiles.Count > 1 ? info.Title : null);
                    if (StreamDownloaderFactory != null)
                        StartStreamDownload(url, saveName, pick.Length);
                    else
                        EnsureDownloadManager().StartDownload(url, st.EffectiveStreamDownloadDir, saveName,
                            DownloadMode.StreamAndDownload, pick.Length, displayName, packSub, isP2P: true);
                }

                _ = PollStreamBufferingAsync(info.Hash, cts);
            }
            catch (OperationCanceledException)
            {
                HideStreamStatus();
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                HideStreamStatus();
                if (!closing) ShowToast("Couldn't start stream: " + Short(ex));
            }
        }

        async Task<DebridResult<string>> DebridLinkAsync(DebridTorrent torrent, DebridFile file, CancellationToken ct)
        {
            if (DebridLinkForTest != null) return await DebridLinkForTest(torrent, file);
            using (var dc = new DebridClient())
                return await dc.ResolveFileLinkAsync(st.DebridProvider, st.DebridApiKey, torrent, file, ct);
        }

        // fromQueue: the torrent is already the queue, so only the playing row changes (no reset, no new queue)
        public async Task OpenDebridChosenFileAsync(DebridTorrent torrent, DebridFile file, string displayTitleOverride, bool downloadAndSave, bool fromQueue = false,
            string packFolderName = null, bool cleanName = false)
        {
            if (closing || torrent == null || file == null) return;
            CancelAndDispose(ref streamCts);
            var cts = new CancellationTokenSource();
            streamCts = cts;
            try
            {
                ShowStreamStatus("Getting direct link...");
                var linkRes = await DebridLinkAsync(torrent, file, cts.Token);
                if (cts.Token.IsCancellationRequested || closing) return;
                HideStreamStatus();
                if (!linkRes.IsOk || string.IsNullOrWhiteSpace(linkRes.Value))
                {
                    ShowToast(!string.IsNullOrWhiteSpace(linkRes.Message) ? linkRes.Message : "Could not get direct link");
                    return;
                }
                if (fromQueue)
                {
                    if (!IsStream || !ReferenceEquals(activeDebrid, torrent)) return;     // the stream was closed or replaced meanwhile
                    StartStreamEpisode(linkRes.Value.Trim(), file.FileName, DebridResumeHash(torrent), DebridResumeId(file), null, DebridKey(torrent, file));
                    return;
                }
                string disp = !string.IsNullOrWhiteSpace(displayTitleOverride) ? displayTitleOverride.Trim() : file.FileName;
                OpenDirectStream(linkRes.Value, disp, downloadAndSave, file.SizeBytes,
                    cleanName ? MediaNaming.FileName(disp, file.FileName, linkRes.Value) : file.FileName,
                    MediaNaming.Subfolder(cleanName, packFolderName, torrent.VideoFiles.Count > 1, torrent.Title), torrent, file);
            }
            catch (OperationCanceledException) { HideStreamStatus(); }
            catch
            {
                HideStreamStatus();
                if (!closing) ShowToast("Could not get direct link");
            }
        }

        // a queue row for a debrid file: fetch its link now. A row with no torrent behind it is never sent to mpv.
        async Task OpenDebridRowAsync(QueueItem item)
        {
            if (!TryParseDebridKey(item.Path, out string torrentId, out int fileId)) { DropDeadStreamRow(item.Path); return; }
            var torrent = activeDebrid;
            var file = torrent != null && torrent.TorrentId == torrentId ? torrent.VideoFiles.FirstOrDefault(x => x.Id == fileId) : null;
            if (file != null) { await OpenDebridChosenFileAsync(torrent, file, null, false, fromQueue: true); return; }
            // the torrent is gone from memory (restart, closed stream): add it again when its hash is known
            string hash = CurrentStreamHash;
            if (!string.IsNullOrEmpty(hash) && !hash.StartsWith("debrid-", StringComparison.OrdinalIgnoreCase))
            {
                await OpenTorrentAsync("magnet:?xt=urn:btih:" + hash, fileId);
                return;
            }
            DropDeadStreamRow(item.Path);
        }

        void DropDeadStreamRow(string path, string message = "Open the torrent again to continue")
        {
            queue.Remove(path);
            ShowToast(message);
        }

        async Task PollStreamBufferingAsync(string hash, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                while (!ct.IsCancellationRequested && !closing && IsStream &&
                       string.Equals(CurrentStreamHash, hash, StringComparison.OrdinalIgnoreCase) &&
                       !playbackRestartedForCurrent)
                {
                    var stats = torrEngine != null ? await torrEngine.GetStatsAsync(hash, ct) : null;
                    if (ct.IsCancellationRequested || closing || playbackRestartedForCurrent) break;
                    if (stats != null)
                    {
                        int seeds = stats.ConnectedSeeders > 0 ? stats.ConnectedSeeders : stats.ActivePeers;
                        string text = seeds > 0 || stats.DownloadSpeed > 0
                            ? "Buffering · " + seeds.ToString(CultureInfo.InvariantCulture) + (seeds == 1 ? " seed" : " seeds") + " · " + TorrEngine.FormatSpeed(stats.DownloadSpeed)
                            : "Connecting to peers...";
                        ShowStreamStatus(text);
                    }
                    await Task.Delay(600, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        void OnStreamPlaybackRestart()
        {
            if (!IsStream) return;
            CancelAndDispose(ref streamCts);
            HideStreamStatus();
        }

        bool TryOpenClipboardStream()
        {
            if (!st.Streaming || setupShowing || editMode) return false;
            try
            {
                if (!Clipboard.ContainsText()) return false;
                string txt = (Clipboard.GetText() ?? "").Trim();
                if (TorrEngine.IsMagnet(txt) || TorrEngine.IsTorrentUrl(txt) || (TorrEngine.IsTorrentFile(txt) && File.Exists(txt.Trim('"'))))
                {
                    Open(txt);
                    return true;
                }
            }
            catch { }
            return false;
        }

        public void ShowStreamWindow() => ShowStreamWindow(null);

        public void ShowStreamWindow(StreamTab? initialTab)
        {
            if (closing || setupShowing) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            using (var f = new StreamForm(s, st, downloadManager: EnsureDownloadManager(), thumbCache: thumbCache, initialTab: initialTab))
            {
                if (miniMode) f.StartPosition = FormStartPosition.CenterScreen;
                f.TopMost = TopMost;
                f.SourceClientFactory = () => SourcesClient;
                f.SourceNotice = ShowToast;
                f.FolderPosterSearch = (q, ct) => aniSkip.SearchAsync(q, ct);
                f.TorrentLister = ListTorrentFilesAsync;
                f.TorrentRelease = ReleaseListedTorrent;
                f.SourcePlaySelected += pick => { pickedMedia = null; _ = PlaySourceAsync(pick); };
                f.StreamSelected += link => { pickedMedia = null; _ = OpenTorrentAsync(link); };
                f.StreamPickSelected += pick =>
                {
                    if (pick == null || string.IsNullOrWhiteSpace(pick.Url)) return;
                    if (pick.Batch != null)
                    {
                        pickedMedia = null;
                        _ = StartBatchAsync(pick);
                        return;
                    }
                    var mode = pick.Mode != DownloadMode.StreamOnly
                        ? pick.Mode
                        : (pick.DownloadAndSave ? DownloadMode.StreamAndDownload : DownloadMode.StreamOnly);

                    if (mode == DownloadMode.DownloadOnly)
                    {
                        _ = StartBackgroundDownloadAsync(pick);
                        return;
                    }

                    bool save = mode == DownloadMode.StreamAndDownload;
                    pickedMedia = pick.Media;      // Movies & Series knows the exact title and episode, for online subtitles
                    if (pick.IsDirectHttp)
                        OpenDirectStream(pick.Url, pick.DisplayTitle, save, pick.KnownSizeBytes, pick.SuggestedFileName,
                            MediaNaming.Subfolder(pick.CleanName, pick.PackFolderName, false, null));
                    else
                        _ = OpenTorrentAsync(pick.Url, pick.PreferredFileId, pick.DisplayTitle, save, pick.SuggestedFileName, pick.ForceP2P,
                            pick.CleanName ? MediaNaming.Folder(pick.PackFolderName) : null, pick.CleanName);
                };
                WithDialog(() => f.ShowDialog(this));
            }
        }

        async Task StartBackgroundDownloadAsync(StreamPick pick)
        {
            if (closing || pick == null || string.IsNullOrWhiteSpace(pick.Url)) return;
            var mgr = EnsureDownloadManager();
            string title = !string.IsNullOrWhiteSpace(pick.DisplayTitle) ? pick.DisplayTitle : pick.SuggestedFileName;
            string saveName = !string.IsNullOrWhiteSpace(pick.SuggestedFileName) ? pick.SuggestedFileName : title;

            if (pick.IsDirectHttp)
            {
                if (pick.CleanName) saveName = MediaNaming.FileName(saveName, null, pick.Url);
                mgr.StartDownload(pick.Url.Trim(), st.EffectiveStreamDownloadDir, saveName,
                    DownloadMode.DownloadOnly, pick.KnownSizeBytes, title, MediaNaming.Subfolder(pick.CleanName, pick.PackFolderName, false, null), isP2P: false);
                ShowToast("Download started");
                return;
            }

            if (bgDownloadCts == null || bgDownloadCts.IsCancellationRequested)
                bgDownloadCts = new CancellationTokenSource();
            var ct = bgDownloadCts.Token;

            try
            {
                if (!pick.ForceP2P && st.HasDebrid && (TorrEngine.IsMagnet(pick.Url) || TorrEngine.IsTorrentFile(pick.Url)))
                {
                    ShowToast("Resolving download via " + DebridClient.ProviderDisplayName(st.DebridProvider) + "...");
                    using (var dc = new DebridClient())
                    {
                        var res = await dc.ResolveTorrentAsync(st.DebridProvider, st.DebridApiKey, pick.Url.Trim(), ct);
                        if (ct.IsCancellationRequested || closing) return;
                        if (res.IsOk && res.Value != null && res.Value.VideoFiles.Count > 0)
                        {
                            var tor = res.Value;
                            string sub = MediaNaming.Subfolder(pick.CleanName, pick.PackFolderName, tor.VideoFiles.Count > 1, tor.Title);
                            var chosen = pick.PreferredFileId.HasValue
                                ? tor.VideoFiles.FirstOrDefault(x => x.Id == pick.PreferredFileId.Value) ?? tor.VideoFiles[0]
                                : tor.VideoFiles[0];
                            var linkRes = await dc.ResolveFileLinkAsync(st.DebridProvider, st.DebridApiKey, tor, chosen, ct);
                            if (ct.IsCancellationRequested || closing) return;
                            if (linkRes.IsOk && !string.IsNullOrWhiteSpace(linkRes.Value))
                            {
                                string dlName = pick.CleanName ? MediaNaming.FileName(saveName, chosen.FileName, linkRes.Value) : chosen.FileName;
                                mgr.StartDownload(linkRes.Value, st.EffectiveStreamDownloadDir, dlName,
                                    DownloadMode.DownloadOnly, chosen.SizeBytes, pick.CleanName ? title : chosen.FileName, sub, isP2P: false);
                                ShowToast("Download started");
                                return;
                            }
                        }
                    }
                }

                // P2P background download via TorrEngine (without disturbing current playback)
                if (!tools.TorrServerReady)
                {
                    ShowToast("Downloading streaming engine...");
                    await tools.EnsureTorrServerAsync(_ => { }, ct);
                }
                if (ct.IsCancellationRequested || closing) return;
                if (torrEngine == null) torrEngine = new TorrEngine(tools.TorrServerPath);
                await torrEngine.EnsureRunningAsync(st.StreamCacheMb, ct);
                if (ct.IsCancellationRequested || closing) return;

                string linkToOpen = TorrEngine.IsMagnet(pick.Url)
                    ? NyaaClient.AppendTrackersToMagnet(pick.Url.Trim(), st.StreamTrackers)
                    : pick.Url.Trim();
                TorrInfo info = TorrEngine.IsTorrentFile(pick.Url)
                    ? await torrEngine.AddTorrentFileAsync(pick.Url.Trim().Trim('"'), ct)
                    : await torrEngine.AddMagnetOrUrlAsync(linkToOpen, ct);
                if (ct.IsCancellationRequested || closing) return;

                if (info == null || info.VideoFiles.Count == 0)
                {
                    ShowToast("No downloadable video files found");
                    return;
                }

                TorrFile file = pick.PreferredFileId.HasValue
                    ? info.VideoFiles.FirstOrDefault(f => f.Id == pick.PreferredFileId.Value) ?? info.VideoFiles[0]
                    : info.VideoFiles[0];
                string url = torrEngine.GetStreamUrl(info.Hash, file.Id, file.FileName);
                string packSub = MediaNaming.Subfolder(pick.CleanName, pick.PackFolderName, info.VideoFiles.Count > 1, info.Title);
                string p2pName = pick.CleanName ? MediaNaming.FileName(saveName, file.FileName, url) : file.FileName;
                mgr.StartDownload(url, st.EffectiveStreamDownloadDir, p2pName,
                    DownloadMode.DownloadOnly, file.Length, pick.CleanName ? title : file.FileName, packSub, isP2P: true);
                ShowToast("Download started");
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!closing) ShowToast("Could not start download");
            }
        }

        public void StartStreamDownload(string url, string suggestedFileName, long knownTotalBytes = 0)
        {
            if (closing || string.IsNullOrWhiteSpace(url)) return;
            CancelAndClearStreamDownload();

            var dl = StreamDownloaderFactory != null ? StreamDownloaderFactory() : new StreamDownloader();
            streamDownloader = dl;
            top?.SetDownloadState(StreamDownloadStatus.Downloading, 0, 0, null);
            SyncTopProgressStrip();

            dl.ProgressChanged += p =>
            {
                if (closing || IsDisposed) return;
                void Apply()
                {
                    if (closing || IsDisposed || streamDownloader != dl) return;
                    if (p.Status == StreamDownloadStatus.Downloading)
                    {
                        top?.SetDownloadState(StreamDownloadStatus.Downloading, p.Percent, p.BytesPerSec, null);
                        topProgressWin?.SetProgress(p.Percent);
                        SyncTopProgressStrip();
                    }
                    else if (p.Status == StreamDownloadStatus.Completed)
                    {
                        top?.SetDownloadState(StreamDownloadStatus.Completed, 100, 0, p.SavedFilePath);
                        SyncTopProgressStrip();
                        RefreshQueuePopup();          // the saved file can give the row its picture now
                    }
                    else if (p.Status == StreamDownloadStatus.Cancelled)
                    {
                        top?.ClearDownloadState();
                        SyncTopProgressStrip();
                    }
                    else if (p.Status == StreamDownloadStatus.Failed)
                    {
                        top?.ClearDownloadState();
                        SyncTopProgressStrip();
                        if (!string.IsNullOrWhiteSpace(p.ErrorMessage))
                            ShowToast("Download stopped: " + Short(new Exception(p.ErrorMessage)));
                    }
                }

                if (IsHandleCreated && InvokeRequired)
                {
                    try { BeginInvoke((Action)Apply); } catch { }
                }
                else
                {
                    Apply();
                }
            };

            _ = dl.StartAsync(url, st.EffectiveStreamDownloadDir, suggestedFileName, knownTotalBytes);
        }

        public void CancelStreamDownloadOnly()
        {
            if (streamDownloader != null)
            {
                var dl = streamDownloader;
                streamDownloader = null;
                Log.Safe(() => dl.Cancel());
            }
            if (downloadManager != null && downloadManager.ActiveCount > 0)
            {
                Log.Safe(() => downloadManager.CancelAllAndWait(400));
            }
            top?.ClearDownloadState();
            SyncTopProgressStrip();
            ShowToast("Download cancelled (keeps playing)");
        }

        void CancelAndClearStreamDownload(bool waitForCleanup = false)
        {
            var dl = streamDownloader;
            streamDownloader = null;
            if (dl != null)
            {
                if (waitForCleanup) Log.Safe(() => dl.Dispose());
                else Log.Safe(() => dl.Cancel());
            }
            top?.ClearDownloadState();
            SyncTopProgressStrip();
        }

        void OpenSavedStreamInExplorer()
        {
            string saved = top?.DownloadSavedPath ?? streamDownloader?.SavedFilePath;
            if (string.IsNullOrWhiteSpace(saved)) return;
            if (OpenSavedFolderOverride != null)
            {
                OpenSavedFolderOverride(saved);
                return;
            }
            Log.Safe(() =>
            {
                if (File.Exists(saved))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + saved + "\"") { UseShellExecute = true });
                }
                else
                {
                    string dir = Path.GetDirectoryName(saved);
                    if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                }
            });
        }

        void SyncTopProgressStrip()
        {
            if (closing || !overlaysReady || !IsHandleCreated) return;
            bool showStrip = IsStreamDownloadActive && !topWin.Wanted && !modal && !setupShowing && WindowState != FormWindowState.Minimized;
            if (showStrip)
            {
                if (topProgressWin == null || topProgressWin.IsDisposed)
                    topProgressWin = new TopProgressStrip();
                var screenClient = RectangleToScreen(ClientRectangle);
                var stripRect = new Rectangle(screenClient.X, screenClient.Y, screenClient.Width, Math.Max(2, S(2)));
                if (topProgressWin.Bounds != stripRect) topProgressWin.Bounds = stripRect;
                topProgressWin.SetProgress(downloadManager != null && downloadManager.ActiveCount > 0
                    ? downloadManager.GetAggregateSummary().Percent
                    : (streamDownloader?.Percent ?? 0));
                topProgressWin.SetShown(this, true);
            }
            else if (topProgressWin != null && !topProgressWin.IsDisposed)
            {
                topProgressWin.SetShown(this, false);
            }
        }

        bool ConfirmCloseWithActiveDownload()
        {
            if (forceExitFromCommand || !IsStreamDownloadActive) return true;
            double pctVal = downloadManager != null && downloadManager.ActiveCount > 0
                ? downloadManager.GetAggregateSummary().Percent
                : (streamDownloader?.Percent ?? 0);
            int pct = (int)Math.Round(Math.Max(0, Math.Min(100, pctVal)));
            string msg = "Download still in progress (" + pct.ToString(CultureInfo.InvariantCulture) + "%). Close Blend and cancel it?";
            DialogResult res = WithDialog(() =>
                BlendDialog.ShowConfirm(this, msg, "Blend", "Close & Cancel", "Cancel", confirmIsPrimary: false, scale: s));
            // If it finished while the dialog was open, allow closing cleanly
            return !IsStreamDownloadActive || res == DialogResult.OK;
        }

        public void TriggerExitCommandForTest()
        {
            forceExitFromCommand = true;
            Close();
        }

        void StopTorrEngineForSettings()
        {
            if (IsStream) CloseVideo();
            else ResetStreamState(dropTorrent: true);
            Log.Safe(() => torrEngine?.Dispose());
            torrEngine = null;
        }

        void DisposeStreaming()
        {
            DisposeSources();
            CancelAndDispose(ref streamCts);
            CancelAndDispose(ref bgDownloadCts);
            streamToast?.Dismiss();
            CancelAndClearStreamDownload(waitForCleanup: true);
            if (downloadManager != null)
            {
                downloadManager.Changed -= OnDownloadManagerChanged;
                downloadManager.Completed -= OnDownloadManagerCompleted;
                Log.Safe(() => downloadManager.Dispose());
                downloadManager = null;
            }
            Log.Safe(() => topProgressWin?.Dispose());
            topProgressWin = null;
            Log.Safe(() => torrEngine?.Dispose());
            torrEngine = null;
        }
    }
}
