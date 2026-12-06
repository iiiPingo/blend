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
        Toast streamToast;
        TorrInfo activeTorrent;
        StreamDownloader streamDownloader;
        TopProgressStrip topProgressWin;
        bool forceExitFromCommand;

        public bool IsStream { get; private set; }
        public string CurrentDisplayName { get; private set; }
        public string CurrentStreamHash { get; private set; }
        public int CurrentStreamFileId { get; private set; }
        public Toast StreamToastForTest => streamToast;
        public StreamDownloader StreamDownloaderForTest => streamDownloader;
        public bool IsStreamDownloadActive => streamDownloader != null && streamDownloader.IsActive;
        public Func<StreamDownloader> StreamDownloaderFactory { get; set; }
        public Action<string> OpenSavedFolderOverride { get; set; }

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
                if (!string.IsNullOrEmpty(hash)) _ = torrEngine?.DropAsync(hash);
                if (player != null) player.Command("stop");
            }
            ShowToast("Streaming cancelled");
        }

        void ResetStreamState(bool dropTorrent = true)
        {
            CancelAndDispose(ref streamCts);
            HideStreamStatus();
            CancelAndClearStreamDownload();
            string oldHash = CurrentStreamHash;
            IsStream = false;
            CurrentDisplayName = null;
            CurrentStreamHash = null;
            CurrentStreamFileId = 0;
            activeTorrent = null;
            if (dropTorrent && !string.IsNullOrEmpty(oldHash))
                _ = torrEngine?.DropAsync(oldHash);
        }

        public void StartStreamEpisode(string streamUrl, string displayName, string infoHash, int fileId,
            IEnumerable<(string Url, string FileName, int FileId)> pack = null)
        {
            if (string.IsNullOrEmpty(streamUrl) || player == null) return;
            SaveResumeProgress();             // while the state still describes the video being left
            IsStream = true;
            CurrentDisplayName = displayName;
            CurrentStreamHash = infoHash;
            CurrentStreamFileId = fileId;
            if (pack != null) queue.SyncStream(streamUrl, pack);
            ApplyMpvStreamOptions(true);
            OpenInternal(streamUrl, isStreamLoad: true);
        }

        public void OpenDirectStream(string url, string displayName, bool downloadAndSave = false, long knownSizeBytes = 0, string suggestedFileName = null)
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
            queue.SyncSingleStream(url.Trim(), CurrentDisplayName);
            ApplyMpvStreamOptions(true);
            OpenInternal(url.Trim(), isStreamLoad: true);
            if (downloadAndSave)
            {
                string saveName = !string.IsNullOrWhiteSpace(suggestedFileName) ? suggestedFileName : CurrentDisplayName;
                StartStreamDownload(url.Trim(), saveName, knownSizeBytes);
            }
        }

        public async Task OpenTorrentAsync(string magnetOrPath, int? preferredFileId = null, string displayTitleOverride = null,
            bool downloadAndSave = false, string suggestedFileName = null, bool forceP2p = false)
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
                                    () => _ = OpenTorrentAsync(magnetOrPath, preferredFileId, displayTitleOverride, downloadAndSave, suggestedFileName, forceP2p: true));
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
                            OpenDirectStream(linkRes.Value, disp, downloadAndSave, chosen.SizeBytes, chosen.FileName);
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
                                Click = () => _ = OpenDebridChosenFileAsync(torrent, file, displayTitleOverride, downloadAndSave),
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
                    _ = torrEngine.DropAsync(prevHash);

                activeTorrent = info;
                TorrFile pick = preferredFileId.HasValue
                    ? info.VideoFiles.FirstOrDefault(f => f.Id == preferredFileId.Value) ?? info.VideoFiles[0]
                    : info.VideoFiles[0];

                var pack = info.VideoFiles.Select(f => (torrEngine.GetStreamUrl(info.Hash, f.Id, f.FileName), f.FileName, f.Id)).ToList();
                string url = torrEngine.GetStreamUrl(info.Hash, pick.Id, pick.FileName);
                string displayName = !string.IsNullOrWhiteSpace(displayTitleOverride) ? displayTitleOverride.Trim() : pick.FileName;
                StartStreamEpisode(url, displayName, info.Hash, pick.Id, pack);
                if (downloadAndSave)
                {
                    string ext = Path.GetExtension(pick.FileName ?? "");
                    string saveName = !string.IsNullOrWhiteSpace(displayTitleOverride)
                        ? displayTitleOverride.Trim() + (string.IsNullOrWhiteSpace(ext) ? ".mkv" : ext)
                        : (!string.IsNullOrWhiteSpace(pick.FileName) ? pick.FileName : suggestedFileName);
                    StartStreamDownload(url, saveName, pick.Length);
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

        async Task OpenDebridChosenFileAsync(DebridTorrent torrent, DebridFile file, string displayTitleOverride, bool downloadAndSave)
        {
            if (closing || torrent == null || file == null) return;
            CancelAndDispose(ref streamCts);
            var cts = new CancellationTokenSource();
            streamCts = cts;
            try
            {
                ShowStreamStatus("Getting direct link...");
                using (var dc = new DebridClient())
                {
                    var linkRes = await dc.ResolveFileLinkAsync(st.DebridProvider, st.DebridApiKey, torrent, file, cts.Token);
                    if (cts.Token.IsCancellationRequested || closing) return;
                    HideStreamStatus();
                    if (!linkRes.IsOk || string.IsNullOrWhiteSpace(linkRes.Value))
                    {
                        ShowToast(!string.IsNullOrWhiteSpace(linkRes.Message) ? linkRes.Message : "Could not get direct link");
                        return;
                    }
                    string disp = !string.IsNullOrWhiteSpace(displayTitleOverride) ? displayTitleOverride.Trim() : file.FileName;
                    OpenDirectStream(linkRes.Value, disp, downloadAndSave, file.SizeBytes, file.FileName);
                }
            }
            catch (OperationCanceledException) { HideStreamStatus(); }
            catch
            {
                HideStreamStatus();
                if (!closing) ShowToast("Could not get direct link");
            }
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

        public void ShowStreamWindow()
        {
            if (closing || setupShowing) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            using (var f = new StreamForm(s, st))
            {
                if (miniMode) f.StartPosition = FormStartPosition.CenterScreen;
                f.TopMost = TopMost;
                f.StreamSelected += link => _ = OpenTorrentAsync(link);
                f.StreamPickSelected += pick =>
                {
                    if (pick == null || string.IsNullOrWhiteSpace(pick.Url)) return;
                    if (pick.IsDirectHttp)
                        OpenDirectStream(pick.Url, pick.DisplayTitle, pick.DownloadAndSave, pick.KnownSizeBytes, pick.SuggestedFileName);
                    else
                        _ = OpenTorrentAsync(pick.Url, pick.PreferredFileId, pick.DisplayTitle, pick.DownloadAndSave, pick.SuggestedFileName);
                };
                WithDialog(() => f.ShowDialog(this));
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
            if (streamDownloader == null) return;
            var dl = streamDownloader;
            streamDownloader = null;
            Log.Safe(() => dl.Cancel());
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
                topProgressWin.SetProgress(streamDownloader?.Percent ?? 0);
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
            int pct = (int)Math.Round(Math.Max(0, Math.Min(100, streamDownloader?.Percent ?? 0)));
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
            CancelAndDispose(ref streamCts);
            streamToast?.Dismiss();
            CancelAndClearStreamDownload(waitForCleanup: true);
            Log.Safe(() => topProgressWin?.Dispose());
            topProgressWin = null;
            Log.Safe(() => torrEngine?.Dispose());
            torrEngine = null;
        }
    }
}
