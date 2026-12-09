using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Blend
{
    // How to read a search page: either an item selector with a selector per field, or a JSON path with a property per field.
    // A field is "css selector" or "css selector@attribute" (text when there is no attribute); in JSON mode it is a property path.
    sealed class SourceSearchDef
    {
        public string Url;               // with {query}
        public string BrowseUrl;         // optional: a page read with the same selectors, shown while the search box is empty
        public string Item, JsonPath;    // one of them
        public string Title, TitleEnglish, Poster, Link, MalId;
    }

    // Where a site's whole episode list comes from, when its pages only show a few at a time (a long show on a page that loads its list in
    // pieces): a JSON address the site's own pages call. {origin} is the address of the show's page (scheme and host), {base} the source's baseUrl,
    // {id} what idPattern finds in the show's link (idPattern is required: group 1 is the id, group 2, if any, the slug). watch builds an
    // episode's page when the JSON gives no link: {id}, {number}, {origin}, {slug} and {/slug} (the slug with its slash, or nothing); without
    // watch, only episodes whose JSON gives a link are listed.
    sealed class SourceApiDef
    {
        public string Url, IdPattern, Watch;
    }

    // A SvelteKit site writes the whole episode list into its server-rendered page as a script (__sveltekit_xxx.resolve(n, () => ...)). It is
    // looked for in the show's own page and, when that has fewer than minimum episodes, in the page of the show's player (page), fetched
    // from inside the browser without opening the player (without page, the show's own page is all that is read). watch builds each episode's
    // page like api.watch does; idPattern (required) finds {id} (group 1) and {slug} (group 2) in the show's link.
    sealed class SourceSvelteDef
    {
        public string Page, IdPattern, Watch;
        public int Minimum = 20;
    }

    sealed class SourceEpisodesDef
    {
        public SourceApiDef Api;             // optional: the site's own JSON for the list
        public SourceSvelteDef Svelte;       // optional: the list inside a SvelteKit page's script (tried first)
        public string Selector, JsonPath;    // one of them
        public string Number, Title, Link, NextPage;
        public string Thumbnail;             // optional: the episode's picture ("img@src"); "poster" is accepted as another name for it
    }

    // One source, read from a .json file the user imported. Purely declarative: no code is ever run from it.
    sealed class SourceDef
    {
        public string Id, Name, Lang = "en", BaseUrl, File;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<string> BlockHosts = new List<string>();      // hosts whose requests are dropped (ads and trackers)
        public List<string> ServerSteps = new List<string>();     // selectors to click, in order, before the stream shows up
        public List<string> SniffPatterns = new List<string> { ".m3u8", ".mp4" };
        public SourceSearchDef Search;
        public SourceEpisodesDef Episodes;
        public string MalId;                                       // selector on the episodes page that names the MyAnimeList id

        public string LangLabel => Lang.ToUpperInvariant();
    }

    sealed class SourceLoad
    {
        public List<SourceDef> Sources = new List<SourceDef>();
        public List<string> Errors = new List<string>();      // "file.json: why", one per skipped file
    }

    static class SourceStore
    {
        const int MaxFileBytes = 256 * 1024;
        static readonly Regex RxId = new Regex(@"^[a-z0-9][a-z0-9_-]{0,39}$", RegexOptions.Compiled);
        static readonly Regex RxLang = new Regex(@"^[a-z]{2,3}$", RegexOptions.Compiled);

        // every valid *.json in the folder; an invalid one is skipped and named in Errors
        public static SourceLoad Load(string folder)
        {
            var res = new SourceLoad();
            string[] files;
            try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : new string[0]; }
            catch { return res; }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                string name = Path.GetFileName(file);
                string text;
                try
                {
                    if (new FileInfo(file).Length > MaxFileBytes) { res.Errors.Add(name + ": the file is too big for a source"); continue; }
                    text = File.ReadAllText(file, Encoding.UTF8);
                }
                catch (Exception ex) { res.Errors.Add(name + ": can't read it (" + ex.Message + ")"); continue; }
                var def = Parse(text, out string error);
                if (def == null) { res.Errors.Add(name + ": " + error); continue; }
                if (res.Sources.Any(s => s.Id == def.Id)) { res.Errors.Add(name + ": another source already has the id \"" + def.Id + "\""); continue; }
                def.File = file;
                res.Sources.Add(def);
            }
            return res;
        }

        // copies a source file into the folder after checking it. Returns null when done, else why not.
        public static string Import(string folder, string path) => Import(folder, path, out _);

        // the same, and says which source (its id) was added
        public static string Import(string folder, string path, out string id)
        {
            id = null;
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) return "That file is too big for a source.";
                string text = File.ReadAllText(path, Encoding.UTF8);
                var def = Parse(text, out string error);
                if (def == null) return error;
                Directory.CreateDirectory(folder);
                // a source with this id may already live in a file with another name: replace that one, or Load would keep the old
                // file, skip the new one, and the import would look like it worked
                string target = Load(folder).Sources.FirstOrDefault(s => s.Id == def.Id)?.File ?? Path.Combine(folder, def.Id + ".json");
                File.WriteAllText(target, text, new UTF8Encoding(false));
                id = def.Id;
                return null;
            }
            catch (Exception ex) { return "Couldn't import it: " + ex.Message; }
        }

        // removes a source's file, only ever from inside the sources folder. Returns null when done, else why not.
        public static string Delete(string folder, SourceDef def)
        {
            try
            {
                string full = Path.GetFullPath(def?.File ?? ""), dir = Path.GetFullPath(folder).TrimEnd('\\', '/');
                if (!string.Equals(Path.GetDirectoryName(full), dir, StringComparison.OrdinalIgnoreCase)) return "That source isn't in the sources folder.";
                File.Delete(full);
                return null;
            }
            catch (Exception ex) { return "Couldn't delete it: " + ex.Message; }
        }

        public static SourceDef Parse(string json, out string error)
        {
            error = null;
            var root = MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null) { error = "not a JSON object"; return null; }
            var d = new SourceDef { Id = (MiniJson.Str(root, "id") ?? "").Trim().ToLowerInvariant(), Name = (MiniJson.Str(root, "name") ?? "").Trim() };
            if (!RxId.IsMatch(d.Id)) { error = "\"id\" must be 1 to 40 letters, digits, - or _"; return null; }
            if (d.Name.Length == 0) { error = "\"name\" is missing"; return null; }
            string lang = (MiniJson.Str(root, "lang") ?? "en").Trim().ToLowerInvariant();
            if (!RxLang.IsMatch(lang)) { error = "\"lang\" must be a language code such as en or ar"; return null; }
            d.Lang = lang;
            d.BaseUrl = (MiniJson.Str(root, "baseUrl") ?? "").Trim().TrimEnd('/');
            if (!IsHttp(d.BaseUrl)) { error = "\"baseUrl\" must be a web address (http or https)"; return null; }

            var headers = MiniJson.Obj(root, "headers");
            if (headers != null)
                foreach (var kv in headers)
                {
                    if (!(kv.Value is string v)) { error = "\"headers\" values must be text"; return null; }
                    if (kv.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) || kv.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
                    d.Headers[kv.Key] = v;
                }
            d.BlockHosts = Strings(MiniJson.Arr(root, "blockHosts")).Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0).ToList();
            d.ServerSteps = Strings(MiniJson.Arr(root, "serverSteps"));
            var sniff = MiniJson.Obj(root, "sniff");
            var pats = Strings(MiniJson.Arr(sniff, "urlPatterns"));
            if (pats.Count > 0) d.SniffPatterns = pats;
            d.MalId = Clean(MiniJson.Str(root, "malId"));

            var s = MiniJson.Obj(root, "search");
            if (s == null) { error = "\"search\" is missing"; return null; }
            d.Search = new SourceSearchDef
            {
                Url = (MiniJson.Str(s, "url") ?? "").Trim(), Item = Clean(MiniJson.Str(s, "item")), JsonPath = Clean(MiniJson.Str(s, "jsonPath")),
                Title = Clean(MiniJson.Str(s, "title")), TitleEnglish = Clean(MiniJson.Str(s, "titleEnglish")), Poster = Clean(MiniJson.Str(s, "poster")),
                Link = Clean(MiniJson.Str(s, "link")), MalId = Clean(MiniJson.Str(s, "malId")),
            };
            if (!d.Search.Url.Contains("{query}") || !IsHttp(d.Search.Url.Replace("{query}", "x"))) { error = "\"search.url\" must be a web address with {query} in it"; return null; }
            string browse = (MiniJson.Str(s, "browseUrl") ?? "").Trim();
            if (browse.Length > 0)
            {
                if (!SourceStore.IsHttp(browse)) { error = "\"search.browseUrl\" must be a web address (http or https)"; return null; }
                d.Search.BrowseUrl = browse;
            }
            if (d.Search.Item == null == (d.Search.JsonPath == null)) { error = "\"search\" needs exactly one of \"item\" or \"jsonPath\""; return null; }
            if (d.Search.Title == null || d.Search.Link == null) { error = "\"search\" needs \"title\" and \"link\""; return null; }

            var e = MiniJson.Obj(root, "episodes");
            if (e == null) { error = "\"episodes\" is missing"; return null; }
            d.Episodes = new SourceEpisodesDef
            {
                Selector = Clean(MiniJson.Str(e, "selector")), JsonPath = Clean(MiniJson.Str(e, "jsonPath")), Number = Clean(MiniJson.Str(e, "number")),
                Title = Clean(MiniJson.Str(e, "title")), Link = Clean(MiniJson.Str(e, "link")), NextPage = Clean(MiniJson.Str(e, "nextPage")),
                Thumbnail = Clean(MiniJson.Str(e, "thumbnail")) ?? Clean(MiniJson.Str(e, "poster")),
            };
            var api = MiniJson.Obj(e, "api");
            if (api != null)
            {
                string apiUrl = (MiniJson.Str(api, "url") ?? "").Trim();
                if (!apiUrl.Contains("{id}") || !(apiUrl.StartsWith("{origin}") || apiUrl.StartsWith("{base}") || IsHttp(apiUrl.Replace("{id}", "1"))))
                { error = "\"episodes.api.url\" must be a web address (or start with {origin} or {base}) with {id} in it"; return null; }
                string idPattern = Clean(MiniJson.Str(api, "idPattern"));
                if (idPattern == null) { error = "\"episodes.api.idPattern\" is missing (a pattern with the id in group 1)"; return null; }
                try { new Regex(idPattern); } catch (ArgumentException) { error = "\"episodes.api.idPattern\" is not a valid pattern"; return null; }
                d.Episodes.Api = new SourceApiDef { Url = apiUrl, IdPattern = idPattern, Watch = Clean(MiniJson.Str(api, "watch")) };
            }
            if (e.TryGetValue("sveltekit", out var svNode) && svNode is Dictionary<string, object> sv)
            {
                string svId = Clean(MiniJson.Str(sv, "idPattern"));
                if (svId == null) { error = "\"episodes.sveltekit.idPattern\" is missing (a pattern with the id in group 1)"; return null; }
                try { new Regex(svId); } catch (ArgumentException) { error = "\"episodes.sveltekit.idPattern\" is not a valid pattern"; return null; }
                d.Episodes.Svelte = new SourceSvelteDef
                {
                    IdPattern = svId, Page = Clean(MiniJson.Str(sv, "page")),
                    Watch = Clean(MiniJson.Str(sv, "watch")),
                    Minimum = Math.Max(1, (int)(MiniJson.Num(sv, "minimum") > 0 ? MiniJson.Num(sv, "minimum") : 20)),
                };
            }
            if (d.Episodes.Selector == null == (d.Episodes.JsonPath == null)) { error = "\"episodes\" needs exactly one of \"selector\" or \"jsonPath\""; return null; }
            if (d.Episodes.Link == null) { error = "\"episodes\" needs \"link\""; return null; }
            return d;
        }

        static string Clean(string s) { s = (s ?? "").Trim(); return s.Length == 0 || s.Length > 300 ? null : s; }

        static List<string> Strings(List<object> a) => (a ?? new List<object>()).OfType<string>().Select(x => x.Trim()).Where(x => x.Length > 0 && x.Length <= 300).ToList();

        public static bool IsHttp(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
    }
}
