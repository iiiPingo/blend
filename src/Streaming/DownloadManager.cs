using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum DownloadMode
    {
        StreamOnly,
        StreamAndDownload,
        DownloadOnly,
    }

    enum DownloadState
    {
        Downloading,
        Paused,
        Completed,
        Cancelled,
        Failed,
    }

    sealed class DownloadItem
    {
        public string Id;
        public string Title;
        public DownloadMode Mode;
        public bool IsP2P;
        public string Url;
        public string SubfolderName;
        public string TargetFolder;
        public string FinalPath;
        public string PartPath;
        public long BytesDownloaded;
        public long TotalBytes;
        public double Percent;
        public double BytesPerSec;
        public double EtaSeconds = -1;
        public DownloadState State;
        public string ErrorMessage;
        public string TorrentHash;      // a P2P batch: the torrent must stay loaded until it is done
        public int BatchTotal;          // 0 for a single file, else how many episodes the batch holds
        public int BatchIndex;          // the episode being saved, counted from 1
        public bool BatchFinished;      // on a Completed event: that was the last file

        public bool IsBatch => BatchTotal > 0;
        public string BatchProgressText => BatchIndex.ToString(CultureInfo.InvariantCulture) + "/" + BatchTotal.ToString(CultureInfo.InvariantCulture) +
            " · " + ((int)Math.Round(Math.Max(0, Math.Min(100, Percent)))).ToString(CultureInfo.InvariantCulture) + "%";
        public string ModeBadge => Mode == DownloadMode.StreamAndDownload ? "Stream & download" : IsBatch ? "Download folder" : "Download";
        public bool IsPaused => State == DownloadState.Paused;
        public bool IsActive => State == DownloadState.Downloading || State == DownloadState.Paused;

        public DownloadItem Clone() => new DownloadItem
        {
            Id = Id,
            Title = Title,
            Mode = Mode,
            IsP2P = IsP2P,
            Url = Url,
            SubfolderName = SubfolderName,
            TargetFolder = TargetFolder,
            FinalPath = FinalPath,
            PartPath = PartPath,
            BytesDownloaded = BytesDownloaded,
            TotalBytes = TotalBytes,
            Percent = Percent,
            BytesPerSec = BytesPerSec,
            EtaSeconds = EtaSeconds,
            State = State,
            ErrorMessage = ErrorMessage,
            TorrentHash = TorrentHash,
            BatchTotal = BatchTotal,
            BatchIndex = BatchIndex,
            BatchFinished = BatchFinished,
        };
    }

    // one file of a batch (season pack). Its link is only asked for when its turn comes: debrid links expire,
    // and a torrent may need loading again.
    sealed class BatchDownloadFile
    {
        public string FileName;
        public long SizeBytes;
        public Func<CancellationToken, Task<string>> ResolveUrl;
    }

    // Multi-transfer background download engine supporting both direct HTTPS (Debrid) and local P2P (TorrEngine) streams.
    // Writes safely to <target>.part, supports HTTP Range pause/resume, deletes .part on cancel, and atomically renames on 100%.
    // Privacy: never logs file titles, URLs, or local paths.
    sealed class DownloadManager : IDisposable
    {
        const int BufferSize = 64 * 1024;
        const int ProgressIntervalMs = 250;

        static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        sealed class Entry
        {
            public readonly DownloadItem Item;
            public CancellationTokenSource Cts;
            public Task RunTask;
            public volatile bool PauseRequested;
            public volatile bool CancelRequested;
            public int RunSeq;
            public List<BatchDownloadFile> Files;     // a batch: saved one at a time, in this order
            public int FileIndex;

            public Entry(DownloadItem item) { Item = item; }
        }

        readonly HttpClient http;
        readonly object gate = new object();
        readonly List<Entry> entries = new List<Entry>();
        readonly Dictionary<string, Entry> byId = new Dictionary<string, Entry>(StringComparer.Ordinal);
        bool disposed;

        public event Action Changed;
        public event Action<DownloadItem> Completed;

        public DownloadManager(HttpMessageHandler handler = null)
        {
            try { if (ServicePointManager.DefaultConnectionLimit < 12) ServicePointManager.DefaultConnectionLimit = 12; } catch { }
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            http = handler != null
                ? new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan }
                : new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            try { http.DefaultRequestHeaders.UserAgent.ParseAdd(StreamDownloader.UserAgent); } catch { }
        }

        // ---------------------------------------------------------------- Pure testable helpers
        public static string SanitizeFolderName(string name)
        {
            string raw = (name ?? "").Trim();
            if (raw.Length == 0) return "";
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            foreach (char c in Path.GetInvalidPathChars()) invalid.Add(c);

            var sb = new StringBuilder(raw.Length);
            bool prevSpace = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c < 32 || invalid.Contains(c) || c == '/' || c == '\\' || c == ':')
                {
                    if (!prevSpace && sb.Length > 0) { sb.Append(' '); prevSpace = true; }
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0) { sb.Append(' '); prevSpace = true; }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }
            string cleaned = sb.ToString().Trim(' ', '.');
            if (cleaned.Length == 0) return "";
            if (ReservedNames.Contains(cleaned)) cleaned += "_";
            if (cleaned.Length > 100) cleaned = cleaned.Substring(0, 100).TrimEnd(' ', '.');
            return cleaned;
        }

        public static string ResolveTargetDirectory(string rootDir, string subfolderName)
        {
            if (string.IsNullOrWhiteSpace(rootDir))
                throw new ArgumentException("Download folder is required", nameof(rootDir));
            string cleanSub = SanitizeFolderName(subfolderName);
            return string.IsNullOrEmpty(cleanSub) ? rootDir.Trim() : Path.Combine(rootDir.Trim(), cleanSub);
        }

        public static string PartPathFor(string finalPath) => (finalPath ?? "") + ".part";

        public static string FormatEta(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return "";
            int totalSec = (int)Math.Ceiling(seconds);
            if (totalSec < 60) return Math.Max(1, totalSec).ToString(CultureInfo.InvariantCulture) + "s left";
            int mins = totalSec / 60;
            if (mins < 60) return mins.ToString(CultureInfo.InvariantCulture) + "m left";
            int hrs = mins / 60;
            int remMins = mins % 60;
            return remMins > 0
                ? hrs.ToString(CultureInfo.InvariantCulture) + "h " + remMins.ToString(CultureInfo.InvariantCulture) + "m left"
                : hrs.ToString(CultureInfo.InvariantCulture) + "h left";
        }

        public static string FormatSpeedEta(double bytesPerSec, double etaSeconds, bool paused)
        {
            if (paused) return "Paused";
            string spd = bytesPerSec > 0 ? TorrEngine.FormatSpeed(bytesPerSec) : "";
            string eta = FormatEta(etaSeconds);
            if (spd.Length > 0 && eta.Length > 0) return spd + " · " + eta;
            if (spd.Length > 0) return spd;
            if (eta.Length > 0) return eta;
            return "Starting...";
        }

        // ---------------------------------------------------------------- State queries
        public int ActiveCount
        {
            get
            {
                lock (gate)
                {
                    int n = 0;
                    for (int i = 0; i < entries.Count; i++)
                        if (entries[i].Item.IsActive) n++;
                    return n;
                }
            }
        }

        public int DownloadingCount
        {
            get
            {
                lock (gate)
                {
                    int n = 0;
                    for (int i = 0; i < entries.Count; i++)
                        if (entries[i].Item.State == DownloadState.Downloading) n++;
                    return n;
                }
            }
        }

        public List<DownloadItem> GetActiveItems()
        {
            lock (gate)
            {
                var list = new List<DownloadItem>(entries.Count);
                for (int i = 0; i < entries.Count; i++)
                {
                    var st = entries[i].Item.State;
                    if (st == DownloadState.Downloading || st == DownloadState.Paused || st == DownloadState.Failed)
                        list.Add(entries[i].Item.Clone());
                }
                return list;
            }
        }

        public DownloadItem GetItem(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (gate)
                return byId.TryGetValue(id, out var e) ? e.Item.Clone() : null;
        }

        public (int ActiveCount, int DownloadingCount, double Percent, double BytesPerSec, double EtaSeconds, string PrimaryTitle) GetAggregateSummary()
        {
            lock (gate)
            {
                int active = 0, downloading = 0;
                double pctSum = 0;
                double speedSum = 0;
                long remBytes = 0;
                bool hasUnknownSize = false;
                string firstTitle = null;

                for (int i = 0; i < entries.Count; i++)
                {
                    var it = entries[i].Item;
                    if (!it.IsActive) continue;
                    active++;
                    if (firstTitle == null) firstTitle = it.Title;
                    pctSum += Math.Max(0, Math.Min(100, it.Percent));
                    if (it.State == DownloadState.Downloading)
                    {
                        downloading++;
                        if (it.BytesPerSec > 0) speedSum += it.BytesPerSec;
                        if (it.TotalBytes > 0) remBytes += Math.Max(0, it.TotalBytes - it.BytesDownloaded);
                        else hasUnknownSize = true;
                    }
                }

                if (active == 0) return (0, 0, 0, 0, -1, null);
                double avgPct = pctSum / active;
                double eta = (!hasUnknownSize && speedSum > 1024 && remBytes > 0) ? (remBytes / speedSum) : -1;
                string title = active > 1
                    ? (firstTitle ?? "Download") + " (+" + (active - 1).ToString(CultureInfo.InvariantCulture) + " more)"
                    : (firstTitle ?? "Download");
                return (active, downloading, avgPct, speedSum, eta, title);
            }
        }

        // the top bar's "3/12 · 42%" while a batch is going, else null
        public string GetBatchPillText()
        {
            lock (gate)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var it = entries[i].Item;
                    if (it.IsActive && it.IsBatch) return it.BatchProgressText;
                }
                return null;
            }
        }

        // a P2P download still reads from this torrent, so it must not be dropped
        public bool UsesTorrent(string hash)
        {
            if (string.IsNullOrWhiteSpace(hash)) return false;
            lock (gate)
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    var it = entries[i].Item;
                    if (!it.IsP2P) continue;
                    if (string.Equals(it.TorrentHash, hash, StringComparison.OrdinalIgnoreCase)) return true;
                    if (it.Url != null && it.Url.IndexOf("link=" + hash, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                return false;
            }
        }

        // ---------------------------------------------------------------- Commands
        // A season pack: one row in the list, one file transferring at a time, each finished file left in
        // <root>\<folder> ready to play. Anything that is not a video or a subtitle file is dropped.
        public DownloadItem StartBatch(string rootFolder, string folderName, IEnumerable<BatchDownloadFile> files,
            DownloadMode mode = DownloadMode.DownloadOnly, bool isP2P = false, string torrentHash = null)
        {
            if (disposed) throw new ObjectDisposedException(nameof(DownloadManager));
            if (string.IsNullOrWhiteSpace(rootFolder)) throw new ArgumentException("Download folder is required", nameof(rootFolder));
            var list = (files ?? Enumerable.Empty<BatchDownloadFile>())
                .Where(f => f != null && f.ResolveUrl != null && BatchPlan.IsAllowed(f.FileName)).ToList();
            int videos = list.Count(f => BatchPlan.IsVideo(f.FileName));
            if (videos == 0) throw new ArgumentException("No video files to download", nameof(files));

            string sub = BatchPlan.SafeFolder(folderName);
            string targetDir = ResolveTargetDirectory(rootFolder, sub);
            Directory.CreateDirectory(targetDir);

            var item = new DownloadItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = sub,
                Mode = mode == DownloadMode.StreamAndDownload ? DownloadMode.StreamAndDownload : DownloadMode.DownloadOnly,
                IsP2P = isP2P,
                SubfolderName = sub,
                TargetFolder = targetDir,
                TorrentHash = torrentHash,
                BatchTotal = videos,
                State = DownloadState.Downloading,
                EtaSeconds = -1,
            };

            var entry = new Entry(item) { Files = list };
            PointAtFile(entry);
            return Begin(entry);
        }

        // aim the batch's row at the file whose turn it is
        static void PointAtFile(Entry entry)
        {
            var file = entry.Files[entry.FileIndex];
            var it = entry.Item;
            // the shared sanitiser only knows video extensions, so the name is cleaned as a video and gets its own back
            string ext = BatchPlan.Extension(file.FileName).ToLowerInvariant();
            string cleaned = StreamDownloader.SanitizeFileName(file.FileName.Substring(0, file.FileName.Length - ext.Length) + ".mkv", ".mkv");
            it.FinalPath = UnusedPath(it.TargetFolder, cleaned.Substring(0, cleaned.Length - BatchPlan.Extension(cleaned).Length), ext);
            it.PartPath = PartPathFor(it.FinalPath);
            it.Url = null;
            it.BytesDownloaded = 0;
            it.TotalBytes = Math.Max(0, file.SizeBytes);
            it.Percent = 0;
            it.BytesPerSec = 0;
            it.EtaSeconds = -1;
            int before = entry.Files.Take(entry.FileIndex).Count(f => BatchPlan.IsVideo(f.FileName));
            it.BatchIndex = Math.Min(it.BatchTotal, before + 1);
        }

        // "name.ext", or "name (2).ext" when that is taken
        static string UnusedPath(string folder, string stem, string ext)
        {
            string path = Path.Combine(folder, stem + ext);
            for (int i = 2; File.Exists(path) || File.Exists(PartPathFor(path)); i++)
                path = Path.Combine(folder, stem + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + ext);
            return path;
        }

        DownloadItem Begin(Entry entry)
        {
            var cts = new CancellationTokenSource();
            int seq;
            DownloadItem snapshot;
            lock (gate)
            {
                entry.Cts = cts;
                seq = ++entry.RunSeq;
                entries.Add(entry);
                byId[entry.Item.Id] = entry;
                snapshot = entry.Item.Clone();
            }

            EmitChanged();
            var task = RunEntryAsync(entry, isResume: false, cts, seq);
            lock (gate) { if (entry.RunSeq == seq) entry.RunTask = task; }
            return snapshot;
        }

        public DownloadItem StartDownload(string url, string rootFolder, string suggestedFileName,
            DownloadMode mode = DownloadMode.DownloadOnly, long knownTotalBytes = 0,
            string displayTitle = null, string subfolderName = null, bool isP2P = false)
        {
            if (disposed) throw new ObjectDisposedException(nameof(DownloadManager));
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("Download URL is required", nameof(url));
            if (string.IsNullOrWhiteSpace(rootFolder)) throw new ArgumentException("Download folder is required", nameof(rootFolder));

            string targetDir = ResolveTargetDirectory(rootFolder, subfolderName);
            Directory.CreateDirectory(targetDir);

            // the name's own extension, else the link's, else .mkv
            string inferredExt = StreamDownloader.InferExtension(
                !string.IsNullOrWhiteSpace(suggestedFileName) ? suggestedFileName : url, null,
                StreamDownloader.InferExtension(url, null, ".mkv"));
            string safeName = StreamDownloader.SanitizeFileName(
                !string.IsNullOrWhiteSpace(suggestedFileName) ? suggestedFileName : displayTitle, inferredExt);
            string finalPath = StreamDownloader.ResolveUniquePath(targetDir, safeName);
            string partPath = PartPathFor(finalPath);

            var item = new DownloadItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = !string.IsNullOrWhiteSpace(displayTitle) ? displayTitle.Trim() : Path.GetFileNameWithoutExtension(safeName),
                Mode = mode == DownloadMode.StreamAndDownload ? DownloadMode.StreamAndDownload : DownloadMode.DownloadOnly,
                IsP2P = isP2P,
                Url = url.Trim(),
                SubfolderName = SanitizeFolderName(subfolderName),
                TargetFolder = targetDir,
                FinalPath = finalPath,
                PartPath = partPath,
                TotalBytes = Math.Max(0, knownTotalBytes),
                State = DownloadState.Downloading,
                EtaSeconds = -1,
            };

            return Begin(new Entry(item));
        }

        public bool Pause(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            CancellationTokenSource toCancel = null;
            lock (gate)
            {
                if (!byId.TryGetValue(id, out var entry) || entry.Item.State != DownloadState.Downloading)
                    return false;
                entry.PauseRequested = true;
                entry.CancelRequested = false;
                toCancel = entry.Cts;
                entry.Cts = null;
                entry.Item.State = DownloadState.Paused;
                entry.Item.BytesPerSec = 0;
                entry.Item.EtaSeconds = -1;
            }
            if (toCancel != null)
            {
                try { toCancel.Cancel(); } catch { }
                try { toCancel.Dispose(); } catch { }
            }
            EmitChanged();
            return true;
        }

        public bool Resume(string id)
        {
            if (disposed || string.IsNullOrEmpty(id)) return false;
            Entry entry;
            CancellationTokenSource cts;
            int seq;
            lock (gate)
            {
                if (!byId.TryGetValue(id, out entry)) return false;
                if (entry.Item.State != DownloadState.Paused && entry.Item.State != DownloadState.Failed)
                    return false;
                entry.PauseRequested = false;
                entry.CancelRequested = false;
                entry.Item.State = DownloadState.Downloading;
                entry.Item.ErrorMessage = null;
                entry.Item.BytesPerSec = 0;
                entry.Item.EtaSeconds = -1;
                cts = new CancellationTokenSource();
                entry.Cts = cts;
                seq = ++entry.RunSeq;
            }
            EmitChanged();
            var task = RunEntryAsync(entry, isResume: true, cts, seq);
            lock (gate) { if (entry.RunSeq == seq) entry.RunTask = task; }
            return true;
        }

        public bool Cancel(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            CancellationTokenSource toCancel = null;
            string partPath = null;
            Task running = null;
            lock (gate)
            {
                if (!byId.TryGetValue(id, out var entry)) return false;
                entry.CancelRequested = true;
                entry.PauseRequested = false;
                toCancel = entry.Cts;
                entry.Cts = null;
                running = entry.RunTask;
                partPath = entry.Item.PartPath;
                entry.Item.State = DownloadState.Cancelled;
                entry.Item.BytesPerSec = 0;
                entry.Item.EtaSeconds = -1;
                entries.Remove(entry);
            }
            if (toCancel != null)
            {
                try { toCancel.Cancel(); } catch { }
                try { toCancel.Dispose(); } catch { }
            }
            if (!string.IsNullOrEmpty(partPath) && (running == null || running.IsCompleted))
                CleanupPartFile(partPath);
            EmitChanged();
            return true;
        }

        public Task WaitForItemAsync(string id)
        {
            lock (gate)
            {
                if (byId.TryGetValue(id, out var entry) && entry.RunTask != null)
                    return entry.RunTask;
            }
            return Task.CompletedTask;
        }

        // ---------------------------------------------------------------- Transfer worker
        // a single download is one file; a batch carries on to the next file until none are left
        async Task RunEntryAsync(Entry entry, bool isResume, CancellationTokenSource myCts, int mySeq)
        {
            while (await TransferFileAsync(entry, isResume, myCts, mySeq).ConfigureAwait(false))
                isResume = false;
        }

        // true: the batch moved on and there is another file to transfer
        async Task<bool> TransferFileAsync(Entry entry, bool isResume, CancellationTokenSource myCts, int mySeq)
        {
            var ct = myCts.Token;
            string partPath = entry.Item.PartPath;
            string finalPath = entry.Item.FinalPath;

            try
            {
                Directory.CreateDirectory(entry.Item.TargetFolder);
                string url = entry.Item.Url;
                if (entry.Files != null)
                {
                    ct.ThrowIfCancellationRequested();
                    url = await entry.Files[entry.FileIndex].ResolveUrl(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(url)) throw new IOException("No link for this file");
                    lock (gate)
                    {
                        if (entry.RunSeq != mySeq) return false;
                        entry.Item.Url = url;
                    }
                }

                long resumeOffset = 0;
                if (isResume && !string.IsNullOrEmpty(partPath) && File.Exists(partPath))
                {
                    try { resumeOffset = new FileInfo(partPath).Length; } catch { resumeOffset = 0; }
                }

                HttpResponseMessage resp = await SendRangeRequestAsync(url, resumeOffset, ct).ConfigureAwait(false);
                // If server rejected Range (416), restart cleanly from byte 0
                if (resumeOffset > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    resp.Dispose();
                    resumeOffset = 0;
                    resp = await SendRangeRequestAsync(url, 0, ct).ConfigureAwait(false);
                }

                using (resp)
                {
                    resp.EnsureSuccessStatusCode();
                    ct.ThrowIfCancellationRequested();

                    bool appending = resumeOffset > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                    long downloaded = appending ? resumeOffset : 0;
                    long total;
                    if (appending)
                    {
                        total = resp.Content.Headers.ContentRange?.Length
                            ?? (resp.Content.Headers.ContentLength.HasValue ? resumeOffset + resp.Content.Headers.ContentLength.Value : entry.Item.TotalBytes);
                    }
                    else
                    {
                        long cl = resp.Content.Headers.ContentLength ?? 0;
                        total = cl > 0 ? cl : entry.Item.TotalBytes;
                    }

                    lock (gate)
                    {
                        if (entry.RunSeq != mySeq) return false;
                        entry.Item.BytesDownloaded = downloaded;
                        entry.Item.TotalBytes = total;
                        entry.Item.Percent = StreamDownloader.ComputePercent(downloaded, total);
                    }
                    EmitChanged();

                    byte[] buffer = new byte[BufferSize];
                    long windowBytes = 0;
                    double smoothedSpeed = 0;
                    var sw = Stopwatch.StartNew();
                    long lastTickMs = 0;

                    using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var fs = new FileStream(partPath, appending ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
                    using (ct.Register(() => { try { netStream.Dispose(); } catch { } }))
                    {
                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();
                            int read = await netStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                            if (read <= 0) break;

                            await fs.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                            downloaded += read;
                            windowBytes += read;

                            long nowMs = sw.ElapsedMilliseconds;
                            long dt = nowMs - lastTickMs;
                            if (dt >= ProgressIntervalMs)
                            {
                                double inst = windowBytes * 1000.0 / Math.Max(1, dt);
                                smoothedSpeed = smoothedSpeed <= 0 ? inst : (smoothedSpeed * 0.7 + inst * 0.3);
                                windowBytes = 0;
                                lastTickMs = nowMs;

                                double eta = (total > 0 && smoothedSpeed > 512 && downloaded < total)
                                    ? (total - downloaded) / smoothedSpeed
                                    : -1;

                                lock (gate)
                                {
                                    if (entry.RunSeq != mySeq) break;
                                    entry.Item.BytesDownloaded = downloaded;
                                    entry.Item.Percent = StreamDownloader.ComputePercent(downloaded, total);
                                    entry.Item.BytesPerSec = smoothedSpeed;
                                    entry.Item.EtaSeconds = eta;
                                }
                                EmitChanged();
                            }
                        }

                        ct.ThrowIfCancellationRequested();
                        await fs.FlushAsync(ct).ConfigureAwait(false);
                    }

                    ct.ThrowIfCancellationRequested();

                    if (downloaded <= 0)
                        throw new IOException("Empty download stream");
                    if (total > 0 && downloaded < total)
                        throw new IOException("Incomplete download stream");

                    // Verify non-empty .part file before atomic rename
                    if (!File.Exists(partPath) || new FileInfo(partPath).Length <= 0)
                        throw new IOException("Missing partial file");

                    string dest = finalPath;
                    if (File.Exists(dest))
                        dest = entry.Files != null
                            ? UnusedPath(entry.Item.TargetFolder, Path.GetFileNameWithoutExtension(finalPath), Path.GetExtension(finalPath))
                            : StreamDownloader.ResolveUniquePath(entry.Item.TargetFolder, Path.GetFileName(finalPath));
                    File.Move(partPath, dest);

                    DownloadItem completedSnap = null;
                    bool next;
                    lock (gate)
                    {
                        if (entry.RunSeq != mySeq) return false;
                        entry.Item.BytesDownloaded = downloaded;
                        if (entry.Item.TotalBytes <= 0) entry.Item.TotalBytes = downloaded;
                        entry.Item.Percent = 100;
                        entry.Item.BytesPerSec = 0;
                        entry.Item.EtaSeconds = 0;
                        entry.Item.FinalPath = dest;
                        completedSnap = entry.Item.Clone();
                        completedSnap.State = DownloadState.Completed;
                        next = MoveOnLocked(entry, completedSnap);
                    }
                    // a batch announces each finished episode; its subtitle files arrive quietly
                    if (entry.Files == null || completedSnap.BatchFinished || BatchPlan.IsVideo(dest))
                        try { Completed?.Invoke(completedSnap); } catch { }
                    EmitChanged();
                    return next;
                }
            }
            catch (Exception ex)
            {
                // a newer run (resumed after a pause) owns the row and its .part file now
                lock (gate) { if (entry.RunSeq != mySeq) return false; }
                bool isPause = entry.PauseRequested;
                bool isCancel = entry.CancelRequested || myCts.IsCancellationRequested;

                if (isPause)
                {
                    // Keep .part file intact so Resume can continue via Range
                    long partLen = 0;
                    try { if (File.Exists(partPath)) partLen = new FileInfo(partPath).Length; } catch { }
                    lock (gate)
                    {
                        if (entry.RunSeq == mySeq)
                        {
                            if (partLen > 0)
                            {
                                entry.Item.BytesDownloaded = partLen;
                                entry.Item.Percent = StreamDownloader.ComputePercent(partLen, entry.Item.TotalBytes);
                            }
                            entry.Item.State = DownloadState.Paused;
                            entry.Item.BytesPerSec = 0;
                            entry.Item.EtaSeconds = -1;
                        }
                    }
                    EmitChanged();
                    return false;
                }

                if (isCancel)
                {
                    CleanupPartFile(partPath);
                    lock (gate)
                    {
                        if (entry.RunSeq == mySeq)
                        {
                            entry.Item.State = DownloadState.Cancelled;
                            entry.Item.BytesPerSec = 0;
                            entry.Item.EtaSeconds = -1;
                            entries.Remove(entry);
                        }
                    }
                    EmitChanged();
                    return false;
                }

                // Privacy: never log file titles, URLs, or local paths
                Log.Note("download transfer failed: " + ex.GetType().Name);

                // a subtitle file that will not come must not hold the episodes up
                if (entry.Files != null && BatchPlan.IsSubtitle(entry.Files[entry.FileIndex].FileName) && entry.FileIndex + 1 < entry.Files.Count)
                {
                    CleanupPartFile(partPath);
                    bool next;
                    lock (gate) next = entry.RunSeq == mySeq && MoveOnLocked(entry, null);
                    EmitChanged();
                    return next;
                }

                lock (gate)
                {
                    if (entry.RunSeq == mySeq)
                    {
                        entry.Item.State = DownloadState.Failed;
                        entry.Item.BytesPerSec = 0;
                        entry.Item.EtaSeconds = -1;
                        entry.Item.ErrorMessage = "Transfer interrupted";
                    }
                }
                EmitChanged();
                return false;
            }
        }

        // after a file is done (or skipped): aim at the next one, or take the row off the list. True when there is more to do now.
        bool MoveOnLocked(Entry entry, DownloadItem done)
        {
            if (entry.CancelRequested) return false;
            if (entry.Files != null && entry.FileIndex + 1 < entry.Files.Count)
            {
                entry.FileIndex++;
                PointAtFile(entry);
                return !entry.PauseRequested;      // paused between two files: Resume starts the next one
            }
            if (done != null) done.BatchFinished = true;
            entry.Item.State = DownloadState.Completed;
            entries.Remove(entry);
            return false;
        }

        Task<HttpResponseMessage> SendRangeRequestAsync(string url, long resumeOffset, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (resumeOffset > 0)
                req.Headers.Range = new RangeHeaderValue(resumeOffset, null);
            return http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }

        static void CleanupPartFile(string partPath)
        {
            if (string.IsNullOrWhiteSpace(partPath)) return;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (File.Exists(partPath)) File.Delete(partPath);
                    return;
                }
                catch
                {
                    if (attempt < 3) Thread.Sleep(40);
                }
            }
        }

        void EmitChanged()
        {
            try { Changed?.Invoke(); } catch { }
        }

        public void CancelAllAndWait(int timeoutMs = 1500)
        {
            List<Entry> snapshot;
            var tasks = new List<Task>();
            var parts = new List<string>();
            lock (gate)
            {
                snapshot = entries.ToList();
                entries.Clear();
                foreach (var e in snapshot)
                {
                    e.CancelRequested = true;
                    e.PauseRequested = false;
                    var c = e.Cts;
                    e.Cts = null;
                    if (c != null) { try { c.Cancel(); } catch { } try { c.Dispose(); } catch { } }
                    if (e.RunTask != null && !e.RunTask.IsCompleted) tasks.Add(e.RunTask);
                    if (!string.IsNullOrEmpty(e.Item.PartPath)) parts.Add(e.Item.PartPath);
                    e.Item.State = DownloadState.Cancelled;
                    e.Item.BytesPerSec = 0;
                    e.Item.EtaSeconds = -1;
                }
            }
            if (tasks.Count > 0 && timeoutMs > 0)
            {
                try { Task.WaitAll(tasks.ToArray(), timeoutMs); } catch { }
            }
            foreach (var p in parts) CleanupPartFile(p);
            EmitChanged();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CancelAllAndWait(1500);
            try { http.Dispose(); } catch { }
        }
    }
}
