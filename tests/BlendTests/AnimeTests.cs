using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Blend
{
    // The feature plan: shared anime identity, the rename tool, the identify pop-up, the folder menu,
    // the Discord poster and tracker sync.
    static partial class Test
    {
        const string ToradoraAniList = "{\"data\":{\"Page\":{\"media\":[{\"id\":4224,\"idMal\":4224,\"format\":\"TV\",\"episodes\":25,\"seasonYear\":2008,\"coverImage\":{\"large\":\"https://s4.anilist.co/file/anilistcdn/media/anime/cover/large/toradora.jpg\"},\"title\":{\"romaji\":\"Toradora!\",\"english\":\"Toradora!\",\"native\":\"とらドラ！\"},\"synonyms\":[]}]}}}";
        const string SkipJson = "{\"found\":true,\"results\":[{\"interval\":{\"startTime\":0,\"endTime\":90},\"skipType\":\"op\",\"episodeLength\":1420},{\"interval\":{\"startTime\":1300,\"endTime\":1390},\"skipType\":\"ed\",\"episodeLength\":1420}]}";

        static string TempFolder(string name)
        {
            string d = Path.Combine(sandbox, name);
            if (Directory.Exists(d)) Directory.Delete(d, true);
            Directory.CreateDirectory(d);
            return d;
        }

        static void Touch(string path, int bytes = 64) => File.WriteAllBytes(path, new byte[bytes]);

        static void Anime_()
        {
            // ---- parser: messy names from the user's library
            var y = AniSkipService.ParseFileName(@"C:\Anime\Mission Yozakura Family S2\7272_08_FHD.mkv");
            Eq("Mission Yozakura Family", y.Title, "7272_08_FHD falls back to the folder name");
            Eq(8, y.Episode, "7272_08_FHD: the number next to FHD is the episode");
            Eq(2, y.Season, "the folder's S2 is the season");
            var t = AniSkipService.ParseFileName(@"C:\Anime\Toradora\[Witanime.com] TO EP 01 BD-FHD.mp4");
            Eq("Toradora", t.Title, "a 2-letter title falls back to the folder");
            Eq(1, t.Episode, "TO EP 01 is episode 1");
            var dk = AniSkipService.ParseFileName(@"C:\Users\someone\Desktop\7272_08_FHD.mp4");
            Ok(dk.Title == "" && dk.Episode == 8, "Desktop is not a title: unknown, so Blend asks (" + dk.Title + ")");
            Eq("", AniSkipService.ParseFileName(@"C:\Users\someone\Downloads\TO EP 01.mp4").Title, "Downloads is not a title either");
            Eq("", AniSkipService.ParseFileName(@"7272_08_FHD.mp4").Title, "digits with no folder: unknown, not searched");
            var sp = AniSkipService.ParseFileName(@"Mission Yozakura Family Season 2 Part 2 - 08.mkv");
            Ok(sp.Title == "Mission Yozakura Family" && sp.Season == 2 && sp.Part == 2 && sp.Episode == 8, "Season N Part N is read (" + sp.Title + "|" + sp.Season + "|" + sp.Part + "|" + sp.Episode + ")");
            Eq("Mission Yozakura Family Season 2 Part 2", AniSkipService.Query(sp), "the search names the season and part");
            var pp = AniSkipService.ParseFileName(@"Dr. Stone Part 2 - 03.mkv");
            Ok(pp.Part == 2 && pp.Episode == 3 && pp.Title == "Dr. Stone", "Part N alone is read (" + pp.Title + ")");
            Ok(AniSkipService.CacheKey("X", 2, 2) != AniSkipService.CacheKey("X", 2, null), "parts are cached apart");
            var num = AniSkipService.ParseFileName(@"C:\Anime\86 Eighty Six\86 - 03.mkv");
            Ok(num.Episode == 3 && num.Title.Length >= 2, "a digits-only title takes the folder name (" + num.Title + ")");

            // part-aware picking: Season 2 Part 2 beats Season 2
            var parts = new List<JikanCandidate>
            {
                new JikanCandidate { MalId = 1, Title = "Show Season 2", Type = "TV" },
                new JikanCandidate { MalId = 2, Title = "Show Season 2 Part 2", Type = "TV" },
            };
            Eq(2, AniSkipService.PickBest("Show", 2, 2, parts)?.MalId, "Part 2 picks the Part 2 entry");

            // ---- AniList results now carry the AniList id, cover, year
            var al = AniSkipService.ParseAniListResults(ToradoraAniList);
            Ok(al.Count == 1 && al[0].AniListId == 4224 && al[0].Year == 2008 && al[0].CoverUrl.StartsWith("https://") && al[0].Episodes == 25, "AniList id, cover, year and episodes");
            Eq("2008 · TV · 25 eps", al[0].Detail, "picker line: year, type, episodes");
            var noMal = AniSkipService.ParseAniListResults("{\"data\":{\"Page\":{\"media\":[{\"id\":99,\"idMal\":null,\"title\":{\"romaji\":\"Only On AniList\"}}]}}}");
            Ok(noMal.Count == 1 && noMal[0].MalId == 0, "an entry without a MAL id still shows in search");
            Ok(AniSkipService.PickBestMalId("Only On AniList", null, noMal) == null, "but AniSkip never picks it (no MAL id)");

            Folders_();
            Identity_();
            Rename_();
            Discord_();
            Trackers_();
            AnimeSettings_();
        }

        static void Folders_()
        {
            string file = Path.Combine(sandbox, "animefolders.ini");
            var store = new AnimeFolderStore(file);
            var tora = AniSkipService.ParseAniListResults(ToradoraAniList)[0];
            store.SetAuto(@"C:\Anime\Toradora\", "to", tora);
            Ok(store.Get(@"C:\Anime\Toradora").Anime.MalId == 4224 && !store.Get(@"C:\Anime\Toradora").Manual, "automatic match kept with the folder (trailing slash or not)");
            var aot = new JikanCandidate { AniListId = 20958, MalId = 25777, Title = "Shingeki no Kyojin Season 2" };
            store.SetManual(@"C:\Anime\Toradora", aot);
            store.SetAuto(@"C:\Anime\Toradora", "to", tora);
            Eq(25777, store.Get(@"C:\Anime\Toradora").Anime.MalId, "an automatic match never replaces one picked by hand");
            store.SetMiss(@"C:\Anime\Yozakura", "7272");
            store.SetNoAsk(@"C:\Anime\Yozakura");
            store.MarkSynced(@"C:\Anime\Toradora", "anilist", 20958, 3, 5);
            var back = new AnimeFolderStore(file);
            var r = back.Get(@"C:\Anime\Toradora");
            Ok(r.Manual && r.Anime.AniListId == 20958 && r.Anime.Title == "Shingeki no Kyojin Season 2", "manual match survives a restart");
            Ok(back.Get(@"C:\Anime\Yozakura").Anime == null && back.Get(@"C:\Anime\Yozakura").Seen == "7272", "Not recognized folders are listed");
            Ok(back.IsNoAsk(@"C:\Anime\Yozakura") && back.NoAskCount == 1, "don't ask again survives a restart");
            Ok(back.IsConfirmed(@"C:\Anime\Toradora", aot) && !back.IsConfirmed(@"C:\Anime\Toradora", tora), "picked by hand counts as confirmed for sync, for that anime only");
            var marks = back.SyncedFrom(@"C:\Anime\Toradora");
            Ok(marks.Count == 1 && marks[0].Before == 3 && marks[0].MaxEp == 5, "sync marks keep what the list had before");
            back.ClearNoAsk();
            back.Reset(@"C:\Anime\Toradora");
            Ok(back.Get(@"C:\Anime\Toradora") == null && !back.IsConfirmed(@"C:\Anime\Toradora", aot) && back.NoAskCount == 0, "reset and clear");
        }

        static void Identity_()
        {
            string dir = TempFolder("Toradora");
            string ep1 = Path.Combine(dir, "[Witanime.com] TO EP 01 BD-FHD.mp4");
            Touch(ep1);
            int posts = 0;
            string skipUrl = null;
            var store = new AnimeFolderStore(Path.Combine(sandbox, "id-folders.ini"));
            var svc = new AniSkipService(Path.Combine(sandbox, "id-aniskip.ini"))
            {
                Folders = store,
                PostOverride = (url, body, ct) => { posts++; return ToradoraAniList; },
                FetchOverride = (url, ct) => { if (url.Contains("aniskip.com")) { skipUrl = url; return SkipJson; } return null; },
            };
            var r = svc.LookupFullAsync(ep1, 1420, CancellationToken.None).GetAwaiter().GetResult();
            Ok(r.Segments.Count == 2 && r.Identity.Match?.MalId == 4224 && r.Identity.Failure == IdFailure.None, "TO EP 01 in a Toradora folder finds the skip times");
            Ok(store.Get(dir)?.Anime?.CoverUrl != null, "the match and its cover are kept with the folder");

            // a hand-picked anime wins over the filename and the cache, without asking AniList
            var picked = new JikanCandidate { AniListId = 1, MalId = 777, Title = "Picked By Hand" };
            svc.Override(dir, picked);
            svc.PostOverride = (u, b, c) => throw new Exception("must not search");
            var r2 = svc.LookupFullAsync(ep1, 1420, CancellationToken.None).GetAwaiter().GetResult();
            Ok(r2.Identity.Manual && skipUrl.Contains("/777/1"), "manual pick is used for AniSkip");
            var reload = new AniSkipService(Path.Combine(sandbox, "id-aniskip.ini")) { FetchOverride = (u, c) => u.Contains("aniskip.com") ? SkipJson : null, PostOverride = (u, b, c) => null };
            reload.LookupAsync(ep1, 1420, CancellationToken.None).GetAwaiter().GetResult();
            Ok(skipUrl.Contains("/777/1"), "the manual pick replaced the cached title entry too");

            // Reset match forgets both, so Blend looks it up again
            svc.ResetMatch(dir);
            svc.PostOverride = (u, b, c) => { posts++; return ToradoraAniList; };
            int before = posts;
            var r3 = svc.LookupFullAsync(ep1, 1420, CancellationToken.None).GetAwaiter().GetResult();
            Ok(posts > before && r3.Identity.Match.MalId == 4224 && !r3.Identity.Manual, "after Reset the lookup runs again");

            // no confident match -> NeedsIdentifying, folder listed as Not recognized
            string odd = TempFolder("Some Unknown Show");
            string f2 = Path.Combine(odd, "7272_08_FHD.mkv");
            Touch(f2);
            var miss = new AniSkipService(null)
            {
                Folders = store,
                PostOverride = (u, b, c) => "{\"data\":{\"Page\":{\"media\":[]}}}",
                FetchOverride = (u, c) => u.Contains("jikan") ? "{\"data\":[]}" : null,
            };
            var m = miss.ResolveAsync(f2, CancellationToken.None).GetAwaiter().GetResult();
            Ok(m.Failure == IdFailure.NoMatch && m.NeedsIdentifying, "no confident match asks to identify");
            Ok(store.Get(odd) != null && store.Get(odd).Anime == null, "and the folder shows as Not recognized");
            // offline never asks
            var off = new AniSkipService(null) { PostOverride = (u, b, c) => null, FetchOverride = (u, c) => null };
            var o = off.ResolveAsync(Path.Combine(dir, "Toradora - 02.mkv"), CancellationToken.None).GetAwaiter().GetResult();
            Ok(o.Failure == IdFailure.Offline && !o.NeedsIdentifying, "offline is not an identification failure");
            // identified fine but AniSkip has no data (new weekly show): no pop-up
            var nodata = new AniSkipService(null) { PostOverride = (u, b, c) => ToradoraAniList, FetchOverride = (u, c) => u.Contains("aniskip") ? "{\"found\":false,\"results\":[]}" : null };
            var nd = nodata.LookupFullAsync(Path.Combine(dir, "Toradora - 03.mkv"), 1420, CancellationToken.None).GetAwaiter().GetResult();
            Ok(nd.NoData && !nd.Identity.NeedsIdentifying, "no AniSkip data is not an identification failure");
            // no episode number with an automatic match: renaming would help
            var noEp = nodata.ResolveAsync(Path.Combine(dir, "Toradora.mkv"), CancellationToken.None).GetAwaiter().GetResult();
            Ok(noEp.Failure == IdFailure.NoEpisode && noEp.NeedsIdentifying, "no episode number counts as an identification failure");
        }

        static void Rename_()
        {
            // every format reads back through Blend's own parser, with the season from season 2 on
            foreach (var f in EpisodeRename.Formats)
                foreach (int pad in new[] { 2, 3 })
                {
                    var p1 = AniSkipService.ParseFileName(EpisodeRename.Stem("Toradora!", f, 5, pad) + ".mkv");
                    Ok(p1.Title == "Toradora!" && p1.Episode == 5 && (p1.Season ?? 1) == 1, EpisodeRename.Label(f) + " pad " + pad + " reads back (" + EpisodeRename.Stem("Toradora!", f, 5, pad) + ")");
                    string s2 = EpisodeRename.Stem("Mission: Yozakura Family Season 2", f, 8, pad);
                    var p2 = AniSkipService.ParseFileName(s2 + ".mkv");
                    Ok(p2.Title == "Mission Yozakura Family" && p2.Season == 2 && p2.Episode == 8, EpisodeRename.Label(f) + " season 2 reads back (" + s2 + ")");
                    string s3 = EpisodeRename.Stem("Mission: Yozakura Family Season 2 Part 2", f, 8, pad);
                    var p3 = AniSkipService.ParseFileName(s3 + ".mkv");
                    Ok(p3.Season == 2 && p3.Part == 2 && p3.Episode == 8, EpisodeRename.Label(f) + " season 2 part 2 reads back (" + s3 + ")");
                }
            Eq("Toradora - 01", EpisodeRename.Stem("Toradora", NameFormat.Dash, 1, 2), "Title - 01");
            Eq("Toradora S01E01", EpisodeRename.Stem("Toradora", NameFormat.SxE, 1, 2), "Title S01E01");
            Eq("Toradora - S01E01", EpisodeRename.Stem("Toradora", NameFormat.DashSxE, 1, 2), "Title - S01E01");
            Eq("Toradora EP 01", EpisodeRename.Stem("Toradora", NameFormat.Ep, 1, 2), "Title EP 01");
            Eq("Toradora - Episode 001", EpisodeRename.Stem("Toradora", NameFormat.Episode, 1, 3), "Title - Episode 001");
            Eq("Mission Yozakura Family S02 - 08", EpisodeRename.Stem("Mission: Yozakura Family Season 2", NameFormat.Dash, 8, 2), "season 2 is added to formats without one");
            Eq(NameFormat.DashSxE, EpisodeRename.Parse("dashsxe"), "format key round-trips");

            // ---- a real folder: mixed formats, upper-case extension, subtitles, a duplicate and a stray
            string dir = TempFolder("Yozakura S2");
            Touch(Path.Combine(dir, "7272_08_FHD.MKV"), 1000);
            Touch(Path.Combine(dir, "7272_08_FHD.en.srt"));
            Touch(Path.Combine(dir, "7272_08_FHD.ass"));
            Touch(Path.Combine(dir, "7272_09_FHD.mp4"), 900);
            Touch(Path.Combine(dir, "7272_09_FHD.avi"));
            Touch(Path.Combine(dir, "extras.mkv"));
            Touch(Path.Combine(dir, "7272_10_FHD.webm"), 800);
            var videos = EpisodeRename.Videos(dir);
            var rows = EpisodeRename.Plan(videos, "Mission: Yozakura Family Season 2", NameFormat.Dash, 2);
            RenameRow Row(string name) => rows.First(r => Path.GetFileName(r.OldPath) == name);
            var r8 = Row("7272_08_FHD.MKV");
            Eq("Mission Yozakura Family S02 - 08.MKV", Path.GetFileName(r8.NewPath), "keeps the extension and its case");
            Ok(r8.Subs.Count == 2 && r8.Subs.Any(x => x.Value.EndsWith("S02 - 08.en.srt")) && r8.Subs.Any(x => x.Value.EndsWith("S02 - 08.ass")), "companion subtitles follow, language tag kept");
            Ok(Row("7272_09_FHD.mp4").Flag == RenameFlag.Duplicate && Row("7272_09_FHD.avi").Flag == RenameFlag.Duplicate, "same episode in two formats: both flagged");
            Eq(RenameFlag.NoEpisode, Row("extras.mkv").Flag, "no episode number: flagged");
            var blocked = EpisodeRename.Plan(videos, "Mission: Yozakura Family Season 2", NameFormat.Dash, 2, p => p.EndsWith("S02 - 10.webm"));
            Eq(RenameFlag.Exists, blocked.First(r => r.OldPath.EndsWith("7272_10_FHD.webm")).Flag, "a target that exists: flagged, never overwritten");
            var sxe = EpisodeRename.Plan(videos, "Mission: Yozakura Family Season 2", NameFormat.SxE, 3);
            Ok(sxe.Where(r => r.Flag == RenameFlag.None).All(r => Path.GetFileName(r.NewPath).Contains("S02E0")), "one click: every episode gets the new format");

            // resume and watched ticks move with the file
            var resume = new ResumeStore();
            resume.Load(Path.Combine(sandbox, "rename-resume.ini"));
            resume.RecordProgress(r8.OldPath, 300, 1420, null);
            string undo = Path.Combine(sandbox, "rename-undo.txt");
            using (File.Open(Path.Combine(dir, "7272_08_FHD.ass"), FileMode.Open, FileAccess.Read, FileShare.Read))   // a locked subtitle
                EpisodeRename.Apply(rows, resume.MovePath, undo);
            Ok(File.Exists(r8.NewPath) && !File.Exists(r8.OldPath), "renamed");
            Ok(r8.Done && r8.Result.Contains("1 subtitle"), "a locked subtitle is reported, the video still renamed (" + r8.Result + ")");
            Ok(File.Exists(Path.Combine(dir, "Mission Yozakura Family S02 - 08.en.srt")), "the free subtitle renamed");
            Ok(File.Exists(Path.Combine(dir, "7272_09_FHD.mp4")) && File.Exists(Path.Combine(dir, "extras.mkv")), "flagged files untouched");
            Eq(300.0, resume.GetPosition(r8.NewPath), "resume spot follows the rename");

            // a file in use: its own result, the batch goes on
            string dir2 = TempFolder("Locked");
            Touch(Path.Combine(dir2, "Show - 01.mkv")); Touch(Path.Combine(dir2, "Show - 02.mkv"));
            var rows2 = EpisodeRename.Plan(EpisodeRename.Videos(dir2), "Show", NameFormat.SxE, 2);
            using (File.Open(Path.Combine(dir2, "Show - 01.mkv"), FileMode.Open, FileAccess.Read, FileShare.Read))
                EpisodeRename.Apply(rows2, null, Path.Combine(sandbox, "undo2.txt"));
            Ok(!rows2[0].Done && rows2[0].Result.Contains("In use") && rows2[1].Done, "a locked file gets its own result (" + rows2[0].Result + ")");

            // undo puts names, subtitles and resume back
            int backCount = EpisodeRename.Undo(undo, resume.MovePath, out int failed);
            Ok(backCount == 2 && failed == 0 && File.Exists(r8.OldPath) && File.Exists(Path.Combine(dir, "7272_08_FHD.en.srt")), "undo puts the names back");
            Eq(300.0, resume.GetPosition(r8.OldPath), "undo moves the resume spot back");
            Ok(!EpisodeRename.CanUndo(undo), "undo is used once");
        }

        static void Discord_()
        {
            string cover = "https://s4.anilist.co/file/anilistcdn/media/anime/cover/large/toradora.jpg";
            string j = DiscordRpc.BuildActivityJson(1, "Toradora!", 5, false, 60, 1700000060, "n", cover);
            Ok(j.Contains("\"large_image\":\"" + cover + "\"") && j.Contains("\"small_image\":\"blend_logo\"") && j.Contains("\"large_text\":\"Ep 5\""), "poster as the big picture, Blend logo small");
            string plain = DiscordRpc.BuildActivityJson(1, "Toradora!", 5, false, 60, 1700000060, "n");
            Ok(plain.Contains("\"large_image\":\"blend_logo\"") && !plain.Contains("small_image"), "no cover: the Blend logo as before");
            Ok(DiscordRpc.PosterUrl("http://x/a.jpg") == null && DiscordRpc.PosterUrl("https://x/\"a.jpg") == null && DiscordRpc.PosterUrl(cover) == cover, "only clean https links are sent");
        }

        sealed class FakeList
        {
            public Dictionary<int, ListEntry> Entries = new Dictionary<int, ListEntry>();
            public bool Online = true;
            public List<string> Bodies = new List<string>();

            // a tiny AniList: answers the Media query, SaveMediaListEntry and DeleteMediaListEntry
            public string AniList(string method, string url, string body, string auth)
            {
                if (!Online) return null;
                Bodies.Add(body);
                var vars = MiniJson.Obj(MiniJson.Parse(body) as Dictionary<string, object>, "variables");
                int id = (int)MiniJson.Num(vars, "id");
                if (body.Contains("DeleteMediaListEntry")) { Entries.Remove(Entries.First(e => e.Value.EntryId == id).Key); return "{\"data\":{\"DeleteMediaListEntry\":{\"deleted\":true}}}"; }
                if (body.Contains("SaveMediaListEntry"))
                {
                    var e = new ListEntry { Progress = (int)MiniJson.Num(vars, "p"), Status = MiniJson.Str(vars, "s"), EntryId = 500 + id };
                    Entries[id] = e;
                    return "{\"data\":{\"SaveMediaListEntry\":{\"id\":" + e.EntryId + ",\"progress\":" + e.Progress + ",\"status\":\"" + e.Status + "\"}}}";
                }
                return Entries.TryGetValue(id, out var x)
                    ? "{\"data\":{\"Media\":{\"mediaListEntry\":{\"id\":" + x.EntryId + ",\"progress\":" + x.Progress + ",\"status\":\"" + x.Status + "\"}}}}"
                    : "{\"data\":{\"Media\":{\"mediaListEntry\":null}}}";
            }
        }

        static void Trackers_()
        {
            // ---- when to sync
            var st = new Settings { TrackWhen = "percent", TrackPercent = 80, TrackMinMinutes = 3 };
            Ok(!TrackerSync.Due(st, 1000, 1440, 600, null, false) && TrackerSync.Due(st, 1160, 1440, 600, null, false), "after 80%");
            Ok(!TrackerSync.Due(st, 1300, 1440, 60, null, false), "skipping through doesn't count (minimum watch time)");
            st.TrackWhen = "outro";
            Ok(!TrackerSync.Due(st, 1200, 1440, 600, 1300, false) && TrackerSync.Due(st, 1300, 1440, 600, 1300, false), "when the outro starts");
            st.TrackWhen = "end";
            Ok(!TrackerSync.Due(st, 1400, 1440, 600, null, false) && TrackerSync.Due(st, 1400, 1440, 600, null, true), "at the end of the file");
            st.TrackWhen = "manual";
            Ok(!TrackerSync.Due(st, 1440, 1440, 1440, null, true), "manual never syncs on its own");
            Ok(TrackerSync.StatusFor(25, 25) == "completed" && TrackerSync.StatusFor(5, 25) == "watching" && TrackerSync.StatusFor(5, null) == "watching", "Completed on the last episode");
            Ok(!TrackerSync.ShouldUpdate(new ListEntry { Progress = 7 }, 5) && TrackerSync.ShouldUpdate(new ListEntry { Progress = 4 }, 5) && TrackerSync.ShouldUpdate(null, 1), "forward only");

            // ---- tokens: DPAPI, this user only
            string vaultFile = Path.Combine(sandbox, "trackers.dat");
            var vault = new TokenVault(vaultFile);
            vault.Set("anilist", new TrackerToken { Access = "secret-token-123" });
            Ok(!File.ReadAllText(vaultFile).Contains("secret-token-123"), "the token file is encrypted");
            Eq("secret-token-123", new TokenVault(vaultFile).Get("anilist")?.Access, "and reads back");

            // ---- syncing against a fake AniList
            var list = new FakeList();
            var sync = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "trackqueue.ini")) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "sync-folders.ini")) };
            sync.Get("anilist").Http = list.AniList;
            sync.Get("mal").Http = (m, u, b, a) => throw new Exception("MAL isn't connected");
            Ok(sync.AnyOn && sync.Active.Single().Site == "anilist", "only connected sites sync");
            var tora = AniSkipService.ParseAniListResults(ToradoraAniList)[0];
            var o1 = sync.SyncAsync(tora, 5, @"C:\Anime\Toradora", CancellationToken.None).GetAwaiter().GetResult();
            Ok(o1.Changes.Count == 1 && list.Entries[4224].Progress == 5 && list.Entries[4224].Status == "CURRENT", "first sync adds ep 5 as Watching");
            var o2 = sync.SyncAsync(tora, 3, @"C:\Anime\Toradora", CancellationToken.None).GetAwaiter().GetResult();
            Ok(o2.Changes.Count == 0 && o2.Already.Count == 1 && list.Entries[4224].Progress == 5, "never moves backward");
            sync.SyncAsync(tora, 25, @"C:\Anime\Toradora", CancellationToken.None).GetAwaiter().GetResult();
            Eq("COMPLETED", list.Entries[4224].Status, "the last episode marks Completed");
            var o3 = sync.SyncAsync(new JikanCandidate { AniListId = 77, MalId = 0, Episodes = 12 }, 2, @"C:\Anime\Other", CancellationToken.None).GetAwaiter().GetResult();
            sync.UndoAsync(o3, CancellationToken.None).GetAwaiter().GetResult();
            Ok(!list.Entries.ContainsKey(77), "Undo takes off an anime Blend added");
            list.Entries[88] = new ListEntry { Progress = 3, Status = "CURRENT", EntryId = 588 };
            var o4 = sync.SyncAsync(new JikanCandidate { AniListId = 88, Episodes = 12 }, 4, @"C:\Anime\Eighty", CancellationToken.None).GetAwaiter().GetResult();
            sync.UndoAsync(o4, CancellationToken.None).GetAwaiter().GetResult();
            Eq(3, list.Entries[88].Progress, "Undo puts the old progress back");
            Eq(4, sync.Folders.SyncedFrom(@"C:\Anime\Eighty").Single().MaxEp, "sync marks the folder");

            // offline: queued, sent later, still forward only
            list.Online = false;
            var o5 = sync.SyncAsync(new JikanCandidate { AniListId = 99, Episodes = 12 }, 6, @"C:\Anime\Q", CancellationToken.None).GetAwaiter().GetResult();
            Ok(o5.Queued.Count == 1 && sync.QueuedCount == 1, "offline updates wait in the queue");
            list.Online = true;
            Eq(1, sync.FlushQueueAsync(CancellationToken.None).GetAwaiter().GetResult(), "and go out when back online");
            Ok(list.Entries[99].Progress == 6 && sync.QueuedCount == 0, "queue sent and emptied");

            // changing the match after syncing: old anime back as it was, progress moved to the new one
            list.Entries[4224] = new ListEntry { Progress = 5, Status = "CURRENT", EntryId = 4724 };
            var marks = new List<SyncMark> { new SyncMark { Site = "anilist", MediaId = 4224, Before = 2, MaxEp = 5 } };
            sync.MoveProgressAsync(marks, new JikanCandidate { AniListId = 555, Episodes = 12 }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(list.Entries[4224].Progress == 2 && list.Entries[555].Progress == 5, "Fix matches can move progress to the right anime");

            // MAL sign-in pieces
            Eq("abc123", MalTracker.CodeFrom("http://localhost/?code=abc123&state=blend"), "the code from the pasted address");
            Eq("abc123", MalTracker.CodeFrom("abc123"), "or the bare code");
            Ok(MalTracker.CodeFrom("http://localhost/?error=denied") == null, "no code, no sign-in");
            string v = MalTracker.NewVerifier();
            Ok(v.Length >= 43 && v.Length <= 128 && v.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'), "PKCE verifier is valid");
            var mal = new MalTracker { Vault = vault, ClientId = "cid" };
            vault.Set("mal", new TrackerToken { Access = "t", Refresh = "r", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 86400 });
            string sent = null;
            mal.Http = (m, u, b, a) =>
            {
                if (m == "GET") return "{\"id\":4224,\"my_list_status\":{\"status\":\"watching\",\"num_episodes_watched\":2}}";
                sent = m + " " + u + " " + b; return "{\"status\":\"watching\",\"num_episodes_watched\":3}";
            };
            Eq(2, mal.GetAsync(4224, CancellationToken.None).GetAwaiter().GetResult().Progress, "MAL list status reads");
            mal.SetAsync(4224, 3, "watching", CancellationToken.None).GetAwaiter().GetResult();
            Ok(sent.StartsWith("PATCH https://api.myanimelist.net/v2/anime/4224/my_list_status") && sent.Contains("num_watched_episodes=3") && sent.Contains("status=watching"), "MAL update is a PATCH with the episode count");
            vault.Set("mal", null);
            vault.Set("anilist", null);
            Ok(!File.Exists(vaultFile), "disconnecting everything leaves no token file");

            MalStartPrompt_();
        }

        static void MalStartPrompt_()
        {
            // ---- decision logic for all MAL states
            Eq(MalStartPromptKind.SetRewatching, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "completed", Progress = 25, IsRewatching = false }), "completed + not rewatching -> prompt SetRewatching");
            Eq(MalStartPromptKind.None, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "completed", Progress = 25, IsRewatching = true }), "completed + already rewatching -> no prompt");
            Eq(MalStartPromptKind.SetWatching, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "planning", Progress = 0, IsRewatching = false }), "plan_to_watch -> prompt SetWatching");
            Eq(MalStartPromptKind.AddWatching, TrackerSync.DecideMalStartPrompt(null), "not in MAL list -> prompt AddWatching");
            Eq(MalStartPromptKind.None, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "watching", Progress = 3, IsRewatching = false }), "already watching -> no prompt");
            Eq(MalStartPromptKind.None, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "watching", Progress = 3, IsRewatching = true }), "watching + rewatching -> no prompt");
            Eq(MalStartPromptKind.None, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "paused", Progress = 4, IsRewatching = false }), "on_hold -> no prompt");
            Eq(MalStartPromptKind.None, TrackerSync.DecideMalStartPrompt(new ListEntry { Status = "dropped", Progress = 2, IsRewatching = false }), "dropped -> no prompt");

            // ---- MAL API parsing of is_rewatching & PATCH payloads + offline/disabled guards
            string vf = Path.Combine(sandbox, "mal-prompt-tokens.dat");
            var vault = new TokenVault(vf);
            vault.Set("mal", new TrackerToken { Access = "tok", Refresh = "ref", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 86400 });
            var st = new Settings { TrackMal = true, TrackAniList = false };
            var sync = new TrackerSync(st, vault, Path.Combine(sandbox, "mal-prompt-queue.ini"));
            var mal = (MalTracker)sync.Get("mal");
            mal.ClientId = "cid";

            var responses = new Dictionary<int, string>
            {
                [101] = "{\"id\":101,\"my_list_status\":{\"status\":\"completed\",\"num_episodes_watched\":25,\"is_rewatching\":false}}",
                [102] = "{\"id\":102,\"my_list_status\":{\"status\":\"completed\",\"num_episodes_watched\":25,\"is_rewatching\":true}}",
                [103] = "{\"id\":103,\"my_list_status\":{\"status\":\"plan_to_watch\",\"num_episodes_watched\":0,\"is_rewatching\":false}}",
                [104] = "{\"id\":104}",
                [105] = "{\"id\":105,\"my_list_status\":{\"status\":\"watching\",\"num_episodes_watched\":5,\"is_rewatching\":false}}",
                [106] = "{\"id\":106,\"my_list_status\":{\"status\":\"on_hold\",\"num_episodes_watched\":4,\"is_rewatching\":false}}",
                [107] = "{\"id\":107,\"my_list_status\":{\"status\":\"dropped\",\"num_episodes_watched\":1,\"is_rewatching\":false}}",
            };
            var patches = new List<string>();
            bool online = true;
            mal.Http = (m, u, b, a) =>
            {
                if (!online) return null;
                if (m == "GET")
                {
                    foreach (var kv in responses)
                        if (u.Contains("/anime/" + kv.Key + "?")) return kv.Value;
                    return "{\"id\":0}";
                }
                patches.Add(m + " " + u + " " + b);
                return "{\"status\":\"watching\",\"num_episodes_watched\":0,\"is_rewatching\":true}";
            };

            var p101 = sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 101, Title = "Toradora!" }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(p101 != null && p101.Kind == MalStartPromptKind.SetRewatching && p101.ActionLabel == "Set to Rewatching", "MAL completed + !rewatching yields SetRewatching prompt");
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 102, Title = "Show 2" }, CancellationToken.None).GetAwaiter().GetResult() == null, "MAL completed + is_rewatching=true yields no prompt");
            var p103 = sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 103, Title = "Frieren" }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(p103 != null && p103.Kind == MalStartPromptKind.SetWatching && p103.ActionLabel == "Set to Watching", "MAL plan_to_watch yields SetWatching prompt");
            var p104 = sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 104, Title = "Bocchi" }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(p104 != null && p104.Kind == MalStartPromptKind.AddWatching && p104.ActionLabel == "Add to Watching", "MAL not in list yields AddWatching prompt");
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 105, Title = "Show 5" }, CancellationToken.None).GetAwaiter().GetResult() == null, "MAL watching yields no prompt");
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 106, Title = "Show 6" }, CancellationToken.None).GetAwaiter().GetResult() == null, "MAL on_hold yields no prompt");
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 107, Title = "Show 7" }, CancellationToken.None).GetAwaiter().GetResult() == null, "MAL dropped yields no prompt");
            Eq(0, patches.Count, "checking status never sends a MAL PATCH before confirmation");

            // offline silently returns null without throwing
            online = false;
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 101, Title = "Toradora!" }, CancellationToken.None).GetAwaiter().GetResult() == null, "offline MAL check returns null silently");
            online = true;

            // TrackMal disabled returns null
            st.TrackMal = false;
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 101, Title = "Toradora!" }, CancellationToken.None).GetAwaiter().GetResult() == null, "TrackMal off yields no prompt");
            st.TrackMal = true;

            // ---- session deduplication
            Ok(sync.TryMarkMalPrompted(101), "first prompt marks anime id 101");
            Ok(!sync.TryMarkMalPrompted(101), "second mark for same anime id 101 is rejected");
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 101, Title = "Toradora!" }, CancellationToken.None).GetAwaiter().GetResult() == null, "already prompted anime id 101 is skipped this session");
            Ok(sync.CheckMalStartPromptAsync(new JikanCandidate { MalId = 103, Title = "Frieren" }, CancellationToken.None).GetAwaiter().GetResult() != null, "different anime id 103 still prompts in same session");

            // ---- confirmed vs dismissed / timed out
            // confirm sends PATCH with is_rewatching=true for SetRewatching
            string err1 = sync.ApplyMalStartPromptAsync(p101, CancellationToken.None).GetAwaiter().GetResult();
            Ok(err1 == null && patches.Count == 1 && patches[0].Contains("/anime/101/my_list_status") && patches[0].Contains("is_rewatching=true"), "confirming SetRewatching sends MAL PATCH with is_rewatching=true");
            string err3 = sync.ApplyMalStartPromptAsync(p103, CancellationToken.None).GetAwaiter().GetResult();
            Ok(err3 == null && patches.Count == 2 && patches[1].Contains("/anime/103/my_list_status") && patches[1].Contains("status=watching"), "confirming SetWatching sends MAL PATCH with status=watching");

            // Toast confirm vs dismiss vs timeout behavior & DPI layout
            int confirmCalls = 0, dismissCalls = 0;
            using (var toast = new Toast(1.5f, clickable: true))
            {
                toast.Prepare(p101.Message, p101.ActionLabel, () => confirmCalls++, "No", () => dismissCalls++);
                Ok(!toast.ActionRect.IsEmpty && !toast.DismissRect.IsEmpty && !toast.ActionRect.IntersectsWith(toast.DismissRect), "confirmation toast lays out non-overlapping confirm and dismiss buttons at 1.5x DPI");
                Ok(toast.ClientRectangle.Contains(toast.ActionRect) && toast.ClientRectangle.Contains(toast.DismissRect), "both buttons fit inside toast bounds");
                toast.DismissAction_();
                Ok(confirmCalls == 0 && dismissCalls == 1, "clicking No dismisses without calling confirm");

                toast.Prepare(p103.Message, p103.ActionLabel, () => confirmCalls++, "No", () => dismissCalls++);
                toast.Dismiss();
                Ok(confirmCalls == 0 && dismissCalls == 1, "timeout dismiss never calls confirm");

                toast.Prepare(p104.Message, p104.ActionLabel, () => confirmCalls++, "No", () => dismissCalls++);
                toast.Invoke_();
                Ok(confirmCalls == 1 && dismissCalls == 1, "clicking confirm runs the confirm action only");
            }

            vault.Set("mal", null);
        }

        static void AnimeSettings_()
        {
            var def = new Settings();
            Ok(!def.AniSkipAsk && !def.FolderMenu && !def.DiscordPoster, "pop-up, folder menu and poster are off by default");
            string f = Path.Combine(sandbox, "anime-settings.ini");
            var s = new Settings { AniSkipAsk = true, RenameFormat = NameFormat.Episode, RenamePad = 3, FolderMenu = true, DiscordPoster = true, TrackWhen = "outro", TrackPercent = 90, TrackMinMinutes = 5, TrackWatching = true, TrackMal = false, AniListClientId = "123", MalClientId = "abc" };
            s.Save(f);
            var b = Settings.Load(f);
            Ok(b.AniSkipAsk && b.RenameFormat == NameFormat.Episode && b.RenamePad == 3 && b.FolderMenu && b.DiscordPoster && b.TrackWhen == "outro" && b.TrackPercent == 90
                && b.TrackMinMinutes == 5 && b.TrackWatching && !b.TrackMal && b.TrackAniList && b.AniListClientId == "123" && b.MalClientId == "abc", "the new settings survive a restart");
            Ok(File.ReadAllText(f).Contains("aniskipask=1"), "stored next to aniskip= in settings.ini");
            var bad = new Settings { RenamePad = 7, TrackPercent = 5, TrackWhen = "nonsense" };
            bad.Clamp();
            Ok(bad.RenamePad == 2 && bad.TrackPercent == 50 && bad.TrackWhen == "percent", "bad values clamp");

            // folder right-click menu: per-user, removed completely when off (sandboxed registry)
            string exe = @"C:\Apps\Blend\Blend.exe";
            FileAssoc.SetFolderMenu(exe, true);
            Eq("\"" + exe + "\" --rename \"%1\"", FileAssoc.FolderMenuCommand(), "on: the folder menu runs Blend --rename");
            FileAssoc.SetFolderMenu(exe, false);
            Ok(FileAssoc.FolderMenuCommand() == null, "off: the entry is gone");
            using (var k = Registry.CurrentUser.OpenSubKey(FileAssoc.Root + @"\Classes\Directory")) Ok(k == null, "off leaves nothing behind");
        }

        // the picker window: format choices rebuild every row at once; the pop-up's choices
        static void AnimeWindow_()
        {
            string dir = TempFolder("Picker");
            Touch(Path.Combine(dir, "TO EP 01.mkv")); Touch(Path.Combine(dir, "TO EP 02.MP4")); Touch(Path.Combine(dir, "notes.mkv"));
            var st = new Settings();
            var svc = new AniSkipService(null) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "picker-folders.ini")), PostOverride = (u, b, c) => null };
            var tora = AniSkipService.ParseAniListResults(ToradoraAniList)[0];
            using (var f = new AnimePickerForm(1f, svc, st, dir, PickerMode.Rename))
            {
                f.SetResultsForTest(new List<JikanCandidate> { tora }, 0);
                Ok(f.TitleText == "Toradora!", "picking fills the title");
                Ok(f.Rows.Count == 3 && f.Rows.Count(r => r.Flag == RenameFlag.None) == 2, "preview lists every video");
                Ok(f.Rows.Any(r => r.NewPath != null && r.NewPath.EndsWith("Toradora! - 02.MP4")), "preview shows the new name with the original extension");
                f.SetFormatForTest(NameFormat.SxE);
                Ok(f.Rows.Where(r => r.Flag == RenameFlag.None).All(r => r.NewPath.Contains("S01E")), "one click changes every episode's format");
                Eq(NameFormat.SxE, Settings.Load().RenameFormat, "the last format becomes the default");
                f.TitleText = "Toradora";
                Ok(f.Rows.Where(r => r.Flag == RenameFlag.None).All(r => Path.GetFileName(r.NewPath).StartsWith("Toradora S01E")), "an edited title applies to every episode");
                Ok(File.Exists(Path.Combine(dir, "TO EP 01.mkv")), "nothing renamed before Confirm");
            }
            using (var f = new AnimePickerForm(1f, svc, st, dir, PickerMode.Ask))
            {
                var texts = f.ButtonTexts.ToList();
                Ok(texts.Contains("Rename all episodes in this folder") && texts.Contains("Just remember this folder is this anime") && texts.Contains("Not now") && texts.Contains("Don't ask again for this folder"), "the pop-up's four choices");
                var _h = f.Handle;
                Eq(4, f.FullyShownButtonsForTest().Count(), "all four choices fit in the pop-up, none cut off (" + string.Join(", ", f.FullyShownButtonsForTest()) + ")");
                f.SetResultsForTest(new List<JikanCandidate> { tora }, 0);
                f.PressForTest("Just remember this folder is this anime");
                Ok(f.Choice == PickerChoice.Remember && svc.Folders.Get(dir).Manual && svc.Folders.Get(dir).Anime.MalId == 4224, "remember: the folder is this anime, no renaming");
                Ok(File.Exists(Path.Combine(dir, "TO EP 01.mkv")), "and no file was touched");
            }
            using (var f = new AnimePickerForm(1f, svc, st, dir, PickerMode.Ask))
            {
                f.PressForTest("Don't ask again for this folder");
                Ok(f.Choice == PickerChoice.NoAsk && svc.Folders.IsNoAsk(dir), "don't ask again is remembered per folder");
            }
            AskThroughPlayback_();
            MalPromptThroughPlayback_();
            FolderPicker_();
        }

        // round 2 item 3: the modern Explorer folder picker everywhere Blend asks for a folder
        static void FolderPicker_()
        {
            Ok((FolderPicker.ModernOptionsForTest() & 0x20) != 0, "the Explorer dialog takes the pick-folders option (COM layout is right)");
            string a = TempFolder("Pick A"), b = TempFolder("Pick B"), empty = TempFolder("Pick Empty");
            Touch(Path.Combine(a, "Show - 01.mkv")); Touch(Path.Combine(b, "Other - 01.mkv")); Touch(Path.Combine(b, "Other - 02.mkv"));
            var st = new Settings { LastFolder = b };
            var svc = new AniSkipService(null) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "pick-folders.ini")), PostOverride = (u, x, c) => null };
            string startSeen = null, shown = null;
            FolderPicker.TestPick = (title, start) => { startSeen = start; return a; };
            try
            {
                using (var sf = new SettingsForm(1f, st, () => false, _ => { }, () => { }) { Anime = svc, StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
                {
                    sf.PickerShownForTest = (folder, mode) => shown = folder + "|" + mode;
                    sf.Press("renamefolder");
                    Eq(b, startSeen, "Rename a folder: the picker opens at the last folder used");
                    Eq(a + "|" + PickerMode.Rename, shown, "and the picked folder opens in the rename window");
                    Eq(a, st.LastFolder, "the picked folder is remembered");
                    shown = null;
                    sf.Press("fm:add");
                    Eq(a + "|" + PickerMode.Pick, shown, "Fix matches > Add folder uses the same picker");
                }
            }
            finally { FolderPicker.TestPick = null; }

            using (var f = new AnimePickerForm(1f, svc, st, a, PickerMode.Rename))
            {
                Ok(!f.DropPath(empty), "a dropped folder with no videos is refused");
                Eq(a, f.Folder, "and the window keeps its folder");
                Ok(f.DropPath(Path.Combine(b, "Other - 02.mkv")) && f.Folder == b, "a dropped file means its folder");
                Ok(f.DropPath(a) && f.Folder == a, "a dropped folder replaces the folder");
            }
            using (var f = new AnimePickerForm(1f, svc, st, a, PickerMode.Pick))
                Ok(!f.DropPath(b) && f.Folder == a, "only the rename window takes drops");
        }

        const string DesktopCinderellaAniList = "{\"data\":{\"Page\":{\"media\":[{\"id\":126756,\"idMal\":40686,\"format\":\"MUSIC\",\"episodes\":1,\"seasonYear\":null,\"coverImage\":{\"large\":\"x.png\"},\"title\":{\"romaji\":\"Desktop Cinderella\",\"english\":null,\"native\":\"デスクトップ・シンデレラ\"},\"synonyms\":[]}]}}}";

        // round 2 item 4: the user's real case, Desktop\7272_08_FHD.mp4, through the real playback-start handler
        static void AskThroughPlayback_()
        {
            string dir = TempFolder("Desktop");
            string file = Path.Combine(dir, "7272_08_FHD.mp4");
            Touch(file);
            var st = new Settings { AniSkip = true, AniSkipAsk = true };
            FakePlayer fp = null;
            string asked = null;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                // AniList answers "Desktop" the way the real one did; Jikan finds nothing
                f.AniSkipForTest.PostOverride = (u, b, c) => b.Contains("Desktop") ? DesktopCinderellaAniList : "{\"data\":{\"Page\":{\"media\":[]}}}";
                f.AniSkipForTest.FetchOverride = (u, c) => "{\"data\":[]}";
                f.PickerShownForTest = (folder, mode) => asked = folder + "|" + mode;
                f.Show();
                Pump(80);
                fp.State.Duration = 1420;
                fp.State.Position = 1;
                f.Open(file);
                var w = Stopwatch.StartNew();
                while (asked == null && w.ElapsedMilliseconds < 3000) Pump(20);
                Eq(dir + "|" + PickerMode.Ask, asked, "Desktop\\7272_08_FHD.mp4: the pop-up is asked for through real playback");
                Ok(f.AnimeFoldersForTest.Get(dir)?.Anime == null, "and Desktop is not mapped to a wrong anime");
                string log = File.Exists(Paths.CrashLog) ? File.ReadAllText(Paths.CrashLog) : "";
                Ok(!log.Contains("identify popup:") && !log.Contains(file), "crash.log does not record normal identify info or file paths");
            }
        }

        static void MalPromptThroughPlayback_()
        {
            string dir1 = TempFolder("ToradoraMal");
            string ep1 = Path.Combine(dir1, "Toradora - 01.mkv");
            string ep2 = Path.Combine(dir1, "Toradora - 02.mkv");
            Touch(ep1); Touch(ep2);

            string dir2 = TempFolder("OtherMal");
            string otherEp1 = Path.Combine(dir2, "OtherShow - 01.mkv");
            Touch(otherEp1);

            const string OtherAniList = "{\"data\":{\"Page\":{\"media\":[{\"id\":9001,\"idMal\":9001,\"format\":\"TV\",\"episodes\":12,\"seasonYear\":2024,\"coverImage\":{\"large\":\"https://s4.anilist.co/cover.jpg\"},\"title\":{\"romaji\":\"OtherShow\",\"english\":\"OtherShow\",\"native\":\"OtherShow\"},\"synonyms\":[]}]}}}";

            var st = new Settings { AniSkip = false, TrackMal = true, TrackAniList = false };
            FakePlayer fp = null;
            var patches = new List<string>();
            int gets = 0;

            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                var mal = (MalTracker)f.TrackersForTest.Get("mal");
                mal.Vault.Set("mal", new TrackerToken { Access = "tok", Refresh = "ref", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 86400 });
                mal.Http = (m, u, b, a) =>
                {
                    if (m == "GET")
                    {
                        gets++;
                        if (u.Contains("/anime/4224?"))
                            return "{\"id\":4224,\"my_list_status\":{\"status\":\"completed\",\"num_episodes_watched\":25,\"is_rewatching\":false}}";
                        if (u.Contains("/anime/9001?"))
                            return "{\"id\":9001}";
                        return "{\"id\":0}";
                    }
                    patches.Add(m + " " + u + " " + b);
                    return "{\"status\":\"watching\",\"num_episodes_watched\":0}";
                };
                f.AniSkipForTest.PostOverride = (u, b, c) => b.Contains("OtherShow") ? OtherAniList : ToradoraAniList;
                f.AniSkipForTest.FetchOverride = (u, c) => "{\"data\":[]}";
                f.Show();
                Pump(60);

                // 1) Start Toradora ep 1 -> Completed prompt appears; dismiss with No -> no PATCH sent
                fp.State.Duration = 1420;
                fp.State.Position = 1;
                f.Open(ep1);
                var w = Stopwatch.StartNew();
                while ((f.SkipToastForTest.ActionText != "Set to Rewatching" || !f.SkipToastForTest.Visible) && w.ElapsedMilliseconds < 3000) Pump(20);
                Eq("Set to Rewatching", f.SkipToastForTest.ActionText, "playback start shows Set to Rewatching prompt for completed MAL anime");
                Eq("No", f.SkipToastForTest.DismissText, "prompt includes No dismiss button");
                f.SkipToastForTest.DismissAction_();
                Pump(40);
                Eq(0, patches.Count, "dismissing prompt does not send MAL PATCH");

                // 2) Start Toradora ep 2 in same session -> deduped, no second prompt or GET
                int getsBefore = gets;
                f.Open(ep2);
                Pump(200);
                Eq(getsBefore, gets, "same anime ID is deduped for the rest of the session");
                Ok(!f.SkipToastForTest.Visible, "no duplicate prompt shown for same anime ID");

                // 3) Start a different anime (not on MAL list) -> prompts Add to Watching; confirm sends PATCH
                f.Open(otherEp1);
                w.Restart();
                while ((f.SkipToastForTest.ActionText != "Add to Watching" || !f.SkipToastForTest.Visible) && w.ElapsedMilliseconds < 3000) Pump(20);
                Eq("Add to Watching", f.SkipToastForTest.ActionText, "different anime ID still prompts Add to Watching");
                f.SkipToastForTest.Invoke_();
                w.Restart();
                while (patches.Count == 0 && w.ElapsedMilliseconds < 3000) Pump(20);
                Ok(patches.Count == 1 && patches[0].Contains("/anime/9001/my_list_status") && patches[0].Contains("status=watching"), "confirming Add to Watching sends MAL PATCH");

                mal.Vault.Set("mal", null);
            }
        }
    }
}
