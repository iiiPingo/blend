using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Extracts 16:9 thumbnails via ffmpeg asynchronously and caches them under %TEMP%\Blend\thumbs.
    sealed class ThumbCache
    {
        public static string CacheDir => Path.Combine(Path.GetTempPath(), "Blend", "thumbs");

        readonly Func<string> findFfmpeg;
        readonly MediaProber prober;
        readonly ConcurrentDictionary<string, Image> mem = new ConcurrentDictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        readonly ConcurrentDictionary<string, byte> inflight = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        readonly SemaphoreSlim gate = new SemaphoreSlim(2);

        public ThumbCache(Func<string> findFfmpeg, MediaProber prober)
        {
            this.findFfmpeg = findFfmpeg;
            this.prober = prober;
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
            return Path.Combine(CacheDir, KeyFor(videoPath, sz, ticks) + ".jpg");
        }

        public Image TryCached(string videoPath)
        {
            if (string.IsNullOrEmpty(videoPath)) return null;
            if (mem.TryGetValue(videoPath, out var img)) return img;
            try
            {
                string jpg = CachePathFor(videoPath);
                if (File.Exists(jpg))
                {
                    var loaded = LoadSafe(jpg);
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

            var existing = TryCached(videoPath);
            if (existing != null) return (existing, dur);
            if (!inflight.TryAdd(videoPath, 0)) return (null, dur);

            try
            {
                await gate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (ct.IsCancellationRequested) return (null, dur);
                    string jpg = CachePathFor(videoPath);
                    if (!File.Exists(jpg))
                    {
                        string ffmpeg = findFfmpeg?.Invoke();
                        if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return (null, dur);
                        Directory.CreateDirectory(CacheDir);
                        double seek = dur > 4 ? Math.Min(30, dur * 0.15) : Math.Max(0, dur * 0.25);
                        string tmp = jpg + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp.jpg";
                        try
                        {
                            string args = "-nostdin -hide_banner -loglevel error -y -ss " + seek.ToString("0.##", CultureInfo.InvariantCulture) +
                                " -i \"" + videoPath + "\" -frames:v 1 -vf \"scale=160:90:force_original_aspect_ratio=increase,crop=160:90\" -q:v 5 \"" + tmp + "\"";
                            await Task.Run(() => RunFfmpeg(ffmpeg, args, ct), ct).ConfigureAwait(false);
                            if (File.Exists(tmp) && new FileInfo(tmp).Length > 0)
                            {
                                try { if (File.Exists(jpg)) File.Delete(jpg); File.Move(tmp, jpg); } catch { }
                            }
                        }
                        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                    }
                    if (File.Exists(jpg))
                    {
                        var bmp = LoadSafe(jpg);
                        if (bmp != null) mem[videoPath] = bmp;
                        return (bmp, dur);
                    }
                }
                finally { gate.Release(); }
            }
            catch { }
            finally { inflight.TryRemove(videoPath, out _); }
            return (null, dur);
        }

        static Image LoadSafe(string jpg)
        {
            try
            {
                using (var fs = new FileStream(jpg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var raw = Image.FromStream(fs))
                    return new Bitmap(raw);
            }
            catch { return null; }
        }

        static void RunFfmpeg(string exe, string args, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            };
            using (var p = Process.Start(psi))
            using (ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } }))
            {
                p.StandardError.ReadToEndAsync();
                p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } }
            }
        }
    }

    // Generates a low-priority background strip of 16:9 seekbar preview frames (1 frame every 10s, 160x90)
    // cached under %TEMP%\Blend\thumbs\seek-<hash>. Keyed by path, file size, and modified time.
    sealed class SeekThumbCache : IDisposable
    {
        public const double MinDuration = 60.0;
        public const double IntervalSec = 10.0;
        public const int ThumbW = 160, ThumbH = 90;

        readonly Func<string> findFfmpeg;
        readonly object gate = new object();
        string readyPath;
        string[] readyFiles = new string[0];
        readonly Dictionary<int, Image> loaded = new Dictionary<int, Image>();

        public SeekThumbCache(Func<string> findFfmpeg)
        {
            this.findFfmpeg = findFfmpeg;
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
            return Path.Combine(ThumbCache.CacheDir, "seek-" + ThumbCache.KeyFor(videoPath, sz, ticks));
        }

        public static int NearestIndex(double seconds, int count, double interval = IntervalSec)
        {
            if (count <= 0) return -1;
            if (double.IsNaN(seconds) || seconds <= 0) return 0;
            int idx = (int)Math.Round(seconds / interval);
            return Math.Max(0, Math.Min(count - 1, idx));
        }

        public static string FfmpegArgs(string videoPath, string outPattern) =>
            "-nostdin -hide_banner -loglevel error -threads 1 -skip_frame nokey -i \"" + videoPath +
            "\" -vf \"fps=1/10:round=near:start_time=0,scale=160:90:force_original_aspect_ratio=decrease,pad=160:90:(ow-iw)/2:(oh-ih)/2\" -q:v 6 -f image2 \"" + outPattern + "\"";

        public void Reset()
        {
            lock (gate)
            {
                readyPath = null;
                readyFiles = new string[0];
                foreach (var img in loaded.Values) { try { img.Dispose(); } catch { } }
                loaded.Clear();
            }
        }

        public bool IsReadyFor(string videoPath)
        {
            lock (gate)
                return !string.IsNullOrEmpty(videoPath) && string.Equals(readyPath, videoPath, StringComparison.OrdinalIgnoreCase) && readyFiles.Length > 0;
        }

        public Image GetFrame(string videoPath, double seconds)
        {
            if (string.IsNullOrEmpty(videoPath)) return null;
            lock (gate)
            {
                if (!string.Equals(readyPath, videoPath, StringComparison.OrdinalIgnoreCase) || readyFiles.Length == 0)
                    return null;
                int idx = NearestIndex(seconds, readyFiles.Length);
                if (idx < 0 || idx >= readyFiles.Length) return null;
                if (loaded.TryGetValue(idx, out var cached)) return cached;
                var bmp = LoadSafeImg(readyFiles[idx]);
                if (bmp != null)
                {
                    if (loaded.Count > 64)
                    {
                        foreach (var old in loaded.Values) { try { old.Dispose(); } catch { } }
                        loaded.Clear();
                    }
                    loaded[idx] = bmp;
                }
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
                var existing = ListFrames(dir);
                if (existing.Length > 0) { SetReady(videoPath, existing); return true; }
            }

            string ffmpeg = findFfmpeg?.Invoke();
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return false;

            string tmpDir = dir + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
            try
            {
                Directory.CreateDirectory(tmpDir);
                string pattern = Path.Combine(tmpDir, "f%04d.jpg");
                await Task.Run(() => RunLowPriority(ffmpeg, FfmpegArgs(videoPath, pattern), ct), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return false;

                var generated = ListFrames(tmpDir);
                if (generated.Length == 0) return false;

                Directory.CreateDirectory(dir);
                foreach (var src in generated)
                {
                    string dst = Path.Combine(dir, Path.GetFileName(src));
                    try { if (File.Exists(dst)) File.Delete(dst); File.Move(src, dst); } catch { }
                }
                File.WriteAllText(done, IntervalSec.ToString(CultureInfo.InvariantCulture));
                var finalFiles = ListFrames(dir);
                if (finalFiles.Length > 0) { SetReady(videoPath, finalFiles); return true; }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            }
            return false;
        }

        void SetReady(string path, string[] files)
        {
            lock (gate)
            {
                foreach (var img in loaded.Values) { try { img.Dispose(); } catch { } }
                loaded.Clear();
                readyPath = path;
                readyFiles = files;
            }
        }

        static string[] ListFrames(string dir)
        {
            try
            {
                var files = Directory.GetFiles(dir, "f*.jpg");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                return files;
            }
            catch { return new string[0]; }
        }

        static Image LoadSafeImg(string jpg)
        {
            try
            {
                using (var fs = new FileStream(jpg, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var raw = Image.FromStream(fs))
                    return new Bitmap(raw);
            }
            catch { return null; }
        }

        static void RunLowPriority(string exe, string args, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
            };
            using (var p = Process.Start(psi))
            using (ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } }))
            {
                try { p.PriorityClass = ProcessPriorityClass.Idle; }
                catch { try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { } }
                p.StandardError.ReadToEndAsync();
                p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(120000)) { try { p.Kill(); } catch { } }
            }
        }

        public void Dispose() => Reset();
    }
}
