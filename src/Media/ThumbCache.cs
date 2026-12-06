using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum VideoColorKind { Sdr, Hdr, DolbyVisionProfile5 }

    // Extracts 16:9 thumbnails via ffmpeg asynchronously and caches them under %TEMP%\Blend\thumbs.
    sealed class ThumbCache : IDisposable
    {
        public static string CacheDir => Path.Combine(Path.GetTempPath(), "Blend", "thumbs");

        readonly Func<string> findFfmpeg;
        readonly Func<CancellationToken, Task<string>> ensureFfmpeg;
        readonly MediaProber prober;
        readonly ConcurrentDictionary<string, Image> mem = new ConcurrentDictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        // one extraction per video at a time; the result says whether it was cancelled (and so is worth trying again)
        readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> inflight = new ConcurrentDictionary<string, TaskCompletionSource<bool>>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, CancellationTokenSource> activeCts = new ConcurrentDictionary<string, CancellationTokenSource>(StringComparer.OrdinalIgnoreCase);
        internal Func<string, double, CancellationToken, Task<byte[]>> ExtractOverride { get; set; }   // tests: no ffmpeg
        readonly SemaphoreSlim gate = new SemaphoreSlim(2);

        // Cancels any in-flight thumbnail extraction touching `folder` and waits briefly for ffmpeg handles to close.
        public void CancelFolder(string folder, int waitMs = 1500)
        {
            if (string.IsNullOrEmpty(folder)) return;
            string normFolder = AnimeFolderStore.Norm(folder);
            var waits = new List<Task>();
            foreach (var kv in activeCts)
            {
                if (string.Equals(AnimeFolderStore.FolderOf(kv.Key), normFolder, StringComparison.OrdinalIgnoreCase))
                {
                    try { kv.Value.Cancel(); } catch { }
                    if (inflight.TryGetValue(kv.Key, out var tcs)) waits.Add(tcs.Task);
                }
            }
            if (waits.Count > 0 && waitMs > 0)
            {
                try { Task.WaitAll(waits.ToArray(), waitMs); } catch { }
            }
        }

        public ThumbCache(Func<string> findFfmpeg, MediaProber prober, Func<CancellationToken, Task<string>> ensureFfmpeg = null)
        {
            this.findFfmpeg = findFfmpeg;
            this.prober = prober;
            this.ensureFfmpeg = ensureFfmpeg;
        }

        public static string KeyFor(string path, long sizeBytes, long writeTicks)
        {
            using (var sha = SHA1.Create())
            {
                string raw = (path ?? "").ToLowerInvariant() + "|" + sizeBytes + "|" + writeTicks;
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static string CachePathFor(string videoPath)
        {
            long sz = 0, ticks = 0;
            try
            {
                var fi = new FileInfo(videoPath);
                if (fi.Exists) { sz = fi.Length; ticks = fi.LastWriteTimeUtc.Ticks; }
            }
            catch { }
            return Path.Combine(CacheDir, KeyFor(videoPath, sz, ticks) + ".png");
        }

        public void Invalidate(string videoPath)
        {
            if (string.IsNullOrEmpty(videoPath)) return;
            mem.TryRemove(videoPath, out _);
        }

        public Image TryCached(string videoPath)
        {
            if (string.IsNullOrEmpty(videoPath)) return null;
            if (mem.TryGetValue(videoPath, out var img)) return img;
            try
            {
                string png = CachePathFor(videoPath);
                if (File.Exists(png))
                {
                    var loaded = LoadSafe(png);
                    if (loaded != null) { mem[videoPath] = loaded; return loaded; }
                }
            }
            catch { }
            return null;
        }

        public async Task<(Image Thumb, double Duration)> EnsureAsync(string videoPath, double durationHint, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(videoPath) || !File.Exists(videoPath)) return (null, durationHint);
            double dur = durationHint;
            if (dur <= 0 && prober != null)
            {
                try
                {
                    var info = await prober.ProbeInfoAsync(videoPath, ct).ConfigureAwait(false);
                    if (info.Duration > 0) dur = info.Duration;
                }
                catch { }
            }

            TaskCompletionSource<bool> mine;
            while (true)
            {
                var existing = TryCached(videoPath);
                if (existing != null) return (existing, dur);
                if (ct.IsCancellationRequested) return (null, dur);
                mine = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var running = inflight.GetOrAdd(videoPath, mine);
                if (running == mine) break;
                // someone is already on it: wait, and take over if they were cancelled part way
                await Task.WhenAny(running.Task, Task.Delay(Timeout.Infinite, ct)).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return (null, dur);
                if (!running.Task.Result) return (TryCached(videoPath), dur);
            }

            CancellationTokenSource linked = null;
            CancellationToken token = ct;
            try
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                token = linked.Token;
                activeCts[videoPath] = linked;
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (token.IsCancellationRequested) return (null, dur);
                    string png = CachePathFor(videoPath);
                    if (!File.Exists(png))
                    {
                        var extract = ExtractOverride;
                        if (extract == null)
                        {
                            string ffmpeg = findFfmpeg?.Invoke();
                            if ((string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) && ensureFfmpeg != null)
                                try { ffmpeg = await ensureFfmpeg(token).ConfigureAwait(false); } catch { ffmpeg = null; }
                            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return (null, dur);
                            var color = await Task.Run(() => SeekThumbCache.ProbeColorKind(ffmpeg, videoPath, token), token).ConfigureAwait(false);
                            extract = (path, at, tk) => Task.Run(() => SeekThumbCache.ExtractFramePng(ffmpeg, path, at, color, tk), tk);
                        }
                        Directory.CreateDirectory(CacheDir);
                        byte[] bytes = null;
                        // When using real ffmpeg (not unit-test ExtractOverride), probe mid-video timestamps and skip near-black frames
                        if (ExtractOverride == null)
                        {
                            byte[] fallback = null;
                            foreach (double seek in RecentMediaStore.ProbeTimestamps(0, dur))
                            {
                                var cand = await extract(videoPath, seek, token).ConfigureAwait(false);
                                if (token.IsCancellationRequested) break;
                                if (cand == null || !SeekThumbCache.IsValidPngBytes(cand)) continue;
                                fallback = fallback ?? cand;
                                bool usable = false;
                                try
                                {
                                    using (var ms = new MemoryStream(cand, false))
                                    using (var img = Image.FromStream(ms))
                                    using (var bmp = new Bitmap(img))
                                        usable = RecentMediaStore.IsFrameUsable(bmp);
                                }
                                catch { }
                                if (usable) { bytes = cand; break; }
                            }
                            if (bytes == null) bytes = fallback;
                        }
                        if (bytes == null && !token.IsCancellationRequested)
                        {
                            // a damaged spot or a half-downloaded file can fail at one point and decode at an earlier one
                            foreach (double seek in SeekPoints(dur))
                            {
                                bytes = await extract(videoPath, seek, token).ConfigureAwait(false);
                                if (bytes != null || token.IsCancellationRequested) break;
                            }
                        }
                        if (bytes != null && SeekThumbCache.IsValidPngBytes(bytes))
                        {
                            string tmp = png + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                            try
                            {
                                File.WriteAllBytes(tmp, bytes);
                                if (File.Exists(png)) File.Delete(png);
                                File.Move(tmp, png);
                            }
                            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                        }
                    }
                    if (File.Exists(png))
                    {
                        var bmp = LoadSafe(png);
                        if (bmp != null) mem[videoPath] = bmp;
                        return (bmp, dur);
                    }
                }
                finally { gate.Release(); }
            }
            catch { }
            finally
            {
                activeCts.TryRemove(videoPath, out _);
                inflight.TryRemove(videoPath, out _);
                mine.TrySetResult(token.IsCancellationRequested);
                try { linked?.Dispose(); } catch { }
            }
            return (null, dur);
        }

        public static IEnumerable<double> SeekPoints(double duration)
        {
            double first = duration > 4 ? Math.Min(30, duration * 0.15) : Math.Max(0, duration * 0.25);
            yield return first;
            if (first > 2) yield return 2;
            if (first > 0) yield return 0;
        }

        static Image LoadSafe(string file)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var raw = Image.FromStream(fs))
                    return new Bitmap(raw);
            }
            catch { return null; }
        }

        public void Dispose()
        {
            foreach (var img in mem.Values) { try { img.Dispose(); } catch { } }
            mem.Clear();
            gate.Dispose();
        }
    }

    // Pictures grabbed from the player for streams with no file to decode. It owns every bitmap it holds,
    // and only disposes one after no queue row points at it any more.
    sealed class StreamFrames : IDisposable
    {
        public const int Cap = 24;
        public const int Width = 160, Height = 90;
        readonly UpNextQueue queue;
        readonly Dictionary<string, Image> frames = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> order = new List<string>();      // oldest first

        public StreamFrames(UpNextQueue queue) { this.queue = queue; }

        public int Count => frames.Count;
        public Image Get(string url) => url != null && frames.TryGetValue(url, out var img) ? img : null;

        public void Put(string url, Image frame)
        {
            if (string.IsNullOrEmpty(url) || frame == null) { frame?.Dispose(); return; }
            Drop(url);
            frames[url] = frame;
            order.Add(url);
            while (order.Count > Cap) Drop(order[0]);
            Attach();
        }

        // a rebuilt queue has new rows: hand them the pictures already grabbed. True when a row changed
        public bool Attach()
        {
            bool changed = false;
            foreach (var it in queue.Items)
                if (it.Thumbnail == null && Get(it.Path) is Image img) { it.Thumbnail = img; changed = true; }
            return changed;
        }

        void Drop(string url)
        {
            if (!frames.TryGetValue(url, out var img)) return;
            frames.Remove(url);
            order.RemoveAll(x => string.Equals(x, url, StringComparison.OrdinalIgnoreCase));
            foreach (var it in queue.Items)
                if (ReferenceEquals(it.Thumbnail, img)) it.Thumbnail = null;
            img.Dispose();
        }

        public void Dispose()
        {
            while (order.Count > 0) Drop(order[0]);
        }

        // one frame from the player: saved to a temp file, shrunk to row size, and the file deleted at once
        public static async Task<Image> GrabAsync(Func<string, Task<bool>> save)
        {
            string file = Path.Combine(ThumbCache.CacheDir, "frame-" + Guid.NewGuid().ToString("N") + ".jpg");
            try
            {
                Directory.CreateDirectory(ThumbCache.CacheDir);
                if (!await save(file).ConfigureAwait(false)) return null;
                return await Task.Run(() => Shrink(file)).ConfigureAwait(false);
            }
            catch (Exception ex) { Log.Note("stream thumbnail: " + ex.Message); return null; }
            finally { try { File.Delete(file); } catch { } }
        }

        // fitted into 160x90 with black around it; holds no handle on the file afterwards
        public static Image Shrink(string file)
        {
            try
            {
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var raw = Image.FromStream(fs))
                {
                    var small = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                    double k = Math.Min(Width / (double)raw.Width, Height / (double)raw.Height);
                    int w = Math.Max(1, (int)Math.Round(raw.Width * k)), h = Math.Max(1, (int)Math.Round(raw.Height * k));
                    using (var g = Graphics.FromImage(small))
                    {
                        g.Clear(Color.Black);
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.DrawImage(raw, new Rectangle((Width - w) / 2, (Height - h) / 2, w, h));
                    }
                    return small;
                }
            }
            catch { return null; }
        }
    }

    // Fills the Up next rows: the playing video first, then the rest in list order.
    static class QueueThumbs
    {
        // source: the local file a row's picture can be decoded from, or null (a remote stream keeps the placeholder)
        public static async Task FillAsync(UpNextQueue queue, Func<QueueItem, string> source,
            Func<string, double, CancellationToken, Task<(Image Thumb, double Duration)>> ensure,
            Action changed, Func<bool> stop, CancellationToken ct)
        {
            var snapshot = new List<QueueItem>(queue.Items);
            int current = snapshot.FindIndex(x => x.IsCurrent);
            if (current > 0) { var c = snapshot[current]; snapshot.RemoveAt(current); snapshot.Insert(0, c); }
            foreach (var it in snapshot)
            {
                if (ct.IsCancellationRequested || stop()) return;
                if (it.Thumbnail != null && it.Duration > 0) continue;
                string path = it.Path, file = source(it);
                if (string.IsNullOrEmpty(file)) continue;
                try
                {
                    var res = await ensure(file, it.Duration, ct);
                    if (ct.IsCancellationRequested || stop()) return;
                    if (!string.Equals(path, it.Path, StringComparison.OrdinalIgnoreCase)) continue;   // renamed meanwhile
                    if (res.Thumb != null || res.Duration > 0)
                    {
                        queue.UpdateMetadata(path, res.Duration, res.Thumb);
                        changed();
                    }
                }
                catch { }
            }
        }
    }

    // Generates a capped, low-priority background strip of 16:9 PNG seekbar preview frames (160x90)
    // using fast container-indexed keyframe seeks and HDR tone-mapping, cached under %TEMP%\Blend\thumbs\seek2-<hash>.
    // Never displays garbled frames: invalid or unsupported HDR/Dolby Vision frames return null (time-only preview).
    sealed class SeekThumbCache : IDisposable
    {
        public const double MinDuration = 60.0;
        public const double BaseIntervalSec = 10.0;
        public const int MaxFrames = 90;
        public const int ThumbW = 160, ThumbH = 90;
        static readonly byte[] PngSig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        readonly Func<string> findFfmpeg;
        readonly Func<CancellationToken, Task<string>> ensureFfmpeg;
        readonly object gate = new object();
        string readyPath;
        double readyInterval = BaseIntervalSec;
        int readyCount;
        readonly Dictionary<int, string> readyPaths = new Dictionary<int, string>();
        readonly Dictionary<int, Image> loaded = new Dictionary<int, Image>();
        readonly ManualResetEventSlim idle = new ManualResetEventSlim(true);
        CancellationTokenSource activePrepareCts;
        string activePreparePath;

        public void CancelFolder(string folder, int waitMs = 1500)
        {
            if (string.IsNullOrEmpty(folder)) return;
            string normFolder = AnimeFolderStore.Norm(folder);
            CancellationTokenSource cts = null;
            bool match = false;
            lock (gate)
            {
                if (!string.IsNullOrEmpty(activePreparePath) &&
                    string.Equals(AnimeFolderStore.FolderOf(activePreparePath), normFolder, StringComparison.OrdinalIgnoreCase))
                {
                    match = true;
                    cts = activePrepareCts;
                }
            }
            if (!match) return;
            try { cts?.Cancel(); } catch { }
            if (waitMs > 0)
            {
                try { idle.Wait(waitMs); } catch { }
            }
        }

        public SeekThumbCache(Func<string> findFfmpeg, Func<CancellationToken, Task<string>> ensureFfmpeg = null)
        {
            this.findFfmpeg = findFfmpeg;
            this.ensureFfmpeg = ensureFfmpeg;
        }

        public static string StripDirFor(string videoPath)
        {
            long sz = 0, ticks = 0;
            try
            {
                var fi = new FileInfo(videoPath);
                if (fi.Exists) { sz = fi.Length; ticks = fi.LastWriteTimeUtc.Ticks; }
            }
            catch { }
            return Path.Combine(ThumbCache.CacheDir, "seek2-" + ThumbCache.KeyFor(videoPath, sz, ticks));
        }

        public static double IntervalFor(double duration)
        {
            if (duration <= 0) return BaseIntervalSec;
            return Math.Max(BaseIntervalSec, Math.Ceiling(duration / MaxFrames));
        }

        public static int NearestIndex(double seconds, int count, double interval = BaseIntervalSec)
        {
            if (count <= 0) return -1;
            if (double.IsNaN(seconds) || seconds <= 0) return 0;
            if (interval <= 0) interval = BaseIntervalSec;
            int idx = (int)Math.Round(seconds / interval);
            return Math.Max(0, Math.Min(count - 1, idx));
        }

        public static VideoColorKind ClassifyColor(string probeText)
        {
            if (string.IsNullOrEmpty(probeText)) return VideoColorKind.Sdr;
            string low = probeText.ToLowerInvariant();
            bool hasDovi = low.Contains("dv_profile") || low.Contains("dovi configuration") || low.Contains("dolby vision");
            if (hasDovi && (low.Contains("dv_profile=5") || low.Contains("dv_profile : 5") || low.Contains("dv_profile: 5")))
                return VideoColorKind.DolbyVisionProfile5;
            if (low.Contains("smpte2084") || low.Contains("arib-std-b67") || low.Contains("bt2020"))
                return VideoColorKind.Hdr;
            return VideoColorKind.Sdr;
        }

        public static string FilterFor(VideoColorKind kind)
        {
            switch (kind)
            {
                case VideoColorKind.Hdr:
                    // Scale down to 160x90 first so CPU zscale + hable tonemap processes 14k pixels instead of 8.3M
                    return "scale=160:90:force_original_aspect_ratio=decrease:flags=bilinear," +
                           "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709," +
                           "tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv," +
                           "pad=160:90:(ow-iw)/2:(oh-ih)/2,setsar=1,format=rgb24";
                case VideoColorKind.DolbyVisionProfile5:
                    return "libplacebo=w=160:h=90:force_original_aspect_ratio=decrease:tonemapping=hable:colorspace=bt709:color_primaries=bt709:color_trc=bt709:apply_dolbyvision=true," +
                           "pad=160:90:(ow-iw)/2:(oh-ih)/2,setsar=1,format=rgb24";
                default:
                    return "scale=160:90:force_original_aspect_ratio=decrease:flags=bilinear," +
                           "pad=160:90:(ow-iw)/2:(oh-ih)/2,setsar=1,format=rgb24";
            }
        }

        public static string FrameFfmpegArgs(string videoPath, double seconds, VideoColorKind color) =>
            "-nostdin -hide_banner -loglevel error " +
            (color == VideoColorKind.DolbyVisionProfile5 ? "-init_hw_device vulkan " : "-hwaccel none ") +
            "-threads 1 -err_detect +explode " +
            "-ss " + Math.Max(0, seconds).ToString("0.##", CultureInfo.InvariantCulture) + " -noaccurate_seek " +
            "-i \"" + videoPath + "\" -an -sn -dn -frames:v 1 -vf \"" + FilterFor(color) + "\" -c:v png -f image2pipe pipe:1";

        // Retained for callers/tests inspecting single-pass args shape
        public static string FfmpegArgs(string videoPath, string outPattern, VideoColorKind color = VideoColorKind.Sdr) =>
            "-nostdin -hide_banner -loglevel error -hwaccel none -threads 1 -skip_frame nokey -i \"" + videoPath +
            "\" -an -sn -dn -vf \"fps=1/10:round=near:start_time=0," + FilterFor(color) + "\" -c:v png -f image2 \"" + outPattern + "\"";

        public static bool IsValidPngBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 64) return false;
            for (int i = 0; i < PngSig.Length; i++)
                if (bytes[i] != PngSig[i]) return false;
            try
            {
                using (var ms = new MemoryStream(bytes, false))
                using (var img = Image.FromStream(ms, true, true))
                    return img.Width == ThumbW && img.Height == ThumbH;
            }
            catch { return false; }
        }

        public static VideoColorKind ProbeColorKind(string ffmpegExe, string videoPath, CancellationToken ct)
        {
            try
            {
                string dir = Path.GetDirectoryName(ffmpegExe);
                string ffprobe = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, "ffprobe.exe");
                if (string.IsNullOrEmpty(ffprobe) || !File.Exists(ffprobe)) return VideoColorKind.Sdr;
                var psi = new ProcessStartInfo(ffprobe,
                    "-v error -select_streams v:0 -show_entries stream=color_transfer,color_primaries,color_space,pix_fmt:stream_side_data=dv_profile,side_data_type -of default=noprint_wrappers=1 \"" + videoPath + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                using (ct.Register(() => { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(300); } } catch { } }))
                {
                    string output = p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(4000)) { try { p.Kill(); } catch { } return VideoColorKind.Sdr; }
                    return ClassifyColor(output);
                }
            }
            catch { return VideoColorKind.Sdr; }
        }

        public static byte[] ExtractFramePng(string ffmpegExe, string videoPath, double seconds, VideoColorKind color, CancellationToken ct)
        {
            try
            {
                var psi = new ProcessStartInfo(ffmpegExe, FrameFfmpegArgs(videoPath, seconds, color))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                using (ct.Register(() => { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(300); } } catch { } }))
                {
                    try { p.PriorityClass = ProcessPriorityClass.Idle; }
                    catch { try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { } }
                    var errTask = p.StandardError.ReadToEndAsync();
                    using (var ms = new MemoryStream())
                    {
                        p.StandardOutput.BaseStream.CopyTo(ms);
                        if (!p.WaitForExit(6000)) { try { p.Kill(); } catch { } return null; }
                        if (p.ExitCode != 0) return null;
                        var data = ms.ToArray();
                        return IsValidPngBytes(data) ? data : null;
                    }
                }
            }
            catch { return null; }
        }

        public void Reset()
        {
            lock (gate)
            {
                readyPath = null;
                readyCount = 0;
                readyInterval = BaseIntervalSec;
                readyPaths.Clear();
                foreach (var img in loaded.Values) { try { img.Dispose(); } catch { } }
                loaded.Clear();
            }
        }

        public bool IsReadyFor(string videoPath)
        {
            lock (gate)
                return !string.IsNullOrEmpty(videoPath) && string.Equals(readyPath, videoPath, StringComparison.OrdinalIgnoreCase) && readyPaths.Count > 0;
        }

        public Image GetFrame(string videoPath, double seconds)
        {
            if (string.IsNullOrEmpty(videoPath)) return null;
            string fileToLoad = null;
            int idx;
            lock (gate)
            {
                if (!string.Equals(readyPath, videoPath, StringComparison.OrdinalIgnoreCase) || readyCount <= 0)
                    return null;
                idx = NearestIndex(seconds, readyCount, readyInterval);
                if (idx < 0) return null;
                if (loaded.TryGetValue(idx, out var cached)) return cached;
                if (!readyPaths.TryGetValue(idx, out fileToLoad)) return null;
            }

            // Decode PNG outside lock so background writer and UI never contend
            var bmp = LoadSafeImg(fileToLoad);
            if (bmp == null) return null;
            lock (gate)
            {
                if (!string.Equals(readyPath, videoPath, StringComparison.OrdinalIgnoreCase))
                {
                    bmp.Dispose();
                    return null;
                }
                if (loaded.TryGetValue(idx, out var existing)) { bmp.Dispose(); return existing; }
                if (loaded.Count > 64)
                {
                    foreach (var old in loaded.Values) { try { old.Dispose(); } catch { } }
                    loaded.Clear();
                }
                loaded[idx] = bmp;
                return bmp;
            }
        }

        public async Task<bool> PrepareAsync(string videoPath, double duration, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(videoPath) || duration < MinDuration || !File.Exists(videoPath)) return false;
            string dir = StripDirFor(videoPath);
            string done = Path.Combine(dir, "done.txt");
            if (File.Exists(done))
            {
                double cachedInterval = BaseIntervalSec;
                try
                {
                    string txt = File.ReadAllText(done).Trim();
                    if (double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out double iv) && iv > 0) cachedInterval = iv;
                }
                catch { }
                var existing = ListFrames(dir);
                if (existing.Count > 0)
                {
                    SetReady(videoPath, cachedInterval, Math.Max(existing.Count, (int)Math.Ceiling(duration / cachedInterval)), existing);
                    return true;
                }
            }

            string ffmpeg = findFfmpeg?.Invoke();
            if ((string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) && ensureFfmpeg != null)
                try { ffmpeg = await ensureFfmpeg(ct).ConfigureAwait(false); } catch { ffmpeg = null; }
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return false;

            double interval = IntervalFor(duration);
            int total = Math.Max(1, Math.Min(MaxFrames, (int)Math.Ceiling(duration / interval)));

            CancellationTokenSource linked = null;
            try
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var token = linked.Token;
                lock (gate)
                {
                    activePreparePath = videoPath;
                    activePrepareCts = linked;
                    idle.Reset();
                }

                var color = await Task.Run(() => ProbeColorKind(ffmpeg, videoPath, token), token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return false;

                Directory.CreateDirectory(dir);
                lock (gate)
                {
                    foreach (var img in loaded.Values) { try { img.Dispose(); } catch { } }
                    loaded.Clear();
                    readyPath = videoPath;
                    readyInterval = interval;
                    readyCount = total;
                    readyPaths.Clear();
                }

                int okCount = 0;
                int consecutiveFailures = 0;
                for (int i = 0; i < total; i++)
                {
                    if (token.IsCancellationRequested) return false;
                    double sec = Math.Min(Math.Max(0, duration - 1), i * interval);
                    string dst = Path.Combine(dir, "f" + (i + 1).ToString("0000", CultureInfo.InvariantCulture) + ".png");
                    if (!File.Exists(dst))
                    {
                        byte[] png = await Task.Run(() => ExtractFramePng(ffmpeg, videoPath, sec, color, token), token).ConfigureAwait(false);
                        if (token.IsCancellationRequested) return false;
                        if (png != null)
                        {
                            consecutiveFailures = 0;
                            string tmp = dst + ".tmp";
                            try
                            {
                                File.WriteAllBytes(tmp, png);
                                if (File.Exists(dst)) File.Delete(dst);
                                File.Move(tmp, dst);
                            }
                            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                        }
                        else
                        {
                            consecutiveFailures++;
                            // Unsupported codec / DoVi Profile 5 without Vulkan: stop early and show time-only
                            if (okCount == 0 && consecutiveFailures >= 3) return false;
                            continue;
                        }
                    }

                    if (File.Exists(dst))
                    {
                        okCount++;
                        lock (gate)
                        {
                            if (string.Equals(readyPath, videoPath, StringComparison.OrdinalIgnoreCase))
                                readyPaths[i] = dst;
                        }
                    }

                    // Gentle yield between frames so 4K playback stays silky smooth
                    await Task.Delay(50, token).ConfigureAwait(false);
                }

                if (okCount > 0 && !token.IsCancellationRequested)
                {
                    try { File.WriteAllText(done, interval.ToString("0.##", CultureInfo.InvariantCulture)); } catch { }
                    return true;
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                lock (gate)
                {
                    if (activePrepareCts == linked)
                    {
                        activePrepareCts = null;
                        activePreparePath = null;
                        idle.Set();
                    }
                }
                try { linked?.Dispose(); } catch { }
            }
            return false;
        }

        void SetReady(string path, double interval, int count, Dictionary<int, string> files)
        {
            lock (gate)
            {
                foreach (var img in loaded.Values) { try { img.Dispose(); } catch { } }
                loaded.Clear();
                readyPath = path;
                readyInterval = interval;
                readyCount = count;
                readyPaths.Clear();
                foreach (var kv in files) readyPaths[kv.Key] = kv.Value;
            }
        }

        static Dictionary<int, string> ListFrames(string dir)
        {
            var map = new Dictionary<int, string>();
            try
            {
                foreach (var f in Directory.GetFiles(dir, "f*.png"))
                {
                    string stem = Path.GetFileNameWithoutExtension(f);
                    if (stem.Length > 1 && int.TryParse(stem.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num >= 1)
                        map[num - 1] = f;
                }
            }
            catch { }
            return map;
        }

        static Image LoadSafeImg(string png)
        {
            try
            {
                using (var fs = new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var raw = Image.FromStream(fs))
                    return raw.Width == ThumbW && raw.Height == ThumbH ? new Bitmap(raw) : null;
            }
            catch { return null; }
        }

        public void Dispose() => Reset();
    }
}
