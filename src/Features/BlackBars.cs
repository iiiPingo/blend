using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Blend
{
    struct CropRect
    {
        public int W, H, X, Y;
        public CropRect(int w, int h, int x, int y) { W = w; H = h; X = x; Y = y; }
        public string ToMpv() => W + "x" + H + "+" + X + "+" + Y;   // video-crop=WxH+X+Y
        public override string ToString() => ToMpv();
    }

    // Reads ffmpeg cropdetect output and picks the crop to use (pure, tested)
    static class CropDetect
    {
        static readonly Regex Line = new Regex(@"crop=(\d+):(\d+):(\d+):(\d+)");

        public static List<CropRect> Parse(string ffmpegOutput) =>
            Line.Matches(ffmpegOutput ?? "").Cast<Match>().Select(m => new CropRect(
                int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), int.Parse(m.Groups[4].Value))).ToList();

        // the most common rect over all samples; null when there are no real bars (or the samples disagree too much)
        public static CropRect? Pick(IEnumerable<CropRect> samples, int videoW, int videoH)
        {
            var list = samples.Where(r => r.W > 0 && r.H > 0).ToList();
            if (list.Count == 0 || videoW <= 0 || videoH <= 0) return null;
            var best = list.GroupBy(r => r.ToMpv()).OrderByDescending(g => g.Count()).ThenByDescending(g => g.First().W * g.First().H).First();
            if (best.Count() * 3 < list.Count) return null;            // under a third agree: a dark scene, not bars
            var r0 = best.First();
            if (videoW - r0.W < 8 && videoH - r0.H < 8) return null;   // nothing worth cutting
            if (r0.W < videoW / 3 || r0.H < videoH / 3) return null;   // a mostly black frame, not bars
            return r0;
        }

        // after cropping, fill the window when the shapes nearly match (cuts at most a sliver), else leave it.
        // 4:3 / narrower-than-1.5 content never zooms to fill, so subtitles at the bottom are never cut off.
        public static double Panscan(int cropW, int cropH, int winW, int winH)
        {
            if (cropW <= 0 || cropH <= 0 || winW <= 0 || winH <= 0) return 0;
            double a = cropW / (double)cropH, w = winW / (double)winH;
            if (a <= 1.5) return 0;
            return Math.Abs(a / w - 1) <= 0.15 ? 1 : 0;
        }

        public static string[] Times(double duration)
        {
            var t = duration > 30 ? new[] { duration * 0.2, duration * 0.5, duration * 0.8 } : new[] { 0.0, Math.Max(0, duration / 2) };
            return t.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)).ToArray();
        }

        public static string Args(string file, string time) =>
            "-hide_banner -nostats -ss " + time + " -i \"" + file + "\" -frames:v 24 -vf cropdetect=limit=0.094:round=2:reset=0 -an -sn -dn -f null -";
    }

    // The "Remove black bars" toggle: ffmpeg finds the bars once per file, mpv crops them (video-crop) and
    // fills the window when the shapes nearly match (panscan). Off puts everything back.
    sealed class BlackBars
    {
        readonly IPlayer player;
        readonly Func<Task<string>> findFfmpeg;
        readonly Dictionary<string, CropRect?> cache = new Dictionary<string, CropRect?>(StringComparer.OrdinalIgnoreCase);
        public bool On { get; private set; }
        public bool Busy { get; private set; }
        public CropRect? Current { get; private set; }
        public event Action Changed;
        // tests: skip ffmpeg
        public Func<string, double, Task<List<CropRect>>> SampleOverride = null;

        public BlackBars(IPlayer player, Func<Task<string>> findFfmpeg)
        {
            this.player = player;
            this.findFfmpeg = findFfmpeg;
        }

        // returns a short message for the toast (null when nothing to say)
        public async Task<string> SetAsync(bool on, int winW, int winH)
        {
            On = on;
            if (!on) { Clear(); Changed?.Invoke(); return null; }
            Changed?.Invoke();
            return await ApplyForCurrentAsync(winW, winH);
        }

        // called on toggle and on every new file while On
        public async Task<string> ApplyForCurrentAsync(int winW, int winH)
        {
            var st = player.State;
            string file = st.Path;
            if (!On || string.IsNullOrEmpty(file)) return null;
            if (!cache.TryGetValue(file, out CropRect? rect))
            {
                int vw = int.TryParse(player.Get("video-params/w"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int pw) && pw > 0 ? pw : st.VideoW;
                int vh = int.TryParse(player.Get("video-params/h"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ph) && ph > 0 ? ph : st.VideoH;
                if (vw <= 0 || vh <= 0) return null;   // video dimensions not ready yet: don't cache null
                Busy = true; Changed?.Invoke();
                try
                {
                    var samples = await Sample(file, st.Duration);
                    rect = CropDetect.Pick(samples, vw, vh);
                    cache[file] = rect;
                }
                catch (Exception ex) { Log.Crash(ex); Busy = false; Changed?.Invoke(); return "Couldn't check for black bars"; }
                Busy = false;
            }
            if (!On || player.State.Path != file) return null;   // turned off or moved on meanwhile
            Current = rect;
            if (rect.HasValue)
            {
                player.Set("video-crop", rect.Value.ToMpv());
                player.Set("panscan", CropDetect.Panscan(rect.Value.W, rect.Value.H, winW, winH).ToString(CultureInfo.InvariantCulture));
            }
            else Clear();
            Changed?.Invoke();
            return rect.HasValue ? null : "No black bars in this video";
        }

        // window resized or fullscreen toggled: re-apply both crop and panscan
        public void Refit(int winW, int winH)
        {
            if (!On || !Current.HasValue) return;
            player.Set("video-crop", Current.Value.ToMpv());
            player.Set("panscan", CropDetect.Panscan(Current.Value.W, Current.Value.H, winW, winH).ToString(CultureInfo.InvariantCulture));
        }

        public void ResetForFile() => Clear();

        public async Task<CropRect?> DetectForFileAsync(string file, double duration, int videoW, int videoH)
        {
            if (string.IsNullOrEmpty(file)) return null;
            if (cache.TryGetValue(file, out CropRect? cached)) return cached;
            var samples = await Sample(file, duration);
            var picked = CropDetect.Pick(samples, videoW, videoH);
            cache[file] = picked;
            return picked;
        }

        void Clear()
        {
            Current = null;
            player.Set("video-crop", "");
            player.Set("panscan", "0");
        }

        async Task<List<CropRect>> Sample(string file, double duration)
        {
            if (SampleOverride != null) return await SampleOverride(file, duration);
            string ffmpeg = await findFfmpeg();
            if (ffmpeg == null) throw new InvalidOperationException("no ffmpeg");
            var runs = CropDetect.Times(duration).Select(t => Task.Run(() => RunFfmpeg(ffmpeg, CropDetect.Args(file, t)))).ToArray();
            var outs = await Task.WhenAll(runs);
            return outs.SelectMany(CropDetect.Parse).ToList();
        }

        static string RunFfmpeg(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } }
                return err.Wait(2000) ? err.Result : "";
            }
        }
    }
}
