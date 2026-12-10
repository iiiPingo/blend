using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class TorrFile
    {
        public int Id;
        public string Path;
        public string FileName;
        public long Length;
    }

    sealed class TorrInfo
    {
        public string Hash;
        public string Title;
        public List<TorrFile> VideoFiles = new List<TorrFile>();
        public List<TorrFile> SubtitleFiles = new List<TorrFile>();     // .ass .srt .vtt only, for the season-pack picker
    }

    sealed class TorrStats
    {
        public string Hash;
        public string StatString;
        public int TotalPeers;
        public int ActivePeers;
        public int ConnectedSeeders;
        public double DownloadSpeed;
        public long PreloadSize;
        public long PreloadedBytes;
        public int BufferPercent;
    }

    // Runs TorrServer hidden on 127.0.0.1 with RAM-only caching and a Win32 Job Object
    // (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) so it dies immediately if Blend exits or crashes.
    sealed class TorrEngine : IDisposable
    {
        readonly string exePath;
        readonly HttpClient http;
        readonly object gate = new object();
        Process proc;
        IntPtr jobHandle;
        string tempDir;
        int port;
        int configuredCacheMb;
        bool disposed;

        public int Port => port;
        public bool IsRunning => proc != null && !proc.HasExited;

        public TorrEngine(string exePath)
        {
            this.exePath = exePath;
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        }

        public static bool IsMagnet(string s) =>
            !string.IsNullOrWhiteSpace(s) && s.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);

        public static bool IsTorrentFile(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            string t = s.Trim().Trim('"');
            return t.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsTorrentUrl(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            string t = s.Trim();
            if (!(t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) return false;
            return t.IndexOf(".torrent", StringComparison.OrdinalIgnoreCase) >= 0 || t.IndexOf("/download/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool IsStreamUrl(string s) =>
            !string.IsNullOrWhiteSpace(s) && (s.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase) || s.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase));

        public static string FormatSpeed(double bytesPerSec)
        {
            if (double.IsNaN(bytesPerSec) || double.IsInfinity(bytesPerSec) || bytesPerSec <= 0) return "0 KB/s";
            if (bytesPerSec >= 1024 * 1024) return (bytesPerSec / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB/s";
            return Math.Max(1, Math.Round(bytesPerSec / 1024.0)).ToString("0", CultureInfo.InvariantCulture) + " KB/s";
        }

        public static string BuildStreamUrl(int port, string hash, int fileId, string fileName)
        {
            string safe = Path.GetFileName(string.IsNullOrWhiteSpace(fileName) ? "video.mkv" : fileName.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(safe)) safe = "video.mkv";
            return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) +
                   "/stream/" + Uri.EscapeDataString(safe) +
                   "?link=" + Uri.EscapeDataString(hash ?? "") +
                   "&index=" + fileId.ToString(CultureInfo.InvariantCulture) + "&play";
        }

        public string GetStreamUrl(string hash, int fileId, string fileName) => BuildStreamUrl(port, hash, fileId, fileName);

        string BaseUrl => "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);

        static int FindFreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        public const int MaxMpvStreamCacheMb = 256;

        public static long CacheSizeBytes(int cacheSizeMb) =>
            (long)Settings.ClampStreamCacheMb(cacheSizeMb) * 1024L * 1024L;

        public static int ComputePreloadCachePercent(int cacheSizeMb)
        {
            int clamped = Settings.ClampStreamCacheMb(cacheSizeMb);
            if (clamped >= 2048) return 0;
            return Math.Max(1, Math.Min(25, (int)Math.Ceiling(32.0 * 100.0 / clamped)));
        }

        public static int MpvStreamCacheMb(int cacheSizeMb) =>
            Math.Min(Settings.ClampStreamCacheMb(cacheSizeMb), MaxMpvStreamCacheMb);

        public static string BuildSettingsPayload(int cacheSizeMb)
        {
            long bytes = CacheSizeBytes(cacheSizeMb);
            int preload = ComputePreloadCachePercent(cacheSizeMb);
            return "{\"action\":\"set\",\"sets\":{\"CacheSize\":" + bytes.ToString(CultureInfo.InvariantCulture) +
                ",\"ReaderReadAHead\":95,\"PreloadCache\":" + preload.ToString(CultureInfo.InvariantCulture) +
                ",\"UseDisk\":false,\"RemoveCacheOnDrop\":true,\"EnableDebug\":false,\"EnableDLNA\":false,\"EnableRutorSearch\":false}}";
        }

        public async Task EnsureRunningAsync(int cacheSizeMb = Settings.DefaultStreamCacheMb, CancellationToken ct = default)
        {
            if (disposed) throw new ObjectDisposedException(nameof(TorrEngine));
            cacheSizeMb = Settings.ClampStreamCacheMb(cacheSizeMb);

            if (IsRunning && port > 0)
            {
                if (await EchoAsync(ct).ConfigureAwait(false))
                {
                    if (configuredCacheMb != cacheSizeMb)
                        await ConfigureRamCacheAsync(cacheSizeMb, ct).ConfigureAwait(false);
                    return;
                }
                StopProcessOnly();
            }

            if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                throw new FileNotFoundException("Streaming engine not found", exePath);

            lock (gate)
            {
                StopProcessLocked();
                port = FindFreePort();
                tempDir = Path.Combine(Path.GetTempPath(), "Blend", "torr-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tempDir);

                var psi = new ProcessStartInfo(exePath, "--ip 127.0.0.1 --port " + port.ToString(CultureInfo.InvariantCulture) + " --path \"" + tempDir + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = tempDir,
                };
                proc = Process.Start(psi);
                if (proc == null) throw new InvalidOperationException("Could not start streaming engine");
                AttachKillOnCloseJob(proc);
            }

            // Poll /echo until TorrServer is accepting requests (up to 10s)
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsRunning) throw new InvalidOperationException("Streaming engine exited unexpectedly");
                if (await EchoAsync(ct).ConfigureAwait(false))
                {
                    await ConfigureRamCacheAsync(cacheSizeMb, ct).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
            StopProcessOnly();
            throw new TimeoutException("Streaming engine did not respond in time");
        }

        async Task<bool> EchoAsync(CancellationToken ct)
        {
            try
            {
                using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    reqCts.CancelAfter(1200);
                    using (var resp = await http.GetAsync(BaseUrl + "/echo", reqCts.Token).ConfigureAwait(false))
                        return resp.IsSuccessStatusCode;
                }
            }
            catch { return false; }
        }

        public async Task UpdateCacheSizeAsync(int cacheSizeMb, CancellationToken ct = default)
        {
            if (disposed || !IsRunning || port <= 0) return;
            cacheSizeMb = Settings.ClampStreamCacheMb(cacheSizeMb);
            if (configuredCacheMb == cacheSizeMb) return;
            await ConfigureRamCacheAsync(cacheSizeMb, ct).ConfigureAwait(false);
        }

        async Task ConfigureRamCacheAsync(int cacheSizeMb, CancellationToken ct)
        {
            cacheSizeMb = Settings.ClampStreamCacheMb(cacheSizeMb);
            string payload = BuildSettingsPayload(cacheSizeMb);
            try
            {
                await PostJsonAsync("/settings", payload, ct, 4000).ConfigureAwait(false);
                configuredCacheMb = cacheSizeMb;
            }
            catch (Exception ex) { Log.Note("torrserver settings: " + ex.Message); }
        }

        public async Task<TorrInfo> AddMagnetOrUrlAsync(string link, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(link)) throw new ArgumentException("Empty link", nameof(link));
            string payload = "{\"action\":\"add\",\"link\":\"" + JsonEscape(link.Trim()) + "\",\"save_to_db\":false}";
            string json = await PostJsonAsync("/torrents", payload, ct, 12000).ConfigureAwait(false);
            var info = ParseTorrentInfo(json);
            if (info == null || string.IsNullOrEmpty(info.Hash))
                throw new InvalidOperationException("Could not add torrent");
            if (info.VideoFiles.Count == 0)
                info = await WaitForMetadataAsync(info.Hash, ct).ConfigureAwait(false) ?? info;
            return info;
        }

        public async Task<TorrInfo> AddTorrentFileAsync(string filePath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("Torrent file not found", filePath);

            byte[] data = File.ReadAllBytes(filePath);
            string json;
            using (var form = new MultipartFormDataContent())
            using (var fileContent = new ByteArrayContent(data))
            {
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/x-bittorrent");
                form.Add(fileContent, "file", Path.GetFileName(filePath));
                using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    reqCts.CancelAfter(12000);
                    using (var resp = await http.PostAsync(BaseUrl + "/torrent/upload", form, reqCts.Token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }

            var info = ParseTorrentInfo(json);
            if (info == null || string.IsNullOrEmpty(info.Hash))
                throw new InvalidOperationException("Could not load torrent file");
            if (info.VideoFiles.Count == 0)
                info = await WaitForMetadataAsync(info.Hash, ct).ConfigureAwait(false) ?? info;
            return info;
        }

        async Task<TorrInfo> WaitForMetadataAsync(string hash, CancellationToken ct)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(400, ct).ConfigureAwait(false);
                try
                {
                    string json = await PostJsonAsync("/torrents", "{\"action\":\"get\",\"hash\":\"" + JsonEscape(hash) + "\"}", ct, 5000).ConfigureAwait(false);
                    var info = ParseTorrentInfo(json);
                    if (info != null && info.VideoFiles.Count > 0) return info;
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            return null;
        }

        public async Task<TorrStats> GetStatsAsync(string hash, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(hash) || !IsRunning) return null;
            try
            {
                string json = await PostJsonAsync("/torrents", "{\"action\":\"get\",\"hash\":\"" + JsonEscape(hash) + "\"}", ct, 3000).ConfigureAwait(false);
                return ParseStats(json);
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        public async Task DropAsync(string hash, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(hash) || !IsRunning) return;
            try { await PostJsonAsync("/torrents", "{\"action\":\"drop\",\"hash\":\"" + JsonEscape(hash) + "\"}", ct, 3000).ConfigureAwait(false); } catch { }
            try { await PostJsonAsync("/torrents", "{\"action\":\"rem\",\"hash\":\"" + JsonEscape(hash) + "\"}", ct, 3000).ConfigureAwait(false); } catch { }
        }

        async Task<string> PostJsonAsync(string path, string jsonBody, CancellationToken ct, int timeoutMs)
        {
            using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            using (var content = new StringContent(jsonBody, Encoding.UTF8, "application/json"))
            {
                reqCts.CancelAfter(timeoutMs);
                using (var resp = await http.PostAsync(BaseUrl + path, content, reqCts.Token).ConfigureAwait(false))
                {
                    resp.EnsureSuccessStatusCode();
                    return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }

        // ---------------------------------------------------------------- JSON parsing (pure, unit-tested)
        public static TorrInfo ParseTorrentInfo(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return null;
            string hash = MiniJson.Str(root, "hash");
            string title = MiniJson.Str(root, "title");
            if (string.IsNullOrWhiteSpace(title)) title = MiniJson.Str(root, "name");

            var info = new TorrInfo { Hash = hash ?? "", Title = title ?? "" };
            var files = ExtractFileStats(root);
            var videos = new List<TorrFile>();
            foreach (var f in files)
            {
                if (f.Id <= 0 || string.IsNullOrWhiteSpace(f.Path)) continue;
                string name = Path.GetFileName(f.Path.Replace('\\', '/'));
                if (string.IsNullOrWhiteSpace(name)) continue;
                f.FileName = name;
                if (BatchPlan.IsSubtitle(name)) info.SubtitleFiles.Add(f);
                else if (FolderList.IsVideo(name)) videos.Add(f);
            }
            videos.Sort((a, b) => FolderList.Compare(a.FileName, b.FileName));
            info.VideoFiles = videos;
            return info;
        }

        static List<TorrFile> ExtractFileStats(Dictionary<string, object> root)
        {
            var list = new List<TorrFile>();
            var arr = MiniJson.Arr(root, "file_stats");
            if (arr == null)
            {
                // Some TorrServer responses nest files inside JSON-encoded "data" -> TorrServer.Files
                string dataStr = MiniJson.Str(root, "data");
                if (!string.IsNullOrWhiteSpace(dataStr))
                {
                    var dataObj = MiniJson.Parse(dataStr) as Dictionary<string, object>;
                    var ts = MiniJson.Obj(dataObj, "TorrServer");
                    arr = MiniJson.Arr(ts, "Files");
                }
            }
            if (arr == null) return list;
            foreach (var item in arr)
            {
                var o = item as Dictionary<string, object>;
                if (o == null) continue;
                int id = (int)Math.Round(MiniJson.Num(o, "id"));
                string path = MiniJson.Str(o, "path");
                long len = (long)Math.Round(MiniJson.Num(o, "length"));
                if (id > 0 && !string.IsNullOrWhiteSpace(path))
                    list.Add(new TorrFile { Id = id, Path = path, Length = Math.Max(0, len) });
            }
            return list;
        }

        public static TorrStats ParseStats(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return null;
            long preloadSize = (long)Math.Round(MiniJson.Num(root, "preload_size"));
            long preloaded = (long)Math.Round(MiniJson.Num(root, "preloaded_bytes"));
            int pct = preloadSize > 0 ? Math.Max(0, Math.Min(100, (int)Math.Round(preloaded * 100.0 / preloadSize))) : 0;
            return new TorrStats
            {
                Hash = MiniJson.Str(root, "hash") ?? "",
                StatString = MiniJson.Str(root, "stat_string") ?? "",
                TotalPeers = Math.Max(0, (int)Math.Round(MiniJson.Num(root, "total_peers"))),
                ActivePeers = Math.Max(0, (int)Math.Round(MiniJson.Num(root, "active_peers"))),
                ConnectedSeeders = Math.Max(0, (int)Math.Round(MiniJson.Num(root, "connected_seeders"))),
                DownloadSpeed = Math.Max(0, MiniJson.Num(root, "download_speed")),
                PreloadSize = Math.Max(0, preloadSize),
                PreloadedBytes = Math.Max(0, preloaded),
                BufferPercent = pct,
            };
        }

        static string JsonEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\t') sb.Append("\\t");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- process + Win32 Job Object cleanup
        void AttachKillOnCloseJob(Process p)
        {
            try
            {
                IntPtr hJob = CreateJobObject(IntPtr.Zero, null);
                if (hJob == IntPtr.Zero) return;
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                int size = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                IntPtr ptr = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(info, ptr, false);
                    if (SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ptr, (uint)size) &&
                        AssignProcessToJobObject(hJob, p.Handle))
                    {
                        jobHandle = hJob;
                        hJob = IntPtr.Zero;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(ptr);
                    if (hJob != IntPtr.Zero) CloseHandle(hJob);
                }
            }
            catch (Exception ex) { Log.Note("torrserver job object: " + ex.Message); }
        }

        void StopProcessOnly()
        {
            lock (gate) StopProcessLocked();
        }

        void StopProcessLocked()
        {
            var p = proc; proc = null;
            if (p != null)
            {
                try { if (!p.HasExited) { p.Kill(); p.WaitForExit(1500); } } catch { }
                try { p.Dispose(); } catch { }
            }
            if (jobHandle != IntPtr.Zero)
            {
                try { CloseHandle(jobHandle); } catch { }
                jobHandle = IntPtr.Zero;
            }
            string dir = tempDir; tempDir = null;
            if (!string.IsNullOrEmpty(dir))
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
            }
            port = 0;
            configuredCacheMb = 0;
        }

        public void Stop() => StopProcessOnly();

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            StopProcessOnly();
            try { http.Dispose(); } catch { }
        }

        const int JobObjectExtendedLimitInformation = 9;
        const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        struct IO_COUNTERS
        {
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
            public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr hJob, int infoType, IntPtr lpJobObjectInfo, uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool CloseHandle(IntPtr hObject);
    }
}
