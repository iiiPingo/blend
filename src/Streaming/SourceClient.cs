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
        public double Value;                      // the number with its fraction (12.5 is an episode between 12 and 13); 0 when there is none
        public string Title, Link, Thumbnail;     // Thumbnail: a full address, or null
        public string NumberText => Value > 0 ? (Value == Math.Floor(Value) ? ((long)Value).ToString(CultureInfo.InvariantCulture) : Value.ToString("0.##", CultureInfo.InvariantCulture)) : Number > 0 ? Number.ToString(CultureInfo.InvariantCulture) : "";
        public string Label => NumberText.Length > 0 ? "Episode " + NumberText + (string.IsNullOrEmpty(Title) ? "" : " · " + Title) : Title ?? "Episode";
    }

    // what a page started playing: the address, and what the site's own player sent with the request
    sealed class SourceStream
    {
        public string Url;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<SourceSubtitle> Subtitles = new List<SourceSubtitle>();     // .vtt / .srt files the page asked for while its video was starting
    }

    sealed class SourceSubtitle
    {
        public string Url;
        public string Label, Lang;       // from a <track> element or a JSON answer, when that is where it was found
        public string LocalPath;         // the downloaded copy in the temp folder
        public string Content;           // the text itself, for a blob: track whose page read it out (a blob: address is only good inside its own frame)
        public bool IsBlob => Url != null && Url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);
        public bool Verified;            // known to be dialogue: a <track> of captions or subtitles, a JSON track that is not a thumbnail one, or a file whose content was read
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);     // Referer, Origin and User-Agent of the page's own request
    }

    sealed class PageRows
    {
        public List<Dictionary<string, string>> Rows = new List<Dictionary<string, string>>();
        public string Next;                                                   // the next page's address, when the page has one
        public Dictionary<string, string> Page = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // values read once off the page
        public string Diagnostic;                                             // where the browser ended up, the page title and how many items matched
    }

    // Which of the addresses a page asked for is the video. A playlist (.m3u8) is taken at once; anything else (a pre-roll or dummy .mp4)
    // is held for a few seconds in case the playlist follows. A source that sniffs no playlists takes the first match, with no wait.
    sealed class SniffChoice
    {
        public const int GraceMs = 3000;
        readonly bool wantsPlaylist;
        DateTime heldAt;
        public SourceStream Held { get; private set; }
        public bool SeenPlaylist { get; private set; }

        public SniffChoice(IEnumerable<string> patterns) { wantsPlaylist = patterns != null && patterns.Any(p => p != null && p.IndexOf("m3u8", StringComparison.OrdinalIgnoreCase) >= 0); }

        public static bool IsPlaylist(string url) => url != null && url.IndexOf(".m3u8", StringComparison.OrdinalIgnoreCase) >= 0;

        // a Content-Type that names a video worth taking: an HLS playlist or an MP4
        public static bool IsStreamContentType(string contentType, out bool playlist)
        {
            string t = (contentType ?? "").ToLowerInvariant();
            playlist = t.Contains("mpegurl");
            return playlist || t.Contains("video/mp4");
        }

        // the address to use now, or null to keep waiting
        // isPlaylist: the answer's Content-Type said so (an address like /play?id=3 has no .m3u8 in it)
        public SourceStream Offer(SourceStream s, DateTime now, bool isPlaylist = false)
        {
            bool playlist = isPlaylist || IsPlaylist(s.Url);
            if (playlist) SeenPlaylist = true;
            if (!wantsPlaylist || playlist) return s;
            if (Held == null) { Held = s; heldAt = now; }
            return null;
        }

        // something was just done to make the page play (a click): a playlist it brings gets the full wait, not what is left of it
        public void Extend(DateTime now) { if (Held != null) heldAt = now; }

        // the held address, once nothing better has come for GraceMs
        public SourceStream Due(DateTime now) => Held != null && (now - heldAt).TotalMilliseconds >= GraceMs ? Held : null;
    }

    class SourceException : Exception { public SourceException(string m) : base(m) { } }

    // The only things a source needs from a browser. The real one is WebViewSourceFetcher; tests use a fake that
    // answers with what the in-page script would have returned.
    interface ISourceFetcher : IDisposable
    {
        // the text a page answers with (JSON sources)
        Task<string> GetTextAsync(string url, SourceDef source, CancellationToken ct);
        // items read off the page by Blend's fixed script: one dictionary of field -> value per item, plus page-level values and the next page
        // need: the fields an item must have to count (the page is waited for until some item has them all)
        Task<PageRows> ReadRowsAsync(string url, SourceDef source, string itemSelector, IDictionary<string, string> fields,
            IDictionary<string, string> pageFields, string nextPageSelector, IList<string> need, CancellationToken ct);
        // opens the page, clicks the steps, and returns the first address that matches a pattern
        Task<SourceStream> SniffAsync(string url, SourceDef source, IList<string> steps, IList<string> patterns, CancellationToken ct);
        // the cookies (and the User-Agent they belong to) the browser holds for an address, as request headers; empty when there are none
        Task<IDictionary<string, string>> BrowserHeadersAsync(string url, CancellationToken ct);
        // The JSON a site's page gets its full episode list from: the page is opened, the page's own request for it is caught (an address with all
        // of intercept in it), and the same list is asked for from inside the page (same site, its cookies) at apiUrl, then the pages after it.
        Task<ApiPages> ReadApiAsync(string pageUrl, SourceDef source, string apiUrl, IList<string> intercept, CancellationToken ct);
        // The data a SvelteKit page writes its episode list into: the page's own inline scripts are tried first; with fewer than minimum episodes
        // in them, watchUrl is fetched from inside the page (its cookies, no player opened) and its scripts are tried. Each script is run
        // against a stand-in for __sveltekit_xxx.resolve, and what it resolved comes back as JSON text, one entry per script that gave any.
        Task<List<string>> ReadSvelteAsync(string pageUrl, SourceDef source, string watchUrl, int minimum, CancellationToken ct);
    }

    sealed class ApiPages
    {
        public List<string> Fetched = new List<string>();     // the answers to the page's own asks at apiUrl (and what followed it, a page at a time)
        public List<string> Seen = new List<string>();        // the answers the page itself got
    }

    // Searching, listing episodes and finding the stream, for any declarative source. Plain C#: the browser sits behind ISourceFetcher.
    sealed class SourceClient
    {
        public const int MaxResults = 60, MaxPages = 30;
        readonly Func<ISourceFetcher> fetcher;

        // why the last search or episode list came back empty (null when it had something): for the line under "No results"
        public string LastDiagnostic { get; private set; }

        public SourceClient(Func<ISourceFetcher> fetcher) { this.fetcher = fetcher; }

        public Task<IDictionary<string, string>> BrowserHeadersAsync(string url, CancellationToken ct) => fetcher().BrowserHeadersAsync(url, ct);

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
            var dropped = new Dictionary<string, int>();
            if (d.Search.JsonPath != null)
            {
                var root = MiniJson.Parse(await f.GetTextAsync(url, d, ct));
                var items = JsonPathGet(root, d.Search.JsonPath) as List<object>;
                foreach (var it in items ?? new List<object>())
                    Dropped(dropped, Add(found, d, JsonText(it, d.Search.Title), JsonText(it, d.Search.TitleEnglish), JsonText(it, d.Search.Poster), JsonText(it, d.Search.Link), JsonText(it, d.Search.MalId)));
                diag = "url=" + url + " | matches=" + (items?.Count ?? 0).ToString(CultureInfo.InvariantCulture)
                    + (!(root is Dictionary<string, object> || root is List<object>) ? " | error=the answer is not JSON" : items == null ? " | error=no list at \"" + d.Search.JsonPath + "\"" : "");
            }
            else
            {
                var fields = new Dictionary<string, string> { ["title"] = d.Search.Title, ["link"] = d.Search.Link };
                if (d.Search.TitleEnglish != null) fields["titleEnglish"] = d.Search.TitleEnglish;
                if (d.Search.Poster != null) fields["poster"] = d.Search.Poster;
                if (d.Search.MalId != null) fields["malId"] = d.Search.MalId;
                var page = await f.ReadRowsAsync(url, d, d.Search.Item, fields, null, null, new[] { "title", "link" }, ct);
                foreach (var r in page.Rows)
                    Dropped(dropped, Add(found, d, Get(r, "title"), Get(r, "titleEnglish"), Get(r, "poster"), Get(r, "link"), Get(r, "malId")));
                diag = page.Diagnostic ?? "url=" + url + " | matches=" + page.Rows.Count.ToString(CultureInfo.InvariantCulture);
            }
            if (found.Count == 0)
            {
                // matched items that were thrown away: say why, here and in the log
                if (dropped.Count > 0) diag += " | dropped " + string.Join(", ", dropped.Select(kv => kv.Value.ToString(CultureInfo.InvariantCulture) + " with " + kv.Key));
                LastDiagnostic = diag;
                if (dropped.Count > 0) Log.Note("Sources: " + d.Id + " found items but kept none: " + diag);
            }
            return found;
        }

        static void Dropped(Dictionary<string, int> counts, string why)
        {
            if (why == null) return;
            counts.TryGetValue(why, out int n);
            counts[why] = n + 1;
        }

        // null when the row was added, else why it was not
        static string Add(List<SourceAnime> list, SourceDef d, string title, string english, string poster, string link, string mal)
        {
            string abs = Absolute(d.BaseUrl, link);
            title = Tidy(title); english = Tidy(english);
            if (title.Length == 0 && english.Length == 0) return "no title";
            if (abs == null) return "no usable link";
            if (list.Count >= MaxResults || list.Any(a => a.Link == abs)) return list.Count >= MaxResults ? "the list full" : "a link already listed";
            int.TryParse(Regex.Match(mal ?? "", @"\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int malId);
            list.Add(new SourceAnime
            {
                Title = title.Length > 0 ? title : english, TitleEnglish = english.Length > 0 ? english : null,
                Poster = Absolute(d.BaseUrl, poster), Link = abs, MalId = malId,
            });
            return null;
        }

        // every episode of a show, following "next page" up to MaxPages. Also fills in the show's MAL id when the page names one.
        public async Task<List<SourceEpisode>> EpisodesAsync(SourceDef d, SourceAnime anime, CancellationToken ct)
        {
            var f = fetcher();
            // The whole list, by whichever way the source has: the SvelteKit data in its page, then its JSON; the page's own cards are the
            // fallback. A list of the minimum or more is taken as it is; a shorter one is compared with the others, and the longest wins.
            List<SourceEpisode> best = null;
            int enough = d.Episodes.Svelte?.Minimum ?? 20;
            if (d.Episodes.Svelte != null)
            {
                best = await SvelteEpisodesAsync(f, d, anime, ct);
                // enough, or a short show: with a player page set, a short list was already checked against that page, so it is the whole list
                if (best != null && (best.Count >= enough || best.Count > 0 && d.Episodes.Svelte.Page != null)) return best;
            }
            if (d.Episodes.Api != null)
            {
                var api = await ApiEpisodesAsync(f, d, anime, ct);
                if (api != null && (best == null || api.Count > best.Count)) best = api;
                if (best != null && best.Count >= enough && d.Episodes.Svelte == null) return best;
            }
            var dom = await DomEpisodesAsync(f, d, anime, ct);
            return best != null && best.Count > 0 && best.Count >= dom.Count ? best : dom;
        }

        // the page's own cards (and the pages after it)
        async Task<List<SourceEpisode>> DomEpisodesAsync(ISourceFetcher f, SourceDef d, SourceAnime anime, CancellationToken ct)
        {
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
                        AddEpisode(eps, d, JsonText(it, d.Episodes.Number), JsonText(it, d.Episodes.Title), JsonText(it, d.Episodes.Link), JsonText(it, d.Episodes.Thumbnail));
                    next = d.Episodes.NextPage != null ? Absolute(d.BaseUrl, JsonText(root, d.Episodes.NextPage)) : null;
                    if (anime.MalId <= 0 && d.MalId != null) anime.MalId = Num(JsonText(root, d.MalId));
                }
                else
                {
                    var fields = new Dictionary<string, string> { ["link"] = d.Episodes.Link };
                    if (d.Episodes.Number != null) fields["number"] = d.Episodes.Number;
                    if (d.Episodes.Title != null) fields["title"] = d.Episodes.Title;
                    if (d.Episodes.Thumbnail != null) fields["thumbnail"] = d.Episodes.Thumbnail;
                    var pageFields = d.MalId != null ? new Dictionary<string, string> { ["malId"] = d.MalId } : null;
                    var page = await f.ReadRowsAsync(url, d, d.Episodes.Selector, fields, pageFields, d.Episodes.NextPage, new[] { "link" }, ct);
                    foreach (var r in page.Rows) AddEpisode(eps, d, Get(r, "number"), Get(r, "title"), Get(r, "link"), Get(r, "thumbnail"));
                    next = Absolute(d.BaseUrl, page.Next);
                    if (anime.MalId <= 0) anime.MalId = Num(Get(page.Page, "malId"));
                }
                url = next;
            }
            // a site that lists newest first: oldest first in Up next. Unnumbered rows keep the order they came in.
            return eps.Any(e => e.Value > 0) ? eps.Select((e, i) => new { e, i }).OrderBy(x => x.e.Value > 0 ? x.e.Value : double.MaxValue).ThenBy(x => x.i).Select(x => x.e).ToList() : eps;
        }

        // ---------------------------------------------------------------- the list inside a SvelteKit page
        async Task<List<SourceEpisode>> SvelteEpisodesAsync(ISourceFetcher f, SourceDef d, SourceAnime anime, CancellationToken ct)
        {
            var sv = d.Episodes.Svelte;
            if (!Uri.TryCreate(anime.Link, UriKind.Absolute, out var page)) return null;
            var m = Regex.Match(page.AbsolutePath, sv.IdPattern);
            if (!m.Success || m.Groups.Count < 2 || m.Groups[1].Length == 0) return null;
            string id = m.Groups[1].Value, origin = page.GetLeftPart(UriPartial.Authority);
            string slug = m.Groups.Count > 2 && m.Groups[2].Success ? m.Groups[2].Value : null;
            string watchPage = sv.Page == null ? null : sv.Page.Replace("{origin}", origin).Replace("{id}", Uri.EscapeDataString(id)).Replace("{/slug}", string.IsNullOrEmpty(slug) ? "" : "/" + Uri.EscapeDataString(slug)).Replace("{slug}", slug ?? "");
            List<string> captured;
            try { captured = await f.ReadSvelteAsync(anime.Link, d, watchPage, sv.Minimum, ct); }
            catch (OperationCanceledException) { throw; }
            catch (SourceException ex) { Log.Note("Sources: " + d.Id + ": the page's SvelteKit data was not read (" + ex.Message + ")"); return null; }
            var best = new List<SourceEpisode>();
            foreach (var one in captured ?? new List<string>())
            {
                var eps = MergeApi(new[] { one }, d, anime.Link, id, sv.Watch, slug);
                if (eps.Count > best.Count) best = eps;
            }
            Log.Note("Sources: " + d.Id + ": the page's SvelteKit data gave " + best.Count.ToString(CultureInfo.InvariantCulture) + " episode(s)");
            return best.Count > 0 ? best : null;
        }

        static readonly Regex RxSvelteResolve = new Regex(@"(__sveltekit_[A-Za-z0-9_]+)\s*\.\s*resolve\s*\(", RegexOptions.Compiled);
        static readonly Regex RxScriptBlock = new Regex(@"<script\b[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // the scripts of a page's HTML that carry SvelteKit data with an episodes list in it
        public static List<string> ExtractSvelteScripts(string html)
        {
            var found = new List<string>();
            foreach (Match m in RxScriptBlock.Matches(html ?? ""))
            {
                string text = m.Groups[1].Value;
                if (RxSvelteResolve.IsMatch(text) && text.IndexOf("episodes:", StringComparison.Ordinal) >= 0) found.Add(text);
            }
            return found;
        }

        // The script, run in the page against a stand-in for the site's __sveltekit_xxx object: every resolve(id, fn) has its fn called and
        // the result kept. Nothing is evaluated from a
        // string: the script text is the body of the function that is run. The result is the kept values as JSON, or null when the
        // script is not one of these. The script itself calls (function(a,b){...})({},{}), which brings its hoisted references with it.
        public static string SvelteWrapper(string script)
        {
            var m = RxSvelteResolve.Match(script ?? "");
            if (!m.Success) return null;
            string name = m.Groups[1].Value;
            return "(function(){var __captured=[];const " + name + "={resolve:function(_id,fn){try{__captured.push(typeof fn===\"function\"?fn():fn);}catch(e){}}};\n" +
                   script + "\n;return JSON.stringify(__captured);})()";
        }

        // pictures from TMDB come as the original (several megabytes): a card needs the 500-wide one
        public static string SmallerPicture(string url) =>
            url != null && url.StartsWith("https://image.tmdb.org/t/p/original/", StringComparison.OrdinalIgnoreCase) ? "https://image.tmdb.org/t/p/w500/" + url.Substring("https://image.tmdb.org/t/p/original/".Length) : url;

        // how many episodes (objects with a number) the longest list in a piece of JSON has
        public static int EpisodeCount(string json)
        {
            object root; try { root = MiniJson.Parse(json); } catch { return 0; }
            var list = FindEpisodeList(root);
            return list == null ? 0 : list.OfType<Dictionary<string, object>>().Count(x => NumberOf(x) > 0);
        }

        // ---------------------------------------------------------------- the whole episode list from the site's own JSON
        // A page that only shows part of a long show at a time (it loads its list in pieces as it scrolls) gets the whole list from a JSON address;
        // that address is asked for again from inside the page, with a limit big enough for everything, and the pages after it are followed.
        // The page's own answer is kept too, and whichever list has more episodes wins. Null when nothing came back (the page's own list is used).
        async Task<List<SourceEpisode>> ApiEpisodesAsync(ISourceFetcher f, SourceDef d, SourceAnime anime, CancellationToken ct)
        {
            var api = d.Episodes.Api;
            if (!Uri.TryCreate(anime.Link, UriKind.Absolute, out var page)) return null;
            var m = Regex.Match(page.AbsolutePath, api.IdPattern);
            if (!m.Success || m.Groups.Count < 2 || m.Groups[1].Length == 0) return null;
            string id = m.Groups[1].Value, origin = page.GetLeftPart(UriPartial.Authority);
            string slug = m.Groups.Count > 2 && m.Groups[2].Success ? m.Groups[2].Value : null;
            string apiUrl = api.Url.Replace("{origin}", origin).Replace("{base}", d.BaseUrl).Replace("{id}", Uri.EscapeDataString(id));
            ApiPages pages;
            try { pages = await f.ReadApiAsync(anime.Link, d, apiUrl, InterceptParts(api.Url), ct); }
            catch (OperationCanceledException) { throw; }
            catch (SourceException ex) { Log.Note("Sources: " + d.Id + ": the episode list's JSON was not read (" + ex.Message + "); the page's own list is used"); return null; }
            var fetched = MergeApi(pages.Fetched, d, anime.Link, id, api.Watch, slug);
            var seen = MergeApi(pages.Seen, d, anime.Link, id, api.Watch, slug);
            var best = seen.Count > fetched.Count ? seen : fetched;
            Log.Note("Sources: " + d.Id + ": the episode list's JSON gave " + best.Count.ToString(CultureInfo.InvariantCulture) + " episode(s) (asked for: " + fetched.Count.ToString(CultureInfo.InvariantCulture) + ", the page's own: " + seen.Count.ToString(CultureInfo.InvariantCulture) + ")");
            return best.Count > 0 ? best : null;
        }

        static List<SourceEpisode> MergeApi(IEnumerable<string> bodies, SourceDef d, string showLink, string id, string watch = null, string slug = null)
        {
            var seen = new HashSet<double>();
            var all = new List<SourceEpisode>();
            foreach (var body in bodies ?? new string[0])
                foreach (var e in ParseEpisodesApi(body, d, showLink, id, watch, slug))
                    if (seen.Add(e.Value)) all.Add(e);
            return all.OrderBy(e => e.Value).ToList();
        }

        // what the site's own request for the list has in its address: "/api/shows/" and "/episodes" for ".../api/shows/{id}/episodes?limit=..."
        public static List<string> InterceptParts(string template)
        {
            string path = Regex.Replace((template ?? "").Split('?')[0], @"^(?:\{origin\}|\{base\}|https?://[^/]+)", "");
            return path.Split(new[] { "{id}" }, StringSplitOptions.None).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        }

        static readonly string[] NumberKeys = { "number", "episode", "ep", "episodeNumber", "episode_number", "epNum", "num" };

        static double NumberOf(Dictionary<string, object> it)
        {
            foreach (var k in NumberKeys)
            {
                if (!it.TryGetValue(k, out var v) || v == null) continue;
                if (v is double dbl && dbl > 0) return dbl;
                if (v is string s && double.TryParse(Regex.Match(s, @"\d+(?:\.\d+)?").Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && parsed > 0) return parsed;
            }
            return 0;
        }

        static string FirstString(Dictionary<string, object> it, params string[] keys)
        {
            foreach (var k in keys)
            {
                if (!it.TryGetValue(k, out var v) || v == null) continue;
                if (v is string s && s.Trim().Length > 0) return s.Trim();
                if (v is Dictionary<string, object> o)       // { "english": "...", "romaji": "..." } or { "url": "..." }
                    foreach (var inner in new[] { "url", "src", "english", "en", "romaji", "default", "large", "medium" })
                        if (o.TryGetValue(inner, out var iv) && iv is string iStr && iStr.Trim().Length > 0) return iStr.Trim();
            }
            return null;
        }

        // the list of episodes in an answer of any shape: a root array, or one under data, episodes, results... (providers, pages), found as the
        // list of objects with the most numbered items
        static List<object> FindEpisodeList(object node, int depth = 0)
        {
            List<object> best = null; int bestScore = 0;
            void Walk(object n, int dep)
            {
                if (dep > 6 || n == null) return;
                if (n is List<object> l)
                {
                    int score = l.OfType<Dictionary<string, object>>().Count(x => NumberOf(x) > 0);
                    if (score > bestScore) { best = l; bestScore = score; }
                    foreach (var item in l.Take(3)) Walk(item, dep + 1);      // (a list of providers, each with its own list)
                }
                else if (n is Dictionary<string, object> d) foreach (var v in d.Values) Walk(v, dep + 1);
            }
            Walk(node, depth);
            return best;
        }

        static string SlugOf(string showLink, string id)
        {
            if (!Uri.TryCreate(showLink, UriKind.Absolute, out var u)) return "";
            string last = u.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "";
            return last.Length == 0 || last == id || Regex.IsMatch(last, @"^\d+$") ? "" : last;
        }

        // Every episode in an answer, as the card list wants it: number (the fraction kept), title (never just "Episode N"), thumbnail and page.
        // One per number. An item's own link is used (a relative one against the show page's site); without one, the source's watch template.
        public static List<SourceEpisode> ParseEpisodesApi(string json, SourceDef d, string showLink, string id, string watch = null, string slug = null)
        {
            watch = watch ?? d.Episodes.Api?.Watch ?? d.Episodes.Svelte?.Watch;
            var result = new List<SourceEpisode>();
            object root; try { root = MiniJson.Parse(json); } catch { return result; }
            var list = FindEpisodeList(root);
            if (list == null || !Uri.TryCreate(showLink, UriKind.Absolute, out var page)) return result;
            string origin = page.GetLeftPart(UriPartial.Authority);
            slug = slug ?? SlugOf(showLink, id);
            var seen = new HashSet<double>();
            foreach (var o in list)
            {
                var it = o as Dictionary<string, object>;
                if (it == null) continue;
                double value = NumberOf(it);
                if (value <= 0 || !seen.Add(value)) continue;
                string link = FirstString(it, "url", "link", "href", "watchUrl", "watch_url", "path");
                string abs = link != null ? Absolute(origin, link) : null;
                if (abs == null && watch != null)
                {
                    string numberText = value == Math.Floor(value) ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("0.##", CultureInfo.InvariantCulture);
                    abs = Absolute(origin, watch.Replace("{origin}", origin).Replace("{id}", id ?? "").Replace("{number}", numberText).Replace("{/slug}", slug.Length > 0 ? "/" + slug : "").Replace("{slug}", slug));
                }
                if (abs == null) continue;
                result.Add(new SourceEpisode
                {
                    Number = (int)value, Value = value, Link = abs,
                    Title = CleanEpisodeTitle(FirstString(it, "title", "name", "episodeTitle", "episode_title"), value),
                    Thumbnail = SmallerPicture(Absolute(origin, FirstString(it, "thumbnail", "image", "img", "snapshot", "cover", "still", "thumb", "poster"))),
                });
            }
            return result.OrderBy(e => e.Value).ToList();
        }

        // The address of the next page of an answer, when it says there is one (a cursor, a next address, or page numbers); else null.
        public static string NextApiUrl(string currentUrl, string json)
        {
            object root; try { root = MiniJson.Parse(json); } catch { return null; }
            var places = new List<Dictionary<string, object>>();
            if (root is Dictionary<string, object> r)
            {
                places.Add(r);
                foreach (var k in new[] { "meta", "pagination", "paging", "pageInfo", "page_info", "data" })
                    if (r.TryGetValue(k, out var v) && v is Dictionary<string, object> dd) places.Add(dd);
            }
            foreach (var p in places)
            {
                string next = FirstString(p, "next", "nextUrl", "next_url", "nextPage");
                if (next != null && Uri.TryCreate(currentUrl, UriKind.Absolute, out var cur) && Uri.TryCreate(cur, next, out var nu) && (nu.Scheme == Uri.UriSchemeHttp || nu.Scheme == Uri.UriSchemeHttps) && !nu.AbsoluteUri.Equals(currentUrl, StringComparison.OrdinalIgnoreCase))
                    return nu.AbsoluteUri;
                string cursor = FirstString(p, "nextCursor", "next_cursor", "endCursor", "cursorNext");
                bool more = !p.TryGetValue("hasMore", out var hm) && !p.TryGetValue("has_more", out hm) && !p.TryGetValue("hasNext", out hm) && !p.TryGetValue("has_next", out hm) || hm is bool hb && hb;
                if (cursor != null && more) return SetQuery(currentUrl, "cursor", cursor);
                double page = p.TryGetValue("page", out var pv) && pv is double pd ? pd : p.TryGetValue("currentPage", out pv) && pv is double pd2 ? pd2 : 0;
                double pages = 0;
                foreach (var k in new[] { "totalPages", "total_pages", "pages", "lastPage", "last_page" })
                    if (p.TryGetValue(k, out var tv) && tv is double td) { pages = td; break; }
                bool flagged = (p.TryGetValue("hasMore", out var f1) && f1 is bool b1 && b1) || (p.TryGetValue("has_more", out var f2) && f2 is bool b2 && b2) || (p.TryGetValue("hasNext", out var f3) && f3 is bool b3 && b3) || (p.TryGetValue("has_next", out var f4) && f4 is bool b4 && b4);
                if (page > 0 && (flagged || pages > page)) return SetQuery(currentUrl, "page", ((long)page + 1).ToString(CultureInfo.InvariantCulture));
            }
            return null;
        }

        static string SetQuery(string url, string key, string value)
        {
            string enc = Uri.EscapeDataString(value);
            var rx = new Regex("([?&])" + Regex.Escape(key) + "=[^&#]*");
            if (rx.IsMatch(url)) return rx.Replace(url, "$1" + key + "=" + enc);
            return url + (url.Contains("?") ? "&" : "?") + key + "=" + enc;
        }

        static void AddEpisode(List<SourceEpisode> list, SourceDef d, string number, string title, string link, string thumbnail)
        {
            string abs = Absolute(d.BaseUrl, link);
            if (abs == null || list.Any(e => e.Link == abs)) return;
            var m = Regex.Match(number ?? "", @"\d+(?:\.\d+)?");
            double.TryParse(m.Success ? m.Value : "", NumberStyles.Float, CultureInfo.InvariantCulture, out double value);
            list.Add(new SourceEpisode { Number = (int)value, Value = value, Title = CleanEpisodeTitle(title, value), Link = abs, Thumbnail = Absolute(d.BaseUrl, thumbnail) });
        }

        static readonly Regex RxOnlyEpisode = new Regex(@"^(?:(?:episode|ep\.?|e)\s*#?\s*\d+(?:\.\d+)?\s*[:.\-\u2013\u2014]*\s*)+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxEpisodePrefix = new Regex(@"^(?:episode|ep\.?)\s*#?\s*\d+(?:\.\d+)?\s*[:.\-\u2013\u2014]+\s*(?=\S)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // An episode's own title, without the number the list already shows: "Episode 1217", "Episode 1217 Episode 1217", "1217" and
        // "Ep. 12:" are no title (the card says "Episode 1217" itself), and "Episode 12: The Chase" is "The Chase".
        public static string CleanEpisodeTitle(string title, double value)
        {
            string t = Tidy(title);
            if (t.Length == 0) return "";
            if (RxOnlyEpisode.IsMatch(t)) return "";
            if (value > 0 && t.Trim('#', '.', ' ', ':') == (value == Math.Floor(value) ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("0.##", CultureInfo.InvariantCulture))) return "";
            string stripped = RxEpisodePrefix.Replace(t, "");
            return Tidy(stripped);
        }

        public async Task<SourceStream> ResolveAsync(SourceDef d, SourceEpisode ep, CancellationToken ct)
        {
            var s = await fetcher().SniffAsync(ep.Link, d, d.ServerSteps, d.SniffPatterns, ct);
            if (s == null || !SourceStore.IsHttp(s.Url)) throw new SourceException("No video came up on that page.");
            foreach (var kv in d.Headers)
                if (!s.Headers.ContainsKey(kv.Key)) s.Headers[kv.Key] = kv.Value;
            FillFromBase(d.BaseUrl, s.Headers);
            return s;
        }

        // What the page's own request didn't carry: the Referer falls back to the source's address, and the Origin to the Referer's
        // site (a browser's Origin always matches the page that asked), so an embed host that checks them doesn't turn mpv away.
        public static void FillFromBase(string baseUrl, IDictionary<string, string> headers)
        {
            if (!headers.TryGetValue("Referer", out var referer) || string.IsNullOrWhiteSpace(referer))
            {
                if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var b) || b.Scheme != Uri.UriSchemeHttp && b.Scheme != Uri.UriSchemeHttps) return;
                headers["Referer"] = referer = b.GetLeftPart(UriPartial.Authority) + "/";
            }
            if (!headers.TryGetValue("Origin", out var origin) || string.IsNullOrWhiteSpace(origin))
            {
                string derived = OriginOf(referer);
                if (derived != null) headers["Origin"] = derived;
            }
        }

        // "https://embed.cdn.test/player?id=3" -> "https://embed.cdn.test"; null when it isn't a web address
        public static string OriginOf(string address) =>
            Uri.TryCreate(address, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u.GetLeftPart(UriPartial.Authority) : null;

        // ---------------------------------------------------------------- pure helpers
        // a link from a source as a full http(s) address, else null (javascript:, data:, empty)
        public static string Absolute(string baseUrl, string link)
        {
            link = (link ?? "").Trim();
            if (link.Length == 0) return null;
            if (link.StartsWith("//", StringComparison.Ordinal))      // "//cdn.example/x.jpg": the page's own scheme (Windows would read it as a file share)
                link = (Uri.TryCreate(baseUrl, UriKind.Absolute, out var bs) ? bs.Scheme : Uri.UriSchemeHttps) + ":" + link;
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

        // a path, or several separated by commas: the first one that has a value
        static string JsonText(object node, string path)
        {
            if (path == null) return null;
            foreach (var one in path.Split(','))
            {
                object v = JsonPathGet(node, one.Trim());
                string text = v is string s ? s : v is double dbl ? dbl.ToString("0.###", CultureInfo.InvariantCulture) : null;
                if (!string.IsNullOrEmpty(text)) return text;
            }
            return null;
        }

        // ---------------------------------------------------------------- titles and subtitles
        static readonly Regex RxBadge = new Regex(@"\s*[\[(]\s*(?:(?:19|20)\d{2}|sub(?:bed)?|dub(?:bed)?|tv|hd|ova|ona|special|movie|raw|uncensored|dual[ -]audio|\d+\s*(?:eps?|episodes?))(?:\s*[,|/&-]\s*\w+)*\s*[\])]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTail = new Regex(@"\s+(?:\d+\s*(?:eps?|episodes?)|sub|dub|subbed|dubbed)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // a show's title as a site shows it, without its badges: "Sousou no Frieren (2023) [Sub]" -> "Sousou no Frieren". A season or part
        // in brackets stays, since the anime lookup reads it.
        public static string CleanTitle(string title)
        {
            string t = RxBadge.Replace(title ?? "", "");
            for (int i = 0; i < 2; i++) t = RxTail.Replace(t, "");
            t = Tidy(t);
            return t.Length > 0 ? t : Tidy(title);
        }

        // a name that is safe to read as a file name ("Fate/Zero" would be read as a folder, "Dr. Stone" as an extension, and a quote or
        // a bar makes the path functions throw): those characters become spaces
        public static string PathSafe(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name ?? "") sb.Append(c < ' ' || "/\\\"<>|.".IndexOf(c) >= 0 ? ' ' : c);
            return Tidy(sb.ToString());
        }

        static readonly Regex RxSubExt = new Regex(@"\.(?:vtt|srt|ass)(?![A-Za-z0-9])|format=vtt(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxAdToken = new Regex(@"(?:^|[./_?&=-])(?:ads?|adserver|adservice|adsystem|doubleclick|googlesyndication|googleadservices|analytics|tracker|tracking|popads|popunder|exoclick|propellerads|banner|pixel)(?:[./_?&=-]|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // an address that is an ad, a tracker or a preview picture strip, not the episode: never taken for the video while sniffing
        public static bool IsAdOrPreviewUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return false;
            if (IsThumbnailTrack(url)) return true;
            return Uri.TryCreate(url, UriKind.Absolute, out var u) && (RxAdToken.IsMatch(u.Host) || RxAdToken.IsMatch(u.AbsolutePath));
        }

        // a picture strip or a video thumbnail track, not a subtitle: by its address or its label (sprite, thumb, vtt-thumb, preview, storyboard, trickplay)
        public static bool IsThumbnailTrack(string urlOrLabel)
        {
            string all = (urlOrLabel ?? "").ToLowerInvariant();
            return all.Contains("sprite") || all.Contains("thumb") || all.Contains("preview") || all.Contains("storyboard") || all.Contains("trickplay");
        }

        static readonly Regex RxImageCue = new Regex(@"^\S+\.(?:jpe?g|png|webp)(?:[?#]\S*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // A seek-bar thumbnail file is a .vtt too: its cues are pictures ("sprite.jpeg#xywh=0,0,160,90"), not words. It is told by its
        // content, since its address often has nothing in it that says so: a "#xywh=" anywhere, or a cue whose text is an image file.
        public static bool IsThumbnailVtt(string content)
        {
            if (string.IsNullOrEmpty(content)) return false;
            if (content.IndexOf("#xywh=", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            bool inCue = false;
            foreach (var raw in content.Split('\n'))
            {
                string line = raw.Trim('\r', ' ', '\t', '\uFEFF');
                if (line.Length == 0) { inCue = false; continue; }
                if (line.Contains("-->")) { inCue = true; continue; }
                if (inCue && RxImageCue.IsMatch(line)) return true;
            }
            return false;
        }

        // Merges what a frame's track script returned (a JSON list of { kind, label, lang, src, content, page }) into the list of tracks found.
        // A blob: track counts only once its text has come back and is a real dialogue file: not empty, not a web page, not a thumbnail
        // storyboard; until then it is a placeholder, and the wait for subtitles goes on. Never passed on without its text.
        public static void MergeTracks(List<SourceSubtitle> subs, HashSet<string> rejected, string text, int max)
        {
            foreach (var o in (text != null ? MiniJson.Parse(text) as List<object> : null) ?? new List<object>())
            {
                var d = o as Dictionary<string, object>;
                string src = MiniJson.Str(d, "src");
                string label = MiniJson.Str(d, "label");
                bool blob = src != null && src.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);
                if (subs.Count >= max || !(blob || SourceStore.IsHttp(src)) || !blob && IsThumbnailTrack(src) || IsThumbnailTrack(label) || rejected.Contains(src)) continue;
                string kind = MiniJson.Str(d, "kind") ?? "";
                bool dialogue = kind == "captions" || kind == "subtitles";      // a track that says so; with no kind it is only a candidate
                var have = subs.FirstOrDefault(x => x.Url == src);
                string page = MiniJson.Str(d, "page");

                if (blob)
                {
                    string content = d.TryGetValue("content", out var cv) ? cv as string : null;
                    if (content != null && (!SubtitleFiles.LooksLikeSubtitle(Encoding.UTF8.GetBytes(content)) || IsThumbnailVtt(content)))
                    {
                        rejected.Add(src);
                        subs.RemoveAll(x => x.Url == src);
                        Log.Note("Sources: left out a blob: subtitle (" + (content.Trim().Length == 0 ? "no text" : "not dialogue") + ")");
                        continue;
                    }
                    if (have == null) { have = new SourceSubtitle { Url = src, Label = label, Lang = MiniJson.Str(d, "lang") }; subs.Add(have); }
                    if (string.IsNullOrEmpty(have.Label)) have.Label = label;
                    if (string.IsNullOrEmpty(have.Lang)) have.Lang = MiniJson.Str(d, "lang");
                    if (content != null) { have.Content = content; have.Verified = true; }
                    continue;
                }

                if (have != null) { if (dialogue) have.Verified = true; if (string.IsNullOrEmpty(have.Label)) have.Label = label; if (string.IsNullOrEmpty(have.Lang)) have.Lang = MiniJson.Str(d, "lang"); continue; }
                var sub = new SourceSubtitle { Url = src, Label = label, Lang = MiniJson.Str(d, "lang"), Verified = dialogue };
                if (SourceStore.IsHttp(page)) { sub.Headers["Referer"] = page; if (OriginOf(page) is string og) sub.Headers["Origin"] = og; }
                subs.Add(sub);
            }
        }

        // is there a verified dialogue track yet (the wait for subtitles ends on that, never on a thumbnail file)
        public static bool HasDialogue(IEnumerable<SourceSubtitle> subs) => subs != null && subs.Any(s => s.Verified);

        // a subtitle file the page asked for: .vtt, .srt or .ass (or format=vtt) anywhere in the address, query string included
        // (".assets" is not ".ass"), and nothing named sprite, thumb, preview, storyboard or trickplay
        public static bool IsSubtitleUrl(string url)
        {
            if (!SourceStore.IsHttp(url) || IsThumbnailTrack(url)) return false;
            return RxSubExt.IsMatch(url);
        }

        // a response that is a subtitle file by what it says it is
        public static bool IsSubtitleContentType(string contentType)
        {
            string t = (contentType ?? "").ToLowerInvariant();
            return t.Contains("text/vtt") || t.Contains("x-subrip") || t.Contains("text/srt");
        }

        // Tracks named in a stream's JSON answer: any "tracks", "subtitles" or "captions" list whose items have an address (url, file or src)
        // and, usually, a label and a language. Thumbnail and metadata tracks are left out.
        public static List<SourceSubtitle> ParseSubtitleJson(string json)
        {
            var found = new List<SourceSubtitle>();
            Walk(MiniJson.Parse(json), 0, found);
            return found;
        }

        static void Walk(object node, int depth, List<SourceSubtitle> found)
        {
            if (depth > 8 || found.Count >= 32) return;
            if (node is Dictionary<string, object> d)
            {
                foreach (var kv in d)
                {
                    bool list = kv.Value is List<object> && (kv.Key.Equals("tracks", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("subtitles", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("captions", StringComparison.OrdinalIgnoreCase));
                    if (list)
                        foreach (var item in (List<object>)kv.Value)
                        {
                            var o = item as Dictionary<string, object>;
                            if (o == null) continue;
                            string kind = (MiniJson.Str(o, "kind") ?? MiniJson.Str(o, "type") ?? "").ToLowerInvariant();
                            if (kind == "thumbnails" || kind == "metadata" || kind == "chapters" || kind == "thumbnail") continue;
                            string url = MiniJson.Str(o, "url") ?? MiniJson.Str(o, "file") ?? MiniJson.Str(o, "src");
                            string jsonLabel = MiniJson.Str(o, "label") ?? MiniJson.Str(o, "name");
                            if (!SourceStore.IsHttp(url) || IsThumbnailTrack(url) || IsThumbnailTrack(jsonLabel) || found.Any(x => x.Url == url)) continue;
                            found.Add(new SourceSubtitle
                            {
                                Verified = true,
                                Url = url,
                                Label = MiniJson.Str(o, "label") ?? MiniJson.Str(o, "name") ?? MiniJson.Str(o, "language"),
                                Lang = MiniJson.Str(o, "lang") ?? MiniJson.Str(o, "srclang") ?? MiniJson.Str(o, "code") ?? MiniJson.Str(o, "language"),
                            });
                        }
                    else Walk(kv.Value, depth + 1, found);
                }
            }
            else if (node is List<object> l)
                foreach (var item in l) Walk(item, depth + 1, found);
        }

        // the first English subtitle (its language code, its label, or its file name says so), else the first one: what to select
        public static int PickSubtitle(IList<SourceSubtitle> subs)
        {
            for (int i = 0; i < (subs?.Count ?? 0); i++) if (IsEnglishSubtitle(subs[i])) return i;
            return (subs?.Count ?? 0) > 0 ? 0 : -1;
        }

        public static bool IsEnglishSubtitle(SourceSubtitle s)
        {
            string lang = (s.Lang ?? "").Trim().ToLowerInvariant();
            if (lang == "en" || lang == "eng" || lang.StartsWith("en-") || lang.StartsWith("en_")) return true;
            string name = ((s.Label ?? "") + " " + SubtitleTitle(s.Url)).ToLowerInvariant();
            return Regex.IsMatch(name, @"(?:^|[^a-z])(?:en|eng|english)(?:[^a-z]|$)");
        }

        // the name a subtitle track shows in the menu: its file name ("english"), or "Subtitles" when that is only digits or a hash
        public static string SubtitleTitle(string url)
        {
            string stem = Uri.TryCreate(url, UriKind.Absolute, out var u) ? System.IO.Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(u.AbsolutePath)) : "";
            stem = Tidy(PathSafe(stem).Replace('_', ' '));
            return stem.Length > 0 && stem.Length <= 24 && stem.Any(char.IsLetter) && !Regex.IsMatch(stem, @"^[0-9a-f]{16,}$", RegexOptions.IgnoreCase) ? stem : "Subtitles";
        }

        static string Get(IDictionary<string, string> d, string k) => d != null && d.TryGetValue(k, out var v) ? v : null;
        static string Tidy(string s) => Regex.Replace(s ?? "", @"\s+", " ").Trim();
        static int Num(string s) => int.TryParse(Regex.Match(s ?? "", @"\d+").Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;

        // the lines mpv's http-header-fields takes, one per header ("Name: value"). User-Agent and Referer have their own mpv options.
        public static List<string> MpvHeaderLines(IDictionary<string, string> headers) =>
            headers.Where(h => !h.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) && !h.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(h.Value) && h.Key.IndexOfAny(new[] { ':', '\r', '\n' }) < 0 && h.Value.IndexOfAny(new[] { '\r', '\n' }) < 0)
                .Select(h => h.Key + ": " + h.Value).ToList();

        // the same as one comma separated string, "%len%text" keeping commas inside a value from splitting it (mpv's own string form)
        public static string MpvHeaderList(IDictionary<string, string> headers) =>
            string.Join(",", MpvHeaderLines(headers).Select(line => "%" + Encoding.UTF8.GetByteCount(line).ToString(CultureInfo.InvariantCulture) + "%" + line));
    }
}
