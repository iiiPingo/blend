using System;
using System.Collections.Generic;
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

        public bool IsStream { get; private set; }
        public string CurrentDisplayName { get; private set; }
        public string CurrentStreamHash { get; private set; }
        public int CurrentStreamFileId { get; private set; }
        public Toast StreamToastForTest => streamToast;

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
            IsStream = true;
            CurrentDisplayName = displayName;
            CurrentStreamHash = infoHash;
            CurrentStreamFileId = fileId;
            if (pack != null) queue.SyncStream(streamUrl, pack);
            ApplyMpvStreamOptions(true);
            OpenInternal(streamUrl, isStreamLoad: true);
        }

        public void OpenDirectStream(string url, string displayName)
        {
            if (closing || string.IsNullOrWhiteSpace(url)) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            if (player == null) { pendingFile = url; return; }

            ResetStreamState(dropTorrent: true);
            IsStream = true;
            CurrentDisplayName = string.IsNullOrWhiteSpace(displayName) ? url : displayName.Trim();
            CurrentStreamHash = null;
            CurrentStreamFileId = 0;
            ApplyMpvStreamOptions(true);
            OpenInternal(url.Trim(), isStreamLoad: true);
        }

        public async Task OpenTorrentAsync(string magnetOrPath, int? preferredFileId = null, string displayTitleOverride = null)
        {
            if (closing || string.IsNullOrWhiteSpace(magnetOrPath)) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            if (player == null) { pendingFile = magnetOrPath; return; }

            CancelAndDispose(ref streamCts);
            var cts = new CancellationTokenSource();
            streamCts = cts;
            var ct = cts.Token;
            var ui = SynchronizationContext.Current;

            try
            {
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
                TorrInfo info = TorrEngine.IsTorrentFile(magnetOrPath)
                    ? await torrEngine.AddTorrentFileAsync(magnetOrPath.Trim().Trim('"'), ct)
                    : await torrEngine.AddMagnetOrUrlAsync(magnetOrPath.Trim(), ct);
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
                    if (pick.IsDirectHttp) OpenDirectStream(pick.Url, pick.DisplayTitle);
                    else _ = OpenTorrentAsync(pick.Url, pick.PreferredFileId, pick.DisplayTitle);
                };
                WithDialog(() => f.ShowDialog(this));
            }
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
            Log.Safe(() => torrEngine?.Dispose());
            torrEngine = null;
        }
    }
}
