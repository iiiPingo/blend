using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace Blend
{
    // The 14 fixes from the round 3 bug check. Each check failed before its fix.
    static partial class Test
    {
        const string BlueBoxAniList = "{\"data\":{\"Page\":{\"media\":[{\"id\":189123,\"idMal\":61323,\"format\":\"TV\",\"episodes\":13,\"seasonYear\":2026,\"coverImage\":{\"large\":\"https://x/b.jpg\"},\"title\":{\"romaji\":\"Ao no Hako 2nd Season\",\"english\":\"Blue Box Season 2\",\"native\":\"x\"},\"synonyms\":[]}]}}}";
        const string NoAniList = "{\"data\":{\"Page\":{\"media\":[]}}}";

        static AniSkipService Svc(string name, Func<string, string> aniList) => new AniSkipService(null)
        {
            Folders = new AnimeFolderStore(Path.Combine(sandbox, name + ".ini")),
            PostOverride = (u, b, c) => aniList(b),
            FetchOverride = (u, c) => u.Contains("jikan") ? "{\"data\":[]}" : null,
        };

        static AnimeResolve Resolve(AniSkipService s, string file) => s.ResolveAsync(file, CancellationToken.None).GetAwaiter().GetResult();

        static void Round3Logic_()
        {
            var blueBox = AniSkipService.ParseAniListResults(BlueBoxAniList)[0];
            var tora = AniSkipService.ParseAniListResults(ToradoraAniList)[0];

            // ---- 1. a pick in a mixed folder covers only files with the same title
            string desk = TempFolder(Path.Combine("r3", "Desktop"));
            string bb = Path.Combine(desk, "6742_08_FHD.mp4"), clip = Path.Combine(desk, "12313 - 01.mp4"), bare = Path.Combine(desk, "4_5828003396396779545 (1).mp4"), toraEp = Path.Combine(desk, "Toradora - 05.mp4");
            foreach (var p in new[] { bb, clip, bare, toraEp }) Touch(p);
            var svc = Svc("r3-desk", b => b.Contains("Toradora") ? ToradoraAniList : NoAniList);
            using (var f = new AnimePickerForm(1f, svc, new Settings(), desk, PickerMode.Ask) { Anchor = bb })
            {
                f.SetResultsForTest(new List<JikanCandidate> { blueBox }, 0);
                f.PressForTest("Just remember this folder is this anime");
            }
            var rb = Resolve(svc, bb);
            Ok(rb.Manual && rb.Match?.MalId == 61323, "1: the picked file is Blue Box");
            Ok(Resolve(svc, clip).Match?.MalId != 61323, "1: another Desktop video is not Blue Box");
            Ok(Resolve(svc, bare).Match?.MalId != 61323, "1: another titleless Desktop video is not Blue Box");
            Eq(4224, Resolve(svc, toraEp).Match?.MalId, "1: Toradora on the Desktop keeps its own match");

            // a folder of different shows that isn't a Windows folder is mixed too
            string mix = TempFolder(Path.Combine("r3", "Anime 2025"));
            string m1 = Path.Combine(mix, "Toradora - 01.mkv"), m2 = Path.Combine(mix, "Blue Box - 01.mkv");
            Touch(m1); Touch(m2);
            var svcMix = Svc("r3-mix", b => NoAniList);
            using (var f = new AnimePickerForm(1f, svcMix, new Settings(), mix, PickerMode.Ask) { Anchor = m1 })
            {
                f.SetResultsForTest(new List<JikanCandidate> { tora }, 0);
                f.PressForTest("Just remember this folder is this anime");
            }
            Ok(Resolve(svcMix, m1).Match?.MalId == 4224 && Resolve(svcMix, m2).Match == null, "1: titles clearly differ: the pick covers only Toradora");

            // a one-show folder still follows one pick
            string one = TempFolder(Path.Combine("r3", "Mission Yozakura Family S2"));
            string y8 = Path.Combine(one, "7272_08_FHD.mp4"), y9 = Path.Combine(one, "7272_09_FHD.mp4");
            Touch(y8); Touch(y9);
            var yoz = new JikanCandidate { MalId = 5, AniListId = 6, Title = "Mission: Yozakura Family Season 2" };
            var svcOne = Svc("r3-one", b => NoAniList);
            using (var f = new AnimePickerForm(1f, svcOne, new Settings(), one, PickerMode.Ask) { Anchor = y8 })
            {
                f.SetResultsForTest(new List<JikanCandidate> { yoz }, 0);
                f.PressForTest("Just remember this folder is this anime");
            }
            Ok(Resolve(svcOne, y9).Manual && Resolve(svcOne, y9).Match?.MalId == 5, "1: one-show folder: the next episode follows the pick");

            // tracker confirmation is per anime, not per folder
            var cf = new AnimeFolderStore(Path.Combine(sandbox, "r3-confirm.ini"));
            cf.Confirm(desk, blueBox);
            Ok(cf.IsConfirmed(desk, blueBox) && !cf.IsConfirmed(desk, tora), "1: confirming Blue Box for the Desktop doesn't confirm Toradora");

            // ---- 2. an episode past the anime's last never syncs
            var vault = new TokenVault(Path.Combine(sandbox, "r3-vault.dat"));
            vault.Set("anilist", new TrackerToken { Access = "t" });
            var list = new FakeList();
            var sync = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "r3-queue.ini")) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "r3-sync.ini")) };
            sync.Get("anilist").Http = list.AniList;
            var past = sync.SyncAsync(new JikanCandidate { AniListId = 301, Episodes = 23 }, 25, @"C:\Anime\JJK S2", CancellationToken.None).GetAwaiter().GetResult();
            Ok(!list.Entries.ContainsKey(301) && past.Failed.Count == 1, "2: ep 25 of a 23-episode season changes nothing (" + string.Join(",", past.Failed) + ")");

            // ---- 3. a one-word folder name, or too few episodes, is not a confident match
            string clips = TempFolder(Path.Combine("r3", "Clips"));
            string c8 = Path.Combine(clips, "5555_08.mp4");
            Touch(c8);
            var svcClips = Svc("r3-clips", b => "{\"data\":{\"Page\":{\"media\":[{\"id\":7001,\"idMal\":7001,\"format\":\"TV\",\"episodes\":12,\"title\":{\"romaji\":\"Clips of Life\",\"english\":null,\"native\":null},\"synonyms\":[]}]}}}");
            Eq(IdFailure.NoMatch, Resolve(svcClips, c8).Failure, "3: a folder named Clips doesn't match \"Clips of Life\"");
            string fr = TempFolder(Path.Combine("r3", "Frieren"));
            string f30 = Path.Combine(fr, "Frieren - 30.mkv"), f05 = Path.Combine(fr, "Frieren - 05.mkv");
            Touch(f30); Touch(f05);
            string frJson = "{\"data\":{\"Page\":{\"media\":[{\"id\":154587,\"idMal\":52991,\"format\":\"TV\",\"episodes\":28,\"title\":{\"romaji\":\"Sousou no Frieren\",\"english\":\"Frieren: Beyond Journey's End\",\"native\":null},\"synonyms\":[\"Frieren\"]}]}}}";
            Eq(IdFailure.NoMatch, Resolve(Svc("r3-fr30", b => frJson), f30).Failure, "3: episode 30 can't be a 28-episode anime");
            Eq(52991, Resolve(Svc("r3-fr05", b => frJson), f05).Match?.MalId, "3: episode 5 still matches Frieren");

            // ---- 4. the rename tool's ticks
            using (var f = new AnimePickerForm(1f, svc, new Settings(), desk, PickerMode.Rename) { Anchor = toraEp })
            {
                f.SetResultsForTest(new List<JikanCandidate> { tora }, 0);
                Ok(f.Rows.Count > 0 && f.Rows.All(r => !r.Include), "4: nothing is pre-ticked on the Desktop");
            }
            string vids = TempFolder(Path.Combine("r3", "Videos"));
            string v1 = Path.Combine(vids, "Toradora - 01.mkv"), v2 = Path.Combine(vids, "Toradora - 02.mkv"), v7 = Path.Combine(vids, "Other Show - 07.mkv");
            foreach (var p in new[] { v1, v2, v7 }) Touch(p);
            using (var f = new AnimePickerForm(1f, svc, new Settings(), vids, PickerMode.Rename) { Anchor = v1 })
            {
                f.SetResultsForTest(new List<JikanCandidate> { tora }, 0);
                Ok(f.Rows.Where(r => r.Include).Select(r => r.OldPath).OrderBy(x => x).SequenceEqual(new[] { v1, v2 }), "4: Videos folder: only the Toradora files are ticked");
            }
            using (var f = new AnimePickerForm(1f, svc, new Settings(), vids, PickerMode.Rename))
            {
                f.SetResultsForTest(new List<JikanCandidate> { tora }, 0);
                Ok(f.Rows.All(r => !r.Include), "4: mixed folder opened without a file: nothing ticked");
            }
            using (var f = new AnimePickerForm(1f, svcOne, new Settings(), one, PickerMode.Rename))
            {
                f.SetResultsForTest(new List<JikanCandidate> { yoz }, 0);
                Ok(f.Rows.Count == 2 && f.Rows.All(r => r.Include), "4: one-show folder: every episode ticked as before");
            }

            // ---- 5. two Blend processes don't erase each other's folder picks
            string ff = Path.Combine(sandbox, "r3-merge.ini");
            var sa = new AnimeFolderStore(ff);
            var sb = new AnimeFolderStore(ff);
            sa.SetManual(@"C:\Anime\A", tora);
            sb.SetEpisodeTitle(@"C:\Anime\B", 1, 1, "Ep one");
            var sc = new AnimeFolderStore(ff);
            Ok(sc.Get(@"C:\Anime\A")?.Manual == true && sc.GetEpisodeTitle(@"C:\Anime\B", 1, 1) == "Ep one", "5: both changes survive");
            Ok(sb.Get(@"C:\Anime\A")?.Manual == true, "5: the other process sees the pick");

            // ---- 6. a rename's resume move doesn't erase another process's resume spots
            string rf = Path.Combine(sandbox, "r3-resume.ini");
            var ra = new ResumeStore { SizeLookup = p => 1000 };
            ra.Load(rf);
            var rr = new ResumeStore { SizeLookup = p => 1000 };
            rr.Load(rf);
            ra.RecordProgress(@"C:\Anime\a1.mkv", 300, 1400, null);
            rr.RecordProgress(@"C:\Anime\b1.mkv", 400, 1400, null);
            ra.MovePath(@"C:\Anime\a1.mkv", @"C:\Anime\A - 01.mkv");
            var rc = new ResumeStore { SizeLookup = p => 1000 };
            rc.Load(rf);
            Ok(rc.GetPosition(@"C:\Anime\b1.mkv") == 400 && rc.GetPosition(@"C:\Anime\A - 01.mkv") == 300, "6: the move and the other process's spot both survive");

            // ---- 7. fixing a match takes off an anime Blend added
            var list7 = new FakeList();
            var sync7 = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "r3-queue7.ini")) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "r3-sync7.ini")) };
            sync7.Get("anilist").Http = list7.AniList;
            sync7.SyncAsync(new JikanCandidate { AniListId = 401, Episodes = 12 }, 3, @"C:\Anime\Wrong", CancellationToken.None).GetAwaiter().GetResult();
            sync7.MoveProgressAsync(sync7.Folders.SyncedFrom(@"C:\Anime\Wrong"), new JikanCandidate { AniListId = 402, Episodes = 12 }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(!list7.Entries.ContainsKey(401) && list7.Entries[402].Progress == 3, "7: the wrong anime comes off the list, the progress moves");

            // ---- 9 and 14. sign-in checks the token, off the UI thread
            var al = new AniListTracker { Vault = new TokenVault(Path.Combine(sandbox, "r3-al.dat")) };
            int caller = Thread.CurrentThread.ManagedThreadId, alThread = caller;
            al.Http = (m, u, b, auth) => { alThread = Thread.CurrentThread.ManagedThreadId; return auth == "good" ? "{\"data\":{\"Viewer\":{\"id\":1,\"name\":\"me\"}}}" : "{\"errors\":[{\"message\":\"Invalid token\"}],\"data\":{\"Viewer\":null}}"; };
            bool refused = false;
            try { al.SignInAsync("pasted page text").GetAwaiter().GetResult(); } catch (InvalidOperationException) { refused = true; }
            Ok(refused && !al.Connected, "9: a wrong AniList token is refused, not saved");
            al.SignInAsync("good").GetAwaiter().GetResult();
            Ok(al.Connected && alThread != caller, "9/14: a good token connects, checked off the UI thread");
            var mal = new MalTracker { Vault = new TokenVault(Path.Combine(sandbox, "r3-mal.dat")), ClientId = "cid" };
            int malThread = caller;
            mal.Http = (m, u, b, auth) => { malThread = Thread.CurrentThread.ManagedThreadId; return "{\"access_token\":\"a\",\"refresh_token\":\"r\",\"expires_in\":2592000}"; };
            mal.SignInAsync("code", "verifier").GetAwaiter().GetResult();
            Ok(mal.Connected && malThread != caller, "14: MAL sign-in talks to MAL off the UI thread");

            // ---- 10. Undo keeps what it couldn't put back
            string ud = TempFolder(Path.Combine("r3", "UndoKeep"));
            Touch(Path.Combine(ud, "a 01.mkv")); Touch(Path.Combine(ud, "a 02.mkv"));
            string undo = Path.Combine(sandbox, "r3-undo.txt");
            var rows = EpisodeRename.Plan(EpisodeRename.Videos(ud), "Show", NameFormat.Dash, 2);
            EpisodeRename.Apply(rows, null, undo);
            int back, failed;
            using (File.Open(Path.Combine(ud, "Show - 02.mkv"), FileMode.Open, FileAccess.Read, FileShare.None))
                back = EpisodeRename.Undo(undo, null, out failed);
            Ok(back == 1 && failed == 1 && EpisodeRename.CanUndo(undo), "10: the file in use stays in the undo list");
            back = EpisodeRename.Undo(undo, null, out failed);
            Ok(back == 1 && failed == 0 && File.Exists(Path.Combine(ud, "a 02.mkv")) && !EpisodeRename.CanUndo(undo), "10: and Undo again puts it back");

            // ---- 13. an update queued during a flush is kept
            var list13 = new FakeList();
            var sync13 = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "r3-queue13.ini"));
            bool added = false;
            sync13.Get("anilist").Http = (m, u, b, a) =>
            {
                if (!added && b.Contains("501")) { added = true; sync13.Enqueue("anilist", 502, 4, 12); }
                return b.Contains("502") ? null : list13.AniList(m, u, b, a);
            };
            sync13.Enqueue("anilist", 501, 2, 12);
            sync13.FlushQueueAsync(CancellationToken.None).GetAwaiter().GetResult();
            Ok(list13.Entries.ContainsKey(501) && sync13.QueuedCount == 1, "13: the update queued during the flush is still queued (" + sync13.QueuedCount + ")");
        }

        static void Round3Window_()
        {
            var tora = AniSkipService.ParseAniListResults(ToradoraAniList)[0];
            var svc = Svc("r3-win", b => NoAniList);
            string dir = TempFolder(Path.Combine("r3w", "Toradora"));
            string ep5 = Path.Combine(dir, "Toradora - 05.mkv");
            Touch(ep5);

            // ---- 8. the pop-up's message is never cut off
            foreach (float sc in new[] { 1f, 1.5f })
            {
                using (var f = new AnimePickerForm(sc, svc, new Settings(), dir, PickerMode.Pick, "Before Blend updates your list: is this folder Blue Box Season 2? Pick it again to confirm, or search for the right one.", tora))
                { var _ = f.Handle; Ok(f.MessageFitsForTest, "8: the confirm question fits at " + sc + "x"); }
                using (var f = new AnimePickerForm(sc, svc, new Settings(), dir, PickerMode.Ask))
                { var _ = f.Handle; Ok(f.MessageFitsForTest, "8: the pop-up's message fits at " + sc + "x"); }
            }

            // ---- 11. Undo from the rename window lets go of a playing file in another folder
            string a = TempFolder(Path.Combine("r3w", "Folder A")), b = TempFolder(Path.Combine("r3w", "Folder B"));
            Touch(Path.Combine(a, "Show A - 01.mkv"));
            string bOld = Path.Combine(b, "b 03.mkv");
            Touch(bOld);
            var rows = EpisodeRename.Plan(EpisodeRename.Videos(b), "Show B", NameFormat.Dash, 2);
            EpisodeRename.Apply(rows, null, Paths.RenameUndo);
            string bNew = Path.Combine(b, "Show B - 03.mkv");
            FakePlayer fp = null;
            using (var mf = new MainForm(new Settings(), null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                mf.Show();
                Pump(80);
                fp.State.Duration = 1400;
                mf.Open(bNew);
                Pump(60);
                using (var pick = new AnimePickerForm(1f, svc, new Settings(), a, PickerMode.Rename))
                {
                    mf.HookPickerForTest(pick);
                    fp.Log.Clear();
                    pick.UndoForTest();
                    Pump(60);
                }
                Ok(fp.Log.Contains("stop") && fp.State.Path == bOld, "11: the playing file is let go for Undo and reopened under its old name (" + fp.State.Path + ")");
            }

            // ---- 12. an episode due while another sync runs still syncs
            new TokenVault(Paths.Trackers).Set("anilist", new TrackerToken { Access = "t" });
            var list = new FakeList();
            var st = new Settings { TrackWhen = "percent", TrackPercent = 80, TrackMinMinutes = 0 };
            using (var mf = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                mf.TrackersForTest.Get("anilist").Http = list.AniList;
                mf.AniSkipForTest.PostOverride = (u, body, c) => ToradoraAniList;
                mf.AniSkipForTest.FetchOverride = (u, c) => null;
                mf.AnimeFoldersForTest.Confirm(dir, tora);
                mf.Show();
                Pump(80);
                mf.SyncBusyForTest = true;
                fp.State.Duration = 1420; fp.State.Position = 1300; fp.State.Paused = false;
                mf.Open(ep5);
                var w = Stopwatch.StartNew();
                while (w.ElapsedMilliseconds < 800) { fp.RaiseState(); Pump(20); }
                mf.SyncBusyForTest = false;
                w.Restart();
                while (!list.Entries.ContainsKey(4224) && w.ElapsedMilliseconds < 2000) { fp.RaiseState(); Pump(20); }
                Ok(list.Entries.ContainsKey(4224) && list.Entries[4224].Progress == 5, "12: once the other sync is done, this episode syncs");
            }
            new TokenVault(Paths.Trackers).Set("anilist", null);
        }
    }
}
