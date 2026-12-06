using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum OnlineSubProvider { OpenSubtitles, SubSource, SubDl }
    enum OnlineSubLangFilter { ArEn, Arabic, English, All }

    sealed class OnlineSubTitleItem
    {
        public OnlineSubProvider Provider;
        public string Id;
        public string Title;
        public string Year;
        public string Type; // "Movie" or "Series"
    }

    sealed class OnlineSubItem
    {
        public OnlineSubProvider Provider;
        public string Id;
        public string TitleId;
        public string TitleName;
        public string ReleaseName;
        public string LangCode;   // "ar", "en", etc.
        public string LangLabel;  // "AR", "EN", etc.
        public bool HearingImpaired;
        public string Author;
        public string Comment;
        public string DownloadUrl;
        public List<string> UnpackFiles = new List<string>();
    }

    sealed class OnlineSubSearchResult
    {
        public bool Ok;
        public string Error;
        public List<OnlineSubTitleItem> Titles = new List<OnlineSubTitleItem>();
        public List<OnlineSubItem> Subtitles = new List<OnlineSubItem>();
    }

    sealed class OnlineSubExtractResult
    {
        public bool Ok;
        public string Error;
        public string ExtractedPath;
        public string ZipTempPath;
        public List<string> AmbiguousEntries = new List<string>();
    }

    // Online subtitle search & download for OpenSubtitles (zero-key via Stremio v3), SubSource (BYO API key), and SubDL (BYO API key).
    // Includes smart title cleanup, release tag matching, safe zip/gz extraction, season-pack episode auto-pick,
    // automatic Windows-1256 -> UTF-8 Arabic encoding repair, and save-beside-video resolution.
    static class OnlineSubtitles
    {
        public const string CinemetaBase = "https://v3-cinemeta.strem.io";
        public const string OpenSubtitlesBase = "https://opensubtitles-v3.strem.io";
        public const string SubSourceBase = "https://api.subsource.net/api/v1";
        public const string SubDlBase = "https://api.subdl.com/api/v1/subtitles";
        public const string SubDlDownloadHost = "https://dl.subdl.com";
        public static readonly string[] AllowedExts = { ".srt", ".ass", ".ssa", ".vtt" };

        static readonly HttpClient Http = CreateHttpClient();

        public static void EnsureTlsSupport()
        {
            try
            {
                // Enable TLS 1.2 and TLS 1.3 (12288) on .NET Framework 4.8
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            }
            catch
            {
                try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            }
        }

        static HttpClient CreateHttpClient()
        {
            EnsureTlsSupport();
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            };
            var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            string ver = "1.4";
            try
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null) ver = v.Major + "." + v.Minor + "." + v.Build;
            }
            catch { }
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Blend/" + ver);
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
            return c;
        }

        public static string ProviderKey(OnlineSubProvider p)
        {
            switch (p)
            {
                case OnlineSubProvider.SubSource: return "subsource";
                case OnlineSubProvider.SubDl: return "subdl";
                default: return "opensubtitles";
            }
        }

        public static OnlineSubProvider ResolveDefaultProvider(string savedProvider, string subSourceKey, string subDlKey)
        {
            bool hasSubSource = !string.IsNullOrWhiteSpace(subSourceKey);
            bool hasSubDl = !string.IsNullOrWhiteSpace(subDlKey);
            if (!hasSubSource && !hasSubDl)
                return OnlineSubProvider.OpenSubtitles;

            switch ((savedProvider ?? "").Trim().ToLowerInvariant())
            {
                case "opensubtitles": return OnlineSubProvider.OpenSubtitles;
                case "subdl": return OnlineSubProvider.SubDl;
                case "subsource": return OnlineSubProvider.SubSource;
                default: return hasSubSource ? OnlineSubProvider.SubSource : OnlineSubProvider.SubDl;
            }
        }

        public static string TempDir =>
            Paths.Sandbox != null
                ? Path.Combine(Paths.Sandbox, "online-subs")
                : Path.Combine(Path.GetTempPath(), "Blend", "online-subs");

        public static void CleanupTempDir()
        {
            try
            {
                string dir = TempDir;
                if (!Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    try { File.Delete(f); } catch { }
                }
            }
            catch { }
        }

        public static OnlineSubLangFilter ParseLangFilter(string raw)
        {
            switch ((raw ?? "").Trim().ToLowerInvariant())
            {
                case "ar": return OnlineSubLangFilter.Arabic;
                case "en": return OnlineSubLangFilter.English;
                case "all": return OnlineSubLangFilter.All;
                default: return OnlineSubLangFilter.ArEn;
            }
        }

        public static string LangFilterKey(OnlineSubLangFilter f)
        {
            switch (f)
            {
                case OnlineSubLangFilter.Arabic: return "ar";
                case OnlineSubLangFilter.English: return "en";
                case OnlineSubLangFilter.All: return "all";
                default: return "ar,en";
            }
        }

        public static string SubSourceLangParam(OnlineSubLangFilter f)
        {
            switch (f)
            {
                case OnlineSubLangFilter.Arabic: return "arabic";
                case OnlineSubLangFilter.English: return "english";
                case OnlineSubLangFilter.ArEn: return "arabic,english";
                default: return null;
            }
        }

        public static string SubDlLangParam(OnlineSubLangFilter f)
        {
            switch (f)
            {
                case OnlineSubLangFilter.Arabic: return "AR";
                case OnlineSubLangFilter.English: return "EN";
                case OnlineSubLangFilter.ArEn: return "AR,EN";
                default: return null;
            }
        }

        public static string FriendlyLanguageName(string langCode)
        {
            switch ((langCode ?? "").Trim().ToLowerInvariant())
            {
                case "ar": case "ara": case "arabic": return "Arabic";
                case "en": case "eng": case "english": return "English";
                case "fr": case "fre": case "fra": case "french": return "French";
                case "es": case "spa": case "spanish": return "Spanish";
                case "de": case "ger": case "deu": case "german": return "German";
                case "ja": case "jpn": case "japanese": return "Japanese";
                default: return "";
            }
        }

        public static string NormalizeLangCode(string raw)
        {
            string s = (raw ?? "").Trim().ToLowerInvariant();
            if (s.Length == 0) return "";
            if (s == "ar" || s == "ara" || s.StartsWith("arabic")) return "ar";
            if (s == "en" || s == "eng" || s.StartsWith("english")) return "en";
            if (s.StartsWith("french") || s == "fre" || s == "fra") return "fr";
            if (s.StartsWith("spanish") || s == "spa") return "es";
            if (s.StartsWith("german") || s == "ger" || s == "deu") return "de";
            if (s.StartsWith("japanese") || s == "jpn") return "ja";
            if (s.StartsWith("turkish") || s == "tur") return "tr";
            if (s.StartsWith("korean") || s == "kor") return "ko";
            if (s.StartsWith("italian") || s == "ita") return "it";
            if (s.StartsWith("portuguese") || s == "por" || s == "pob" || s == "pt-br") return "pt";
            if (s.StartsWith("russian") || s == "rus") return "ru";
            if (s.StartsWith("chinese") || s == "chi" || s == "zho") return "zh";
            if (s.StartsWith("dutch") || s == "dut" || s == "nld") return "nl";
            if (s.StartsWith("polish") || s == "pol") return "pl";
            if (s.StartsWith("swedish") || s == "swe") return "sv";
            if (s.StartsWith("indonesian") || s == "ind") return "id";
            if (s.StartsWith("vietnamese") || s == "vie") return "vi";
            if (s.StartsWith("thai") || s == "tha") return "th";
            if (s.StartsWith("hebrew") || s == "heb") return "he";
            if (s.StartsWith("persian") || s.StartsWith("farsi") || s == "per" || s == "fas") return "fa";
            if (s.StartsWith("ukrainian") || s == "ukr") return "uk";
            if (s.StartsWith("romanian") || s == "rum" || s == "ron") return "ro";
            if (s.StartsWith("czech") || s == "cze" || s == "ces") return "cs";
            if (s.StartsWith("hungarian") || s == "hun") return "hu";
            if (s.StartsWith("greek") || s == "gre" || s == "ell") return "el";
            return s.Length >= 2 ? s.Substring(0, 2) : s;
        }

        public static bool MatchesLangFilter(string langCode, OnlineSubLangFilter filter)
        {
            if (filter == OnlineSubLangFilter.All) return true;
            string code = NormalizeLangCode(langCode);
            if (filter == OnlineSubLangFilter.Arabic) return code == "ar";
            if (filter == OnlineSubLangFilter.English) return code == "en";
            return code == "ar" || code == "en";
        }

        // ---------------------------------------------------------------- smart title cleanup & release matching
        static readonly Regex RxVideoExt = new Regex(@"\.(?:mkv|mp4|avi|mov|wmv|webm|m4v|ts|m2ts|flv|ogm|mpg|mpeg)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBracketTags = new Regex(@"[\[\(][^\]\)]*[\]\)]", RegexOptions.Compiled);
        static readonly Regex RxSeasonEpCut = new Regex(@"(?:^|[\s._\-])(?:S\d{1,2}\s*E\d{1,4}|\d{1,2}x\d{1,4}|(?:Ep\.?|Episode)\s*\d{1,4})(?=$|[\s._\-]).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxDashEpCut = new Regex(@"\s+-\s+\d{1,4}(?:v\d+)?(?=$|[\s._\-\[\(]).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxYearCut = new Regex(@"(?:^|[\s._\-])(19\d{2}|20\d{2})(?=$|[\s._\-]).*$", RegexOptions.Compiled);
        static readonly Regex RxTechCut = new Regex(@"(?:^|[\s._\-])(?:2160p|1080p|720p|480p|4K|UHD|BluRay|Blu-Ray|BDRip|BRRip|WEB-DL|WEBDL|WEBRip|WEB|HDTV|REMUX|DVDRip|x264|x265|H\.?264|H\.?265|HEVC|AVC|AV1|10bit|8bit|HDR10\+?|HDR|DoVi|DV|AAC|AC3|EAC3|DDP?5\.?1|DD5\.?1|DTS(?:-HD)?|FLAC|OPUS|Atmos|TrueHD|Dual[- ]?Audio|Multi[- ]?Subs?|PROPER|REPACK|EXTENDED|UNRATED|DIRECTORS\.?CUT)(?=$|[\s._\-]).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTrailGroup = new Regex(@"-[A-Za-z0-9]{2,14}$", RegexOptions.Compiled);
        static readonly Regex RxMultiSpace = new Regex(@"\s+", RegexOptions.Compiled);
        static readonly Regex RxSeason = new Regex(@"(?:^|[\s._\-\[\(])S(\d{1,2})\s*E\d{1,4}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxLeadGroupTag = new Regex(@"^\s*\[([^\]]{2,24})\]", RegexOptions.Compiled);
        static readonly Regex RxTrailingGroupTag = new Regex(@"-([A-Za-z0-9]{2,18})(?:\.[A-Za-z0-9]{2,4})?$", RegexOptions.Compiled);

        static readonly string[] KnownSourceTags = { "web-dl", "webdl", "webrip", "bluray", "blu-ray", "bdrip", "brrip", "hdtv", "remux", "dvdrip" };

        public static string CleanTitleForSubSearch(string fileOrStreamTitle)
        {
            if (string.IsNullOrWhiteSpace(fileOrStreamTitle)) return "";
            string s = fileOrStreamTitle.Trim();
            // Strip directory if it looks like a file path
            if (s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0)
            {
                try { s = Path.GetFileName(s); } catch { }
            }
            s = RxVideoExt.Replace(s, "");
            s = RxBracketTags.Replace(s, " ");
            s = RxSeasonEpCut.Replace(s, "");
            s = RxDashEpCut.Replace(s, "");
            s = RxTechCut.Replace(s, "");
            s = RxYearCut.Replace(s, "");
            s = s.Replace('.', ' ').Replace('_', ' ');
            s = RxTrailGroup.Replace(s, "");
            s = RxMultiSpace.Replace(s, " ").Trim(' ', '-', '.', '_');
            return s;
        }

        public static (int? Season, int? Episode, List<string> SourceTags) DetectVideoMeta(string fileOrStreamTitle)
        {
            var tags = ExtractSourceAndGroupTags(fileOrStreamTitle);
            if (string.IsNullOrWhiteSpace(fileOrStreamTitle)) return (null, null, tags);
            int? season = null;
            var sm = RxSeason.Match(fileOrStreamTitle);
            if (sm.Success && int.TryParse(sm.Groups[1].Value, out int sNum) && sNum > 0) season = sNum;
            int? ep = SubtitleMatcher.EpisodeNumber(fileOrStreamTitle);
            return (season, ep, tags);
        }

        static List<string> ExtractSourceAndGroupTags(string raw)
        {
            var found = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return found;
            string name = raw;
            if (name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0)
            {
                try { name = Path.GetFileName(name); } catch { }
            }
            string stem = RxVideoExt.Replace(name, "");
            string low = stem.ToLowerInvariant();

            void AddCanonical(string tag)
            {
                if (!found.Contains(tag)) found.Add(tag);
            }

            foreach (var tag in KnownSourceTags)
            {
                if (Regex.IsMatch(low, @"(?:^|[^a-z0-9])" + Regex.Escape(tag) + @"(?:$|[^a-z0-9])"))
                {
                    if (tag == "webdl" || tag == "web-dl") AddCanonical("web-dl");
                    else if (tag == "blu-ray" || tag == "bluray" || tag == "bdrip" || tag == "brrip") AddCanonical("bluray");
                    else AddCanonical(tag);
                }
            }

            var lg = RxLeadGroupTag.Match(stem);
            if (lg.Success)
            {
                string g = lg.Groups[1].Value.Trim().ToLowerInvariant();
                if (g.Length >= 2 && !g.Contains("1080") && !g.Contains("720") && !g.Contains("2160"))
                    AddCanonical("grp:" + g);
            }
            var tg = RxTrailingGroupTag.Match(stem);
            if (tg.Success)
            {
                string g = tg.Groups[1].Value.Trim().ToLowerInvariant();
                if (g.Length >= 2 && g != "dl" && g != "ray" && g != "rip" && g != "hd" && g != "audio" && g != "subs")
                    AddCanonical("grp:" + g);
            }
            return found;
        }

        public static bool IsReleaseTagMatch(string videoName, string subReleaseName)
        {
            if (string.IsNullOrWhiteSpace(videoName) || string.IsNullOrWhiteSpace(subReleaseName)) return false;
            var vTags = ExtractSourceAndGroupTags(videoName);
            if (vTags.Count == 0) return false;
            var sTags = ExtractSourceAndGroupTags(subReleaseName);
            string subLow = subReleaseName.ToLowerInvariant();
            foreach (var t in vTags)
            {
                if (sTags.Contains(t)) return true;
                if (t.StartsWith("grp:"))
                {
                    string grp = t.Substring(4);
                    if (Regex.IsMatch(subLow, @"(?:^|[^a-z0-9])" + Regex.Escape(grp) + @"(?:$|[^a-z0-9])"))
                        return true;
                }
            }
            return false;
        }

        public static bool IsSeasonEpisodeMatch(string releaseName, int? season, int? episode)
        {
            if (string.IsNullOrWhiteSpace(releaseName) || (!season.HasValue && !episode.HasValue)) return false;
            var meta = DetectVideoMeta(releaseName);
            if (season.HasValue && episode.HasValue)
            {
                if (meta.Season.HasValue && meta.Episode.HasValue)
                    return meta.Season.Value == season.Value && meta.Episode.Value == episode.Value;
                if (!meta.Season.HasValue && meta.Episode.HasValue)
                    return meta.Episode.Value == episode.Value;
                return false;
            }
            if (episode.HasValue)
                return meta.Episode.HasValue && meta.Episode.Value == episode.Value;
            if (season.HasValue)
            {
                if (meta.Season.HasValue) return meta.Season.Value == season.Value;
                string sTag = "s" + season.Value.ToString("00", CultureInfo.InvariantCulture);
                string sShort = "season " + season.Value.ToString(CultureInfo.InvariantCulture);
                string low = releaseName.ToLowerInvariant();
                return Regex.IsMatch(low, @"(?:^|[^a-z0-9])" + Regex.Escape(sTag) + @"(?:$|[^0-9])") ||
                       low.Contains(sShort);
            }
            return false;
        }

        public static string FormatRequestError(string prefix, Exception ex, params string[] secrets)
        {
            if (ex == null) return SanitizeError(prefix, secrets);
            Exception cur = ex;
            Exception deepest = ex;
            SocketException sock = null;
            WebException web = null;
            int depth = 0;
            while (cur != null && depth++ < 10)
            {
                if (cur is AggregateException agg && agg.InnerExceptions.Count > 0)
                {
                    cur = agg.InnerExceptions[0];
                    continue;
                }
                if (cur is SocketException se) sock = se;
                if (cur is WebException we) web = we;
                if (!string.IsNullOrWhiteSpace(cur.Message) &&
                    !cur.Message.Equals("An error occurred while sending the request.", StringComparison.OrdinalIgnoreCase))
                {
                    deepest = cur;
                }
                cur = cur.InnerException;
            }

            string detail;
            if (sock != null && (sock.SocketErrorCode == SocketError.ConnectionReset || sock.SocketErrorCode == SocketError.ConnectionAborted))
                detail = "Connection was reset by the server or network (check VPN/DNS, or try OpenSubtitles or SubDL).";
            else if (sock != null && sock.SocketErrorCode == SocketError.HostNotFound)
                detail = "Server host could not be resolved (check DNS or internet connection).";
            else if (sock != null && sock.SocketErrorCode == SocketError.TimedOut)
                detail = "Connection timed out.";
            else if (ex is TaskCanceledException)
                detail = "Request timed out.";
            else if (web != null && web.Status == WebExceptionStatus.TrustFailure)
                detail = "SSL/TLS certificate verification failed.";
            else if (web != null && web.Status == WebExceptionStatus.SecureChannelFailure)
                detail = "Secure TLS handshake failed.";
            else
            {
                string msg = deepest?.Message ?? ex.Message ?? "Network error.";
                if (msg.IndexOf("forcibly closed", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("connection was closed", StringComparison.OrdinalIgnoreCase) >= 0)
                    detail = "Connection was reset by the server or network (check VPN/DNS, or try OpenSubtitles or SubDL).";
                else
                    detail = msg;
            }
            return SanitizeError(prefix + ": " + detail, secrets);
        }

        // ---------------------------------------------------------------- security & encoding repair
        public static string SanitizeError(string message, params string[] secrets)
        {
            if (string.IsNullOrEmpty(message)) return "";
            string clean = message;
            if (secrets != null)
            {
                foreach (var sec in secrets)
                {
                    if (!string.IsNullOrWhiteSpace(sec) && sec.Length >= 3)
                    {
                        clean = clean.Replace(sec, "[redacted]");
                        try { clean = clean.Replace(Uri.EscapeDataString(sec), "[redacted]"); } catch { }
                    }
                }
            }
            clean = Regex.Replace(clean, @"(api_key=)[^&\s]+", "$1[redacted]", RegexOptions.IgnoreCase);
            return clean;
        }

        static bool LooksLikeWindows1256Arabic(byte[] data)
        {
            if (data == null || data.Length == 0) return false;
            int arabicHits = 0;
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                if ((b >= 0xC1 && b <= 0xDA) || (b >= 0xDF && b <= 0xED))
                {
                    arabicHits++;
                    if (arabicHits >= 4) return true;
                }
            }
            return false;
        }

        public static byte[] DecodeSubtitleBytesToUtf8(byte[] raw, string langCode)
        {
            if (raw == null || raw.Length == 0) return raw ?? new byte[0];

            // Handle UTF-16 BOMs if any
            if (raw.Length >= 2 && raw[0] == 0xFF && raw[1] == 0xFE)
            {
                string txt = Encoding.Unicode.GetString(raw, 2, raw.Length - 2);
                return new UTF8Encoding(false).GetBytes(txt);
            }
            if (raw.Length >= 2 && raw[0] == 0xFE && raw[1] == 0xFF)
            {
                string txt = Encoding.BigEndianUnicode.GetString(raw, 2, raw.Length - 2);
                return new UTF8Encoding(false).GetBytes(txt);
            }

            // Strip UTF-8 BOM if present
            int offset = (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) ? 3 : 0;
            try
            {
                var strictUtf8 = new UTF8Encoding(false, true);
                strictUtf8.GetString(raw, offset, raw.Length - offset);
                // Already valid UTF-8: preserve untouched
                return raw;
            }
            catch (DecoderFallbackException)
            {
                bool isArabic = NormalizeLangCode(langCode) == "ar" || LooksLikeWindows1256Arabic(raw);
                Encoding srcEnc;
                try { srcEnc = Encoding.GetEncoding(isArabic ? 1256 : 1252); }
                catch { srcEnc = Encoding.UTF8; }
                string decoded = srcEnc.GetString(raw);
                return new UTF8Encoding(false).GetBytes(decoded);
            }
        }

        // ---------------------------------------------------------------- safe zip extraction & save beside video
        public static bool IsAllowedSubExt(string fileName)
        {
            string ext = (Path.GetExtension(fileName) ?? "").ToLowerInvariant();
            return AllowedExts.Contains(ext);
        }

        public static OnlineSubExtractResult ExtractSubtitleFromZip(
            string zipPath, string destDir, string videoPathOrName, string langCode, string preferredEntry = null, int? preferredEpisode = null)
        {
            var res = new OnlineSubExtractResult { ZipTempPath = zipPath };
            if (string.IsNullOrEmpty(zipPath) || !File.Exists(zipPath))
            {
                res.Error = "Downloaded archive not found.";
                return res;
            }
            try
            {
                Directory.CreateDirectory(destDir);
                string fullDestDir = Path.GetFullPath(destDir);
                if (!fullDestDir.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    fullDestDir += Path.DirectorySeparatorChar;

                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    var validEntries = new List<ZipArchiveEntry>();
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue; // directory
                        if (!IsAllowedSubExt(entry.Name)) continue;
                        // Zip-slip guard
                        if (entry.FullName.Contains("..") || Path.IsPathRooted(entry.FullName)) continue;
                        string candidatePath = Path.GetFullPath(Path.Combine(fullDestDir, Path.GetFileName(entry.Name)));
                        if (!candidatePath.StartsWith(fullDestDir, StringComparison.OrdinalIgnoreCase)) continue;
                        validEntries.Add(entry);
                    }

                    if (validEntries.Count == 0)
                    {
                        res.Error = "No subtitle files (.srt, .ass, .ssa, .vtt) found in archive.";
                        return res;
                    }

                    ZipArchiveEntry chosen = null;
                    if (!string.IsNullOrEmpty(preferredEntry))
                    {
                        chosen = validEntries.FirstOrDefault(e =>
                            string.Equals(e.FullName, preferredEntry, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(e.Name, preferredEntry, StringComparison.OrdinalIgnoreCase));
                    }
                    else if (validEntries.Count == 1)
                    {
                        chosen = validEntries[0];
                    }
                    else
                    {
                        int? vidEp = preferredEpisode ?? SubtitleMatcher.EpisodeNumber(videoPathOrName);
                        if (vidEp.HasValue)
                        {
                            var epMatches = validEntries.Where(e => SubtitleMatcher.EpisodeNumber(e.Name) == vidEp.Value).ToList();
                            if (epMatches.Count == 1) chosen = epMatches[0];
                        }
                        if (chosen == null)
                        {
                            res.Ok = true;
                            res.AmbiguousEntries = validEntries.Select(e => e.FullName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                            return res;
                        }
                    }

                    if (chosen == null)
                    {
                        res.Error = "Selected subtitle was not found in archive.";
                        return res;
                    }

                    byte[] raw;
                    using (var es = chosen.Open())
                    using (var ms = new MemoryStream())
                    {
                        es.CopyTo(ms);
                        raw = ms.ToArray();
                    }

                    byte[] utf8 = DecodeSubtitleBytesToUtf8(raw, langCode);
                    string safeBase = SanitizeFileName(Path.GetFileNameWithoutExtension(chosen.Name));
                    string ext = Path.GetExtension(chosen.Name).ToLowerInvariant();
                    string outFile = Path.Combine(fullDestDir, safeBase + "_" + Guid.NewGuid().ToString("N").Substring(0, 6) + ext);
                    File.WriteAllBytes(outFile, utf8);

                    res.Ok = true;
                    res.ExtractedPath = outFile;
                    return res;
                }
            }
            catch (Exception ex)
            {
                res.Error = "Couldn't unpack subtitle archive: " + ex.Message;
                return res;
            }
        }

        static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "subtitle";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            string s = sb.ToString().Trim();
            return s.Length == 0 ? "subtitle" : (s.Length > 80 ? s.Substring(0, 80) : s);
        }

        public static string ResolveSaveBesidePath(string videoPath, string langCode, string subExt)
        {
            if (string.IsNullOrWhiteSpace(videoPath)) return null;
            string dir = Path.GetDirectoryName(videoPath);
            string stem = Path.GetFileNameWithoutExtension(videoPath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(stem)) return null;
            string ext = (subExt ?? ".srt").Trim().ToLowerInvariant();
            if (!ext.StartsWith(".")) ext = "." + ext;
            string code = NormalizeLangCode(langCode);
            string suffix = string.IsNullOrEmpty(code) ? "" : "." + code;
            string candidate = Path.Combine(dir, stem + suffix + ext);
            if (!File.Exists(candidate)) return candidate;
            for (int n = 2; n < 1000; n++)
            {
                string next = Path.Combine(dir, stem + suffix + "." + n.ToString(CultureInfo.InvariantCulture) + ext);
                if (!File.Exists(next)) return next;
            }
            return Path.Combine(dir, stem + suffix + "." + Guid.NewGuid().ToString("N").Substring(0, 4) + ext);
        }

        // ---------------------------------------------------------------- JSON parsing helpers (pure & testable)
        static string Str(Dictionary<string, object> d, params string[] keys)
        {
            if (d == null) return "";
            foreach (var k in keys)
            {
                if (d.TryGetValue(k, out var v) && v != null)
                {
                    if (v is string s) return s.Trim();
                    if (v is double num) return num.ToString("0", CultureInfo.InvariantCulture);
                    if (v is bool b) return b ? "true" : "false";
                }
            }
            return "";
        }

        static bool Bool(Dictionary<string, object> d, params string[] keys)
        {
            if (d == null) return false;
            foreach (var k in keys)
            {
                if (d.TryGetValue(k, out var v) && v != null)
                {
                    if (v is bool b) return b;
                    if (v is double num) return Math.Abs(num) > 0.001;
                    if (v is string s) return s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
            }
            return false;
        }

        static string StrOrJoinList(Dictionary<string, object> d, params string[] keys)
        {
            if (d == null) return "";
            foreach (var k in keys)
            {
                if (!d.TryGetValue(k, out var v) || v == null) continue;
                if (v is string s && !string.IsNullOrWhiteSpace(s)) return s.Trim();
                if (v is List<object> list && list.Count > 0)
                {
                    var parts = list.Select(x => x?.ToString()?.Trim()).Where(x => !string.IsNullOrEmpty(x)).ToList();
                    if (parts.Count > 0) return string.Join(" / ", parts);
                }
            }
            return "";
        }

        public static List<OnlineSubTitleItem> ParseSubSourceSearch(string json)
        {
            var titles = new List<OnlineSubTitleItem>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return titles;

            List<object> arr = null;
            if (root.TryGetValue("data", out var dObj) && dObj is List<object> dList) arr = dList;
            else if (root.TryGetValue("results", out var rObj) && rObj is List<object> rList) arr = rList;
            if (arr == null) return titles;

            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                string id = Str(d, "movieId", "id");
                string title = Str(d, "title", "name");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title)) continue;
                string year = Str(d, "releaseYear", "year");
                string rawType = Str(d, "type");
                string type = rawType.IndexOf("tv", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              rawType.IndexOf("series", StringComparison.OrdinalIgnoreCase) >= 0 ? "Series" : "Movie";
                titles.Add(new OnlineSubTitleItem
                {
                    Provider = OnlineSubProvider.SubSource,
                    Id = id,
                    Title = title,
                    Year = year,
                    Type = type,
                });
            }
            return titles;
        }

        public static List<OnlineSubItem> ParseSubSourceSubtitles(string json, bool hideHi, OnlineSubLangFilter langFilter = OnlineSubLangFilter.All)
        {
            var subs = new List<OnlineSubItem>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return subs;

            List<object> arr = null;
            if (root.TryGetValue("data", out var dObj) && dObj is List<object> dList) arr = dList;
            else if (root.TryGetValue("subtitles", out var sObj) && sObj is List<object> sList) arr = sList;
            if (arr == null) return subs;

            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                string id = Str(d, "subtitleId", "id");
                if (string.IsNullOrEmpty(id)) continue;
                bool hi = Bool(d, "hearingImpaired", "hi");
                if (hideHi && hi) continue;

                string rawLang = Str(d, "language", "lang");
                string code = NormalizeLangCode(rawLang);
                if (!MatchesLangFilter(code, langFilter)) continue;

                string rel = StrOrJoinList(d, "releaseInfo", "releaseName", "release_name", "name");
                if (string.IsNullOrEmpty(rel)) rel = "Subtitle #" + id;

                string author = Str(d, "author", "uploader", "contributor");
                if (string.IsNullOrEmpty(author) && d.TryGetValue("contributor", out var cObj) && cObj is Dictionary<string, object> cDict)
                    author = Str(cDict, "displayname", "username", "name");
                string comment = Str(d, "commentary", "comment");

                subs.Add(new OnlineSubItem
                {
                    Provider = OnlineSubProvider.SubSource,
                    Id = id,
                    ReleaseName = rel,
                    LangCode = code,
                    LangLabel = string.IsNullOrEmpty(code) ? "?" : code.ToUpperInvariant(),
                    HearingImpaired = hi,
                    Author = author,
                    Comment = comment,
                    DownloadUrl = SubSourceBase + "/subtitles/" + Uri.EscapeDataString(id) + "/download",
                });
            }
            return subs;
        }

        public static (List<OnlineSubTitleItem> Titles, List<OnlineSubItem> Subtitles) ParseSubDlResponse(
            string json, OnlineSubLangFilter langFilter, bool hideHi)
        {
            var titles = new List<OnlineSubTitleItem>();
            var subs = new List<OnlineSubItem>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return (titles, subs);

            var titleMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetValue("results", out var rObj) && rObj is List<object> rList)
            {
                foreach (var item in rList)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    string id = Str(d, "sd_id", "imdb_id", "tmdb_id");
                    string name = Str(d, "name", "title");
                    if (string.IsNullOrEmpty(name)) continue;
                    string year = Str(d, "year");
                    if (string.IsNullOrEmpty(year))
                    {
                        string rd = Str(d, "release_date");
                        if (rd.Length >= 4) year = rd.Substring(0, 4);
                    }
                    string rawType = Str(d, "type");
                    string type = rawType.IndexOf("tv", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  rawType.IndexOf("series", StringComparison.OrdinalIgnoreCase) >= 0 ? "Series" : "Movie";
                    if (!string.IsNullOrEmpty(id)) titleMap[id] = name;
                    titles.Add(new OnlineSubTitleItem
                    {
                        Provider = OnlineSubProvider.SubDl,
                        Id = id,
                        Title = name,
                        Year = year,
                        Type = type,
                    });
                }
            }

            if (root.TryGetValue("subtitles", out var sObj) && sObj is List<object> sList)
            {
                foreach (var item in sList)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    bool hi = Bool(d, "hi", "hearing_impaired");
                    if (hideHi && hi) continue;

                    string rawLang = Str(d, "lang", "language");
                    string code = NormalizeLangCode(rawLang);
                    if (!MatchesLangFilter(code, langFilter)) continue;

                    string url = Str(d, "url");
                    if (string.IsNullOrEmpty(url)) continue;
                    string dlUrl = url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                        ? url
                        : SubDlDownloadHost + (url.StartsWith("/") ? url : "/" + url);

                    string rel = Str(d, "release_name", "name");
                    if (string.IsNullOrEmpty(rel)) rel = StrOrJoinList(d, "releases");
                    if (string.IsNullOrEmpty(rel)) rel = "Subtitle";

                    string sdId = Str(d, "sd_id");
                    string titleName = (!string.IsNullOrEmpty(sdId) && titleMap.TryGetValue(sdId, out var tn)) ? tn : "";
                    string author = Str(d, "author");
                    string comment = Str(d, "comment");

                    var unpack = new List<string>();
                    if (d.TryGetValue("unpack_files", out var uObj) && uObj is List<object> uList)
                    {
                        foreach (var u in uList)
                        {
                            string s = u?.ToString()?.Trim();
                            if (!string.IsNullOrEmpty(s)) unpack.Add(s);
                        }
                    }

                    subs.Add(new OnlineSubItem
                    {
                        Provider = OnlineSubProvider.SubDl,
                        Id = url,
                        TitleId = sdId,
                        TitleName = titleName,
                        ReleaseName = rel,
                        LangCode = code,
                        LangLabel = string.IsNullOrEmpty(code) ? "?" : code.ToUpperInvariant(),
                        HearingImpaired = hi,
                        Author = author,
                        Comment = comment,
                        DownloadUrl = dlUrl,
                        UnpackFiles = unpack,
                    });
                }
            }
            return (titles, subs);
        }

        public static List<OnlineSubTitleItem> ParseCinemetaSearch(string json, string fallbackType = "Movie")
        {
            var titles = new List<OnlineSubTitleItem>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return titles;
            if (!root.TryGetValue("metas", out var mObj) || !(mObj is List<object> arr)) return titles;

            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                string id = Str(d, "imdb_id", "id");
                string title = Str(d, "name", "title");
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(title)) continue;
                string year = Str(d, "releaseInfo", "year");
                if (year.Length > 4)
                {
                    var ym = Regex.Match(year, @"(19|20)\d{2}");
                    if (ym.Success) year = ym.Value;
                }
                string rawType = Str(d, "type");
                string type = string.IsNullOrEmpty(rawType)
                    ? fallbackType
                    : (rawType.IndexOf("series", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       rawType.IndexOf("tv", StringComparison.OrdinalIgnoreCase) >= 0 ? "Series" : "Movie");
                titles.Add(new OnlineSubTitleItem
                {
                    Provider = OnlineSubProvider.OpenSubtitles,
                    Id = id,
                    Title = title,
                    Year = year,
                    Type = type,
                });
            }
            return titles;
        }

        public static List<OnlineSubItem> ParseOpenSubtitlesList(string json, OnlineSubLangFilter langFilter, bool hideHi)
        {
            var subs = new List<OnlineSubItem>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return subs;
            if (!root.TryGetValue("subtitles", out var sObj) || !(sObj is List<object> arr)) return subs;

            foreach (var item in arr)
            {
                var d = item as Dictionary<string, object>;
                if (d == null) continue;
                string url = Str(d, "url");
                if (string.IsNullOrEmpty(url)) continue;

                string rawLang = Str(d, "lang", "language");
                string code = NormalizeLangCode(rawLang);
                if (!MatchesLangFilter(code, langFilter)) continue;

                string id = Str(d, "id");
                string rel = Str(d, "movieReleaseName", "subtitleFileName", "release_name", "name");
                if (string.IsNullOrEmpty(rel)) rel = "Subtitle #" + (string.IsNullOrEmpty(id) ? (subs.Count + 1).ToString(CultureInfo.InvariantCulture) : id);

                bool hi = Bool(d, "hi", "hearingImpaired", "hearing_impaired") ||
                          Regex.IsMatch(rel, @"(?:^|[\s._\-\[\(])(?:HI|SDH)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase);
                if (hideHi && hi) continue;

                string author = Str(d, "releaseGroup", "author", "uploader");
                subs.Add(new OnlineSubItem
                {
                    Provider = OnlineSubProvider.OpenSubtitles,
                    Id = string.IsNullOrEmpty(id) ? url : id,
                    ReleaseName = rel,
                    LangCode = code,
                    LangLabel = string.IsNullOrEmpty(code) ? "?" : code.ToUpperInvariant(),
                    HearingImpaired = hi,
                    Author = author,
                    DownloadUrl = url,
                });
            }
            return subs;
        }

        // ---------------------------------------------------------------- live HTTP API calls
        static string FriendlyHttpError(HttpStatusCode status, bool requiresKey = true)
        {
            int code = (int)status;
            if (code == 401 || code == 403) return requiresKey ? "Invalid API key. Check your key or enter a new one." : "Subtitle server refused the request (" + code + ").";
            if (code == 429) return "Rate limit reached. Please wait a moment and try again.";
            if (code == 404) return "No matching subtitles found.";
            return "Subtitle server returned an error (" + code + ").";
        }

        public static async Task<OnlineSubSearchResult> SearchOpenSubtitlesTitlesAsync(string query, CancellationToken ct)
        {
            var res = new OnlineSubSearchResult();
            if (string.IsNullOrWhiteSpace(query)) { res.Error = "Enter a title to search."; return res; }
            string q = Uri.EscapeDataString(query.Trim());
            string movieUrl = CinemetaBase + "/catalog/movie/top/search=" + q + ".json";
            string seriesUrl = CinemetaBase + "/catalog/series/top/search=" + q + ".json";

            async Task<(bool Ok, List<OnlineSubTitleItem> Items, string Err)> FetchCatalog(string url, string kind)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return (false, null, FriendlyHttpError(resp.StatusCode, false));
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        return (true, ParseCinemetaSearch(body, kind), null);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { return (false, null, FormatRequestError("Couldn't reach OpenSubtitles catalog", ex)); }
            }

            try
            {
                var movieTask = FetchCatalog(movieUrl, "Movie");
                var seriesTask = FetchCatalog(seriesUrl, "Series");
                await Task.WhenAll(movieTask, seriesTask).ConfigureAwait(false);

                var mr = movieTask.Result;
                var sr = seriesTask.Result;
                if (!mr.Ok && !sr.Ok)
                {
                    res.Error = mr.Err ?? sr.Err ?? "Couldn't reach OpenSubtitles catalog.";
                    return res;
                }

                // Interleave series and movies so both show near the top, deduping by IMDb ID
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var mList = mr.Items ?? new List<OnlineSubTitleItem>();
                var sList = sr.Items ?? new List<OnlineSubTitleItem>();
                int max = Math.Max(mList.Count, sList.Count);
                for (int i = 0; i < max && res.Titles.Count < 24; i++)
                {
                    if (i < sList.Count && seen.Add(sList[i].Id)) res.Titles.Add(sList[i]);
                    if (i < mList.Count && seen.Add(mList[i].Id) && res.Titles.Count < 24) res.Titles.Add(mList[i]);
                }
                res.Ok = true;
                return res;
            }
            catch (OperationCanceledException) { res.Error = ""; return res; }
            catch (Exception ex)
            {
                res.Error = FormatRequestError("Couldn't reach OpenSubtitles catalog", ex);
                return res;
            }
        }

        public static async Task<OnlineSubSearchResult> ListOpenSubtitlesAsync(
            string imdbId, bool isSeries, int? season, int? episode, OnlineSubLangFilter langFilter, bool hideHi, CancellationToken ct)
        {
            var res = new OnlineSubSearchResult();
            if (string.IsNullOrWhiteSpace(imdbId)) { res.Error = "Pick a title first."; return res; }

            string idPart = Uri.EscapeDataString(imdbId.Trim());
            string url;
            if (isSeries)
            {
                int sNum = season.HasValue && season.Value > 0 ? season.Value : 1;
                int eNum = episode.HasValue && episode.Value > 0 ? episode.Value : 1;
                url = OpenSubtitlesBase + "/subtitles/series/" + idPart + ":" +
                      sNum.ToString(CultureInfo.InvariantCulture) + ":" +
                      eNum.ToString(CultureInfo.InvariantCulture) + ".json";
            }
            else
            {
                url = OpenSubtitlesBase + "/subtitles/movie/" + idPart + ".json";
            }

            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) { res.Error = FriendlyHttpError(resp.StatusCode, false); return res; }
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    res.Subtitles = ParseOpenSubtitlesList(body, langFilter, hideHi);
                    res.Ok = true;
                    return res;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { res.Error = ""; return res; }
            catch (Exception ex)
            {
                res.Error = FormatRequestError("Couldn't reach OpenSubtitles", ex);
                return res;
            }
        }

        public static async Task<OnlineSubSearchResult> SearchSubSourceTitlesAsync(string query, string apiKey, CancellationToken ct)
        {
            var res = new OnlineSubSearchResult();
            if (string.IsNullOrWhiteSpace(apiKey)) { res.Error = "Enter your SubSource API key first."; return res; }
            if (string.IsNullOrWhiteSpace(query)) { res.Error = "Enter a title to search."; return res; }

            string url = SubSourceBase + "/movies/search?searchType=text&q=" + Uri.EscapeDataString(query.Trim());
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("X-API-Key", apiKey.Trim());
                    using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) { res.Error = FriendlyHttpError(resp.StatusCode); return res; }
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        res.Titles = ParseSubSourceSearch(body);
                        res.Ok = true;
                        return res;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { res.Error = ""; return res; }
            catch (Exception ex)
            {
                res.Error = FormatRequestError("Couldn't reach SubSource", ex, apiKey);
                return res;
            }
        }

        public static async Task<OnlineSubSearchResult> ListSubSourceSubtitlesAsync(
            string movieId, OnlineSubLangFilter langFilter, bool hideHi, string apiKey, CancellationToken ct)
        {
            var res = new OnlineSubSearchResult();
            if (string.IsNullOrWhiteSpace(apiKey)) { res.Error = "Enter your SubSource API key first."; return res; }
            if (string.IsNullOrWhiteSpace(movieId)) { res.Error = "Pick a title first."; return res; }

            string langParam = SubSourceLangParam(langFilter);
            string url = SubSourceBase + "/subtitles?movieId=" + Uri.EscapeDataString(movieId);
            if (!string.IsNullOrEmpty(langParam)) url += "&language=" + Uri.EscapeDataString(langParam);

            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    req.Headers.TryAddWithoutValidation("X-API-Key", apiKey.Trim());
                    using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) { res.Error = FriendlyHttpError(resp.StatusCode); return res; }
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        res.Subtitles = ParseSubSourceSubtitles(body, hideHi, langFilter);
                        res.Ok = true;
                        return res;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { res.Error = ""; return res; }
            catch (Exception ex)
            {
                res.Error = FormatRequestError("Couldn't load SubSource subtitles", ex, apiKey);
                return res;
            }
        }

        public static async Task<OnlineSubSearchResult> SearchSubDlAsync(
            string query, OnlineSubLangFilter langFilter, bool hideHi, string apiKey, CancellationToken ct,
            int? season = null, int? episode = null)
        {
            var res = new OnlineSubSearchResult();
            if (string.IsNullOrWhiteSpace(apiKey)) { res.Error = "Enter your SubDL API key first."; return res; }
            if (string.IsNullOrWhiteSpace(query)) { res.Error = "Enter a title to search."; return res; }

            string BuildUrl(int? sNum, int? eNum)
            {
                var sb = new StringBuilder(SubDlBase);
                sb.Append("?api_key=").Append(Uri.EscapeDataString(apiKey.Trim()));
                sb.Append("&film_name=").Append(Uri.EscapeDataString(query.Trim()));
                string langParam = SubDlLangParam(langFilter);
                if (!string.IsNullOrEmpty(langParam)) sb.Append("&languages=").Append(Uri.EscapeDataString(langParam));
                if (sNum.HasValue && sNum.Value > 0) sb.Append("&season_number=").Append(sNum.Value.ToString(CultureInfo.InvariantCulture));
                if (eNum.HasValue && eNum.Value > 0) sb.Append("&episode_number=").Append(eNum.Value.ToString(CultureInfo.InvariantCulture));
                sb.Append("&subs_per_page=30&releases=1&comment=1&unpack=1");
                if (hideHi) sb.Append("&hi=0");
                return sb.ToString();
            }

            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, BuildUrl(season, episode)))
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) { res.Error = FriendlyHttpError(resp.StatusCode); return res; }
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var parsed = ParseSubDlResponse(body, langFilter, hideHi);

                    // Fallback to full-season packs if episode-specific query returned zero subtitles
                    if (parsed.Subtitles.Count == 0 && episode.HasValue && episode.Value > 0 && !ct.IsCancellationRequested)
                    {
                        using (var req2 = new HttpRequestMessage(HttpMethod.Get, BuildUrl(season, null)))
                        using (var resp2 = await Http.SendAsync(req2, ct).ConfigureAwait(false))
                        {
                            if (resp2.IsSuccessStatusCode)
                            {
                                string body2 = await resp2.Content.ReadAsStringAsync().ConfigureAwait(false);
                                var parsed2 = ParseSubDlResponse(body2, langFilter, hideHi);
                                if (parsed2.Subtitles.Count > 0) parsed = parsed2;
                            }
                        }
                    }

                    res.Titles = parsed.Titles;
                    res.Subtitles = parsed.Subtitles;
                    res.Ok = true;
                    return res;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { res.Error = ""; return res; }
            catch (Exception ex)
            {
                res.Error = FormatRequestError("Couldn't reach SubDL", ex, apiKey);
                return res;
            }
        }

        public static async Task<OnlineSubExtractResult> DownloadAndExtractAsync(
            OnlineSubItem item, string apiKey, string videoPathOrName, CancellationToken ct, int? preferredEpisode = null)
        {
            var res = new OnlineSubExtractResult();
            if (item == null || string.IsNullOrWhiteSpace(item.DownloadUrl))
            {
                res.Error = "Missing download link.";
                return res;
            }
            try
            {
                Directory.CreateDirectory(TempDir);
                using (var req = new HttpRequestMessage(HttpMethod.Get, item.DownloadUrl))
                {
                    if (item.Provider == OnlineSubProvider.SubSource && !string.IsNullOrWhiteSpace(apiKey))
                        req.Headers.TryAddWithoutValidation("X-API-Key", apiKey.Trim());
                    using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) { res.Error = FriendlyHttpError(resp.StatusCode, item.Provider != OnlineSubProvider.OpenSubtitles); return res; }
                        byte[] data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (data == null || data.Length < 4) { res.Error = "Downloaded file was empty."; return res; }

                        // GZIP signature 0x1F 0x8B (OpenSubtitles / CDN gz payloads)
                        if (data[0] == 0x1F && data[1] == 0x8B)
                        {
                            using (var msIn = new MemoryStream(data))
                            using (var gz = new GZipStream(msIn, CompressionMode.Decompress))
                            using (var msOut = new MemoryStream())
                            {
                                gz.CopyTo(msOut);
                                data = msOut.ToArray();
                            }
                            if (data.Length < 4) { res.Error = "Downloaded archive was empty."; return res; }
                        }

                        // ZIP signature PK\x03\x04
                        if (data[0] == 0x50 && data[1] == 0x4B)
                        {
                            string zipFile = Path.Combine(TempDir, "dl_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".zip");
                            File.WriteAllBytes(zipFile, data);
                            return ExtractSubtitleFromZip(zipFile, TempDir, videoPathOrName, item.LangCode, null, preferredEpisode);
                        }
                        else
                        {
                            // Direct subtitle file (.srt / .vtt / .ass)
                            byte[] utf8 = DecodeSubtitleBytesToUtf8(data, item.LangCode);
                            string ext = DetectDirectSubExt(utf8, item.DownloadUrl, item.ReleaseName);
                            string outFile = Path.Combine(TempDir, "sub_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ext);
                            File.WriteAllBytes(outFile, utf8);
                            res.Ok = true;
                            res.ExtractedPath = outFile;
                            return res;
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { res.Error = ""; return res; }
            catch (Exception ex)
            {
                res.Error = FormatRequestError("Couldn't download subtitle", ex, apiKey);
                return res;
            }
        }

        static string DetectDirectSubExt(byte[] utf8Bytes, string url, string releaseName)
        {
            try
            {
                string head = Encoding.UTF8.GetString(utf8Bytes, 0, Math.Min(64, utf8Bytes.Length)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
                if (head.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase)) return ".vtt";
                if (head.StartsWith("[Script Info]", StringComparison.OrdinalIgnoreCase)) return ".ass";
            }
            catch { }
            string check = (url ?? "") + " " + (releaseName ?? "");
            if (check.IndexOf(".vtt", StringComparison.OrdinalIgnoreCase) >= 0) return ".vtt";
            if (check.IndexOf(".ass", StringComparison.OrdinalIgnoreCase) >= 0) return ".ass";
            return ".srt";
        }
    }
}
