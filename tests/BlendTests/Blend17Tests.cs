using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // 1.7.0: torrent batches in Up next, next-season hop
    static partial class Test
    {
        // Show\E01,E02  Show\PART2\E13,E14  Show\PART2\S3\E01  Show\Subs\a.ass  Show\NCOP\op.mkv
        static string MakeSeasonTree(string name)
        {
            string show = Path.Combine(sandbox, name, "Show");
            foreach (var rel in new[] { "E01.mkv", "E02.mkv", @"PART2\E13.mkv", @"PART2\E14.mkv", @"PART2\S3\E01.mkv", @"Subs\a.ass", @"NCOP\op.mkv" })
            {
                string p = Path.Combine(show, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllBytes(p, new byte[16]);
            }
            return show;
        }

        static string Names(UpNextQueue q) => string.Join(",", q.Items.Select(i => Path.GetFileName(Path.GetDirectoryName(i.Path)) + "\\" + Path.GetFileName(i.Path)));

        // AniList: a Watching list with one finished show, one show listed twice, one with no English title
        const string AiringJson = @"{""data"":{""MediaListCollection"":{""lists"":[
            {""entries"":[
              {""media"":{""id"":1,""idMal"":10,""status"":""RELEASING"",""format"":""TV"",""episodes"":12,""seasonYear"":2026,""title"":{""romaji"":""Sousou no Frieren"",""english"":""Frieren: Beyond Journey's End"",""native"":""x""},""coverImage"":{""large"":""http://img.example.test/c1.jpg""}}},
              {""media"":{""id"":2,""idMal"":20,""status"":""FINISHED"",""title"":{""romaji"":""Done"",""english"":""Done""}}}]},
            {""entries"":[
              {""media"":{""id"":1,""idMal"":10,""status"":""RELEASING"",""title"":{""romaji"":""Sousou no Frieren"",""english"":""Frieren: Beyond Journey's End""}}},
              {""media"":{""id"":3,""idMal"":null,""status"":""RELEASING"",""title"":{""romaji"":""Only Romaji"",""english"":null}}}]}]}}}";

        static JikanCandidate Show(int al, int mal, string romaji, string english) =>
            new JikanCandidate { AniListId = al, MalId = mal, Title = romaji, TitleEnglish = english, Year = 2026, Type = "TV", Episodes = 12 };

        static void Blend17Anime_()
        {
            // the Title language setting
            string f = Path.Combine(sandbox, "animetitle.ini");
            var a = new Settings();
            Eq("english", a.AnimeTitle, "Title language starts as English");
            a.Save(f);
            Ok(File.ReadAllText(f).Contains("animetitle=english"), "the setting is written");
            a.AnimeTitle = "romaji"; a.Save(f);
            Eq("romaji", Settings.Load(f).AnimeTitle, "Romaji is saved and read back");
            File.WriteAllText(f, "animetitle=klingon\r\n");
            Eq("english", Settings.Load(f).AnimeTitle, "an unknown value reads as English");

            // DisplayTitle: the chosen language, then the other, then native
            var both = Show(1, 10, "Sousou no Frieren", "Frieren: Beyond Journey's End");
            var romajiOnly = Show(2, 20, "Only Romaji", null);
            var nativeOnly = new JikanCandidate { TitleJapanese = "\u8449" };
            Eq("Frieren: Beyond Journey's End", AniSkipService.DisplayTitle(both, "english"), "English mode shows the English title");
            Eq("Sousou no Frieren", AniSkipService.DisplayTitle(both, "romaji"), "Romaji mode shows the romaji title");
            Eq("Only Romaji", AniSkipService.DisplayTitle(romajiOnly, "english"), "no English title falls back to romaji");
            Eq("\u8449", AniSkipService.DisplayTitle(nativeOnly, "romaji"), "no other title falls back to the native one");
            Eq("", AniSkipService.DisplayTitle(null, "english"), "no anime has no title");

            string saved = AniSkipService.TitleLanguage;
            try
            {
                AniSkipService.TitleLanguage = "english";
                Eq("Frieren: Beyond Journey's End", both.Name, "an anime's Name follows the setting (English)");
                var rpc = new DiscordRpc(connect: false);
                rpc.SetEnabled(true);
                rpc.Update(@"C:\a\[Grp] Sousou no Frieren - 03.mkv", null, true, false, 10, both);
                Eq("Frieren: Beyond Journey's End", rpc.WantedForTest?.Title, "Discord shows the English title");
                AniSkipService.TitleLanguage = "romaji";
                Eq("Sousou no Frieren", both.Name, "an anime's Name follows the setting (Romaji)");
                rpc.Update(@"C:\a\[Grp] Sousou no Frieren - 03.mkv", null, true, false, 10, both);
                Eq("Sousou no Frieren", rpc.WantedForTest?.Title, "Discord shows the romaji title");
                rpc.Update(@"C:\a\x.mkv", null, true, false, 10, romajiOnly);
                Eq("Only Romaji", rpc.WantedForTest?.Title, "Discord falls back when a title is missing");

                // finding the anime never depends on the language
                var cands = new List<JikanCandidate> { both, Show(9, 90, "Another Show", "Another Show") };
                AniSkipService.TitleLanguage = "english";
                int? en = AniSkipService.PickBest("Sousou no Frieren", null, null, cands)?.MalId;
                AniSkipService.TitleLanguage = "romaji";
                int? ro = AniSkipService.PickBest("Sousou no Frieren", null, null, cands)?.MalId;
                Ok(en == 10 && ro == 10, "matching gives the same anime in both modes");
            }
            finally { AniSkipService.TitleLanguage = saved; }

            // folder names
            Eq("Re Zero kara Hajimeru Isekai Seikatsu", SeasonFolders.CleanName("Re:Zero kara Hajimeru Isekai Seikatsu"), "a colon becomes a space");
            Eq("What Is", SeasonFolders.CleanName("What?/Is..."), "bad characters and trailing dots go");
            Eq("CON_", SeasonFolders.CleanName("CON"), "a reserved name gets an underscore");
            Eq("", SeasonFolders.CleanName(" : "), "nothing left");

            string lib = Path.Combine(sandbox, "sf-lib");
            var clash = Show(3, 30, "Other", "Frieren Beyond Journey's End");
            var made = SeasonFolders.Create(lib, new[] { both, romajiOnly, clash }, "english");
            Eq("Frieren Beyond Journey's End|Only Romaji|Frieren Beyond Journey's End (3)", string.Join("|", made.Select(m => Path.GetFileName(m.Folder))), "English names, romaji when there is none, an id for a clash");
            Ok(made.All(m => !m.Existed && Directory.Exists(m.Folder)), "every folder is made");
            var again = SeasonFolders.Create(lib, new[] { both, romajiOnly, clash }, "english");
            Ok(again.All(m => m.Existed), "a second run keeps what is there");
            Eq(3, Directory.GetDirectories(lib).Length, "and makes nothing new");

            // switching the language never makes a second folder for the same show
            string lib2 = Path.Combine(sandbox, "sf-lib2");
            var svc = new AniSkipService(null) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "sf-folders.ini")) };
            var m1 = SeasonFolders.Create(lib2, new[] { both }, "english", svc.Folders.All());
            Eq(1, SeasonFolders.Map(svc, m1), "the folder is mapped to its anime");
            var m2 = SeasonFolders.Create(lib2, new[] { both }, "romaji", svc.Folders.All());
            Ok(m2[0].Existed && m2[0].Folder == m1[0].Folder, "Romaji mode reuses the English folder through its saved mapping");
            Eq(1, Directory.GetDirectories(lib2).Length, "still one folder after switching language");
            Eq(0, SeasonFolders.Map(svc, m2), "mapping again changes nothing (picked by hand stays)");

            string lib3 = Path.Combine(sandbox, "sf-lib3");
            SeasonFolders.Create(lib3, new[] { both }, "english");
            var m3 = SeasonFolders.Create(lib3, new[] { both }, "romaji");
            Ok(m3[0].Existed && Directory.GetDirectories(lib3).Length == 1, "with no mapping the other language's folder name is reused");

            // a hand pick is never overwritten
            string pickedDir = Path.Combine(sandbox, "sf-picked");
            Directory.CreateDirectory(pickedDir);
            svc.Override(pickedDir, Show(77, 770, "By Hand", "By Hand"));
            int set = SeasonFolders.Map(svc, new[] { new MadeFolder { Show = both, Folder = pickedDir } });
            Eq(0, set, "a folder picked by hand is skipped");
            Eq(77, svc.Folders.Get(pickedDir).Anime.AniListId, "and keeps its anime");

            // AniList: the Watching list
            var list = AniSkipService.ParseAiringList(AiringJson);
            Eq("1|3", string.Join("|", list.Select(c => c.AniListId)), "only airing shows, each once");
            Eq(10, list[0].MalId, "ids and titles are read");
            var live = new AniSkipService(null) { PostOverride = (u, b, c) => AiringJson };
            Eq(2, live.AiringWatchingAsync("someone", CancellationToken.None).GetAwaiter().GetResult().Count, "AniList list through the service");
            var offline = new AniSkipService(null) { PostOverride = (u, b, c) => null };
            Eq(null, offline.AiringWatchingAsync("someone", CancellationToken.None).GetAwaiter().GetResult(), "AniList not answering is null, not an empty list");

            // MAL ids to AniList details, 50 at a time
            var bodies = new List<string>();
            var byMal = new AniSkipService(null)
            {
                PostOverride = (u, b, c) =>
                {
                    bodies.Add(b);
                    return "{\"data\":{\"Page\":{\"media\":[{\"id\":1,\"idMal\":10,\"title\":{\"romaji\":\"R\"}}]}}}";
                },
            };
            var got = byMal.ByMalIdsAsync(Enumerable.Range(1, 120), CancellationToken.None).GetAwaiter().GetResult();
            Eq(3, bodies.Count, "120 MAL ids go out in 3 requests");
            Ok(bodies[0].Contains("[1,2,3") && bodies[2].Contains("120]"), "in order, 50 at a time");
            Ok(got.ContainsKey(10) && got[10].AniListId == 1, "AniList's details come back by MAL id");

            // MAL: a public list with the Client ID, paging, airing only
            var calls = new List<string>();
            var malPublic = new MalTracker
            {
                ClientId = "cid-123",
                Http = (method, url, body, auth) =>
                {
                    calls.Add(url + " | " + auth);
                    if (url.Contains("offset=1000"))
                        return @"{""data"":[{""node"":{""id"":12,""title"":""Second"",""status"":""currently_airing""}}],""paging"":{}}";
                    return @"{""data"":[
                        {""node"":{""id"":10,""title"":""Sousou no Frieren"",""alternative_titles"":{""en"":""Frieren"",""ja"":""x""},""status"":""currently_airing"",""num_episodes"":12,""media_type"":""tv"",""start_season"":{""year"":2026},""main_picture"":{""large"":""http://img.example.test/m.jpg""}}},
                        {""node"":{""id"":11,""title"":""Old"",""status"":""finished_airing""}}],
                        ""paging"":{""next"":""https://api.myanimelist.net/v2/users/bob/animelist?offset=1000""}}";
                },
            };
            var mal1 = malPublic.WatchingAiringAsync("bob", CancellationToken.None).GetAwaiter().GetResult();
            Eq("10|12", string.Join("|", mal1.Select(c => c.MalId)), "MAL: airing shows only, across pages");
            Ok(calls[0].Contains("/users/bob/animelist") && calls[0].EndsWith("X-MAL-CLIENT-ID cid-123"), "a public list is asked for by name with the Client ID");
            Eq("Frieren", mal1[0].TitleEnglish, "MAL's English title is kept");
            Eq("TV", mal1[0].Type, "and its type");

            // MAL: signed in, it is your own list with the Bearer token
            string vaultFile = Path.Combine(sandbox, "sf-vault.dat");
            var vault = new TokenVault(vaultFile);
            vault.Set("mal", new TrackerToken { Access = "tok-abc", Refresh = "r", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 86400L * 20 });
            var calls2 = new List<string>();
            var malMe = new MalTracker { Vault = vault, Http = (m, u, b, au) => { calls2.Add(u + " | " + au); return @"{""data"":[],""paging"":{}}"; } };
            malMe.WatchingAiringAsync("ignored", CancellationToken.None).GetAwaiter().GetResult();
            Ok(calls2[0].Contains("/users/@me/animelist") && calls2[0].EndsWith("| tok-abc"), "signed in: @me with the Bearer token, no user name");
            bool threw = false;
            try { new MalTracker { Http = (m, u, b, au) => "{}" }.WatchingAiringAsync("bob", CancellationToken.None).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { threw = true; }
            Ok(threw, "no sign-in and no Client ID is a clear error, not a request");
        }

        static void Blend17AnimeWindow_()
        {
            string saved = AniSkipService.TitleLanguage;
            try
            {
                // Settings > Anime has the new rows
                var st = new Settings();
                int changes = 0;
                using (var sf = new SettingsForm(1f, st, () => false, on => { }, () => changes++))
                {
                    sf.Anime = new AniSkipService(null) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "sf-set-folders.ini")) };
                    sf.Press("nav:anime");
                    Ok(sf.Hits.ContainsKey("seasonfolders") && sf.Hits.ContainsKey("animetitle"), "the Anime page has Season folders and Title language");
                    SeasonFoldersForm shown = null;
                    sf.SeasonFoldersShownForTest = dlg => shown = dlg;
                    sf.Press("seasonfolders");
                    Ok(shown != null, "the Make season folders button opens the window");
                }
                var picks = new Settings();
                using (var sf = new SettingsForm(1f, picks, () => false, on => { }, () => changes++))
                {
                    sf.Anime = new AniSkipService(null);
                    sf.Press("nav:anime");
                    sf.TitlePage().First(i => i.Text == "Romaji").Click();
                    Ok(picks.AnimeTitle == "romaji" && AniSkipService.TitleLanguage == "romaji", "picking Romaji changes the setting and the shown titles");
                    sf.TitlePage().First(i => i.Text == "English").Click();
                    Ok(picks.AnimeTitle == "english" && AniSkipService.TitleLanguage == "english", "and English changes them back");
                }

                // the Season folders window
                string lib = Path.Combine(sandbox, "sf-form-lib");
                var stf = new Settings { MalClientId = "saved-cid" };
                var svc = new AniSkipService(null)
                {
                    Folders = new AnimeFolderStore(Path.Combine(sandbox, "sf-form-folders.ini")),
                    PostOverride = (u, b, c) => AiringJson,
                };
                using (var f = new SeasonFoldersForm(1f, stf, svc, null) { StartPosition = System.Windows.Forms.FormStartPosition.Manual })
                {
                    f.Show();
                    Pump(60);
                    Ok(f.UserShownForTest && !f.ClientIdShownForTest, "AniList asks for a user name only");
                    f.SiteForTest = 1;
                    Ok(f.ClientIdShownForTest && f.ClientIdForTest == "saved-cid", "MAL asks for the Client ID, filled from Settings");
                    f.SiteForTest = 0;
                    f.UserForTest = "someone";
                    f.LibraryForTest = lib;
                    f.GetListAsync().GetAwaiter().GetResult();
                    Pump(40);
                    Eq(2, f.ShowsForTest.Count, "Get my list shows the airing shows");
                    Ok(f.CreateEnabledForTest, "Create is on once something is ticked");
                    f.TickForTest(1, false);
                    f.Create();
                    Eq(1, Directory.GetDirectories(lib).Length, "only the ticked show gets a folder");
                    Eq("made", f.NoteForTest(0), "the row says it was made");
                    Ok(f.Changed, "the window reports a change");
                    Ok(svc.Folders.Get(Directory.GetDirectories(lib)[0])?.Anime?.AniListId == 1, "and Blend knows which anime it is");
                    f.Create();
                    Eq("already there", f.NoteForTest(0), "a second Create keeps the folder");
                    f.UserForTest = "";
                    f.SiteForTest = 0;
                }
            }
            finally { AniSkipService.TitleLanguage = saved; }
        }

        // ---------------------------------------------------------------- Sources: only synthetic example.test pages
        const string SelectorSourceJson = @"{
            ""id"": ""Example"", ""name"": ""Example"", ""lang"": ""EN"", ""baseUrl"": ""https://example.test/"",
            ""headers"": { ""Accept-Language"": ""en"", ""Host"": ""ignored.test"" },
            ""blockHosts"": [ ""ads.example.test"" ], ""serverSteps"": [ ""button.server"" ], ""sniff"": { ""urlPatterns"": [ "".m3u8"" ] },
            ""malId"": ""meta.mal@content"",
            ""search"": { ""url"": ""https://example.test/search?q={query}"", ""item"": ""div.card"", ""title"": ""h3"", ""titleEnglish"": ""h4"", ""poster"": ""img@src"", ""link"": ""a@href"", ""malId"": ""a@data-mal"" },
            ""episodes"": { ""selector"": ""li.ep"", ""number"": ""span.n"", ""title"": ""span.t"", ""link"": ""a@href"", ""nextPage"": ""a.next@href"" }
        }";

        const string JsonSourceJson = @"{
            ""id"": ""jsonsrc"", ""name"": ""Json Source"", ""lang"": ""ar"", ""baseUrl"": ""https://api.example.test"",
            ""search"": { ""url"": ""https://api.example.test/find?q={query}"", ""jsonPath"": ""data.results"", ""title"": ""name"", ""titleEnglish"": ""en"", ""poster"": ""img"", ""link"": ""url"", ""malId"": ""mal"" },
            ""episodes"": { ""jsonPath"": ""data.episodes"", ""number"": ""n"", ""title"": ""t"", ""link"": ""u"", ""nextPage"": ""data.next"" }
        }";

        static SourceDef ExampleSource(string id, string name, string lang)
        {
            var d = SourceStore.Parse(SelectorSourceJson, out string err);
            d.Id = id; d.Name = name; d.Lang = lang;
            return d;
        }

        // answers with what Blend's in-page script would have read off a page, and counts what was asked
        sealed class FakeFetcher : ISourceFetcher
        {
            public readonly List<string> Calls = new List<string>();
            public Func<string, PageRows> Rows = u => new PageRows();
            public Func<string, string> Text = u => "{}";
            public Func<string, SourceStream> Stream = u => new SourceStream { Url = "https://cdn.example.test/video.m3u8" };
            public bool Disposed;
            public Task<string> GetTextAsync(string url, SourceDef source, CancellationToken ct) { Calls.Add("text " + url); return Task.FromResult(Text(url)); }
            public Task<PageRows> ReadRowsAsync(string url, SourceDef source, string item, IDictionary<string, string> fields, IDictionary<string, string> pageFields, string next, IList<string> need, CancellationToken ct)
            { Calls.Add("rows " + url); return Task.FromResult(Rows(url)); }
            public Task<SourceStream> SniffAsync(string url, SourceDef source, IList<string> steps, IList<string> patterns, CancellationToken ct)
            { Calls.Add("sniff " + url + " steps=" + string.Join(",", steps) + " patterns=" + string.Join(",", patterns)); return Task.FromResult(Stream(url)); }
            public Task<IDictionary<string, string>> BrowserHeadersAsync(string url, CancellationToken ct) => Task.FromResult<IDictionary<string, string>>(new Dictionary<string, string>());
            public Func<string, List<string>> Svelte = u => new List<string>();
            public Task<List<string>> ReadSvelteAsync(string pageUrl, SourceDef source, string watchUrl, int minimum, CancellationToken ct) { Calls.Add("svelte " + watchUrl); return Task.FromResult(Svelte(watchUrl)); }
            public Func<string, ApiPages> Api = u => new ApiPages();
            public Task<ApiPages> ReadApiAsync(string pageUrl, SourceDef source, string apiUrl, IList<string> intercept, CancellationToken ct) { Calls.Add("api " + apiUrl); return Task.FromResult(Api(apiUrl)); }
            public void Dispose() => Disposed = true;
        }

        static Dictionary<string, string> Row(params string[] kv)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
            return d;
        }

        static void Blend17Sources_()
        {
            // schema
            var d = SourceStore.Parse(SelectorSourceJson, out string err);
            Ok(d != null, "a valid selector source loads (" + err + ")");
            Eq("example", d.Id, "the id is lower-cased");
            Eq("en", d.Lang, "so is the language");
            Eq("https://example.test", d.BaseUrl, "a trailing slash is dropped");
            Ok(d.Headers.ContainsKey("Accept-Language") && !d.Headers.ContainsKey("Host"), "headers are kept, except ones a page can't set");
            Eq(".m3u8", string.Join(",", d.SniffPatterns), "sniff patterns come from the file");
            Eq("ads.example.test", string.Join(",", d.BlockHosts), "blocked hosts come from the file");
            Eq("button.server", string.Join(",", d.ServerSteps), "server steps are read");
            Ok(SourceStore.Parse(JsonSourceJson, out _) is SourceDef j && j.Search.JsonPath == "data.results" && j.Lang == "ar", "a JSON source loads too");
            Eq(".m3u8,.mp4", string.Join(",", SourceStore.Parse(JsonSourceJson, out _).SniffPatterns), "default sniff patterns are m3u8 and mp4");

            foreach (var bad in new[]
            {
                ("{}", "id"), ("[]", "object"), (SelectorSourceJson.Replace("\"id\": \"Example\"", "\"id\": \"a b\""), "id"),
                (SelectorSourceJson.Replace("\"name\": \"Example\"", "\"name\": \"\""), "name"), (SelectorSourceJson.Replace("\"lang\": \"EN\"", "\"lang\": \"english\""), "lang"),
                (SelectorSourceJson.Replace("https://example.test/\"", "javascript:alert(1)\""), "baseUrl"),
                (SelectorSourceJson.Replace("search?q={query}", "search?q="), "{query}"),
                (SelectorSourceJson.Replace("\"item\": \"div.card\", ", "\"item\": \"div.card\", \"jsonPath\": \"x\", "), "exactly one"),
                (SelectorSourceJson.Replace("\"link\": \"a@href\", \"malId\": \"a@data-mal\"", "\"malId\": \"a@data-mal\""), "title"),
                (SelectorSourceJson.Replace("\"link\": \"a@href\", \"nextPage\"", "\"nextPage\""), "link"),
            })
            {
                var r = SourceStore.Parse(bad.Item1, out string why);
                Ok(r == null && why != null && why.IndexOf(bad.Item2, StringComparison.OrdinalIgnoreCase) >= 0, "a bad file is refused with a reason about " + bad.Item2 + " (" + why + ")");
            }

            // the folder: good files load, bad ones are skipped and named
            string dir = Path.Combine(sandbox, "sources-a");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "good.json"), SelectorSourceJson);
            File.WriteAllText(Path.Combine(dir, "json.json"), JsonSourceJson);
            File.WriteAllText(Path.Combine(dir, "broken.json"), "{ \"id\": ");
            File.WriteAllText(Path.Combine(dir, "zdupe.json"), SelectorSourceJson);      // sorts after good.json, so it is the repeat
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "not a source");
            var load = SourceStore.Load(dir);
            Eq("example,jsonsrc", string.Join(",", load.Sources.Select(s => s.Id)), "valid files load, in file name order");
            Eq(2, load.Errors.Count, "two files were skipped");
            Ok(load.Errors.Any(e => e.StartsWith("broken.json: ")) && load.Errors.Any(e => e.StartsWith("zdupe.json: ") && e.Contains("already")), "each skipped file is named with its reason");
            Eq(0, SourceStore.Load(Path.Combine(sandbox, "no-such-sources")).Sources.Count, "a missing folder has no sources");

            string into = Path.Combine(sandbox, "sources-b");
            string src = Path.Combine(sandbox, "to-import.json");
            File.WriteAllText(src, JsonSourceJson);
            Eq(null, SourceStore.Import(into, src), "a good file imports");
            Ok(File.Exists(Path.Combine(into, "jsonsrc.json")), "it is copied by its id");
            File.WriteAllText(src, "{\"id\":\"x\"}");
            Ok(SourceStore.Import(into, src) != null && Directory.GetFiles(into).Length == 1, "a bad file is refused and nothing is copied");

            // deleting a source removes its file, and only from inside the sources folder
            var loaded = SourceStore.Load(into).Sources.Single();
            string outside = Path.Combine(sandbox, "outside-sources.json");
            File.WriteAllText(outside, JsonSourceJson);
            Ok(SourceStore.Delete(into, new SourceDef { Id = "x", File = outside }) != null && File.Exists(outside), "a file outside the sources folder is never deleted");
            Eq(null, SourceStore.Delete(into, loaded), "a source's file is deleted");
            Ok(!File.Exists(Path.Combine(into, "jsonsrc.json")) && SourceStore.Load(into).Sources.Count == 0, "and the source is gone from the folder");
            File.WriteAllText(src, JsonSourceJson);
            Eq(null, SourceStore.Import(into, src, out string addedId), "importing says which source it added");
            Eq("jsonsrc", addedId, "by id");

            // a source whose file has another name is replaced in place: no second file, so Load doesn't keep the old one
            string renamed = Path.Combine(into, "my-own-name.json");
            File.Move(Path.Combine(into, "jsonsrc.json"), renamed);
            File.WriteAllText(src, JsonSourceJson.Replace("\"Json Source\"", "\"Json Source v2\""));
            Eq(null, SourceStore.Import(into, src), "a same-id file imports over a source kept under another name");
            var after = SourceStore.Load(into);
            Ok(after.Errors.Count == 0 && after.Sources.Count == 1 && after.Sources[0].Name == "Json Source v2" && Directory.GetFiles(into).Length == 1, "it replaced that file (new content, no duplicate)");
            Ok(Path.GetFileName(after.Sources[0].File) == "my-own-name.json", "in the file it was already in");

            // the empty-results line: a short, collapsed look at what the page said
            Eq("", SourceClient.PagePreview(null), "no text, no preview");
            Eq("", SourceClient.PagePreview(" \r\n\t "), "only blanks, no preview");
            Eq(" | page=Access denied Please try again", SourceClient.PagePreview("  Access\r\n denied\t\tPlease   try again \n"), "whitespace is collapsed");
            Eq(" | page=" + new string('a', 120), SourceClient.PagePreview(new string('a', 500)), "cut at 120 characters");

            // covers on the Sources grid: a passing failure is tried again, a refusal is not, and many load at once
            byte[] png;
            using (var bmp = new System.Drawing.Bitmap(4, 6))
            using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
            var covers = new System.Net.HttpListener();
            int coverPort = 19900 + new Random().Next(90);
            covers.Prefixes.Add("http://127.0.0.1:" + coverPort + "/");
            covers.Start();
            var coverHits = new Dictionary<string, int>();
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var c = await covers.GetContextAsync();
                        string p = c.Request.Url.AbsolutePath;
                        int n;
                        lock (coverHits) { coverHits.TryGetValue(p, out n); coverHits[p] = ++n; }
                        if (p == "/gone") c.Response.StatusCode = 404;
                        else if (p == "/down") c.Response.StatusCode = 503;
                        else if (p == "/flaky" && n == 1) c.Response.StatusCode = 503;
                        else c.Response.OutputStream.Write(png, 0, png.Length);
                        c.Response.Close();
                    }
                }
                catch { }
            });
            string coverBase = "http://127.0.0.1:" + coverPort;
            using (var one = SourcesPanel.FetchPosterWithRetryAsync(coverBase + "/ok", null).GetAwaiter().GetResult()) Ok(one != null && one.Width == 180, "a cover loads (shrunk to the card size)");
            using (var again = SourcesPanel.FetchPosterWithRetryAsync(coverBase + "/flaky", null).GetAwaiter().GetResult())
                Ok(again != null && coverHits["/flaky"] == 2, "a cover that fails once with 503 is tried again and loads");
            int passing = 0;
            Ok(SourcesPanel.FetchPosterWithRetryAsync(coverBase + "/gone", null, () => passing++).GetAwaiter().GetResult() == null && coverHits["/gone"] == 1 && passing == 0,
                "a 404 is not tried again, and is not asked for again later");
            Ok(SourcesPanel.FetchPosterWithRetryAsync(coverBase + "/down", null, () => passing++).GetAwaiter().GetResult() == null && coverHits["/down"] == 3 && passing == 1,
                "a cover that keeps failing for a passing reason is tried 3 times, then flagged to be asked for again later");
            var many = Enumerable.Range(0, 10).Select(i => SourcesPanel.FetchPosterWithRetryAsync(coverBase + "/ok?n=" + i, null)).ToArray();
            System.Threading.Tasks.Task.WaitAll(many);
            Ok(many.All(t => t.Result != null), "ten covers at once all load");
            foreach (var t in many) t.Result?.Dispose();
            covers.Close();

            // the page checks Blend waits out: the title words and the page elements
            foreach (var marker in new[] { "just a moment", "redirecting", "checking your browser", "#ddg-challenge", "#challenge-running", "#cf-wrapper" })
                Ok(WebViewSourceFetcher.ChallengeScript.Contains(marker), "the challenge check looks for " + marker);
            Ok(WebViewSourceFetcher.ChallengeScript.Contains("^\\s*(just a moment|redirecting|checking your browser)"), "a title is a check only when it starts with the words");

            // the template in docs\sources stays a valid source (found from the repo, skipped when run from elsewhere)
            string tpl = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\..\..\..\docs\sources\example-source.json"));
            if (File.Exists(tpl))
            {
                var t = SourceStore.Parse(File.ReadAllText(tpl), out string terr);
                Ok(t != null && t.Id == "example" && t.Search.Item != null && t.Episodes.Selector != null && t.ServerSteps.Count == 1 && t.Search.BrowseUrl != null, "the template source parses (" + terr + ")");
            }

            // settings: the language filter
            string f = Path.Combine(sandbox, "sourcelang.ini");
            var st = new Settings();
            Eq("all", st.SourceLang, "the language filter starts on All");
            st.SourceLang = "ar"; st.Save(f);
            Eq("ar", Settings.Load(f).SourceLang, "a language is saved and read back");
            File.WriteAllText(f, "sourcelang=Arabic!\r\n");
            Eq("all", Settings.Load(f).SourceLang, "a bad value reads as All");

            // helpers
            Eq("https://example.test/a/b?x=1", SourceClient.Absolute("https://example.test", "/a/b?x=1"), "a path joins the base address");
            Eq("https://example.test/s/1", SourceClient.Absolute("https://example.test", "s/1"), "so does a relative one");
            Eq("http://other.test/x", SourceClient.Absolute("https://example.test", "http://other.test/x"), "a full address stays");
            Eq(null, SourceClient.Absolute("https://example.test", "javascript:alert(1)"), "javascript: is never a link");
            Eq(null, SourceClient.Absolute("https://example.test", "data:text/html,hi"), "nor data:");
            Eq(null, SourceClient.Absolute("https://example.test", "  "), "nor nothing");
            var tree = MiniJson.Parse("{\"a\":{\"b\":[{\"c\":\"x\"},{\"c\":5}]}}");
            Eq("x", SourceClient.JsonPathGet(tree, "a.b.0.c"), "a JSON path walks objects and arrays");
            Eq(5d, SourceClient.JsonPathGet(tree, "a.b.1.c"), "numbers too");
            Eq(null, SourceClient.JsonPathGet(tree, "a.q.0"), "a missing step is null");
            Eq("%22%Origin: https://a.test", SourceClient.MpvHeaderList(new Dictionary<string, string> { ["Referer"] = "x", ["Origin"] = "https://a.test" }), "header list uses mpv's %len% form, and Referer goes by its own option");
            Eq("%16%Cookie: a=1, b=2", SourceClient.MpvHeaderList(new Dictionary<string, string> { ["Cookie"] = "a=1, b=2", ["User-Agent"] = "ua" }), "a value with a comma stays one item; User-Agent goes by its own option");

            // search, selector mode
            var fake = new FakeFetcher();
            fake.Rows = u => u.Contains("search") ? new PageRows
            {
                Rows =
                {
                    Row("title", "  Sousou   no Frieren ", "titleEnglish", "Frieren", "poster", "/p/1.jpg", "link", "/show/1", "malId", "MAL 52991"),
                    Row("title", "", "titleEnglish", "Only English", "link", "https://example.test/show/2"),
                    Row("title", "Bad Link", "link", "javascript:alert(1)"),
                    Row("title", "Same Again", "link", "/show/1"),
                    Row("title", "", "titleEnglish", "", "link", "/show/9"),
                },
            } : new PageRows();
            var client = new SourceClient(() => fake);
            var found = client.SearchAsync(d, "frieren & co", CancellationToken.None).GetAwaiter().GetResult();
            Eq("rows https://example.test/search?q=frieren%20%26%20co", fake.Calls[0], "the query is escaped into the search address");
            Eq(2, found.Count, "bad links, duplicates and untitled rows are dropped");
            Eq("Sousou no Frieren", found[0].Title, "the title is tidied");
            Eq("Frieren", found[0].TitleEnglish, "the English title is kept");
            Eq("https://example.test/p/1.jpg", found[0].Poster, "a poster path becomes an address");
            Eq(52991, found[0].MalId, "the MAL id comes out of text");
            Eq("Only English", found[1].Title, "a missing romaji title falls back to the English one");
            Eq("Sousou no Frieren", found[0].Name("romaji"), "the display name follows the language");
            Eq("Frieren", found[0].Name("english"), "in English too");
            Eq(0, client.SearchAsync(d, "   ", CancellationToken.None).GetAwaiter().GetResult().Count, "an empty search asks nothing");
            Eq(1, fake.Calls.Count, "and does not touch the browser");

            // search, JSON mode
            var jd = SourceStore.Parse(JsonSourceJson, out _);
            var fj = new FakeFetcher { Text = u => "{\"data\":{\"results\":[{\"name\":\"شون\",\"en\":\"Shown\",\"img\":\"/i.png\",\"url\":\"/s/7\",\"mal\":777},{\"name\":\"No Link\"}]}}" };
            var jfound = new SourceClient(() => fj).SearchAsync(jd, "x", CancellationToken.None).GetAwaiter().GetResult();
            Eq(1, jfound.Count, "JSON results without a link are dropped");
            Ok(jfound[0].Link == "https://api.example.test/s/7" && jfound[0].MalId == 777 && jfound[0].TitleEnglish == "Shown", "JSON fields are read, the MAL id passes through");
            Eq("text https://api.example.test/find?q=x", fj.Calls[0], "JSON search asks for the text");

            // episodes: pages, order, MAL id
            var show = new SourceAnime { Title = "Show", Link = "https://example.test/show/1" };
            var fe = new FakeFetcher();
            fe.Rows = u =>
            {
                if (u.EndsWith("/show/1")) return new PageRows { Rows = { Row("number", "Episode 3", "title", "Three", "link", "/watch/3"), Row("number", "Episode 2", "title", "", "link", "/watch/2") }, Next = "/show/1?page=2", Page = { ["malId"] = "4242" } };
                if (u.EndsWith("page=2")) return new PageRows { Rows = { Row("number", "1", "title", "One", "link", "/watch/1"), Row("number", "2", "link", "/watch/2") }, Next = "/show/1" };    // loops back
                return new PageRows();
            };
            var eps = new SourceClient(() => fe).EpisodesAsync(d, show, CancellationToken.None).GetAwaiter().GetResult();
            Eq("1,2,3", string.Join(",", eps.Select(e => e.Number)), "episodes follow the pages and come oldest first");
            Eq(3, eps.Count, "a repeated link is one episode");
            Eq("Episode 1 · One", eps[0].Label, "an episode label has its number and title");
            Eq(2, fe.Calls.Count, "a next page that loops back stops there");
            Eq(4242, show.MalId, "the show's MAL id is read off the page");

            var feJ = new FakeFetcher();
            feJ.Text = u => u.Contains("p2") ? "{\"data\":{\"episodes\":[{\"n\":2,\"t\":\"B\",\"u\":\"/w/2\"}]}}" : "{\"data\":{\"episodes\":[{\"n\":1,\"t\":\"A\",\"u\":\"/w/1\"}],\"next\":\"/e?p2\"}}";
            var jeps = new SourceClient(() => feJ).EpisodesAsync(jd, new SourceAnime { Link = "https://api.example.test/e" }, CancellationToken.None).GetAwaiter().GetResult();
            Eq("1:A,2:B", string.Join(",", jeps.Select(e => e.Number + ":" + e.Title)), "JSON episodes page through nextPage too");

            // resolving the stream
            var fr = new FakeFetcher { Stream = u => new SourceStream { Url = "https://cdn.example.test/v.m3u8", Headers = { ["Referer"] = "https://example.test/" } } };
            var stream = new SourceClient(() => fr).ResolveAsync(d, eps[0], CancellationToken.None).GetAwaiter().GetResult();
            Ok(fr.Calls[0].Contains("steps=button.server") && fr.Calls[0].Contains("patterns=.m3u8"), "the source's steps and patterns go to the browser");
            Ok(stream.Headers["Referer"] == "https://example.test/" && stream.Headers["Accept-Language"] == "en", "the source's own headers join what the page sent");
            bool threw = false;
            try { new SourceClient(() => new FakeFetcher { Stream = u => null }).ResolveAsync(d, eps[0], CancellationToken.None).GetAwaiter().GetResult(); }
            catch (SourceException) { threw = true; }
            Ok(threw, "no video on the page is a clear error");
            threw = false;
            try { new SourceClient(() => new FakeFetcher { Stream = u => new SourceStream { Url = "javascript:x" } }).ResolveAsync(d, eps[0], CancellationToken.None).GetAwaiter().GetResult(); }
            catch (SourceException) { threw = true; }
            Ok(threw, "an address that isn't http(s) is refused");

            // the Up next key of a show is stable
            Eq(show.Key, new SourceAnime { Link = show.Link }.Key, "a show's key is the same every time");
            Ok(show.Key != new SourceAnime { Link = "https://example.test/show/2" }.Key, "and differs between shows");
        }

        static void Blend17SourcesWindow_()
        {
            // the Sources tab in the stream window
            string saved = AniSkipService.TitleLanguage;
            var st = new Settings { Streaming = true };
            var fakeTab = new FakeFetcher();
            fakeTab.Rows = u => u.Contains("search")
                ? new PageRows { Rows = { Row("title", "Show A", "link", "/a"), Row("title", "Show B", "link", "/b") } }
                : new PageRows { Rows = { Row("number", "1", "link", "/w/1"), Row("number", "2", "link", "/w/2") } };
            SourcePlay played = null;
            using (var sf = new StreamForm(1f, st, new StreamHistory(Path.Combine(sandbox, "sources-history.json"))) { StartPosition = FormStartPosition.Manual, Location = new Point(30, 30) })
            {
                sf.SourceClientFactory = () => new SourceClient(() => fakeTab);
                sf.SourcePlaySelected += p => played = p;
                sf.Show();
                Pump(60);
                var panel = sf.SourcesForTest;
                string imported = Path.Combine(sandbox, "tab-import.json");
                File.WriteAllText(imported, SelectorSourceJson.Replace("\"id\": \"Example\"", "\"id\": \"tabimport\""));

                sf.SetTabForTest(StreamTab.Sources);
                Pump(60);
                Ok(panel.Visible && panel.Sources.Count == 0, "Sources shows its panel, empty");
                Ok(panel.Hits.ContainsKey("import") && panel.Hits.ContainsKey("folder"), "the empty state offers Import and Open folder");
                string opened = null;
                panel.OpenFolderOverride = p => opened = p;
                panel.ClickForTest(Center(panel.Hits["folder"]));
                Eq(Paths.Sources, opened, "Open sources folder opens the sources folder");
                Ok(Directory.Exists(Paths.Sources), "and makes it");

                File.WriteAllText(Path.Combine(sandbox, "bad-import.json"), "{\"id\":\"zzz\"}");
                panel.ImportPathOverride = () => Path.Combine(sandbox, "bad-import.json");
                panel.ClickForTest(Center(panel.Hits["import"]));
                Ok(panel.Sources.Count == 0 && panel.Status.Length > 0, "a bad file imports nothing and says why");
                panel.ImportPathOverride = () => imported;
                panel.ClickForTest(Center(panel.Hits["import"]));
                Pump(30);
                Eq("tabimport", string.Join(",", panel.Sources.Select(s => s.Id)), "a good file imports and the tab fills in");
                Ok(File.Exists(Path.Combine(Paths.Sources, "tabimport.json")), "it is kept in the sources folder");

                // adding several files with the + pill: the good ones are kept, the first is selected, the bad one is named
                var notes = new List<string>();
                panel.Notice = m => notes.Add(m);
                Ok(panel.Hits.ContainsKey("add") && panel.Hits["add"].Left > panel.Hits["src:tabimport"].Right, "a + pill ends the row");
                string addA = Path.Combine(sandbox, "add-a.json"), addB = Path.Combine(sandbox, "add-b.json"), addBad = Path.Combine(sandbox, "add-bad.json");
                File.WriteAllText(addA, SelectorSourceJson.Replace("\"id\": \"Example\"", "\"id\": \"adda\""));
                File.WriteAllText(addB, SelectorSourceJson.Replace("\"id\": \"Example\"", "\"id\": \"addb\""));
                File.WriteAllText(addBad, "{\"id\":\"addbad\",\"name\":\"Bad\"}");
                panel.ImportPathsOverride = () => new[] { addBad, addA, addB };
                panel.ClickForTest(Center(panel.Hits["add"]));
                Pump(30);
                panel.ImportPathsOverride = null;
                Eq("adda,addb,tabimport", string.Join(",", panel.Sources.Select(x => x.Id).OrderBy(x => x, StringComparer.Ordinal)), "both good files are added without a restart");
                Eq("adda", panel.SelectedId, "the first one added is selected");
                Ok(panel.Hits.ContainsKey("src:adda") && panel.Hits.ContainsKey("src:addb"), "and each has its pill at once");
                Ok(!File.Exists(Path.Combine(Paths.Sources, "addbad.json")) && notes.Any(n => n.Contains("add-bad.json")), "the bad file is not copied, and is named");

                // the x on a pill deletes its source after asking; so does right-click > Delete source
                var asked = new List<string>();
                var answer = DialogResult.Cancel;
                BlendDialog.TestHandler = (text, title, buttons) => { asked.Add(text); return answer; };
                try
                {
                    Ok(panel.Hits["del:adda"].Width > 0 && panel.Hits["src:adda"].Contains(panel.Hits["del:adda"]), "each pill has its x inside it");
                    panel.ClickForTest(Center(panel.Hits["del:adda"]));
                    Ok(asked.Count == 1 && asked[0].Contains("adda.json"), "it asks first, naming the file");
                    Ok(File.Exists(Path.Combine(Paths.Sources, "adda.json")) && panel.Hits.ContainsKey("src:adda"), "Cancel keeps it");
                    answer = DialogResult.OK;
                    panel.ClickForTest(Center(panel.Hits["del:adda"]));
                    Pump(30);
                    Ok(!File.Exists(Path.Combine(Paths.Sources, "adda.json")) && !panel.Hits.ContainsKey("src:adda"), "OK deletes the file and the pill goes at once");
                    Eq("addb", panel.SelectedId, "the selection moves to a source that is left");
                    var menu = panel.SourceMenuForTest("addb");
                    Eq("Delete source", menu[0].Text, "right-click offers Delete source");
                    menu[0].Click();
                    Pump(60);
                    Ok(!File.Exists(Path.Combine(Paths.Sources, "addb.json")) && panel.Sources.Count == 1, "and it deletes the same way");
                }
                finally { BlendDialog.TestHandler = null; }

                // a file that can't load is toasted once, not again on every reload
                string brokenSrc = Path.Combine(Paths.Sources, "broken-src.json");
                File.WriteAllText(brokenSrc, "{}");
                notes.Clear();
                panel.Reload(); panel.Reload();
                Eq(1, notes.Count(n => n.Contains("broken-src.json")), "a skipped file is named once across reloads");
                File.Delete(brokenSrc);
                panel.Reload();
                Pump(30);

                // the pill row: names only (no language filter), an x on each, and a + at the end
                panel.SetSources(new[] { ExampleSource("a1", "Alpha", "en"), ExampleSource("b1", "Beta", "ar"), ExampleSource("g1", "Gamma", "en") });
                Pump(30);
                var h = panel.Hits;
                Ok(!h.Keys.Any(k => k.StartsWith("lang:")), "there is no language filter");
                Ok(h.ContainsKey("src:a1") && h.ContainsKey("src:b1") && h.ContainsKey("src:g1"), "every source has a pill, whatever its language");
                Ok(h.ContainsKey("del:b1") && h["add"].Left > h["src:g1"].Right, "an x on each, the + after the last");
                panel.ClickForTest(Center(panel.Hits["src:g1"]));
                Eq("g1", panel.SelectedId, "a pill selects its source");

                // the search text keeps the tails of g, j, p, q and y (the box used to be exactly one line tall and cut them off)
                var typed = (TextBox)typeof(SourcesPanel).GetField("searchBox", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(panel);
                panel.SetSearchTextForTest("gjpqy");
                Pump(40);
                Ok(typed.Height > typed.PreferredHeight, "the search box has room under its line");
                int lowestInk = -1;
                using (var shot = new Bitmap(panel.Width, 80))
                {
                    panel.DrawToBitmap(shot, new Rectangle(0, 0, panel.Width, 80));
                    for (int y = typed.Top; y < typed.Bottom + 6 && y < shot.Height; y++)
                        for (int x = typed.Left; x < typed.Left + 60; x++)
                        {
                            var px = shot.GetPixel(x, y);
                            if (px.R > 150 && px.G > 150 && px.B > 150 && y > lowestInk) lowestInk = y;
                        }
                }
                Ok(lowestInk > 0 && lowestInk <= typed.Bottom - 2, "the tails of g, j, p, q and y end above the bottom of the box (ink to row " + lowestInk + ", box ends at " + (typed.Bottom - 1) + ")");
                panel.SetSearchTextForTest("");
                Pump(30);

                // search, open a show, play an episode
                panel.SearchAsync("show").GetAwaiter().GetResult();
                Pump(30);
                Eq("Show A,Show B", string.Join(",", panel.Results.Select(r => r.Title)), "search fills the grid");
                panel.ClickForTest(Center(panel.Hits["card:1"]));
                for (int i = 0; i < 40 && !panel.OnEpisodes; i++) Pump(25);
                Ok(panel.OnEpisodes && panel.Episodes.Count == 2, "a card opens the show's episodes");
                Ok(panel.HandleEscape() && !panel.OnEpisodes, "Esc goes back to the results");
                panel.ClickForTest(Center(panel.Hits["card:0"]));
                for (int i = 0; i < 40 && !panel.OnEpisodes; i++) Pump(25);
                panel.ClickForTest(Center(panel.Hits["ep:1"]));
                Ok(played != null && played.Index == 1 && played.Anime.Title == "Show A" && played.Def.Id == "g1" && played.Episodes.Count == 2, "an episode hands the show, its list and the pick to the player");
            }
            AniSkipService.TitleLanguage = saved;

            // playing it
            var stP = new Settings { Streaming = true };
            var fp = new FakePlayer();
            var fetch = new FakeFetcher();
            fetch.Stream = u => new SourceStream { Url = "https://cdn.example.test/" + u.Substring(u.LastIndexOf('/') + 1) + ".m3u8", Headers = { ["Referer"] = "https://example.test/", ["Origin"] = "https://example.test", ["User-Agent"] = "TestAgent/1", ["Cookie"] = "a=1, b=2" } };
            var def = ExampleSource("example", "Example", "en");
            var anime = new SourceAnime { Title = "Sousou no Frieren", TitleEnglish = "Frieren", Link = "https://example.test/show/1", MalId = 52991 };
            var epList = Enumerable.Range(1, 3).Select(n => new SourceEpisode { Number = n, Link = "https://example.test/watch/" + n }).ToList();
            int searches = 0;
            using (var f = new MainForm(stP, null) { PlayerFactory = _ => fp, SourceFetcherFactory = () => fetch })
            {
                f.AniSkipForTest.PostOverride = (u, b, c) => { searches++; return "{\"data\":{\"Page\":{\"media\":[{\"id\":9,\"idMal\":52991,\"title\":{\"romaji\":\"Sousou no Frieren\",\"english\":\"Frieren\"}}]}}}"; };
                f.Show();
                Pump(60);
                fp.State.Duration = 1440;
                f.PlaySourceAsync(new SourcePlay { Def = def, Anime = anime, Episodes = epList, Index = 1 }).GetAwaiter().GetResult();
                Pump(60);
                Eq(3, f.QueueForTest.Items.Count, "every episode of the show is a row in Up next");
                Ok(f.QueueForTest.Items.All(i => i.Path.StartsWith("source://example/" + anime.Key + "/")), "rows are listed by source, show and episode");
                Eq(1, fetch.Calls.Count(c => c.StartsWith("sniff ")), "only the episode played is looked up");
                Eq("https://cdn.example.test/2.m3u8", fp.State.Path, "the player gets the video address, not a row address");
                Ok(f.QueueForTest.Items[1].IsCurrent, "the picked episode is the current row");
                Eq("Frieren - 02", f.CurrentDisplayName, "the title is '<title> - <episode>', never the video address");
                Eq(string.Join("\n", SourceClient.MpvHeaderLines(new Dictionary<string, string> { ["Origin"] = "https://example.test", ["Cookie"] = "a=1, b=2", ["Accept-Language"] = "en" })), fp.Get("http-header-fields"), "mpv gets the page's headers and cookies, one list entry each");
                Eq("https://example.test/", fp.Get("referrer"), "and its referrer");
                Eq("TestAgent/1", fp.Get("user-agent"), "and its user agent");
                Eq(52991, f.AniSkipForTest.StreamMalHint, "the source's MAL id is handed to the anime lookup");
                var id = f.AniSkipForTest.ResolveAsync(f.CurrentDisplayName, CancellationToken.None).GetAwaiter().GetResult();
                Ok(id.Match != null && id.Match.MalId == 52991 && id.Parsed.Episode == 2, "the lookup uses it, and reads the episode from the display name");

                // another row: its link is fetched when it is played
                Ok(f.OpenFromQueue(SourceRowKey(def, anime, 2)), "a row can be played from Up next");
                Pump(60);
                Eq(2, fetch.Calls.Count(c => c.StartsWith("sniff ")), "its link is fetched now");
                Eq("https://cdn.example.test/3.m3u8", fp.State.Path, "and played");
                Eq(3, f.QueueForTest.Items.Count, "the rows stay");
                Ok(f.QueueForTest.Items[2].IsCurrent, "the new row is current");

                // the end of an episode goes on to the next row
                f.OpenFromQueue(SourceRowKey(def, anime, 0)); Pump(60);
                fp.State.Position = 1440; fp.State.Eof = true;
                fp.Raise(); Pump(80);
                Eq("https://cdn.example.test/2.m3u8", fp.State.Path, "end of an episode plays the next one");
                Ok(!fp.Log.Any(l => l.StartsWith("load source:")), "a row address never reaches the player");

                // leaving the stream clears the headers
                string local = Path.Combine(sandbox, "local-after-source.mkv");
                File.WriteAllBytes(local, new byte[16]);
                fp.State.Eof = false;
                f.Open(local); Pump(60);
                Eq("", fp.Get("http-header-fields"), "a local video does not inherit the headers");
                Eq("", fp.Get("referrer"), "nor the referrer");
                Eq("", fp.Get("user-agent"), "nor the user agent");
                Ok(!f.SourceHeadersSetForTest && f.AniSkipForTest.StreamMalHint == 0, "and the show's MAL id is forgotten");
            }
            Ok(fetch.Disposed, "closing the player closes the browser");

            // a row with no show behind it
            var fpO = new FakePlayer();
            using (var f = new MainForm(new Settings { Streaming = true }, null) { PlayerFactory = _ => fpO, SourceFetcherFactory = () => new FakeFetcher() })
            {
                f.Show();
                Pump(60);
                f.QueueForTest.SyncStream("source://gone/abc/0", new[] { ("source://gone/abc/0", "Orphan - 01", 1, (string)null), ("source://gone/abc/1", "Orphan - 02", 2, (string)null) });
                Ok(f.OpenFromQueue("source://gone/abc/0"), "an orphan source row does not crash");
                Pump(40);
                Ok(!fpO.Log.Any(l => l.StartsWith("load ")), "and is not passed to mpv");
                Eq("Open the show again from Sources to continue", f.NoteToastForTest.Message, "it says to open the show again");
                Eq(1, f.QueueForTest.Items.Count, "the dead row is removed");
                f.Open("source://gone/abc/1"); Pump(40);
                Ok(!fpO.Log.Any(l => l.StartsWith("load ")), "opening a source address directly never reaches mpv");
            }

            // a page with no video: a message, no crash, nothing loaded
            var fpN = new FakePlayer();
            using (var f = new MainForm(new Settings { Streaming = true }, null) { PlayerFactory = _ => fpN, SourceFetcherFactory = () => new FakeFetcher { Stream = u => null } })
            {
                f.Show();
                Pump(60);
                f.PlaySourceAsync(new SourcePlay { Def = def, Anime = anime, Episodes = epList, Index = 0 }).GetAwaiter().GetResult();
                Pump(40);
                Ok(!fpN.Log.Any(l => l.StartsWith("load ")), "a page with no video loads nothing");
                Eq("No video came up on that page.", f.NoteToastForTest.Message, "and says so");
            }
        }

        // the Sources tab matches My List: search first, the same pills and grid, progress from the user's list, a default grid, a reason for "No results"
        static void Blend17SourcesLook_()
        {
            // browseUrl in the schema
            string withBrowse = SelectorSourceJson.Replace("\"item\": \"div.card\",", "\"browseUrl\": \"https://example.test/popular\", \"item\": \"div.card\",");
            var d = SourceStore.Parse(withBrowse, out string err);
            Ok(d != null && d.Search.BrowseUrl == "https://example.test/popular", "search.browseUrl is read (" + err + ")");
            Eq(null, SourceStore.Parse(SelectorSourceJson, out _).Search.BrowseUrl, "it is optional");
            Ok(SourceStore.Parse(SelectorSourceJson.Replace("\"item\": \"div.card\",", "\"browseUrl\": \"javascript:x\", \"item\": \"div.card\","), out string why) == null && why.Contains("browseUrl"), "a browseUrl that is not http(s) is refused");

            // BrowseAsync reads the browse page with the search selectors; a source with none gets nothing
            var calls = new List<string>();
            var fake = new FakeFetcher();
            fake.Rows = u => { calls.Add(u); return u.Contains("popular") ? new PageRows { Rows = { Row("title", "Popular One", "link", "/p/1"), Row("title", "Popular Two", "link", "/p/2", "malId", "55") } } : new PageRows { Rows = { Row("title", "Found", "link", "/f/1") } }; };
            var client = new SourceClient(() => fake);
            var browsed = client.BrowseAsync(d, CancellationToken.None).GetAwaiter().GetResult();
            Eq("Popular One,Popular Two", string.Join(",", browsed.Select(a => a.Title)), "the browse page's cards come back");
            Eq("rows https://example.test/popular".Substring(5), calls[0], "from the browse address");
            Eq(0, client.BrowseAsync(SourceStore.Parse(SelectorSourceJson, out _), CancellationToken.None).GetAwaiter().GetResult().Count, "a source without browseUrl has no default grid");

            // why a search was empty
            var empty = new FakeFetcher { Rows = u => new PageRows { Diagnostic = "url=https://example.test/final | title=Nothing | matches=0" } };
            var c2 = new SourceClient(() => empty);
            Eq(0, c2.SearchAsync(d, "x", CancellationToken.None).GetAwaiter().GetResult().Count, "no cards");
            Eq("url=https://example.test/final | title=Nothing | matches=0", c2.LastDiagnostic, "the final address, the title and the match count are kept");
            c2 = new SourceClient(() => new FakeFetcher { Rows = u => new PageRows { Rows = { Row("title", "A", "link", "/a") }, Diagnostic = "x" } });
            c2.SearchAsync(d, "x", CancellationToken.None).GetAwaiter().GetResult();
            Eq(null, c2.LastDiagnostic, "nothing is said when there are results");
            var jd = SourceStore.Parse(JsonSourceJson, out _);
            var cj = new SourceClient(() => new FakeFetcher { Text = u => "{\"data\":{\"other\":[]}}" });
            cj.SearchAsync(jd, "x", CancellationToken.None).GetAwaiter().GetResult();
            Ok(cj.LastDiagnostic.Contains("matches=0") && cj.LastDiagnostic.Contains("data.results"), "a JSON source says which path found nothing");
            cj = new SourceClient(() => new FakeFetcher { Text = u => "<html>not json" });
            cj.SearchAsync(jd, "x", CancellationToken.None).GetAwaiter().GetResult();
            Ok(cj.LastDiagnostic.Contains("not JSON"), "and when the answer is not JSON");
        }

        static void Blend17SourcesLookWindow_()
        {
            var st = new Settings { Streaming = true };
            string withBrowse = SelectorSourceJson.Replace("\"item\": \"div.card\",", "\"browseUrl\": \"https://example.test/popular\", \"item\": \"div.card\",");
            var browsy = SourceStore.Parse(withBrowse, out _); browsy.Id = "browsy"; browsy.Name = "Browsy"; browsy.Lang = "en";
            var plain = ExampleSource("plain", "Plain", "ar");
            var calls = new List<string>();
            var fake = new FakeFetcher();
            fake.Rows = u =>
            {
                calls.Add(u);
                if (u.Contains("popular")) return new PageRows { Rows = { Row("title", "Frieren", "link", "/p/1", "malId", "52991"), Row("title", "Other Show", "link", "/p/2"), Row("title", "Third", "link", "/p/3"), Row("title", "Fourth", "link", "/p/4"), Row("title", "Fifth", "link", "/p/5") } };
                if (u.Contains("search")) return new PageRows { Rows = { Row("title", "Searched", "link", "/s/1") } };
                return new PageRows { Diagnostic = "url=" + u + " | title=Empty | matches=0" };
            };
            var myList = new List<TrackerListEntry>
            {
                new TrackerListEntry { MalId = 52991, TitleRomaji = "Sousou no Frieren", WatchedEpisodes = 12, TotalEpisodes = 28 },
                new TrackerListEntry { TitleRomaji = "Other  Show!", TitleEnglish = "Different", WatchedEpisodes = 3, TotalEpisodes = 0 },
            };
            using (var sf = new StreamForm(1f, st, new StreamHistory(Path.Combine(sandbox, "look-history.json"))) { StartPosition = FormStartPosition.Manual, Location = new Point(30, 30) })
            {
                sf.SourceClientFactory = () => new SourceClient(() => fake);
                var panel = sf.SourcesForTest;
                panel.MyList = () => myList;
                panel.SetSources(new[] { browsy, plain, ExampleSource("third", "Third Source", "en") });
                sf.Show();
                Pump(60);
                sf.SetTabForTest(StreamTab.Sources);
                for (int i = 0; i < 40 && panel.Results.Count == 0; i++) Pump(25);

                // layout: the search bar first, the pills under it, the language switcher on the pills' row, then the grid
                var h = panel.Hits;
                Eq(0, panel.SearchRect.Y, "the search bar is at the top, where My List's is");
                Eq(36, panel.SearchRect.Height, "36 high like My List's");
                Ok(h["src:browsy"].Top >= panel.SearchRect.Bottom + 9, "the source pills are under the search bar");
                Eq(h["src:browsy"].Top, h["add"].Top, "the + pill is on the pills' row");
                Ok(h["add"].Left > h["src:third"].Right && !h.ContainsKey("lang:all"), "after the last pill, with no language switcher");
                Ok(h["grid"].Top > h["src:browsy"].Bottom, "the grid is under the pills");

                // the same grid and card as My List
                var g = panel.GridForTest;
                var mine = StreamUi.MeasureGrid(h["grid"].Width, 1f, StreamUi.TitleLineHeight(Theme.UiSemi(9.75f, 1f), 1f));
                Ok(g.Cols == mine.Cols && g.CardW == mine.CardW && g.CardH == mine.CardH && g.ImgH == mine.ImgH && g.Gap == mine.Gap, "the grid is measured by the code My List uses");
                Eq(4, g.Cols, "four columns at the default window width");

                // the default grid, with nothing typed
                Eq("Frieren,Other Show,Third,Fourth,Fifth", string.Join(",", panel.Results.Select(r => r.Title)), "an empty search box shows the source's browse grid");
                Eq(1, calls.Count(c => c.Contains("popular")), "loaded once");
                panel.SetSearchTextForTest("something");
                panel.SearchAsync("something").GetAwaiter().GetResult();
                Eq("Searched", string.Join(",", panel.Results.Select(r => r.Title)), "a search replaces it");
                panel.SetSearchTextForTest("");
                for (int i = 0; i < 40 && panel.Results.Count != 5; i++) Pump(25);
                Eq(5, panel.Results.Count, "clearing the box brings the grid back");
                Eq(1, calls.Count(c => c.Contains("popular")), "from memory, not another page load");
                panel.ClickForTest(Center(panel.Hits["src:plain"]));
                Pump(60);
                Eq(0, panel.Results.Count, "a source with no browse page shows no grid");
                panel.ClickForTest(Center(panel.Hits["src:browsy"]));
                for (int i = 0; i < 40 && panel.Results.Count == 0; i++) Pump(25);
                Eq(5, panel.Results.Count, "and the first one's grid is still there");

                // progress from the user's My List
                var frieren = panel.Results[0];
                Eq(52991, frieren.MalId, "the card's MAL id");
                Ok(panel.MatchMyList(frieren) == myList[0], "a show on My List is found by MAL id");
                Ok(panel.MatchMyList(panel.Results[1]) == myList[1], "or by the same name (case, spaces and punctuation ignored)");
                Eq(null, panel.MatchMyList(panel.Results[2]), "a show that is not on it has no progress");
                Eq("12 / 28", panel.MatchMyList(frieren).ProgressLabel, "the pill reads watched / total");
                Eq("3 / ?", panel.MatchMyList(panel.Results[1]).ProgressLabel, "with ? when the total is unknown");
                using (var withList = new Bitmap(panel.Width, panel.Height))
                using (var without = new Bitmap(panel.Width, panel.Height))
                {
                    panel.HoverForTest(null);
                    panel.DrawToBitmap(withList, new Rectangle(0, 0, panel.Width, panel.Height));
                    panel.MyList = () => new List<TrackerListEntry>();
                    panel.DrawToBitmap(without, new Rectangle(0, 0, panel.Width, panel.Height));
                    var pill = new Rectangle(h["card:0"].Right - 70, h["card:0"].Top + 10, 64, 20);
                    bool differs = false;
                    for (int x = pill.Left; x < pill.Right && !differs; x++)
                        for (int y = pill.Top; y < pill.Bottom && !differs; y++)
                            if (withList.GetPixel(x, y) != without.GetPixel(x, y)) differs = true;
                    Ok(differs, "a card on My List draws its progress pill in the top-right corner, and one that is not does not");
                }

                // "No results", and why
                calls.Clear();
                panel.SetSearchTextForTest("zzz");
                panel.SearchAsync("zzz").GetAwaiter().GetResult();
                Pump(40);
                Eq("Searched", string.Join(",", panel.Results.Select(r => r.Title)), "a normal search");
                fake.Rows = u => new PageRows { Diagnostic = "url=" + u + " | title=Nothing here | matches=0 | error=selector: bad" };
                panel.SearchAsync("nothing").GetAwaiter().GetResult();
                Pump(40);
                Eq("No results", panel.Status, "an empty search says so");
                Ok(panel.Diagnostic.Contains("title=Nothing here") && panel.Diagnostic.Contains("matches=0") && panel.Diagnostic.Contains("error=selector: bad") && panel.Diagnostic.Contains("example.test"), "and why: the final address, the title, the match count and the error");
            }
        }

        static string SourceRowKey(SourceDef d, SourceAnime a, int i) => "source://" + d.Id + "/" + a.Key + "/" + i;
        static Point Center(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        static void Blend17Mouse_()
        {
            Ok(ShortcutMap.TryParse("Mouse4", out var k4) && k4 == Keys.XButton1, "Mouse4 reads as the first side button");
            Ok(ShortcutMap.TryParse("Mouse 5", out var k5) && k5 == Keys.XButton2, "Mouse 5 (as shown) reads too");
            Ok(ShortcutMap.TryParse("Shift+Mouse5", out var ks) && ks == (Keys.Shift | Keys.XButton2), "a side button takes a modifier");
            Eq("Shift+Mouse5", ShortcutMap.Name(Keys.Shift | Keys.XButton2), "stored name round-trips");
            Eq("Mouse 4", ShortcutMap.Show(Keys.XButton1), "shown as Mouse 4");
            Eq("Ctrl+Mouse 5", ShortcutMap.Show(Keys.Control | Keys.XButton2), "with Ctrl");
            Eq(Keys.XButton1, ShortcutMap.FromMouse(MouseButtons.XButton1), "FromMouse maps button 4");
            Eq(Keys.XButton2, ShortcutMap.FromMouse(MouseButtons.XButton2), "and button 5");
            Eq(Keys.None, ShortcutMap.FromMouse(MouseButtons.Left), "other buttons are not shortcuts");
            Ok(ShortcutMap.CanBind(Keys.XButton1), "a side button can be bound");

            var map = new ShortcutMap();
            Ok(map.Find(Keys.XButton1) == null && map.Find(Keys.XButton2) == null, "side buttons are unbound by default");
            Ok(map.IsUnassigned("nextvideo") && map.IsUnassigned("prevvideo"), "Next and Previous video start unassigned");
            Eq("Next video / episode", ShortcutMap.LabelFor("nextvideo", 5, 30), "Next is labelled video / episode");
            map.Assign("nextvideo", Keys.XButton2);
            Eq("nextvideo", map.Find(Keys.XButton2), "a bound side button finds its action");
            var again = new ShortcutMap();
            again.Load("nextvideo", map.Stored("nextvideo"));
            Eq("Mouse 5", again.Text("nextvideo"), "and survives a save and load");
        }

        static void Blend17MouseWindow_()
        {
            string dir = Path.Combine(sandbox, "mouse");
            Directory.CreateDirectory(dir);
            string e1 = Path.Combine(dir, "Show - 01.mkv"), e2 = Path.Combine(dir, "Show - 02.mkv"), e3 = Path.Combine(dir, "Show - 03.mkv");
            foreach (var p in new[] { e1, e2, e3 }) File.WriteAllBytes(p, new byte[16]);
            var st = new Settings();
            var fp = new FakePlayer();
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp })
            {
                f.Show();
                Pump(60);
                fp.State.Duration = 1440;
                f.Open(e1); Pump(60);
                const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
                // the click lands on the player window; the bar's own window only belongs to it once it has been shown
                IntPtr target = f.Handle;
                Action<int, int> post = (msg, which) => { Native.PostMessage(target, msg, (IntPtr)(which << 16), IntPtr.Zero); Pump(40); };

                post(WM_XBUTTONDOWN, 2); post(WM_XBUTTONUP, 2);
                Eq(e1, fp.State.Path, "unbound: Mouse 5 over the player does nothing");

                st.Shortcuts.Assign("nextvideo", Keys.XButton2);
                st.Shortcuts.Assign("prevvideo", Keys.XButton1);
                f.ModalForTest = true;
                post(WM_XBUTTONDOWN, 2); post(WM_XBUTTONUP, 2);
                Eq(e1, fp.State.Path, "while a dialog such as Settings is open the buttons do nothing");
                f.ModalForTest = false;

                post(WM_XBUTTONDOWN, 2); post(WM_XBUTTONUP, 2);
                Eq(e2, fp.State.Path, "Mouse 5 over the player plays the next video");
                post(WM_XBUTTONDOWN, 2); post(WM_XBUTTONUP, 2);
                Eq(e3, fp.State.Path, "again: the one after");
                post(WM_XBUTTONDOWN, 1); post(WM_XBUTTONUP, 1);
                Eq(e2, fp.State.Path, "Mouse 4 plays the previous video");

                // unbound again: the old hold-for-2x still works
                st.Shortcuts.Clear("nextvideo");
                f.VideoDownForTest(MouseButtons.XButton2, 1);
                Eq("2", fp.Get("speed"), "an unbound side button still holds 2x");
                f.VideoUpForTest(MouseButtons.XButton2);
                Eq("1", fp.Get("speed"), "and lets go at 1x");
            }

            // after the window is gone its filter is gone too: a stray click does nothing and nothing throws
            Native.PostMessage(IntPtr.Zero, 0x020B, (IntPtr)(2 << 16), IntPtr.Zero);
            Pump(20);

            // picking a shortcut in Settings: a side button is a key
            var stS = new Settings();
            using (var sf = new SettingsForm(1f, stS, () => false, on => { }, () => { }))
            {
                sf.Press("nav:shortcuts");
                sf.Press("key:nextvideo");
                sf.MouseDownForTest(MouseButtons.XButton2);
                Eq("Mouse 5", stS.Shortcuts.Text("nextvideo"), "pressing Mouse 5 while Settings listens binds it");
                Eq("Mouse 5", Settings.Load().Shortcuts.Text("nextvideo"), "and it is saved");
            }
        }

        static void Blend17Season_()
        {
            string show = MakeSeasonTree("season-a");
            Eq(Path.Combine(show, "PART2", "E13.mkv"), FolderList.NextSeasonFirst(show), "the next season is the one subfolder with videos in it");
            Eq(Path.Combine(show, "PART2", "S3", "E01.mkv"), FolderList.NextSeasonFirst(Path.Combine(show, "PART2")), "a season finds the one after it");
            Eq(null, FolderList.NextSeasonFirst(Path.Combine(show, "Subs")), "a folder with no subfolders has no next season");

            var q = new UpNextQueue { NextSeasonLookup = FolderList.NextSeasonFirst };
            q.Sync(Path.Combine(show, "E01.mkv"));
            q.NextSeasonTask.Wait(); Pump(30);
            Eq(@"Show\E01.mkv,Show\E02.mkv,PART2\E13.mkv", Names(q), "Up next ends with the next season's first episode");
            Ok(q.Items.Last().IsNextSeason && !q.Items[0].IsNextSeason, "only the last row is the next-season row");

            q.SetShuffle(true);
            Ok(q.Items.Last().IsNextSeason, "shuffle keeps the next-season row last");
            q.SetShuffle(false);
            q.SetOrder(QueueOrder.NameDesc);
            Ok(q.Items.Last().IsNextSeason && Path.GetFileName(q.Items[0].Path) == "E02.mkv", "sorting moves only the normal rows");
            q.SetOrder(QueueOrder.Auto);
            q.Rescan();
            Ok(q.Items.Count == 3 && q.Items.Last().IsNextSeason, "a rescan keeps the row (cached, no second row)");

            // repeat all loops the folder; the row is entered only by hand or by Repeat off
            q.SetCurrent(Path.Combine(show, "E02.mkv"));
            q.SetRepeat(RepeatMode.All);
            Eq("E01.mkv", Path.GetFileName(q.Next().Path), "Repeat all wraps to the first episode, not the next season");
            Eq("E13.mkv", Path.GetFileName(q.ManualNext().Path), "Next by hand still goes on to the next season");
            q.SetRepeat(RepeatMode.Off);
            Eq("E13.mkv", Path.GetFileName(q.Next().Path), "end of the season plays the next season's first episode");

            // playing the row moves the queue into that folder, which finds its own next season
            q.SetCurrent(Path.Combine(show, "PART2", "E13.mkv"));
            q.NextSeasonTask.Wait(); Pump(30);
            Eq(@"PART2\E13.mkv,PART2\E14.mkv,S3\E01.mkv", Names(q), "the queue follows into the next season's folder");
            Ok(q.Items[0].IsCurrent, "the episode played is the current row");

            // the lookup never blocks, and a late answer for a closed video is dropped
            string show2 = MakeSeasonTree("season-b");
            using (var gate = new ManualResetEventSlim(false))
            {
                var slow = new UpNextQueue { NextSeasonLookup = d => { gate.Wait(5000); return FolderList.NextSeasonFirst(d); } };
                slow.Sync(Path.Combine(show2, "E01.mkv"));
                Eq(2, slow.Items.Count, "Up next is there at once while the next season is still being looked up");
                gate.Set();
                slow.NextSeasonTask.Wait(); Pump(30);
                Eq(3, slow.Items.Count, "the row appears when the lookup is done");

                var closed = new UpNextQueue { NextSeasonLookup = d => { gate.Wait(5000); return FolderList.NextSeasonFirst(d); } };
                gate.Reset();
                closed.Sync(Path.Combine(show2, "E01.mkv"));
                closed.Reset();
                gate.Set();
                closed.NextSeasonTask.Wait(); Pump(30);
                Eq(0, closed.Items.Count, "a late answer after the video was closed adds nothing");
            }

            // removing the row keeps it removed; a stream queue never gets one
            string show3 = MakeSeasonTree("season-c");
            var rm = new UpNextQueue { NextSeasonLookup = FolderList.NextSeasonFirst };
            rm.Sync(Path.Combine(show3, "E01.mkv"));
            rm.NextSeasonTask.Wait(); Pump(30);
            rm.Remove(rm.Items.Last().Path);
            rm.Rescan();
            Eq(2, rm.Items.Count, "a removed next-season row stays removed");
            rm.SyncStream("u/a", new[] { ("u/a", "A.mkv", 1) });
            Ok(!rm.Items.Any(i => i.IsNextSeason), "a stream queue has no next-season row");

            // two candidates: no guess. Subs and the NCOP folder never count.
            string show4 = MakeSeasonTree("season-d");
            Directory.CreateDirectory(Path.Combine(show4, "PART3"));
            File.WriteAllBytes(Path.Combine(show4, "PART3", "E30.mkv"), new byte[16]);
            Eq(null, FolderList.NextSeasonFirst(show4), "two season folders: no guess");
            Directory.Delete(Path.Combine(show4, "PART3"), true);
            Directory.Delete(Path.Combine(show4, "PART2"), true);
            Eq(null, FolderList.NextSeasonFirst(show4), "Subs and an NCOP folder are not seasons");
            Eq(null, FolderList.NextSeasonFirst(Path.Combine(sandbox, "no-such-folder")), "a missing folder has no next season");
            Eq(null, FolderList.NextSeasonFirst(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")), "Downloads is never read for seasons");
        }

        static void Blend17SeasonWindow_()
        {
            string show = MakeSeasonTree("season-w");
            var fp = new FakePlayer();
            using (var f = new MainForm(new Settings(), null) { PlayerFactory = _ => fp })
            {
                f.Show();
                Pump(60);
                fp.State.Duration = 1440;
                f.Open(Path.Combine(show, "E01.mkv"));
                Pump(60);
                f.QueueForTest.NextSeasonTask.Wait(); Pump(60);
                Eq(@"Show\E01.mkv,Show\E02.mkv,PART2\E13.mkv", Names(f.QueueForTest), "the player's Up next lists the next season last");
                f.RunAction("nextvideo"); Pump(60);
                Eq("E02.mkv", Path.GetFileName(fp.State.Path), "Next plays the second episode");
                fp.State.Position = 1440; fp.State.Eof = true;
                fp.Raise(); Pump(80);
                Eq("E13.mkv", Path.GetFileName(fp.State.Path), "the end of the season auto-plays the next season's first episode");
                f.QueueForTest.NextSeasonTask.Wait(); Pump(60);
                Eq(@"PART2\E13.mkv,PART2\E14.mkv,S3\E01.mkv", Names(f.QueueForTest), "Up next now lists that season, then the one after");
            }
        }

        static void Blend17_()
        {
            // a torrent with season folders sorts by its full path, not by the file name alone
            var q = new UpNextQueue();
            var files = new[]
            {
                ("u/a", "Ep 02.mkv", 1, "Show/Season 1/Ep 02.mkv"),
                ("u/b", "Ep 01.mkv", 2, "Show/Season 2/Ep 01.mkv"),
                ("u/c", "Ep 10.mkv", 3, "Show/Season 1/Ep 10.mkv"),
            };
            q.SyncStream("u/a", files);
            Eq("u/a|u/c|u/b", string.Join("|", q.Items.Select(i => i.Path)), "season subfolders sort inside a torrent (S1 E2, S1 E10, then S2 E1)");

            // the old 3-part rows still work and sort by file name
            var q2 = new UpNextQueue();
            q2.SyncStream("u/a", new[] { ("u/a", "Ep 02.mkv", 1), ("u/b", "Ep 01.mkv", 2) });
            Eq("u/b|u/a", string.Join("|", q2.Items.Select(i => i.Path)), "rows without a sort key sort by file name");

            // Windows separators in a path sort the same as slashes
            var q3 = new UpNextQueue();
            q3.SyncStream("u/a", new[] { ("u/a", "Ep 01.mkv", 1, @"Show\S2\Ep 01.mkv"), ("u/b", "Ep 05.mkv", 2, @"Show\S1\Ep 05.mkv") });
            Eq("u/b|u/a", string.Join("|", q3.Items.Select(i => i.Path)), "backslash paths sort like slash paths");
        }

        static void Blend17Window_()
        {
            // P2P: the pack lists every file even when mpv reports a path that is not one of the rows
            var st = new Settings { Streaming = true };
            var fp = new FakePlayer();
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp })
            {
                f.Show();
                Pump(60);
                fp.State.Duration = 1440;
                var pack = new[]
                {
                    ("http://127.0.0.1:9001/stream/ep1.mkv?link=abc&index=1&play", "Show - 01.mkv", 1, "Show/Show - 01.mkv"),
                    ("http://127.0.0.1:9001/stream/ep2.mkv?link=abc&index=2&play", "Show - 02.mkv", 2, "Show/Show - 02.mkv"),
                    ("http://127.0.0.1:9001/stream/ep3.mkv?link=abc&index=3&play", "Show - 03.mkv", 3, "Show/Show - 03.mkv"),
                };
                f.StartStreamEpisode(pack[0].Item1, pack[0].Item2, "abc", 1, pack);
                Pump(60);
                Eq(3, f.QueueForTest.Items.Count, "a P2P pack lists all 3 files");

                fp.State.Path = pack[0].Item1 + "&x=1";          // mpv's path, escaped or changed: not a row
                fp.RaiseFileLoaded();
                Pump(40);
                Eq(3, f.QueueForTest.Items.Count, "a path mpv reports that is not a row does not collapse the queue");
                Ok(f.QueueForTest.Items[0].IsCurrent, "the started row stays the current one");

                fp.DeferLoad = true;                              // while it buffers, mpv still reports the old path
                f.RunAction("nextvideo");
                Pump(40);
                Eq(pack[1].Item1, fp.DeferredPath, "Next loads the second file of the pack");
                fp.RaiseFileLoaded();                             // a late event with the old path
                Pump(40);
                Eq(3, f.QueueForTest.Items.Count, "a stale path while the next file buffers keeps all rows");
                fp.CompleteLoad();
                Pump(40);
                Ok(f.QueueForTest.Items[1].IsCurrent && f.QueueForTest.Items.Count == 3, "the second row is current once it has loaded");
            }

            // debrid: every file of the torrent is a row, links are fetched when played
            var stD = new Settings { Streaming = true };
            var fpD = new FakePlayer();
            var wanted = new List<string>();
            using (var f = new MainForm(stD, null) { PlayerFactory = _ => fpD })
            {
                f.Show();
                Pump(60);
                fpD.State.Duration = 1440;
                var torrent = new DebridTorrent
                {
                    Provider = "torbox", TorrentId = "77", Hash = "deadbeef", Title = "Show Batch",
                    VideoFiles =
                    {
                        new DebridFile { Id = 0, Path = "Show Batch/Show - 01.mkv", FileName = "Show - 01.mkv" },
                        new DebridFile { Id = 1, Path = "Show Batch/Show - 02.mkv", FileName = "Show - 02.mkv" },
                        new DebridFile { Id = 2, Path = "Show Batch/Show - 03.mkv", FileName = "Show - 03.mkv" },
                    },
                };
                f.DebridLinkForTest = (t, file) =>
                {
                    wanted.Add(file.FileName);
                    return Task.FromResult(DebridResult<string>.Ok("https://cdn.example.test/dl/" + file.Id + ".mkv"));
                };
                f.OpenDebridChosenFileAsync(torrent, torrent.VideoFiles[1], null, false).GetAwaiter().GetResult();
                Pump(60);
                Eq(3, f.QueueForTest.Items.Count, "a debrid torrent lists all 3 files, not 1");
                Eq("debrid://77/0|debrid://77/1|debrid://77/2", string.Join("|", f.QueueForTest.Items.Select(i => i.Path)), "rows are listed by torrent and file");
                Ok(f.QueueForTest.Items[1].IsCurrent, "the file picked is the current row");
                Eq("load https://cdn.example.test/dl/1.mkv", fpD.Log.Last(l => l.StartsWith("load ")), "only the picked file has a link");
                Eq(1, wanted.Count, "no other link is fetched yet");
                Eq("Show - 02.mkv", f.CurrentDisplayName, "the title is the episode's own file name");
                Eq("deadbeef", f.CurrentStreamHash, "resume uses the torrent hash");
                Eq(2, f.CurrentStreamFileId, "resume ids start above 0 for a TorBox file 0");

                Ok(f.OpenFromQueue("debrid://77/2"), "a debrid row can be played from the queue");
                Pump(60);
                Eq("load https://cdn.example.test/dl/2.mkv", fpD.Log.Last(l => l.StartsWith("load ")), "playing a row fetches its link");
                Eq(3, f.QueueForTest.Items.Count, "the queue keeps all rows after switching");
                Ok(f.QueueForTest.Items[2].IsCurrent, "the new row is current");
                Eq("Show - 03.mkv", f.CurrentDisplayName, "switching shows the new episode's name");

                fpD.State.Position = 1440; fpD.State.Eof = true;
                fpD.Raise(); Pump(60);
                Eq(3, f.QueueForTest.Items.Count, "end of the last file keeps the rows");

                fpD.State.Eof = false;
                f.OpenFromQueue("debrid://77/0"); Pump(60);
                fpD.State.Position = 1440; fpD.State.Eof = true;
                fpD.Raise(); Pump(80);
                Eq("load https://cdn.example.test/dl/1.mkv", fpD.Log.Last(l => l.StartsWith("load ")), "end of a file advances to the next row");
                Ok(f.QueueForTest.Items[1].IsCurrent, "auto advance marks the next debrid row");
                Ok(!fpD.Log.Any(l => l.StartsWith("load debrid:")), "a debrid row address never reaches the player");
            }

            // a debrid row with no torrent behind it is never sent to mpv
            var fpO = new FakePlayer();
            using (var f = new MainForm(new Settings { Streaming = true }, null) { PlayerFactory = _ => fpO })
            {
                f.Show();
                Pump(60);
                f.QueueForTest.SyncStream("debrid://99/5", new[]
                {
                    ("debrid://99/5", "Orphan - 01.mkv", 6, (string)null),
                    ("debrid://99/6", "Orphan - 02.mkv", 7, (string)null),
                });
                Ok(f.OpenFromQueue("debrid://99/5"), "an orphan row does not crash");
                Pump(40);
                Ok(!fpO.Log.Any(l => l.StartsWith("load ")), "an orphan debrid row is not passed to mpv");
                Eq("Open the torrent again to continue", f.NoteToastForTest.Message, "an orphan row says to open the torrent again");
                Eq(1, f.QueueForTest.Items.Count, "the dead row is removed");
                f.Open("debrid://99/6");
                Pump(40);
                Ok(!fpO.Log.Any(l => l.StartsWith("load ")), "opening a debrid address directly never reaches mpv");
            }
        }
    }
}
