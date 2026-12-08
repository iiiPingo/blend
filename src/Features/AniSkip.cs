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
        public int? Part;      // "Part 2" / "Cour 2" of a split season
        public int? Episode;
    }

    // One anime from AniList (or Jikan): the match every anime feature shares (AniSkip, Discord poster, trackers)
    sealed class JikanCandidate
    {
        public int AniListId;
        public int? Year;
        public string CoverUrl;
        public int MalId;
        public string Title;
        public string TitleEnglish;
        public string TitleJapanese;
        public List<string> Synonyms = new List<string>();
        public string Type;
        public int? Episodes;

        // the title shown to the user, in the language chosen in Settings (matching never uses this)
        public string Name => AniSkipService.DisplayTitle(this, AniSkipService.TitleLanguage);
        // the picker's line: title, year, type, episode count
        public string Detail => string.Join(" · ", new[] { Year?.ToString(CultureInfo.InvariantCulture), Type?.Replace('_', ' '), Episodes.HasValue ? Episodes + " eps" : null }.Where(x => !string.IsNullOrEmpty(x)));
    }

    enum IdFailure { None, NoTitle, NoEpisode, NoMatch, Offline }

    sealed class AnimeResolve
    {
        public ParsedEpisode Parsed;
        public string Folder;
        public JikanCandidate Match;   // null unless confident (or picked by hand)
        public bool Manual;
        public IdFailure Failure;
        // the pop-up is for "Blend can't tell which anime": never for being offline
        public bool NeedsIdentifying => Failure == IdFailure.NoTitle || Failure == IdFailure.NoMatch || Failure == IdFailure.NoEpisode && !Manual;
    }

    sealed class AniSkipLookup
    {
        public AnimeResolve Identity;
        public List<SkipSegment> Segments = new List<SkipSegment>();
        public bool NoData;            // identified fine, AniSkip just has no times yet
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
            "query ($s: String) { Page(perPage: 5) { media(search: $s, type: ANIME) { " + AniListFields + " } } }";
        public const string AniListFields = "id idMal format episodes seasonYear coverImage { large extraLarge } title { romaji english native } synonyms";
        const string AniListSearch =
            "query ($s: String) { Page(perPage: 10) { media(search: $s, type: ANIME, sort: SEARCH_MATCH) { " + AniListFields + " } } }";
        const string AniListByMal =
            "query ($m: Int) { Page(perPage: 1) { media(idMal: $m, type: ANIME) { " + AniListFields + " } } }";

        // Settings > Anime > Title language, kept here so every place that shows an anime's name agrees
        public static string TitleLanguage = "english";

        // english: English, else romaji, else native.  romaji: romaji, else English, else native.
        public static string DisplayTitle(JikanCandidate a, string lang)
        {
            if (a == null) return "";
            string first = lang == "romaji" ? a.Title : a.TitleEnglish, second = lang == "romaji" ? a.TitleEnglish : a.Title;
            return !string.IsNullOrWhiteSpace(first) ? first : !string.IsNullOrWhiteSpace(second) ? second : a.TitleJapanese ?? "";
        }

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
        static readonly Regex RxTechCut = new Regex(@"\b(?:2160p|1080p|720p|480p|4K|UHD|FHD|FullHD|HD|BluRay|BDRip|BD|WEB-DL|WEBRip|HDTV|NF|CR|AMZN|DSNP|H\.?265|H\.?264|HEVC|AVC|AV1|x265|x264|10bit|8bit|HDR10\+?|HDR|DV|DoVi|DDP\d\.\d|AAC|FLAC|OPUS|Dual[\s._-]?Audio|Multi[\s._-]?Subs?)\b.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSeasonSuffix = new Regex(@"(?:\s*[-:]\s*|\s+)(?:Season\s*(\d{1,2})|S(\d{1,2})|(\d{1,2})(?:nd|rd|th)\s+Season)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxPartSuffix = new Regex(@"(?:\s*[-:]\s*|\s+)(?:Part|Cour)\s*(\d{1,2})\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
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
            int? part = null;
            return CleanTitle(raw, ref season, ref part);
        }

        static string CleanTitle(string raw, ref int? season, ref int? part)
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

            // "Season 2 Part 2", "Part 2" or "Season 2" at the end, in any order
            t = CleanSuffixes(t, ref season, ref part);
            Match sm;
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

            int? season = null, ep = null, part = null;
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

            title = CleanTitle(title, ref season, ref part);

            // Folder fallback for bare or cryptic names (S01E01.mkv, 7272_08_FHD, "TO EP 01"):
            // a title of 3 characters or fewer, or only digits, says less than the folder does
            if (IsWeakTitle(title) && !string.IsNullOrEmpty(pathOrName))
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
                    if (IsGenericFolder(dir)) break;   // "Desktop" named Desktop Cinderella: a Windows folder says nothing
                    string candidate = CleanTitle(folder, ref season, ref part);
                    if (candidate.Length >= 2 && candidate.Length > title.Length && !IsDigitsOnly(candidate)) { title = candidate; break; }
                    try { dir = Path.GetDirectoryName(dir); } catch { break; }
                }
            }

            // still only digits or a few letters: searching it guesses ("TO" found the wrong show), so ask instead
            if (IsWeakTitle(title)) title = "";
            return new ParsedEpisode { Title = title, Season = season, Part = part, Episode = ep };
        }

        static readonly HashSet<string> GenericFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop", "downloads", "download", "documents", "my documents", "videos", "my videos", "video", "movies", "films",
            "anime", "animes", "series", "shows", "tv", "tv shows", "new folder", "temp", "tmp", "telegram desktop", "onedrive",
            "public", "media", "torrents", "completed", "incomplete", "users",
        };

        // Desktop, Downloads, Videos, Documents: Windows folders that hold anything
        static readonly HashSet<string> WindowsFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "desktop", "downloads", "download", "documents", "my documents", "videos", "my videos",
        };

        static string FolderName(string dir) => Path.GetFileName((dir ?? "").TrimEnd('\\', '/')).Trim();

        // Desktop and Downloads: the rename tool never pre-ticks anything there
        public static bool IsDropFolder(string dir) { string n = FolderName(dir); return n.Equals("desktop", StringComparison.OrdinalIgnoreCase) || n.StartsWith("download", StringComparison.OrdinalIgnoreCase); }

        // a folder of different things: a Windows folder, or files whose titles clearly differ
        public static bool IsMixedFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            if (WindowsFolders.Contains(FolderName(dir))) return true;
            string first = null;
            foreach (var f in EpisodeRename.Videos(dir))
            {
                string t = ParseFileName(f).Title;
                if (string.IsNullOrWhiteSpace(t)) continue;
                if (first == null) first = t;
                else if (!SameTitle(first, t)) return true;
            }
            return false;
        }

        // two parsed titles name the same show (empty is no title, so never the same)
        public static bool SameTitle(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            string na = Norm(a), nb = Norm(b);
            return na == nb || Similarity(na, nb) >= 0.72;
        }

        // which files a hand pick covers: the whole folder, or in a mixed folder only files with the picked file's title
        // (a file with no title: only that file)
        public static bool PickCovers(FolderAnime rec, string file)
        {
            if (!IsMixedFolder(rec.Folder)) return true;
            string t = ParseFileName(file).Title;
            if (!string.IsNullOrWhiteSpace(rec.Title)) return SameTitle(t, rec.Title);
            return string.IsNullOrWhiteSpace(t) && string.Equals(Path.GetFileName(file), rec.File, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsGenericFolder(string dir)
        {
            if (GenericFolders.Contains(Path.GetFileName(dir.TrimEnd('\\', '/')).Trim())) return true;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return !string.IsNullOrEmpty(home) && string.Equals(dir.TrimEnd('\\'), home.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        // "Mission: Yozakura Family Season 2 Part 2" -> "Mission: Yozakura Family", season 2, part 2
        public static string SplitSeason(string title, out int? season, out int? part)
        {
            season = null; part = null;
            string t = Regex.Replace((title ?? "").Trim(), @"\s+", " ");
            return CleanSuffixes(t, ref season, ref part);
        }

        static string CleanSuffixes(string t, ref int? season, ref int? part)
        {
            Match sm;
            for (bool more = true; more;)
            {
                more = false;
                if ((sm = RxPartSuffix.Match(t)).Success)
                {
                    if (!part.HasValue && int.TryParse(sm.Groups[1].Value, out int pv) && pv > 1) part = pv;
                    t = t.Substring(0, sm.Index).Trim(' ', '-', '.', ':');
                    more = true;
                }
                if ((sm = RxSeasonSuffix.Match(t)).Success)
                {
                    int? sv = ReadSeasonGroup(sm);
                    if (!season.HasValue && sv.HasValue && sv.Value > 1) season = sv.Value;
                    t = t.Substring(0, sm.Index).Trim(' ', '-', '.', ':');
                    more = true;
                }
            }
            return t;
        }

        static bool IsDigitsOnly(string t) => Regex.IsMatch(t ?? "", @"^[\d\s]*$");
        static bool IsWeakTitle(string t) => t.Length <= 3 || IsDigitsOnly(t);

        // the name to search for: title plus season and part when the file says so
        public static string Query(ParsedEpisode p) =>
            p.Title + (p.Season.HasValue && p.Season.Value > 1 ? " Season " + p.Season.Value : "") + (p.Part.HasValue && p.Part.Value > 1 ? " Part " + p.Part.Value : "");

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
                var cand = FromAniListMedia(item as Dictionary<string, object>);
                if (cand != null) list.Add(cand);
            }
            return list;
        }

        // one AniList media object; null when it has neither id
        public static JikanCandidate FromAniListMedia(Dictionary<string, object> o)
        {
            if (o == null) return null;
            int id = (int)Math.Round(MiniJson.Num(o, "idMal"));
            int alId = (int)Math.Round(MiniJson.Num(o, "id"));
            if (id <= 0 && alId <= 0) return null;
            var titleObj = MiniJson.Obj(o, "title");
            int eps = (int)Math.Round(MiniJson.Num(o, "episodes"));
            int year = (int)Math.Round(MiniJson.Num(o, "seasonYear"));
            var cand = new JikanCandidate
            {
                AniListId = alId,
                Year = year > 0 ? (int?)year : null,
                CoverUrl = MiniJson.Str(MiniJson.Obj(o, "coverImage"), "extraLarge") ?? MiniJson.Str(MiniJson.Obj(o, "coverImage"), "large"),   // the tall poster at full size (460 wide), sent unchanged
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
            return cand;
        }

        // a user's Watching list (AniList MediaListCollection): the shows still airing, once each
        public static List<JikanCandidate> ParseAiringList(string json)
        {
            var list = new List<JikanCandidate>();
            var seen = new HashSet<int>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            var lists = MiniJson.Arr(MiniJson.Obj(MiniJson.Obj(root, "data"), "MediaListCollection"), "lists");
            if (lists == null) return list;
            foreach (var l in lists)
            {
                var entries = MiniJson.Arr(l as Dictionary<string, object>, "entries");
                if (entries == null) continue;
                foreach (var e in entries)
                {
                    var media = MiniJson.Obj(e as Dictionary<string, object>, "media");
                    if (media == null || MiniJson.Str(media, "status") != "RELEASING") continue;
                    var cand = FromAniListMedia(media);
                    if (cand != null && cand.AniListId > 0 && seen.Add(cand.AniListId)) list.Add(cand);
                }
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
                    CoverUrl = MiniJson.Str(MiniJson.Obj(MiniJson.Obj(o, "images"), "jpg"), "large_image_url"),
                };
                int jy = (int)Math.Round(MiniJson.Num(o, "year")), je = (int)Math.Round(MiniJson.Num(o, "episodes"));
                if (jy > 0) cand.Year = jy;
                if (je > 0) cand.Episodes = je;
                var syns = MiniJson.Arr(o, "title_synonyms");
                if (syns != null)
                    foreach (var sy in syns)
                        if (sy is string st && !string.IsNullOrWhiteSpace(st)) cand.Synonyms.Add(st);
                list.Add(cand);
            }
            return list;
        }

        // a title as letters and digits only, lower case: two names for the same show compare equal
        public static string NormTitle(string s) => Norm(s);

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
            // "Clips" is not "Clips of Life": a one-word name is too weak to count as the start of a longer title
            if (ta.Count > 1 && tb.Count > 1 && (b.StartsWith(a + " ") || a.StartsWith(b + " "))) jaccard = Math.Max(jaccard, 0.72);
            return jaccard;
        }

        public static bool MentionsSeason(string title, int season)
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

        static bool MentionsPart(string title, int part)
        {
            string n = Norm(title);
            string p = part.ToString(CultureInfo.InvariantCulture);
            return n.Contains("part " + p) || n.Contains("cour " + p) || (part == 2 && n.Contains("2nd part"));
        }

        // Picks a MAL id ONLY when one candidate is clearly the best match; otherwise returns null.
        public static int? PickBestMalId(string queryTitle, int? season, IList<JikanCandidate> candidates) =>
            PickBest(queryTitle, season, null, candidates)?.MalId;

        // The candidate that is clearly the best match, or null (never a guess)
        public static JikanCandidate PickBest(string queryTitle, int? season, int? part, IList<JikanCandidate> candidates, int? episode = null)
        {
            if (string.IsNullOrWhiteSpace(queryTitle) || candidates == null || candidates.Count == 0) return null;
            string qNorm = Norm(queryTitle);
            string qWithSeason = season.HasValue && season.Value > 1 ? Norm(queryTitle + " Season " + season.Value) : qNorm;
            if (part.HasValue && part.Value > 1) qWithSeason = Norm(qWithSeason + " Part " + part.Value);
            if (qNorm.Length == 0) return null;

            var scored = new List<(JikanCandidate C, double Score)>();
            foreach (var c in candidates)
            {
                if (c.MalId <= 0) continue;   // AniSkip needs the MAL id
                if (episode.HasValue && c.Episodes.HasValue && episode.Value > c.Episodes.Value) continue;   // episode 30 can't be a 28-episode anime
                var names = new List<string> { c.Title, c.TitleEnglish, c.TitleJapanese };
                names.AddRange(c.Synonyms);
                double best = 0;
                bool hasWantedSeason = false, hasWantedPart = false;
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
                    if (part.HasValue && part.Value > 1 && MentionsPart(nm, part.Value))
                    {
                        hasWantedPart = true;
                        sc = Math.Min(1.0, sc + 0.1);
                    }
                    if (sc > best) best = sc;
                }
                if (season.HasValue && season.Value > 1 && !hasWantedSeason) best -= 0.35;
                if (part.HasValue && part.Value > 1 && !hasWantedPart) best -= 0.2;
                if (string.Equals(c.Type, "TV", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Type, "TV_SHORT", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(c.Type, "ONA", StringComparison.OrdinalIgnoreCase))
                    best += 0.03;
                scored.Add((c, best));
            }
            if (scored.Count == 0) return null;

            scored.Sort((a, b) => b.Score.CompareTo(a.Score));
            var top = scored[0];
            if (top.Score < 0.72) return null;
            if (scored.Count > 1 && top.Score - scored[1].Score < 0.02) return null;
            if (scored.Count > 1 && top.Score - scored[1].Score < 0.12 && top.Score < 0.98) return null;
            return top.C;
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
        public static string CacheKey(string title, int? season, int? part = null) =>
            Norm(title) + (season.HasValue && season.Value > 1 ? "|s" + season.Value : "") + (part.HasValue && part.Value > 1 ? "|p" + part.Value : "");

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
            SaveCache();
        }

        void SaveCache()
        {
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

        // ---------------------------------------------------------------- identity: which anime and episode is this file
        // The one place every anime feature asks (AniSkip, the Discord poster, tracker sync, the pop-up).
        // Order: the folder's hand-picked anime, then the title cache, then AniList search (Jikan fallback).
        public AnimeFolderStore Folders { get; set; }

        // a streamed show whose source already named its MyAnimeList id: that is the anime, no title search needed
        public int StreamMalHint { get; set; }

        public async Task<AnimeResolve> ResolveAsync(string videoPath, CancellationToken ct)
        {
            var r = new AnimeResolve { Parsed = ParseFileName(videoPath), Folder = AnimeFolderStore.FolderOf(videoPath) };
            var parsed = r.Parsed;
            bool noEp = !parsed.Episode.HasValue || parsed.Episode.Value <= 0;
            var rec = Folders?.Get(r.Folder);
            if (rec != null && rec.Manual && rec.Anime != null && PickCovers(rec, videoPath))
            {
                r.Match = rec.Anime; r.Manual = true;
                r.Failure = noEp ? IdFailure.NoEpisode : IdFailure.None;
                return r;
            }
            if (StreamMalHint > 0)
            {
                int hint = StreamMalHint;
                r.Match = await DetailsByMalAsync(hint, ct).ConfigureAwait(false) ?? new JikanCandidate { MalId = hint, Title = parsed.Title };
                r.Failure = noEp ? IdFailure.NoEpisode : IdFailure.None;
                return r;
            }
            if (string.IsNullOrWhiteSpace(parsed.Title)) { r.Failure = IdFailure.NoTitle; Folders?.SetMiss(r.Folder, ""); return r; }

            try
            {
                string key = CacheKey(parsed.Title, parsed.Season, parsed.Part);
                if (memCache.TryGetValue(key, out int? cachedId))
                {
                    if (!cachedId.HasValue) { r.Failure = IdFailure.NoMatch; return r; }
                    if (rec?.Anime != null && rec.Anime.MalId == cachedId.Value) r.Match = rec.Anime;
                    else
                    {
                        r.Match = new JikanCandidate { MalId = cachedId.Value, Title = parsed.Title };
                        // the poster and trackers want AniList's details: fetched once per folder, then kept with it
                        if (Folders != null)
                        {
                            var full = await DetailsByMalAsync(cachedId.Value, ct).ConfigureAwait(false);
                            if (full != null) { r.Match = full; Folders.SetAuto(r.Folder, key, full); }
                        }
                    }
                }
                else
                {
                    // Short debounce before hitting external APIs so quickly skipping episodes doesn't trip rate limits
                    if (FetchOverride == null && PostOverride == null)
                        await Task.Delay(DebounceMs, ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) { r.Failure = IdFailure.Offline; return r; }

                    string q = Query(parsed);
                    // true only when the last lookup that ran (AniList, or Jikan when the fallback runs) answered
                    bool lastLookupAnswered = false;
                    JikanCandidate best = null;
                    // 1. Primary: AniList GraphQL
                    string body = "{\"query\":\"" + JsonEscape(AniListGraphQl) + "\",\"variables\":{\"s\":\"" + JsonEscape(q) + "\"}}";
                    string aniListJson = await Task.Run(() => PostJson(AniListUrl, body, ct), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) { r.Failure = IdFailure.Offline; return r; }
                    if (!string.IsNullOrEmpty(aniListJson))
                    {
                        lastLookupAnswered = true;
                        best = PickBest(parsed.Title, parsed.Season, parsed.Part, ParseAniListResults(aniListJson), parsed.Episode);
                    }

                    // 2. Fallback: Jikan v4 (only if AniList failed or returned no confident match)
                    if (best == null)
                    {
                        string jikanUrl = "https://api.jikan.moe/v4/anime?q=" + Uri.EscapeDataString(q) + "&limit=5";
                        string jikanJson = await Task.Run(() => Fetch(jikanUrl, ct), ct).ConfigureAwait(false);
                        if (ct.IsCancellationRequested) { r.Failure = IdFailure.Offline; return r; }
                        lastLookupAnswered = !string.IsNullOrEmpty(jikanJson);
                        if (lastLookupAnswered) best = PickBest(parsed.Title, parsed.Season, parsed.Part, ParseJikanResults(jikanJson), parsed.Episode);
                    }

                    if (best != null)
                    {
                        SaveCacheEntry(key, best.MalId);
                        Folders?.SetAuto(r.Folder, key, best);
                        r.Match = best;
                    }
                    else if (lastLookupAnswered)
                    {
                        memCache[key] = null; // negative in-memory cache only on a real API miss, never when the final lookup timed out or failed
                        Folders?.SetMiss(r.Folder, Query(parsed));
                        r.Failure = IdFailure.NoMatch;
                        return r;
                    }
                    else { r.Failure = IdFailure.Offline; return r; }
                }
            }
            catch (OperationCanceledException) { r.Failure = IdFailure.Offline; return r; }
            catch { r.Failure = IdFailure.Offline; return r; }
            r.Failure = noEp ? IdFailure.NoEpisode : IdFailure.None;
            return r;
        }

        async Task<JikanCandidate> DetailsByMalAsync(int malId, CancellationToken ct)
        {
            try
            {
                string body = "{\"query\":\"" + JsonEscape(AniListByMal) + "\",\"variables\":{\"m\":" + malId.ToString(CultureInfo.InvariantCulture) + "}}";
                string json = await Task.Run(() => PostJson(AniListUrl, body, ct), ct).ConfigureAwait(false);
                return ParseAniListResults(json).FirstOrDefault(c => c.MalId == malId);
            }
            catch { return null; }
        }

        // an episode's own title from MyAnimeList (Jikan), for the Discord card: "" when it has none, null when Jikan couldn't be reached
        public async Task<string> EpisodeTitleAsync(int malId, int episode, CancellationToken ct)
        {
            if (malId <= 0 || episode <= 0) return "";
            try
            {
                string url = "https://api.jikan.moe/v4/anime/" + malId.ToString(CultureInfo.InvariantCulture) + "/episodes/" + episode.ToString(CultureInfo.InvariantCulture);
                string json = await Task.Run(() => Fetch(url, ct), ct).ConfigureAwait(false);
                if (string.IsNullOrEmpty(json)) return null;
                var data = MiniJson.Obj(MiniJson.Parse(json) as Dictionary<string, object>, "data");
                return (MiniJson.Str(data, "title") ?? "").Trim();
            }
            catch { return null; }
        }

        // the picker's search over AniList: every anime name, seasons and parts as their own entries
        public async Task<List<JikanCandidate>> SearchAsync(string query, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(query)) return new List<JikanCandidate>();
            try
            {
                string body = "{\"query\":\"" + JsonEscape(AniListSearch) + "\",\"variables\":{\"s\":\"" + JsonEscape(query.Trim()) + "\"}}";
                string json = await Task.Run(() => PostJson(AniListUrl, body, ct), ct).ConfigureAwait(false);
                return json == null ? null : ParseAniListResults(json);
            }
            catch { return null; }
        }

        // Season Folders: a user's Watching list (public lists only), shows still airing. null: AniList didn't answer or the list isn't readable
        public async Task<List<JikanCandidate>> AiringWatchingAsync(string user, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(user)) return null;
            string q = "query ($u: String) { MediaListCollection(userName: $u, type: ANIME, status_in: [CURRENT, REPEATING]) { lists { entries { media { " + AniListFields + " status } } } } }";
            string body = "{\"query\":\"" + JsonEscape(q) + "\",\"variables\":{\"u\":\"" + JsonEscape(user.Trim()) + "\"}}";
            try
            {
                string json = await Task.Run(() => PostJson(AniListUrl, body, ct), ct).ConfigureAwait(false);
                return json == null ? null : ParseAiringList(json);
            }
            catch { return null; }
        }

        // AniList's details (ids, titles, cover) for MAL ids, 50 at a time; a show AniList doesn't know is simply missing from the answer
        public async Task<Dictionary<int, JikanCandidate>> ByMalIdsAsync(IEnumerable<int> malIds, CancellationToken ct)
        {
            var found = new Dictionary<int, JikanCandidate>();
            var ids = (malIds ?? new int[0]).Where(i => i > 0).Distinct().ToList();
            for (int i = 0; i < ids.Count; i += 50)
            {
                string q = "query ($ids: [Int]) { Page(perPage: 50) { media(idMal_in: $ids, type: ANIME) { " + AniListFields + " } } }";
                string body = "{\"query\":\"" + JsonEscape(q) + "\",\"variables\":{\"ids\":[" + string.Join(",", ids.Skip(i).Take(50).Select(x => x.ToString(CultureInfo.InvariantCulture))) + "]}}";
                try
                {
                    string json = await Task.Run(() => PostJson(AniListUrl, body, ct), ct).ConfigureAwait(false);
                    if (json == null) continue;
                    foreach (var c in ParseAniListResults(json))
                        if (c.MalId > 0) found[c.MalId] = c;
                }
                catch { }
            }
            return found;
        }

        // A hand-picked anime for a folder: it wins from now on, and replaces the cached title match of the files it covers.
        // file: the file it was picked for (null from Settings); in a mixed folder the pick covers only that file's title.
        public void Override(string folder, JikanCandidate anime, string file = null)
        {
            var p = file != null ? ParseFileName(file) : null;
            Folders?.SetManual(folder, anime, p?.Title ?? "", file != null ? Path.GetFileName(file) : null);
            if (anime.MalId <= 0) return;
            var keys = !IsMixedFolder(folder) ? FolderKeys(folder)
                : !string.IsNullOrWhiteSpace(p?.Title) ? new List<string> { CacheKey(p.Title, p.Season, p.Part) } : new List<string>();
            foreach (var key in keys) memCache[key] = anime.MalId;
            if (keys.Count > 0) SaveCache();
        }

        // Reset match: forget the folder's anime and its files' cached titles, so Blend looks them up again
        public void ResetMatch(string folder)
        {
            Folders?.Reset(folder);
            var keys = FolderKeys(folder);
            foreach (var key in keys) memCache.TryRemove(key, out _);
            if (keys.Count > 0) SaveCache();
        }

        static List<string> FolderKeys(string folder)
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in Directory.EnumerateFiles(folder).Where(FolderList.IsVideo).Take(200))
                {
                    var p = ParseFileName(f);
                    if (!string.IsNullOrWhiteSpace(p.Title)) keys.Add(CacheKey(p.Title, p.Season, p.Part));
                }
            }
            catch { }
            return keys.ToList();
        }

        // ---------------------------------------------------------------- async lookup (background, debounced)
        public async Task<List<SkipSegment>> LookupAsync(string videoPath, double fileDuration, CancellationToken ct) =>
            (await LookupFullAsync(videoPath, fileDuration, ct).ConfigureAwait(false)).Segments;

        public async Task<AniSkipLookup> LookupFullAsync(string videoPath, double fileDuration, CancellationToken ct)
        {
            var result = new AniSkipLookup();
            if (string.IsNullOrEmpty(videoPath) || fileDuration < 60) return result;
            try
            {
                var id = result.Identity = await ResolveAsync(videoPath, ct).ConfigureAwait(false);
                if (id.Failure != IdFailure.None || id.Match == null || id.Match.MalId <= 0 || ct.IsCancellationRequested) return result;

                // Request episodeLength=0 so minor Web-DL/BD cut differences do not 404; ParseSkipTimes checks duration client-side
                string skipUrl = "https://api.aniskip.com/v2/skip-times/" + id.Match.MalId.ToString(CultureInfo.InvariantCulture) +
                                 "/" + id.Parsed.Episode.Value.ToString(CultureInfo.InvariantCulture) +
                                 "?types=op&types=ed&episodeLength=0";
                string skipJson = await Task.Run(() => Fetch(skipUrl, ct), ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || string.IsNullOrEmpty(skipJson)) return result;
                result.Segments = ParseSkipTimes(skipJson, fileDuration);
                result.NoData = result.Segments.Count == 0;
            }
            catch { }
            return result;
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
