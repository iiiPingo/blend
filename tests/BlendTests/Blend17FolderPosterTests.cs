using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Cover art on the Downloads library's anime folders: matching a folder name to an AniList result, and remembering the answer.
    // No network: the search is a fake that answers with canned results.
    static partial class Test
    {
        static JikanCandidate FolderAnimeResult(string id, string title, string english = null, params string[] synonyms) =>
            new JikanCandidate { Title = title, TitleEnglish = english, CoverUrl = "https://img.example.test/" + id + ".jpg", Synonyms = synonyms.ToList() };

        // the Downloads tab end to end: with the setting on, a folder gets its poster; with it off, nothing is asked
        static void Blend17FolderPostersWindow_()
        {
            string dir = Path.Combine(sandbox, "dl-posters");
            Directory.CreateDirectory(dir);
            foreach (var name in new[] { "Assassination Classroom", "Some Home Video" })
            {
                string d = Path.Combine(dir, name);
                Directory.CreateDirectory(d);
                for (int i = 1; i <= 3; i++) File.WriteAllBytes(Path.Combine(d, "ep" + i + ".mkv"), new byte[16]);
            }
            byte[] png;
            using (var bmp = new System.Drawing.Bitmap(120, 180))
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(new System.Drawing.Rectangle(0, 0, 120, 180), System.Drawing.Color.OrangeRed, System.Drawing.Color.MediumPurple, 70f))
            using (var ms = new MemoryStream())
            {
                g.FillRectangle(br, 0, 0, 120, 180);
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                png = ms.ToArray();
            }
            var ansatsu = FolderAnimeResult("ansatsu", "Ansatsu Kyoushitsu", "Assassination Classroom");
            var searches = new List<string>();
            Func<string, CancellationToken, Task<List<JikanCandidate>>> search = (q, ct) =>
            {
                lock (searches) searches.Add(q);
                return Task.FromResult(q.StartsWith("Assassination") ? new List<JikanCandidate> { ansatsu } : new List<JikanCandidate>());
            };
            foreach (bool on in new[] { false, true })
            {
                var st = new Settings { Streaming = true, StreamDownloadDir = dir, FolderPosters = on };
                using (var sf = new StreamForm(1f, st, new StreamHistory(Path.Combine(sandbox, "fp-history.json"))) { StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(30, 30) })
                {
                    sf.FolderPosterSearch = search;
                    sf.TrackerListForTest.FetchBytesOverride = (u, ct) => Task.FromResult(png);
                    sf.Show();
                    Pump(60);
                    sf.SetTabForTest(StreamTab.Downloads);
                    for (int i = 0; i < 60; i++)
                    {
                        Pump(50);
                        if (on && sf.TrackerListForTest.GetCachedPoster(ansatsu.CoverUrl, true) != null) break;
                    }
                    Pump(60);
                    if (!on)
                    {
                        Eq(0, searches.Count, "with the setting off nothing is looked up");
                        Ok(sf.FolderPostersForTest.Cached("Assassination Classroom") == null, "and no folder has a poster");
                    }
                    else
                    {
                        Eq(ansatsu.CoverUrl, sf.FolderPostersForTest.Cached("Assassination Classroom"), "with it on, a folder with an English name gets its poster's address");
                        var big = sf.TrackerListForTest.GetCachedPoster(ansatsu.CoverUrl, true);
                        Ok(big != null && big.Width == 360 && big.Height == 540, "and the picture is fetched at the sharper size");
                        Ok(sf.TrackerListForTest.GetCachedPoster(ansatsu.CoverUrl) == null, "apart from the small one the lists use");
                        Ok(searches.Contains("Assassination Classroom") && searches.Contains("Some Home Video"), "each folder name was looked up (names only)");
                        Ok(sf.FolderPostersForTest.Cached("Some Home Video") == null, "a folder that matches nothing keeps its icon");

                        // the tile is filled with the poster, not left with black bars at its sides
                        var card = sf.PosterButtonRectForTest("Assassination Classroom");
                        Ok(!card.IsEmpty, "a folder card has a Change poster button");
                        using (var shot = sf.ViewShotForTest())
                        {
                            var tileEdge = shot.GetPixel(card.X, card.Y + card.Height + 12);   // just inside the tile's left edge, below the button
                            Ok(tileEdge.R > 60 || tileEdge.G > 60 || tileEdge.B > 60, "the poster reaches the left edge of the tile");
                        }

                        // pick another anime's poster for the folder: AniList's answer, then the new picture
                        var spin = FolderAnimeResult("spin", "Korosensei Quest", "Koro Sensei Quest");
                        sf.FolderPosterPickerForTest = pk => { pk.SetResultsForTest(new List<JikanCandidate> { spin }, 0); pk.PressForTest("Use this anime"); };
                        sf.ClickForTest(new System.Drawing.Point(card.X + card.Width / 2, card.Y + card.Height / 2));
                        Eq(spin.CoverUrl, sf.FolderPostersForTest.Cached("Assassination Classroom"), "choosing an anime in the window gives the folder that poster");
                        Ok(sf.FolderPostersForTest.Cached("Some Home Video") == null, "and only that folder");
                        sf.FolderPosterPickerForTest = pk => pk.PressForTest("Cancel");
                        sf.ClickForTest(new System.Drawing.Point(card.X + card.Width / 2, card.Y + card.Height / 2));
                        Eq(spin.CoverUrl, sf.FolderPostersForTest.Cached("Assassination Classroom"), "cancelling leaves it as it was");
                        for (int i = 0; i < 40 && sf.TrackerListForTest.GetCachedPoster(spin.CoverUrl, true) == null; i++) Pump(50);
                        Ok(sf.TrackerListForTest.GetCachedPoster(spin.CoverUrl, true) != null, "the chosen poster is fetched and shown");
                        sf.FolderPosterPickerForTest = null;
                    }
                }
            }
        }

        static void Blend17FolderPosters_()
        {
            // a folder name as a title to search for
            Eq("Show Name", FolderPosters.SearchName("[Group] Show_Name (BD 1080p)"), "group and quality tags are dropped, underscores become spaces");
            Eq("Mr Osomatsu", FolderPosters.SearchName("Mr.Osomatsu"), "dots become spaces");
            Eq("3D Kanojo Real Girl", FolderPosters.SearchName("  3D Kanojo   Real Girl "), "spacing is tidied");
            Eq("", FolderPosters.SearchName("[Only a tag]"), "nothing left means nothing to look up");

            // which result is the folder's anime
            var ansatsu = FolderAnimeResult("ansatsu", "Ansatsu Kyoushitsu", "Assassination Classroom");
            var other = FolderAnimeResult("other", "Other Show");
            Eq("ansatsu", FolderPosters.Pick("Assassination Classroom", new[] { other, ansatsu })?.Title == "Ansatsu Kyoushitsu" ? "ansatsu" : "none", "an English folder name matches the English title, whatever its rank");
            Ok(FolderPosters.Pick("ASSASSINATION  classroom!", new[] { ansatsu }) == ansatsu, "case, spacing and punctuation are ignored");
            Ok(FolderPosters.Pick("Ansatsu Kyoushitsu", new[] { ansatsu }) == ansatsu, "the Japanese title matches too");
            var aot = FolderAnimeResult("aot", "Shingeki no Kyojin", "Attack on Titan", "AoT");
            Ok(FolderPosters.Pick("AoT", new[] { aot }) == aot, "a synonym matches");
            var eighty = FolderAnimeResult("eighty", "86: Eighty Six", "86 EIGHTY-SIX");
            Ok(FolderPosters.Pick("86", new[] { eighty }) == eighty, "a short numeric name that starts the top result's title matches");
            Ok(FolderPosters.Pick("One", new[] { FolderAnimeResult("op", "One Piece") }) == null, "a short plain name is not guessed from a longer title");
            Ok(FolderPosters.Pick("Naruto", new[] { FolderAnimeResult("boruto", "Boruto") }) == null, "a different show is never picked");
            Ok(FolderPosters.Pick("Beastars", new[] { other, FolderAnimeResult("bs", "Beastars Season 2") }) == null, "a later result that only starts with the name is not taken");
            Ok(FolderPosters.Pick("Show", new[] { new JikanCandidate { Title = "Show" } }) == null, "a result with no cover is no use");
            Ok(FolderPosters.Pick("Show", null) == null && FolderPosters.Pick("", new[] { ansatsu }) == null, "no results or no name: nothing");

            // asking, remembering, asking again later
            string file = Path.Combine(sandbox, "folderposters-test.ini");
            File.Delete(file);
            var now = DateTime.UtcNow;
            var fp = new FolderPosters(file) { Now = () => now };
            int calls = 0;
            Func<string, CancellationToken, Task<List<JikanCandidate>>> search = (q, ct) => { calls++; return Task.FromResult(new List<JikanCandidate> { other, ansatsu }); };
            Ok(fp.NeedsLookup("Assassination Classroom") && fp.Cached("Assassination Classroom") == null, "a new name is worth asking about");
            Eq("https://img.example.test/ansatsu.jpg", fp.CoverAsync("Assassination Classroom", search, CancellationToken.None).GetAwaiter().GetResult(), "the folder gets its cover");
            Eq(1, calls, "from one search");
            Eq("https://img.example.test/ansatsu.jpg", fp.CoverAsync("assassination_classroom [BD 1080p]", search, CancellationToken.None).GetAwaiter().GetResult(), "the same show under another spelling is answered from memory");
            Eq(1, calls, "with no second search");
            Ok(!fp.NeedsLookup("Assassination Classroom") && fp.Cached("Assassination Classroom") != null, "and is not asked about again");
            var again = new FolderPosters(file);
            Eq("https://img.example.test/ansatsu.jpg", again.Cached("Assassination Classroom"), "the answer survives a restart");

            // AniList can't be reached: nothing is remembered, the next look tries again
            Func<string, CancellationToken, Task<List<JikanCandidate>>> offline = (q, ct) => { calls++; return Task.FromResult<List<JikanCandidate>>(null); };
            Ok(fp.CoverAsync("Beastars", offline, CancellationToken.None).GetAwaiter().GetResult() == null && fp.NeedsLookup("Beastars"), "an unreachable AniList leaves the name to be asked again");

            // nothing matched: remembered, but asked again after a week
            Func<string, CancellationToken, Task<List<JikanCandidate>>> nothing = (q, ct) => { calls++; return Task.FromResult(new List<JikanCandidate>()); };
            Ok(fp.CoverAsync("Some Home Video", nothing, CancellationToken.None).GetAwaiter().GetResult() == null && !fp.NeedsLookup("Some Home Video"), "a name with no match is not asked about again straight away");
            now = now.AddDays(8);
            Ok(fp.NeedsLookup("Some Home Video"), "but is, after a week");

            // no search wired in, or nothing to search for
            Ok(fp.CoverAsync("Beastars", null, CancellationToken.None).GetAwaiter().GetResult() == null, "no search, no cover");
            Ok(!fp.NeedsLookup("[Only a tag]") && !fp.NeedsLookup("x"), "a name too short to search for is left alone");

            // a pick of the user's own replaces the found cover, survives a restart, and ignores a bad address
            fp.Set("Assassination Classroom", "https://img.example.test/other.jpg");
            Eq("https://img.example.test/other.jpg", fp.Cached("Assassination Classroom"), "a chosen poster replaces the found one");
            Eq("https://img.example.test/other.jpg", new FolderPosters(file).Cached("assassination_classroom"), "and is still there after a restart");
            fp.Set("Assassination Classroom", "not a link");
            Eq("https://img.example.test/other.jpg", fp.Cached("Assassination Classroom"), "an address that is not a link is ignored");

            // the setting: off unless turned on, and saved
            string ini = Path.Combine(sandbox, "folderposters-settings.ini");
            var st = new Settings();
            Ok(!st.FolderPosters, "folder posters start off");
            st.FolderPosters = true; st.Save(ini);
            Ok(Settings.Load(ini).FolderPosters, "and are saved and read back when turned on");
        }
    }
}
