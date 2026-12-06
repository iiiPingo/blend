using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        static void BlendStage2_()
        {
            RecentMediaStore_();
            EmptyViewRecentCards_();
            OnlineSubtitlesLogic_();
        }

        static void RecentMediaStore_()
        {
            string dir = Path.Combine(sandbox, "recent-stage2");
            Directory.CreateDirectory(dir);
            string ini = Path.Combine(dir, "recent.ini");
            string thumbs = Path.Combine(dir, "thumbs");
            long fakeNow = 1700000000;

            var store = new RecentMediaStore(ini, thumbs) { UtcNow = () => ++fakeNow };

            // Add, dedupe (case-insensitive / normalized path), and cap at 12
            for (int i = 1; i <= 15; i++)
            {
                string p = Path.Combine(dir, $"Episode {i:00}.mkv");
                store.AddOrUpdate(p, $"Show - Ep {i:00}", i * 60, 1440);
            }
            Eq(RecentMediaStore.MaxEntries, store.Count, "recent list caps at 12 entries");
            Ok(store.Items[0].Path.EndsWith("Episode 15.mkv", StringComparison.OrdinalIgnoreCase), "newest entry is first");
            Ok(store.Items[store.Count - 1].Path.EndsWith("Episode 04.mkv", StringComparison.OrdinalIgnoreCase), "oldest entries dropped past 12");

            // Re-adding an older entry with different casing moves it to the top without duplicating
            string ep05Upper = Path.Combine(dir, "EPISODE 05.MKV");
            store.AddOrUpdate(ep05Upper, "Show - Ep 05 Updated", 321.5, 1440);
            Eq(RecentMediaStore.MaxEntries, store.Count, "dedupe keeps count at 12");
            Ok(store.Items[0].Title == "Show - Ep 05 Updated" && Math.Abs(store.Items[0].Position - 321.5) < 0.01, "re-added item moves to top with updated progress");

            // Round-trip reload from disk
            var reloaded = new RecentMediaStore(ini, thumbs);
            reloaded.Load();
            Eq(RecentMediaStore.MaxEntries, reloaded.Count, "reloaded recent list preserves all 12 entries");
            Eq("Show - Ep 05 Updated", reloaded.Items[0].Title, "reloaded title matches");
            Ok(Math.Abs(reloaded.Items[0].Position - 321.5) < 0.01 && Math.Abs(reloaded.Items[0].Duration - 1440) < 0.01, "reloaded pos & duration match");

            // Stream URLs are ignored
            reloaded.AddOrUpdate("http://127.0.0.1:8090/stream/abc", "Stream", 10, 100);
            reloaded.AddOrUpdate("stream:deadbeef:1", "StreamKey", 10, 100);
            Eq(RecentMediaStore.MaxEntries, reloaded.Count, "streams are not added to local recent list");

            // Missing-file skip on Spacebar resume target selection
            string realFile = Path.Combine(dir, "Episode 12.mkv");
            File.WriteAllText(realFile, "fake video");
            var target = reloaded.PickResumeTarget(File.Exists);
            Ok(target != null && string.Equals(target.Path, realFile, StringComparison.OrdinalIgnoreCase), "PickResumeTarget skips missing files and picks newest existing");

            File.Delete(realFile);
            Ok(reloaded.PickResumeTarget(File.Exists) == null, "PickResumeTarget returns null when no recent files exist");

            // Thumbnail cache save + orphan pruning on remove and clear
            string ep15 = Path.Combine(dir, "Episode 15.mkv");
            string ep14 = Path.Combine(dir, "Episode 14.mkv");
            using (var bmp = new Bitmap(640, 360))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.CornflowerBlue);
                Ok(reloaded.SaveThumbFromBitmap(ep15, bmp), "saves 16:9 jpeg thumbnail");
                Ok(reloaded.SaveThumbFromBitmap(ep14, bmp), "saves second thumbnail");
            }
            string orphanThumb = Path.Combine(thumbs, "00000000000000000000000000000000.jpg");
            File.WriteAllBytes(orphanThumb, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            Ok(File.Exists(reloaded.ThumbPathFor(ep15)) && File.Exists(orphanThumb), "active and orphan thumbs exist before prune");

            int pruned = reloaded.PruneOrphanedThumbs();
            Ok(pruned >= 1 && !File.Exists(orphanThumb) && File.Exists(reloaded.ThumbPathFor(ep15)), "prune deletes orphan but keeps active thumb");

            Ok(reloaded.Remove(ep15), "remove deletes matching entry");
            Ok(!File.Exists(reloaded.ThumbPathFor(ep15)) && File.Exists(reloaded.ThumbPathFor(ep14)), "removing entry prunes its thumbnail");

            reloaded.Clear();
            Eq(0, reloaded.Count, "clear empties recent list");
            Ok(!File.Exists(reloaded.ThumbPathFor(ep14)), "clear prunes all remaining thumbnails");

            // Corrupt file safety
            string corruptIni = Path.Combine(dir, "corrupt.ini");
            File.WriteAllText(corruptIni, "not|valid\n\n#comment\nabc|def|ghi|jkl|mno\n1700000001|NaN|-5|Title With \\p Pipe|" + Path.Combine(dir, "Good.mkv") + "\n");
            var safe = new RecentMediaStore(corruptIni, thumbs);
            safe.Load();
            Eq(1, safe.Count, "corrupt lines skipped without crashing, valid line parsed");
            Eq("Title With | Pipe", safe.Items[0].Title, "escaped pipe in title unescapes cleanly");

            // Near-black frame rejection + dark cached thumb invalidation + safe mid-video timestamps
            using (var blackBmp = new Bitmap(320, 180))
            using (var flatDarkBmp = new Bitmap(320, 180))
            using (var brightBmp = new Bitmap(320, 180))
            {
                using (var g = Graphics.FromImage(blackBmp)) g.Clear(Color.FromArgb(4, 4, 4));
                using (var g = Graphics.FromImage(flatDarkBmp)) g.Clear(Color.FromArgb(22, 22, 22));
                using (var g = Graphics.FromImage(brightBmp))
                {
                    g.Clear(Color.FromArgb(40, 60, 90));
                    using (var b = new SolidBrush(Color.FromArgb(220, 180, 120)))
                        g.FillRectangle(b, 60, 40, 200, 100);
                }
                Ok(!RecentMediaStore.IsFrameUsable(blackBmp), "pure/near-black bitmap rejected by luminance check");
                Ok(!RecentMediaStore.IsFrameUsable(flatDarkBmp), "flat dark uniform bitmap rejected by variance check");
                Ok(RecentMediaStore.IsFrameUsable(brightBmp), "bright non-black scene bitmap accepted");

                string darkVid = Path.Combine(dir, "DarkCheck.mkv");
                Ok(!safe.SaveThumbFromBitmap(darkVid, blackBmp, requireUsable: true), "SaveThumbFromBitmap(requireUsable:true) rejects black frame");
                // Write a black thumb directly (simulating old cached black card), then verify LoadThumbSafe(rejectDark:true) invalidates & deletes it
                Ok(safe.SaveThumbFromBitmap(darkVid, blackBmp, requireUsable: false), "writes legacy black thumb to disk");
                Ok(File.Exists(safe.ThumbPathFor(darkVid)), "legacy black thumb file exists before inspection");
                Ok(safe.LoadThumbSafe(darkVid, rejectDark: true) == null, "LoadThumbSafe(rejectDark:true) rejects legacy black thumb");
                Ok(!File.Exists(safe.ThumbPathFor(darkVid)), "LoadThumbSafe(rejectDark:true) deletes legacy black thumb for refresh");
            }

            Ok(!RecentMediaStore.IsSafeLiveCapturePosition(1.5, 1440), "live capture rejects < 15s start");
            Ok(!RecentMediaStore.IsSafeLiveCapturePosition(14.9, 1440), "live capture rejects 14.9s");
            Ok(!RecentMediaStore.IsSafeLiveCapturePosition(1360, 1440), "live capture rejects > 92% EOF");
            Ok(RecentMediaStore.IsSafeLiveCapturePosition(420, 1440), "live capture accepts mid-video position");

            var probesStart = RecentMediaStore.ProbeTimestamps(1.5, 1440);
            Ok(probesStart.Length == 3 && probesStart.All(t => t >= 15.0 && t <= 1440 * 0.92), "probe timestamps for 0:01 start stay safely in mid-video");
            Ok(Math.Abs(probesStart[0] - 1440 * 0.18) < 1.0, "first probe for start-of-file targets ~18% of duration");

            var probesEof = RecentMediaStore.ProbeTimestamps(1435, 1440);
            Ok(probesEof.Length == 3 && probesEof.All(t => t >= 15.0 && t <= 1440 * 0.92), "probe timestamps for EOF stay safely in mid-video");

            var probesMid = RecentMediaStore.ProbeTimestamps(600, 1440);
            Ok(probesMid.Length == 3 && Math.Abs(probesMid[0] - 600) < 1.0, "probe timestamps prefer valid mid-video position first");
        }

        static void EmptyViewRecentCards_()
        {
            var items = new List<RecentMediaEntry>();
            for (int i = 0; i < 6; i++)
            {
                items.Add(new RecentMediaEntry
                {
                    Path = $@"C:\Videos\Anime_{i + 1:00}.mkv",
                    Title = i == 0 ? "مسلسل أنمي - الحلقة 01" : $"Anime Episode {i + 1:00}",
                    Position = 420 + i * 60,
                    Duration = 1440,
                    LastPlayedUtc = 1700000000 - i * 100,
                });
            }

            foreach (float scale in new[] { 1.0f, 1.5f })
            {
                int w = (int)Math.Round(1060 * scale);
                int h = (int)Math.Round(660 * scale);
                using (var ev = new EmptyView(scale) { Size = new Size(w, h), ShowStream = true })
                {
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides strip when empty at {scale}x");

                    ev.SetRecentItems(items);
                    Ok(ev.ShowsRecentStrip, $"EmptyView shows recent strip at {scale}x");
                    Ok(ev.VisibleRecentCardCount >= 4 && ev.VisibleRecentCardCount <= 5, $"EmptyView shows 4-5 cards at {scale}x (got {ev.VisibleRecentCardCount})");

                    var c0 = ev.RecentCardRectForTest(0);
                    var rm0 = ev.RecentRemoveRectForTest(0);
                    var clr = ev.RecentClearRectForTest;
                    Ok(!c0.IsEmpty && !rm0.IsEmpty && !clr.IsEmpty, $"card, remove, and clear rects non-empty at {scale}x");
                    Ok(c0.Contains(rm0), $"remove button sits inside card 0 at {scale}x");
                    Eq(0, ev.HitTestRecentCard(new Point(c0.X + c0.Width / 2, c0.Y + c0.Height / 2)), $"card 0 hit-test matches at {scale}x");
                    Eq(0, ev.HitTestRecentRemove(new Point(rm0.X + rm0.Width / 2, rm0.Y + rm0.Height / 2)), $"remove 0 hit-test matches at {scale}x");

                    // Cards do not overlap Browse button or each other
                    Ok(c0.Top > ev.BrowseRect.Bottom, $"recent cards sit below Browse button at {scale}x");
                    for (int i = 1; i < ev.VisibleRecentCardCount; i++)
                        Ok(!ev.RecentCardRectForTest(i - 1).IntersectsWith(ev.RecentCardRectForTest(i)), $"recent cards {i - 1} and {i} do not overlap at {scale}x");

                    // Small window hides strip gracefully
                    ev.Size = new Size((int)Math.Round(420 * scale), (int)Math.Round(300 * scale));
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides recent strip gracefully on small window at {scale}x");

                    // Compact file-names-only strip (ShowRecentlyPlayedThumbs = false)
                    ev.Size = new Size(w, h);
                    ev.ShowRecentlyPlayedThumbs = false;
                    Ok(ev.ShowsRecentStrip && ev.IsRecentStripTextOnly, $"EmptyView shows compact text-only strip when thumbs off at {scale}x");
                    var tc0 = ev.RecentCardRectForTest(0);
                    var trm0 = ev.RecentRemoveRectForTest(0);
                    Ok(!tc0.IsEmpty && tc0.Height < c0.Height, $"compact text-only card is sleeker/shorter than thumb card at {scale}x");
                    Ok(tc0.Contains(trm0), $"compact remove button sits inside text-only card 0 at {scale}x");
                    Eq(0, ev.HitTestRecentCard(new Point(tc0.X + tc0.Width / 2, tc0.Y + tc0.Height / 2)), $"compact card 0 hit-test matches at {scale}x");
                    Eq(0, ev.HitTestRecentRemove(new Point(trm0.X + trm0.Width / 2, trm0.Y + trm0.Height / 2)), $"compact remove 0 hit-test matches at {scale}x");

                    // Hiding Recently played completely (ShowRecentlyPlayed = false)
                    ev.ShowRecentlyPlayed = false;
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides strip completely when ShowRecentlyPlayed=false at {scale}x");
                    ev.ShowRecentlyPlayed = true;
                    ev.ShowRecentlyPlayedThumbs = true;

                    // Clearing hides strip completely
                    ev.SetRecentItems(null);
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides recent strip after clear at {scale}x");
                }
            }

            // ShowRecentlyPlayed & ShowRecentlyPlayedThumbs defaults (true) + settings.ini round-trip
            string recStIni = Path.Combine(sandbox, "recent-toggles-settings.ini");
            var rDef = new Settings();
            Ok(rDef.ShowRecentlyPlayed && rDef.ShowRecentlyPlayedThumbs, "ShowRecentlyPlayed and ShowRecentlyPlayedThumbs default to true");
            rDef.ShowRecentlyPlayed = false;
            rDef.ShowRecentlyPlayedThumbs = false;
            rDef.Save(recStIni);
            var rLoaded = Settings.Load(recStIni);
            Ok(!rLoaded.ShowRecentlyPlayed && !rLoaded.ShowRecentlyPlayedThumbs, "ShowRecentlyPlayed and ShowRecentlyPlayedThumbs round-trip false");
        }

        static void OnlineSubtitlesLogic_()
        {
            // 1. CleanTitleForSubSearch
            Eq("Frieren", OnlineSubtitles.CleanTitleForSubSearch("[SubsPlease] Frieren - 05 (1080p) [ABC12345].mkv"), "cleans anime release filename");
            Eq("Dune Part Two", OnlineSubtitles.CleanTitleForSubSearch("Dune.Part.Two.2024.2160p.WEB-DL.DDP5.1.Atmos.x265-FLUX.mkv"), "cleans movie WEB-DL filename");
            Eq("Attack on Titan", OnlineSubtitles.CleanTitleForSubSearch(@"D:\Anime\Attack.on.Titan.S04E12.1080p.BluRay.x264-SPARKS.mkv"), "cleans series SxxExx path");
            Eq("فيلم عربي رائع", OnlineSubtitles.CleanTitleForSubSearch("فيلم.عربي.رائع.2024.1080p.WEB-DL.mkv"), "preserves Arabic title cleanly");
            Eq("Doumo Suki na Ko ni Horegusuri", OnlineSubtitles.CleanTitleForSubSearch("Doumo. Suki. na. Ko. ni. Horegusuri. S01E05.1080p.WEB-DL.mkv"), "cleans dot+space separated title cleanly");
            Eq("Doumo Suki", OnlineSubtitles.CleanTitleForSubSearch("Doumo. Suki..."), "strips dots and ellipsis cleanly");

            // 2. IsReleaseTagMatch
            Ok(OnlineSubtitles.IsReleaseTagMatch("Movie.2024.1080p.WEB-DL.x265-FLUX.mkv", "Movie.2024.720p.WEBDL.x264-NTb"), "WEB-DL matches WEBDL");
            Ok(OnlineSubtitles.IsReleaseTagMatch("[SubsPlease] Show - 05 (1080p).mkv", "Show.05.SubsPlease.1080p"), "group tag SubsPlease matches");
            Ok(OnlineSubtitles.IsReleaseTagMatch("Movie.2024.BluRay.1080p.mkv", "Movie.2024.BDRip.x264"), "BluRay matches BDRip");
            Ok(!OnlineSubtitles.IsReleaseTagMatch("Movie.2024.BluRay.1080p-SPARKS.mkv", "Movie.2024.HDTV.x264-LOL"), "BluRay does not match HDTV");

            // 3. SubSource & SubDL JSON parsing + filters + malformed JSON safety
            string subSourceSearchJson = @"{""success"":true,""data"":[{""movieId"":101,""title"":""Dune: Part Two"",""releaseYear"":2024,""type"":""movie""},{""movieId"":102,""title"":""Frieren"",""releaseYear"":2023,""type"":""tvseries""}]}";
            var ssTitles = OnlineSubtitles.ParseSubSourceSearch(subSourceSearchJson);
            Eq(2, ssTitles.Count, "parses SubSource search titles");
            Eq("Movie", ssTitles[0].Type, "SubSource movie type");
            Eq("Series", ssTitles[1].Type, "SubSource series type");

            string subSourceSubsJson = @"{""success"":true,""data"":[
                {""subtitleId"":501,""releaseInfo"":[""Dune.2024.WEB-DL""],""language"":""arabic"",""hearingImpaired"":false,""author"":""Ali"",""commentary"":""Clean sync""},
                {""subtitleId"":502,""releaseInfo"":""Dune.2024.BluRay.HI"",""language"":""english"",""hearingImpaired"":true,""author"":""Bob""},
                {""subtitleId"":503,""releaseInfo"":""Dune.2024.WEB-DL"",""language"":""french"",""hearingImpaired"":false}
            ]}";
            var ssArEnNoHi = OnlineSubtitles.ParseSubSourceSubtitles(subSourceSubsJson, hideHi: true, OnlineSubLangFilter.ArEn);
            Eq(1, ssArEnNoHi.Count, "SubSource AR+EN with hideHi filters out HI and French");
            Eq("ar", ssArEnNoHi[0].LangCode, "SubSource maps arabic -> ar");

            var ssAll = OnlineSubtitles.ParseSubSourceSubtitles(subSourceSubsJson, hideHi: false, OnlineSubLangFilter.All);
            Eq(3, ssAll.Count, "SubSource All with hideHi=false keeps all 3");

            string subDlJson = @"{""status"":true,""results"":[{""sd_id"":77,""name"":""Dune Part Two"",""year"":2024,""type"":""movie""}],""subtitles"":[
                {""sd_id"":77,""release_name"":""Dune.2024.WEB-DL.FLUX"",""lang"":""AR"",""url"":""/subtitle/123.zip"",""hi"":false,""author"":""Omar""},
                {""sd_id"":77,""release_name"":""Dune.2024.BluRay.HI"",""lang"":""EN"",""url"":""/subtitle/124.zip"",""hi"":true,""author"":""Sam""}
            ]}";
            var dlNoHi = OnlineSubtitles.ParseSubDlResponse(subDlJson, OnlineSubLangFilter.ArEn, hideHi: true);
            Eq(1, dlNoHi.Titles.Count, "SubDL parses title list");
            Eq(1, dlNoHi.Subtitles.Count, "SubDL hideHi filters HI entry");
            Eq("https://dl.subdl.com/subtitle/123.zip", dlNoHi.Subtitles[0].DownloadUrl, "SubDL builds download URL");

            Eq(0, OnlineSubtitles.ParseSubSourceSearch("{broken json!!!").Count, "malformed SubSource search returns empty safely");
            Eq(0, OnlineSubtitles.ParseSubDlResponse("not json", OnlineSubLangFilter.All, false).Subtitles.Count, "malformed SubDL response returns empty safely");

            // 4. Windows-1256 -> UTF-8 Arabic encoding repair (valid UTF-8 preserved untouched)
            string arabicSample = "1\r\n00:00:01,000 --> 00:00:04,000\r\nمرحباً بالعالم، هذه ترجمة عربية\r\n";
            byte[] utf8Orig = new UTF8Encoding(false).GetBytes(arabicSample);
            byte[] utf8Checked = OnlineSubtitles.DecodeSubtitleBytesToUtf8(utf8Orig, "ar");
            Ok(utf8Orig.SequenceEqual(utf8Checked), "valid UTF-8 Arabic subtitle preserved untouched");

            Encoding win1256 = Encoding.GetEncoding(1256);
            byte[] legacyArabic = win1256.GetBytes(arabicSample);
            byte[] fixedUtf8 = OnlineSubtitles.DecodeSubtitleBytesToUtf8(legacyArabic, "ar");
            Eq(arabicSample, new UTF8Encoding(false, true).GetString(fixedUtf8), "Windows-1256 Arabic subtitle accurately converted to UTF-8");

            // 5. Safe zip extraction: zip-slip blocked, non-subs ignored, season pack auto-pick vs picker list
            string zipDir = Path.Combine(sandbox, "online-sub-zips");
            Directory.CreateDirectory(zipDir);
            string outDir = Path.Combine(zipDir, "out");

            // 5a. Zip-slip + non-subtitle ignored + single valid sub extracted
            string zipSlip = Path.Combine(zipDir, "slip.zip");
            using (var za = ZipFile.Open(zipSlip, ZipArchiveMode.Create))
            {
                var evil = za.CreateEntry("../../evil.srt");
                using (var w = new StreamWriter(evil.Open())) w.Write("evil");
                var exe = za.CreateEntry("readme.exe");
                using (var w = new StreamWriter(exe.Open())) w.Write("nope");
                var good = za.CreateEntry("sub/Movie.ar.srt");
                using (var s = good.Open()) s.Write(legacyArabic, 0, legacyArabic.Length);
            }
            var rSlip = OnlineSubtitles.ExtractSubtitleFromZip(zipSlip, outDir, "Movie.2024.mkv", "ar");
            Ok(rSlip.Ok && !string.IsNullOrEmpty(rSlip.ExtractedPath) && File.Exists(rSlip.ExtractedPath), "safe zip ignores zip-slip & non-subs and extracts valid srt");
            Ok(File.ReadAllText(rSlip.ExtractedPath, Encoding.UTF8).Contains("مرحباً بالعالم"), "extracted Arabic srt was converted to UTF-8");

            // 5b. Season pack zip: auto-matches current episode, or returns picker list when ambiguous
            string seasonZip = Path.Combine(zipDir, "season.zip");
            using (var za = ZipFile.Open(seasonZip, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "Show.S01E01.srt", "Show.S01E05.srt", "Show.S01E12.srt" })
                {
                    var e = za.CreateEntry(name);
                    using (var w = new StreamWriter(e.Open())) w.Write("1\n00:00:01,000 --> 00:00:02,000\n" + name);
                }
            }
            var rAuto = OnlineSubtitles.ExtractSubtitleFromZip(seasonZip, outDir, "Show.S01E05.1080p.mkv", "en");
            Ok(rAuto.Ok && !string.IsNullOrEmpty(rAuto.ExtractedPath) && File.ReadAllText(rAuto.ExtractedPath).Contains("S01E05"), "season pack auto-picks unique matching episode S01E05");

            var rPick = OnlineSubtitles.ExtractSubtitleFromZip(seasonZip, outDir, "MovieWithoutEpisode.mkv", "en");
            Ok(rPick.Ok && string.IsNullOrEmpty(rPick.ExtractedPath) && rPick.AmbiguousEntries.Count == 3, "ambiguous season pack returns all 3 entries for inline picker");

            // 6. Save beside video collision resolution + Settings round-trip + error sanitization
            string vidPath = Path.Combine(zipDir, "MyMovie.mkv");
            File.WriteAllText(vidPath, "fake");
            string p1 = OnlineSubtitles.ResolveSaveBesidePath(vidPath, "ar", ".srt");
            Eq(Path.Combine(zipDir, "MyMovie.ar.srt"), p1, "first save-beside path uses <stem>.<lang>.<ext>");
            File.WriteAllText(p1, "existing");
            string p2 = OnlineSubtitles.ResolveSaveBesidePath(vidPath, "ar", ".srt");
            Eq(Path.Combine(zipDir, "MyMovie.ar.2.srt"), p2, "collision appends .2 cleanly without overwriting");

            string stFile = Path.Combine(zipDir, "online-settings.ini");
            var defSt = new Settings();
            Eq("ar,en", defSt.OnlineSubLang, "default online sub language filter is AR + EN");
            defSt.SubSourceApiKey = "secret-subsource-999";
            defSt.SubDlApiKey = "secret-subdl-888";
            defSt.OnlineSubProvider = "subdl";
            defSt.OnlineSubLang = "ar";
            defSt.OnlineSubHideHi = true;
            defSt.OnlineSubSaveBeside = true;
            defSt.Save(stFile);
            var loadedSt = Settings.Load(stFile);
            Eq("secret-subsource-999", loadedSt.SubSourceApiKey, "SubSource API key round-trip");
            Eq("secret-subdl-888", loadedSt.SubDlApiKey, "SubDL API key round-trip");
            Eq("subdl", loadedSt.OnlineSubProvider, "online provider round-trip");
            Eq("ar", loadedSt.OnlineSubLang, "online lang filter round-trip");
            Ok(loadedSt.OnlineSubHideHi && loadedSt.OnlineSubSaveBeside, "online HideHi and SaveBeside round-trip");

            string leaked = "Request failed for https://api.subdl.com/api/v1/subtitles?api_key=secret-subdl-888&q=test with secret-subsource-999";
            string safeErr = OnlineSubtitles.SanitizeError(leaked, "secret-subdl-888", "secret-subsource-999");
            Ok(!safeErr.Contains("secret-subdl-888") && !safeErr.Contains("secret-subsource-999"), "SanitizeError strips API keys so they never leak");
            Ok(ShortcutMap.Action("subonline") != null && new ShortcutMap().IsUnassigned("subonline"), "subonline shortcut registered as Unassigned by default");

            // 7. SubSource inner-exception unwrapping (never vague "An error occurred while sending the request.") + key redaction
            var sockReset = new SocketException((int)SocketError.ConnectionReset);
            var webWrap = new WebException("The underlying connection was closed: secret-key-777", sockReset, WebExceptionStatus.SendFailure, null);
            var httpWrap = new HttpRequestException("An error occurred while sending the request.", webWrap);
            string unwrapped = OnlineSubtitles.FormatRequestError("Couldn't reach SubSource", httpWrap, "secret-key-777");
            Ok(!unwrapped.Contains("An error occurred while sending the request."), "FormatRequestError unwraps vague HttpRequestException message");
            Ok(unwrapped.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0, "FormatRequestError explains connection reset clearly");
            Ok(!unwrapped.Contains("secret-key-777"), "FormatRequestError redacts API keys");

            // 8. Cinemeta + OpenSubtitles v3 JSON parsing & ISO-639-2 language mapping
            string cinemetaJson = @"{""metas"":[{""id"":""tt22248376"",""imdb_id"":""tt22248376"",""type"":""series"",""name"":""Frieren: Beyond Journey's End"",""releaseInfo"":""2023-2024""},{""id"":""tt15239678"",""type"":""movie"",""name"":""Dune: Part Two"",""releaseInfo"":""2024""}]}";
            var cmTitles = OnlineSubtitles.ParseCinemetaSearch(cinemetaJson);
            Eq(2, cmTitles.Count, "parses Cinemeta search results");
            Eq(OnlineSubProvider.OpenSubtitles, cmTitles[0].Provider, "Cinemeta titles tagged as OpenSubtitles");
            Eq("tt22248376", cmTitles[0].Id, "Cinemeta IMDb ID parsed");
            Eq("2023", cmTitles[0].Year, "Cinemeta extracts leading 4-digit year");
            Eq("Series", cmTitles[0].Type, "Cinemeta series type");
            Eq("Movie", cmTitles[1].Type, "Cinemeta movie type");

            string osJson = @"{""subtitles"":[
                {""id"":""101"",""url"":""https://subs5.strem.io/file/101"",""lang"":""ara"",""movieReleaseName"":""Frieren.S01E05.WEB-DL""},
                {""id"":""102"",""url"":""https://subs5.strem.io/file/102"",""lang"":""eng"",""subtitleFileName"":""Frieren.S01E05.SDH.en.srt""},
                {""id"":""103"",""url"":""https://subs5.strem.io/file/103"",""lang"":""fre"",""movieReleaseName"":""Frieren.S01E05.FR""}
            ]}";
            var osArEnNoHi = OnlineSubtitles.ParseOpenSubtitlesList(osJson, OnlineSubLangFilter.ArEn, hideHi: true);
            Eq(1, osArEnNoHi.Count, "OpenSubtitles AR+EN with hideHi filters SDH and French");
            Eq("ar", osArEnNoHi[0].LangCode, "OpenSubtitles maps ISO-639-2 ara -> ar");
            Eq("AR", osArEnNoHi[0].LangLabel, "OpenSubtitles label AR");
            var osAll = OnlineSubtitles.ParseOpenSubtitlesList(osJson, OnlineSubLangFilter.All, hideHi: false);
            Eq(3, osAll.Count, "OpenSubtitles All keeps all 3 entries");
            Eq("en", osAll[1].LangCode, "OpenSubtitles maps ISO-639-2 eng -> en");
            Eq("fr", osAll[2].LangCode, "OpenSubtitles maps ISO-639-2 fre -> fr");

            // 9. Default provider selection & Season/Episode matching
            Eq(OnlineSubProvider.OpenSubtitles, OnlineSubtitles.ResolveDefaultProvider("subsource", "", ""), "defaults to OpenSubtitles when no keys are saved");
            Eq(OnlineSubProvider.SubSource, OnlineSubtitles.ResolveDefaultProvider("subsource", "ss-key", ""), "remembers SubSource when key is saved");
            Eq(OnlineSubProvider.SubDl, OnlineSubtitles.ResolveDefaultProvider("subdl", "", "dl-key"), "remembers SubDL when key is saved");
            Eq(OnlineSubProvider.OpenSubtitles, OnlineSubtitles.ResolveDefaultProvider("opensubtitles", "ss-key", "dl-key"), "remembers OpenSubtitles even when keys exist");
            Ok(OnlineSubtitles.IsSeasonEpisodeMatch("Frieren.S01E05.1080p.WEB-DL", 1, 5), "IsSeasonEpisodeMatch matches S01E05");
            Ok(!OnlineSubtitles.IsSeasonEpisodeMatch("Frieren.S01E06.1080p.WEB-DL", 1, 5), "IsSeasonEpisodeMatch rejects S01E06");

            // 10. Subtitle settings menu defaults to Keys.L with zero shortcut conflicts
            var freshMap = new ShortcutMap();
            Eq("submenu", freshMap.Find(Keys.L), "Subtitle settings menu defaults to Keys.L");
            Eq("forward30", freshMap.Find(Keys.Shift | Keys.Right), "Forward 30s keeps Shift+Right");
            Ok(!freshMap.Clashes("submenu") && !freshMap.Clashes("forward30"), "no shortcut conflicts on submenu or forward30");
            Ok(ShortcutMap.Actions.SelectMany(a => a.Defaults).GroupBy(k => k).All(g => g.Count() == 1), "zero duplicate default keys across entire ShortcutMap");
        }
    }
}
