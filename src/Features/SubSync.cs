using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    // Auto subtitle sync, the pure part (tested): when people talk in the audio, against when the subtitles say
    // someone is talking. Both become on/off tracks on one 50 ms grid; the shift where they line up best is the
    // subtitle delay. Applied through mpv's sub-delay only, the subtitle file is never touched.
    static class SubSync
    {
        public const int SampleRate = 8000;              // what ffmpeg is asked for: mono, 16-bit
        public const double Frame = 0.05;                // 50 ms steps
        public const double MaxShift = 15;               // look this far either way
        public const double MaxSeconds = 900;            // only the first 15 minutes are read
        public const double MinOffset = 0.25;            // smaller than this is already in sync
        public const double MinPeak = 0.12, MinZ = 5, MinLead = 0.04;   // how sure it has to be
        public const double LongestCue = 12;             // cues longer than this are notes or signs, not speech
        public const double StreamSeconds = 180;         // a stream is only listened to for this long, never scanned whole
        public const double StreamMinSeconds = 60;       // less audio than this is too little to be sure of anything

        public struct Interval
        {
            public double Start, End;
            public Interval(double start, double end) { Start = start; End = end; }
            public override string ToString() => Start.ToString("0.00", CultureInfo.InvariantCulture) + "-" + End.ToString("0.00", CultureInfo.InvariantCulture);
        }

        public enum Outcome { Synced, InSync, LooksInSync, NoMatch }

        public sealed class Result
        {
            public double Offset;          // seconds to delay the subtitles by (+ later, - earlier)
            public double Peak;            // correlation at the best shift
            public double Z;               // how far the best shift stands above all the others
            public double Lead;            // best minus the best shift at least 2.5s away
            public string Reason;          // plain reason when detection couldn't run or had no signal
            public bool Confident => Peak >= MinPeak && Z >= MinZ && Lead >= MinLead;
            public bool LooksInSync => !Confident && Math.Abs(Offset) < 0.5 && Peak >= 0.06 && Z >= 3.0 && Lead >= 0.015;
            public Outcome Outcome => Confident ? (Math.Abs(Offset) < MinOffset ? Outcome.InSync : Outcome.Synced) : (LooksInSync ? Outcome.LooksInSync : Outcome.NoMatch);
            public override string ToString() => string.Format(CultureInfo.InvariantCulture, "offset {0:0.00}s peak {1:0.000} z {2:0.0} lead {3:0.000}{4}", Offset, Peak, Z, Lead, string.IsNullOrEmpty(Reason) ? "" : " (" + Reason + ")");
        }

        public static string OffsetText(double sec) => (sec >= 0 ? "+" : "-") + Math.Abs(sec).ToString("0.0", CultureInfo.InvariantCulture) + "s";

        public static string Message(Result r)
        {
            if (r == null) return "Could not detect subtitle offset";
            switch (r.Outcome)
            {
                case Outcome.Synced: return "Synced subtitles (" + OffsetText(r.Offset) + ")";
                case Outcome.InSync: return "Subtitles already in sync";
                case Outcome.LooksInSync: return "Subtitles already look in sync";
                default: return !string.IsNullOrEmpty(r.Reason) ? r.Reason : "Could not detect subtitle offset";
            }
        }

        // what to do with a result, given the sub-delay already set: the new delay, or null to leave it alone.
        // The offset is measured against the file's own times, so it replaces the delay rather than adding to it.
        public static double? Decide(Result r, double current, out string message)
        {
            if (r == null) { message = "Could not detect subtitle offset"; return null; }
            if (!r.Confident)
            {
                if (Math.Abs(r.Offset - current) < 0.5 && r.Peak >= 0.06 && r.Z >= 3.0 && r.Lead >= 0.015)
                {
                    message = "Subtitles already look in sync";
                    return null;
                }
                message = !string.IsNullOrEmpty(r.Reason) ? r.Reason : "Could not detect subtitle offset";
                return null;
            }
            if (Math.Abs(r.Offset - current) < MinOffset) { message = "Subtitles already in sync"; return null; }
            double target = Math.Abs(r.Offset) < MinOffset ? 0 : r.Offset;
            message = Math.Abs(target) < 0.0005 ? "Synced subtitles (back to 0.0s)" : "Synced subtitles (" + OffsetText(target) + ")";
            return target;
        }

        // ------------------------------------------------------------ subtitles: when someone is talking
        static readonly Regex Cue = new Regex(@"^\s*((?:\d+:)?\d{1,2}:\d{1,2}[,.]\d{1,3})\s*-->\s*((?:\d+:)?\d{1,2}:\d{1,2}[,.]\d{1,3})", RegexOptions.Compiled);
        static readonly Regex Tags = new Regex(@"<[^>]*>|\{[^}]*\}", RegexOptions.Compiled);
        static readonly Regex SignStyle = new Regex(@"\bsigns?\b|\bsongs?\b|lyric|karaoke|kfx|\bop\b|\bed\b|opening|ending|\btitle\b|\bnote\b|insert|\blogo\b|eyecatch|\bscreen\b|\bcaption\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex Drawing = new Regex(@"\\p[1-9]|\\pos\(|\\move\(|\\org\(|\\k[fo]?\d", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // .ass / .ssa, or .srt / .vtt (told apart by what is inside, not by the name)
        public static List<Interval> Intervals(string text)
        {
            if (string.IsNullOrEmpty(text)) return new List<Interval>();
            bool ass = text.IndexOf("[Events]", StringComparison.OrdinalIgnoreCase) >= 0 || Regex.IsMatch(text, @"^\s*Dialogue\s*:", RegexOptions.Multiline);
            return Merge(ass ? Ass(text) : Cues(text));
        }

        // .srt and .vtt: a timing line, then its text up to a blank line
        static IEnumerable<Interval> Cues(string text)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var m = Cue.Match(lines[i]);
                if (!m.Success) continue;
                double a = Time(m.Groups[1].Value), b = Time(m.Groups[2].Value);
                var body = new List<string>();
                while (i + 1 < lines.Length && lines[i + 1].Trim().Length > 0 && !Cue.IsMatch(lines[i + 1])) body.Add(lines[++i]);
                if (b > a && Speech(string.Join(" ", body))) yield return new Interval(a, b);
            }
        }

        // .ass: Dialogue lines through the [Events] Format, leaving out signs, songs and drawings
        static IEnumerable<Interval> Ass(string text)
        {
            int start = 1, end = 2, style = 3, name = 4, txt = 9, fields = 10;
            foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
                {
                    var f = line.Substring(7).Split(',').Select(x => x.Trim().ToLowerInvariant()).ToList();
                    if (f.Contains("start") && f.Contains("text"))
                    {
                        start = f.IndexOf("start"); end = f.IndexOf("end"); style = f.IndexOf("style"); name = f.IndexOf("name"); txt = f.IndexOf("text"); fields = f.Count;
                    }
                    continue;
                }
                if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = line.Substring(9).Split(new[] { ',' }, fields);
                if (parts.Length < fields || end < 0) continue;
                string st = style >= 0 ? parts[style] : "", nm = name >= 0 ? parts[name] : "", body = parts[txt];
                if (SignStyle.IsMatch(st) || SignStyle.IsMatch(nm) || Drawing.IsMatch(body)) continue;
                double a = Time(parts[start]), b = Time(parts[end]);
                if (b > a && Speech(body.Replace("\\N", " ").Replace("\\n", " "))) yield return new Interval(a, b);
            }
        }

        // real words, not "[music]", "♪ ... ♪" or an empty line
        static bool Speech(string body)
        {
            string t = Tags.Replace(body ?? "", "").Trim();
            if (t.Length == 0) return false;
            if (t.IndexOf('♪') >= 0 || t.IndexOf('♫') >= 0) return false;
            string bare = Regex.Replace(t, @"\[[^\]]*\]|\([^)]*\)", "").Trim(' ', '-', '.', ',');
            return bare.Length > 0;
        }

        // 1:02:03,456 / 02:03.456 / 0:02:03.45
        public static double Time(string s)
        {
            s = (s ?? "").Trim().Replace(',', '.');
            var p = s.Split(':');
            double sec = 0;
            foreach (var x in p)
            {
                if (!double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return -1;
                sec = sec * 60 + v;
            }
            return sec;
        }

        // sorted, overlaps joined, overlong cues left out
        static List<Interval> Merge(IEnumerable<Interval> all)
        {
            var list = all.Where(i => i.Start >= 0 && i.End - i.Start <= LongestCue).OrderBy(i => i.Start).ToList();
            var outp = new List<Interval>();
            foreach (var i in list)
            {
                if (outp.Count > 0 && i.Start <= outp[outp.Count - 1].End)
                {
                    var last = outp[outp.Count - 1];
                    outp[outp.Count - 1] = new Interval(last.Start, Math.Max(last.End, i.End));
                }
                else outp.Add(i);
            }
            return outp;
        }

        public static double[] Mask(IList<Interval> intervals, int frames)
        {
            var m = new double[frames];
            foreach (var i in intervals)
            {
                int a = Math.Max(0, (int)Math.Round(i.Start / Frame)), b = Math.Min(frames, (int)Math.Round(i.End / Frame));
                for (int k = a; k < b; k++) m[k] = 1;
            }
            return m;
        }

        // ------------------------------------------------------------ audio: when it is loud enough to be talking
        // RMS per 50 ms of 16-bit little-endian mono
        public static double[] Envelope(byte[] pcm, int count, int rate = SampleRate)
        {
            int per = Math.Max(1, (int)Math.Round(rate * Frame));
            int samples = Math.Min(count, pcm?.Length ?? 0) / 2;
            var env = new double[samples / per];
            for (int f = 0; f < env.Length; f++)
            {
                double sum = 0;
                int o = f * per * 2;
                for (int i = 0; i < per; i++)
                {
                    short v = (short)(pcm[o + i * 2] | (pcm[o + i * 2 + 1] << 8));
                    sum += (double)v * v;
                }
                env[f] = Math.Sqrt(sum / per);
            }
            return env;
        }

        // adaptive voice detection: in decibels, a threshold between the quiet floor and the loud level of this
        // file, then short gaps filled and single blips dropped
        public static double[] Voice(double[] env)
        {
            var mask = new double[env.Length];
            if (env.Length == 0) return mask;
            var db = env.Select(e => 20 * Math.Log10(e + 1)).ToArray();
            var sorted = db.OrderBy(x => x).ToArray();
            double floor = sorted[(int)(sorted.Length * 0.15)], loud = sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.95))];
            if (loud - floor < 3) return mask;                                   // flat: silence, or one steady noise
            double cut = floor + (loud - floor) * 0.4;
            for (int i = 0; i < db.Length; i++) mask[i] = db[i] >= cut ? 1 : 0;
            // fill gaps up to 200 ms between words
            int lastOn = -100;
            for (int i = 0; i < mask.Length; i++)
            {
                if (mask[i] == 0) continue;
                if (i - lastOn > 1 && i - lastOn <= 4) for (int k = lastOn + 1; k < i; k++) mask[k] = 1;
                lastOn = i;
            }
            // a lone 50 ms blip is a click, not a voice
            for (int i = 1; i < mask.Length - 1; i++) if (mask[i] == 1 && mask[i - 1] == 0 && mask[i + 1] == 0) mask[i] = 0;
            return mask;
        }

        // ------------------------------------------------------------ the shift where they line up best
        // voice[i] against subs[i - k]: a positive k means the subtitles have to come k frames later
        public static Result Correlate(double[] voice, double[] subs, double maxShift = MaxShift)
        {
            int n = Math.Min(voice.Length, subs.Length);
            int K = (int)Math.Round(maxShift / Frame);
            if (n < 4 * K / 3 || n < 200) return null;
            var r = new double[2 * K + 1];
            for (int k = -K; k <= K; k++)
            {
                int a = Math.Max(0, k), b = Math.Min(n, n + k);
                int len = b - a;
                double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0;
                for (int i = a; i < b; i++)
                {
                    double x = voice[i], y = subs[i - k];
                    sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y;
                }
                double vx = sxx - sx * sx / len, vy = syy - sy * sy / len;
                r[k + K] = vx <= 1e-9 || vy <= 1e-9 ? 0 : (sxy - sx * sy / len) / Math.Sqrt(vx * vy);
            }
            int best = 0;
            for (int i = 1; i < r.Length; i++) if (r[i] > r[best]) best = i;
            // the spread of every shift at least 2.5 seconds from the best (typical 2-4s dialogue lines make the peak
            // shoulder wider than 1s, which would otherwise crush Lead and Z on anime with background music)
            int away = (int)Math.Round(2.5 / Frame);
            var rest = r.Where((x, i) => Math.Abs(i - best) >= away).ToArray();
            double mean = rest.Length > 0 ? rest.Average() : 0;
            double sd = rest.Length > 1 ? Math.Sqrt(rest.Select(x => (x - mean) * (x - mean)).Average()) : 0;
            double second = double.MinValue;
            for (int i = 0; i < r.Length; i++) if (Math.Abs(i - best) >= away && r[i] > second) second = r[i];
            // between two steps: fit a parabola through the peak and its neighbours
            double frac = 0;
            if (best > 0 && best < r.Length - 1)
            {
                double l = r[best - 1], c = r[best], h = r[best + 1], d = l - 2 * c + h;
                if (d < 0) frac = Math.Max(-0.5, Math.Min(0.5, 0.5 * (l - h) / d));
            }
            return new Result
            {
                Offset = Math.Round((best - K + frac) * Frame, 3),
                Peak = r[best],
                Z = sd > 1e-9 ? (r[best] - mean) / sd : 0,
                Lead = second == double.MinValue ? r[best] : r[best] - second,
            };
        }

        // the whole thing from raw pieces
        public static Result Detect(byte[] pcm, int count, string subtitleText)
        {
            var voice = Voice(Envelope(pcm, count));
            var cues = Intervals(subtitleText);
            if (voice.Length == 0 || cues.Count < 5) return null;
            return Correlate(voice, Mask(cues, voice.Length));
        }

        // same as Detect, but returns a plain reason when the track has too little dialogue or speech
        public static Result DetectDetailed(byte[] pcm, int count, string subtitleText) => DetectCues(pcm, count, Intervals(subtitleText));

        // the cues' times count from where the audio starts
        public static Result DetectCues(byte[] pcm, int count, IList<Interval> cues)
        {
            if (cues == null || cues.Count < 5) return new Result { Reason = "Not enough dialogue lines in this subtitle track" };
            var voice = Voice(Envelope(pcm, count));
            if (voice.Length == 0 || !voice.Any(v => v > 0)) return new Result { Reason = "No speech found in this audio track" };
            return Correlate(voice, Mask(cues, voice.Length));
        }

        // ------------------------------------------------------------ streams: one short window of audio
        // Where to start listening: around where you are, or at the first line when the video has only just started.
        // cues is null when they aren't known yet (a track inside the stream).
        public static double StreamWindowStart(IList<Interval> cues, double position, double duration)
        {
            double start = position > 5 ? position - StreamSeconds / 2
                : cues != null && cues.Count > 0 ? cues[0].Start - 10 : 0;
            if (duration > 0) start = Math.Min(start, duration - StreamSeconds);
            return Math.Floor(Math.Max(0, start));
        }

        // the cues that fall inside the window, with times counted from its start
        public static List<Interval> InWindow(IEnumerable<Interval> cues, double start, double length = StreamSeconds) =>
            cues.Where(c => c.End > start && c.Start < start + length)
                .Select(c => new Interval(Math.Max(0, c.Start - start), Math.Min(length, c.End - start))).ToList();
    }
}
