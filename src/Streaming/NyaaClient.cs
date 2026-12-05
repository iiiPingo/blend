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
    enum NyaaSort { Seeders, Newest, Size }
    enum NyaaCategory { AnimeEnglish, All }

    sealed class NyaaItem
    {
        public string Title;
        public string TorrentUrl;
        public string InfoHash;
        public string MagnetUri;
        public int Seeders;
        public int Leechers;
        public string SizeText;
        public long SizeBytes;
        public DateTime PubDateUtc;
        public bool Trusted;
        public bool Remake;
        public string Resolution;
        public bool IsBatch;
    }

    // Minimal RSS 2.0 client for user-configured anime torrent feeds (defaults to feed.example; mirrors like mirror.example work too).
    sealed class NyaaClient : IDisposable
    {
        static readonly XNamespace Ns = "https://feed.example/xmlns/ext";

        static readonly string[] DefaultTrackers =
        {
            "udp://open.stealth.si:80/announce",
            "udp://tracker.opentrackr.org:1337/announce",
            "udp://tracker.torrent.eu.org:451/announce",
        };

        static readonly Regex Rx4K = new Regex(@"(?:^|[\s._\-\[\(])(2160p|4K|UHD)(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx1080 = new Regex(@"(?:^|[\s._\-\[\(])1080p(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx720 = new Regex(@"(?:^|[\s._\-\[\(])720p(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex Rx480 = new Regex(@"(?:^|[\s._\-\[\(])480p(?=$|[\s._\-\]\)])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBatchWord = new Regex(@"\b(batch|complete|full\s*series|season\s*\d+|s\d{1,2}\s*complete)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxEpRange = new Regex(@"(?:^|[\s._\-\[\(])(?:ep\.?\s*)?(\d{1,3})\s*[-~]\s*(\d{1,3})(?=$|[\s._\-\]\)v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxSize = new Regex(@"^\s*([\d.]+)\s*(TiB|GiB|MiB|KiB|TB|GB|MB|KB|B)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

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
            string tpl = string.IsNullOrWhiteSpace(template) ? Settings.DefaultNyaaUrl : template.Trim();
            string q = Uri.EscapeDataString((query ?? "").Trim());
            string url = tpl.Contains("{query}")
                ? tpl.Replace("{query}", q)
                : tpl + (tpl.Contains("?") ? "&" : "?") + "q=" + q;

            string cat = category == NyaaCategory.All ? "0_0" : "1_2";
            url = SetQueryParam(url, "c", cat);
            url = SetQueryParam(url, "f", trustedOnly ? "2" : "0");
            return url;
        }

        static string SetQueryParam(string url, string key, string val)
        {
            var rx = new Regex(@"([?&])" + Regex.Escape(key) + @"=[^&]*", RegexOptions.IgnoreCase);
            if (rx.IsMatch(url)) return rx.Replace(url, "$1" + key + "=" + val, 1);
            return url + (url.Contains("?") ? "&" : "?") + key + "=" + val;
        }

        public static string BuildMagnet(string infoHash, string title)
        {
            string h = (infoHash ?? "").Trim().ToLowerInvariant();
            if (h.Length < 16) return "";
            string dn = string.IsNullOrWhiteSpace(title) ? "" : "&dn=" + Uri.EscapeDataString(title.Trim());
            string tr = string.Join("", DefaultTrackers.Select(t => "&tr=" + Uri.EscapeDataString(t)));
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

        public static bool DetectBatch(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return false;
            if (RxBatchWord.IsMatch(title)) return true;
            foreach (Match m in RxEpRange.Matches(title))
            {
                if (int.TryParse(m.Groups[1].Value, out int a) && int.TryParse(m.Groups[2].Value, out int b) && b > a && a >= 0 && b <= 999)
                    return true;
            }
            return false;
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
                    string hash = ((string)el.Element(Ns + "infoHash") ?? "").Trim();
                    int.TryParse((string)el.Element(Ns + "seeders"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int seeds);
                    int.TryParse((string)el.Element(Ns + "leechers"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int leech);
                    string sizeText = ((string)el.Element(Ns + "size") ?? "").Trim();
                    bool trusted = string.Equals(((string)el.Element(Ns + "trusted") ?? "").Trim(), "Yes", StringComparison.OrdinalIgnoreCase);
                    bool remake = string.Equals(((string)el.Element(Ns + "remake") ?? "").Trim(), "Yes", StringComparison.OrdinalIgnoreCase);

                    DateTime pubUtc = DateTime.MinValue;
                    string pubStr = ((string)el.Element("pubDate") ?? "").Trim();
                    if (pubStr.Length > 0 && DateTimeOffset.TryParse(pubStr, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto))
                        pubUtc = dto.UtcDateTime;

                    string magnet = BuildMagnet(hash, title);
                    if (string.IsNullOrEmpty(magnet) && string.IsNullOrEmpty(link)) continue;

                    list.Add(new NyaaItem
                    {
                        Title = title,
                        TorrentUrl = link,
                        InfoHash = hash,
                        MagnetUri = magnet,
                        Seeders = Math.Max(0, seeds),
                        Leechers = Math.Max(0, leech),
                        SizeText = sizeText,
                        SizeBytes = ParseSizeBytes(sizeText),
                        PubDateUtc = pubUtc,
                        Trusted = trusted,
                        Remake = remake,
                        Resolution = ExtractResolution(title),
                        IsBatch = DetectBatch(title),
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
                case NyaaSort.Newest:
                    return items.OrderByDescending(i => i.PubDateUtc).ThenByDescending(i => i.Seeders).ToList();
                case NyaaSort.Size:
                    return items.OrderByDescending(i => i.SizeBytes).ThenByDescending(i => i.Seeders).ToList();
                case NyaaSort.Seeders:
                default:
                    return items.OrderByDescending(i => i.Seeders).ThenByDescending(i => i.PubDateUtc).ToList();
            }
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
