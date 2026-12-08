using System;
using System.Collections.Generic;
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
