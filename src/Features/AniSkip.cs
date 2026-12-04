using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class ParsedEpisode
    {
        public string Title;
        public int? Season;
        public int? Episode;
    }

    sealed class JikanCandidate
    {
        public int MalId;
        public string Title;
        public string TitleEnglish;
        public string TitleJapanese;
        public List<string> Synonyms = new List<string>();
        public string Type;
        public int? Episodes;
    }

    // Minimal zero-dependency JSON parser for Jikan and AniSkip responses.
    static class MiniJson
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int i = 0;
            try { return ReadValue(json, ref i); }
            catch { return null; }
        }

        static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object ReadValue(string s, ref int i)
        {
            Skip(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ReadObject(s, ref i);
            if (c == '[') return ReadArray(s, ref i);
            if (c == '"') return ReadString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            return ReadNumber(s, ref i);
        }

        static Dictionary<string, object> ReadObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            i++; // '{'
            while (i < s.Length)
            {
                Skip(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; return d; }
                string key = ReadString(s, ref i);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                d[key ?? ""] = ReadValue(s, ref i);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                break;
            }
            return d;
        }

        static List<object> ReadArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // '['
            while (i < s.Length)
            {
                Skip(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; return list; }
                list.Add(ReadValue(s, ref i));
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return list; }
                break;
            }
            return list;
        }

        static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            { sb.Append((char)code); i += 4; }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static double ReadNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && ("-0123456789.eE+".IndexOf(s[i]) >= 0)) i++;
            string raw = s.Substring(start, i - start);
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
        }

        public static string Str(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as string : null;

        public static double Num(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) && v is double n ? n : 0;

        public static bool Bool(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) && v is bool b && b;

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as Dictionary<string, object> : null;

        public static List<object> Arr(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as List<object> : null;
    }

    // Looks up intro (OP) and outro (ED) timestamps online via AniList GraphQL (primary, Jikan fallback) + AniSkip v2.
    // Always off by default; chapters always take priority; silent on offline, timeout or ambiguous title.
    sealed class AniSkipService
    {
        public const string UserAgent = "Blend/1.1 (https://github.com/iiiPingo/blend)";
        public const string AniListUrl = "https://graphql.anilist.co";
        public const int TimeoutMs = 4500;
        public const int DebounceMs = 750;

        const string AniListGraphQl =
            "query ($s: String) { Page(perPage: 5) { media(search: $s, type: ANIME) { idMal format episodes title { romaji english native } synonyms } } }";

        readonly string cachePath;
        readonly ConcurrentDictionary<string, int?> memCache = new ConcurrentDictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        readonly object fileGate = new object();

        // Test seams for HTTP fetches (GET and GraphQL POST)
        public Func<string, CancellationToken, string> FetchOverride { get; set; }
        public Func<string, string, CancellationToken, string> PostOverride { get; set; }

        public AniSkipService(string cacheFilePath)
        {
            cachePath = cacheFilePath;
            LoadCache();
        }

        // ---------------------------------------------------------------- filename parser (pure, tested)
        static readonly Regex RxLeadBracket = new Regex(@"^\s*(?:\[[^\]]+\]|\([^\)]+\))\s*", RegexOptions.Compiled);
        static readonly Regex RxLeadSite = new Regex(@"^\s*AnimePahe\s+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxAnyBracket = new Regex(@"\s*[\[\(][^\]\)]*[\]\)]", RegexOptions.Compiled);
        static readonly Regex RxSeasonEp = new Regex(@"(?:^|[\s.\-])S(\d{1,2})\s*E(\d{1,4})(?:\s*v\d+)?(?=$|[\s.\-\[\(])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxDashEp = new Regex(@"\s+-\s+(?:(?:E(?=\d)|Ep\.?\s*|Episode\s*))?(\d{1,4})(?:\s*v\d+)?(?=$|[\s.\-\[\(])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxEpWord = new Regex(@"(?:^|[\s.\-])(?:E(?=\d)|Ep\.?|Episode)\s*(\d{1,4})(?:\s*v\d+)?(?=$|[\s.\-\[\(])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTrailEp = new Regex(@"(?:^|[\s.\-])(\d{1,4})(?:\s*v\d+)?\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTechCut = new Regex(@"\b(?:2160p|1080p|720p|480p|4K|UHD|BluRay|BDRip|BD|WEB-DL|WEBRip|HDTV|NF|CR|AMZN|DSNP|H\.?265|H\.?264|HEVC|AVC|AV1|x265|x264|10bit|8bit|HDR10\+?|HDR|DV|DoVi|DDP\d\.\d|AAC|FLAC|OPUS|Dual[\s._-]?Audio|Multi[\s._-]?Subs?)\b.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSeasonSuffix = new Regex(@"(?:\s*[-:]\s*|\s+)(?:Season\s*(\d{1,2})|S(\d{1,2})|(\d{1,2})(?:nd|rd|th)\s+Season)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSeasonOnlyFolder = new Regex(@"^(?:Season\s*(\d{1,2})|S(\d{1,2})|(\d{1,2})(?:nd|rd|th)\s+Season)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSeasonWord = new Regex(@"\b(?:Season\s*(\d{1,2})|S(\d{1,2})|(\d{1,2})(?:nd|rd|th)\s+Season)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static bool IsBadEp(int n) => n <= 0 || n == 480 || n == 720 || n == 1080 || n == 2160 || (n >= 1900 && n <= 2099);

        static int? ReadSeasonGroup(Match m)
        {
            for (int g = 1; g <= 3; g++)
                if (m.Groups[g].Success && int.TryParse(m.Groups[g].Value, out int v) && v > 0) return v;
            return null;
        }

        static string CleanTitle(string raw, ref int? season)
        {
            string t = (raw ?? "").Trim();
            while (RxLeadBracket.IsMatch(t)) t = RxLeadBracket.Replace(t, "").Trim();
            t = t.Replace('_', ' ');
            t = RxLeadSite.Replace(t, "").Trim();
            t = RxAnyBracket.Replace(t, " ");
            t = RxTechCut.Replace(t, " ");
            if (t.Contains(".") && !t.Contains(" ")) t = t.Replace('.', ' ');
            else t = Regex.Replace(t, @"(?<=\w)\.(?=\w)", " ");
            t = Regex.Replace(t, @"\s+", " ").Trim(' ', '-', '.', ':');

            Match sm;
            while ((sm = RxSeasonSuffix.Match(t)).Success)
            {
                int? sv = ReadSeasonGroup(sm);
                if (!season.HasValue && sv.HasValue && sv.Value > 1) season = sv.Value;
                t = t.Substring(0, sm.Index).Trim(' ', '-', '.', ':');
            }
            if (!season.HasValue && (sm = RxSeasonWord.Match(t)).Success)
            {
                int? sv = ReadSeasonGroup(sm);
                if (sv.HasValue && sv.Value > 1) season = sv.Value;
            }
            return t;
        }

        public static ParsedEpisode ParseFileName(string pathOrName)
        {
            string stem = Path.GetFileNameWithoutExtension(pathOrName ?? "") ?? "";
            stem = stem.Trim();
            if (stem.Length == 0) return new ParsedEpisode { Title = "" };

            // Strip leading release group tags like [SubsPlease] or [Erai-raws], then normalize underscores before regexes
            while (RxLeadBracket.IsMatch(stem)) stem = RxLeadBracket.Replace(stem, "").Trim();
            stem = stem.Replace('_', ' ');
            stem = RxLeadSite.Replace(stem, "").Trim();

            int? season = null, ep = null;
            int cutAt = stem.Length;

            Match m;
            if ((m = RxSeasonEp.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int s1) && int.TryParse(m.Groups[2].Value, out int e1) && e1 > 0)
            {
                season = s1; ep = e1; cutAt = m.Index;
            }
            else if ((m = RxDashEp.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int e2) && !IsBadEp(e2))
            {
                ep = e2; cutAt = m.Index;
            }
            else if ((m = RxEpWord.Match(stem)).Success && int.TryParse(m.Groups[1].Value, out int e3) && !IsBadEp(e3))
            {
                ep = e3; cutAt = m.Index;
            }

            string title = stem.Substring(0, Math.Max(0, cutAt));
            title = RxAnyBracket.Replace(title, " ");
            title = RxTechCut.Replace(title, " ");

            // If episode wasn't found yet, try trailing number after stripping tags
            if (!ep.HasValue)
            {
                string cleaned = title.Trim(' ', '-', '_', '.');
                if ((m = RxTrailEp.Match(cleaned)).Success && int.TryParse(m.Groups[1].Value, out int e4) && !IsBadEp(e4))
                {
                    ep = e4;
                    title = cleaned.Substring(0, m.Index);
                }
            }

            title = CleanTitle(title, ref season);

            // Bare filename fallback (e.g. C:\Anime\Show Name\S01E01.mkv or ...\Show Name\Season 2\S02E01.mkv)
            if (title.Length < 2 && !string.IsNullOrEmpty(pathOrName))
            {
                string dir = null;
                try { dir = Path.GetDirectoryName(pathOrName); } catch { }
                for (int depth = 0; depth < 2 && !string.IsNullOrEmpty(dir); depth++)
                {
                    string folder = Path.GetFileName(dir)?.Trim() ?? "";
                    if (folder.Length == 0) break;
                    var sm = RxSeasonOnlyFolder.Match(folder);
                    if (sm.Success)
                    {
                        int? sv = ReadSeasonGroup(sm);
                        if (!season.HasValue && sv.HasValue && sv.Value > 1) season = sv.Value;
                        try { dir = Path.GetDirectoryName(dir); } catch { break; }
                        continue;
                    }
                    string candidate = CleanTitle(folder, ref season);
                    if (candidate.Length >= 2) { title = candidate; break; }
                    try { dir = Path.GetDirectoryName(dir); } catch { break; }
                }
            }

            return new ParsedEpisode { Title = title, Season = season, Episode = ep };
        }

        // ---------------------------------------------------------------- AniList + Jikan parsing (pure, tested)
        public static List<JikanCandidate> ParseAniListResults(string json)
        {
            var list = new List<JikanCandidate>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            var data = MiniJson.Obj(root, "data");
            var page = MiniJson.Obj(data, "Page");
            var media = MiniJson.Arr(page, "media");
            if (media == null) return list;
            foreach (var item in media)
            {
                var o = item as Dictionary<string, object>;
                if (o == null) continue;
                int id = (int)Math.Round(MiniJson.Num(o, "idMal"));
                if (id <= 0) continue;
                var titleObj = MiniJson.Obj(o, "title");
                int eps = (int)Math.Round(MiniJson.Num(o, "episodes"));
                var cand = new JikanCandidate
                {
                    MalId = id,
                    Title = MiniJson.Str(titleObj, "romaji"),
                    TitleEnglish = MiniJson.Str(titleObj, "english"),
                    TitleJapanese = MiniJson.Str(titleObj, "native"),
                    Type = MiniJson.Str(o, "format"),
                    Episodes = eps > 0 ? (int?)eps : null,
                };
                var syns = MiniJson.Arr(o, "synonyms");
                if (syns != null)
                    foreach (var sy in syns)
                        if (sy is string st && !string.IsNullOrWhiteSpace(st)) cand.Synonyms.Add(st);
                list.Add(cand);
            }
            return list;
        }

        public static List<JikanCandidate> ParseJikanResults(string json)
        {
            var list = new List<JikanCandidate>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            var data = MiniJson.Arr(root, "data");
            if (data == null) return list;
            foreach (var item in data)
            {
                var o = item as Dictionary<string, object>;
                if (o == null) continue;
                int id = (int)Math.Round(MiniJson.Num(o, "mal_id"));
                if (id <= 0) continue;
                var cand = new JikanCandidate
                {
                    MalId = id,
                    Title = MiniJson.Str(o, "title"),
                    TitleEnglish = MiniJson.Str(o, "title_english"),
                    TitleJapanese = MiniJson.Str(o, "title_japanese"),
                    Type = MiniJson.Str(o, "type"),
                };
                var syns = MiniJson.Arr(o, "title_synonyms");
                if (syns != null)
                    foreach (var sy in syns)
                        if (sy is string st && !string.IsNullOrWhiteSpace(st)) cand.Synonyms.Add(st);
                list.Add(cand);
            }
            return list;
        }

        static string Norm(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (char ch in s.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(ch)) { sb.Append(ch); space = false; }
                else if (!space && sb.Length > 0) { sb.Append(' '); space = true; }
            }
            return sb.ToString().Trim();
        }

        static double Similarity(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0;
            if (a == b) return 1.0;
            var ta = new HashSet<string>(a.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            var tb = new HashSet<string>(b.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
            if (ta.Count == 0 || tb.Count == 0) return 0;
            int inter = ta.Count(tb.Contains);
            double jaccard = inter / (double)(ta.Count + tb.Count - inter);
            if (b.StartsWith(a + " ") || a.StartsWith(b + " ")) jaccard = Math.Max(jaccard, 0.72);
            return jaccard;
        }

        static bool MentionsSeason(string title, int season)
        {
            if (string.IsNullOrEmpty(title) || season <= 1) return false;
            string n = Norm(title);
            string sNum = season.ToString(CultureInfo.InvariantCulture);
            if (n.Contains("season " + sNum) || n.Contains("s" + sNum) || n.Contains("part " + sNum)) return true;
            if (season == 2 && (n.Contains("2nd season") || n.EndsWith(" 2") || n.EndsWith(" ii"))) return true;
            if (season == 3 && (n.Contains("3rd season") || n.EndsWith(" 3") || n.EndsWith(" iii"))) return true;
            if (season >= 4 && (n.Contains(sNum + "th season") || n.EndsWith(" " + sNum))) return true;
            return false;
        }

        // Picks a MAL id ONLY when one candidate is clearly the best match; otherwise returns null.
        public static int? PickBestMalId(string queryTitle, int? season, IList<JikanCandidate> candidates)
        {
            if (string.IsNullOrWhiteSpace(queryTitle) || candidates == null || candidates.Count == 0) return null;
            string qNorm = Norm(queryTitle);
            string qWithSeason = season.HasValue && season.Value > 1 ? Norm(queryTitle + " Season " + season.Value) : qNorm;
            if (qNorm.Length == 0) return null;

            var scored = new List<(int MalId, double Score)>();
            foreach (var c in candidates)
            {
                var names = new List<string> { c.Title, c.TitleEnglish, c.TitleJapanese };
                names.AddRange(c.Synonyms);
                double best = 0;
                bool hasWantedSeason = false;
                foreach (var nm in names)
                {
                    if (string.IsNullOrWhiteSpace(nm)) continue;
                    string cn = Norm(nm);
                    double sc = Math.Max(Similarity(qNorm, cn), Similarity(qWithSeason, cn));
                    if (season.HasValue && season.Value > 1 && MentionsSeason(nm, season.Value))
                    {
                        hasWantedSeason = true;
                        sc = Math.Min(1.0, sc + 0.15);
                    }
                    if (sc > best) best = sc;
                }
                if (season.HasValue && season.Value > 1 && !hasWantedSeason) best -= 0.35;
                if (string.Equals(c.Type, "TV", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Type, "TV_SHORT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Type, "ONA", StringComparison.OrdinalIgnoreCase))
                    best += 0.03;
                scored.Add((c.MalId, best));
            }

            scored.Sort((a, b) => b.Score.CompareTo(a.Score));
            var top = scored[0];
            if (top.Score < 0.72) return null;
            if (scored.Count > 1 && top.Score - scored[1].Score < 0.02) return null;
            if (scored.Count > 1 && top.Score - scored[1].Score < 0.12 && top.Score < 0.98) return null;
            return top.MalId;
        }

        // Keeps real chapter segments first and fills in any missing Intro/Outro kind from AniSkip.
        public static List<SkipSegment> MergeSegments(IList<SkipSegment> chapterSegments, IList<SkipSegment> onlineSegments)
        {
            var merged = new List<SkipSegment>();
            if (chapterSegments != null) merged.AddRange(chapterSegments);
            if (onlineSegments != null)
            {
                foreach (var seg in onlineSegments)
                {
                    if (merged.Any(x => x.Kind == seg.Kind)) continue;
                    if (merged.Any(x => seg.Start < x.End && seg.End > x.Start)) continue;
                    merged.Add(seg);
                }
            }
            merged.Sort((a, b) => a.Start.CompareTo(b.Start));
            return merged;
        }

        // ---------------------------------------------------------------- AniSkip v2 parsing (pure, tested)
        public static List<SkipSegment> ParseSkipTimes(string json, double fileDuration)
        {
            var list = new List<SkipSegment>();
            if (fileDuration <= 0 || string.IsNullOrWhiteSpace(json)) return list;
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null || !MiniJson.Bool(root, "found")) return list;
            var results = MiniJson.Arr(root, "results");
            if (results == null) return list;

            double tol = Math.Max(15.0, fileDuration * 0.03);
            foreach (var item in results)
            {
                var o = item as Dictionary<string, object>;
                if (o == null) continue;
                string type = (MiniJson.Str(o, "skipType") ?? "").ToLowerInvariant();
                if (type != "op" && type != "ed") continue;
                double epLen = MiniJson.Num(o, "episodeLength");
                if (epLen > 0 && Math.Abs(epLen - fileDuration) > tol) continue;

                var iv = MiniJson.Obj(o, "interval");
                if (iv == null) continue;
                double start = MiniJson.Num(iv, "startTime");
                double end = MiniJson.Num(iv, "endTime");
                if (start < 0 || end <= start + 5 || end > fileDuration + 5) continue;
                end = Math.Min(end, fileDuration);
                list.Add(new SkipSegment(type == "op" ? SkipKind.Intro : SkipKind.Outro, start, end));
            }
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            return list;
        }

        // ---------------------------------------------------------------- cache (%APPDATA%\Blend\aniskip.ini)
        public static string CacheKey(string title, int? season) =>
            Norm(title) + (season.HasValue && season.Value > 1 ? "|s" + season.Value : "");

        void LoadCache()
        {
            if (string.IsNullOrEmpty(cachePath) || !File.Exists(cachePath)) return;
            try
            {
                foreach (var raw in File.ReadAllLines(cachePath, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    if (int.TryParse(line.Substring(eq + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && id > 0)
                        memCache[k] = id;
                }
            }
            catch { }
        }

        void SaveCacheEntry(string key, int malId)
        {
            memCache[key] = malId;
            if (string.IsNullOrEmpty(cachePath)) return;
            lock (fileGate)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
                    var sb = new StringBuilder();
                    sb.AppendLine("# Blend AniSkip title-to-MAL cache");
                    foreach (var kv in memCache.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                        if (kv.Value.HasValue && kv.Value.Value > 0)
                            sb.Append(kv.Key).Append('=').AppendLine(kv.Value.Value.ToString(CultureInfo.InvariantCulture));
                    string tmp = cachePath + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".tmp";
                    File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                    if (File.Exists(cachePath)) File.Replace(tmp, cachePath, null);
                    else File.Move(tmp, cachePath);
                }
                catch { }
            }
        }

        static string JsonEscape(string s)
        {
            var sb = new StringBuilder((s ?? "").Length + 8);
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- async lookup (background, debounced)
        public async Task<List<SkipSegment>> LookupAsync(string videoPath, double fileDuration, CancellationToken ct)
        {
            var empty = new List<SkipSegment>();
            if (string.IsNullOrEmpty(videoPath) || fileDuration < 60) return empty;
            var parsed = ParseFileName(videoPath);
            if (string.IsNullOrWhiteSpace(parsed.Title) || !parsed.Episode.HasValue || parsed.Episode.Value <= 0) return empty;

            try
            {
                string key = CacheKey(parsed.Title, parsed.Season);
                int? malId;
                if (!memCache.TryGetValue(key, out malId))
                {
                    // Short debounce before hitting external APIs so quickly skipping episodes doesn't trip rate limits
                    if (FetchOverride == null && PostOverride == null)
                        await Task.Delay(DebounceMs, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return empty;

                    string q = parsed.Season.HasValue && parsed.Season.Value > 1
                        ? parsed.Title + " Season " + parsed.Season.Value
                        : parsed.Title;

                    // true only when the last lookup that ran (AniList, or Jikan when the fallback runs) answered
                    bool lastLookupAnswered = false;
                    // 1. Primary: AniList GraphQL
                    string body = "{\"query\":\"" + JsonEscape(AniListGraphQl) + "\",\"variables\":{\"s\":\"" + JsonEscape(q) + "\"}}";
                    string aniListJson = await Task.Run(() => PostJson(AniListUrl, body, ct), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) return empty;
                    if (!string.IsNullOrEmpty(aniListJson))
                    {
                        lastLookupAnswered = true;
                        var alCands = ParseAniListResults(aniListJson);
                        malId = PickBestMalId(parsed.Title, parsed.Season, alCands);
                    }

                    // 2. Fallback: Jikan v4 (only if AniList failed or returned no confident match)
                    if (!malId.HasValue)
                    {
                        string jikanUrl = "https://api.jikan.moe/v4/anime?q=" + Uri.EscapeDataString(q) + "&limit=5";
                        string jikanJson = await Task.Run(() => Fetch(jikanUrl, ct), ct).ConfigureAwait(false);
                        if (ct.IsCancellationRequested) return empty;
                        lastLookupAnswered = !string.IsNullOrEmpty(jikanJson);
                        if (lastLookupAnswered)
                        {
                            var jCands = ParseJikanResults(jikanJson);
                            malId = PickBestMalId(parsed.Title, parsed.Season, jCands);
                        }
                    }

                    if (malId.HasValue) SaveCacheEntry(key, malId.Value);
                    else if (lastLookupAnswered) memCache[key] = null; // negative in-memory cache only on a real API miss, never when the final lookup timed out or failed
                }

                if (!malId.HasValue || ct.IsCancellationRequested) return empty;

                // Request episodeLength=0 so minor Web-DL/BD cut differences do not 404; ParseSkipTimes checks duration client-side
                string skipUrl = "https://api.aniskip.com/v2/skip-times/" + malId.Value.ToString(CultureInfo.InvariantCulture) +
                                 "/" + parsed.Episode.Value.ToString(CultureInfo.InvariantCulture) +
                                 "?types=op&types=ed&episodeLength=0";
                string skipJson = await Task.Run(() => Fetch(skipUrl, ct), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || string.IsNullOrEmpty(skipJson)) return empty;
                return ParseSkipTimes(skipJson, fileDuration);
            }
            catch (OperationCanceledException) { return empty; }
            catch { return empty; }
        }

        string PostJson(string url, string jsonBody, CancellationToken ct)
        {
            if (PostOverride != null) return PostOverride(url, jsonBody, ct);
            if (FetchOverride != null) return FetchOverride(url, ct);
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.UserAgent = UserAgent;
                req.ContentType = "application/json";
                req.Accept = "application/json";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
                req.ContentLength = bytes.Length;
                using (ct.Register(() => { try { req.Abort(); } catch { } }))
                {
                    using (var reqStream = req.GetRequestStream()) reqStream.Write(bytes, 0, bytes.Length);
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var stream = resp.GetResponseStream())
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                        return reader.ReadToEnd();
                }
            }
            catch { return null; }
        }

        string Fetch(string url, CancellationToken ct)
        {
            if (FetchOverride != null) return FetchOverride(url, ct);
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.UserAgent = UserAgent;
                req.Accept = "application/json";
                req.Timeout = TimeoutMs;
                req.ReadWriteTimeout = TimeoutMs;
                using (ct.Register(() => { try { req.Abort(); } catch { } }))
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var stream = resp.GetResponseStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch { return null; }
        }
    }
}
