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

    sealed class SourceEpisodesDef
    {
        public string Selector, JsonPath;    // one of them
        public string Number, Title, Link, NextPage;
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
                File.WriteAllText(Path.Combine(folder, def.Id + ".json"), text, new UTF8Encoding(false));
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
            };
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
