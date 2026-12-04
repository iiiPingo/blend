using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    sealed class ClipBudget
    {
        public long LimitBytes;             // the picked size: the finished file must not be bigger
        public long TargetBytes;            // what the encoder aims for, under the limit
        public BitratePlan Bitrate;
        public ResolutionCap Cap;           // smaller picture when the bitrate is too low for the full one
        public string Error;
        public bool Ok => Error == null;
    }

    // "Copy clip" size and bitrate math (pure, tested).
    static class ClipMath
    {
        public const int Original = 0, DefaultPreset = 10;
        public static readonly int[] Presets = { 10, 25, 50, 100, 500, Original };
        public const double Headroom = 0.94;            // aim 6% under the limit: container overhead and bitrate swing
        public const int MinVideoKbps = 100;            // below this the picture isn't worth watching
        public const int MaxVideoKbps = 80000;
        const int LowAudioKbps = 64;

        public static bool IsPreset(int mb) => Array.IndexOf(Presets, mb) >= 0;
        public static string Label(int mb) => mb == Original ? "Original" : mb.ToString(CultureInfo.InvariantCulture) + " MB";
        public static string Stored(int mb) => mb == Original ? "original" : mb.ToString(CultureInfo.InvariantCulture);

        public static int Parse(string v)
        {
            if (string.Equals(v, "original", StringComparison.OrdinalIgnoreCase)) return Original;
            return int.TryParse(v, out int mb) && mb != Original && IsPreset(mb) ? mb : DefaultPreset;
        }

        public static string SizeText(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

        // shrink < 1 lowers the aim, used when a finished file still came out over the limit
        public static ClipBudget Budget(double durationSec, int mb, bool hasAudio, double sourceKbps = 0, double shrink = 1)
        {
            var b = new ClipBudget();
            if (mb <= 0 || !(durationSec > 0) || double.IsInfinity(durationSec))
            {
                b.Error = "Couldn't tell how long this clip is.";
                return b;
            }
            b.LimitBytes = mb * 1024L * 1024L;
            b.TargetBytes = (long)Math.Floor(b.LimitBytes * Headroom * Math.Max(0.05, Math.Min(1, shrink)));

            double totalKbps = b.TargetBytes * 8.0 / durationSec / 1000.0;
            int audio = !hasAudio ? 0 : totalKbps < 200 ? LowAudioKbps : totalKbps < 420 ? 96 : 128;
            double video = Math.Floor(totalKbps - audio);
            if (video < MinVideoKbps)
            {
                double longest = b.TargetBytes * 8.0 / 1000.0 / (MinVideoKbps + (hasAudio ? LowAudioKbps : 0));
                b.Error = "Too long for " + Label(mb) + " (" + BottomBar.Time(durationSec) + "). Trim to under " +
                    BottomBar.Time(Math.Floor(longest)) + (mb < 500 ? " or pick a bigger size." : " or pick Original.");
                return b;
            }

            // a short clip doesn't need hundreds of megabits just because the limit allows it
            double ceiling = sourceKbps > 0 ? Math.Min(MaxVideoKbps, Math.Max(4000, sourceKbps * 2)) : MaxVideoKbps;
            int videoKbps = (int)Math.Min(video, Math.Floor(ceiling));
            b.Bitrate = new BitratePlan
            {
                VideoKbps = videoKbps,
                AudioKbps = audio,
                TotalKbps = videoKbps + audio,
                TargetBytes = b.TargetBytes,
                IsTight = videoKbps < 140,
            };
            b.Cap = videoKbps < 600 ? ResolutionCap.P480 : videoKbps < 2000 ? ResolutionCap.P720 : videoKbps < 5000 ? ResolutionCap.P1080 : ResolutionCap.Original;
            return b;
        }

        public static ResolutionCap Tighter(ResolutionCap a, ResolutionCap b) =>
            a == ResolutionCap.Original ? b : b == ResolutionCap.Original ? a : (ResolutionCap)Math.Min((int)a, (int)b);
    }

    // The clips folder in %TEMP%. Nothing here throws.
    static class ClipFiles
    {
        public static readonly TimeSpan KeepFresh = TimeSpan.FromMinutes(10);   // another window or a chat upload may still need it
        public static Func<IList<string>> ClipboardFiles = ReadClipboard;         // tests replace this

        // null = the clipboard couldn't be read, so nothing is safe to delete
        static IList<string> ReadClipboard()
        {
            try
            {
                if (!Clipboard.ContainsFileDropList()) return new string[0];
                return Clipboard.GetFileDropList().Cast<string>().ToList();
            }
            catch (Exception ex) { Log.Crash(ex); return null; }
        }

        public static void Cleanup(string dir, IList<string> onClipboard, DateTime utcNow)
        {
            if (onClipboard == null) return;
            try
            {
                if (!Directory.Exists(dir)) return;
                // by name, so a differently spelled %TEMP% path can't lose the clip waiting to be pasted
                var keep = new HashSet<string>(onClipboard.Where(p => !string.IsNullOrEmpty(p)).Select(p => p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1)), StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.GetFiles(dir, "*.mp4"))
                {
                    try
                    {
                        if (keep.Contains(Path.GetFileName(file)) || utcNow - File.GetLastWriteTimeUtc(file) < KeepFresh) continue;
                        File.Delete(file);
                    }
                    catch { }       // in use: leave it for next time
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        // claims "<video name>.mp4" (or " (2)"...) as an empty file so two windows never pick the same one
        public static string Reserve(string dir, string sourcePath)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string stem = Path.GetFileNameWithoutExtension(sourcePath ?? "");
                if (string.IsNullOrWhiteSpace(stem)) stem = "clip";
                if (stem.Length > 100) stem = stem.Substring(0, 100).TrimEnd();
                for (int i = 1; i <= 500; i++)
                {
                    string path = Path.Combine(dir, stem + (i == 1 ? "" : " (" + i + ")") + ".mp4");
                    if (File.Exists(path)) continue;
                    try { new FileStream(path, FileMode.CreateNew, FileAccess.Write).Dispose(); return path; }
                    catch (IOException) when (File.Exists(path)) { }
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
            return null;
        }

        public static void Delete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
