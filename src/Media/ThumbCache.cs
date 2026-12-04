using System;
using System.Collections.Concurrent;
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
}
