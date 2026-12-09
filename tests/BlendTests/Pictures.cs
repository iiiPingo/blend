using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // Offscreen pictures for looking over UI changes. The video is a painted stand-in; the bars and popups are the
    // real controls, placed with the same layout the window uses.
    static partial class Test
    {
        const float Dpi = 1.25f;

        static void Render(string dir)
        {
            Directory.CreateDirectory(dir);
            foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
            {
                Theme.SetMode(mode);
                string t = Theme.ModeName(mode);
                var chapters = new List<double> { 0, 90, 600, 1300 };

                using (var bar = new BottomBar(Dpi) { HasFile = true, Paused = false, Position = 754, Duration = 1440, Volume = 120, Anime4K = Anime4KMode.HQ, Chapters = chapters })
                using (var top = new TopBar(Dpi) { Title = "[Group] Frieren - 12 (BD 1080p).mkv" })
                {
                    top.HoverForTest("settings");
                    Scene(dir, t + "-player.png", new Size(1400, 788), top, bar);
                    top.HoverForTest(null);
                    top.Pinned = true;
                    bar.Anime4K = Anime4KMode.Balanced; bar.Comparing = true; bar.BlackBars = true; bar.Paused = true; bar.Speed = 1.5; bar.Volume = 100;
                    bar.HoverForTest("seek", 520);
                    Scene(dir, t + "-player-compare.png", new Size(1100, 620), top, bar);
                    bar.HoverForTest(null);
                    bar.Comparing = false; bar.Speed = 1; top.Pinned = false; bar.BlackBars = false;
                    bar.Paused = false; bar.ShowSkip = true;
                    Scene(dir, t + "-player-skip-button.png", new Size(1400, 788), top, bar);
                    bar.ShowSkip = false; bar.ShowAnime4K = bar.ShowCompare = bar.ShowBarsButton = bar.ShowCopy = bar.ShowSpeed = bar.ChapterTicks = false;
                    Scene(dir, t + "-player-bare.png", new Size(1100, 620), top, bar);
                    bar.ShowAnime4K = bar.ShowCompare = bar.ShowBarsButton = bar.ShowCopy = bar.ShowSpeed = bar.ChapterTicks = true;
                    top.Pinned = true; top.Mini = true; bar.Paused = true;
                    Scene(dir, t + "-mini.png", new Size(480, 270), top, bar);
                    Scene(dir, t + "-mini-smallest.png", new Size(340, 200), top, bar);
                    top.Pinned = false; top.Mini = false; bar.Paused = false;

                    // TopBar Download & Stream states: active progress strip + pill, and Completed Saved · Open pill
                    top.Title = "Breaking Bad · S01E01 · Pilot";
                    top.SetDownloadState(StreamDownloadStatus.Downloading, 42, 6.2 * 1024 * 1024, null);
                    Scene(dir, t + "-topbar-download-active.png", new Size(1100, 160), top, bar);
                    top.SetDownloadState(StreamDownloadStatus.Completed, 100, 0, @"C:\Downloads\Blend\Breaking Bad - S01E01.mkv");
                    Scene(dir, t + "-topbar-download-saved.png", new Size(1100, 160), top, bar);
                    top.ClearDownloadState();
                }
                using (var bar = new BottomBar(Dpi))
                using (var top = new TopBar(Dpi))
                    Scene(dir, t + "-empty.png", new Size(900, 540), top, bar, blank: true);

                var tl = new EditTimeline();
                tl.Reset(1440);
                tl.SplitAt(90);
                tl.SplitAt(600);
                tl.SelectIndex(1);
                tl.ToggleKeep();
                tl.SelectIndex(2);
                tl.SetIn(612);
                tl.SetOut(1290);
                var hist = new EditHistory(tl);
                hist.Do("Split", () => true);
                hist.Do("Crop", () => { hist.Crop = new RectangleF(0.125f, 0, 0.75f, 1); return true; });
                using (var ebar = new BottomBar(Dpi)
                {
                    HasFile = true, Paused = true, Position = 780, Duration = 1440, EditMode = true, HasEditCrop = true,
                    Timeline = tl, History = hist, Keyframes = Enumerable.Range(0, 48).Select(i => i * 30.0).ToArray(),
                    Chapters = chapters, BlackBars = true, Volume = 80,
                })
                using (var top = new TopBar(Dpi) { Title = "[Group] Frieren - 12 (BD 1080p).mkv" })
                {
                    Scene(dir, t + "-edit-bar.png", new Size(1400, 788), top, ebar);
                    ebar.HoverForTest("undo");
                    Scene(dir, t + "-edit-bar-narrow.png", new Size(900, 506), top, ebar);
                    ebar.HoverForTest(null);
                    Scene(dir, t + "-edit-bar-mini.png", new Size(480, 270), top, ebar);
                    ebar.CropMode = true;
                    CropScene(dir, t + "-edit-crop.png", new Size(1400, 788), top, ebar, 0.125f, 0.75f, "free");
                    CropScene(dir, t + "-edit-crop-square.png", new Size(1100, 620), top, ebar, 0.21875f, 0.5625f, "1:1");
                    ebar.CropMode = false;
                    var pp = new PartsPopup(Dpi, tl, hist);
                    pp.DisableAutoCloseForTest();
                    pp.RefreshView();
                    Snap(pp, dir, t + "-parts-popup.png");
                }
                var zh = new VolumeHud(Dpi);
                zh.PrepareZoom(125);
                Snap(zh, dir, t + "-hud-zoom.png");

                QueuePicture(dir, t);
                ExportPictures(dir, t);

                var sv = new SetupView(Dpi) { Size = new Size(700, 420) };
                sv.Show(new SetupProgress { Text = "Getting the player engine", Fraction = 0.42, Bytes = 13 * 1048576, Total = 31 * 1048576 });
                Snap(sv, dir, t + "-setup.png");
                var sf = new SetupView(Dpi) { Size = new Size(700, 420) };
                sf.Fail("Couldn't download what Blend needs (The remote name could not be resolved). Check your connection and try again.");
                Snap(sf, dir, t + "-setup-error.png");
                var toast = new Toast(Dpi);
                toast.Prepare("Upscaled frame copied");
                Snap(toast, dir, t + "-toast.png");
                var skipped = new Toast(Dpi, true);
                skipped.Prepare("Skipped intro", "Undo", () => { });
                Snap(skipped, dir, t + "-toast-skip.png");
                var synced = new Toast(Dpi, true);
                synced.Prepare("Synced subtitles (+1.4s)", "Undo", () => { });
                Snap(synced, dir, t + "-toast-synced.png");
                Floating(dir, t + "-player-hud.png", new Size(1100, 620), 65, false);
                Floating(dir, t + "-player-hud-boost.png", new Size(480, 270), 135, false);
                foreach (var v in new[] { Tuple.Create("0", 0.0, false), Tuple.Create("muted", 80.0, true), Tuple.Create("max", 150.0, false) })
                {
                    var hud = new VolumeHud(Dpi);
                    hud.Prepare(v.Item2, v.Item3);
                    Snap(hud, dir, t + "-hud-" + v.Item1 + ".png");
                }
                SettingsPictures(dir, t, mode == ThemeMode.Oled);

                if (OnHiddenDesktop) Popups(dir, t);
                else Say("popup pictures skipped: run through DeskRun.exe");
            }
            Say("rendered into " + dir);
        }

        // every settings page, the bottom of the long ones, and a shortcut being picked
        static void SettingsPictures(string dir, string t, bool registered)
        {
            SettingsForm Make(string page, WatchMode watch = WatchMode.Sub)
            {
                var st = new Settings { SubLang = "eng,en", AudioLang = watch == WatchMode.Custom ? "jpn,ja" : "", Watch = watch, AutoSkipIntro = true };
                var f = new SettingsForm(Dpi, st, () => registered, on => { }, () => { }) { ShowInTaskbar = false, Opacity = 0 };
                f.Page = page;
                Handles(f);
                return f;
            }

            foreach (var page in SettingsForm.PageNames)
            {
                var f = Make(page.Key);
                int over = f.ContentHeight - f.ClientSize.Height;
                Snap(f, dir, t + "-settings-" + page.Key + ".png");
                if (over <= 0) continue;
                var low = Make(page.Key);
                low.ScrollTo(over);
                Snap(low, dir, t + "-settings-" + page.Key + "-end.png");
            }

            var dub = Make("playback", WatchMode.Dub);       // dub language left on Auto (English)
            dub.ScrollTo(dub.ContentHeight);
            Snap(dub, dir, t + "-settings-playback-dub.png");

            var listening = Make("shortcuts");
            listening.Press("key:skipintro");
            Snap(listening, dir, t + "-settings-shortcuts-listening.png");
            var taken = Make("shortcuts");
            taken.Press("key:skipintro");
            taken.CaptureKey(Keys.F);
            Snap(taken, dir, t + "-settings-shortcuts-taken.png");

            var searched = Make("general");
            searched.SearchQuery = "skip";
            Snap(searched, dir, t + "-settings-search.png");

            var updAvail = Make("general");
            updAvail.SetUpdateAvailableForTest("1.3.0");
            updAvail.ScrollTo(updAvail.ContentHeight);
            Snap(updAvail, dir, t + "-settings-general-update-available.png");

            var streamSamples = new List<NyaaItem>
            {
                new NyaaItem
                {
                    Title = "[DameDesuYo] ReZero kara Hajimeru Isekai Seikatsu (Shin Henshuu-ban) - 02 (1280x720) [10bit][AAC][Multiple Subtitles][A1B2C3D4].mkv",
                    EpisodeBadge = "Ep 02", Resolution = "720p", SizeText = "673.1 MiB", SizeBytes = 705796505, Seeders = 142, Leechers = 14, Downloads = 4230,
                    Group = "DameDesuYo", Trusted = false, PubDateUtc = DateTime.UtcNow.AddYears(-6), InfoHash = "0123456789abcdef0123456789abcdef01234567",
                },
                new NyaaItem
                {
                    Title = "[SubsPlease] Sousou no Frieren - 28 (1080p) [A1B2C3D4].mkv",
                    EpisodeBadge = "Ep 28", Resolution = "1080p", SizeText = "1.4 GiB", SizeBytes = 1503238553, Seeders = 342, Leechers = 18, Downloads = 18500,
                    Group = "SubsPlease", Trusted = true, PubDateUtc = DateTime.UtcNow.AddHours(-2), InfoHash = "0123456789abcdef0123456789abcdef01234568",
                },
                new NyaaItem
                {
                    Title = "[Judas] Sousou no Frieren (Season 1) [1080p][HEVC x265 10bit][Batch]",
                    EpisodeBadge = "Batch", Resolution = "1080p", IsBatch = true, SizeText = "11.2 GiB", SizeBytes = 12025908428, Seeders = 189, Leechers = 24, Downloads = 9420,
                    Group = "Judas", Trusted = true, PubDateUtc = DateTime.UtcNow.AddDays(-4), InfoHash = "fedcba9876543210fedcba9876543210fedcba98",
                },
                new NyaaItem
                {
                    Title = "[Erai-raws] Sousou no Frieren - 28 [1920x1080][Multiple Subtitle].mkv",
                    EpisodeBadge = "Ep 28", Resolution = "1080p", SizeText = "1.2 GiB", SizeBytes = 1288490188, Seeders = 95, Leechers = 9, Downloads = 6100,
                    Group = "Erai-raws", Trusted = false, PubDateUtc = DateTime.UtcNow.AddHours(-5), InfoHash = "1111222233334444555566667777888899990000",
                },
                new NyaaItem
                {
                    Title = "[EMBER] Sousou no Frieren - S01 01-28 [2160p 4K Upscale] [Dual Audio]",
                    EpisodeBadge = "Batch 01-28", Resolution = "4K", IsBatch = true, SizeText = "24.8 GiB", SizeBytes = 26628797235, Seeders = 64, Leechers = 12, Downloads = 2890,
                    Group = "EMBER", Trusted = false, PubDateUtc = DateTime.UtcNow.AddDays(-12), InfoHash = "aaaabbbbccccddddeeeeffff0000111122223333",
                },
            };
            var streamWin = new StreamForm(Dpi, new Settings { Streaming = true, NyaaUrl = "https://feed.example/?page=rss&c=1_2&q={query}" }) { ShowInTaskbar = false, Opacity = 0 };
            streamWin.SetSampleItemsForTest(streamSamples, "Frieren");
            streamWin.HoverDownloadRowForTest(1);
            Handles(streamWin);
            Snap(streamWin, dir, t + "-stream.png");

            // Magnet / File tab showing Download & Stream secondary button
            var magnetWin = new StreamForm(Dpi, new Settings { Streaming = true }) { ShowInTaskbar = false, Opacity = 0 };
            magnetWin.SetTabForTest(StreamTab.Magnet);
            Handles(magnetWin);
            Snap(magnetWin, dir, t + "-stream-magnet.png");

            // Movies & Series: 1) Empty addon setup card
            var mediaSetupWin = new StreamForm(Dpi, new Settings { Streaming = true }) { ShowInTaskbar = false, Opacity = 0 };
            mediaSetupWin.SetTabForTest(StreamTab.MoviesSeries);
            Handles(mediaSetupWin);
            Snap(mediaSetupWin, dir, t + "-stream-media-setup.png");

            // Movies & Series: 2) Catalog search results
            var configuredSt = new Settings { Streaming = true, StremioAddons = new List<string> { "https://addon.example.com" } };
            var catalogSamples = new List<StremioCatalogItem>
            {
                new StremioCatalogItem { ImdbId = "tt1375666", Type = "movie", Name = "Inception", Year = "2010", ImdbRating = "8.8", Genres = new List<string> { "Action", "Sci-Fi", "Thriller" } },
                new StremioCatalogItem { ImdbId = "tt0903747", Type = "series", Name = "Breaking Bad", Year = "2008–2013", ImdbRating = "9.5", Genres = new List<string> { "Crime", "Drama", "Thriller" } },
                new StremioCatalogItem { ImdbId = "tt11126994", Type = "series", Name = "Arcane", Year = "2021–2024", ImdbRating = "9.0", Genres = new List<string> { "Animation", "Action", "Sci-Fi" } },
                new StremioCatalogItem { ImdbId = "tt4633694", Type = "movie", Name = "Spider-Man: Into the Spider-Verse", Year = "2018", ImdbRating = "8.4", Genres = new List<string> { "Animation", "Action", "Adventure" } },
            };
            var mediaSearchWin = new StreamForm(Dpi, configuredSt) { ShowInTaskbar = false, Opacity = 0 };
            mediaSearchWin.SetMediaSearchSampleForTest(catalogSamples, "Breaking", MediaFilter.All);
            Handles(mediaSearchWin);
            Snap(mediaSearchWin, dir, t + "-stream-media-search.png");

            // Movies & Series: 3) Series Season / Episode picker
            var bbShow = catalogSamples[1];
            var bbMeta = new StremioSeriesMeta
            {
                ImdbId = "tt0903747", Name = "Breaking Bad", Year = "2008–2013",
                Genres = new List<string> { "Crime", "Drama", "Thriller" },
                Seasons = new List<StremioSeason>
                {
                    new StremioSeason
                    {
                        Number = 1, Label = "S1",
                        Episodes = new List<StremioEpisode>
                        {
                            new StremioEpisode { Season = 1, Episode = 1, Title = "Pilot", Released = "2008-01-20" },
                            new StremioEpisode { Season = 1, Episode = 2, Title = "Cat's in the Bag...", Released = "2008-01-27" },
                            new StremioEpisode { Season = 1, Episode = 3, Title = "...And the Bag's in the River", Released = "2008-02-10" },
                            new StremioEpisode { Season = 1, Episode = 4, Title = "Cancer Man", Released = "2008-02-17" },
                            new StremioEpisode { Season = 1, Episode = 5, Title = "Gray Matter", Released = "2008-02-24" },
                        }
                    },
                    new StremioSeason { Number = 2, Label = "S2", Episodes = new List<StremioEpisode>() },
                    new StremioSeason { Number = 3, Label = "S3", Episodes = new List<StremioEpisode>() },
                    new StremioSeason { Number = 4, Label = "S4", Episodes = new List<StremioEpisode>() },
                    new StremioSeason { Number = 5, Label = "S5", Episodes = new List<StremioEpisode>() },
                    new StremioSeason { Number = 0, Label = "Specials", Episodes = new List<StremioEpisode>() },
                }
            };
            var mediaSeriesWin = new StreamForm(Dpi, configuredSt) { ShowInTaskbar = false, Opacity = 0 };
            mediaSeriesWin.SetSeriesDetailSampleForTest(bbShow, bbMeta, 0);
            Handles(mediaSeriesWin);
            Snap(mediaSeriesWin, dir, t + "-stream-media-series.png");

            // Movies & Series: 4) Stream picker (Debrid 4K DV/HDR + P2P 1080p seeders)
            var streamListSamples = new List<StremioStream>
            {
                new StremioStream
                {
                    AddonName = "Torrentio", Resolution = "4K", HdrTag = "DV · HDR", SizeText = "18.4 GB",
                    IsDebrid = true, DebridTag = "Debrid", Url = "https://debrid.example.com/s01e01-4k.mkv",
                    CleanTitle = "Breaking.Bad.S01E01.Pilot.2160p.UHD.BluRay.REMUX.DV.HDR10.HEVC.DTS-HD.MA.5.1-GROUP",
                },
                new StremioStream
                {
                    AddonName = "Torrentio", Resolution = "1080p", HdrTag = "HDR", SizeText = "4.2 GB",
                    IsDebrid = true, DebridTag = "Debrid", Url = "https://debrid.example.com/s01e01-1080p.mkv",
                    CleanTitle = "Breaking.Bad.S01E01.1080p.BluRay.10bit.x265.HDR-NTb",
                },
                new StremioStream
                {
                    AddonName = "Torrentio", Resolution = "1080p", SizeText = "2.1 GB",
                    Seeders = 284, InfoHash = "0123456789abcdef0123456789abcdef01234567",
                    CleanTitle = "Breaking.Bad.S01E01.1080p.BluRay.x264-DEMAND",
                },
                new StremioStream
                {
                    AddonName = "Torrentio", Resolution = "720p", SizeText = "980 MB",
                    Seeders = 96, InfoHash = "fedcba9876543210fedcba9876543210fedcba98",
                    CleanTitle = "Breaking.Bad.S01E01.720p.BluRay.x264-REWARD",
                },
            };
            var mediaStreamsWin = new StreamForm(Dpi, configuredSt) { ShowInTaskbar = false, Opacity = 0 };
            mediaStreamsWin.SetStreamsSampleForTest(bbShow, bbMeta.Seasons[0].Episodes[0], streamListSamples);
            mediaStreamsWin.HoverDownloadRowForTest(0);
            Handles(mediaStreamsWin);
            Snap(mediaStreamsWin, dir, t + "-stream-media-streams.png");

            var sourcesEmptyWin = new StreamForm(Dpi, configuredSt) { ShowInTaskbar = false, Opacity = 0 };
            sourcesEmptyWin.SetTabForTest(StreamTab.Sources);
            Snap(sourcesEmptyWin, dir, t + "-stream-sources-empty.png");
            var sourcesWin = new StreamForm(Dpi, configuredSt) { ShowInTaskbar = false, Opacity = 0 };
            sourcesWin.SourcesForTest.SetSources(new[] { ExampleSource("alpha", "Alpha", "en"), ExampleSource("beta", "Beta", "ar"), ExampleSource("gamma", "Gamma", "en") });
            sourcesWin.SetTabForTest(StreamTab.Sources);
            sourcesWin.SourcesForTest.MyList = () => new[]
            {
                new TrackerListEntry { MalId = 52991, TitleRomaji = "Sousou no Frieren", WatchedEpisodes = 12, TotalEpisodes = 28 },
                new TrackerListEntry { TitleRomaji = "Only Romaji", WatchedEpisodes = 3, TotalEpisodes = 0 },
            };
            sourcesWin.SourcesForTest.SetResultsForTest(new[]
            {
                new SourceAnime { Title = "Sousou no Frieren", TitleEnglish = "Frieren: Beyond Journey's End", Link = "https://example.test/a", MalId = 52991 },
                new SourceAnime { Title = "Kimi no Na wa.", TitleEnglish = "Your Name.", Link = "https://example.test/b" },
                new SourceAnime { Title = "Only Romaji", Link = "https://example.test/c" },
                new SourceAnime { Title = "Another Show", Link = "https://example.test/d" },
            });
            Snap(sourcesWin, dir, t + "-stream-sources.png");

            var mal = new MalTracker { Vault = new TokenVault(Path.Combine(sandbox, "pic-mal.dat")) };
            var connectMal = new TrackerConnectForm(Dpi, mal, new Settings()) { ShowInTaskbar = false, Opacity = 0 };
            Snap(connectMal, dir, t + "-connect-mal.png");

            var guideMal = new TrackerGuideForm(Dpi, false) { ShowInTaskbar = false, Opacity = 0 };
            Snap(guideMal, dir, t + "-connect-mal-guide.png");
            var guideMalEnd = new TrackerGuideForm(Dpi, false) { ShowInTaskbar = false, Opacity = 0 };
            guideMalEnd.ScrollTo(1000);
            Snap(guideMalEnd, dir, t + "-connect-mal-guide-end.png");

            var seasonEmpty = new SeasonFoldersForm(Dpi, new Settings(), new AniSkipService(null), mal) { ShowInTaskbar = false, Opacity = 0 };
            Snap(seasonEmpty, dir, t + "-season-folders.png");
            var seasonFull = new SeasonFoldersForm(Dpi, new Settings(), new AniSkipService(null), mal) { ShowInTaskbar = false, Opacity = 0 };
            seasonFull.UserForTest = "someone";
            seasonFull.SetShowsForTest(AniSkipService.ParseAiringList(AiringJson).Concat(new[] { Show(5, 50, "Kimi no Na wa", "Your Name") }));
            seasonFull.TickForTest(1, false);
            Snap(seasonFull, dir, t + "-season-folders-list.png");

            var discordDlg = new DiscordSetupForm(Dpi, "") { ShowInTaskbar = false, Opacity = 0 };
            Snap(discordDlg, dir, t + "-discord-setup.png");

            var blendDlg = BlendDialog.CreateForRender(Dpi,
                "Blend already updated your list for this folder as Frieren.\n\nYes: fix it on your list (put the old anime back as it was, move the progress to Frieren Season 2).\nNo: leave the earlier progress alone.",
                "Change the match", MessageBoxButtons.YesNoCancel);
            blendDlg.ShowInTaskbar = false;
            blendDlg.Opacity = 0;
            Snap(blendDlg, dir, t + "-blend-dialog.png");

            // AnimePickerForm (Rename, Ask, Pick) + populated Settings > Anime & Tracking
            string pDir = Path.Combine(sandbox, "pic-frieren-" + t);
            Directory.CreateDirectory(pDir);
            File.WriteAllBytes(Path.Combine(pDir, "[SubGroup] Frieren - 01 (1080p).mkv"), new byte[] { 0 });
            File.WriteAllBytes(Path.Combine(pDir, "[SubGroup] Frieren - 02 (1080p).mkv"), new byte[] { 0 });
            File.WriteAllBytes(Path.Combine(pDir, "[SubGroup] Frieren - 03 (1080p).mkv"), new byte[] { 0 });
            var pSvc = new AniSkipService(Path.Combine(pDir, "skip.json")) { Folders = new AnimeFolderStore(Path.Combine(pDir, "folders.json")) };
            var c1 = new JikanCandidate { Title = "Frieren: Beyond Journey's End", Year = 2023, Episodes = 28, MalId = 52991, AniListId = 154587 };
            var c2 = new JikanCandidate { Title = "Frieren: Beyond Journey's End Season 2", Year = 2026, MalId = 59978, AniListId = 182255 };
            var cands = new List<JikanCandidate> { c1, c2 };

            var pRen = new AnimePickerForm(Dpi, pSvc, new Settings(), pDir, PickerMode.Rename) { ShowInTaskbar = false, Opacity = 0 };
            pRen.SetResultsForTest(cands, 0);
            Snap(pRen, dir, t + "-picker-rename.png");

            var pAsk = new AnimePickerForm(Dpi, pSvc, new Settings(), pDir, PickerMode.Ask) { ShowInTaskbar = false, Opacity = 0 };
            pAsk.SetResultsForTest(cands, -1);
            Snap(pAsk, dir, t + "-picker-ask.png");

            var pPick = new AnimePickerForm(Dpi, pSvc, new Settings(), pDir, PickerMode.Pick,
                "Before Blend updates your list: is this folder Frieren: Beyond Journey's End? Pick it again to confirm, or search for the right one.", c1) { ShowInTaskbar = false, Opacity = 0 };
            pPick.SetResultsForTest(cands, 0);
            Snap(pPick, dir, t + "-picker-pick.png");

            pSvc.Override(pDir, c1);
            var pTs = new TrackerSync(new Settings(), new TokenVault(Path.Combine(pDir, "trackers.dat")), Path.Combine(pDir, "queue.json"));
            var sfPop = new SettingsForm(Dpi, new Settings(), () => registered, on => { }, () => { }) { ShowInTaskbar = false, Opacity = 0, Anime = pSvc, Trackers = pTs };
            sfPop.Page = "anime";
            Handles(sfPop);
            Snap(sfPop, dir, t + "-settings-anime-populated.png");
            var sfPopEnd = new SettingsForm(Dpi, new Settings(), () => registered, on => { }, () => { }) { ShowInTaskbar = false, Opacity = 0, Anime = pSvc, Trackers = pTs };
            sfPopEnd.Page = "anime";
            Handles(sfPopEnd);
            sfPopEnd.ScrollTo(sfPopEnd.ContentHeight);
            Snap(sfPopEnd, dir, t + "-settings-anime-populated-end.png");
        }

        // the volume bar and the skip note over the video, with no control bars
        static void Floating(string dir, string name, Size logical, double volume, bool muted)
        {
            var area = new Rectangle(0, 0, (int)(logical.Width * Dpi), (int)(logical.Height * Dpi));
            using (var hud = new VolumeHud(Dpi))
            using (var note = new Toast(Dpi, true))
            using (var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb))
            {
                hud.Prepare(volume, muted);
                note.Prepare("Skipped intro", "Undo", () => { });
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Black);
                    Picture(g, area);
                    var hudRect = new Rectangle((area.Width - hud.Width) / 2, (int)((TopBar.BarHeight + 14) * Dpi), hud.Width, hud.Height);
                    var noteRect = new Rectangle((area.Width - note.Width) / 2, area.Height - note.Height - (int)(24 * Dpi), note.Width, note.Height);
                    Surface.DrawFeatheredShadow(g, hudRect, hud.CapsuleRadiusPx, 15f * Dpi, 5f * Dpi, 0.95f);
                    var st1 = g.Save();
                    g.TranslateTransform(hudRect.X, hudRect.Y);
                    hud.PaintCapsule(g);
                    g.Restore(st1);

                    Surface.DrawFeatheredShadow(g, noteRect, note.CapsuleRadiusPx, 15f * Dpi, 5f * Dpi, 0.95f);
                    var st2 = g.Save();
                    g.TranslateTransform(noteRect.X, noteRect.Y);
                    note.PaintCapsule(g);
                    g.Restore(st2);
                }
                bmp.Save(Path.Combine(dir, name), ImageFormat.Png);
            }
        }

        // the popups come from a real window with a stand-in player (hidden desktop only)
        static void Popups(string dir, string t)
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(60, 40, 1200, 720) };
            using (var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true })
            {
                f.Show(); Pump(150);
                fake.State.Path = @"C:\v\a.mkv"; fake.State.Idle = false; fake.State.Duration = 1440;
                fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "audio", Lang = "jpn", Codec = "flac", Selected = true });
                fake.State.Tracks.Add(new MediaTrack { Id = 2, Type = "audio", Lang = "eng", Codec = "aac" });
                fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "sub", Lang = "eng", Title = "Full subtitles", Codec = "ass", Selected = true });
                fake.State.Tracks.Add(new MediaTrack { Id = 2, Type = "sub", Lang = "eng", Title = "Signs & Songs", Codec = "ass" });
                fake.State.Tracks.Add(new MediaTrack { Id = 3, Type = "sub", Lang = "ara", Codec = "subrip", External = true });
                fake.Raise(); Pump(50);
                fake.Props["sub-delay"] = "0.2"; fake.Props["audio-delay"] = "0";
                MainForm.PageTurn none = (rows, keep) => { };
                void Popup(string name, List<PopupItem> rows, int width, int hover = -1)
                {
                    var m = new PopupMenu(Dpi, rows, 20, (int)(width * Dpi));
                    m.HoverIndexForTest = hover;
                    Snap(m, dir, t + "-popup-" + name + ".png");
                }
                Popup("audio", f.AudioPage(none, null), 280);
                Popup("subs", f.SubsPage(none, null), 290, 2);
                st.Subs.Box = true; st.Subs.Color = "#FFE96B"; st.Subs.Position = 124;
                Popup("style", f.StylePage(none, () => { }), 290);
                Popup("fonts", f.FontPage(none, () => { }).Take(12).ToList(), 290);
                Popup("speed", f.SpeedPage(none, null), 160);
                Popup("more", f.MorePage(none), 290, 4);
                Popup("pin", f.PinPage(), 220);
                Popup("context", f.ContextPage(none), 300, 2);
                f.SetEditModeForTest(true); Pump(30);
                f.RunAction("split");
                Popup("context-editor", f.ContextPage(none), 300, 4);
                f.SetEditModeForTest(false); Pump(30);
                f.Close(); Pump(60);
            }
            KeepAwake.SetOverride = null;
        }

        static void ExportPictures(string dir, string t)
        {
            var tl = new EditTimeline();
            tl.Reset(1440);
            tl.SplitAt(90);
            tl.SelectIndex(0);
            tl.ToggleKeep();
            tl.SelectIndex(1);
            tl.SetOut(1300);
            var info = new MediaInfo { Path = @"C:\v\Frieren - 12.mkv", Duration = 1440, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true, VideoCodec = "hevc", AudioCodec = "flac", SizeBytes = 480L * 1024 * 1024 };
            var st = new Settings();

            EditExportForm Make(ExportMode m, int mb = 25, bool crop = false)
            {
                var ef = new EditExportForm(Dpi, st, info.Path, tl, info, new[] { 0.0, 90.0, 600.0, 1300.0 },
                    crop ? new CropRect(1920, 804, 0, 138) : (CropRect?)null, 0,
                    () => System.Threading.Tasks.Task.FromResult<string>(null), null, _ => true)
                { ShowInTaskbar = false, Opacity = 0 };
                ef.SetDetectedGpuForTest("h264_nvenc");
                st.ExportTargetMb = mb;
                if (mb != 25) ef.Press("mb:" + mb);
                ef.SetModeForTest(m);
                Handles(ef);
                return ef;
            }

            Snap(Make(ExportMode.LosslessCopy, 25, false), dir, t + "-export-cut.png");
            Snap(Make(ExportMode.TargetSize, 25, true), dir, t + "-export-shrink.png");
            Snap(Make(ExportMode.TargetSize, 10, false), dir, t + "-export-warn.png");
            var muted = Make(ExportMode.TargetSize, 25, true);
            muted.Press("mute");
            muted.Press("copyclip");
            Snap(muted, dir, t + "-export-mute.png");
        }

        static void QueuePicture(string dir, string t)
        {
            var q = new UpNextQueue();
            Image MakeThumb(Color a, Color b)
            {
                var bmp = new Bitmap(160, 90);
                using (var g = Graphics.FromImage(bmp))
                using (var br = new LinearGradientBrush(new Rectangle(0, 0, 160, 90), a, b, 35f))
                    g.FillRectangle(br, 0, 0, 160, 90);
                return bmp;
            }
            var t1 = MakeThumb(Color.FromArgb(62, 88, 145), Color.FromArgb(228, 154, 120));
            var t2 = MakeThumb(Color.FromArgb(44, 110, 122), Color.FromArgb(140, 200, 180));
            q.Items.Add(new QueueItem { Path = @"C:\v\Frieren - 11.mkv", Title = "Frieren", Badge = "E11", Duration = 1440, Thumbnail = t1 });
            q.Items.Add(new QueueItem { Path = @"C:\v\Frieren - 12.mkv", Title = "Frieren", Badge = "E12", Duration = 1440, Thumbnail = t2, IsCurrent = true });
            q.Items.Add(new QueueItem { Path = @"C:\v\Frieren - 13.mkv", Title = "Frieren", Badge = "E13", Duration = 1442 });
            q.Items.Add(new QueueItem { Path = @"C:\v\Bonus.S01E01.mkv", Title = "Bonus OVA", Badge = "S01E01", Duration = 815 });
            var qp = new QueuePopup(Dpi, q, () => true, () => { });
            qp.DisableAutoCloseForTest();
            Snap(qp, dir, t + "-queue-popup.png");
            t1.Dispose(); t2.Dispose();
        }

        static void CropScene(string dir, string name, Size logical, TopBar top, BottomBar bar, float x, float w, string preset)
        {
            var area = new Rectangle(0, 0, (int)(logical.Width * Dpi), (int)(logical.Height * Dpi));
            MainForm.OverlayLayout(area, Dpi, out var tr, out var br);
            top.Size = tr.Size; bar.Size = br.Size;
            var videoBox = EditCrop.FitRect(area.Size, 1920, 1080);
            var n = new RectangleF(x, 0, w, 1);
            var crop = EditCrop.ToPixels(n, 1920, 1080);
            var dispCrop = EditCrop.Denormalize(n, videoBox);
            using (var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Black);
                    Picture(g, area);
                    CropOverlay.PaintOverlay(g, area.Size, Dpi, dispCrop, crop, preset, null, false, false);
                    // cropping: no top bar; the bottom bar as when the mouse goes down to it
                    PaintFloatingBottomDock(g, area, bar, br);
                }
                bmp.Save(Path.Combine(dir, name), ImageFormat.Png);
            }
        }

        static void Scene(string dir, string name, Size logical, TopBar top, BottomBar bar, bool blank = false)
        {
            var area = new Rectangle(0, 0, (int)(logical.Width * Dpi), (int)(logical.Height * Dpi));
            MainForm.OverlayLayout(area, Dpi, out var tr, out var br);
            top.Size = tr.Size; bar.Size = br.Size;
            using (var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb))
            {
                if (blank)
                {
                    using (var ev = new EmptyView(Dpi) { Size = area.Size, ShowStream = true, BackColor = Theme.Bg })
                    {
                        var hEv = ev.Handle;
                        ev.DrawToBitmap(bmp, area);
                    }
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        PaintFloatingTopBar(g, area, top, tr);
                    }
                }
                else
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.Clear(Color.Black);
                        Picture(g, area);
                        PaintFloatingTopBar(g, area, top, tr);
                        PaintFloatingBottomDock(g, area, bar, br);
                    }
                }
                bmp.Save(Path.Combine(dir, name), ImageFormat.Png);
            }
        }

        static void PaintFloatingTopBar(Graphics g, Rectangle area, TopBar top, Rectangle tr)
        {
            int sh = Math.Min((int)Math.Round(88 * Dpi), Math.Max(tr.Height + (int)(8 * Dpi), area.Height / 2));
            Surface.DrawCinematicScrim(g, new Rectangle(area.X, area.Y, area.Width, sh), fromTop: true, maxAlpha: 164);
            var st = g.Save();
            g.TranslateTransform(tr.X, tr.Y);
            top.PaintLayered(g, floating: true);
            g.Restore(st);
        }

        static void PaintFloatingBottomDock(Graphics g, Rectangle area, BottomBar bar, Rectangle br)
        {
            int sh = Math.Min((int)Math.Round(142 * Dpi), Math.Max(br.Height + (int)(28 * Dpi), area.Height * 3 / 5));
            Surface.DrawCinematicScrim(g, new Rectangle(area.X, area.Bottom - sh, area.Width, sh), fromTop: false, maxAlpha: 176);
            float rad = br.Width < (int)Math.Round(520 * Dpi) ? 14f * Dpi : 18f * Dpi;
            Surface.DrawFeatheredShadow(g, br, rad, 20f * Dpi, 6f * Dpi, 1f);
            var st = g.Save();
            g.TranslateTransform(br.X, br.Y);
            bar.PaintLayered(g, floating: true);
            g.Restore(st);
        }

        // a stand-in frame: a dusk sky, hills and a subtitle line, letterboxed
        static void Picture(Graphics g, Rectangle area)
        {
            var r = new RectangleF(0, area.Height * 0.09f, area.Width, area.Height * 0.82f);
            using (var b = new LinearGradientBrush(r, Color.FromArgb(70, 96, 150), Color.FromArgb(236, 160, 128), 90f)) g.FillRectangle(b, r);
            using (var b = new SolidBrush(Color.FromArgb(255, 226, 190))) g.FillEllipse(b, r.Width * 0.68f, r.Y + r.Height * 0.2f, r.Height * 0.22f, r.Height * 0.22f);
            using (var b = new SolidBrush(Color.FromArgb(52, 62, 86)))
                g.FillClosedCurve(b, new[] { new PointF(0, r.Bottom), new PointF(0, r.Y + r.Height * 0.66f), new PointF(r.Width * 0.28f, r.Y + r.Height * 0.52f), new PointF(r.Width * 0.55f, r.Y + r.Height * 0.74f), new PointF(r.Width * 0.82f, r.Y + r.Height * 0.6f), new PointF(r.Width, r.Y + r.Height * 0.72f), new PointF(r.Width, r.Bottom) }, FillMode.Winding, 0.3f);
        }

        // a bar as the window composites it: its own opacity, rounded when it floats
        static void Layer(Graphics g, Control c, Rectangle at, float opacity, float radius)
        {
            var h = c.Handle;
            using (var bmp = new Bitmap(at.Width, at.Height))
            {
                c.DrawToBitmap(bmp, new Rectangle(0, 0, at.Width, at.Height));
                using (var ia = new ImageAttributes())
                using (var tex = new Bitmap(at.Width, at.Height, PixelFormat.Format32bppArgb))
                {
                    ia.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
                    using (var tg = Graphics.FromImage(tex)) tg.DrawImage(bmp, new Rectangle(0, 0, at.Width, at.Height), 0, 0, at.Width, at.Height, GraphicsUnit.Pixel, ia);
                    if (radius <= 0) { g.DrawImageUnscaled(tex, at.Location); return; }
                    using (var path = Theme.Round(at, radius))
                    using (var brush = new TextureBrush(tex))
                    {
                        brush.TranslateTransform(at.X, at.Y);
                        g.FillPath(brush, path);
                        using (var pen = new Pen(Theme.Hairline != Color.Empty ? Theme.Hairline : Theme.Border)) g.DrawPath(pen, path);
                    }
                }
            }
        }

        // every child needs a handle or DrawToBitmap skips it (nothing is shown)
        static void Handles(Control c) { var h = c.Handle; foreach (Control k in c.Controls) Handles(k); }

        // DrawToBitmap without ever showing a window; for a window only its inside is kept
        static void Snap(Control c, string dir, string name)
        {
            using (c)
            {
                if (c is Form f) { f.ShowInTaskbar = false; f.Opacity = 0; }
                Handles(c);
                using (var bmp = new Bitmap(Math.Max(1, c.Width), Math.Max(1, c.Height)))
                {
                    c.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    var inside = new Rectangle(0, 0, bmp.Width, bmp.Height);
                    if (c is Form w && w.FormBorderStyle != FormBorderStyle.None)
                    {
                        var o = w.PointToScreen(Point.Empty);
                        inside = Rectangle.Intersect(inside, new Rectangle(o.X - w.Left, o.Y - w.Top, w.ClientSize.Width, w.ClientSize.Height));
                    }
                    using (var cut = bmp.Clone(inside, PixelFormat.Format32bppArgb)) cut.Save(Path.Combine(dir, name), ImageFormat.Png);
                }
            }
        }
    }
}
