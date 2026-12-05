using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum StreamDownloadStatus
    {
        Idle,
        Downloading,
        Completed,
        Failed,
        Cancelled,
    }

    sealed class StreamDownloadProgress
    {
        public StreamDownloadStatus Status;
        public long BytesDownloaded;
        public long TotalBytes;
        public double Percent;
        public double BytesPerSec;
        public string SavedFilePath;
        public string ErrorMessage;
    }

    // Sequential background downloader that runs in parallel alongside libmpv playback.
    // Downloads byte 0..100% from the active HTTP stream URL (local TorrServer or direct Debrid HTTP)
    // into <folder>\<name>.part, reports throttled progress (~4 Hz), and atomically renames on 100%.
    sealed class StreamDownloader : IDisposable
    {
        public const string UserAgent = "Blend/1.3 (Windows NT 10.0; Win64; x64)";
        const int BufferSize = 64 * 1024;
        const int ProgressIntervalMs = 250;

        static readonly HashSet<string> VideoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mkv", ".mp4", ".webm", ".mov", ".avi", ".ts", ".m2ts", ".m4v", ".flv", ".wmv", ".mpg", ".mpeg", ".ogv",
        };

        static readonly HashSet<string> ReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        readonly HttpClient http;
        readonly bool ownsHttp;
        readonly object gate = new object();
        CancellationTokenSource cts;
        Task runTask;
        int runSeq;
        bool disposed;

        public StreamDownloadStatus Status { get; private set; } = StreamDownloadStatus.Idle;
        public bool IsActive { get { lock (gate) return Status == StreamDownloadStatus.Downloading && cts != null && !cts.IsCancellationRequested; } }
        public bool IsCompleted => Status == StreamDownloadStatus.Completed;
        public long BytesDownloaded { get; private set; }
        public long TotalBytes { get; private set; }
        public double Percent { get; private set; }
        public double BytesPerSec { get; private set; }
        public string SavedFilePath { get; private set; }
        public string PartFilePath { get; private set; }
        public string ErrorMessage { get; private set; }

        public event Action<StreamDownloadProgress> ProgressChanged;

        public StreamDownloader(HttpMessageHandler handler = null)
        {
            if (handler != null)
            {
                http = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            }
            else
            {
                http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            }
            ownsHttp = true;
            try { http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent); } catch { }
        }

        // ---------------------------------------------------------------- pure testable helpers
        public static string NormalizeExtension(string ext, string defaultExt = ".mkv")
        {
            string fallback = string.IsNullOrWhiteSpace(defaultExt) ? ".mkv" : defaultExt.Trim();
            if (!fallback.StartsWith(".", StringComparison.Ordinal)) fallback = "." + fallback;
            if (!VideoExtensions.Contains(fallback)) fallback = ".mkv";

            if (string.IsNullOrWhiteSpace(ext)) return fallback;
            string clean = ext.Trim();
            if (!clean.StartsWith(".", StringComparison.Ordinal)) clean = "." + clean;
            return VideoExtensions.Contains(clean) ? clean.ToLowerInvariant() : fallback;
        }

        public static string InferExtension(string urlOrName, string contentType = null, string fallbackExt = ".mkv")
        {
            if (!string.IsNullOrWhiteSpace(urlOrName))
            {
                string raw = urlOrName.Trim();
                int q = raw.IndexOfAny(new[] { '?', '#' });
                if (q >= 0) raw = raw.Substring(0, q);
                try { raw = Uri.UnescapeDataString(raw); } catch { }
                int slash = raw.LastIndexOfAny(new[] { '/', '\\' });
                string leaf = slash >= 0 ? raw.Substring(slash + 1) : raw;
                string ext = Path.GetExtension(leaf);
                if (!string.IsNullOrWhiteSpace(ext) && VideoExtensions.Contains(ext))
                    return ext.ToLowerInvariant();
            }

            if (!string.IsNullOrWhiteSpace(contentType))
            {
                string ct = contentType.Trim().ToLowerInvariant();
                if (ct.Contains("matroska") || ct.Contains("mkv")) return ".mkv";
                if (ct.Contains("mp4")) return ".mp4";
                if (ct.Contains("webm")) return ".webm";
                if (ct.Contains("quicktime")) return ".mov";
                if (ct.Contains("x-msvideo") || ct.Contains("avi")) return ".avi";
                if (ct.Contains("mp2t")) return ".ts";
            }

            return NormalizeExtension(fallbackExt);
        }

        public static string SanitizeFileName(string name, string fallbackExt = ".mkv")
        {
            string safeFallback = NormalizeExtension(fallbackExt);
            string raw = (name ?? "").Trim();

            // Strip directory prefixes if a relative path was passed
            int slash = raw.LastIndexOfAny(new[] { '/', '\\' });
            if (slash >= 0) raw = raw.Substring(slash + 1);

            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars());
            var sb = new StringBuilder(raw.Length);
            bool prevSpace = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c < 32 || invalid.Contains(c) || c == '/' || c == '\\' || c == ':')
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }

            string cleaned = sb.ToString().Trim(' ', '.');

            string ext = "";
            int dot = cleaned.LastIndexOf('.');
            if (dot > 0 && dot < cleaned.Length - 1)
            {
                string candExt = cleaned.Substring(dot);
                if (VideoExtensions.Contains(candExt))
                {
                    ext = candExt.ToLowerInvariant();
                    cleaned = cleaned.Substring(0, dot).Trim(' ', '.');
                }
            }
            if (string.IsNullOrEmpty(ext)) ext = safeFallback;

            if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "Blend Stream";
            if (ReservedDeviceNames.Contains(cleaned)) cleaned = cleaned + "_";

            const int MaxStemLen = 175;
            if (cleaned.Length > MaxStemLen)
                cleaned = cleaned.Substring(0, MaxStemLen).TrimEnd(' ', '.');
            if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "Blend Stream";

            return cleaned + ext;
        }

        public static string ResolveUniquePath(string folder, string fileName)
        {
            if (string.IsNullOrWhiteSpace(folder))
                throw new ArgumentException("Download folder is required", nameof(folder));

            string safeName = SanitizeFileName(fileName);
            string basePath = Path.Combine(folder, safeName);
            if (!File.Exists(basePath) && !File.Exists(basePath + ".part"))
                return basePath;

            string stem = Path.GetFileNameWithoutExtension(safeName);
            string ext = Path.GetExtension(safeName);
            for (int i = 2; i < 10000; i++)
            {
                string candidate = Path.Combine(folder, stem + " (" + i.ToString(CultureInfo.InvariantCulture) + ")" + ext);
                if (!File.Exists(candidate) && !File.Exists(candidate + ".part"))
                    return candidate;
            }
            return Path.Combine(folder, stem + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ")" + ext);
        }

        public static double ComputePercent(long downloaded, long total)
        {
            if (total <= 0 || downloaded <= 0) return 0;
            if (downloaded >= total) return 100;
            return Math.Max(0, Math.Min(100, downloaded * 100.0 / total));
        }

        public static string FormatSpeed(double bytesPerSec) => TorrEngine.FormatSpeed(bytesPerSec);

        public static string FormatPillText(double percent, double bytesPerSec)
        {
            int pct = (int)Math.Round(Math.Max(0, Math.Min(100, percent)));
            if (bytesPerSec > 0 && !double.IsNaN(bytesPerSec) && !double.IsInfinity(bytesPerSec))
                return pct.ToString(CultureInfo.InvariantCulture) + "% · " + FormatSpeed(bytesPerSec);
            return pct.ToString(CultureInfo.InvariantCulture) + "%";
        }

        // ---------------------------------------------------------------- download engine
        public Task<string> StartAsync(string url, string downloadFolder, string suggestedFileName,
            long knownTotalBytes = 0, CancellationToken externalCt = default)
        {
            if (disposed) throw new ObjectDisposedException(nameof(StreamDownloader));
            if (string.IsNullOrWhiteSpace(url)) throw new ArgumentException("Stream URL is required", nameof(url));
            if (string.IsNullOrWhiteSpace(downloadFolder)) throw new ArgumentException("Download folder is required", nameof(downloadFolder));

            Cancel();

            var linked = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            int mySeq;
            lock (gate)
            {
                mySeq = ++runSeq;
                cts = linked;
                Status = StreamDownloadStatus.Downloading;
                BytesDownloaded = 0;
                TotalBytes = Math.Max(0, knownTotalBytes);
                Percent = 0;
                BytesPerSec = 0;
                SavedFilePath = null;
                PartFilePath = null;
                ErrorMessage = null;
            }

            EmitProgress();
            var task = RunDownloadAsync(url.Trim(), downloadFolder.Trim(), suggestedFileName, Math.Max(0, knownTotalBytes), linked, mySeq);
            lock (gate) { if (runSeq == mySeq) runTask = task; }
            return task;
        }

        async Task<string> RunDownloadAsync(string url, string downloadFolder, string suggestedFileName,
            long knownTotalBytes, CancellationTokenSource myCts, int mySeq)
        {
            var ct = myCts.Token;
            string partPath = null;
            string finalPath = null;

            try
            {
                Directory.CreateDirectory(downloadFolder);

                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    ct.ThrowIfCancellationRequested();

                    long contentLen = resp.Content.Headers.ContentLength ?? 0;
                    long total = contentLen > 0 ? contentLen : knownTotalBytes;

                    string contentType = resp.Content.Headers.ContentType?.MediaType;
                    string cdFileName = resp.Content.Headers.ContentDisposition?.FileNameStar
                        ?? resp.Content.Headers.ContentDisposition?.FileName?.Trim('"');
                    string inferredExt = InferExtension(
                        !string.IsNullOrWhiteSpace(cdFileName) ? cdFileName : url,
                        contentType,
                        ".mkv");

                    string targetName = SanitizeFileName(
                        !string.IsNullOrWhiteSpace(suggestedFileName) ? suggestedFileName : cdFileName,
                        inferredExt);
                    finalPath = ResolveUniquePath(downloadFolder, targetName);
                    partPath = finalPath + ".part";

                    lock (gate)
                    {
                        if (runSeq != mySeq) { ct.ThrowIfCancellationRequested(); return null; }
                        TotalBytes = total;
                        PartFilePath = partPath;
                    }
                    EmitProgress();

                    byte[] buffer = new byte[BufferSize];
                    long downloaded = 0;
                    long windowBytes = 0;
                    double smoothedSpeed = 0;
                    var sw = Stopwatch.StartNew();
                    long lastTickMs = 0;

                    using (var netStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var fs = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true))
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

                                lock (gate)
                                {
                                    if (runSeq != mySeq) break;
                                    BytesDownloaded = downloaded;
                                    Percent = ComputePercent(downloaded, total);
                                    BytesPerSec = smoothedSpeed;
                                }
                                EmitProgress();
                            }
                        }

                        ct.ThrowIfCancellationRequested();
                        await fs.FlushAsync(ct).ConfigureAwait(false);
                    }

                    ct.ThrowIfCancellationRequested();

                    if (total > 0 && downloaded < total)
                        throw new IOException("Stream ended before download finished (" + downloaded + " of " + total + " bytes).");

                    // Atomic rename from .part to final file path (avoid race collision cleanly)
                    string dest = finalPath;
                    if (File.Exists(dest))
                        dest = ResolveUniquePath(downloadFolder, Path.GetFileName(finalPath));
                    File.Move(partPath, dest);
                    partPath = null;

                    lock (gate)
                    {
                        if (runSeq != mySeq) return dest;
                        BytesDownloaded = downloaded;
                        if (TotalBytes <= 0) TotalBytes = downloaded;
                        Percent = 100;
                        BytesPerSec = 0;
                        SavedFilePath = dest;
                        PartFilePath = null;
                        Status = StreamDownloadStatus.Completed;
                    }
                    EmitProgress();
                    return dest;
                }
            }
            catch (OperationCanceledException)
            {
                CleanupPartFile(partPath);
                bool emit = false;
                lock (gate)
                {
                    if (runSeq == mySeq)
                    {
                        Status = StreamDownloadStatus.Cancelled;
                        BytesPerSec = 0;
                        PartFilePath = null;
                        emit = true;
                    }
                }
                if (emit) EmitProgress();
                return null;
            }
            catch (ObjectDisposedException) when (myCts.IsCancellationRequested)
            {
                CleanupPartFile(partPath);
                bool emit = false;
                lock (gate)
                {
                    if (runSeq == mySeq)
                    {
                        Status = StreamDownloadStatus.Cancelled;
                        BytesPerSec = 0;
                        PartFilePath = null;
                        emit = true;
                    }
                }
                if (emit) EmitProgress();
                return null;
            }
            catch (Exception ex)
            {
                CleanupPartFile(partPath);
                if (myCts.IsCancellationRequested)
                {
                    bool emitCancel = false;
                    lock (gate)
                    {
                        if (runSeq == mySeq)
                        {
                            Status = StreamDownloadStatus.Cancelled;
                            BytesPerSec = 0;
                            PartFilePath = null;
                            emitCancel = true;
                        }
                    }
                    if (emitCancel) EmitProgress();
                    return null;
                }

                Log.Note("stream download failed: " + ex.Message);
                bool emitFail = false;
                lock (gate)
                {
                    if (runSeq == mySeq)
                    {
                        Status = StreamDownloadStatus.Failed;
                        BytesPerSec = 0;
                        PartFilePath = null;
                        ErrorMessage = ex.Message;
                        emitFail = true;
                    }
                }
                if (emitFail) EmitProgress();
                return null;
            }
        }

        static void CleanupPartFile(string partPath)
        {
            if (string.IsNullOrWhiteSpace(partPath)) return;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (File.Exists(partPath)) File.Delete(partPath);
                    return;
                }
                catch
                {
                    if (attempt < 2) Thread.Sleep(40);
                }
            }
        }

        void EmitProgress()
        {
            StreamDownloadProgress snap;
            lock (gate)
            {
                snap = new StreamDownloadProgress
                {
                    Status = Status,
                    BytesDownloaded = BytesDownloaded,
                    TotalBytes = TotalBytes,
                    Percent = Percent,
                    BytesPerSec = BytesPerSec,
                    SavedFilePath = SavedFilePath,
                    ErrorMessage = ErrorMessage,
                };
            }
            try { ProgressChanged?.Invoke(snap); } catch { }
        }

        public void Cancel()
        {
            CancellationTokenSource old;
            string leftoverPart;
            lock (gate)
            {
                old = cts;
                cts = null;
                leftoverPart = PartFilePath;
            }
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                try { old.Dispose(); } catch { }
            }
            // Wait briefly if not on UI thread, otherwise cleanup runs in RunDownloadAsync's catch
            if (!string.IsNullOrEmpty(leftoverPart) && runTask != null && runTask.IsCompleted)
                CleanupPartFile(leftoverPart);
        }

        public void CancelAndWait(int timeoutMs = 1500)
        {
            Task t;
            string leftoverPart;
            lock (gate)
            {
                t = runTask;
                leftoverPart = PartFilePath;
            }
            Cancel();
            if (t != null && !t.IsCompleted)
            {
                try { t.Wait(timeoutMs); } catch { }
            }
            if (!string.IsNullOrEmpty(leftoverPart))
                CleanupPartFile(leftoverPart);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CancelAndWait(1200);
            if (ownsHttp)
            {
                try { http.Dispose(); } catch { }
            }
        }
    }
}
