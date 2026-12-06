using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class RecentMediaEntry
    {
        public string Path;
        public string Title;
        public double Position;
        public double Duration;
        public long LastPlayedUtc;

        public RecentMediaEntry Clone() => new RecentMediaEntry
        {
            Path = Path,
            Title = Title,
            Position = Position,
            Duration = Duration,
            LastPlayedUtc = LastPlayedUtc,
        };
    }

    // Stores up to 12 most recently played local videos in %APPDATA%\Blend\recent.ini
    // and manages cached 16:9 JPEG thumbnails in %LOCALAPPDATA%\Blend\recent-thumbs\<hash>.jpg.
    // Missing, locked, or corrupt files never crash Blend.
    sealed class RecentMediaStore
    {
        public const int MaxEntries = 12;
        public const int ThumbW = 320;
        public const int ThumbH = 180;
        public const double MinUsableLuma = 18.0;
        public const double MinFlatDarkStdDev = 6.0;
        public const double MinLiveCaptureSec = 15.0;
        public const double MaxLiveCaptureRatio = 0.92;

        // Returns true when the bitmap is bright enough and not a flat near-black frame.
        // Samples an inner 16x9 grid (skipping 10% letterbox/pillarbox margins).
        public static bool IsFrameUsable(Bitmap bmp)
        {
            if (bmp == null || bmp.Width < 4 || bmp.Height < 4) return false;
            try
            {
                const int cols = 16, rows = 9;
                int x0 = Math.Max(0, (int)(bmp.Width * 0.10));
                int x1 = Math.Min(bmp.Width - 1, (int)(bmp.Width * 0.90));
                int y0 = Math.Max(0, (int)(bmp.Height * 0.10));
                int y1 = Math.Min(bmp.Height - 1, (int)(bmp.Height * 0.90));
                if (x1 <= x0) { x0 = 0; x1 = bmp.Width - 1; }
                if (y1 <= y0) { y0 = 0; y1 = bmp.Height - 1; }

                double sum = 0, sumSq = 0;
                int count = 0;
                for (int r = 0; r < rows; r++)
                {
                    int py = y0 + (int)Math.Round((y1 - y0) * (r + 0.5) / rows);
                    for (int c = 0; c < cols; c++)
                    {
                        int px = x0 + (int)Math.Round((x1 - x0) * (c + 0.5) / cols);
                        Color col = bmp.GetPixel(px, py);
                        double y = 0.2126 * col.R + 0.7152 * col.G + 0.0722 * col.B;
                        sum += y;
                        sumSq += y * y;
                        count++;
                    }
                }
                if (count == 0) return false;
                double mean = sum / count;
                if (mean < MinUsableLuma) return false;
                double variance = Math.Max(0.0, (sumSq / count) - mean * mean);
                double stdDev = Math.Sqrt(variance);
                // Reject flat dark/near-black fades (e.g. uniform dark grey frames) while allowing bright solid frames
                if (mean < 45.0 && stdDev < MinFlatDarkStdDev) return false;
                return true;
            }
            catch { return false; }
        }

        // Only allow live libmpv captures in the middle of the video (never < 15s or > 92% / EOF).
        public static bool IsSafeLiveCapturePosition(double position, double duration)
        {
            if (double.IsNaN(position) || double.IsInfinity(position) || position < 0) return false;
            if (double.IsNaN(duration) || double.IsInfinity(duration) || duration <= 0)
                return position >= MinLiveCaptureSec;
            if (duration < 20.0)
                return position >= duration * 0.25 && position <= duration * 0.85;
            return position >= MinLiveCaptureSec && position <= duration * MaxLiveCaptureRatio;
        }

        // Picks up to 3 representative mid-video probe timestamps (avoiding < 15s and > 92% EOF).
        public static double[] ProbeTimestamps(double positionHint, double durationHint)
        {
            var list = new List<double>(3);
            void AddUnique(double t)
            {
                double rounded = Math.Round(Math.Max(0, t), 2);
                if (list.Count >= 3) return;
                foreach (var existing in list)
                    if (Math.Abs(existing - rounded) < 2.0) return;
                list.Add(rounded);
            }

            if (durationHint > 0 && !double.IsNaN(durationHint) && !double.IsInfinity(durationHint))
            {
                double minSafe = durationHint >= 20.0 ? MinLiveCaptureSec : durationHint * 0.20;
                double maxSafe = Math.Max(minSafe, durationHint * 0.90);
                double Clamp(double t) => Math.Max(minSafe, Math.Min(maxSafe, t));

                if (IsSafeLiveCapturePosition(positionHint, durationHint))
                    AddUnique(Clamp(positionHint));

                AddUnique(Clamp(durationHint * 0.18));
                AddUnique(Clamp(durationHint * 0.30));
                AddUnique(Clamp(durationHint * 0.45));
            }
            else
            {
                if (positionHint >= MinLiveCaptureSec && !double.IsNaN(positionHint) && !double.IsInfinity(positionHint))
                    AddUnique(positionHint);
                AddUnique(90.0);
                AddUnique(180.0);
                AddUnique(30.0);
            }
            return list.ToArray();
        }

        readonly List<RecentMediaEntry> entries = new List<RecentMediaEntry>();
        readonly object gate = new object();
        string filePath;
        string thumbDir;

        public Func<long> UtcNow = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        public Func<string, bool> FileExists = File.Exists;

        public RecentMediaStore(string filePath = null, string thumbDir = null)
        {
            this.filePath = filePath;
            this.thumbDir = thumbDir ?? Paths.RecentThumbs;
        }

        public string ThumbDir => thumbDir;

        public int Count { get { lock (gate) return entries.Count; } }

        public IReadOnlyList<RecentMediaEntry> Items
        {
            get
            {
                lock (gate)
                    return entries.Select(e => e.Clone()).ToList();
            }
        }

        public static bool IsLocalVideoPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string p = path.Trim();
            if (ResumeStore.IsStreamKey(p) || UpNextQueue.IsUrl(p) || TorrEngine.IsStreamUrl(p)) return false;
            return true;
        }

        public static string NormalizePath(string path)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0) return "";
            try { p = Path.GetFullPath(p); } catch { }
            return p.ToLowerInvariant();
        }

        public static string ThumbKey(string videoPath)
        {
            string norm = NormalizePath(videoPath);
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(norm));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public string ThumbPathFor(string videoPath)
        {
            if (string.IsNullOrWhiteSpace(videoPath) || string.IsNullOrWhiteSpace(thumbDir)) return null;
            return Path.Combine(thumbDir, ThumbKey(videoPath) + ".jpg");
        }

        public static string DefaultTitle(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string name = Path.GetFileNameWithoutExtension(path);
                return string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name;
            }
            catch { return path; }
        }

        static string EscapeField(string s) => (s ?? "").Replace("\\", "\\\\").Replace("|", "\\p").Replace("\r", " ").Replace("\n", " ");

        static string UnescapeField(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    if (n == 'p') { sb.Append('|'); i++; continue; }
                    if (n == '\\') { sb.Append('\\'); i++; continue; }
                }
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        public void Load(string path = null)
        {
            lock (gate)
            {
                if (path != null) filePath = path;
                entries.Clear();
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
                try
                {
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var raw in File.ReadAllLines(filePath, Encoding.UTF8))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                        var parts = line.Split(new[] { '|' }, 5);
                        if (parts.Length != 5) continue;
                        if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts)) continue;
                        if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double pos) || double.IsNaN(pos) || double.IsInfinity(pos) || pos < 0) pos = 0;
                        if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double dur) || double.IsNaN(dur) || double.IsInfinity(dur) || dur < 0) dur = 0;
                        string title = UnescapeField(parts[3]).Trim();
                        string file = parts[4].Trim();
                        if (!IsLocalVideoPath(file)) continue;
                        string norm = NormalizePath(file);
                        if (norm.Length == 0 || !seen.Add(norm)) continue;
                        if (title.Length == 0) title = DefaultTitle(file);
                        entries.Add(new RecentMediaEntry
                        {
                            Path = file,
                            Title = title,
                            Position = pos,
                            Duration = dur,
                            LastPlayedUtc = ts,
                        });
                    }
                    entries.Sort((a, b) => b.LastPlayedUtc.CompareTo(a.LastPlayedUtc));
                    if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                }
                catch (Exception ex) { Log.Crash(ex); }
            }
        }

        public void AddOrUpdate(string path, string title, double position, double duration)
        {
            if (!IsLocalVideoPath(path)) return;
            string norm = NormalizePath(path);
            if (norm.Length == 0) return;
            double safePos = double.IsNaN(position) || double.IsInfinity(position) || position < 0 ? 0 : Math.Round(position, 2);
            double safeDur = double.IsNaN(duration) || double.IsInfinity(duration) || duration < 0 ? 0 : Math.Round(duration, 2);
            string cleanTitle = string.IsNullOrWhiteSpace(title) ? DefaultTitle(path) : title.Trim();

            lock (gate)
            {
                int idx = entries.FindIndex(e => string.Equals(NormalizePath(e.Path), norm, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (safeDur <= 0 && entries[idx].Duration > 0) safeDur = entries[idx].Duration;
                    entries.RemoveAt(idx);
                }
                entries.Insert(0, new RecentMediaEntry
                {
                    Path = path.Trim(),
                    Title = cleanTitle,
                    Position = safePos,
                    Duration = safeDur,
                    LastPlayedUtc = UtcNow(),
                });
                if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                SaveLocked();
            }
            PruneOrphanedThumbs();
        }

        public void UpdateProgress(string path, double position, double duration)
        {
            if (!IsLocalVideoPath(path)) return;
            string norm = NormalizePath(path);
            if (norm.Length == 0) return;
            double safePos = double.IsNaN(position) || double.IsInfinity(position) || position < 0 ? 0 : Math.Round(position, 2);
            double safeDur = double.IsNaN(duration) || double.IsInfinity(duration) || duration < 0 ? 0 : Math.Round(duration, 2);

            lock (gate)
            {
                int idx = entries.FindIndex(e => string.Equals(NormalizePath(e.Path), norm, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                {
                    entries.Insert(0, new RecentMediaEntry
                    {
                        Path = path.Trim(),
                        Title = DefaultTitle(path),
                        Position = safePos,
                        Duration = safeDur,
                        LastPlayedUtc = UtcNow(),
                    });
                    if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                }
                else
                {
                    var e = entries[idx];
                    e.Position = safePos;
                    if (safeDur > 0) e.Duration = safeDur;
                    e.LastPlayedUtc = UtcNow();
                    if (idx > 0)
                    {
                        entries.RemoveAt(idx);
                        entries.Insert(0, e);
                    }
                }
                SaveLocked();
            }
        }

        public bool Remove(string path)
        {
            string norm = NormalizePath(path);
            if (norm.Length == 0) return false;
            bool removed;
            lock (gate)
            {
                int count = entries.RemoveAll(e => string.Equals(NormalizePath(e.Path), norm, StringComparison.OrdinalIgnoreCase));
                removed = count > 0;
                if (removed) SaveLocked();
            }
            if (removed) PruneOrphanedThumbs();
            return removed;
        }

        public void Clear()
        {
            lock (gate)
            {
                if (entries.Count == 0) return;
                entries.Clear();
                SaveLocked();
            }
            PruneOrphanedThumbs();
        }

        public RecentMediaEntry PickResumeTarget(Func<string, bool> exists = null)
        {
            var check = exists ?? FileExists ?? File.Exists;
            List<RecentMediaEntry> snap;
            lock (gate) snap = entries.Select(e => e.Clone()).ToList();
            foreach (var e in snap)
            {
                try { if (!string.IsNullOrEmpty(e.Path) && check(e.Path)) return e; }
                catch { }
            }
            return null;
        }

        public void Save()
        {
            lock (gate) SaveLocked();
        }

        void SaveLocked()
        {
            if (string.IsNullOrEmpty(filePath)) return;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("# Blend recently played local videos");
                foreach (var e in entries)
                {
                    sb.Append(e.LastPlayedUtc.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(e.Position.ToString("0.##", CultureInfo.InvariantCulture)).Append('|')
                      .Append(e.Duration.ToString("0.##", CultureInfo.InvariantCulture)).Append('|')
                      .Append(EscapeField(e.Title)).Append('|')
                      .AppendLine(e.Path);
                }
                string tmp = filePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(filePath)) File.Replace(tmp, filePath, null);
                else File.Move(tmp, filePath);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public int PruneOrphanedThumbs()
        {
            if (string.IsNullOrEmpty(thumbDir) || !Directory.Exists(thumbDir)) return 0;
            HashSet<string> keep;
            lock (gate)
            {
                keep = new HashSet<string>(entries.Select(e => ThumbKey(e.Path) + ".jpg"), StringComparer.OrdinalIgnoreCase);
            }
            int removed = 0;
            try
            {
                foreach (var file in Directory.GetFiles(thumbDir, "*.jpg"))
                {
                    string name = Path.GetFileName(file);
                    if (!keep.Contains(name))
                    {
                        try { File.Delete(file); removed++; } catch { }
                    }
                }
            }
            catch { }
            return removed;
        }

        public bool SaveThumbFromBitmap(string videoPath, Image source, bool requireUsable = false)
        {
            if (source == null || !IsLocalVideoPath(videoPath) || string.IsNullOrEmpty(thumbDir)) return false;
            string dst = ThumbPathFor(videoPath);
            if (string.IsNullOrEmpty(dst)) return false;
            try
            {
                Directory.CreateDirectory(thumbDir);
                using (var thumb = ResizeTo16x9(source, ThumbW, ThumbH))
                {
                    if (requireUsable && !IsFrameUsable(thumb)) return false;
                    string tmp = dst + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                    try
                    {
                        SaveJpeg(thumb, tmp, 84L);
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(tmp, dst);
                        return true;
                    }
                    finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                }
            }
            catch { return false; }
        }

        public bool SaveThumbFromFile(string videoPath, string imageFile, bool requireUsable = false)
        {
            if (string.IsNullOrEmpty(imageFile) || !File.Exists(imageFile)) return false;
            try
            {
                using (var fs = new FileStream(imageFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var img = Image.FromStream(fs))
                    return SaveThumbFromBitmap(videoPath, img, requireUsable);
            }
            catch { return false; }
        }

        public Bitmap LoadThumbSafe(string videoPath, bool rejectDark = false)
        {
            string dst = ThumbPathFor(videoPath);
            if (string.IsNullOrEmpty(dst) || !File.Exists(dst)) return null;
            try
            {
                Bitmap bmp;
                using (var fs = new FileStream(dst, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var raw = Image.FromStream(fs))
                    bmp = new Bitmap(raw);
                if (rejectDark && !IsFrameUsable(bmp))
                {
                    bmp.Dispose();
                    try { File.Delete(dst); } catch { }
                    return null;
                }
                return bmp;
            }
            catch { return null; }
        }

        public async Task<Bitmap> EnsureThumbAsync(string videoPath, double positionHint, double durationHint, Func<string> findFfmpeg, CancellationToken ct)
        {
            if (!IsLocalVideoPath(videoPath) || ct.IsCancellationRequested) return null;
            var existing = LoadThumbSafe(videoPath, rejectDark: true);
            if (existing != null) return existing;

            // 1. Reuse existing ThumbCache PNG if already generated and non-black (zero ffmpeg cost)
            try
            {
                string cachedPng = ThumbCache.CachePathFor(videoPath);
                if (File.Exists(cachedPng))
                {
                    if (await Task.Run(() => SaveThumbFromFile(videoPath, cachedPng, requireUsable: true), ct).ConfigureAwait(false))
                        return LoadThumbSafe(videoPath);
                }
            }
            catch { }

            if (ct.IsCancellationRequested || !FileExists(videoPath)) return null;

            // 2. Probe up to 3 representative mid-video timestamps via ffmpeg, picking the first non-black 16:9 frame
            string ffmpeg = null;
            try { ffmpeg = findFfmpeg?.Invoke(); } catch { }
            if (string.IsNullOrEmpty(ffmpeg) || !File.Exists(ffmpeg)) return null;

            double[] probes = ProbeTimestamps(positionHint, durationHint);
            return await Task.Run(() =>
            {
                if (ct.IsCancellationRequested) return null;
                byte[] chosenJpg = null;
                byte[] fallbackJpg = null;
                foreach (double seek in probes)
                {
                    if (ct.IsCancellationRequested) return null;
                    byte[] jpg = ExtractKeyframeJpeg(ffmpeg, videoPath, seek, ct);
                    if (jpg == null) continue;
                    fallbackJpg = fallbackJpg ?? jpg;
                    try
                    {
                        using (var ms = new MemoryStream(jpg, false))
                        using (var img = Image.FromStream(ms))
                        using (var bmp = new Bitmap(img))
                        {
                            if (IsFrameUsable(bmp))
                            {
                                chosenJpg = jpg;
                                break;
                            }
                        }
                    }
                    catch { }
                }
                byte[] finalJpg = chosenJpg ?? fallbackJpg;
                if (finalJpg == null || ct.IsCancellationRequested) return null;
                try
                {
                    string dst = ThumbPathFor(videoPath);
                    Directory.CreateDirectory(thumbDir);
                    string tmp = dst + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                    try
                    {
                        File.WriteAllBytes(tmp, finalJpg);
                        if (File.Exists(dst)) File.Delete(dst);
                        File.Move(tmp, dst);
                    }
                    finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
                    return LoadThumbSafe(videoPath);
                }
                catch { return null; }
            }, ct).ConfigureAwait(false);
        }

        static byte[] ExtractKeyframeJpeg(string ffmpegExe, string videoPath, double seconds, CancellationToken ct)
        {
            try
            {
                string args = "-nostdin -hide_banner -loglevel error -hwaccel none -threads 1 " +
                    "-ss " + Math.Max(0, seconds).ToString("0.##", CultureInfo.InvariantCulture) + " -noaccurate_seek " +
                    "-i \"" + videoPath + "\" -an -sn -dn -frames:v 1 " +
                    "-vf \"scale=" + ThumbW + ":" + ThumbH + ":force_original_aspect_ratio=increase,crop=" + ThumbW + ":" + ThumbH + ",format=yuvj420p\" " +
                    "-q:v 4 -f image2pipe -vcodec mjpeg pipe:1";
                var psi = new ProcessStartInfo(ffmpegExe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                using (ct.Register(() => { try { if (!p.HasExited) { p.Kill(); p.WaitForExit(250); } } catch { } }))
                {
                    try { p.PriorityClass = ProcessPriorityClass.Idle; }
                    catch { try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { } }
                    var errTask = p.StandardError.ReadToEndAsync();
                    using (var ms = new MemoryStream())
                    {
                        p.StandardOutput.BaseStream.CopyTo(ms);
                        if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
                        if (p.ExitCode != 0) return null;
                        var data = ms.ToArray();
                        return data.Length > 256 && data[0] == 0xFF && data[1] == 0xD8 ? data : null;
                    }
                }
            }
            catch { return null; }
        }

        static Bitmap ResizeTo16x9(Image src, int targetW, int targetH)
        {
            var bmp = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Black);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                double srcAspect = src.Width / (double)Math.Max(1, src.Height);
                double dstAspect = targetW / (double)targetH;
                RectangleF srcRect;
                if (srcAspect > dstAspect)
                {
                    float cropW = (float)(src.Height * dstAspect);
                    srcRect = new RectangleF((src.Width - cropW) * 0.5f, 0, cropW, src.Height);
                }
                else
                {
                    float cropH = (float)(src.Width / dstAspect);
                    srcRect = new RectangleF(0, (src.Height - cropH) * 0.5f, src.Width, cropH);
                }
                g.DrawImage(src, new RectangleF(0, 0, targetW, targetH), srcRect, GraphicsUnit.Pixel);
            }
            return bmp;
        }

        static void SaveJpeg(Bitmap bmp, string path, long quality)
        {
            var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.MimeType == "image/jpeg");
            if (codec == null) { bmp.Save(path, ImageFormat.Jpeg); return; }
            using (var ep = new EncoderParameters(1))
            {
                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                bmp.Save(path, codec, ep);
            }
        }
    }
}
