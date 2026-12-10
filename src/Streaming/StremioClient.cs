using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class StremioManifest
    {
        public string BaseUrl;
        public string Id;
        public string Name;
        public string Version;
        public string Description;
        public List<string> Types = new List<string>();
        public List<string> Resources = new List<string>();

        public bool SupportsStream =>
            Resources.Any(r => string.Equals(r, "stream", StringComparison.OrdinalIgnoreCase));
    }

    sealed class StremioCatalogItem
    {
        public string ImdbId;
        public string Type; // "movie" or "series"
        public string Name;
        public string Year;
        public string PosterUrl;
        public string ImdbRating;
        public List<string> Genres = new List<string>();
        public string Country;
        public string Description;

        public bool IsSeries => string.Equals(Type, "series", StringComparison.OrdinalIgnoreCase);

        public string SubtitleText
        {
            get
            {
                var parts = new List<string>();
                if (Genres != null && Genres.Count > 0)
                    parts.Add(string.Join(" · ", Genres.Take(3)));
                if (!string.IsNullOrWhiteSpace(ImdbRating))
                    parts.Add("★ " + ImdbRating.Trim());
                return string.Join(" · ", parts);
            }
        }
    }

    sealed class StremioEpisode
    {
        public string Id;
        public int Season;
        public int Episode;
        public string Title;
        public string Released;
        public string Overview;

        public string Badge => "E" + Episode.ToString("00", CultureInfo.InvariantCulture);

        public string StreamId(string imdbId) =>
            string.IsNullOrWhiteSpace(imdbId)
                ? (Id ?? "")
                : imdbId.Trim() + ":" + Season.ToString(CultureInfo.InvariantCulture) + ":" + Episode.ToString(CultureInfo.InvariantCulture);
    }

    sealed class StremioSeason
    {
        public int Number;
        public string Label;
        public List<StremioEpisode> Episodes = new List<StremioEpisode>();
    }

    sealed class StremioSeriesMeta
    {
        public string ImdbId;
        public string Name;
        public string Year;
        public string PosterUrl;
        public string Country;
        public List<string> Genres = new List<string>();
        public List<StremioSeason> Seasons = new List<StremioSeason>();
    }

    sealed class StremioStream
    {
        public string AddonName;
        public string RawName;
        public string RawTitle;
        public string Url;
        public string InfoHash;
        public int? FileIdx;
        public List<string> Sources = new List<string>();
        public string MagnetUri;

        // Parsed clean badge fields
        public string Resolution;
        public string HdrTag;
        public string SizeText;
        public long SizeBytes;
        public int Seeders;
        public bool IsDebrid;
        public string DebridTag;
        public string CleanTitle;

        public bool IsDirect => !string.IsNullOrWhiteSpace(Url);
        public int? PreferredTorrFileId => FileIdx.HasValue && FileIdx.Value >= 0 ? FileIdx.Value + 1 : (int?)null;
    }

    sealed class StreamPick
    {
        public string Url;
        public bool IsDirectHttp;
        public int? PreferredFileId;
        public string DisplayTitle;
        public bool DownloadAndSave;
        public DownloadMode Mode = DownloadMode.StreamOnly;
        public string PackFolderName;
        public long KnownSizeBytes;
        public string SuggestedFileName;
        public bool ForceP2P;
        public bool CleanName;          // a Movies & Series pick: saved as "Title (Year)" / "Show SxxExx" (see MediaNaming)
        public StreamMediaId Media;     // a Movies & Series pick: the exact title and episode, for the online subtitle lookup
        public BatchPick Batch;         // chosen in the season-pack episode picker
    }

    // Zero-dependency Stremio Addon + Cinemeta client.
    // Never hardcodes third-party stream addon URLs; users supply their own addon manifest URLs.
    sealed class StremioClient : IDisposable
    {
        public const string CinemetaBaseUrl = "https://v3-cinemeta.strem.io";
        public const string UserAgent = "Blend/1.3 (Windows NT 10.0; Win64; x64)";

        static readonly string[] FallbackTrackers =
        {
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://open.stealth.si:80/announce",
            "udp://tracker.torrent.eu.org:451/announce",
            "udp://exodus.desync.com:6969/announce",
        };

        static readonly Regex Rx4K = new Regex(@"(?:^|[\s._\-\[\(\|/])(2160p|4K|UHD|3840[x×]2160)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx1080 = new Regex(@"(?:^|[\s._\-\[\(\|/])(1080p|1920[x×]1080)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx720 = new Regex(@"(?:^|[\s._\-\[\(\|/])(720p|1280[x×]720)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx480 = new Regex(@"(?:^|[\s._\-\[\(\|/])(480p|(?:848|854|720|640)[x×]480)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxDv = new Regex(@"(?:^|[\s._\-\[\(\|/])(DV|DoVi|Dolby[\s._-]?Vision)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxHdr10Plus = new Regex(@"(?:^|[\s._\-\[\(\|/])(HDR10\+|HDR10Plus)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxHdr = new Regex(@"(?:^|[\s._\-\[\(\|/])(HDR10|HDR)(?=$|[\s._\-\]\)\|/])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxSeedEmoji = new Regex(@"👤\s*(\d+)", RegexOptions.Compiled);
        static readonly Regex RxSeedWord = new Regex(@"\b(?:seeders?|seeds?)\s*[:=]?\s*(\d+)\b|\b(\d+)\s*(?:seeders?|seeds?)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSizeEmoji = new Regex(@"💾\s*([\d.]+)\s*(TiB|GiB|MiB|KiB|TB|GB|MB|KB)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSizeAny = new Regex(@"\b([\d.]+)\s*(TiB|GiB|MiB|KiB|TB|GB|MB|KB)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxDebrid = new Regex(@"(\[(?:RD|AD|PM|TB|DL|ED|OC|PK|Offcloud|Debrid)[+\s]?\]|\b(?:RD\+|AD\+|PM\+|TB\+|DL\+|ED\+|OC\+|Real-?Debrid|AllDebrid|Premiumize|TorBox|Debrid)\b|⚡)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxYear = new Regex(@"\b(19\d{2}|20\d{2})(?:\s*[-–—]\s*(19\d{2}|20\d{2})?)?", RegexOptions.Compiled);
        static readonly Regex RxHexHash = new Regex(@"^[0-9a-fA-F]{40}$", RegexOptions.Compiled);
        static readonly Regex RxBase32Hash = new Regex(@"^[A-Za-z2-7]{32}$", RegexOptions.Compiled);
        static readonly Regex RxMetaLine = new Regex(@"^[\s👤💾⚙️🔥⚡🌟🎬📺🔊🌍🌐🏴🏳️]*(?:👤|💾|⚙️)", RegexOptions.Compiled);

        readonly HttpClient http;
        readonly object posterGate = new object();
        readonly Dictionary<string, Bitmap> posterCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly LinkedList<string> posterLru = new LinkedList<string>();
        const int MaxPosterCache = 64;

        public Func<string, CancellationToken, Task<string>> FetchOverride = null;
        public Func<string, CancellationToken, Task<byte[]>> FetchBytesOverride = null;

        public StremioClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
            http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json, */*");
        }

        // ---------------------------------------------------------------- URL normalization & addon helpers
        public static string NormalizeAddonBaseUrl(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            if (s.StartsWith("stremio://", StringComparison.OrdinalIgnoreCase))
                s = "https://" + s.Substring("stremio://".Length);

            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return null;

            // Strip fragment
            int hashIdx = s.IndexOf('#');
            if (hashIdx >= 0) s = s.Substring(0, hashIdx);

            // Strip query only if it was appended to manifest.json
            int qIdx = s.IndexOf('?');
            string query = "";
            if (qIdx >= 0)
            {
                query = s.Substring(qIdx);
                s = s.Substring(0, qIdx);
            }

            s = s.TrimEnd('/');
            if (s.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - "/manifest.json".Length).TrimEnd('/');
                query = "";
            }

            if (!Uri.TryCreate(s + query, UriKind.Absolute, out var uri)) return null;
            if (string.IsNullOrWhiteSpace(uri.Host)) return null;
            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
                return null;

            return s;
        }

        public static string BuildManifestUrl(string baseUrl)
        {
            string norm = NormalizeAddonBaseUrl(baseUrl);
            return string.IsNullOrEmpty(norm) ? null : norm + "/manifest.json";
        }

        public static string ShortAddonLabel(string baseUrl)
        {
            string norm = NormalizeAddonBaseUrl(baseUrl);
            if (string.IsNullOrEmpty(norm)) return baseUrl ?? "";
            try
            {
                var uri = new Uri(norm);
                string host = uri.Host;
                bool hasConfig = !string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath.Length > 1;
                return hasConfig ? host + " (configured)" : host;
            }
            catch { return norm; }
        }

        // ---------------------------------------------------------------- Pure anime filter (unit-tested)
        public static bool IsAnimeEntry(IEnumerable<string> genres, string country)
        {
            if (genres == null || string.IsNullOrWhiteSpace(country)) return false;
            bool isAnimation = false;
            foreach (var g in genres)
            {
                if (!string.IsNullOrWhiteSpace(g) && string.Equals(g.Trim(), "Animation", StringComparison.OrdinalIgnoreCase))
                {
                    isAnimation = true;
                    break;
                }
            }
            if (!isAnimation) return false;

            if (country.IndexOf("Japan", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;

            foreach (var part in country.Split(new[] { ',', '/', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(part.Trim(), "JP", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        static bool HasAnimationGenre(IEnumerable<string> genres)
        {
            if (genres == null) return false;
            foreach (var g in genres)
                if (!string.IsNullOrWhiteSpace(g) && string.Equals(g.Trim(), "Animation", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        // ---------------------------------------------------------------- Pure JSON parsers (unit-tested)
        public static StremioManifest ParseManifest(string json, string baseUrl = null)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) return null;
            string name = (MiniJson.Str(root, "name") ?? "").Trim();
            string id = (MiniJson.Str(root, "id") ?? "").Trim();
            if (name.Length == 0 && id.Length == 0) return null;

            var m = new StremioManifest
            {
                BaseUrl = NormalizeAddonBaseUrl(baseUrl) ?? baseUrl ?? "",
                Id = id,
                Name = name.Length > 0 ? name : id,
                Version = (MiniJson.Str(root, "version") ?? "").Trim(),
                Description = (MiniJson.Str(root, "description") ?? "").Trim(),
            };

            var typesArr = MiniJson.Arr(root, "types");
            if (typesArr != null)
            {
                foreach (var t in typesArr)
                {
                    string s = (t as string)?.Trim();
                    if (!string.IsNullOrEmpty(s)) m.Types.Add(s);
                }
            }

            var resArr = MiniJson.Arr(root, "resources");
            if (resArr != null)
            {
                foreach (var r in resArr)
                {
                    if (r is string rs && !string.IsNullOrWhiteSpace(rs))
                    {
                        m.Resources.Add(rs.Trim());
                    }
                    else if (r is Dictionary<string, object> ro)
                    {
                        string rn = (MiniJson.Str(ro, "name") ?? "").Trim();
                        if (rn.Length > 0) m.Resources.Add(rn);
                    }
                }
            }

            return m;
        }

        public static List<StremioCatalogItem> ParseCatalog(string json, string fallbackType = "movie")
        {
            var list = new List<StremioCatalogItem>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            var metas = MiniJson.Arr(root, "metas");
            if (metas == null) return list;

            foreach (var entry in metas)
            {
                var o = entry as Dictionary<string, object>;
                if (o == null) continue;
                string id = (MiniJson.Str(o, "imdb_id") ?? MiniJson.Str(o, "id") ?? "").Trim();
                string name = (MiniJson.Str(o, "name") ?? "").Trim();
                if (id.Length == 0 || name.Length == 0) continue;

                string type = (MiniJson.Str(o, "type") ?? fallbackType ?? "movie").Trim().ToLowerInvariant();
                if (type != "movie" && type != "series") type = fallbackType;

                string year = ExtractYear(MiniJson.Str(o, "releaseInfo") ?? MiniJson.Str(o, "year"));
                string poster = (MiniJson.Str(o, "poster") ?? "").Trim();
                string rating = (MiniJson.Str(o, "imdbRating") ?? "").Trim();
                if (rating.Length == 0 && o.TryGetValue("imdbRating", out var rv) && rv is double rd && rd > 0)
                    rating = rd.ToString("0.0", CultureInfo.InvariantCulture);

                var genres = ReadStringList(o, "genres") ?? ReadStringList(o, "genre") ?? new List<string>();
                string country = (MiniJson.Str(o, "country") ?? "").Trim();
                string desc = (MiniJson.Str(o, "description") ?? "").Trim();

                list.Add(new StremioCatalogItem
                {
                    ImdbId = id,
                    Type = type,
                    Name = name,
                    Year = year,
                    PosterUrl = poster,
                    ImdbRating = rating,
                    Genres = genres,
                    Country = country,
                    Description = desc,
                });
            }
            return list;
        }

        public static StremioSeriesMeta ParseSeriesMeta(string json)
        {
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            var meta = MiniJson.Obj(root, "meta") ?? root;
            if (meta == null) return null;

            string id = (MiniJson.Str(meta, "imdb_id") ?? MiniJson.Str(meta, "id") ?? "").Trim();
            string name = (MiniJson.Str(meta, "name") ?? "").Trim();
            if (id.Length == 0 && name.Length == 0) return null;

            var result = new StremioSeriesMeta
            {
                ImdbId = id,
                Name = name,
                Year = ExtractYear(MiniJson.Str(meta, "releaseInfo") ?? MiniJson.Str(meta, "year")),
                PosterUrl = (MiniJson.Str(meta, "poster") ?? "").Trim(),
                Country = (MiniJson.Str(meta, "country") ?? "").Trim(),
                Genres = ReadStringList(meta, "genres") ?? ReadStringList(meta, "genre") ?? new List<string>(),
            };

            var videos = MiniJson.Arr(meta, "videos");
            if (videos != null)
            {
                var bySeason = new Dictionary<int, List<StremioEpisode>>();
                foreach (var v in videos)
                {
                    var o = v as Dictionary<string, object>;
                    if (o == null) continue;
                    int season = ReadInt(o, "season", -1);
                    int ep = ReadInt(o, "episode", -1);
                    if (ep < 0) ep = ReadInt(o, "number", -1);
                    if (season < 0 || ep < 0) continue;

                    string epTitle = (MiniJson.Str(o, "name") ?? MiniJson.Str(o, "title") ?? "").Trim();
                    if (epTitle.Length == 0) epTitle = "Episode " + ep.ToString(CultureInfo.InvariantCulture);

                    string released = FormatReleasedDate(MiniJson.Str(o, "released") ?? MiniJson.Str(o, "firstAired"));
                    string epId = (MiniJson.Str(o, "id") ?? "").Trim();
                    if (epId.Length == 0 && id.Length > 0)
                        epId = id + ":" + season.ToString(CultureInfo.InvariantCulture) + ":" + ep.ToString(CultureInfo.InvariantCulture);

                    if (!bySeason.TryGetValue(season, out var eps))
                    {
                        eps = new List<StremioEpisode>();
                        bySeason[season] = eps;
                    }
                    eps.Add(new StremioEpisode
                    {
                        Id = epId,
                        Season = season,
                        Episode = ep,
                        Title = epTitle,
                        Released = released,
                        Overview = (MiniJson.Str(o, "overview") ?? MiniJson.Str(o, "description") ?? "").Trim(),
                    });
                }

                // Seasons >= 1 ascending, Season 0 (Specials) at the end
                var orderedKeys = bySeason.Keys.Where(k => k > 0).OrderBy(k => k).ToList();
                if (bySeason.ContainsKey(0)) orderedKeys.Add(0);

                foreach (int sNum in orderedKeys)
                {
                    var eps = bySeason[sNum].OrderBy(e => e.Episode).ToList();
                    result.Seasons.Add(new StremioSeason
                    {
                        Number = sNum,
                        Label = sNum == 0 ? "Specials" : "S" + sNum.ToString(CultureInfo.InvariantCulture),
                        Episodes = eps,
                    });
                }
            }

            return result;
        }

        public static List<StremioStream> ParseStreams(string json, string addonName = null)
        {
            var list = new List<StremioStream>();
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            var arr = MiniJson.Arr(root, "streams");
            if (arr == null) return list;

            foreach (var entry in arr)
            {
                var o = entry as Dictionary<string, object>;
                if (o == null) continue;
                var stream = ParseStreamItem(o, addonName);
                if (stream != null) list.Add(stream);
            }
            return list;
        }

        static StremioStream ParseStreamItem(Dictionary<string, object> o, string addonName)
        {
            string url = (MiniJson.Str(o, "url") ?? "").Trim();
            string infoHash = (MiniJson.Str(o, "infoHash") ?? "").Trim().ToLowerInvariant();
            bool hasDirect = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                             url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            bool hasHash = infoHash.Length >= 32 && (RxHexHash.IsMatch(infoHash) || RxBase32Hash.IsMatch(infoHash));
            if (!hasDirect && !hasHash) return null;

            int? fileIdx = null;
            if (o.TryGetValue("fileIdx", out var fv) && fv is double fd && !double.IsNaN(fd) && fd >= 0)
                fileIdx = (int)Math.Round(fd);

            var sources = new List<string>();
            var srcArr = MiniJson.Arr(o, "sources");
            if (srcArr != null)
            {
                foreach (var s in srcArr)
                {
                    string sv = (s as string)?.Trim();
                    if (!string.IsNullOrEmpty(sv)) sources.Add(sv);
                }
            }

            string rawName = (MiniJson.Str(o, "name") ?? "").Trim();
            string rawTitle = (MiniJson.Str(o, "title") ?? "").Trim();
            if (rawTitle.Length == 0) rawTitle = (MiniJson.Str(o, "description") ?? "").Trim();

            string combined = rawName + "\n" + rawTitle;
            string res = ExtractResolution(rawName) ?? ExtractResolution(rawTitle);
            string hdr = ExtractHdrTag(combined);
            int seeders = ExtractSeeders(combined);
            string sizeText = ExtractSize(combined);
            long sizeBytes = NyaaClient.ParseSizeBytes(sizeText);
            bool isDebrid = RxDebrid.IsMatch(combined);
            string debridTag = isDebrid ? "Debrid" : (hasDirect ? "Direct" : null);
            string cleanTitle = ExtractCleanReleaseTitle(rawTitle, rawName);

            string magnet = hasHash ? BuildMagnet(infoHash, cleanTitle, sources) : null;

            return new StremioStream
            {
                AddonName = addonName ?? ExtractAddonLabelFromName(rawName),
                RawName = rawName,
                RawTitle = rawTitle,
                Url = hasDirect ? url : null,
                InfoHash = hasHash ? infoHash : null,
                FileIdx = fileIdx,
                Sources = sources,
                MagnetUri = magnet,
                Resolution = res,
                HdrTag = hdr,
                SizeText = sizeText,
                SizeBytes = sizeBytes,
                Seeders = seeders,
                IsDebrid = isDebrid,
                DebridTag = debridTag,
                CleanTitle = cleanTitle,
            };
        }

        public static string BuildMagnet(string infoHash, string displayName, IEnumerable<string> sources = null)
        {
            string h = (infoHash ?? "").Trim().ToLowerInvariant();
            if (h.Length < 16) return "";
            var sb = new StringBuilder("magnet:?xt=urn:btih:");
            sb.Append(h);
            if (!string.IsNullOrWhiteSpace(displayName))
                sb.Append("&dn=").Append(Uri.EscapeDataString(displayName.Trim()));

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (sources != null)
            {
                foreach (var src in sources)
                {
                    if (string.IsNullOrWhiteSpace(src)) continue;
                    string t = src.Trim();
                    if (t.StartsWith("tracker:", StringComparison.OrdinalIgnoreCase))
                        t = t.Substring("tracker:".Length).Trim();
                    else if (!t.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) &&
                             !t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                             !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (t.Length > 0 && seen.Add(t))
                        sb.Append("&tr=").Append(Uri.EscapeDataString(t));
                }
            }

            foreach (var ft in FallbackTrackers)
                if (seen.Add(ft)) sb.Append("&tr=").Append(Uri.EscapeDataString(ft));

            foreach (var et in NyaaClient.ParseExtraTrackers(NyaaClient.ExtraTrackers))
                if (seen.Add(et)) sb.Append("&tr=").Append(Uri.EscapeDataString(et));

            return sb.ToString();
        }

        public static string FormatDisplayTitle(StremioCatalogItem item, StremioEpisode ep = null)
        {
            if (item == null) return "Stream";
            string name = (item.Name ?? "Stream").Trim();
            if (ep != null)
                return name + " S" + ep.Season.ToString("00", CultureInfo.InvariantCulture) + "E" + ep.Episode.ToString("00", CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(item.Year))
                return name + " (" + item.Year.Trim() + ")";
            return name;
        }

        // ---------------------------------------------------------------- Badge & text extraction helpers
        static string ExtractResolution(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (Rx4K.IsMatch(s)) return "4K";
            if (Rx1080.IsMatch(s)) return "1080p";
            if (Rx720.IsMatch(s)) return "720p";
            if (Rx480.IsMatch(s)) return "480p";
            return null;
        }

        static string ExtractHdrTag(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            bool dv = RxDv.IsMatch(s);
            bool hdrPlus = RxHdr10Plus.IsMatch(s);
            bool hdr = hdrPlus || RxHdr.IsMatch(s);
            if (dv && hdr) return "DV · HDR";
            if (dv) return "DV";
            if (hdrPlus) return "HDR10+";
            if (hdr) return "HDR";
            return null;
        }

        static int ExtractSeeders(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            var m = RxSeedEmoji.Match(s);
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
                return Math.Max(0, n);
            var m2 = RxSeedWord.Match(s);
            if (m2.Success)
            {
                string val = m2.Groups[1].Success ? m2.Groups[1].Value : m2.Groups[2].Value;
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n2))
                    return Math.Max(0, n2);
            }
            return 0;
        }

        static string ExtractSize(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            var m = RxSizeEmoji.Match(s);
            if (!m.Success) m = RxSizeAny.Match(s);
            if (!m.Success) return null;
            return m.Groups[1].Value + " " + m.Groups[2].Value.ToUpperInvariant();
        }

        static string ExtractCleanReleaseTitle(string rawTitle, string rawName)
        {
            var lines = (rawTitle ?? "").Replace("\r\n", "\n").Split('\n');
            var kept = new List<string>();
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (RxMetaLine.IsMatch(line)) continue;
                // Cut inline stats if appended on the same line
                int statIdx = line.IndexOf("👤", StringComparison.Ordinal);
                if (statIdx > 0) line = line.Substring(0, statIdx).Trim();
                statIdx = line.IndexOf("💾", StringComparison.Ordinal);
                if (statIdx > 0) line = line.Substring(0, statIdx).Trim();

                line = StripEmojis(line).Trim();
                if (line.Length == 0) continue;
                // Skip pure flag/language lines (e.g. "🇬🇧 / 🇪🇸" -> "/")
                if (line.All(c => c == '/' || c == '|' || c == '-' || c == '·' || char.IsWhiteSpace(c))) continue;
                kept.Add(line);
                if (kept.Count >= 2) break;
            }

            if (kept.Count > 0) return string.Join(" · ", kept);
            string fallback = StripEmojis((rawName ?? "").Replace("\r\n", " ").Replace("\n", " ")).Trim();
            return fallback.Length > 0 ? fallback : "Stream";
        }

        static string ExtractAddonLabelFromName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return null;
            string first = rawName.Replace("\r\n", "\n").Split('\n')[0];
            first = RxDebrid.Replace(first, "").Trim();
            first = StripEmojis(first).Trim();
            return first.Length > 0 ? first : null;
        }

        static string StripEmojis(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool prevSpace = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
                    continue;
                }
                if (c == '\uFE0F' || c == '\uFE0E' || c == '\u200D' || (c >= '\u2600' && c <= '\u27BF'))
                    continue;
                if (char.IsWhiteSpace(c))
                {
                    if (!prevSpace && sb.Length > 0) { sb.Append(' '); prevSpace = true; }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }
            return sb.ToString().Trim();
        }

        static string ExtractYear(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            var m = RxYear.Match(raw.Trim());
            if (!m.Success) return "";
            string y1 = m.Groups[1].Value;
            string y2 = m.Groups[2].Success ? m.Groups[2].Value : null;
            if (!string.IsNullOrEmpty(y2) && y2 != y1) return y1 + "–" + y2;
            return y1;
        }

        static string FormatReleasedDate(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            if (DateTimeOffset.TryParse(raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto))
                return dto.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return ExtractYear(raw);
        }

        static List<string> ReadStringList(Dictionary<string, object> o, string key)
        {
            var arr = MiniJson.Arr(o, key);
            if (arr == null) return null;
            var list = new List<string>();
            foreach (var x in arr)
            {
                string s = (x as string)?.Trim();
                if (!string.IsNullOrEmpty(s)) list.Add(s);
            }
            return list;
        }

        static int ReadInt(Dictionary<string, object> o, string key, int fallback)
        {
            if (o == null || !o.TryGetValue(key, out var v) || v == null) return fallback;
            if (v is double d) return (int)Math.Round(d);
            if (v is string s && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n;
            return fallback;
        }

        // ---------------------------------------------------------------- Network methods
        async Task<string> FetchStringAsync(string url, CancellationToken ct, int timeoutMs = 10000)
        {
            if (FetchOverride != null)
                return await FetchOverride(url, ct).ConfigureAwait(false);

            using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                reqCts.CancelAfter(timeoutMs);
                try
                {
                    using (var resp = await http.GetAsync(url, reqCts.Token).ConfigureAwait(false))
                    {
                        int code = (int)resp.StatusCode;
                        if (code == 403)
                            throw new InvalidOperationException("Source rejected the request (HTTP 403). Check your addon link or VPN.");
                        if (code == 429)
                            throw new InvalidOperationException("Rate limited (HTTP 429). Wait a moment and try again.");
                        if (!resp.IsSuccessStatusCode)
                            throw new InvalidOperationException("Source returned HTTP " + code.ToString(CultureInfo.InvariantCulture) + ".");
                        return await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Request timed out. Check your connection and try again.");
                }
            }
        }

        public async Task<StremioManifest> ValidateAddonAsync(string rawUrl, CancellationToken ct)
        {
            string baseUrl = NormalizeAddonBaseUrl(rawUrl);
            if (string.IsNullOrEmpty(baseUrl))
                throw new InvalidOperationException("Enter a valid https:// or stremio:// manifest URL.");

            string json = await FetchStringAsync(baseUrl + "/manifest.json", ct, 9000).ConfigureAwait(false);
            var manifest = ParseManifest(json, baseUrl);
            if (manifest == null)
                throw new InvalidOperationException("That URL didn't return a valid Stremio manifest.json.");
            return manifest;
        }

        public async Task<List<StremioCatalogItem>> SearchCatalogAsync(string query, CancellationToken ct, bool hideAnime = true)
        {
            string q = (query ?? "").Trim();
            if (q.Length == 0) return new List<StremioCatalogItem>();

            string esc = Uri.EscapeDataString(q);
            string movieUrl = CinemetaBaseUrl + "/catalog/movie/top/search=" + esc + ".json";
            string seriesUrl = CinemetaBaseUrl + "/catalog/series/top/search=" + esc + ".json";

            var movieTask = SafeFetchCatalogAsync(movieUrl, "movie", ct);
            var seriesTask = SafeFetchCatalogAsync(seriesUrl, "series", ct);
            await Task.WhenAll(movieTask, seriesTask).ConfigureAwait(false);

            var movies = movieTask.Result;
            var series = seriesTask.Result;
            if (movies == null && series == null)
                throw new InvalidOperationException("Couldn't reach Cinemeta catalog. Check your connection.");

            movies = movies ?? new List<StremioCatalogItem>();
            series = series ?? new List<StremioCatalogItem>();

            // Interleave movie and series hits so both appear near the top
            var combined = new List<StremioCatalogItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int max = Math.Max(movies.Count, series.Count);
            for (int i = 0; i < max && combined.Count < 32; i++)
            {
                if (i < movies.Count && seen.Add("movie:" + movies[i].ImdbId)) combined.Add(movies[i]);
                if (i < series.Count && seen.Add("series:" + series[i].ImdbId)) combined.Add(series[i]);
            }

            if (!hideAnime)
                return combined;

            // Smart anime exclusion: check /meta/{type}/{imdbId}.json in parallel only for Animation hits
            var animHits = combined.Where(it => HasAnimationGenre(it.Genres) && string.IsNullOrWhiteSpace(it.Country)).ToList();
            if (animHits.Count > 0)
            {
                using (var sem = new SemaphoreSlim(6, 6))
                {
                    var checks = animHits.Select(async item =>
                    {
                        await sem.WaitAsync(ct).ConfigureAwait(false);
                        try
                        {
                            string metaUrl = CinemetaBaseUrl + "/meta/" + item.Type + "/" + Uri.EscapeDataString(item.ImdbId) + ".json";
                            string metaJson = await FetchStringAsync(metaUrl, ct, 4500).ConfigureAwait(false);
                            var meta = ParseSeriesMeta(metaJson);
                            if (meta != null)
                            {
                                if (!string.IsNullOrWhiteSpace(meta.Country)) item.Country = meta.Country;
                                if (meta.Genres != null && meta.Genres.Count > 0) item.Genres = meta.Genres;
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                        finally { sem.Release(); }
                    }).ToArray();
                    await Task.WhenAll(checks).ConfigureAwait(false);
                }
            }

            return combined.Where(it => !IsAnimeEntry(it.Genres, it.Country)).ToList();
        }

        async Task<List<StremioCatalogItem>> SafeFetchCatalogAsync(string url, string type, CancellationToken ct)
        {
            try
            {
                string json = await FetchStringAsync(url, ct, 9000).ConfigureAwait(false);
                return ParseCatalog(json, type);
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        public async Task<StremioSeriesMeta> GetSeriesMetaAsync(string imdbId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(imdbId)) return null;
            string url = CinemetaBaseUrl + "/meta/series/" + Uri.EscapeDataString(imdbId.Trim()) + ".json";
            string json = await FetchStringAsync(url, ct, 10000).ConfigureAwait(false);
            return ParseSeriesMeta(json);
        }

        public async Task<List<StremioStream>> GetStreamsAsync(IEnumerable<string> addonBaseUrls, string type, string id, CancellationToken ct)
        {
            var urls = (addonBaseUrls ?? Enumerable.Empty<string>())
                .Select(NormalizeAddonBaseUrl)
                .Where(u => !string.IsNullOrEmpty(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (urls.Count == 0) return new List<StremioStream>();

            string safeType = string.Equals(type, "series", StringComparison.OrdinalIgnoreCase) ? "series" : "movie";
            // Keep ':' literal in Stremio series IDs (e.g. tt0903747:1:1)
            string safeId = string.Join(":", (id ?? "").Trim().Split(':').Select(Uri.EscapeDataString));

            Exception firstError = null;
            int succeeded = 0;

            var tasks = urls.Select(async baseUrl =>
            {
                string reqUrl = baseUrl + "/stream/" + safeType + "/" + safeId + ".json";
                try
                {
                    string json = await FetchStringAsync(reqUrl, ct, 12000).ConfigureAwait(false);
                    Interlocked.Increment(ref succeeded);
                    return ParseStreams(json, ShortAddonLabel(baseUrl));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    if (firstError == null) firstError = ex;
                    return new List<StremioStream>();
                }
            }).ToArray();

            var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
            if (succeeded == 0 && firstError != null) throw firstError;

            var all = new List<StremioStream>();
            foreach (var b in batches) all.AddRange(b);
            return all;
        }

        // ---------------------------------------------------------------- Poster lazy-load + bounded memory cache
        public Bitmap GetCachedPoster(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            lock (posterGate)
                return posterCache.TryGetValue(url, out var bmp) ? bmp : null;
        }

        public async Task<Bitmap> FetchPosterAsync(string url, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            var cached = GetCachedPoster(url);
            if (cached != null) return cached;

            byte[] data;
            try
            {
                if (FetchBytesOverride != null)
                {
                    data = await FetchBytesOverride(url, ct).ConfigureAwait(false);
                }
                else
                {
                    using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        reqCts.CancelAfter(6000);
                        using (var resp = await http.GetAsync(url, reqCts.Token).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) return null;
                            data = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        }
                    }
                }
            }
            catch { return null; }

            if (data == null || data.Length == 0 || ct.IsCancellationRequested) return null;

            Bitmap thumb = null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var raw = new Bitmap(ms))
                {
                    int tw = 96, th = 144;
                    thumb = new Bitmap(tw, th);
                    using (var g = Graphics.FromImage(thumb))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                        g.DrawImage(raw, 0, 0, tw, th);
                    }
                }
            }
            catch
            {
                thumb?.Dispose();
                return null;
            }

            lock (posterGate)
            {
                if (posterCache.TryGetValue(url, out var existing))
                {
                    thumb.Dispose();
                    return existing;
                }
                posterCache[url] = thumb;
                posterLru.AddLast(url);
                while (posterLru.Count > MaxPosterCache)
                {
                    string oldest = posterLru.First.Value;
                    posterLru.RemoveFirst();
                    if (posterCache.TryGetValue(oldest, out var oldBmp))
                    {
                        posterCache.Remove(oldest);
                        try { oldBmp.Dispose(); } catch { }
                    }
                }
            }
            return thumb;
        }

        public void Dispose()
        {
            try { http.Dispose(); } catch { }
            lock (posterGate)
            {
                foreach (var bmp in posterCache.Values)
                    try { bmp.Dispose(); } catch { }
                posterCache.Clear();
                posterLru.Clear();
            }
        }
    }
}
