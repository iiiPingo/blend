using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    // Matches external subtitles in the video's folder or common subtitle subfolders by episode number
    // when mpv's own fuzzy auto-load didn't load anything (pure matching logic, tested).
    static class SubtitleMatcher
    {
        public static readonly string[] SubFolders = { "Subs", "subs", "Subtitles", "subtitles", "Sub", "sub" };
        public static readonly string[] MatchExts = { ".ass", ".srt", ".vtt" };

        static readonly Regex RxSeasonEp = new Regex(@"(?:^|[\s._\-\[\(])S\d{1,2}\s*E(\d{1,4})(?=$|[\s._\-\]\),v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTimesEp = new Regex(@"(?:^|[\s._\-\[\(])\d{1,2}x(\d{1,4})(?=$|[\s._\-\]\),v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxEpWord = new Regex(@"(?:^|[\s._\-\[\(])(?:Ep\.?|Episode)\s*(\d{1,4})(?=$|[\s._\-\]\),v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxDashEp = new Regex(@"\s+-\s+(\d{1,4})(?:v\d+)?(?=$|[\s._\-\[\(\]])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxLangSuffix = new Regex(@"[._\-](?:en|eng|ar|ara|ja|jpn|fr|fre|fra|de|ger|deu|es|spa|it|ita|pt|por|ru|rus|ko|kor|zh|chi|zho|id|ind|tr|tur|pl|pol|nl|dut|nld|vi|vie|th|tha|hi|hin|forced|sdh|cc|signs?)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBareNum = new Regex(@"^\s*(\d{1,4})(?:v\d+)?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBracketEp = new Regex(@"\[(\d{1,4})\](?!p|fps|bit)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxLeadGroup = new Regex(@"^\s*\[[^\]]+\]\s*", RegexOptions.Compiled);
        static readonly Regex RxTechTags = new Regex(@"\s*[\[\(](?:[^\]\)]*(?:1080p|720p|480p|2160p|4K|BD|BluRay|WEB-DL|WEBRip|HDTV|x264|x265|H\.?264|H\.?265|HEVC|AV1|10bit|8bit|AAC|FLAC|OPUS|Dual[- ]?Audio|Multi[- ]?Subs?|[0-9A-Fa-f]{8})[^\]\)]*)[\]\)]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBareTech = new Regex(@"\b(?:1080p|720p|480p|2160p|BluRay|WEB-DL|WEBRip|HDTV|x264|x265|HEVC|10bit|8bit|FLAC|AAC|OPUS)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTrailNum = new Regex(@"(?:^|[\s._\-])(\d{1,4})(?:v\d+)?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static bool IsBadNumber(int n) => n <= 0 || n == 480 || n == 720 || n == 1080 || n == 2160 || (n >= 1900 && n <= 2099);

        public static bool IsSupportedExt(string path)
        {
            string ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return MatchExts.Contains(ext);
        }

        public static int? EpisodeNumber(string pathOrName)
        {
            string stem = Path.GetFileNameWithoutExtension(pathOrName ?? "");
            if (string.IsNullOrWhiteSpace(stem)) return null;

            Match m;
            if ((m = RxSeasonEp.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int sEp) && sEp > 0) return sEp;
            if ((m = RxTimesEp.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int xEp) && xEp > 0) return xEp;
            if ((m = RxEpWord.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int wEp) && wEp > 0) return wEp;
            if ((m = RxDashEp.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int dEp) && !IsBadNumber(dEp)) return dEp;

            // strip trailing language / tag suffixes (e.g. "05.en", "05_eng") for bare-number subtitle names
            string bare = stem.Trim();
            while (RxLangSuffix.IsMatch(bare)) bare = RxLangSuffix.Replace(bare, "").Trim();
            if ((m = RxBareNum.Match(bare)).Success && int.TryParse(m.Groups[1].Value, out int bEp) && !IsBadNumber(bEp)) return bEp;

            if ((m = RxBracketEp.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int brEp) && !IsBadNumber(brEp)) return brEp;

            // fallback: strip group and tech tags, then look for a trailing episode number (e.g. "Show_05", "Show 05")
            string clean = RxLeadGroup.Replace(bare, " ");
            clean = RxTechTags.Replace(clean, " ");
            clean = RxBareTech.Replace(clean, " ").Trim(' ', '-', '.', '_');
            if ((m = RxTrailNum.Match(clean)).Success && int.TryParse(m.Groups[1].Value, out int tEp) && !IsBadNumber(tEp)) return tEp;

            return null;
        }

        // Returns the matching subtitle path only when exactly one candidate shares the video's episode number.
        public static string MatchUnique(string videoPath, IEnumerable<string> candidates)
        {
            if (string.IsNullOrEmpty(videoPath) || candidates == null) return null;
            int? ep = EpisodeNumber(videoPath);
            if (!ep.HasValue) return null;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var matches = new List<string>();
            foreach (var f in candidates)
            {
                if (string.IsNullOrEmpty(f) || !IsSupportedExt(f)) continue;
                string key;
                try { key = Path.GetFullPath(f); } catch { key = f; }
                if (!seen.Add(key)) continue;
                if (EpisodeNumber(f) == ep.Value) matches.Add(f);
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        public static string FindForVideo(string videoPath)
        {
            if (string.IsNullOrEmpty(videoPath)) return null;
            try
            {
                string dir = Path.GetDirectoryName(videoPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

                var dirs = new List<string>();
                var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void AddDir(string d)
                {
                    if (string.IsNullOrEmpty(d)) return;
                    string full;
                    try { full = Path.GetFullPath(d); } catch { full = d; }
                    if (seenDirs.Add(full) && Directory.Exists(full)) dirs.Add(full);
                }
                AddDir(dir);
                foreach (var sub in SubFolders) AddDir(Path.Combine(dir, sub));

                var files = new List<string>();
                foreach (var d in dirs)
                {
                    try { files.AddRange(Directory.EnumerateFiles(d)); } catch { }
                }
                return MatchUnique(videoPath, files);
            }
            catch (Exception ex) { Log.Crash(ex); return null; }
        }
    }
}
