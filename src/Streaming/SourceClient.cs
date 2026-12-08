using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class SourceAnime
    {
        public string Title, TitleEnglish, Poster, Link;
        public int MalId;
        public string Name(string lang) => AniSkipService.DisplayTitle(new JikanCandidate { Title = Title, TitleEnglish = TitleEnglish }, lang);

        // a short stable name for the Up next row: the same address always gives the same key
        public string Key
        {
            get
            {
                uint h = 2166136261;
                foreach (char c in Link ?? "") h = (h ^ c) * 16777619;
                return h.ToString("x8", CultureInfo.InvariantCulture);
            }
        }
    }

    sealed class SourceEpisode
    {
        public int Number;
        public string Title, Link;
        public string Label => Number > 0 ? "Episode " + Number.ToString(CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(Title) ? "" : " · " + Title) : Title ?? "Episode";
    }

    // what a page started playing: the address, and what the site's own player sent with the request
    sealed class SourceStream
    {
        public string Url;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    sealed class PageRows
    {
        public List<Dictionary<string, string>> Rows = new List<Dictionary<string, string>>();
        public string Next;                                                   // the next page's address, when the page has one
        public Dictionary<string, string> Page = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // values read once off the page
        public string Diagnostic;                                             // where the browser ended up, the page title and how many items matched
    }

    class SourceException : Exception { public SourceException(string m) : base(m) { } }

    // The only things a source needs from a browser. The real one is WebViewSourceFetcher; tests use a fake that
    // answers with what the in-page script would have returned.
    interface ISourceFetcher : IDisposable
    {
        // the text a page answers with (JSON sources)
        Task<string> GetTextAsync(string url, SourceDef source, CancellationToken ct);
        // items read off the page by Blend's fixed script: one dictionary of field -> value per item, plus page-level values and the next page
        Task<PageRows> ReadRowsAsync(string url, SourceDef source, string itemSelector, IDictionary<string, string> fields,
            IDictionary<string, string> pageFields, string nextPageSelector, CancellationToken ct);
        // opens the page, clicks the steps, and returns the first address that matches a pattern
        Task<SourceStream> SniffAsync(string url, SourceDef source, IList<string> steps, IList<string> patterns, CancellationToken ct);
    }

    // Searching, listing episodes and finding the stream, for any declarative source. Plain C#: the browser sits behind ISourceFetcher.
    sealed class SourceClient
    {
        public const int MaxResults = 60, MaxPages = 30;
        readonly Func<ISourceFetcher> fetcher;

        // why the last search or episode list came back empty (null when it had something): for the line under "No results"
        public string LastDiagnostic { get; private set; }

        public SourceClient(Func<ISourceFetcher> fetcher) { this.fetcher = fetcher; }

        // " | page=<first 120 characters of what the page said, whitespace collapsed>" for the line under "No results"; "" when the page had no text
        public static string PagePreview(string text)
        {
            string t = Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (t.Length == 0) return "";
            if (t.Length > 120) t = t.Substring(0, char.IsHighSurrogate(t[119]) ? 119 : 120);
            return " | page=" + t;
        }

        public async Task<List<SourceAnime>> SearchAsync(SourceDef d, string query, CancellationToken ct)
        {
            query = (query ?? "").Trim();
            if (query.Length == 0) return new List<SourceAnime>();
            return await ReadResultsAsync(d, d.Search.Url.Replace("{query}", Uri.EscapeDataString(query)), ct);
        }

        // the source's default grid (search.browseUrl), shown when the search box is empty; empty when the source has none
        public async Task<List<SourceAnime>> BrowseAsync(SourceDef d, CancellationToken ct) =>
            d.Search.BrowseUrl == null ? new List<SourceAnime>() : await ReadResultsAsync(d, d.Search.BrowseUrl, ct);

        // the same selectors read a search page and a browse page
        async Task<List<SourceAnime>> ReadResultsAsync(SourceDef d, string url, CancellationToken ct)
        {
            LastDiagnostic = null;
            var f = fetcher();
            var found = new List<SourceAnime>();
            string diag;
            if (d.Search.JsonPath != null)
            {
                var root = MiniJson.Parse(await f.GetTextAsync(url, d, ct));
                var items = JsonPathGet(root, d.Search.JsonPath) as List<object>;
                foreach (var it in items ?? new List<object>())
                    Add(found, d, JsonText(it, d.Search.Title), JsonText(it, d.Search.TitleEnglish), JsonText(it, d.Search.Poster), JsonText(it, d.Search.Link), JsonText(it, d.Search.MalId));
                diag = "url=" + url + " | matches=" + (items?.Count ?? 0).ToString(CultureInfo.InvariantCulture)
                    + (!(root is Dictionary<string, object> || root is List<object>) ? " | error=the answer is not JSON" : items == null ? " | error=no list at \"" + d.Search.JsonPath + "\"" : "");
            }
            else
            {
                var fields = new Dictionary<string, string> { ["title"] = d.Search.Title, ["link"] = d.Search.Link };
                if (d.Search.TitleEnglish != null) fields["titleEnglish"] = d.Search.TitleEnglish;
                if (d.Search.Poster != null) fields["poster"] = d.Search.Poster;
                if (d.Search.MalId != null) fields["malId"] = d.Search.MalId;
                var page = await f.ReadRowsAsync(url, d, d.Search.Item, fields, null, null, ct);
                foreach (var r in page.Rows)
                    Add(found, d, Get(r, "title"), Get(r, "titleEnglish"), Get(r, "poster"), Get(r, "link"), Get(r, "malId"));
                diag = page.Diagnostic ?? "url=" + url + " | matches=" + page.Rows.Count.ToString(CultureInfo.InvariantCulture);
            }
            if (found.Count == 0) LastDiagnostic = diag;
            return found;
        }

        static void Add(List<SourceAnime> list, SourceDef d, string title, string english, string poster, string link, string mal)
        {
            string abs = Absolute(d.BaseUrl, link);
            title = Tidy(title); english = Tidy(english);
            if (abs == null || title.Length == 0 && english.Length == 0 || list.Count >= MaxResults || list.Any(a => a.Link == abs)) return;
            int.TryParse(Regex.Match(mal ?? "", @"\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int malId);
            list.Add(new SourceAnime
            {
                Title = title.Length > 0 ? title : english, TitleEnglish = english.Length > 0 ? english : null,
                Poster = Absolute(d.BaseUrl, poster), Link = abs, MalId = malId,
            });
        }

        // every episode of a show, following "next page" up to MaxPages. Also fills in the show's MAL id when the page names one.
        public async Task<List<SourceEpisode>> EpisodesAsync(SourceDef d, SourceAnime anime, CancellationToken ct)
        {
            var f = fetcher();
            var eps = new List<SourceEpisode>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string url = anime.Link;
            for (int pages = 0; url != null && pages < MaxPages && seen.Add(url); pages++)
            {
                string next;
                if (d.Episodes.JsonPath != null)
                {
                    var root = MiniJson.Parse(await f.GetTextAsync(url, d, ct));
                    foreach (var it in JsonPathGet(root, d.Episodes.JsonPath) as List<object> ?? new List<object>())
                        AddEpisode(eps, d, JsonText(it, d.Episodes.Number), JsonText(it, d.Episodes.Title), JsonText(it, d.Episodes.Link));
                    next = d.Episodes.NextPage != null ? Absolute(d.BaseUrl, JsonText(root, d.Episodes.NextPage)) : null;
                    if (anime.MalId <= 0 && d.MalId != null) anime.MalId = Num(JsonText(root, d.MalId));
                }
                else
                {
                    var fields = new Dictionary<string, string> { ["link"] = d.Episodes.Link };
                    if (d.Episodes.Number != null) fields["number"] = d.Episodes.Number;
                    if (d.Episodes.Title != null) fields["title"] = d.Episodes.Title;
                    var pageFields = d.MalId != null ? new Dictionary<string, string> { ["malId"] = d.MalId } : null;
                    var page = await f.ReadRowsAsync(url, d, d.Episodes.Selector, fields, pageFields, d.Episodes.NextPage, ct);
                    foreach (var r in page.Rows) AddEpisode(eps, d, Get(r, "number"), Get(r, "title"), Get(r, "link"));
                    next = Absolute(d.BaseUrl, page.Next);
                    if (anime.MalId <= 0) anime.MalId = Num(Get(page.Page, "malId"));
                }
                url = next;
            }
            // a site that lists newest first: oldest first in Up next. Unnumbered rows keep the order they came in.
            return eps.Any(e => e.Number > 0) ? eps.Select((e, i) => new { e, i }).OrderBy(x => x.e.Number > 0 ? x.e.Number : int.MaxValue).ThenBy(x => x.i).Select(x => x.e).ToList() : eps;
        }

        static void AddEpisode(List<SourceEpisode> list, SourceDef d, string number, string title, string link)
        {
            string abs = Absolute(d.BaseUrl, link);
            if (abs == null || list.Any(e => e.Link == abs)) return;
            var m = Regex.Match(number ?? "", @"\d+");
            list.Add(new SourceEpisode { Number = m.Success && int.TryParse(m.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0, Title = Tidy(title), Link = abs });
        }

        public async Task<SourceStream> ResolveAsync(SourceDef d, SourceEpisode ep, CancellationToken ct)
        {
            var s = await fetcher().SniffAsync(ep.Link, d, d.ServerSteps, d.SniffPatterns, ct);
            if (s == null || !SourceStore.IsHttp(s.Url)) throw new SourceException("No video came up on that page.");
            foreach (var kv in d.Headers)
                if (!s.Headers.ContainsKey(kv.Key)) s.Headers[kv.Key] = kv.Value;
            return s;
        }

        // ---------------------------------------------------------------- pure helpers
        // a link from a source as a full http(s) address, else null (javascript:, data:, empty)
        public static string Absolute(string baseUrl, string link)
        {
            link = (link ?? "").Trim();
            if (link.Length == 0) return null;
            if (!Uri.TryCreate(link, UriKind.Absolute, out var u))
            {
                if (!Uri.TryCreate(baseUrl + "/", UriKind.Absolute, out var b) || !Uri.TryCreate(b, link, out u)) return null;
            }
            return u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : null;
        }

        // "a.b.0.c": objects by name, arrays by number; "" or "$" is the root
        public static object JsonPathGet(object root, string path)
        {
            object cur = root;
            foreach (var part in (path ?? "").Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == "$") continue;
                if (cur is Dictionary<string, object> o) cur = o.TryGetValue(part, out var v) ? v : null;
                else if (cur is List<object> a && int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && i >= 0 && i < a.Count) cur = a[i];
                else return null;
            }
            return cur;
        }

        static string JsonText(object node, string path)
        {
            if (path == null) return null;
            object v = JsonPathGet(node, path);
            return v is string s ? s : v is double dbl ? dbl.ToString("0.###", CultureInfo.InvariantCulture) : null;
        }

        static string Get(IDictionary<string, string> d, string k) => d != null && d.TryGetValue(k, out var v) ? v : null;
        static string Tidy(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();
        static int Num(string s) => int.TryParse(Regex.Match(s ?? "", @"\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

        // mpv's http-header-fields takes a comma separated list; "%len%text" keeps commas inside a value from splitting it
        public static string MpvHeaderList(IDictionary<string, string> headers) =>
            string.Join(",", headers.Where(h => !h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(h.Value) && h.Key.IndexOfAny(new[] { ':', '\r', '\n' }) < 0 && h.Value.IndexOfAny(new[] { '\r', '\n' }) < 0)
                .Select(h => { string line = h.Key + ": " + h.Value; return "%" + Encoding.UTF8.GetByteCount(line).ToString(CultureInfo.InvariantCulture) + "%" + line; }));
    }
}
