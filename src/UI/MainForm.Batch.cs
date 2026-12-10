using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // The player's side of the season-pack picker: listing a torrent, playing the chosen episodes, saving them in turn.
    // Privacy: nothing here logs a title, link or path.
    sealed partial class MainForm
    {
        async Task<TorrInfo> ListTorrentFilesAsync(string link, CancellationToken ct)
        {
            if (!tools.TorrServerReady) await tools.EnsureTorrServerAsync(_ => { }, ct);
            ct.ThrowIfCancellationRequested();
            if (torrEngine == null) torrEngine = new TorrEngine(tools.TorrServerPath);
            await torrEngine.EnsureRunningAsync(st.StreamCacheMb, ct);
            return await LoadTorrentAsync(torrEngine, link, st.StreamTrackers, ct);
        }

        static Task<TorrInfo> LoadTorrentAsync(TorrEngine engine, string link, string trackers, CancellationToken ct)
        {
            string l = link.Trim();
            if (TorrEngine.IsTorrentFile(l)) return engine.AddTorrentFileAsync(l.Trim('"'), ct);
            return engine.AddMagnetOrUrlAsync(TorrEngine.IsMagnet(l) ? NyaaClient.AppendTrackersToMagnet(l, trackers) : l, ct);
        }

        void DropTorrentUnlessDownloading(string hash)
        {
            if (string.IsNullOrEmpty(hash) || (downloadManager != null && downloadManager.UsesTorrent(hash))) return;
            _ = torrEngine?.DropAsync(hash);
        }

        // the picker was closed without choosing: let the torrent go, unless it is playing or being saved
        void ReleaseListedTorrent(string hash)
        {
            if (!string.Equals(hash, CurrentStreamHash, StringComparison.OrdinalIgnoreCase)) DropTorrentUnlessDownloading(hash);
        }

        async Task StartBatchAsync(StreamPick pick)
        {
            var batch = pick.Batch;
            if (closing || batch?.Episodes == null || batch.Episodes.Count == 0) return;
            if (!st.Streaming)
            {
                ShowToast("Enable torrent streaming in Settings > Streaming first");
                return;
            }
            // the download is registered first, so starting playback never drops the torrent it needs
            if (pick.Mode != DownloadMode.StreamOnly) StartBatchDownload(pick);
            if (pick.Mode == DownloadMode.DownloadOnly || batch.Play == null) return;

            var ids = new HashSet<int>(batch.Episodes.Select(e => e.File.Id));
            if (batch.Debrid != null)
            {
                var chosen = batch.Debrid.Only(ids);
                var file = chosen.VideoFiles.FirstOrDefault(f => f.Id == batch.Play.File.Id);
                if (file != null) await OpenDebridChosenFileAsync(chosen, file, null, false);
            }
            else await OpenTorrentAsync(pick.Url, batch.Play.File.Id, forceP2p: true, onlyFileIds: ids);
        }

        void StartBatchDownload(StreamPick pick)
        {
            var batch = pick.Batch;
            try
            {
                if (batch.Debrid == null && torrEngine == null) torrEngine = new TorrEngine(tools.TorrServerPath);
                var engine = torrEngine;
                string link = pick.Url, trackers = st.StreamTrackers;
                int cacheMb = st.StreamCacheMb;
                var files = BatchPlan.DownloadList(batch.Episodes).Select(x => new BatchDownloadFile
                {
                    FileName = x.SaveName,
                    SizeBytes = x.File.Size,
                    ResolveUrl = batch.Debrid != null
                        ? DebridBatchLink(batch.Debrid, x.File.Id)
                        : async ct =>
                        {
                            await engine.EnsureRunningAsync(cacheMb, ct).ConfigureAwait(false);
                            var info = await LoadTorrentAsync(engine, link, trackers, ct).ConfigureAwait(false);
                            return engine.GetStreamUrl(info.Hash, x.File.Id, x.File.FileName);
                        },
                }).ToList();
                EnsureDownloadManager().StartBatch(st.EffectiveStreamDownloadDir, batch.FolderName, files, pick.Mode,
                    isP2P: batch.Debrid == null, torrentHash: batch.Torrent?.Hash);
                if (pick.Mode == DownloadMode.DownloadOnly)
                    ShowToast("Downloading " + batch.Episodes.Count + (batch.Episodes.Count == 1 ? " episode" : " episodes, one at a time"));
            }
            catch (Exception ex)
            {
                Log.Note("batch download: " + ex.GetType().Name);
                ShowToast("Could not start download");
            }
        }

        Func<CancellationToken, Task<string>> DebridBatchLink(DebridTorrent torrent, int fileId)
        {
            var file = torrent.VideoFiles.Concat(torrent.SubtitleFiles).FirstOrDefault(f => f.Id == fileId);
            return async ct =>
            {
                if (!torrent.HasOwnLink(file)) throw new IOException("No link for this file");
                var res = await DebridLinkAsync(torrent, file, ct).ConfigureAwait(false);
                if (!res.IsOk || !BatchPlan.IsSafeLink(res.Value)) throw new IOException("No link for this file");
                return res.Value.Trim();
            };
        }
    }
}
