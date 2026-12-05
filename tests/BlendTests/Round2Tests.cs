using System;
using System.Drawing;
using System.IO;

namespace Blend
{
    // blend-round-2-requests.md: taskbar buttons and the Discord card (the pop-up and folder picker are in AnimeTests)
    static partial class Test
    {
        // item 1: the clicks come in as WM_COMMAND through MainForm's real WndProc, the same path Windows uses
        static void TaskbarButtons_()
        {
            string dir = TempFolder("Thumb");
            string e1 = Path.Combine(dir, "Show - 01.mkv"), e2 = Path.Combine(dir, "Show - 02.mkv"), e3 = Path.Combine(dir, "Show - 10.mkv");
            foreach (var e in new[] { e1, e2, e3 }) Touch(e);
            var st = new Settings();
            Ok(st.TaskbarButtons, "taskbar buttons are on by default");
            FakePlayer fp = null;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                f.Show();
                Pump(80);
                Action<int> click = id => Native.SendMessage(f.Handle, 0x0111 /* WM_COMMAND */, (IntPtr)((ThumbButtons.Clicked << 16) | id), IntPtr.Zero);
                f.Open(e1);
                Pump(60);
                var t = f.ThumbStateForTest;
                Ok(t.On && !t.Prev && t.Next, "first episode: Previous greyed out, Next on");
                click(ThumbButtons.NextId);
                Pump(60);
                Eq(e2, fp.State.Path, "Next opens the next episode in Explorer order");
                t = f.ThumbStateForTest;
                Ok(t.Prev && t.Next, "middle episode: both on");
                click(ThumbButtons.NextId);
                Pump(60);
                Eq(e3, fp.State.Path, "Show - 10 comes after Show - 02 (Explorer order, not text order)");
                Ok(!f.ThumbStateForTest.Next, "last episode: Next greyed out");
                click(ThumbButtons.PrevId);
                Pump(60);
                Eq(e2, fp.State.Path, "Previous opens the episode before");

                fp.State.Paused = false;
                Ok(f.ThumbStateForTest.Playing, "playing: the middle button shows Pause");
                fp.Log.Clear();
                click(ThumbButtons.PlayId);
                Pump(30);
                Ok(fp.Log.Contains("cycle pause"), "Play/Pause toggles playback");
                fp.State.Paused = true;
                Ok(!f.ThumbStateForTest.Playing, "paused: the middle button shows Play");

                st.TaskbarButtons = false;
                Ok(!f.ThumbStateForTest.On, "the setting hides the buttons");
                click(ThumbButtons.NextId);
                Pump(60);
                Eq(e2, fp.State.Path, "and a click while off does nothing");
            }
            var back = Settings.Load(SaveTo(new Settings { TaskbarButtons = false }));
            Ok(!back.TaskbarButtons, "taskbarbuttons=0 survives a restart");
        }

        // item 2: the Crunchyroll-style card. Times only while playing; pause, resume, seek and speed send new ones.
        static void DiscordCard_()
        {
            long t0 = 1700000000;
            var card = new DiscordCard { Title = "Toradora!", EpisodeTitle = "Tiger and Dragon", Season = 1, Episode = 1, Position = 7, Duration = 1374 };
            string j = DiscordRpc.BuildActivityJson(1, card, t0 + 7, "n");
            Ok(j.Contains("\"details\":\"Toradora!\"") && j.Contains("\"state\":\"Tiger and Dragon\"") && j.Contains("\"large_text\":\"S1E1\""), "title, episode title, S1E1 (" + j + ")");
            Ok(j.Contains("\"timestamps\":{\"start\":" + t0 + ",\"end\":" + (t0 + 1374) + "}"), "playing: start and end make the bar at 00:07 of 22:54");

            card.Paused = true; card.Position = 312;
            string p = DiscordRpc.BuildActivityJson(1, card, t0 + 400, "n");
            Ok(!p.Contains("timestamps") && p.Contains("\"state\":\"Paused at 05:12 / 22:54\""), "paused: no bar, the paused spot as text (" + p + ")");

            card.Paused = false;
            string r = DiscordRpc.BuildActivityJson(1, card, t0 + 500, "n");
            Ok(r.Contains("\"start\":" + (t0 + 500 - 312) + ",\"end\":" + (t0 + 500 - 312 + 1374)), "resume: the bar comes back at 05:12");

            var bare = new DiscordCard { Title = "Some Show", Episode = 5, Position = 60, Duration = 0 };
            string b = DiscordRpc.BuildActivityJson(1, bare, t0, "n");
            Ok(b.Contains("\"state\":\"Episode 5\"") && b.Contains("\"large_text\":\"Ep 5\"") && !b.Contains("\"end\""), "no episode title: Episode N; no season: Ep N; no length: no end time");
            Ok(b.Contains("\"label\":\"Get Minibar\"") && !b.Contains("View on"), "no anime page: only the Minibar button, which is always sent");

            var tora = new JikanCandidate { MalId = 4224, AniListId = 4224, Title = "Toradora!" };
            var noMal = new JikanCandidate { AniListId = 999, Title = "Only on AniList" };
            Eq("https://myanimelist.net/anime/4224", DiscordRpc.AnimePage(tora, "mal"), "MAL page");
            Eq("https://anilist.co/anime/4224", DiscordRpc.AnimePage(tora, "anilist"), "AniList page");
            Eq("https://anilist.co/anime/999", DiscordRpc.AnimePage(noMal, "mal"), "no MAL id: the other site");
            Ok(DiscordRpc.AnimePage(tora, "none") == null && DiscordRpc.AnimePage(null, "mal") == null, "None, or no confident match: no anime button");
            card.AnimePage = DiscordRpc.AnimePage(tora, "mal");
            string withB = DiscordRpc.BuildActivityJson(1, card, t0, "n");
            Ok(withB.Contains("\"buttons\":[{\"label\":\"Get Minibar\",\"url\":\"https://iiipingo.dev/\"},{\"label\":\"View on MyAnimeList\",\"url\":\"https://myanimelist.net/anime/4224\"}]"), "two buttons: Get Minibar and the anime page");
            card.AnimePage = null;
            Ok(DiscordRpc.BuildActivityJson(1, card, t0, "n").Contains("\"buttons\":[{\"label\":\"Get Minibar\",\"url\":\"https://iiipingo.dev/\"}]"), "not identified: only Get Minibar");

            // what makes a new update, and how soon
            var play = new DiscordCard { Active = true, Title = "T", Episode = 1, Position = 100, Duration = 1374, Speed = 1 };
            string s1 = DiscordRpc.Signature(play, t0);
            Eq(s1, DiscordRpc.Signature(new DiscordCard { Active = true, Title = "T", Episode = 1, Position = 101, Duration = 1374, Speed = 1 }, t0 + 1), "steady playback: same status, nothing sent");
            Ok(s1 != DiscordRpc.Signature(new DiscordCard { Active = true, Title = "T", Episode = 1, Position = 400, Duration = 1374, Speed = 1 }, t0), "a seek sends new times");
            Ok(s1 != DiscordRpc.Signature(new DiscordCard { Active = true, Title = "T", Episode = 1, Position = 100, Duration = 1374, Speed = 2 }, t0), "a speed change sends new times");
            string paused = DiscordRpc.Signature(new DiscordCard { Active = true, Title = "T", Episode = 1, Position = 100, Duration = 1374, Paused = true }, t0);
            Ok(DiscordRpc.ShouldSend(s1, paused, true, 5000, 0), "pause goes out sooner than 15 s");
            Ok(!DiscordRpc.ShouldSend(s1, paused, true, 2000, 0), "but not faster than Discord allows");
            Eq(paused, DiscordRpc.Signature(new DiscordCard { Active = true, Title = "T", Episode = 1, Position = 100, Duration = 1374, Paused = true }, t0 + 3600), "a long pause stays the same paused status");

            // through the real window: MainForm's state handler fills the card
            string dir = TempFolder("Toradora");
            string ep5 = Path.Combine(dir, "Toradora - 05.mkv");
            Touch(ep5);
            var st = new Settings { DiscordRpc = true, DiscordPoster = true };
            Ok(!st.DiscordEpisodeTitle && st.DiscordLink == "none", "episode title off and anime link none by default");
            st.DiscordEpisodeTitle = true;
            st.DiscordLink = "anilist";
            FakePlayer fp = null;
            var rpc = new DiscordRpc(false);
            rpc.SetEnabled(true);
            int epCalls = 0;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                f.DiscordForTest = rpc;
                f.AniSkipForTest.PostOverride = (u, body, c) => ToradoraAniList;
                f.AniSkipForTest.FetchOverride = (u, c) =>
                {
                    if (u.Contains("/episodes/5")) { epCalls++; return "{\"data\":{\"mal_id\":5,\"title\":\"Pool Opening\"}}"; }
                    return u.Contains("aniskip") ? "{\"found\":false,\"results\":[]}" : null;
                };
                f.Show();
                Pump(80);
                fp.State.Duration = 1374; fp.State.Position = 60; fp.State.Paused = false;
                f.Open(ep5);
                var w = System.Diagnostics.Stopwatch.StartNew();
                while ((rpc.WantedForTest.EpisodeTitle == null) && w.ElapsedMilliseconds < 3000) { fp.RaiseState(); Pump(20); }
                var c1 = rpc.WantedForTest;
                Ok(c1.Active && c1.Title == "Toradora!" && c1.Episode == 5 && c1.Duration == 1374 && !c1.Paused, "playing: the card has the anime, episode and length (" + c1.Title + ")");
                Eq("Pool Opening", c1.EpisodeTitle, "the episode title comes from MAL (Jikan) by episode number");
                Ok(c1.AnimePage == "https://anilist.co/anime/4224", "no tracker connected: the AniList page (" + c1.AnimePage + ")");
                Ok(f.AnimeFoldersForTest.GetEpisodeTitle(dir, 4224, 5) == "Pool Opening", "the title is kept with the folder");
                fp.State.Paused = true; fp.RaiseState(); Pump(20);
                Ok(rpc.WantedForTest.Paused && !DiscordRpc.BuildActivityJson(1, rpc.WantedForTest, t0, "n").Contains("timestamps"), "pausing the player takes the bar away");
                st.DiscordLink = "mal"; fp.State.Paused = false; fp.RaiseState(); Pump(20);
                Eq("https://myanimelist.net/anime/4224", rpc.WantedForTest.AnimePage, "the dropdown picks MAL");
                st.DiscordLink = "none"; fp.RaiseState(); Pump(20);
                Ok(rpc.WantedForTest.AnimePage == null, "None in settings: no anime page button");
                f.Open(ep5); Pump(100);
                Eq(1, epCalls, "the next time the title comes from the cache, not Jikan");
            }
            rpc.Update(@"C:\x\5555_03_FHD.mp4", "5555_03_FHD.mp4", true, false, 5);
            Eq("5555_03_FHD", rpc.WantedForTest.Title, "an unknown file shows its name without .mp4 (and never the path)");
            rpc.Dispose();
            // the settings rows change the same settings the card reads
            var ss = new Settings { DiscordRpc = true };
            using (var sf = new SettingsForm(1f, ss, () => false, _ => { }, () => { }) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                sf.Press("discordlink:mal");
                sf.Press("discordeptitle");
                sf.Press("taskbarbuttons");
                Ok(ss.DiscordLink == "mal" && ss.DiscordEpisodeTitle && !ss.TaskbarButtons, "Settings: anime page MAL, episode title and taskbar buttons switch");
            }
            var back = Settings.Load(SaveTo(new Settings { DiscordEpisodeTitle = false, DiscordLink = "none" }));
            Ok(!back.DiscordEpisodeTitle && back.DiscordLink == "none", "the Discord settings survive a restart");
        }

        static string SaveTo(Settings s)
        {
            string p = Path.Combine(sandbox, "round2-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".ini");
            s.Save(p);
            return p;
        }
    }
}
