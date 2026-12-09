using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Blend
{
    enum NyaaSort { Seeders, Downloads, Newest, Size }
    enum NyaaCategory { AnimeEnglish, All }

    sealed class RssFeedSource
    {
        public string Name = "";
        public string Url = "";
        public bool Enabled = true;

        public static bool IsValidUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            string s = url.Trim();
            if (!s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return false;
            string test = s.Replace("{query}", "test");
            return Uri.TryCreate(test, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host);
        }

        public static string DefaultNameForUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "RSS feed";
            try
            {
                string test = url.Trim().Replace("{query}", "test");
                if (Uri.TryCreate(test, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
                    return uri.Host;
            }
            catch { }
            return "RSS feed";
        }
    }

    sealed class NyaaItem
    {
        public string Title;
        public string TorrentUrl;
        public string InfoHash;
        public string MagnetUri;
        public string SourceName;
        public int Seeders;
        public int Leechers;
        public int Downloads;
        public string SizeText;
        public long SizeBytes;
        public DateTime PubDateUtc;
        public bool Trusted;
        public bool Remake;
        public string Resolution;
        public bool IsBatch;
        public string EpisodeBadge;
        public string Group;
    }

    // Minimal RSS 2.0 client for user-configured torrent feeds. There is no built-in feed.
    sealed class NyaaClient : IDisposable
    {
        public const string GroupAll = "All";
        public const string GroupFamous = "Famous";

        public static readonly string[] FamousGroups =
        {
            "Erai-raws", "SubsPlease", "EMBER", "Judas", "ASW",
            "ToonsHub", "Varyg", "MTBB", "Yameii", "HorribleSubs",
        };

        public static readonly string[] GroupDropdownPicks =
        {
            "Erai-raws", "SubsPlease", "EMBER", "Judas", "ASW", "ToonsHub", "Varyg",
        };

        static readonly HashSet<string> FamousGroupSet = new HashSet<string>(FamousGroups, StringComparer.OrdinalIgnoreCase);

        static readonly string[] DefaultTrackers =
        {
            "udp://open.stealth.si:80/announce",
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://tracker.torrent.eu.org:451/announce",
        };

        static readonly Regex Rx4K = new Regex(@"(?:^|[\s._\-\[\(])(2160p|4K|UHD|3840[x×]2160)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx1080 = new Regex(@"(?:^|[\s._\-\[\(])(1080p|1920[x×]1080)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx720 = new Regex(@"(?:^|[\s._\-\[\(])(720p|1280[x×]720)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx480 = new Regex(@"(?:^|[\s._\-\[\(])(480p|(?:848|854|720|640)[x×]480)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBatchWord = new Regex(@"\b(batch|complete|full\s*series|season\s*\d+|s\d{1,2}\s*complete)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxEpRange = new Regex(@"(?:^|[\s._\-\[\(])(?:ep\.?\s*|e)?(\d{1,3})\s*[-~]\s*(\d{1,3})(?=$|[\s._\-\]\)v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSize = new Regex(@"^\s*([\d.]+)\s*(TiB|GiB|MiB|KiB|TB|GB|MB|KB|B)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxGroup = new Regex(@"^\s*\[([^\[\]]{1,40})\]", RegexOptions.Compiled);
        static readonly Regex RxSeasonEp = new Regex(@"(?:^|[\s._\-\[\(])S(\d{1,2})\s*[.\-_]?\s*E(\d{1,3}(?:v\d)?)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSeasonNum = new Regex(@"(?:^|[\s._\-\[\(])(?:Season\s*(\d{1,2})|S(\d{1,2})(?=[\s._\-\]\)]|$))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxDashEp = new Regex(@"(?:[-–—]\s*|Episode\s+|Ep\.?\s*|#)(\d{1,3}(?:v\d)?)(?=$|[\s._\-\]\(\)]|\.(?:mkv|mp4|avi|webm))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxOva = new Regex(@"(?:^|[\s._\-\[\(])(OVA|OAD)(?=$|[\s._\-\]\)\d])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxMovie = new Regex(@"(?:^|[\s._\-\[\(])Movie(?=$|[\s._\-\]\)\d])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        readonly HttpClient http;
        public Func<string, CancellationToken, Task<string>> FetchOverride = null;

        public NyaaClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Blend/1.2");
        }

        public static string BuildUrl(string template, string query, NyaaCategory category = NyaaCategory.AnimeEnglish, bool trustedOnly = false)
        {
            if (string.IsNullOrWhiteSpace(template)) return "";
            string tpl = template.Trim();
            string q = Uri.EscapeDataString((query ?? "").Trim());
            string url = tpl.Contains("{query}")
                ? tpl.Replace("{query}", q)
                : tpl + (tpl.Contains("?") ? "&" : "?") + "q=" + q;

            string cat = category == NyaaCategory.All ? "0_0" : "1_2";
            url = SetQueryParam(url, "c", cat);
            url = SetQueryParam(url, "f", trustedOnly ? "2" : "0");
            return url;
        }

        public static string BuildEffectiveQuery(string userQuery, string groupFilter)
        {
            string q = (userQuery ?? "").Trim();
            if (q.Length == 0) return "";
            if (IsIndividualGroup(groupFilter))
            {
                string grp = groupFilter.Trim();
                if (q.IndexOf(grp, StringComparison.OrdinalIgnoreCase) < 0)
                    return grp + " " + q;
            }
            return q;
        }

        public static bool IsIndividualGroup(string groupFilter)
        {
            if (string.IsNullOrWhiteSpace(groupFilter)) return false;
            string g = groupFilter.Trim();
            return !string.Equals(g, GroupAll, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(g, GroupFamous, StringComparison.OrdinalIgnoreCase);
        }

        static string SetQueryParam(string url, string key, string val)
        {
            var rx = new Regex(@"([?&])" + Regex.Escape(key) + @"=[^&]*", RegexOptions.IgnoreCase);
            if (rx.IsMatch(url)) return rx.Replace(url, "$1" + key + "=" + val, 1);
            return url + (url.Contains("?") ? "&" : "?") + key + "=" + val;
        }

        public static string ExtraTrackers = "";   // your own extra trackers from Settings (blank by default); DefaultTrackers below are always added

        public static List<string> ParseExtraTrackers(string raw)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(raw)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in raw.Split(new[] { '\r', '\n', '|', ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = token.Trim();
                if (!t.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) &&
                    !t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !t.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
                    continue;
                if (seen.Add(t)) list.Add(t);
            }
            return list;
        }

        public static string AppendTrackersToMagnet(string magnetUri, string extraTrackersRaw)
        {
            if (string.IsNullOrWhiteSpace(magnetUri)) return magnetUri ?? "";
            string m = magnetUri.Trim();
            if (!m.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase)) return m;
            var extras = ParseExtraTrackers(extraTrackersRaw);
            if (extras.Count == 0) return m;

            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int qIdx = m.IndexOf('?');
            if (qIdx >= 0 && qIdx + 1 < m.Length)
            {
                foreach (var part in m.Substring(qIdx + 1).Split('&'))
                {
                    if (!part.StartsWith("tr=", StringComparison.OrdinalIgnoreCase)) continue;
                    string rawVal = part.Substring(3);
                    if (rawVal.Length == 0) continue;
                    try { existing.Add(Uri.UnescapeDataString(rawVal.Replace('+', ' ')).Trim()); }
                    catch { existing.Add(rawVal.Trim()); }
                }
            }

            var sb = new System.Text.StringBuilder(m);
            foreach (var tr in extras)
            {
                if (existing.Add(tr))
                    sb.Append("&tr=").Append(Uri.EscapeDataString(tr));
            }
            return sb.ToString();
        }

        public static string BuildMagnet(string infoHash, string title)
        {
            string h = (infoHash ?? "").Trim().ToLowerInvariant();
            if (h.Length < 16) return "";
            string dn = string.IsNullOrWhiteSpace(title) ? "" : "&dn=" + Uri.EscapeDataString(title.Trim());
            var allTrackers = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in DefaultTrackers)
                if (seen.Add(t)) allTrackers.Add(t);
            foreach (var t in ParseExtraTrackers(ExtraTrackers))
                if (seen.Add(t)) allTrackers.Add(t);
            string tr = string.Join("", allTrackers.Select(t => "&tr=" + Uri.EscapeDataString(t)));
            return "magnet:?xt=urn:btih:" + h + dn + tr;
        }

        public static string ExtractResolution(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            if (Rx4K.IsMatch(title)) return "4K";
            if (Rx1080.IsMatch(title)) return "1080p";
            if (Rx720.IsMatch(title)) return "720p";
            if (Rx480.IsMatch(title)) return "480p";
            return null;
        }

        public static string ExtractGroup(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            var m = RxGroup.Match(title);
            if (!m.Success) return null;
            string g = m.Groups[1].Value.Trim();
            return g.Length > 0 ? g : null;
        }

        public static bool MatchesGroupFilter(NyaaItem item, string groupFilter)
        {
            if (item == null) return false;
            if (string.IsNullOrWhiteSpace(groupFilter) || string.Equals(groupFilter.Trim(), GroupAll, StringComparison.OrdinalIgnoreCase))
                return true;

            string g = !string.IsNullOrEmpty(item.Group) ? item.Group : ExtractGroup(item.Title);
            if (string.IsNullOrEmpty(g)) return false;

            string filter = groupFilter.Trim();
            if (string.Equals(filter, GroupFamous, StringComparison.OrdinalIgnoreCase))
                return FamousGroupSet.Contains(g);

            return string.Equals(g, filter, StringComparison.OrdinalIgnoreCase);
        }

        public static bool DetectBatch(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            if (RxBatchWord.IsMatch(title)) return true;
            return TryMatchEpRange(title, out _, out _);
        }

        static bool TryMatchEpRange(string title, out string startStr, out string endStr)
        {
            startStr = endStr = null;
            foreach (Match m in RxEpRange.Matches(title))
            {
                if (int.TryParse(m.Groups[1].Value, out int a) && int.TryParse(m.Groups[2].Value, out int b) && b > a && a >= 0 && b <= 999)
                {
                    startStr = m.Groups[1].Value;
                    endStr = m.Groups[2].Value;
                    return true;
                }
            }
            return false;
        }

        public static string ExtractEpisodeBadge(string title, bool isBatch = false)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            // Remove leading [Group] tag so numbers inside group names don't confuse episode detection
            string body = RxGroup.Replace(title, "").Trim();

            if (TryMatchEpRange(body, out string rangeA, out string rangeB))
                return "Batch " + rangeA + "-" + rangeB;

            // Explicit S02E26 / S2E04v2
            var mSe = RxSeasonEp.Match(body);
            if (mSe.Success && int.TryParse(mSe.Groups[1].Value, out int sNum))
            {
                string ep = mSe.Groups[2].Value;
                return sNum >= 2 ? "S" + sNum.ToString(CultureInfo.InvariantCulture) + " Ep " + ep : "Ep " + ep;
            }

            // Explicit "- 02", "- 04v2", "Episode 26", "Ep 12"
            string epFound = null;
            foreach (Match m in RxDashEp.Matches(body))
            {
                string val = m.Groups[1].Value;
                // Skip if immediately followed by p/bit/fps (e.g. 1080p, 10bit)
                int after = m.Index + m.Length;
                if (after < body.Length)
                {
                    char c = char.ToLowerInvariant(body[after]);
                    if (c == 'p' || c == 'b' || c == 'f' || c == 'x' || c == 'k') continue;
                }
                epFound = val;
            }
            if (!string.IsNullOrEmpty(epFound))
            {
                int season = 0;
                var mSeason = RxSeasonNum.Match(body);
                if (mSeason.Success)
                {
                    string sv = mSeason.Groups[1].Success ? mSeason.Groups[1].Value : mSeason.Groups[2].Value;
                    int.TryParse(sv, out season);
                }
                return season >= 2
                    ? "S" + season.ToString(CultureInfo.InvariantCulture) + " Ep " + epFound
                    : "Ep " + epFound;
            }

            if (isBatch || RxBatchWord.IsMatch(body)) return "Batch";
            if (RxOva.IsMatch(body)) return "OVA";
            if (RxMovie.IsMatch(body)) return "Movie";
            return null;
        }

        public static string FormatCompactCount(int count)
        {
            if (count <= 0) return "0";
            if (count < 1000) return count.ToString(CultureInfo.InvariantCulture);
            if (count < 100_000)
                return (count / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "k";
            if (count < 1_000_000)
                return Math.Round(count / 1000.0).ToString("0", CultureInfo.InvariantCulture) + "k";
            return (count / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + "M";
        }

        public static long ParseSizeBytes(string sizeText)
        {
            if (string.IsNullOrWhiteSpace(sizeText)) return 0;
            var m = RxSize.Match(sizeText);
            if (!m.Success) return 0;
            if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 0) return 0;
            switch (m.Groups[2].Value.ToLowerInvariant())
            {
                case "tib": return (long)(v * 1024.0 * 1024 * 1024 * 1024);
                case "gib": return (long)(v * 1024.0 * 1024 * 1024);
                case "mib": return (long)(v * 1024.0 * 1024);
                case "kib": return (long)(v * 1024.0);
                case "tb": return (long)(v * 1000.0 * 1000 * 1000 * 1000);
                case "gb": return (long)(v * 1000.0 * 1000 * 1000);
                case "mb": return (long)(v * 1000.0 * 1000);
                case "kb": return (long)(v * 1000.0);
                default: return (long)v;
            }
        }

        public static string FormatAge(DateTime pubDateUtc, DateTime? nowUtc = null)
        {
            if (pubDateUtc == DateTime.MinValue) return "";
            var now = nowUtc ?? DateTime.UtcNow;
            var span = now - pubDateUtc;
            if (span.TotalMinutes < 1) return "just now";
            if (span.TotalHours < 1) return ((int)span.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m ago";
            if (span.TotalDays < 1) return ((int)span.TotalHours).ToString(CultureInfo.InvariantCulture) + "h ago";
            if (span.TotalDays < 30) return ((int)span.TotalDays).ToString(CultureInfo.InvariantCulture) + "d ago";
            if (span.TotalDays < 365) return ((int)(span.TotalDays / 30)).ToString(CultureInfo.InvariantCulture) + "mo ago";
            return ((int)(span.TotalDays / 365)).ToString(CultureInfo.InvariantCulture) + "y ago";
        }

        // Feed extras (seeders, size, info hash...) sit in the feed's own XML namespace, so match them by name in any namespace.
        static string Extra(XElement item, string name) =>
            (string)item.Elements().FirstOrDefault(e => e.Name.Namespace != XNamespace.None && e.Name.LocalName == name);

        public static List<NyaaItem> ParseRss(string xml)
        {
            var list = new List<NyaaItem>();
            if (string.IsNullOrWhiteSpace(xml)) return list;
            try
            {
                var doc = XDocument.Parse(xml, LoadOptions.None);
                var channel = doc.Root?.Element("channel");
                if (channel == null) return list;
                foreach (var el in channel.Elements("item"))
                {
                    string title = ((string)el.Element("title") ?? "").Trim();
                    if (title.Length == 0) continue;
                    string link = ((string)el.Element("link") ?? "").Trim();
                    string hash = (Extra(el, "infoHash") ?? "").Trim();
                    int.TryParse(Extra(el, "seeders"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seeds);
                    int.TryParse(Extra(el, "leechers"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int leech);
                    int.TryParse(Extra(el, "downloads"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int downloads);
                    string sizeText = (Extra(el, "size") ?? "").Trim();
                    bool trusted = string.Equals((Extra(el, "trusted") ?? "").Trim(), "Yes", StringComparison.OrdinalIgnoreCase);
                    bool remake = string.Equals((Extra(el, "remake") ?? "").Trim(), "Yes", StringComparison.OrdinalIgnoreCase);

                    DateTime pubUtc = DateTime.MinValue;
                    string pubStr = ((string)el.Element("pubDate") ?? "").Trim();
                    if (pubStr.Length > 0 && DateTimeOffset.TryParse(pubStr, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto))
                        pubUtc = dto.UtcDateTime;

                    string magnet = BuildMagnet(hash, title);
                    if (string.IsNullOrEmpty(magnet) && string.IsNullOrEmpty(link)) continue;

                    bool isBatch = DetectBatch(title);
                    list.Add(new NyaaItem
                    {
                        Title = title,
                        TorrentUrl = link,
                        InfoHash = hash,
                        MagnetUri = magnet,
                        Seeders = Math.Max(0, seeds),
                        Leechers = Math.Max(0, leech),
                        Downloads = Math.Max(0, downloads),
                        SizeText = sizeText,
                        SizeBytes = ParseSizeBytes(sizeText),
                        PubDateUtc = pubUtc,
                        Trusted = trusted,
                        Remake = remake,
                        Resolution = ExtractResolution(title),
                        IsBatch = isBatch,
                        EpisodeBadge = ExtractEpisodeBadge(title, isBatch),
                        Group = ExtractGroup(title),
                    });
                }
            }
            catch { }
            return list;
        }

        public static List<NyaaItem> Sort(IEnumerable<NyaaItem> items, NyaaSort sort)
        {
            if (items == null) return new List<NyaaItem>();
            switch (sort)
            {
                case NyaaSort.Downloads:
                    return items.OrderByDescending(i => i.Downloads).ThenByDescending(i => i.Seeders).ToList();
                case NyaaSort.Newest:
                    return items.OrderByDescending(i => i.PubDateUtc).ThenByDescending(i => i.Seeders).ToList();
                case NyaaSort.Size:
                    return items.OrderByDescending(i => i.SizeBytes).ThenByDescending(i => i.Seeders).ToList();
                case NyaaSort.Seeders:
                default:
                    return items.OrderByDescending(i => i.Seeders).ThenByDescending(i => i.PubDateUtc).ToList();
            }
        }

        public static string DedupKey(NyaaItem item)
        {
            if (item == null) return "";
            string h = (item.InfoHash ?? "").Trim().ToLowerInvariant();
            if (h.Length >= 16) return "ih:" + h;
            string mag = (item.MagnetUri ?? "").Trim();
            if (mag.Length > 0)
            {
                string mh = DebridClient.ExtractInfoHashFromMagnet(mag);
                if (mh.Length >= 16) return "ih:" + mh;
                return "mag:" + mag.ToLowerInvariant();
            }
            string url = (item.TorrentUrl ?? "").Trim().ToLowerInvariant();
            return url.Length > 0 ? "url:" + url : "title:" + (item.Title ?? "").Trim().ToLowerInvariant();
        }

        public static List<NyaaItem> MergeAndDeduplicate(IEnumerable<IEnumerable<NyaaItem>> batches)
        {
            var merged = new List<NyaaItem>();
            if (batches == null) return merged;
            var byKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var batch in batches)
            {
                if (batch == null) continue;
                foreach (var item in batch)
                {
                    if (item == null) continue;
                    string key = DedupKey(item);
                    if (key.Length == 0) continue;
                    if (byKey.TryGetValue(key, out int existingIdx))
                    {
                        var cur = merged[existingIdx];
                        if (item.Seeders > cur.Seeders)
                        {
                            if (string.IsNullOrEmpty(item.SizeText) && !string.IsNullOrEmpty(cur.SizeText))
                            {
                                item.SizeText = cur.SizeText;
                                item.SizeBytes = cur.SizeBytes;
                            }
                            if (item.Downloads <= 0 && cur.Downloads > 0) item.Downloads = cur.Downloads;
                            if (!item.Trusted && cur.Trusted) item.Trusted = true;
                            merged[existingIdx] = item;
                        }
                        else
                        {
                            if (string.IsNullOrEmpty(cur.SizeText) && !string.IsNullOrEmpty(item.SizeText))
                            {
                                cur.SizeText = item.SizeText;
                                cur.SizeBytes = item.SizeBytes;
                            }
                            if (cur.Downloads <= 0 && item.Downloads > 0) cur.Downloads = item.Downloads;
                            if (!cur.Trusted && item.Trusted) cur.Trusted = true;
                        }
                    }
                    else
                    {
                        byKey[key] = merged.Count;
                        merged.Add(item);
                    }
                }
            }
            return merged;
        }

        public async Task<List<NyaaItem>> SearchManyAsync(IEnumerable<RssFeedSource> feeds, string query, NyaaCategory category, bool trustedOnly, CancellationToken ct)
        {
            var active = (feeds ?? Enumerable.Empty<RssFeedSource>())
                .Where(f => f != null && f.Enabled && !string.IsNullOrWhiteSpace(f.Url))
                .ToList();
            if (active.Count == 0) return new List<NyaaItem>();
            if (active.Count == 1)
            {
                var one = await SearchAsync(active[0].Url, query, category, trustedOnly, ct).ConfigureAwait(false);
                string srcName = string.IsNullOrWhiteSpace(active[0].Name) ? RssFeedSource.DefaultNameForUrl(active[0].Url) : active[0].Name;
                foreach (var it in one) it.SourceName = srcName;
                return one;
            }

            Exception firstError = null;
            int succeeded = 0;
            var tasks = active.Select(async feed =>
            {
                try
                {
                    var items = await SearchAsync(feed.Url, query, category, trustedOnly, ct).ConfigureAwait(false);
                    string srcName = string.IsNullOrWhiteSpace(feed.Name) ? RssFeedSource.DefaultNameForUrl(feed.Url) : feed.Name;
                    foreach (var it in items) it.SourceName = srcName;
                    Interlocked.Increment(ref succeeded);
                    return items;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    if (firstError == null) firstError = ex;
                    return new List<NyaaItem>();
                }
            }).ToArray();

            var batches = await Task.WhenAll(tasks).ConfigureAwait(false);
            if (succeeded == 0 && firstError != null) throw firstError;
            return MergeAndDeduplicate(batches);
        }

        public async Task<List<NyaaItem>> SearchAsync(string template, string query, NyaaCategory category, bool trustedOnly, CancellationToken ct)
        {
            string url = BuildUrl(template, query, category, trustedOnly);
            string xml;
            if (FetchOverride != null)
            {
                xml = await FetchOverride(url, ct).ConfigureAwait(false);
            }
            else
            {
                using (var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    reqCts.CancelAfter(8000);
                    using (var resp = await http.GetAsync(url, reqCts.Token).ConfigureAwait(false))
                    {
                        if ((int)resp.StatusCode == 429)
                            throw new InvalidOperationException("Rate limited. Wait a few seconds and try again.");
                        if (!resp.IsSuccessStatusCode)
                            throw new InvalidOperationException("Feed returned HTTP " + (int)resp.StatusCode);
                        xml = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }
            }
            return ParseRss(xml);
        }

        public void Dispose()
        {
            try { http.Dispose(); } catch { }
        }
    }
}
