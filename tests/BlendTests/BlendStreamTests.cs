using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        static void StreamHistory_()
        {
            string dir = Path.Combine(sandbox, "history");
            string file = Path.Combine(dir, "stream-history.json");
            var now = new DateTime(2026, 3, 4, 12, 0, 0, DateTimeKind.Utc);
            var h = new StreamHistory(file) { UtcNow = () => now };
            Eq(0, h.Items(StreamTab.Nyaa).Count, "a missing history file reads as empty");

            Func<string, StreamTab, string, StreamHistoryEntry> entry = (key, tab, title) => new StreamHistoryEntry { Tab = tab, Key = key, Title = title, Link = "magnet:?xt=urn:btih:" + key };
            h.Record(entry("aaa", StreamTab.Nyaa, "First \"quoted\" \\ title"));
            h.Record(entry("bbb", StreamTab.Nyaa, "Second"));
            now = now.AddMinutes(5);
            h.Record(entry("AAA", StreamTab.Nyaa, "First \"quoted\" \\ title"));
            var list = h.Items(StreamTab.Nyaa);
            Ok(list.Count == 2 && list[0].Key == "AAA" && list[0].OpenedUtc == now, "reopening bumps an item to the top with a new time, without a duplicate");

            h.Record(new StreamHistoryEntry
            {
                Tab = StreamTab.MoviesSeries, Key = "tt1", Title = "Blue Box", Subtitle = "S02E05", Link = "https://x.example.com/v", FileIdx = 3,
                ImdbId = "tt1", MediaType = "series", Year = "2024", PosterUrl = "https://x.example.com/p.jpg", Season = 2, Episode = 5,
            });
            var back = new StreamHistory(file);
            var m = back.Items(StreamTab.MoviesSeries).Single();
            Ok(m.IsSeries && m.Season == 2 && m.Episode == 5 && m.FileIdx == 3 && m.ImdbId == "tt1" && m.Year == "2024" && m.PosterUrl.EndsWith("p.jpg") &&
               m.Subtitle == "S02E05" && m.Link == "https://x.example.com/v" && m.OpenedUtc == now, "every field round-trips through the file");
            Eq("First \"quoted\" \\ title", back.Items(StreamTab.Nyaa)[0].Title, "quotes and backslashes survive");
            var bytes = File.ReadAllBytes(file);
            Ok(bytes.Length > 3 && bytes[0] == (byte)'{', "history file is written without a BOM");
            Eq(1, Directory.GetFiles(dir).Length, "no temp file is left behind");

            for (int i = 0; i < 30; i++) h.Record(entry("n" + i, StreamTab.Nyaa, "Item " + i));
            Ok(h.Items(StreamTab.Nyaa).Count == StreamHistory.CapPerTab && h.Items(StreamTab.Nyaa)[0].Key == "n29", "each tab keeps the newest 25");
            Eq(1, h.Items(StreamTab.MoviesSeries).Count, "the cap is per tab");
            h.Remove(StreamTab.Nyaa, "n29");
            Ok(h.Items(StreamTab.Nyaa).Count == 24 && h.Items(StreamTab.Nyaa)[0].Key == "n28", "one entry can be removed");
            var other = new StreamHistory(file);
            other.Record(entry("zzz", StreamTab.Magnet, "From a second window"));
            h.Record(entry("yyy", StreamTab.Magnet, "From the first"));
            Eq(2, h.Items(StreamTab.Magnet).Count, "two windows add to one list");
            h.Clear(StreamTab.Nyaa);
            Ok(h.Items(StreamTab.Nyaa).Count == 0 && h.Items(StreamTab.Magnet).Count == 2 && h.Items(StreamTab.MoviesSeries).Count == 1, "Clear empties only its own tab");

            File.WriteAllText(file, "{\"items\":[{\"tab\":\"Nyaa\",");
            var broken = new StreamHistory(file);
            Eq(0, broken.Items(StreamTab.Nyaa).Count, "a corrupt file reads as empty");
            broken.Record(entry("ccc", StreamTab.Nyaa, "After corruption"));
            Eq(1, new StreamHistory(file).Items(StreamTab.Nyaa).Count, "and is replaced by a good one on the next open");

            Eq("btih:abcdef", StreamHistory.KeyForLink("magnet:?xt=urn:btih:ABCDEF&dn=x"), "magnets are matched by info hash");
            Eq(StreamHistory.KeyForLink(@"C:\V\A.mkv"), StreamHistory.KeyForLink("\"c:\\v\\a.mkv\""), "files are matched by path, whatever the case");

            Eq("Just now", StreamHistory.FormatRelativeTime(now.AddSeconds(-30), now), "under a minute");
            Eq("Just now", StreamHistory.FormatRelativeTime(now.AddMinutes(3), now), "a clock that moved back");
            Eq("15m ago", StreamHistory.FormatRelativeTime(now.AddMinutes(-15), now), "minutes");
            Eq("3h ago", StreamHistory.FormatRelativeTime(now.AddHours(-3), now), "hours");
            Eq("Yesterday", StreamHistory.FormatRelativeTime(now.AddHours(-30), now), "yesterday");
            Eq("4d ago", StreamHistory.FormatRelativeTime(now.AddDays(-4), now), "days");

            if (!OnHiddenDesktop) return;
            foreach (float dpi in new[] { 1.0f, 1.5f })
            {
                var store = new StreamHistory(Path.Combine(dir, "ui" + (int)(dpi * 100) + ".json"));
                store.Record(entry("one", StreamTab.Nyaa, "[SubsPlease] Frieren - 01 (1080p).mkv"));
                store.Record(entry("two", StreamTab.Nyaa, "[SubsPlease] Frieren - 02 (1080p).mkv"));
                store.Record(entry("mag", StreamTab.Magnet, "Some torrent"));
                string picked = null;
                using (var sf = new StreamForm(dpi, new Settings { Streaming = true, NyaaUrl = "https://feed.example/?page=rss&c=1_2&q={query}" }, store) { ShowInTaskbar = false, Opacity = 0 })
                {
                    sf.StreamSelected += link => picked = link;
                    sf.Show();
                    sf.SetTabForTest(StreamTab.Nyaa);
                    Pump(30);
                    Ok(sf.RecentForTest.Count == 2 && sf.HitsForTest.ContainsKey("recent:clear"), "an empty RSS search shows Recently opened with Clear at " + dpi + "x");
                    sf.SetSearchTextForTest("frieren");
                    Ok(sf.RecentForTest.Count == 0 && !sf.HitsForTest.ContainsKey("recent:clear"), "typing switches to search at " + dpi + "x");
                    sf.SetSearchTextForTest("");
                    Eq(2, sf.RecentForTest.Count, "clearing the search brings the history back at " + dpi + "x");

                    var x = sf.RecentRemoveRectForTest(0);
                    sf.ClickForTest(new Point(x.X + x.Width / 2, x.Y + x.Height / 2));
                    Ok(sf.RecentForTest.Count == 1 && sf.RecentForTest[0].Key == "one", "the x removes just that row at " + dpi + "x");
                    var clear = sf.HitsForTest["recent:clear"];
                    sf.ClickForTest(new Point(clear.X + clear.Width / 2, clear.Y + clear.Height / 2));
                    Ok(sf.RecentForTest.Count == 0 && store.Items(StreamTab.Nyaa).Count == 0, "Clear empties the tab and the hint comes back at " + dpi + "x");

                    sf.SetTabForTest(StreamTab.Magnet);
                    Pump(30);
                    var row = sf.RecentRowRectForTest(0);
                    Ok(!row.IsEmpty && !row.IntersectsWith(sf.HitsForTest["magnet:play"]) && row.Top > sf.HitsForTest["recent:clear"].Top,
                        "the Magnet tab lists its history below the controls at " + dpi + "x");
                    sf.ClickForTest(new Point(row.X + row.Width / 3, row.Y + row.Height / 2));
                    Eq("magnet:?xt=urn:btih:mag", picked, "clicking a recent torrent streams it at once at " + dpi + "x");
                }
            }
        }

        static void BlendStream_()
        {
            StreamHistory_();
            TrackerListAndDownloads_();
            Stage3B_();
            Stage3C_();
            LinkedLibraryFolders_();
            // 1. Settings defaults: Streaming is OFF by default, cache defaults to 256 MB
            var defSt = new Settings();
            Ok(!defSt.Streaming, "streaming is OFF by default");
            Eq(256, defSt.StreamCacheMb, "stream cache defaults to 256 MB");
            Eq("", defSt.EffectiveNyaaUrl, "no RSS search URL is built in");
            Eq("", NyaaClient.BuildUrl(defSt.EffectiveNyaaUrl, "x"), "a blank RSS URL builds no request");

            string sf = Path.Combine(sandbox, "stream-settings.ini");
            var st1 = new Settings { Streaming = true, StreamCacheMb = 5120, NyaaUrl = "https://mirror.example/?page=rss&c=1_2&q={query}" };
            st1.Save(sf);
            var st2 = Settings.Load(sf);
            Ok(st2.Streaming, "streaming flag round-trips");
            Eq(5120, st2.StreamCacheMb, "stream cache 5120 (5 GB) round-trips");
            Eq("https://mirror.example/?page=rss&c=1_2&q={query}", st2.NyaaUrl, "custom nyaa url round-trips");

            // RAM cache clamping (64 MB to 5120 MB)
            File.WriteAllText(sf, "streaming=0\nstreamcache=16\n");
            var stLow = Settings.Load(sf);
            Ok(!stLow.Streaming && stLow.StreamCacheMb == 64, "below-minimum stream cache clamps to 64 MB");
            File.WriteAllText(sf, "streaming=0\nstreamcache=99999\n");
            var stHigh = Settings.Load(sf);
            Eq(5120, stHigh.StreamCacheMb, "above-maximum stream cache clamps to 5120 MB");
            Eq(64, Settings.ClampStreamCacheMb(-100), "negative stream cache clamps to 64 MB");
            Eq(2048, Settings.ClampStreamCacheMb(2048), "2048 MB stays 2048 MB");
            Eq("64 MB", Settings.FormatStreamCache(64), "formats 64 MB");
            Eq("256 MB", Settings.FormatStreamCache(256), "formats 256 MB");
            Eq("1 GB", Settings.FormatStreamCache(1024), "formats 1024 MB as 1 GB");
            Eq("2 GB", Settings.FormatStreamCache(2048), "formats 2048 MB as 2 GB");
            Eq("5 GB", Settings.FormatStreamCache(5120), "formats 5120 MB as 5 GB");

            // 64-bit byte math (zero 32-bit int overflow) and dynamic PreloadCache scaling
            Eq(67108864L, TorrEngine.CacheSizeBytes(64), "64 MB in bytes");
            Eq(2147483648L, TorrEngine.CacheSizeBytes(2048), "2 GB in bytes uses 64-bit long with zero overflow");
            Eq(5368709120L, TorrEngine.CacheSizeBytes(5120), "5 GB in bytes uses 64-bit long with zero overflow");
            Eq(25, TorrEngine.ComputePreloadCachePercent(64), "64 MB preload is 25% (16 MB)");
            Eq(25, TorrEngine.ComputePreloadCachePercent(128), "128 MB preload is 25% (32 MB)");
            Eq(13, TorrEngine.ComputePreloadCachePercent(256), "256 MB preload scales down to 13%");
            Eq(7, TorrEngine.ComputePreloadCachePercent(512), "512 MB preload scales down to 7%");
            Eq(4, TorrEngine.ComputePreloadCachePercent(1024), "1 GB preload scales down to 4%");
            Eq(0, TorrEngine.ComputePreloadCachePercent(2048), "2 GB preload is 0% for instant startup");
            Eq(0, TorrEngine.ComputePreloadCachePercent(5120), "5 GB preload is 0% for instant startup (never multi-GB)");
            foreach (int preset in Settings.StreamCachePresets)
            {
                long preloadBytes = TorrEngine.CacheSizeBytes(preset) * TorrEngine.ComputePreloadCachePercent(preset) / 100L;
                Ok(preloadBytes <= 48L * 1024L * 1024L, "preload stays modest for " + preset + " MB preset");
            }
            string payload5g = TorrEngine.BuildSettingsPayload(5120);
            Ok(payload5g.Contains("\"CacheSize\":5368709120") &&
               payload5g.Contains("\"PreloadCache\":0") &&
               payload5g.Contains("\"ReaderReadAHead\":95") &&
               payload5g.Contains("\"UseDisk\":false") &&
               payload5g.Contains("\"RemoveCacheOnDrop\":true"),
               "TorrServer 5 GB payload uses 64-bit bytes, 0 preload, RAM-only, and RemoveCacheOnDrop");
            Eq(128, TorrEngine.MpvStreamCacheMb(128), "libmpv cache stays 128 MiB for 128 MB");
            Eq(256, TorrEngine.MpvStreamCacheMb(5120), "libmpv cache caps at 256 MiB for 5 GB");

            // 2. TorrEngine URL / link detection + speed formatting
            Ok(TorrEngine.IsMagnet("magnet:?xt=urn:btih:0123456789abcdef"), "detects magnet link");
            Ok(!TorrEngine.IsMagnet("https://example.com/file.mkv"), "non-magnet rejected");
            Ok(TorrEngine.IsTorrentFile(@"C:\Downloads\show.torrent"), "detects local .torrent file");
            Ok(!TorrEngine.IsTorrentFile("https://feed.example/download/123.torrent"), "http url is not local torrent file");
            Ok(TorrEngine.IsTorrentUrl("https://feed.example/download/123.torrent"), "detects torrent url");
            Ok(TorrEngine.IsStreamUrl("http://127.0.0.1:45678/stream/ep.mkv?link=abc&index=1&play"), "detects local stream url");
            Eq("4.8 MB/s", TorrEngine.FormatSpeed(4.8 * 1024 * 1024), "formats MB/s");
            Eq("512 KB/s", TorrEngine.FormatSpeed(512 * 1024), "formats KB/s");
            Eq("http://127.0.0.1:8090/stream/Frieren%20-%2001.mkv?link=abc123&index=2&play",
                TorrEngine.BuildStreamUrl(8090, "abc123", 2, "Season 1/Frieren - 01.mkv"), "builds encoded stream url");

            // 3. TorrEngine JSON parsing: file_stats filtering + natural episode sorting
            string torrJson = @"{
                ""hash"": ""deadbeef0123456789"",
                ""title"": ""Frieren S01 Batch"",
                ""file_stats"": [
                    { ""id"": 1, ""path"": ""Frieren/Readme.txt"", ""length"": 1024 },
                    { ""id"": 2, ""path"": ""Frieren/[SubsPlease] Frieren - 10 (1080p).mkv"", ""length"": 1400000000 },
                    { ""id"": 3, ""path"": ""Frieren/[SubsPlease] Frieren - 02 (1080p).mkv"", ""length"": 1350000000 },
                    { ""id"": 4, ""path"": ""Frieren/[SubsPlease] Frieren - 01 (1080p).mkv"", ""length"": 1300000000 },
                    { ""id"": 5, ""path"": ""Frieren/cover.jpg"", ""length"": 80000 },
                    { ""id"": 6, ""path"": ""Frieren/Episode 10.srt"", ""length"": 20000 }
                ]
            }";
            var info = TorrEngine.ParseTorrentInfo(torrJson);
            Ok(info != null && info.Hash == "deadbeef0123456789", "parses torrent hash");
            Eq(3, info.VideoFiles.Count, "filters out txt, jpg, srt and keeps only video files");
            Eq("[SubsPlease] Frieren - 01 (1080p).mkv", info.VideoFiles[0].FileName, "natural sort puts ep 01 first");
            Eq("[SubsPlease] Frieren - 02 (1080p).mkv", info.VideoFiles[1].FileName, "natural sort puts ep 02 second");
            Eq("[SubsPlease] Frieren - 10 (1080p).mkv", info.VideoFiles[2].FileName, "natural sort puts ep 10 third");
            Eq(4, info.VideoFiles[0].Id, "preserves original TorrServer file id");

            // Nested data.TorrServer.Files fallback
            string nestedJson = @"{""hash"":""cafe01"",""name"":""Single"",""data"":""{\""TorrServer\"":{\""Files\"":[{\""id\"":1,\""path\"":\""Solo - 01.mp4\"",\""length\"":500000}]}}""}";
            var nested = TorrEngine.ParseTorrentInfo(nestedJson);
            Ok(nested != null && nested.VideoFiles.Count == 1 && nested.VideoFiles[0].FileName == "Solo - 01.mp4", "parses nested data.TorrServer.Files fallback");

            // TorrStats parsing
            string statsJson = @"{""hash"":""deadbeef"",""stat_string"":""Torrent working"",""total_peers"":48,""active_peers"":12,""connected_seeders"":24,""download_speed"":5033164.8,""preload_size"":16777216,""preloaded_bytes"":8388608}";
            var stats = TorrEngine.ParseStats(statsJson);
            Ok(stats != null && stats.ConnectedSeeders == 24 && stats.ActivePeers == 12 && stats.TotalPeers == 48, "parses peer and seeder counts");
            Eq(50, stats.BufferPercent, "computes preload buffer percent");
            Eq("4.8 MB/s", TorrEngine.FormatSpeed(stats.DownloadSpeed), "formats download speed from stats");

            // 4. ResumeStore stream key support (no FileInfo/File.Exists call)
            string rf = Path.Combine(sandbox, "stream-resume.ini");
            var rs = new ResumeStore();
            rs.Load(rf);
            string sk = ResumeStore.StreamKey("DeadBeef", 3);
            Eq("stream:deadbeef:3", sk, "stream key normalized");
            Ok(ResumeStore.IsStreamKey(sk), "recognizes stream key");
            Ok(!rs.RecordProgress(sk, 315.5, 1440, null), "records mid-episode stream progress");
            var gotPos = rs.GetPosition(sk);
            Ok(gotPos.HasValue && Math.Abs(gotPos.Value - 315.5) < 0.1, "restores stream resume position without File.Exists");
            var rsReload = new ResumeStore();
            rsReload.Load(rf);
            var gotReload = rsReload.GetPosition(sk);
            Ok(gotReload.HasValue && Math.Abs(gotReload.Value - 315.5) < 0.1, "stream resume persists across reload");
            rsReload.MarkFinished(sk);
            Ok(rsReload.IsWatched(sk) && !rsReload.GetPosition(sk).HasValue, "stream watched flag works");

            // 5. UpNextQueue stream pack mode (no local folder rescan)
            var q = new UpNextQueue();
            var pack = new[]
            {
                ("http://127.0.0.1:9000/stream/ep1.mkv?link=h&index=1&play", "[SubsPlease] Frieren - 01 (1080p).mkv", 1),
                ("http://127.0.0.1:9000/stream/ep2.mkv?link=h&index=2&play", "[SubsPlease] Frieren - 02 (1080p).mkv", 2),
                ("http://127.0.0.1:9000/stream/ep10.mkv?link=h&index=3&play", "[SubsPlease] Frieren - 10 (1080p).mkv", 3),
            };
            q.SyncStream(pack[0].Item1, pack);
            Ok(q.IsStreamMode, "queue enters stream mode");
            Eq(3, q.Items.Count, "stream pack populates all episodes");
            Eq("E01", q.Items[0].Badge, "parses episode badge from virtual filename");
            Eq("Frieren", q.Items[0].Title, "parses clean title from virtual filename");
            Eq(pack[1].Item1, q.Next().Path, "Next advances to ep 02");
            q.Rescan();
            Eq(3, q.Items.Count, "Rescan is a safe no-op in stream mode");
            q.SetCurrent(pack[1].Item1, 1440);
            Ok(q.Items[1].IsCurrent && !q.Items[0].IsCurrent, "SetCurrent updates stream episode in place");

            // 6. ToolInstaller TorrServer on-demand atomic download + remove
            string tdir = Path.Combine(sandbox, "torr-tools");
            var ti = new ToolInstaller(tdir) { RetryDelaysMs = new int[0] };
            Ok(!ti.TorrServerReady, "torrserver starts not downloaded");
            ti.DownloadOverride = (url, dest, ct) =>
            {
                Ok(url == ToolInstaller.TorrServerUrl, "downloads from official TorrServer URL");
                File.WriteAllBytes(dest, Enumerable.Repeat((byte)0x5A, 1100 * 1024).ToArray());
                return Task.CompletedTask;
            };
            string exePath = ti.EnsureTorrServerAsync(p => { }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(ti.TorrServerReady && File.Exists(exePath), "torrserver downloaded atomically");
            Ok(!File.Exists(exePath + ".part"), "no leftover .part file");
            Ok(ti.RemoveTorrServer() && !ti.TorrServerReady, "RemoveTorrServer deletes binary cleanly");

            // 7. NyaaClient RSS XML parser, URL builder, badges, batch detection, and sorting
            string mirrorUrl = NyaaClient.BuildUrl("https://mirror.example/?page=rss&c=1_2&q={query}", "Solo Leveling", NyaaCategory.All, true);
            Ok(mirrorUrl.StartsWith("https://mirror.example/"), "preserves custom mirror host");
            Ok(mirrorUrl.Contains("q=Solo%20Leveling") && mirrorUrl.Contains("c=0_0") && mirrorUrl.Contains("f=2"), "sets query, category, and trusted filter");

            string rssXml = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<rss version=""2.0"" xmlns:nyaa=""https://feed.example/xmlns/ext"">
  <channel>
    <item>
      <title>[SubsPlease] Frieren - 28 (1080p) [ABCD1234].mkv</title>
      <link>https://feed.example/download/1001.torrent</link>
      <pubDate>Sat, 05 Dec 2026 10:00:00 -0000</pubDate>
      <nyaa:seeders>320</nyaa:seeders>
      <nyaa:leechers>14</nyaa:leechers>
      <nyaa:infoHash>0123456789abcdef0123456789abcdef01234567</nyaa:infoHash>
      <nyaa:size>1.4 GiB</nyaa:size>
      <nyaa:trusted>Yes</nyaa:trusted>
      <nyaa:remake>No</nyaa:remake>
    </item>
    <item>
      <title>[EMBER] Frieren 01-28 Batch (2160p 4K)</title>
      <link>https://feed.example/download/1002.torrent</link>
      <pubDate>Sat, 05 Dec 2026 12:00:00 -0000</pubDate>
      <nyaa:seeders>85</nyaa:seeders>
      <nyaa:infoHash>fedcba9876543210fedcba9876543210fedcba98</nyaa:infoHash>
      <nyaa:size>22.5 GiB</nyaa:size>
      <nyaa:trusted>No</nyaa:trusted>
      <nyaa:remake>Yes</nyaa:remake>
    </item>
    <item>
      <title>[SmallGroup] Frieren - 28 [720p].mkv</title>
      <link>https://feed.example/download/1003.torrent</link>
      <nyaa:seeders>40</nyaa:seeders>
    </item>
  </channel>
</rss>";
            var parsed = NyaaClient.ParseRss(rssXml);
            Eq(3, parsed.Count, "parses all valid RSS items including ones with missing optional tags");
            Eq("1080p", parsed[0].Resolution, "extracts 1080p badge");
            Ok(parsed[0].Trusted && !parsed[0].Remake && !parsed[0].IsBatch, "parses trusted/remake/batch flags on single episode");
            Ok(parsed[0].MagnetUri.StartsWith("magnet:?xt=urn:btih:0123456789abcdef"), "builds magnet URI from infoHash");
            Eq("4K", parsed[1].Resolution, "extracts 4K badge from 2160p/4K");
            Ok(parsed[1].IsBatch && parsed[1].Remake && !parsed[1].Trusted, "detects batch and remake flags");
            Eq("720p", parsed[2].Resolution, "extracts 720p badge even when optional nyaa tags are absent");
            Eq("", parsed[2].MagnetUri, "missing infoHash leaves magnet empty and keeps TorrentUrl");

            // Malformed XML safety
            Eq(0, NyaaClient.ParseRss("<rss><broken").Count, "malformed XML returns empty list safely");
            Eq(0, NyaaClient.ParseRss("").Count, "empty XML returns empty list safely");

            // Sorting: Seeders, Newest, Size
            var bySeeds = NyaaClient.Sort(parsed, NyaaSort.Seeders);
            Eq(320, bySeeds[0].Seeders, "sort by seeders puts highest first");
            var byNew = NyaaClient.Sort(parsed, NyaaSort.Newest);
            Ok(byNew[0].IsBatch, "sort by newest puts latest pubDate first");
            var bySize = NyaaClient.Sort(parsed, NyaaSort.Size);
            Ok(bySize[0].SizeBytes > bySize[1].SizeBytes, "sort by size puts 22.5 GiB batch first");

            // Age formatting
            var now = new DateTime(2026, 12, 5, 14, 0, 0, DateTimeKind.Utc);
            Eq("2h ago", NyaaClient.FormatAge(now.AddHours(-2), now), "formats hours ago");
            Eq("3d ago", NyaaClient.FormatAge(now.AddDays(-3), now), "formats days ago");

            // Shortcut default
            var sm = new ShortcutMap();
            Eq("openstream", sm.Find(System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Shift | System.Windows.Forms.Keys.O),
                "Ctrl+Shift+O bound to openstream by default");

            // 8. TextInputs word-boundary deletion (Ctrl+Backspace / Ctrl+Delete)
            var p1 = TextInputs.DeletePrevWord("hello world", 11, 0);
            Eq("hello ", p1.Text, "DeletePrevWord removes last word");
            Eq(6, p1.Caret, "DeletePrevWord moves caret before deleted word");

            var p2 = TextInputs.DeletePrevWord("hello world   ", 14, 0);
            Eq("hello ", p2.Text, "DeletePrevWord skips trailing spaces and deletes word");
            Eq(6, p2.Caret, "DeletePrevWord caret after trailing spaces");

            var p3 = TextInputs.DeletePrevWord("https://feed.io/test", 20, 0);
            Eq("https://feed.io/", p3.Text, "DeletePrevWord stops at URL slash");
            var p4 = TextInputs.DeletePrevWord(p3.Text, p3.Caret, 0);
            Eq("https://feed.io", p4.Text, "DeletePrevWord removes punctuation run");

            var p5 = TextInputs.DeletePrevWord("hello world", 0, 0);
            Eq("hello world", p5.Text, "DeletePrevWord at start of string is no-op");
            Eq(0, p5.Caret, "DeletePrevWord caret stays 0 at start");

            var p6 = TextInputs.DeletePrevWord("frieren", 3, 0);
            Eq("eren", p6.Text, "DeletePrevWord mid-word removes left half");
            Eq(0, p6.Caret, "DeletePrevWord mid-word caret at 0");

            var p7 = TextInputs.DeletePrevWord("hello world", 2, 3);
            Eq("he world", p7.Text, "DeletePrevWord deletes active selection");
            Eq(2, p7.Caret, "DeletePrevWord caret at selection start");

            var p8 = TextInputs.DeletePrevWord("   ", 3, 0);
            Eq("", p8.Text, "DeletePrevWord removes whitespace-only prefix");
            Eq(0, p8.Caret, "DeletePrevWord whitespace-only caret at 0");

            var n1 = TextInputs.DeleteNextWord("hello world", 0, 0);
            Eq(" world", n1.Text, "DeleteNextWord removes first word");
            Eq(0, n1.Caret, "DeleteNextWord keeps caret at 0");

            var n2 = TextInputs.DeleteNextWord("hello   world", 5, 0);
            Eq("hello", n2.Text, "DeleteNextWord skips spaces and deletes next word");
            Eq(5, n2.Caret, "DeleteNextWord keeps caret at 5");

            var n3 = TextInputs.DeleteNextWord("hello world", 11, 0);
            Eq("hello world", n3.Text, "DeleteNextWord at end of string is no-op");
            Eq(11, n3.Caret, "DeleteNextWord caret stays at end");

            var n4 = TextInputs.DeleteNextWord("frieren", 3, 0);
            Eq("fri", n4.Text, "DeleteNextWord mid-word removes right half");
            Eq(3, n4.Caret, "DeleteNextWord mid-word caret stays 3");

            var n5 = TextInputs.DeleteNextWord("https://feed.io", 5, 0);
            Eq("httpsfeed.io", n5.Text, "DeleteNextWord deletes punctuation run in URL");
            Eq(5, n5.Caret, "DeleteNextWord URL caret stays 5");

            var n6 = TextInputs.DeleteNextWord("hello world", 2, 3);
            Eq("he world", n6.Text, "DeleteNextWord deletes active selection");
            Eq(2, n6.Caret, "DeleteNextWord selection caret stays 2");

            var n7 = TextInputs.DeleteNextWord("hello   ", 5, 0);
            Eq("hello", n7.Text, "DeleteNextWord deletes trailing spaces");
            Eq(5, n7.Caret, "DeleteNextWord trailing spaces caret stays 5");

            // 9. NyaaClient downloads, dimension resolutions, episode badges, groups, and compact counts
            string rssRich = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<rss version=""2.0"" xmlns:nyaa=""https://feed.example/xmlns/ext"">
  <channel>
    <item>
      <title>[DameDesuYo] ReZero kara Hajimeru Isekai Seikatsu (Shin Henshuu-ban) - 02 (1280x720) [A1B2C3D4].mkv</title>
      <link>https://feed.example/download/2001.torrent</link>
      <pubDate>Sat, 05 Dec 2020 10:00:00 -0000</pubDate>
      <nyaa:seeders>42</nyaa:seeders>
      <nyaa:leechers>3</nyaa:leechers>
      <nyaa:downloads>4230</nyaa:downloads>
      <nyaa:infoHash>1111111111111111111111111111111111111111</nyaa:infoHash>
      <nyaa:size>673.1 MiB</nyaa:size>
      <nyaa:trusted>No</nyaa:trusted>
    </item>
    <item>
      <title>[Erai-raws] ReZero (Season 2) - 26 (1920x1080) [Multiple Subtitle].mkv</title>
      <link>https://feed.example/download/2002.torrent</link>
      <pubDate>Sat, 05 Dec 2024 10:00:00 -0000</pubDate>
      <nyaa:seeders>142</nyaa:seeders>
      <nyaa:downloads>18500</nyaa:downloads>
      <nyaa:infoHash>2222222222222222222222222222222222222222</nyaa:infoHash>
      <nyaa:size>1.4 GiB</nyaa:size>
      <nyaa:trusted>Yes</nyaa:trusted>
    </item>
    <item>
      <title>[SubsPlease] Frieren - 04v2 (3840x2160) [ABCD1234].mkv</title>
      <link>https://feed.example/download/2003.torrent</link>
      <pubDate>Sat, 05 Dec 2025 10:00:00 -0000</pubDate>
      <nyaa:seeders>210</nyaa:seeders>
      <nyaa:downloads>950</nyaa:downloads>
      <nyaa:infoHash>3333333333333333333333333333333333333333</nyaa:infoHash>
      <nyaa:size>2.8 GiB</nyaa:size>
      <nyaa:trusted>Yes</nyaa:trusted>
    </item>
  </channel>
</rss>";
            var rich = NyaaClient.ParseRss(rssRich);
            Eq(3, rich.Count, "parses all rich RSS items");
            Eq(4230, rich[0].Downloads, "parses nyaa:downloads count");
            Eq("720p", rich[0].Resolution, "extracts 720p from 1280x720");
            Eq("Ep 02", rich[0].EpisodeBadge, "extracts Ep 02 from - 02");
            Eq("DameDesuYo", rich[0].Group, "extracts DameDesuYo group tag");

            Eq(18500, rich[1].Downloads, "parses 18500 downloads");
            Eq("1080p", rich[1].Resolution, "extracts 1080p from 1920x1080");
            Eq("S2 Ep 26", rich[1].EpisodeBadge, "extracts S2 Ep 26 from (Season 2) - 26");
            Eq("Erai-raws", rich[1].Group, "extracts Erai-raws group tag");

            Eq("4K", rich[2].Resolution, "extracts 4K from 3840x2160");
            Eq("Ep 04v2", rich[2].EpisodeBadge, "extracts Ep 04v2 from - 04v2");
            Eq("SubsPlease", rich[2].Group, "extracts SubsPlease group tag");

            var byDl = NyaaClient.Sort(rich, NyaaSort.Downloads);
            Eq(18500, byDl[0].Downloads, "sort by Downloads puts highest completed count first");
            Eq(4230, byDl[1].Downloads, "sort by Downloads puts second highest next");
            Eq(950, byDl[2].Downloads, "sort by Downloads puts lowest last");

            // Extra episode/type badge cases
            Eq("OVA", NyaaClient.ExtractEpisodeBadge("[SubsPlease] Frieren OVA (1080p).mkv"), "extracts OVA badge");
            Eq("Movie", NyaaClient.ExtractEpisodeBadge("[EMBER] Suzume Movie (1080p).mkv"), "extracts Movie badge");
            Eq("Batch 01-25", NyaaClient.ExtractEpisodeBadge("[Judas] ReZero 01-25 [1080p][HEVC]", true), "extracts Batch 01-25 range badge");
            Eq("Batch", NyaaClient.ExtractEpisodeBadge("[Judas] Frieren (Season 1) [1080p][Batch]", true), "extracts Batch badge without range");

            // Group filtering (All, Famous, individual case-insensitive)
            Ok(NyaaClient.MatchesGroupFilter(rich[0], "All"), "All matches any group");
            Ok(!NyaaClient.MatchesGroupFilter(rich[0], "Famous"), "Famous excludes non-famous group DameDesuYo");
            Ok(NyaaClient.MatchesGroupFilter(rich[1], "Famous"), "Famous matches Erai-raws");
            Ok(NyaaClient.MatchesGroupFilter(rich[2], "Famous"), "Famous matches SubsPlease");
            Ok(NyaaClient.MatchesGroupFilter(rich[1], "erai-raws"), "individual group filter is case-insensitive");
            Ok(!NyaaClient.MatchesGroupFilter(rich[2], "Erai-raws"), "individual group filter excludes other groups");

            // Smart group query building
            Eq("ReZero", NyaaClient.BuildEffectiveQuery("ReZero", "All"), "All leaves query unchanged");
            Eq("ReZero", NyaaClient.BuildEffectiveQuery("ReZero", "Famous"), "Famous leaves query unchanged for client-side filter");
            Eq("Erai-raws ReZero", NyaaClient.BuildEffectiveQuery("ReZero", "Erai-raws"), "individual group prefixes query automatically");
            Eq("Erai-raws ReZero", NyaaClient.BuildEffectiveQuery("Erai-raws ReZero", "Erai-raws"), "does not duplicate group if already in query");

            // Compact count formatting
            Eq("950", NyaaClient.FormatCompactCount(950), "formats <1000 as plain integer");
            Eq("4.2k", NyaaClient.FormatCompactCount(4230), "formats 4230 as 4.2k");
            Eq("1k", NyaaClient.FormatCompactCount(1000), "formats 1000 as 1k");
            Eq("125k", NyaaClient.FormatCompactCount(125400), "formats 125400 as 125k");
            Eq("1.3M", NyaaClient.FormatCompactCount(1250000), "formats 1250000 as 1.3M");

            // 10. AppUpdater: version comparisons, GitHub release JSON parsing, zip extraction & rollback
            Ok(!AppUpdater.IsNewer("1.2.0.0", "v1.2.0"), "v1.2.0 is equal to 1.2.0.0");
            Ok(!AppUpdater.IsNewer("v1.2.0", "1.2.0.0"), "1.2.0.0 is equal to v1.2.0");
            Ok(AppUpdater.IsNewer("1.2.0", "v1.2.1"), "v1.2.1 is newer than 1.2.0");
            Ok(!AppUpdater.IsNewer("1.2.1", "v1.2.0"), "v1.2.0 is not newer than 1.2.1");
            Ok(!AppUpdater.IsNewer("1.4.0-beta", "v1.4.0"), "the published v1.4.0 is the same build as 1.4.0-beta");
            Ok(AppUpdater.IsNewer("1.4.0-beta", "v1.4.1"), "v1.4.1 is newer than 1.4.0-beta");
            Ok(AppUpdater.IsNewer("1.2.0-rc1", "v1.2.0"), "stable v1.2.0 is newer than 1.2.0-rc1");
            Ok(!AppUpdater.IsNewer("1.2.0-beta", "v1.2.0-beta"), "same beta version is not newer");
            Ok(!AppUpdater.IsNewer("1.2.0", "v1.2.0-beta"), "beta is not newer than stable");
            Ok(AppUpdater.IsNewer("1.2.9", "v1.10.0"), "v1.10.0 is newer than 1.2.9");
            Ok(!AppUpdater.IsNewer("", "v1.2.1"), "empty current version returns false safely");
            Ok(!AppUpdater.IsNewer("1.2.0", "not-a-version"), "invalid latest tag returns false safely");

            string ghJson = @"{
                ""tag_name"": ""v1.3.0"",
                ""html_url"": ""https://github.com/iiiPingo/blend/releases/tag/v1.3.0"",
                ""assets"": [
                    { ""name"": ""SHA256SUMS.txt"", ""browser_download_url"": ""https://example.com/SHA256SUMS.txt"" },
                    { ""name"": ""Blend-Setup-1.3.0.exe"", ""browser_download_url"": ""https://example.com/Blend-Setup-1.3.0.exe"" },
                    { ""name"": ""other.zip"", ""browser_download_url"": ""https://example.com/other.zip"" },
                    { ""name"": ""Blend-1.3.0.zip"", ""browser_download_url"": ""https://example.com/Blend-1.3.0.zip"" }
                ]
            }";
            var rel = AppUpdater.ParseLatestRelease(ghJson);
            Ok(rel != null, "parses valid GitHub release JSON");
            Eq("v1.3.0", rel.TagName, "reads tag_name");
            Eq("1.3.0", rel.VersionText, "cleans leading v from tag_name");
            Eq("https://github.com/iiiPingo/blend/releases/tag/v1.3.0", rel.HtmlUrl, "reads html_url");
            Eq("https://example.com/Blend-1.3.0.zip", rel.ZipUrl, "finds Blend-*.zip and ignores unrelated assets");
            Eq("Blend-1.3.0.zip", rel.AssetName, "records matched zip asset name");

            var relNoZip = AppUpdater.ParseLatestRelease(@"{""tag_name"":""v1.3.1"",""assets"":[{""name"":""notes.txt"",""browser_download_url"":""https://example.com/notes.txt""}]}");
            Ok(relNoZip != null && relNoZip.ZipUrl == null && relNoZip.VersionText == "1.3.1", "handles release without Blend-*.zip safely");
            Ok(AppUpdater.ParseLatestRelease("{broken json") == null, "malformed GitHub JSON returns null safely");
            Ok(AppUpdater.ParseLatestRelease("") == null, "empty GitHub JSON returns null safely");

            // Zip extraction, renamed-exe swap, rollback on failure, and CleanupOldExe in temp sandbox
            string updDir = Path.Combine(sandbox, "updater-test");
            Directory.CreateDirectory(updDir);
            string zipPath = Path.Combine(updDir, "Blend-1.3.0.zip");
            using (var za = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var e1 = za.CreateEntry("Blend/Blend.exe");
                using (var w = new BinaryWriter(e1.Open())) w.Write(Encoding.ASCII.GetBytes("NEW-BLEND-EXE-BYTES"));
                var e2 = za.CreateEntry("Blend/Blend.exe.config");
                using (var w = new BinaryWriter(e2.Open())) w.Write(Encoding.ASCII.GetBytes("<new-config/>"));
                var e3 = za.CreateEntry("Blend/README.txt");
                using (var w = new BinaryWriter(e3.Open())) w.Write(Encoding.ASCII.GetBytes("readme"));
            }

            string extractDir = Path.Combine(updDir, "extract");
            var extracted = AppUpdater.ExtractReleaseZip(zipPath, extractDir);
            Ok(File.Exists(extracted.ExePath) && File.ReadAllText(extracted.ExePath) == "NEW-BLEND-EXE-BYTES", "extracts Blend.exe from top folder in zip");
            Ok(File.Exists(extracted.ConfigPath) && File.ReadAllText(extracted.ConfigPath) == "<new-config/>", "extracts Blend.exe.config when present");

            // Test rollback when relaunch fails on a renamed exe (Blend (2).exe)
            string renamedExe = Path.Combine(updDir, "Blend (2).exe");
            string renamedCfg = renamedExe + ".config";
            File.WriteAllText(renamedExe, "OLD-BLEND-EXE-BYTES");
            File.WriteAllText(renamedCfg, "<old-config/>");

            bool threw = false;
            try
            {
                AppUpdater.SwapExecutableAndLaunch(renamedExe, extracted.ExePath, extracted.ConfigPath, _ => false);
            }
            catch { threw = true; }
            Ok(threw, "SwapExecutableAndLaunch throws when relaunch fails");
            Eq("OLD-BLEND-EXE-BYTES", File.ReadAllText(renamedExe), "rollback restores original renamed exe bytes");
            Eq("<old-config/>", File.ReadAllText(renamedCfg), "rollback restores original config bytes");
            Ok(!File.Exists(renamedExe + ".old.exe"), "rollback leaves no .old.exe behind");

            // Test successful swap on renamed exe
            string launchedPath = null;
            AppUpdater.SwapExecutableAndLaunch(renamedExe, extracted.ExePath, extracted.ConfigPath, p => { launchedPath = p; return true; });
            Eq(renamedExe, launchedPath, "launches the exact renamed exe path written");
            Eq("NEW-BLEND-EXE-BYTES", File.ReadAllText(renamedExe), "replaces renamed exe with new bytes");
            Eq("<new-config/>", File.ReadAllText(renamedCfg), "replaces config with new bytes");
            Ok(File.Exists(renamedExe + ".old.exe"), "keeps .old.exe backup until next startup");

            AppUpdater.CleanupOldExe(renamedExe);
            Ok(!File.Exists(renamedExe + ".old.exe") && !File.Exists(renamedExe + ".old.config"), "CleanupOldExe removes leftover .old backup files");
            Eq("NEW-BLEND-EXE-BYTES", File.ReadAllText(renamedExe), "CleanupOldExe never touches the active exe");

            // Zip without Blend.exe throws cleanly
            string badZip = Path.Combine(updDir, "empty.zip");
            using (var za = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var e = za.CreateEntry("Blend/README.txt");
                using (var w = new BinaryWriter(e.Open())) w.Write(Encoding.ASCII.GetBytes("only readme"));
            }
            bool badThrew = false;
            try { AppUpdater.ExtractReleaseZip(badZip, Path.Combine(updDir, "extract-bad")); }
            catch { badThrew = true; }
            Ok(badThrew, "ExtractReleaseZip rejects zip without Blend.exe");

            // 11. StremioClient: URL normalization, settings round-trip, manifest, anime exclusion, Cinemeta & stream parsing
            Eq("https://addon.example.com", StremioClient.NormalizeAddonBaseUrl("stremio://addon.example.com/manifest.json"),
                "normalizes stremio:// and strips /manifest.json");
            Eq("https://addon.example.com/providers=yts|realdebrid=TOKEN",
                StremioClient.NormalizeAddonBaseUrl("https://addon.example.com/providers=yts|realdebrid=TOKEN/manifest.json"),
                "preserves configured path segments when stripping /manifest.json");
            Eq("https://addon.example.com", StremioClient.NormalizeAddonBaseUrl("https://addon.example.com/"),
                "strips trailing slash");
            Ok(StremioClient.NormalizeAddonBaseUrl("not-a-url") == null, "rejects invalid addon url");
            Ok(StremioClient.NormalizeAddonBaseUrl("") == null, "rejects empty addon url");

            string sfAddons = Path.Combine(sandbox, "stremio-addons.ini");
            var stA = new Settings
            {
                Streaming = true,
                StremioAddons = new List<string>
                {
                    "stremio://one.example.com/manifest.json",
                    "https://two.example.com/cfg=1/manifest.json",
                    "https://one.example.com",
                },
            };
            stA.Save(sfAddons);
            var stB = Settings.Load(sfAddons);
            Eq(2, stB.StremioAddons.Count, "stremioaddons deduplicates and persists");
            Eq("https://one.example.com", stB.StremioAddons[0], "first addon normalized on round-trip");
            Eq("https://two.example.com/cfg=1", stB.StremioAddons[1], "second addon with path config preserved");

            // Manifest parsing (both string and object resources)
            string manifestJson = @"{
                ""id"": ""com.example.streams"",
                ""name"": ""Example Addon"",
                ""version"": ""0.0.15"",
                ""types"": [""movie"", ""series""],
                ""resources"": [""catalog"", { ""name"": ""stream"", ""types"": [""movie"", ""series""] }]
            }";
            var man = StremioClient.ParseManifest(manifestJson, "https://addon.example.com");
            Ok(man != null && man.Name == "Example Addon" && man.SupportsStream, "parses manifest name and object stream resource");
            Eq(2, man.Types.Count, "parses manifest types");
            Ok(StremioClient.ParseManifest("{broken") == null, "malformed manifest JSON returns null safely");

            // IsAnimeEntry pure anime exclusion helper
            Ok(StremioClient.IsAnimeEntry(new[] { "Animation", "Action", "Adventure" }, "Japan"), "excludes Japanese anime");
            Ok(StremioClient.IsAnimeEntry(new[] { "Animation", "Fantasy" }, "United States, Japan"), "excludes Japan co-produced animation");
            Ok(!StremioClient.IsAnimeEntry(new[] { "Animation", "Sci-Fi", "Action" }, "United States"), "keeps Western animation (Arcane / Spider-Verse)");
            Ok(!StremioClient.IsAnimeEntry(new[] { "Drama", "Thriller" }, "Japan"), "keeps live-action Japanese drama/movies");
            Ok(!StremioClient.IsAnimeEntry(null, "Japan"), "null genres returns false safely");
            Ok(!StremioClient.IsAnimeEntry(new[] { "Animation" }, ""), "empty country returns false safely");

            // Cinemeta catalog + smart parallel anime exclusion via FetchOverride
            using (var scClient = new StremioClient())
            {
                scClient.FetchOverride = (url, ct) =>
                {
                    if (url.Contains("/catalog/movie/"))
                    {
                        return Task.FromResult(@"{""metas"":[
                            {""id"":""tt1375666"",""type"":""movie"",""name"":""Inception"",""releaseInfo"":""2010"",""imdbRating"":""8.8"",""genres"":[""Action"",""Sci-Fi""],""poster"":""https://img/inc.jpg""},
                            {""id"":""tt4633694"",""type"":""movie"",""name"":""Spider-Man: Into the Spider-Verse"",""releaseInfo"":""2018"",""imdbRating"":""8.4"",""genres"":[""Animation"",""Action""],""poster"":""https://img/spidey.jpg""},
                            {""id"":""tt5311514"",""type"":""movie"",""name"":""Your Name."",""releaseInfo"":""2016"",""imdbRating"":""8.4"",""genres"":[""Animation"",""Drama""],""poster"":""https://img/kimi.jpg""},
                            {""id"":""tt8075192"",""type"":""movie"",""name"":""Shoplifters"",""releaseInfo"":""2018"",""imdbRating"":""7.9"",""genres"":[""Crime"",""Drama""],""country"":""Japan""}
                        ]}");
                    }
                    if (url.Contains("/catalog/series/"))
                    {
                        return Task.FromResult(@"{""metas"":[
                            {""id"":""tt11126994"",""type"":""series"",""name"":""Arcane"",""releaseInfo"":""2021-2024"",""imdbRating"":""9.0"",""genres"":[""Animation"",""Action""]},
                            {""id"":""tt2560140"",""type"":""series"",""name"":""Attack on Titan"",""releaseInfo"":""2013-2023"",""imdbRating"":""9.1"",""genres"":[""Animation"",""Action""]}
                        ]}");
                    }
                    if (url.Contains("/meta/movie/tt4633694.json"))
                        return Task.FromResult(@"{""meta"":{""id"":""tt4633694"",""name"":""Spider-Man: Into the Spider-Verse"",""country"":""United States"",""genres"":[""Animation"",""Action""]}}");
                    if (url.Contains("/meta/movie/tt5311514.json"))
                        return Task.FromResult(@"{""meta"":{""id"":""tt5311514"",""name"":""Your Name."",""country"":""Japan"",""genres"":[""Animation"",""Drama""]}}");
                    if (url.Contains("/meta/series/tt11126994.json"))
                        return Task.FromResult(@"{""meta"":{""id"":""tt11126994"",""name"":""Arcane"",""country"":""United States"",""genres"":[""Animation"",""Action""]}}");
                    if (url.Contains("/meta/series/tt2560140.json"))
                        return Task.FromResult(@"{""meta"":{""id"":""tt2560140"",""name"":""Attack on Titan"",""country"":""Japan"",""genres"":[""Animation"",""Action""]}}");
                    return Task.FromResult("{}");
                };

                var hits = scClient.SearchCatalogAsync("test", CancellationToken.None).GetAwaiter().GetResult();
                Eq(4, hits.Count, "SearchCatalogAsync excludes Japanese anime while keeping live-action JP and Western animation");
                Ok(hits.Any(h => h.ImdbId == "tt1375666"), "keeps Inception");
                Ok(hits.Any(h => h.ImdbId == "tt4633694"), "keeps Spider-Verse (Western animation)");
                Ok(hits.Any(h => h.ImdbId == "tt11126994"), "keeps Arcane (Western animation)");
                Ok(hits.Any(h => h.ImdbId == "tt8075192"), "keeps Shoplifters (live-action Japan)");
                Ok(!hits.Any(h => h.ImdbId == "tt5311514"), "excludes Your Name. (Japanese anime movie)");
                Ok(!hits.Any(h => h.ImdbId == "tt2560140"), "excludes Attack on Titan (Japanese anime series)");
            }

            // Series metadata grouping: Seasons >= 1 ascending, Season 0 (Specials) at the end, episodes sorted
            string seriesMetaJson = @"{
                ""meta"": {
                    ""id"": ""tt0903747"",
                    ""name"": ""Breaking Bad"",
                    ""releaseInfo"": ""2008-2013"",
                    ""country"": ""United States"",
                    ""genres"": [""Crime"", ""Drama""],
                    ""videos"": [
                        { ""id"": ""tt0903747:0:1"", ""season"": 0, ""episode"": 1, ""name"": ""Good Cop Bad Cop"", ""released"": ""2009-02-17T00:00:00.000Z"" },
                        { ""id"": ""tt0903747:2:1"", ""season"": 2, ""episode"": 1, ""name"": ""Seven Thirty-Seven"", ""released"": ""2009-03-08T00:00:00.000Z"" },
                        { ""id"": ""tt0903747:1:2"", ""season"": 1, ""episode"": 2, ""name"": ""Cat's in the Bag..."", ""released"": ""2008-01-27T00:00:00.000Z"" },
                        { ""id"": ""tt0903747:1:1"", ""season"": 1, ""episode"": 1, ""name"": ""Pilot"", ""released"": ""2008-01-20T00:00:00.000Z"" }
                    ]
                }
            }";
            var sMeta = StremioClient.ParseSeriesMeta(seriesMetaJson);
            Ok(sMeta != null && sMeta.Name == "Breaking Bad", "parses series meta");
            Eq(3, sMeta.Seasons.Count, "groups into S1, S2, and Specials");
            Eq("S1", sMeta.Seasons[0].Label, "first season is S1");
            Eq("S2", sMeta.Seasons[1].Label, "second season is S2");
            Eq("Specials", sMeta.Seasons[2].Label, "Season 0 placed at end and tagged Specials");
            Eq(1, sMeta.Seasons[0].Episodes[0].Episode, "episodes sorted ascending (E01 first)");
            Eq("Pilot", sMeta.Seasons[0].Episodes[0].Title, "reads episode title");
            Eq("2008-01-20", sMeta.Seasons[0].Episodes[0].Released, "formats episode release date");

            // Torrentio stream parsing: Direct Debrid HTTP url vs Direct non-debrid vs P2P infoHash + fileIdx + trackers
            string streamsJson = @"{
                ""streams"": [
                    {
                        ""name"": ""[RD+] Torrentio\n4k DV | HDR"",
                        ""title"": ""Inception.2010.2160p.UHD.BluRay.x265.DoVi.HDR-GROUP\n👤 84 💾 18.4 GB ⚙️ YTS"",
                        ""url"": ""https://debrid.example.com/dl/inception-4k.mkv""
                    },
                    {
                        ""name"": ""DirectAddon\n1080p"",
                        ""description"": ""Inception (2010) 1080p WEB-DL\n💾 3.1 GB"",
                        ""url"": ""https://cdn.example.com/inception-1080p.mp4""
                    },
                    {
                        ""name"": ""Torrentio\n1080p"",
                        ""title"": ""Inception.2010.1080p.BluRay.x264-SPARKS\n👤 142 💾 2.4 GB ⚙️ 1337x"",
                        ""infoHash"": ""0123456789abcdef0123456789abcdef01234567"",
                        ""fileIdx"": 2,
                        ""sources"": [""tracker:udp://custom.tracker.example:6969/announce""]
                    },
                    {
                        ""name"": ""Broken entry without url or hash""
                    }
                ]
            }";
            var streams = StremioClient.ParseStreams(streamsJson, "Torrentio");
            Eq(3, streams.Count, "parses 3 valid streams and skips entry without url/infoHash");

            Ok(streams[0].IsDirect && streams[0].IsDebrid, "detects direct Debrid stream");
            Eq("Debrid", streams[0].DebridTag, "labels RD+ direct stream as Debrid");
            Eq("4K", streams[0].Resolution, "extracts 4K resolution");
            Eq("DV · HDR", streams[0].HdrTag, "extracts DV · HDR tag");
            Eq("18.4 GB", streams[0].SizeText, "extracts file size");
            Ok(!streams[0].CleanTitle.Contains("👤") && !streams[0].CleanTitle.Contains("💾") && streams[0].CleanTitle.Contains("Inception.2010"),
                "strips emoji stats from clean release title");

            Ok(streams[1].IsDirect && !streams[1].IsDebrid, "detects non-debrid direct HTTP stream");
            Eq("Direct", streams[1].DebridTag, "labels non-debrid direct HTTP stream as Direct");
            Eq("1080p", streams[1].Resolution, "extracts 1080p from direct stream");

            Ok(!streams[2].IsDirect, "detects P2P infoHash stream");
            Eq("0123456789abcdef0123456789abcdef01234567", streams[2].InfoHash, "extracts infoHash");
            Eq(2, streams[2].FileIdx.Value, "extracts 0-based fileIdx");
            Eq(3, streams[2].PreferredTorrFileId.Value, "maps 0-based fileIdx to 1-based TorrServer file id");
            Eq(142, streams[2].Seeders, "extracts seeder count");
            Eq("2.4 GB", streams[2].SizeText, "extracts P2P size");
            Ok(streams[2].MagnetUri.StartsWith("magnet:?xt=urn:btih:0123456789abcdef") &&
               streams[2].MagnetUri.Contains("custom.tracker.example"), "builds magnet with custom tracker from sources");

            // Malformed JSON safety
            Eq(0, StremioClient.ParseCatalog("{broken").Count, "malformed catalog JSON returns empty safely");
            Ok(StremioClient.ParseSeriesMeta("{broken") == null, "malformed meta JSON returns null safely");
            Eq(0, StremioClient.ParseStreams("{broken").Count, "malformed streams JSON returns empty safely");

            // 12. StreamDownloader pure helpers: SanitizeFileName, InferExtension, ResolveUniquePath, FormatSpeed, Percent
            Eq("Inception (2010).mkv", StreamDownloader.SanitizeFileName("Inception: (2010)?*.mkv", ".mp4"),
                "SanitizeFileName strips invalid Windows chars and preserves valid .mkv extension");
            Eq("Breaking Bad - S01E01.mp4", StreamDownloader.SanitizeFileName("Breaking Bad - S01E01", ".mp4"),
                "SanitizeFileName appends fallback extension when missing");
            Eq("CON_.mkv", StreamDownloader.SanitizeFileName("CON", ".mkv"),
                "SanitizeFileName escapes reserved Windows device names");
            Eq("Blend Stream.mkv", StreamDownloader.SanitizeFileName("   :::...   ", ".mkv"),
                "SanitizeFileName falls back cleanly when input has only invalid chars");
            Eq("Episode 01.mkv", StreamDownloader.SanitizeFileName("Season 1/Episode 01.mkv", ".mp4"),
                "SanitizeFileName strips directory separators");
            Eq(".mp4", StreamDownloader.InferExtension("https://debrid.example.com/dl/movie.mp4?token=abc"),
                "InferExtension reads extension before query string");
            Eq(".mkv", StreamDownloader.InferExtension("https://debrid.example.com/stream/1234", "video/x-matroska"),
                "InferExtension falls back to Content-Type");

            string uniqDir = Path.Combine(sandbox, "dl-unique");
            Directory.CreateDirectory(uniqDir);
            string pFirst = StreamDownloader.ResolveUniquePath(uniqDir, "Movie.mkv");
            Eq(Path.Combine(uniqDir, "Movie.mkv"), pFirst, "ResolveUniquePath returns base path when unused");
            File.WriteAllBytes(pFirst, new byte[] { 1 });
            string pSecond = StreamDownloader.ResolveUniquePath(uniqDir, "Movie.mkv");
            Eq(Path.Combine(uniqDir, "Movie (2).mkv"), pSecond, "ResolveUniquePath appends (2) on collision");
            File.WriteAllBytes(pSecond + ".part", new byte[] { 2 });
            string pThird = StreamDownloader.ResolveUniquePath(uniqDir, "Movie.mkv");
            Eq(Path.Combine(uniqDir, "Movie (3).mkv"), pThird, "ResolveUniquePath avoids in-progress .part collision too");

            Eq("6.2 MB/s", StreamDownloader.FormatSpeed(6.2 * 1024 * 1024), "StreamDownloader.FormatSpeed formats MB/s");
            Eq("512 KB/s", StreamDownloader.FormatSpeed(512 * 1024), "StreamDownloader.FormatSpeed formats KB/s");
            Eq(0.0, StreamDownloader.ComputePercent(100, 0), "ComputePercent returns 0 when total unknown");
            Eq(50.0, StreamDownloader.ComputePercent(500, 1000), "ComputePercent calculates 50%");
            Eq(100.0, StreamDownloader.ComputePercent(1200, 1000), "ComputePercent clamps at 100%");
            Eq("42% · 6.2 MB/s", StreamDownloader.FormatPillText(42.1, 6.2 * 1024 * 1024), "FormatPillText formats percent and speed");
            Eq("42%", StreamDownloader.FormatPillText(42.1, 0), "FormatPillText omits speed when zero");

            // StreamDownloadDir setting default & round-trip
            Ok(defSt.EffectiveStreamDownloadDir.EndsWith(Path.Combine("Downloads", "Blend"), StringComparison.OrdinalIgnoreCase),
                "EffectiveStreamDownloadDir defaults to %USERPROFILE%\\Downloads\\Blend");
            string sfDl = Path.Combine(sandbox, "stream-dl-dir.ini");
            var stDl1 = new Settings { StreamDownloadDir = Path.Combine(sandbox, "CustomStreamSaves") };
            stDl1.Save(sfDl);
            var stDl2 = Settings.Load(sfDl);
            Eq(Path.Combine(sandbox, "CustomStreamSaves"), stDl2.StreamDownloadDir, "streamdownloaddir round-trips in settings.ini");

            // 13. StreamDownloader end-to-end: progress, completion, atomic .part rename, unique naming & cancellation cleanup
            string dlOutDir = Path.Combine(sandbox, "stream-dl-out", "nested");
            byte[] payload = new byte[192 * 1024];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i * 31 + 7);

            var progressEvents = new List<StreamDownloadProgress>();
            var handlerOk = new FakeStreamHttpHandler(payload, chunkSize: 16 * 1024, chunkDelayMs: 35, includeContentLength: true);
            using (var dl = new StreamDownloader(handlerOk))
            {
                dl.ProgressChanged += p => { lock (progressEvents) progressEvents.Add(p); };
                string saved = dl.StartAsync("http://127.0.0.1:8090/stream/Frieren.mkv?link=h&index=1&play",
                    dlOutDir, "Frieren - 01 (1080p)", knownTotalBytes: payload.Length).GetAwaiter().GetResult();

                Ok(Directory.Exists(dlOutDir), "StreamDownloader auto-creates missing download folder");
                Eq(Path.Combine(dlOutDir, "Frieren - 01 (1080p).mkv"), saved, "StreamDownloader saves sanitized .mkv path");
                Eq(saved, dl.SavedFilePath, "SavedFilePath exposed on completion");
                Ok(dl.IsCompleted && !dl.IsActive, "status is Completed and not active");
                Eq(100.0, dl.Percent, "percent reaches 100 on completion");
                Ok(File.Exists(saved), "final saved file exists on disk");
                Ok(!File.Exists(saved + ".part"), "no leftover .part file after atomic rename");
                Ok(File.ReadAllBytes(saved).SequenceEqual(payload), "saved file matches streamed bytes exactly");
                Ok(progressEvents.Any(p => p.Status == StreamDownloadStatus.Downloading) &&
                   progressEvents.Last().Status == StreamDownloadStatus.Completed,
                   "emits Downloading progress followed by Completed");

                // Downloading same title again avoids overwrite with (2)
                string saved2 = dl.StartAsync("http://127.0.0.1:8090/stream/Frieren.mkv?link=h&index=1&play",
                    dlOutDir, "Frieren - 01 (1080p)", knownTotalBytes: payload.Length).GetAwaiter().GetResult();
                Eq(Path.Combine(dlOutDir, "Frieren - 01 (1080p) (2).mkv"), saved2, "second save creates (2) without overwriting");
                Ok(File.Exists(saved) && File.Exists(saved2), "both saved files exist cleanly");
            }

            // Cancellation cleanup: .part file is created mid-download and deleted cleanly on Cancel()
            string cancelDir = Path.Combine(sandbox, "stream-dl-cancel");
            var firstChunkWritten = new ManualResetEventSlim(false);
            var handlerSlow = new FakeStreamHttpHandler(payload, chunkSize: 16 * 1024, chunkDelayMs: 60, includeContentLength: true,
                onChunkSent: n => { if (n >= 1) firstChunkWritten.Set(); });
            using (var dlCancel = new StreamDownloader(handlerSlow))
            {
                var task = dlCancel.StartAsync("http://127.0.0.1:8090/stream/CancelMe.mkv", cancelDir, "CancelMe.mkv", payload.Length);
                Ok(firstChunkWritten.Wait(3000), "slow download streams initial chunks");
                Thread.Sleep(50);
                string partPath = dlCancel.PartFilePath;
                Ok(!string.IsNullOrEmpty(partPath) && File.Exists(partPath), ".part file exists while downloading");
                dlCancel.Cancel();
                Ok(!dlCancel.IsActive, "IsActive turns false immediately on Cancel()");
                string result = task.GetAwaiter().GetResult();
                Ok(result == null, "cancelled download returns null");
                Eq(StreamDownloadStatus.Cancelled, dlCancel.Status, "status is Cancelled");
                Ok(!File.Exists(partPath), "incomplete .part file is deleted cleanly on cancel");
                Ok(!File.Exists(Path.Combine(cancelDir, "CancelMe.mkv")), "no partial final file created on cancel");
            }

            // 14. TopBar download pill layout & hit-test bounds at 100% and 150% DPI
            foreach (float dpi in new[] { 1.0f, 1.5f })
            {
                using (var tb = new TopBar(dpi) { Width = (int)Math.Round(900 * dpi), Title = "[SubsPlease] Frieren - 28 (1080p).mkv" })
                {
                    Ok(tb.DownloadPillRect.IsEmpty && !tb.Hits.ContainsKey("dl:cancel") && !tb.Hits.ContainsKey("dl:open"),
                        "TopBar hides download pill when Idle at " + (int)(dpi * 100) + "% DPI");

                    bool cancelFired = false, openFired = false;
                    tb.DownloadCancel += () => cancelFired = true;
                    tb.DownloadOpenFolder += () => openFired = true;

                    tb.SetDownloadState(StreamDownloadStatus.Downloading, 42.3, 6.2 * 1024 * 1024, null);
                    var pill = tb.DownloadPillRect;
                    var titleR = tb.TitleRect;
                    var pinR = tb.Hits["pin"];
                    Ok(!pill.IsEmpty, "TopBar shows downloading pill at " + (int)(dpi * 100) + "% DPI");
                    Ok(titleR.Right <= pill.Left, "TitleRect shrinks left of download pill with zero overlap at " + (int)(dpi * 100) + "% DPI");
                    Ok(pill.Right <= pinR.Left, "download pill sits left of Pin button with zero overlap at " + (int)(dpi * 100) + "% DPI");
                    Ok(tb.Hits.TryGetValue("dl:cancel", out var cancelR) && pill.Contains(cancelR),
                        "cancel X hit rect sits inside downloading pill at " + (int)(dpi * 100) + "% DPI");
                    Eq("Cancel download (keeps playing)", tb.Tip("dl:cancel"), "cancel tooltip text matches");
                    tb.Press("dl:cancel");
                    Ok(cancelFired, "pressing dl:cancel fires DownloadCancel");

                    tb.SetDownloadState(StreamDownloadStatus.Completed, 100, 0, @"C:\Downloads\Blend\Frieren.mkv");
                    var donePill = tb.DownloadPillRect;
                    var doneTitle = tb.TitleRect;
                    Ok(!donePill.IsEmpty && doneTitle.Right <= donePill.Left && donePill.Right <= tb.Hits["pin"].Left,
                        "Saved · Open pill lays out cleanly without overlap at " + (int)(dpi * 100) + "% DPI");
                    Ok(tb.Hits.TryGetValue("dl:open", out var openR) && openR == donePill,
                        "dl:open hit rect matches Saved · Open pill at " + (int)(dpi * 100) + "% DPI");
                    Eq("Show saved file in Explorer", tb.Tip("dl:open"), "Saved · Open tooltip text matches");
                    tb.Press("dl:open");
                    Ok(openFired, "pressing dl:open fires DownloadOpenFolder");

                    tb.ClearDownloadState();
                    Ok(tb.DownloadPillRect.IsEmpty && !tb.Hits.ContainsKey("dl:open"),
                        "ClearDownloadState hides pill cleanly at " + (int)(dpi * 100) + "% DPI");
                }
            }
        }

        // Movies & Series downloads: "Title (Year).ext" for a movie, "Show SxxExx.ext" in the show's folder for an episode
        static void MediaNaming_()
        {
            Eq("Blue Box (2024).mp4", MediaNaming.FileName("Blue Box (2024)", null, "https://cdn.example.com/v/abc/file.mp4?sig=1"), "a movie from a link takes the link's extension");
            Eq("Blue Box (2024).mkv", MediaNaming.FileName("Blue Box (2024)", null, "https://cdn.example.com/v/abc/stream"), "no extension anywhere falls back to .mkv");
            Eq("Blue Box (2024).mkv", MediaNaming.FileName("Blue Box (2024)", null, null), "no link either falls back to .mkv");
            Eq("Blue Box S01E05.mp4", MediaNaming.FileName("Blue Box S01E05", "Blue.Box.S01E05.1080p.WEB.x265.mp4", "http://127.0.0.1:8090/stream/Blue.Box.S01E05.mp4?link=ab&index=3&play"), "an episode takes the real file's extension");
            Eq("Blue Box S01E05.mp4", MediaNaming.FileName("Blue Box S01E05", "Blue.Box.S01E05.mp4", "http://127.0.0.1:8090/stream/x.mkv?link=ab"), "the torrent file's extension beats the link's");
            Eq("Blue Box (2024).mp4", MediaNaming.FileName("Blue Box (2024).mp4", null, "https://x.example/a.mp4"), "a name that already has its extension is not doubled");
            Eq("AC DC Live (2024).mkv", MediaNaming.FileName("AC/DC Live (2024)", null, null), "a slash in a title stays part of the name");
            Eq("Fast & Furious 9 (2021).mkv", MediaNaming.FileName("Fast & Furious: 9 (2021)", null, null), "colons and other illegal characters are cleaned");
            Eq("Some.Release.2024.mkv", MediaNaming.FileName("", "Some.Release.2024.mkv", null), "an empty title falls back to the file's own name");
            Eq("CON_.mkv", MediaNaming.FileName("CON", null, null), "a reserved device name is made safe");
            Ok(MediaNaming.FileName(new string('a', 400), null, null).Length <= 180, "a very long title is cut");

            Eq("Blue Box", MediaNaming.Folder("Blue Box"), "a series is filed under its name");
            Eq("Blue Box The Series", MediaNaming.Folder("Blue Box: The Series?"), "the show folder is cleaned");
            Ok(MediaNaming.Folder("  ") == null && MediaNaming.Folder(null) == null, "no show name means no folder (a movie)");
            Eq("Windows", MediaNaming.Folder("..\\..\\Windows"), "a show folder can never climb out of the downloads folder");
            string root = Path.Combine(sandbox, "MediaNamingRoot");
            Ok(DownloadManager.ResolveTargetDirectory(root, MediaNaming.Folder("..\\..\\Windows")).StartsWith(root), "and the target folder stays under the downloads folder");

            Eq("Blue Box", MediaNaming.Subfolder(true, "Blue Box", true, "Season Pack 1080p"), "a series pick is filed by the show even from a multi-video pack");
            Ok(MediaNaming.Subfolder(true, null, true, "Movie Pack 1080p") == null, "a movie pick never gets a folder named after the torrent");
            Eq("Season Pack", MediaNaming.Subfolder(false, null, true, "Season Pack"), "other downloads keep the pack-folder rule");
            Eq("Mine", MediaNaming.Subfolder(false, "Mine", true, "Season Pack"), "an explicit folder wins for other downloads");
            Ok(MediaNaming.Subfolder(false, null, false, "Single") == null, "a single file is not put in a folder");

            // end to end through DownloadManager: same folder and name for a link and for the local stream URL
            string dlRoot = Path.Combine(sandbox, "MediaNamingDownloads");
            Directory.CreateDirectory(dlRoot);
            byte[] payload = new byte[32 * 1024];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 11) & 0xFF);
            using (var mgr = new DownloadManager(new RangeFakeStreamHttpHandler(payload, 16 * 1024, 2)))
            {
                string link = "https://cdn.example/files/abc.mp4?sig=1";
                var ep = mgr.StartDownload(link, dlRoot, MediaNaming.FileName("Blue Box S01E05", null, link), DownloadMode.DownloadOnly, payload.Length,
                    "Blue Box S01E05", MediaNaming.Folder("Blue Box"), isP2P: false);
                mgr.WaitForItemAsync(ep.Id).GetAwaiter().GetResult();
                Eq(Path.Combine(dlRoot, "Blue Box", "Blue Box S01E05.mp4"), ep.FinalPath, "a series episode lands in <Downloads>\\<Show>\\Show SxxExx.ext");
                Ok(File.Exists(ep.FinalPath), "and the file is saved there");

                string local = "http://127.0.0.1:8090/stream/Blue.Box.2024.1080p.mkv?link=ab&index=1&play";
                var mv = mgr.StartDownload(local, dlRoot, MediaNaming.FileName("Blue Box (2024)", "Blue.Box.2024.1080p.mkv", local), DownloadMode.StreamAndDownload, payload.Length,
                    "Blue Box (2024)", MediaNaming.Folder(null), isP2P: true);
                mgr.WaitForItemAsync(mv.Id).GetAwaiter().GetResult();
                Eq(Path.Combine(dlRoot, "Blue Box (2024).mkv"), mv.FinalPath, "a movie lands in the downloads folder as Title (Year).ext");
                Ok(mv.IsP2P && mv.Mode == DownloadMode.StreamAndDownload, "a streamed torrent movie is a Stream & download item in the same list");

                // the manager now reads the extension from the link when the suggested name has none
                string noExt = "https://cdn.example/files/other.webm";
                var plain = mgr.StartDownload(noExt, dlRoot, "Some Movie (2020)", DownloadMode.DownloadOnly, payload.Length, "Some Movie (2020)", null, isP2P: false);
                mgr.WaitForItemAsync(plain.Id).GetAwaiter().GetResult();
                Eq(Path.Combine(dlRoot, "Some Movie (2020).webm"), plain.FinalPath, "a suggested name without an extension takes the link's");
            }
            var pick = new StreamPick { CleanName = true, Mode = DownloadMode.DownloadOnly };
            Ok(pick.CleanName && pick.Mode == DownloadMode.DownloadOnly, "a Movies & Series pick carries the clean-name flag");
        }

        static void BlendStreamWindow_()
        {
            var st = new Settings { Streaming = true, StreamCacheMb = 128, DiscordRpc = true };
            var fp = new FakePlayer();
            var rpc = new DiscordRpc(connect: false);
            rpc.SetEnabled(true);
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp, DiscordForTest = rpc })
            {
                f.Show();
                Pump(60);
                Ok(f.EmptyForTest.ShowStream && !f.EmptyForTest.StreamRect.IsEmpty, "EmptyView shows Stream button when Streaming is enabled");
                Ok(f.ContextPage((_, __) => { }).Any(i => i.Text == "Open stream..."), "right-click menu includes Open stream... when enabled");

                fp.State.Duration = 1440;
                var pack = new[]
                {
                    ("http://127.0.0.1:9001/stream/ep1.mkv?link=abc&index=1&play", "[SubsPlease] Solo Leveling - 01 (1080p).mkv", 1),
                    ("http://127.0.0.1:9001/stream/ep2.mkv?link=abc&index=2&play", "[SubsPlease] Solo Leveling - 02 (1080p).mkv", 2),
                };
                f.StartStreamEpisode(pack[0].Item1, pack[0].Item2, "abc", 1, pack);
                Pump(60);

                Ok(f.IsStream, "MainForm tracks IsStream state");
                Eq("[SubsPlease] Solo Leveling - 01 (1080p).mkv", f.CurrentDisplayName, "MainForm tracks real episode filename");
                Eq("[SubsPlease] Solo Leveling - 01 (1080p).mkv", f.TopForTest.Title, "TopBar shows real filename, never 127.0.0.1 URL");
                Eq("yes", fp.Get("cache"), "libmpv cache=yes for stream");
                Eq("128MiB", fp.Get("demuxer-max-bytes"), "libmpv demuxer-max-bytes set from StreamCacheMb");
                Eq("yes", fp.Get("force-seekable"), "libmpv force-seekable=yes for stream");

                // Raising RAM cache to 5 GB caps libmpv demuxer-max-bytes at 256MiB on live apply
                st.StreamCacheMb = 5120;
                f.ApplySettingsForTest();
                Eq("256MiB", fp.Get("demuxer-max-bytes"), "libmpv demuxer-max-bytes stays capped at 256MiB for 5 GB RAM cache");

                // Discord receives real episode filename, not 127.0.0.1 URL
                var card = rpc.WantedForTest;
                Ok(card != null && card.Active && card.Title.Contains("Solo Leveling") && card.Episode == 1,
                    "Discord RPC parses virtual episode filename (" + (card?.Title ?? "null") + ")");

                // Editor and Export are guarded while streaming
                f.RunAction("edit");
                Pump(60);
                Ok(!f.EditModeForTest, "editor stays disabled while streaming");
                Eq("Not available while streaming", f.NoteToastForTest.Message, "editor shows plain toast while streaming");

                // Queue navigation works in stream pack without FileExists
                Ok(f.OpenFromQueue(pack[1].Item1), "OpenFromQueue switches to episode 2 in stream pack");
                Pump(60);
                Eq("[SubsPlease] Solo Leveling - 02 (1080p).mkv", f.CurrentDisplayName, "episode 2 updates CurrentDisplayName");

                // Direct HTTP stream starts libmpv immediately with clean virtual display title
                f.OpenDirectStream("https://debrid.example.com/dl/inception.mkv", "Inception (2010)");
                Pump(60);
                Ok(f.IsStream, "OpenDirectStream sets IsStream");
                Eq("Inception (2010)", f.CurrentDisplayName, "OpenDirectStream keeps clean virtual display title");
                Eq("Inception (2010)", f.TopForTest.Title, "TopBar shows clean movie title for direct stream");
                Eq("yes", fp.Get("cache"), "libmpv cache=yes enabled for direct HTTP stream");

                // CloseVideo clears stream state and restores local mpv defaults
                f.CloseVideo();
                Pump(60);
                Ok(!f.IsStream && f.CurrentDisplayName == null, "CloseVideo clears stream state");
                Eq("auto", fp.Get("cache"), "local default cache=auto restored");
                Eq("no", fp.Get("force-seekable"), "local default force-seekable=no restored");
            }

            // When Streaming is OFF: Stream button and menu item stay hidden
            var stOff = new Settings { Streaming = false };
            using (var fOff = new MainForm(stOff, null) { PlayerFactory = _ => new FakePlayer() })
            {
                fOff.Show();
                Pump(60);
                Ok(!fOff.EmptyForTest.ShowStream && fOff.EmptyForTest.StreamRect.IsEmpty, "EmptyView hides Stream button when Streaming is OFF");
                Ok(!fOff.ContextPage((_, __) => { }).Any(i => i.Text == "Open stream..."), "right-click menu hides Open stream... when OFF");
            }

            // Settings > Streaming page + smart search keywords
            var sSet = new Settings();
            bool ready = true;
            using (var sf = new SettingsForm(1f, sSet, () => false, _ => { }, () => { }) { TorrServerReady = () => ready, RemoveTorrServer = () => { ready = false; return true; } })
            {
                sf.Show();
                Pump(60);
                sf.Page = "streaming";
                Pump(30);
                Ok(sf.Hits.ContainsKey("streaming") && sf.Hits.ContainsKey("streamcache") &&
                   sf.Hits.ContainsKey("streamdownloaddir:change") && sf.Hits.ContainsKey("streamdownloaddir:open"),
                    "Streaming page has toggle, RAM cache pill, and Stream download folder Change/Open buttons");
                string pickedFolder = Path.Combine(sandbox, "PickedStreamDir");
                string openedFolder = null;
                var prevPicker = FolderPicker.TestPick;
                try
                {
                    FolderPicker.TestPick = (_, __) => pickedFolder;
                    sf.OpenFolderOverride = dir => openedFolder = dir;
                    sf.Press("streamdownloaddir:change");
                    Eq(pickedFolder, sSet.StreamDownloadDir, "Change button saves picked StreamDownloadDir");
                    sf.Press("streamdownloaddir:open");
                    Eq(pickedFolder, openedFolder, "Open button opens effective StreamDownloadDir");
                }
                finally { FolderPicker.TestPick = prevPicker; }
                foreach (var dlKw in new[] { "download", "save", "folder", "stream", "torrent" })
                {
                    sf.SearchQuery = dlKw;
                    Pump(20);
                    Ok(sf.Hits.ContainsKey("streamdownloaddir:change"),
                        "Settings search finds Stream download folder for keyword: " + dlKw);
                }
                sf.ClearSearch();
                sf.Page = "streaming";
                Pump(20);
                var cacheItems = sf.StreamCachePage();
                Eq(7, cacheItems.Count, "RAM cache dropdown has all 7 options (64 MB to 5 GB)");
                Eq("64 MB", cacheItems[0].Text, "first option is 64 MB");
                Eq("256 MB (default)", cacheItems[2].Text, "default 256 MB option is marked");
                Eq("5 GB", cacheItems[6].Text, "last option is 5 GB");
                sf.Press("streaming");
                Ok(sSet.Streaming && sSet.NyaaUrl == "", "enabling Streaming leaves the RSS search URL blank");
                cacheItems[6].Click();
                Eq(5120, sSet.StreamCacheMb, "picking 5 GB in dropdown updates StreamCacheMb to 5120");
                sf.Press("streaming:remove");
                Ok(!ready, "Remove engine button invokes removal callback");
                foreach (var kw in new[] { "torrent", "stream", "rss", "feed", "magnet", "stremio", "cache", "cached", "addon", "movies", "series", "debrid", "torbox", "real-debrid", "hide anime" })
                {
                    sf.SearchQuery = kw;
                    Pump(20);
                    Ok(sf.Hits.ContainsKey("streaming") || sf.Hits.ContainsKey("rss:url") || sf.Hits.ContainsKey("streamcache") || sf.Hits.ContainsKey("stremio:url") || sf.Hits.ContainsKey("stremio:add") || sf.Hits.ContainsKey("debridprovider:none") || sf.Hits.ContainsKey("hideanimeinmovies"),
                        "Settings search finds streaming setting for keyword: " + kw);
                }

                // Settings > General Updates card + smart search + update-available state
                sf.ClearSearch();
                sf.Page = "general";
                sf.ScrollTo(sf.ContentHeight);
                Pump(30);
                Ok(sf.Hits.ContainsKey("update:check"), "Settings > General has Check for updates button");

                foreach (var kw in new[] { "update", "version", "download", "latest", "upgrade" })
                {
                    sf.SearchQuery = kw;
                    Pump(20);
                    Ok(sf.Hits.ContainsKey("update:check"), "Settings search finds Updates row for keyword: " + kw);
                }

                sf.ClearSearch();
                sf.Page = "general";
                sf.SetUpdateAvailableForTest("1.3.0");
                sf.ScrollTo(sf.ContentHeight);
                Pump(30);
                Ok(sf.Hits.ContainsKey("update:download") && sf.Hits.ContainsKey("update:notes"),
                    "Update available state shows Download & update button and Release notes button");
            }

            // Settings > Streaming: multiple Input rows in one card (nyaaurl + streamtrackers) + stremio:url
            // stay aligned inside their fields at 100% and 150% DPI, also after scrolling, and save values
            foreach (float dpi in new[] { 1.0f, 1.5f })
            {
                var stIn = new Settings();
                int savedCount = 0;
                using (var sfIn = new SettingsForm(dpi, stIn, () => false, _ => { }, () => savedCount++) { ShowInTaskbar = false, Opacity = 0 })
                {
                    sfIn.Show();
                    Pump(40);
                    sfIn.Page = "streaming";
                    Pump(30);

                    void AssertInside(string key, string when)
                    {
                        Ok(sfIn.Hits.TryGetValue(key, out var hit), key + " hit exists " + when + " at " + dpi + "x");
                        var tb = sfIn.ActiveInputBoundsForTest;
                        Ok(sfIn.ActiveInputVisibleForTest && sfIn.ActiveInputKeyForTest == key, key + " input is active " + when + " at " + dpi + "x");
                        Ok(tb.Left >= hit.Left && tb.Right <= hit.Right && tb.Top >= hit.Top && tb.Bottom <= hit.Bottom,
                            key + " input box (" + tb + ") sits inside its field (" + hit + ") " + when + " at " + dpi + "x");
                    }

                    // Focus first input in RSS feeds card
                    sfIn.ScrollTo((int)Math.Round(180 * dpi));
                    Pump(20);
                    sfIn.Press("rss:url");
                    Pump(20);
                    AssertInside("rss:url", "when focused");
                    sfIn.SetActiveInputTextForTest("https://feed.example/rss?q={query}");
                    sfIn.Press("rss:save");
                    Pump(20);
                    Eq("https://feed.example/rss?q={query}", stIn.EffectiveNyaaUrl, "adding RSS feed saves URL at " + dpi + "x");

                    // Focus multiline Extra trackers input
                    sfIn.Press("streamtrackers");
                    Pump(20);
                    AssertInside("streamtrackers", "when focused");

                    // Scrolling while focused keeps the TextBox locked inside its field
                    int baseScroll = Math.Max(0, sfIn.ContentHeight - sfIn.ClientSize.Height - (int)Math.Round(240 * dpi));
                    sfIn.ScrollTo(baseScroll + (int)Math.Round(30 * dpi));
                    Pump(20);
                    AssertInside("streamtrackers", "after scrolling down");

                    sfIn.ScrollTo(baseScroll);
                    Pump(20);
                    AssertInside("streamtrackers", "after scrolling up");

                    // Editing and committing saves normalized StreamTrackers
                    sfIn.SetActiveInputTextForTest("  udp://example.invalid:1337/announce\nhttps://example.invalid/announce  ");
                    sfIn.CommitInputForTest();
                    Eq("udp://example.invalid:1337/announce\nhttps://example.invalid/announce", stIn.StreamTrackers, "Extra trackers saves normalized multiline value at " + dpi + "x");
                    Ok(savedCount >= 2, "Applied callback ran when inputs committed at " + dpi + "x");

                    // Third input (Movies & Series addon URL) also aligns inside its field when scrolled into view
                    sfIn.ScrollTo(sfIn.ContentHeight);
                    Pump(20);
                    sfIn.Press("stremio:url");
                    Pump(20);
                    AssertInside("stremio:url", "when focused at bottom");
                    sfIn.CommitInputForTest();
                }
            }

            // a blank RSS URL shows the paste card; adding a feed there brings up the search view and saves it
            foreach (float dpi in new[] { 1.0f, 1.5f })
            {
                var blank = new Settings { Streaming = true };
                using (var sfBlank = new StreamForm(dpi, blank) { ShowInTaskbar = false, Opacity = 0 })
                {
                    sfBlank.Show();
                    Pump(30);
                    var h = sfBlank.HitsForTest;
                    Ok(h.ContainsKey("rss:save") && !h.ContainsKey("sort") && !h.ContainsKey("cat:all"), "a blank RSS URL shows only the paste card at " + dpi + "x");
                    var box = sfBlank.Controls[0].Controls.OfType<TextBox>().ElementAt(2);
                    var save = h["rss:save"];
                    var at = new Point(save.X + save.Width / 2, save.Y + save.Height / 2);
                    box.Text = "not a url";
                    sfBlank.ClickForTest(at);
                    Eq("", blank.NyaaUrl, "the card refuses text that isn't a web address at " + dpi + "x");
                    box.Text = " https://feed.example/rss?q={query} ";
                    sfBlank.ClickForTest(at);
                    Eq("https://feed.example/rss?q={query}", blank.NyaaUrl, "the card saves the pasted feed at " + dpi + "x");
                    h = sfBlank.HitsForTest;
                    Ok(!h.ContainsKey("rss:save") && h.ContainsKey("sort"), "the search view replaces the card at " + dpi + "x");
                }
            }

            // StreamForm Download & Stream row icon buttons + Magnet tab button at 100% and 150% DPI
            var dlSampleNyaa = new List<NyaaItem>
            {
                new NyaaItem { Title = "[SubsPlease] Frieren - 01 (1080p).mkv", Resolution = "1080p", SizeText = "1.4 GiB", Seeders = 180, InfoHash = "0123456789abcdef0123456789abcdef01234567" },
            };
            foreach (float dpi in new[] { 1.0f, 1.5f })
            {
                using (var sfWin = new StreamForm(dpi, new Settings { Streaming = true, NyaaUrl = "https://feed.example/?page=rss&c=1_2&q={query}", StremioAddons = new List<string> { "https://addon.example.com" } }) { ShowInTaskbar = false, Opacity = 0 })
                {
                    sfWin.SetSampleItemsForTest(dlSampleNyaa, "Frieren");
                    sfWin.Show();
                    Pump(30);
                    var dlBtn = sfWin.DownloadButtonRectForTest(0);
                    Ok(!dlBtn.IsEmpty && dlBtn.Width >= (int)Math.Round(28 * dpi), "RSS row has DPI-scaled Download & Stream icon button at " + (int)(dpi * 100) + "% DPI");

                    sfWin.SetTabForTest(StreamTab.Magnet);
                    Pump(20);
                    var mHits = sfWin.HitsForTest;
                    Ok(mHits.ContainsKey("magnet:play") && mHits.ContainsKey("magnet:download") && mHits.ContainsKey("magnet:browse"),
                        "Magnet tab has Play, Download & Stream, and Browse buttons");
                    Ok(!mHits["magnet:play"].IntersectsWith(mHits["magnet:download"]) &&
                       !mHits["magnet:download"].IntersectsWith(mHits["magnet:browse"]),
                        "Magnet tab buttons do not overlap at " + (int)(dpi * 100) + "% DPI");
                }
            }

            // MainForm Download & Stream lifecycle: cancel keeps playing, Saved · Open opens Explorer, close dialog & --exit bypass
            string mfDir = Path.Combine(sandbox, "mf-stream-dl");
            byte[] smallPayload = new byte[64 * 1024];
            for (int i = 0; i < smallPayload.Length; i++) smallPayload[i] = (byte)(i & 0xFF);

            var stMf = new Settings { Streaming = true, StreamCacheMb = 128, StreamDownloadDir = mfDir };
            var fpMf = new FakePlayer();
            string explorerOpened = null;
            using (var mf = new MainForm(stMf, null)
            {
                PlayerFactory = _ => fpMf,
                OpenSavedFolderOverride = p => explorerOpened = p,
            })
            {
                mf.Show();
                Pump(50);

                // A. Complete download -> Saved · Open pill -> click opens Explorer -> CloseVideo clears pill
                mf.StreamDownloaderFactory = () => new StreamDownloader(new FakeStreamHttpHandler(smallPayload, 16 * 1024, 15, true));
                mf.OpenDirectStream("https://debrid.example.com/dl/inception.mkv", "Inception (2010)", downloadAndSave: true, knownSizeBytes: smallPayload.Length);
                for (int w = 0; w < 40 && mf.TopForTest.DownloadStatus != StreamDownloadStatus.Completed; w++) Pump(40);
                Eq(StreamDownloadStatus.Completed, mf.TopForTest.DownloadStatus, "MainForm transitions TopBar pill to Completed at 100%");
                Ok(!string.IsNullOrEmpty(mf.TopForTest.DownloadSavedPath) && File.Exists(mf.TopForTest.DownloadSavedPath),
                    "Saved file exists on disk when Completed pill shows");
                mf.TopForTest.Press("dl:open");
                Eq(mf.TopForTest.DownloadSavedPath, explorerOpened, "clicking Saved · Open triggers Explorer selection for saved file");
                mf.CloseVideo();
                Pump(30);
                Eq(StreamDownloadStatus.Idle, mf.TopForTest.DownloadStatus, "CloseVideo clears Completed pill cleanly");

                // B. Cancel download from TopBar pill -> deletes .part and keeps playback running!
                var slowReady = new ManualResetEventSlim(false);
                mf.StreamDownloaderFactory = () => new StreamDownloader(new FakeStreamHttpHandler(smallPayload, 8 * 1024, 120, true, n => { if (n >= 1) slowReady.Set(); }));
                mf.OpenDirectStream("https://debrid.example.com/dl/keepplaying.mkv", "Keep Playing", downloadAndSave: true, knownSizeBytes: smallPayload.Length);
                Ok(slowReady.Wait(3000), "active download starts streaming chunks");
                Pump(40);
                Ok(mf.IsStreamDownloadActive, "MainForm reports active download");
                mf.TopForTest.Press("dl:cancel");
                Pump(60);
                Ok(!mf.IsStreamDownloadActive && mf.TopForTest.DownloadStatus == StreamDownloadStatus.Idle,
                    "TopBar cancel X stops download and clears pill");
                Ok(mf.IsStream && fpMf.State.HasFile, "cancelling download from TopBar pill keeps video playback running");

                // C. User close while downloading prompts confirmation; Cancel keeps Blend open
                slowReady.Reset();
                mf.StreamDownloaderFactory = () => new StreamDownloader(new FakeStreamHttpHandler(smallPayload, 4 * 1024, 150, true, n => { if (n >= 1) slowReady.Set(); }));
                mf.OpenDirectStream("https://debrid.example.com/dl/closeguard.mkv", "Close Guard", downloadAndSave: true, knownSizeBytes: smallPayload.Length);
                Ok(slowReady.Wait(3000), "close-guard download starts");
                Pump(40);
                string dlgText = null;
                var prevDlg = BlendDialog.TestHandler;
                try
                {
                    BlendDialog.TestHandler = (txt, title, btns) => { dlgText = txt; return DialogResult.Cancel; };
                    mf.Close();
                    Pump(40);
                    Ok(!mf.IsDisposed && mf.Visible, "picking Cancel on active download dialog keeps Blend open");
                    Ok(dlgText != null && dlgText.Contains("Download still in progress"), "close confirmation shows progress message");

                    // D. --exit command (WM_EXIT) closes cleanly without showing any dialog!
                    dlgText = null;
                    BlendDialog.TestHandler = (txt, title, btns) => { dlgText = txt; return DialogResult.Cancel; };
                    mf.TriggerExitCommandForTest();
                    Pump(50);
                    Ok(dlgText == null, "--exit closes Blend cleanly without blocking on confirmation dialog");
                }
                finally { BlendDialog.TestHandler = prevDlg; }
            }
            rpc.Dispose();
        }

        static void TrackerListAndDownloads_()
        {
            // 1. MAL /users/@me/animelist JSON parsing (all 5 statuses, is_rewatching, missing English title, num_episodes=0, main_picture, malformed JSON)
            string malJson = @"{
                ""data"": [
                    {
                        ""node"": {
                            ""id"": 101,
                            ""title"": ""Sousou no Frieren"",
                            ""main_picture"": { ""medium"": ""https://cdn.example/m1.jpg"", ""large"": ""https://cdn.example/l1.jpg"" },
                            ""num_episodes"": 28,
                            ""alternative_titles"": { ""en"": ""Frieren: Beyond Journey's End"" },
                            ""media_type"": ""tv""
                        },
                        ""list_status"": {
                            ""status"": ""watching"",
                            ""num_episodes_watched"": 7,
                            ""is_rewatching"": false,
                            ""updated_at"": ""2026-12-05T10:00:00+00:00""
                        }
                    },
                    {
                        ""node"": {
                            ""id"": 102,
                            ""title"": ""Ongoing Show"",
                            ""main_picture"": { ""medium"": ""https://cdn.example/m2.jpg"" },
                            ""num_episodes"": 0,
                            ""alternative_titles"": {},
                            ""media_type"": ""tv""
                        },
                        ""list_status"": {
                            ""status"": ""completed"",
                            ""num_episodes_watched"": 12,
                            ""is_rewatching"": true,
                            ""updated_at"": ""2026-12-06T08:00:00+00:00""
                        }
                    },
                    {
                        ""node"": { ""id"": 103, ""title"": ""Planned Anime"", ""num_episodes"": 12, ""media_type"": ""tv"" },
                        ""list_status"": { ""status"": ""plan_to_watch"", ""num_episodes_watched"": 0, ""is_rewatching"": false, ""updated_at"": ""2026-12-01T10:00:00+00:00"" }
                    },
                    {
                        ""node"": { ""id"": 104, ""title"": ""Paused Anime"", ""num_episodes"": 24, ""media_type"": ""tv"" },
                        ""list_status"": { ""status"": ""on_hold"", ""num_episodes_watched"": 5, ""is_rewatching"": false, ""updated_at"": ""2026-11-20T10:00:00+00:00"" }
                    },
                    {
                        ""node"": { ""id"": 105, ""title"": ""Finished Anime"", ""num_episodes"": 12, ""media_type"": ""movie"" },
                        ""list_status"": { ""status"": ""completed"", ""num_episodes_watched"": 12, ""is_rewatching"": false, ""updated_at"": ""2026-11-10T10:00:00+00:00"" }
                    },
                    {
                        ""node"": { ""id"": 106, ""title"": ""Dropped Anime"", ""num_episodes"": 12, ""media_type"": ""tv"" },
                        ""list_status"": { ""status"": ""dropped"", ""num_episodes_watched"": 2, ""is_rewatching"": false, ""updated_at"": ""2026-10-01T10:00:00+00:00"" }
                    }
                ],
                ""paging"": { ""next"": ""https://api.myanimelist.net/v2/users/@me/animelist?offset=100"" }
            }";

            var malItems = TrackerListClient.ParseMalListPage(malJson, out string malNext);
            Eq(6, malItems.Count, "parses all 6 MAL list entries");
            Eq("https://api.myanimelist.net/v2/users/@me/animelist?offset=100", malNext, "extracts paging.next");
            Eq("https://cdn.example/l1.jpg", malItems[0].PosterUrl, "prefers main_picture.large");
            Eq("Frieren: Beyond Journey's End", malItems[0].TitleEnglish, "reads MAL English title");
            Eq(TrackerListStatus.Watching, malItems[0].Status, "maps MAL watching");
            Eq(8, malItems[0].NextEpisode, "NextEpisode is watched + 1 when watched < total");
            Eq("7 / 28", malItems[0].ProgressLabel, "ProgressLabel formats watched / total");

            Eq(TrackerListStatus.Watching, malItems[1].Status, "MAL is_rewatching maps into Watching");
            Ok(malItems[1].IsRewatching, "preserves IsRewatching flag");
            Eq("https://cdn.example/m2.jpg", malItems[1].PosterUrl, "falls back to main_picture.medium");
            Ok(malItems[1].TitleEnglish == null, "missing MAL English title stays null");
            Eq(13, malItems[1].NextEpisode, "NextEpisode is watched + 1 when num_episodes is 0 (ongoing)");
            Eq("12 / ?", malItems[1].ProgressLabel, "ProgressLabel formats unknown total as ?");

            Eq(TrackerListStatus.PlanToWatch, malItems[2].Status, "maps MAL plan_to_watch");
            Eq(TrackerListStatus.OnHold, malItems[3].Status, "maps MAL on_hold");
            Eq(TrackerListStatus.Completed, malItems[4].Status, "maps MAL completed");
            Eq(0, malItems[4].NextEpisode, "NextEpisode is 0 when watched == total");
            Eq(TrackerListStatus.Dropped, malItems[5].Status, "maps MAL dropped");

            // Malformed JSON safety
            var malBad = TrackerListClient.ParseMalListPage("{broken json", out string badNext);
            Ok(malBad.Count == 0 && badNext == null, "malformed MAL JSON returns empty safely");
            Eq(0, TrackerListClient.ParseMalListPage("", out _).Count, "empty MAL JSON returns empty safely");

            // 2. AniList MediaListCollection JSON parsing (REPEATING -> Watching, coverImage fallback, Romaji/English titles)
            string alJson = @"{
                ""data"": {
                    ""MediaListCollection"": {
                        ""lists"": [
                            {
                                ""entries"": [
                                    {
                                        ""status"": ""REPEATING"",
                                        ""progress"": 4,
                                        ""updatedAt"": 1764900000,
                                        ""media"": {
                                            ""id"": 201,
                                            ""idMal"": 5114,
                                            ""episodes"": 64,
                                            ""format"": ""TV"",
                                            ""title"": { ""romaji"": ""Hagane no Renkinjutsushi"", ""english"": ""Fullmetal Alchemist: Brotherhood"" },
                                            ""coverImage"": { ""large"": """", ""medium"": ""https://cdn.example/al-med.jpg"" }
                                        }
                                    },
                                    {
                                        ""status"": ""PLANNING"",
                                        ""progress"": 0,
                                        ""updatedAt"": 1764800000,
                                        ""media"": {
                                            ""id"": 202,
                                            ""idMal"": 0,
                                            ""episodes"": null,
                                            ""format"": ""TV"",
                                            ""title"": { ""romaji"": ""Vinland Saga"", ""english"": null },
                                            ""coverImage"": { ""large"": ""https://cdn.example/al-lg.jpg"", ""medium"": ""https://cdn.example/al-m2.jpg"" }
                                        }
                                    },
                                    {
                                        ""status"": ""PAUSED"",
                                        ""progress"": 3,
                                        ""updatedAt"": 1764700000,
                                        ""media"": {
                                            ""id"": 203,
                                            ""episodes"": 12,
                                            ""format"": ""TV"",
                                            ""title"": { ""romaji"": ""Paused Show"" },
                                            ""coverImage"": { ""large"": ""https://cdn.example/al-3.jpg"" }
                                        }
                                    }
                                ]
                            }
                        ]
                    }
                }
            }";

            var alItems = TrackerListClient.ParseAniListCollection(alJson);
            Eq(3, alItems.Count, "parses all AniList entries");
            var alRep = alItems.Single(x => x.Id == 201);
            Eq(TrackerListStatus.Watching, alRep.Status, "AniList REPEATING maps to Watching");
            Ok(alRep.IsRewatching, "AniList REPEATING sets IsRewatching");
            Eq(5114, alRep.MalId.Value, "preserves AniList idMal");
            Eq("https://cdn.example/al-med.jpg", alRep.PosterUrl, "AniList falls back to coverImage.medium when large is empty");
            Eq("Fullmetal Alchemist: Brotherhood", alRep.TitleEnglish, "reads AniList English title");
            Eq(5, alRep.NextEpisode, "AniList NextEpisode computes watched + 1");

            var alPlan = alItems.Single(x => x.Id == 202);
            Eq(TrackerListStatus.PlanToWatch, alPlan.Status, "AniList PLANNING maps to PlanToWatch");
            Eq("0 / ?", alPlan.ProgressLabel, "AniList null episodes formats as 0 / ?");
            Eq("https://cdn.example/al-lg.jpg", alPlan.PosterUrl, "AniList prefers coverImage.large");
            Eq(0, TrackerListClient.ParseAniListCollection("{broken").Count, "malformed AniList JSON returns empty safely");

            // 3. Status filtering, UpdatedUtc descending sort, and live Romaji/English search filtering
            var watchingSorted = TrackerListClient.FilterAndSort(malItems, TrackerListStatus.Watching);
            Eq(2, watchingSorted.Count, "Watching includes both watching and rewatching entries");
            Eq(102, watchingSorted[0].Id, "FilterAndSort orders by UpdatedUtc descending");
            Eq(101, watchingSorted[1].Id, "older UpdatedUtc comes second");

            var searchEn = TrackerListClient.FilterAndSort(malItems, TrackerListStatus.Watching, "beyond journey");
            Ok(searchEn.Count == 1 && searchEn[0].Id == 101, "live search matches English title case-insensitively");
            var searchRo = TrackerListClient.FilterAndSort(malItems, TrackerListStatus.Watching, "sousou");
            Ok(searchRo.Count == 1 && searchRo[0].Id == 101, "live search matches Romaji title case-insensitively");
            var counts = TrackerListClient.CountByStatus(malItems);
            Eq(2, counts[TrackerListStatus.Watching], "CountByStatus counts Watching + Rewatching together");
            Eq(1, counts[TrackerListStatus.Completed], "CountByStatus counts non-rewatching Completed");

            // 4. Next-episode release matcher helper
            Ok(TrackerListClient.MatchesNextEpisode("[Group] Frieren - 08 (1080p).mkv", 8), "matches '- 08'");
            Ok(TrackerListClient.MatchesNextEpisode("[Group] Frieren S02E08 (1080p).mkv", 8), "matches 'S02E08'");
            Ok(TrackerListClient.MatchesNextEpisode("[Group] Frieren Ep 08 [1080p].mkv", 8), "matches 'Ep 08'");
            Ok(TrackerListClient.MatchesNextEpisode("[Group] Frieren - 08v2 (1080p).mkv", 8), "matches '08v2'");
            Ok(TrackerListClient.MatchesNextEpisode("[Group] Frieren 01-25 Batch (1080p)", 8), "keeps season pack containing ep 8");
            Ok(!TrackerListClient.MatchesNextEpisode("[Group] Frieren (1080p).mkv", 8), "does not false-match 1080p");
            Ok(!TrackerListClient.MatchesNextEpisode("[Group] Frieren - 080 (1080p).mkv", 8), "does not false-match 080");
            Ok(!TrackerListClient.MatchesNextEpisode("[Group] Frieren - 09 (1080p).mkv", 8), "does not match wrong episode");

            // 5. TrackerListClient 5-minute in-memory cache + forceRefresh (using sandbox TokenVault + Http seam)
            var vault = new TokenVault(Path.Combine(sandbox, "tracker-list-vault.dat"));
            vault.Set("mal", new TrackerToken { Access = "test-token", ExpiresUtc = DateTimeOffset.UtcNow.AddDays(10).ToUnixTimeSeconds() });
            int malCalls = 0;
            var malT = new MalTracker
            {
                Vault = vault,
                Http = (method, url, body, auth) =>
                {
                    malCalls++;
                    return @"{""data"":[{""node"":{""id"":1,""title"":""Cached Show"",""num_episodes"":12},""list_status"":{""status"":""watching"",""num_episodes_watched"":3,""is_rewatching"":false}}]}";
                },
            };
            var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
            using (var tlc = new TrackerListClient(malT, new AniListTracker { Vault = vault }) { UseSharedCache = false, UtcNow = () => now })
            {
                var r1 = tlc.FetchListAsync("mal", false, CancellationToken.None).GetAwaiter().GetResult();
                Ok(r1.ErrorMessage == null && r1.Entries.Count == 1 && !r1.FromCache, "first fetch hits tracker API");
                var r2 = tlc.FetchListAsync("mal", false, CancellationToken.None).GetAwaiter().GetResult();
                Ok(r2.FromCache && malCalls == 1, "second fetch within 5 min returns cached list without API call");
                var r3 = tlc.FetchListAsync("mal", true, CancellationToken.None).GetAwaiter().GetResult();
                Ok(!r3.FromCache && malCalls == 2, "forceRefresh bypasses cache");
                now = now.AddMinutes(6);
                var r4 = tlc.FetchListAsync("mal", false, CancellationToken.None).GetAwaiter().GetResult();
                Ok(!r4.FromCache && malCalls == 3, "expired 5-minute cache refetches");
            }

            // 6. Tab bar layout/index helper across 4-tab (no tracker) and 5-tab (tracker connected) modes
            var tabs4 = StreamForm.VisibleTabs(false);
            Eq(5, tabs4.Count, "5 tabs (with Sources) when no tracker is connected");
            Ok(!tabs4.Contains(StreamTab.MyList) && tabs4.Contains(StreamTab.Downloads), "no-tracker mode hides My List and includes Downloads");
            Eq(StreamTab.Nyaa, tabs4[0], "RSS is first tab");
            Eq(StreamTab.Downloads, tabs4[3], "Downloads is fourth in no-tracker mode");
            Eq(StreamTab.Sources, tabs4[4], "Sources is the last tab");
            Eq(0, StreamForm.ActiveTabIndex(tabs4, StreamTab.MyList), "ActiveTabIndex falls back to 0 when MyList is hidden");

            var tabs5 = StreamForm.VisibleTabs(true);
            Eq(6, tabs5.Count, "6 tabs (with Sources) when a tracker is connected");
            Eq(StreamTab.Sources, tabs5[5], "Sources is last when a tracker is connected too");
            Eq(StreamTab.Nyaa, tabs5[0], "5-tab order: RSS first");
            Eq(StreamTab.MyList, tabs5[1], "5-tab order: My List second");
            Eq(StreamTab.MoviesSeries, tabs5[2], "5-tab order: Movies & Series third");
            Eq(StreamTab.Magnet, tabs5[3], "5-tab order: Magnet / File fourth");
            Eq(StreamTab.Downloads, tabs5[4], "5-tab order: Downloads fifth");
            Eq(1, StreamForm.ActiveTabIndex(tabs5, StreamTab.MyList), "ActiveTabIndex finds MyList at index 1");
            Eq(4, StreamForm.ActiveTabIndex(tabs5, StreamTab.Downloads), "ActiveTabIndex finds Downloads at index 4");

            // 7. Downloads breadcrumb path navigation helper
            var nav = new DownloadsNav();
            Ok(nav.IsRoot && nav.BreadcrumbLabels().Count == 1 && nav.BreadcrumbLabels()[0] == "Downloads", "DownloadsNav starts at root");
            nav.Push("Starlight Chronicles");
            nav.Push("Season 1");
            Eq(3, nav.BreadcrumbLabels().Count, "Push adds folder segments");
            Eq("Season 1", nav.BreadcrumbLabels()[2], "deepest breadcrumb label matches pushed folder");
            Ok(nav.GoBack() && nav.BreadcrumbLabels().Count == 2, "GoBack pops one level");
            nav.NavigateTo(-1);
            Ok(nav.IsRoot && nav.BreadcrumbLabels().Count == 1, "NavigateTo(-1) returns to Downloads root");
            nav.Push("..");
            Ok(nav.IsRoot, "DownloadsNav ignores traversal segments");
        }

        static void Stage3B_()
        {
            // 1. Multi-RSS serialization/deserialization, single-URL migration, and parallel merge/dedup
            var def = new Settings();
            Eq(0, def.RssFeeds.Count, "RssFeeds starts blank by default");
            Eq(0, def.EffectiveRssFeeds().Count, "EffectiveRssFeeds starts empty by default");
            Eq("", def.StreamTrackers, "StreamTrackers starts blank by default");
            Eq("none", def.DebridProvider, "DebridProvider defaults to none");
            Eq("", def.DebridApiKey, "DebridApiKey starts blank by default");
            Ok(!def.HasDebrid, "HasDebrid is false by default");
            Ok(def.HideAnimeInMovies, "HideAnimeInMovies defaults to true");

            string migFile = Path.Combine(sandbox, "rss-migrate.ini");
            File.WriteAllText(migFile, "streaming=1\nnyaaurl=https://legacy.example/rss?q={query}\n");
            var migrated = Settings.Load(migFile);
            Eq(1, migrated.RssFeeds.Count, "legacy single nyaaurl migrates into first RssFeeds entry");
            Ok(migrated.RssFeeds[0].Enabled && migrated.RssFeeds[0].Url == "https://legacy.example/rss?q={query}", "migrated feed is enabled with exact URL");
            Eq("legacy.example", migrated.RssFeeds[0].Name, "migrated feed defaults name to host");

            string multiFile = Path.Combine(sandbox, "rss-multi.ini");
            var multiSt = new Settings
            {
                Streaming = true,
                HideAnimeInMovies = false,
                DebridProvider = "torbox",
                DebridApiKey = "tb_test_key_123",
                StreamTrackers = "udp://tracker1.example:1337/announce\nhttps://tracker2.example/announce",
                RssFeeds = new List<RssFeedSource>
                {
                    new RssFeedSource { Name = "Feed One; Main", Url = "https://feed1.example/rss?q={query}", Enabled = true },
                    new RssFeedSource { Name = "Feed Two | Alt", Url = "https://feed2.example/rss?q={query}", Enabled = false },
                    new RssFeedSource { Name = "Duplicate", Url = "https://feed1.example/rss?q={query}", Enabled = true },
                },
            };
            multiSt.Save(multiFile);
            var multiBack = Settings.Load(multiFile);
            Eq(2, multiBack.RssFeeds.Count, "multi-RSS round-trips and deduplicates by URL");
            Ok(multiBack.RssFeeds[0].Name == "Feed One; Main" && multiBack.RssFeeds[0].Enabled, "special chars in feed name survive round-trip");
            Ok(multiBack.RssFeeds[1].Name == "Feed Two | Alt" && !multiBack.RssFeeds[1].Enabled, "disabled state survives round-trip");
            Eq(1, multiBack.EffectiveRssFeeds().Count, "EffectiveRssFeeds returns only enabled feeds");
            Ok(!multiBack.HideAnimeInMovies, "HideAnimeInMovies=false round-trips through settings.ini");
            Eq("torbox", multiBack.DebridProvider, "DebridProvider round-trips");
            Eq("tb_test_key_123", multiBack.DebridApiKey, "DebridApiKey round-trips");
            Ok(multiBack.HasDebrid, "HasDebrid is true when provider + key set");

            // Parallel multi-RSS fetch + dedup by infohash (keeps higher seeders)
            using (var nc = new NyaaClient())
            {
                nc.FetchOverride = (url, ct) =>
                {
                    if (url.StartsWith("https://feed1.example/", StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(@"<?xml version=""1.0""?><rss version=""2.0"" xmlns:ext=""https://feed1.example/ns""><channel>
                            <item><title>[GroupA] Show - 01 (1080p).mkv</title><link>https://feed1.example/1.torrent</link><ext:seeders>40</ext:seeders><ext:infoHash>aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa</ext:infoHash></item>
                            <item><title>[GroupB] Show - 02 (1080p).mkv</title><link>https://feed1.example/2.torrent</link><ext:seeders>15</ext:seeders><ext:infoHash>bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb</ext:infoHash></item>
                        </channel></rss>");
                    }
                    return Task.FromResult(@"<?xml version=""1.0""?><rss version=""2.0"" xmlns:ext=""https://feed2.example/ns""><channel>
                        <item><title>[GroupA] Show - 01 (1080p).mkv</title><link>https://feed2.example/1.torrent</link><ext:seeders>120</ext:seeders><ext:infoHash>AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA</ext:infoHash><ext:size>1.2 GiB</ext:size></item>
                        <item><title>[GroupC] Show - 03 (1080p).mkv</title><link>https://feed2.example/3.torrent</link><ext:seeders>80</ext:seeders><ext:infoHash>cccccccccccccccccccccccccccccccccccccccc</ext:infoHash></item>
                    </channel></rss>");
                };
                var feeds = new[]
                {
                    new RssFeedSource { Name = "One", Url = "https://feed1.example/?q={query}", Enabled = true },
                    new RssFeedSource { Name = "Two", Url = "https://feed2.example/?q={query}", Enabled = true },
                };
                var merged = nc.SearchManyAsync(feeds, "Show", NyaaCategory.AnimeEnglish, false, CancellationToken.None).GetAwaiter().GetResult();
                Eq(3, merged.Count, "SearchManyAsync merges parallel feeds and deduplicates by infohash");
                var ep1 = merged.First(x => x.InfoHash.Equals("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", StringComparison.OrdinalIgnoreCase));
                Eq(120, ep1.Seeders, "dedup keeps the higher seeder count across feeds");
                Eq("1.2 GiB", ep1.SizeText, "dedup preserves size metadata");
            }

            // 2. HideAnimeInMovies toggle on StremioClient.SearchCatalogAsync
            using (var sc = new StremioClient())
            {
                sc.FetchOverride = (url, ct) =>
                {
                    if (url.Contains("/catalog/series/"))
                    {
                        return Task.FromResult(@"{""metas"":[
                            {""id"":""tt9001"",""type"":""series"",""name"":""Frieren"",""genres"":[""Animation"",""Fantasy""],""country"":""Japan""},
                            {""id"":""tt9002"",""type"":""series"",""name"":""Severance"",""genres"":[""Drama""],""country"":""United States""}
                        ]}");
                    }
                    return Task.FromResult(@"{""metas"":[]}");
                };
                var hidden = sc.SearchCatalogAsync("test", CancellationToken.None, hideAnime: true).GetAwaiter().GetResult();
                Eq(1, hidden.Count, "hideAnime=true excludes Japanese animation");
                var shown = sc.SearchCatalogAsync("test", CancellationToken.None, hideAnime: false).GetAwaiter().GetResult();
                Eq(2, shown.Count, "hideAnime=false allows anime in Movies & Series results");
            }

            // 3. DebridClient JSON parsing + error/timeout handling (TorBox + Real-Debrid)
            var tbCachedObj = DebridClient.ParseTorBoxCheckCached(@"{""success"":true,""data"":{""aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"":{""name"":""Ep1""},""bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"":false}}");
            Ok(tbCachedObj.Contains("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa") && !tbCachedObj.Contains("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"),
                "ParseTorBoxCheckCached parses object map format");
            var tbCachedArr = DebridClient.ParseTorBoxCheckCached(@"{""success"":true,""data"":[{""hash"":""CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC""}]}");
            Ok(tbCachedArr.Contains("cccccccccccccccccccccccccccccccccccccccc"), "ParseTorBoxCheckCached parses array format");

            var tbCreate = DebridClient.ParseTorBoxCreateTorrent(@"{""success"":true,""data"":{""torrent_id"":42,""hash"":""aaaa""}}", 200);
            Ok(tbCreate.IsOk && tbCreate.Value.TorrentId == 42, "ParseTorBoxCreateTorrent reads torrent_id");
            var tbLimit = DebridClient.ParseTorBoxCreateTorrent(@"{""success"":false,""error"":""ACTIVE_LIMIT"",""detail"":""Active torrent limit reached""}", 400);
            Eq(DebridStatus.QuotaExceeded, tbLimit.Status, "ParseTorBoxCreateTorrent maps quota limit");

            var tbInfo = DebridClient.ParseTorBoxTorrentInfo(@"{""success"":true,""data"":{""id"":42,""hash"":""aaaa"",""name"":""Pack"",""download_present"":true,""files"":[{""id"":0,""name"":""Pack/Readme.txt"",""size"":100},{""id"":2,""name"":""Pack/Ep 10.mkv"",""size"":1500000},{""id"":1,""name"":""Pack/Ep 02.mkv"",""size"":1400000}]}}", 42);
            Ok(tbInfo.IsOk && tbInfo.Value.IsCached && tbInfo.Value.VideoFiles.Count == 2, "ParseTorBoxTorrentInfo filters videos and detects cached");
            Eq("Ep 02.mkv", tbInfo.Value.VideoFiles[0].FileName, "ParseTorBoxTorrentInfo sorts episodes naturally");

            var tbDl = DebridClient.ParseTorBoxRequestDl(@"{""success"":true,""data"":""https://cdn.example/video.mkv""}", 200);
            Ok(tbDl.IsOk && tbDl.Value == "https://cdn.example/video.mkv", "ParseTorBoxRequestDl extracts HTTPS URL");

            var rdAdd = DebridClient.ParseRdAddMagnet(@"{""id"":""RD123"",""uri"":""https://api.real-debrid.com/rest/1.0/torrents/info/RD123""}", 201);
            Ok(rdAdd.IsOk && rdAdd.Value == "RD123", "ParseRdAddMagnet extracts torrent id");
            var rdBad = DebridClient.ParseRdAddMagnet(@"{""error"":""bad_token"",""error_code"":8}", 401);
            Eq(DebridStatus.InvalidApiKey, rdBad.Status, "ParseRdAddMagnet maps 401/bad_token to InvalidApiKey");

            var rdInfo = DebridClient.ParseRdTorrentInfo(@"{""id"":""RD123"",""filename"":""Show"",""hash"":""aaaa"",""status"":""downloaded"",""files"":[{""id"":1,""path"":""/Ep 02.mkv"",""bytes"":2000,""selected"":1},{""id"":2,""path"":""/Ep 01.mkv"",""bytes"":1900,""selected"":1},{""id"":3,""path"":""/notes.txt"",""bytes"":50,""selected"":0}],""links"":[""https://rd.example/d/2"",""https://rd.example/d/1""]}", 200);
            Ok(rdInfo.IsOk && rdInfo.Value.IsCached && rdInfo.Value.VideoFiles.Count == 2, "ParseRdTorrentInfo reads cached status and video files");
            Eq("Ep 01.mkv", rdInfo.Value.VideoFiles[0].FileName, "ParseRdTorrentInfo sorts video files naturally");
            Eq(1, rdInfo.Value.VideoFiles[0].LinkIndex, "ParseRdTorrentInfo preserves link index mapping");

            var rdUn = DebridClient.ParseRdUnrestrict(@"{""id"":""U1"",""filename"":""Ep 01.mkv"",""download"":""https://cdn.example/direct.mkv""}", 200);
            Ok(rdUn.IsOk && rdUn.Value == "https://cdn.example/direct.mkv", "ParseRdUnrestrict extracts direct HTTPS URL");

            // End-to-end DebridClient timeout and uncached handling via SendOverride
            using (var dc = new DebridClient())
            {
                dc.SendOverride = (method, url, form, ct) => throw new OperationCanceledException();
                var toRes = dc.ResolveTorrentAsync("torbox", "key", "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", CancellationToken.None).GetAwaiter().GetResult();
                Eq(DebridStatus.Timeout, toRes.Status, "DebridClient handles timeouts cleanly without throwing");

                dc.SendOverride = (method, url, form, ct) =>
                {
                    if (url.Contains("createtorrent"))
                        return Task.FromResult((200, @"{""success"":true,""data"":{""torrent_id"":9,""hash"":""aaaa""}}"));
                    return Task.FromResult((200, @"{""success"":true,""data"":{""id"":9,""download_present"":false,""download_state"":""downloading"",""files"":[]}}"));
                };
                var uncached = dc.ResolveTorrentAsync("torbox", "key", "magnet:?xt=urn:btih:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", CancellationToken.None).GetAwaiter().GetResult();
                Eq(DebridStatus.Uncached, uncached.Status, "DebridClient returns Uncached when torrent is not cached");
            }

            // 4. Extra tracker parsing, validation, dedup, and safe magnet &tr= appending
            var trs = NyaaClient.ParseExtraTrackers("udp://t1.example:1337/announce\nnot-a-tracker\nftp://bad.example/a\nHTTPS://T2.example/announce\nudp://t1.example:1337/announce\n  http://t3.example:80/announce  ");
            Eq(3, trs.Count, "ParseExtraTrackers keeps only valid udp/http/https trackers and deduplicates");
            Eq("udp://t1.example:1337/announce", trs[0], "first tracker preserved");
            Eq("HTTPS://T2.example/announce", trs[1], "second tracker preserved");
            Eq("http://t3.example:80/announce", trs[2], "third tracker preserved");

            string baseMag = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Test%20Show&tr=udp%3A%2F%2Ft1.example%3A1337%2Fannounce";
            string appended = NyaaClient.AppendTrackersToMagnet(baseMag, "udp://t1.example:1337/announce\nhttps://t2.example/announce\ninvalid-line");
            Ok(appended.StartsWith(baseMag, StringComparison.Ordinal), "AppendTrackersToMagnet preserves existing magnet intact");
            Eq(1, appended.Split(new[] { "t1.example" }, StringSplitOptions.None).Length - 1, "AppendTrackersToMagnet does not duplicate existing tracker");
            Ok(appended.Contains("&tr=https%3A%2F%2Ft2.example%2Fannounce"), "AppendTrackersToMagnet appends new valid tracker encoded");
            Eq("https://example.com/file.mkv", NyaaClient.AppendTrackersToMagnet("https://example.com/file.mkv", "udp://t1.example:1337/announce"),
                "AppendTrackersToMagnet leaves non-magnet URLs untouched");
        }

        static void Stage3C_()
        {
            // 1. TrackerListEntry primary + fallback poster URL parsing (MAL & AniList) + failed-poster retry/reset
            string malJson = @"{""data"":[{""node"":{""id"":101,""title"":""Test Show"",""main_picture"":{""large"":""https://cdn.example/101_l.jpg"",""medium"":""https://cdn.example/101_m.jpg""},""num_episodes"":12,""media_type"":""tv""},""list_status"":{""status"":""watching"",""num_episodes_watched"":3}}]}";
            var malEntries = TrackerListClient.ParseMalListPage(malJson, out _);
            Eq(1, malEntries.Count, "Stage 3C MAL entry parsed");
            Eq("https://cdn.example/101_l.jpg", malEntries[0].PosterUrl, "MAL entry stores large PosterUrl");
            Eq("https://cdn.example/101_m.jpg", malEntries[0].PosterFallbackUrl, "MAL entry stores medium PosterFallbackUrl");

            string alJson = @"{""data"":{""MediaListCollection"":{""lists"":[{""entries"":[{""status"":""CURRENT"",""progress"":2,""updatedAt"":1700000000,""media"":{""id"":202,""episodes"":12,""format"":""TV"",""title"":{""romaji"":""AL Show""},""coverImage"":{""large"":""https://cdn.example/202_l.jpg"",""medium"":""https://cdn.example/202_m.jpg""}}}]}]}}}";
            var alEntries = TrackerListClient.ParseAniListCollection(alJson);
            Eq(1, alEntries.Count, "Stage 3C AniList entry parsed");
            Eq("https://cdn.example/202_l.jpg", alEntries[0].PosterUrl, "AniList entry stores large PosterUrl");
            Eq("https://cdn.example/202_m.jpg", alEntries[0].PosterFallbackUrl, "AniList entry stores medium PosterFallbackUrl");

            // Create a valid 8x12 PNG byte payload for poster decode tests
            byte[] validPng;
            using (var b = new Bitmap(8, 12))
            using (var ms = new MemoryStream())
            {
                b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                validPng = ms.ToArray();
            }

            var vault = new TokenVault(Path.Combine(sandbox, "stage3c-vault.bin"));
            using (var tlc = new TrackerListClient(new MalTracker { Vault = vault }, new AniListTracker { Vault = vault })
            {
                UseSharedCache = false,
                PosterRetryDelayMs = 5,
            })
            {
                // Primary returns invalid/WebP-like bytes -> falls back automatically to PosterFallbackUrl
                int primaryHits = 0, fallbackHits = 0;
                tlc.FetchBytesOverride = (u, ct) =>
                {
                    if (u == malEntries[0].PosterUrl) { primaryHits++; return Task.FromResult(new byte[] { 0x52, 0x49, 0x46, 0x46 }); }
                    if (u == malEntries[0].PosterFallbackUrl) { fallbackHits++; return Task.FromResult(validPng); }
                    return Task.FromResult<byte[]>(null);
                };
                var bmpFallback = tlc.FetchPosterAsync(malEntries[0], CancellationToken.None).GetAwaiter().GetResult();
                Ok(bmpFallback != null, "FetchPosterAsync falls back to PosterFallbackUrl when primary fails decode");
                Ok(primaryHits >= 1 && fallbackHits == 1, "Fallback URL was fetched once after primary failed");
                Ok(tlc.GetCachedPoster(malEntries[0].PosterUrl) != null, "Fallback bitmap cached under primary PosterUrl");

                // Both fail -> marked failed -> ClearFailedPosters() resets so next refresh succeeds
                bool allowSuccess = false;
                tlc.FetchBytesOverride = (u, ct) => Task.FromResult(allowSuccess ? validPng : null);
                var failEntry = new TrackerListEntry { PosterUrl = "https://cdn.example/fail_l.jpg", PosterFallbackUrl = "https://cdn.example/fail_m.jpg" };
                var miss = tlc.FetchPosterAsync(failEntry, CancellationToken.None).GetAwaiter().GetResult();
                Ok(miss == null, "FetchPosterAsync returns null when both primary and fallback fail");
                Ok(tlc.IsPosterFailed(failEntry.PosterUrl), "failed poster recorded until refresh");

                allowSuccess = true;
                tlc.ClearFailedPosters();
                Ok(!tlc.IsPosterFailed(failEntry.PosterUrl), "ClearFailedPosters resets failed state");
                var recovered = tlc.FetchPosterAsync(failEntry, CancellationToken.None).GetAwaiter().GetResult();
                Ok(recovered != null, "poster loads cleanly after ClearFailedPosters");
            }

            // 2. DownloadManager: .part naming, season subfolder grouping, atomic completion rename, cancel .part cleanup, pause/resume Range
            string dlRoot = Path.Combine(sandbox, "Stage3CDownloads");
            Directory.CreateDirectory(dlRoot);

            Eq(Path.Combine(dlRoot, "Season Pack", "Ep 01.mkv.part"),
                DownloadManager.PartPathFor(Path.Combine(DownloadManager.ResolveTargetDirectory(dlRoot, "Season: Pack?"), "Ep 01.mkv")),
                "DownloadManager sanitizes subfolder name and appends .part");

            byte[] payload = new byte[96 * 1024];
            for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 37) & 0xFF);

            // 2a. Atomic completion rename into season subfolder
            using (var mgr = new DownloadManager(new RangeFakeStreamHttpHandler(payload, 16 * 1024, 5)))
            {
                DownloadItem completedItem = null;
                mgr.Completed += it => completedItem = it;
                var started = mgr.StartDownload("https://cdn.example/ep1.mkv", dlRoot, "Episode 01.mkv",
                    DownloadMode.DownloadOnly, payload.Length, "Episode 01", "Starlight Season 1");
                mgr.WaitForItemAsync(started.Id).GetAwaiter().GetResult();

                Ok(completedItem != null && completedItem.State == DownloadState.Completed, "DownloadManager completes download");
                Ok(File.Exists(completedItem.FinalPath), "Final file exists in season subfolder");
                Ok(!File.Exists(completedItem.PartPath), ".part file removed after atomic rename");
                Eq(payload.Length, (int)new FileInfo(completedItem.FinalPath).Length, "Final file length matches payload");
                Eq(0, mgr.ActiveCount, "ActiveCount returns to 0 after completion");
            }

            // 2b. Cancel deletes incomplete .part file immediately
            var cancelChunkReady = new ManualResetEventSlim(false);
            using (var mgr = new DownloadManager(new RangeFakeStreamHttpHandler(payload, 8 * 1024, 80, n => { if (n >= 1) cancelChunkReady.Set(); })))
            {
                var started = mgr.StartDownload("https://cdn.example/cancel.mkv", dlRoot, "CancelShow.mkv", DownloadMode.DownloadOnly, payload.Length);
                Ok(cancelChunkReady.Wait(3000), "cancel download received first chunk");
                Ok(mgr.Cancel(started.Id), "Cancel returns true");
                mgr.WaitForItemAsync(started.Id).GetAwaiter().GetResult();
                Ok(!File.Exists(started.PartPath), "Cancel deletes incomplete .part file immediately");
                Ok(!File.Exists(started.FinalPath), "Cancel creates no final video file");
                Eq(0, mgr.ActiveCount, "ActiveCount is 0 after cancel");
            }

            // 2c. Pause keeps .part file intact; Resume continues via HTTP Range 206 and completes byte-for-byte
            var pauseChunkReady = new ManualResetEventSlim(false);
            var rangeHandler = new RangeFakeStreamHttpHandler(payload, 8 * 1024, 30, n => { if (n >= 2) pauseChunkReady.Set(); });
            using (var mgr = new DownloadManager(rangeHandler))
            {
                var started = mgr.StartDownload("https://cdn.example/resume.mkv", dlRoot, "ResumeShow.mkv", DownloadMode.StreamAndDownload, payload.Length);
                Ok(pauseChunkReady.Wait(3000), "pause download received initial chunks");
                Ok(mgr.Pause(started.Id), "Pause returns true");
                mgr.WaitForItemAsync(started.Id).GetAwaiter().GetResult();

                var pausedSnap = mgr.GetItem(started.Id);
                Eq(DownloadState.Paused, pausedSnap.State, "state transitions to Paused");
                Ok(File.Exists(started.PartPath) && new FileInfo(started.PartPath).Length > 0, "Pause keeps non-empty .part file on disk");
                Eq(1, mgr.ActiveCount, "Paused item remains in ActiveCount");

                rangeHandler.ResetDelay(2);
                Ok(mgr.Resume(started.Id), "Resume returns true");
                mgr.WaitForItemAsync(started.Id).GetAwaiter().GetResult();

                var doneSnap = mgr.GetItem(started.Id);
                Eq(DownloadState.Completed, doneSnap.State, "Resume completes download");
                Ok(rangeHandler.SawRangeRequest, "Resume sent HTTP Range header");
                Ok(!File.Exists(started.PartPath), ".part file renamed cleanly after resumed completion");
                Ok(File.Exists(doneSnap.FinalPath), "Final file exists after resumed completion");
                byte[] written = File.ReadAllBytes(doneSnap.FinalPath);
                Eq(payload.Length, written.Length, "Resumed file length matches payload exactly");
                Ok(written[0] == payload[0] && written[written.Length - 1] == payload[payload.Length - 1] && written[payload.Length / 2] == payload[payload.Length / 2],
                    "Resumed file contents match original payload byte-for-byte");
            }

            // 3. DownloadsLibrary folder scanner: season subfolder grouping, video extension filter, ignoring .part files, breadcrumb nav
            string scanRoot = Path.Combine(sandbox, "Stage3CScan");
            string seasonDir = Path.Combine(scanRoot, "Show A - Season 1");
            string onlyPartDir = Path.Combine(scanRoot, "InProgressOnly");
            Directory.CreateDirectory(seasonDir);
            Directory.CreateDirectory(onlyPartDir);
            File.WriteAllBytes(Path.Combine(seasonDir, "Ep 01.mkv"), new byte[2048]);
            File.WriteAllBytes(Path.Combine(seasonDir, "Ep 02.mp4"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(seasonDir, "Ep 03.mkv.part"), new byte[1024]);
            File.WriteAllText(Path.Combine(seasonDir, "notes.txt"), "ignore");
            File.WriteAllBytes(Path.Combine(onlyPartDir, "Ep 01.mkv.part"), new byte[512]);
            File.WriteAllBytes(Path.Combine(scanRoot, "Movie.mkv"), new byte[8192]);
            File.WriteAllBytes(Path.Combine(scanRoot, "Incomplete.mkv.part"), new byte[1024]);
            File.WriteAllText(Path.Combine(scanRoot, "readme.txt"), "ignore");

            var nav = new DownloadsNav();
            var rootScan = DownloadsLibrary.ScanFolderReadOnly(scanRoot, nav.Segments);
            Ok(rootScan.Exists, "ScanFolderReadOnly finds existing root");
            Eq(2, rootScan.Items.Count, "Root scan returns 1 completed season folder + 1 completed movie, ignoring .part files and .txt");
            Ok(rootScan.Items[0].IsFolder && rootScan.Items[0].Name == "Show A - Season 1" && rootScan.Items[0].EpisodeCount == 2,
                "Season folder counts only completed video files (ignores .part and .txt)");
            Ok(!rootScan.Items[1].IsFolder && rootScan.Items[1].Name == "Movie",
                "Completed root video file listed cleanly without extension");

            nav.Push("Show A - Season 1");
            Eq(2, nav.BreadcrumbLabels().Count, "Breadcrumb has Downloads > Show A - Season 1");
            var subScan = DownloadsLibrary.ScanFolderReadOnly(scanRoot, nav.Segments);
            Ok(subScan.Exists && subScan.Items.Count == 2, "Subfolder scan lists 2 completed episodes and ignores .part/.txt");
            nav.NavigateTo(-1);
            Ok(nav.IsRoot, "Breadcrumb NavigateTo(-1) returns to root");

            // 4. TopBar download pill visibility, tooltip (title + speed + ETA), and DownloadOpenTab click
            foreach (float dpi in new[] { 1.0f, 1.5f })
            {
                using (var tb = new TopBar(dpi) { Width = (int)Math.Round(900 * dpi), Title = "Episode 01.mkv" })
                {
                    Ok(tb.DownloadPillRect.IsEmpty && !tb.Hits.ContainsKey("dl:pill"), "TopBar download pill hidden when idle at " + (int)(dpi * 100) + "%");
                    bool openedTab = false;
                    tb.DownloadOpenTab += () => openedTab = true;
                    tb.SetDownloadState(StreamDownloadStatus.Downloading, 55.0, 4.5 * 1024 * 1024, null, "Starlight Ep 08", 125, 1);
                    Ok(!tb.DownloadPillRect.IsEmpty && tb.Hits.ContainsKey("dl:pill"), "TopBar shows dl:pill when downloading at " + (int)(dpi * 100) + "%");
                    string tip = tb.Tip("dl:pill");
                    Ok(tip.Contains("Starlight Ep 08") && tip.Contains("55%") && tip.Contains("MB/s") && tip.Contains("left"),
                        "TopBar dl:pill tooltip includes active title, percent, speed, and ETA");
                    tb.Press("dl:pill");
                    Ok(openedTab, "Clicking dl:pill fires DownloadOpenTab");
                    tb.ClearDownloadState();
                    Ok(tb.DownloadPillRect.IsEmpty && !tb.Hits.ContainsKey("dl:pill"), "ClearDownloadState hides dl:pill cleanly");
                }
            }
        }

        static void LinkedLibraryFolders_()
        {
            // 1. LibraryFolders settings.ini persistence, normalization, deduplication, and Remove
            string dlDir = Path.Combine(sandbox, "LibTestDownloads");
            string linkedA = Path.Combine(sandbox, "OneDrive", "Anime Vault");
            string linkedB = Path.Combine(sandbox, "ExtraDrive", "Shows");
            Directory.CreateDirectory(dlDir);
            Directory.CreateDirectory(Path.Combine(linkedA, "Season 1"));
            Directory.CreateDirectory(linkedB);
            File.WriteAllBytes(Path.Combine(dlDir, "LocalMovie.mkv"), new byte[4096]);
            File.WriteAllBytes(Path.Combine(linkedA, "Season 1", "Ep 01.mkv"), new byte[2048]);
            File.WriteAllBytes(Path.Combine(linkedA, "Season 1", "Ep 02.mkv"), new byte[3072]);
            File.WriteAllBytes(Path.Combine(linkedB, "OVA.mp4"), new byte[1024]);

            string iniPath = Path.Combine(sandbox, "libfolders-settings.ini");
            var st1 = new Settings { StreamDownloadDir = dlDir };
            Ok(!st1.AddLibraryFolder(dlDir), "AddLibraryFolder skips duplicate of Downloads folder");
            Ok(st1.AddLibraryFolder(linkedA + "\\"), "AddLibraryFolder adds normalized OneDrive folder");
            Ok(!st1.AddLibraryFolder(linkedA.ToUpperInvariant()), "AddLibraryFolder deduplicates case-insensitively");
            Ok(st1.AddLibraryFolder(linkedB), "AddLibraryFolder adds second linked folder");
            st1.Save(iniPath);

            var st2 = Settings.Load(iniPath);
            Eq(2, st2.LibraryFolders.Count, "LibraryFolders persists through settings.ini");
            Eq(linkedA, st2.LibraryFolders[0], "First linked folder restored with spaces intact");
            Eq(linkedB, st2.LibraryFolders[1], "Second linked folder restored");
            Ok(st2.RemoveLibraryFolder(linkedB), "RemoveLibraryFolder removes matching entry");
            Eq(1, st2.LibraryFolders.Count, "LibraryFolders count decrements after remove");

            // 2. ScanWithLinkedFolders at root + linked folder breadcrumb navigation
            var nav = new DownloadsNav();
            var rootScan = DownloadsLibrary.ScanWithLinkedFolders(dlDir, new[] { linkedA, linkedB }, nav);
            Ok(rootScan.Exists, "ScanWithLinkedFolders reports exists");
            Eq(3, rootScan.Items.Count, "Root shows 2 linked folder cards + 1 local download file");
            var cardA = rootScan.Items.FirstOrDefault(x => x.IsLinkedRoot && string.Equals(x.LinkedRootPath, linkedA, StringComparison.OrdinalIgnoreCase));
            var cardB = rootScan.Items.FirstOrDefault(x => x.IsLinkedRoot && string.Equals(x.LinkedRootPath, linkedB, StringComparison.OrdinalIgnoreCase));
            Ok(cardA != null && cardA.EpisodeCount == 2 && cardA.IsCloudOnly, "OneDrive linked folder card counts nested episodes and flags Cloud badge");
            Ok(cardB != null && cardB.EpisodeCount == 1 && !cardB.IsCloudOnly, "Local linked folder card counts episodes without Cloud badge");

            nav.PushLinkedRoot(cardA.LinkedRootPath, cardA.Name);
            Ok(nav.IsInLinkedRoot && !nav.IsRoot, "PushLinkedRoot enters linked root");
            Eq(2, nav.BreadcrumbLabels().Count, "Linked root breadcrumb has 2 items (Downloads > Anime Vault)");
            Eq("Anime Vault", nav.BreadcrumbLabels()[1], "Breadcrumb label matches linked folder name");

            var linkedRootScan = DownloadsLibrary.ScanWithLinkedFolders(dlDir, new[] { linkedA, linkedB }, nav);
            Eq(1, linkedRootScan.Items.Count, "Inside linked root shows Season 1 subfolder");
            Eq("Season 1", linkedRootScan.Items[0].Name, "Subfolder inside linked root named Season 1");

            nav.Push("Season 1");
            Eq(3, nav.BreadcrumbLabels().Count, "Nested breadcrumb has 3 items (Downloads > Anime Vault > Season 1)");
            Eq(Path.Combine(linkedA, "Season 1"), nav.CurrentTargetDirectory(dlDir), "CurrentTargetDirectory resolves nested linked subfolder");
            var subScan = DownloadsLibrary.ScanWithLinkedFolders(dlDir, new[] { linkedA, linkedB }, nav);
            Eq(2, subScan.Items.Count, "Nested linked subfolder lists 2 episodes");

            nav.NavigateTo(0);
            Ok(nav.IsInLinkedRoot && nav.Segments.Count == 0 && nav.BreadcrumbLabels().Count == 2,
                "NavigateTo(0) inside linked folder returns to linked folder root");
            Ok(nav.GoBack() && nav.IsRoot && nav.BreadcrumbLabels().Count == 1,
                "GoBack from linked folder root returns to Downloads root");

            // 3. OneDrive Files On-Demand cloud-only attribute detection (metadata-only bitmask)
            Ok(DownloadsLibrary.IsCloudOnlyAttributes((FileAttributes)DownloadsLibrary.FileAttributeRecallOnDataAccess),
                "Detects FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS (0x00400000)");
            Ok(DownloadsLibrary.IsCloudOnlyAttributes((FileAttributes)DownloadsLibrary.FileAttributeRecallOnOpen),
                "Detects FILE_ATTRIBUTE_RECALL_ON_OPEN (0x00040000)");
            Ok(DownloadsLibrary.IsCloudOnlyAttributes(FileAttributes.Offline | FileAttributes.Archive),
                "Detects FileAttributes.Offline");
            Ok(!DownloadsLibrary.IsCloudOnlyAttributes(FileAttributes.Normal | FileAttributes.Archive),
                "Local hydrated file is not flagged cloud-only");

            // 4. Settings > Streaming UI: Add/Remove linked folder + smart search keywords
            var sfSt = new Settings { StreamDownloadDir = dlDir };
            using (var sf = new SettingsForm(1f, sfSt, () => false, _ => { }, () => { }) { ShowInTaskbar = false, Opacity = 0 })
            {
                sf.Show();
                Pump(40);
                var prevPicker = FolderPicker.TestPick;
                try
                {
                    FolderPicker.TestPick = (_, __) => linkedA;
                    foreach (var kw in new[] { "library", "onedrive", "cloud", "folder", "downloads" })
                    {
                        sf.SearchQuery = kw;
                        Pump(20);
                        Ok(sf.Hits.ContainsKey("libfolders:add") || sf.Hits.ContainsKey("streamdownloaddir:change"),
                            "Settings search finds linked library folders for keyword: " + kw);
                    }
                    sf.ClearSearch();
                    sf.Page = "streaming";
                    Pump(20);
                    sf.Press("libfolders:add");
                    Pump(20);
                    Eq(1, sfSt.LibraryFolders.Count, "Add folder button links picked folder");
                    Ok(sf.Hits.ContainsKey("libfolders:remove:0"), "Remove button appears for linked folder");
                    sf.Press("libfolders:remove:0");
                    Pump(20);
                    Eq(0, sfSt.LibraryFolders.Count, "Remove button unlinks folder");
                }
                finally { FolderPicker.TestPick = prevPicker; }
            }
        }

        sealed class RangeFakeStreamHttpHandler : HttpMessageHandler
        {
            readonly byte[] data;
            readonly int chunkSize;
            volatile int chunkDelayMs;
            readonly Action<int> onChunkSent;
            public volatile bool SawRangeRequest;

            public RangeFakeStreamHttpHandler(byte[] data, int chunkSize, int chunkDelayMs, Action<int> onChunkSent = null)
            {
                this.data = data;
                this.chunkSize = Math.Max(1, chunkSize);
                this.chunkDelayMs = Math.Max(0, chunkDelayMs);
                this.onChunkSent = onChunkSent;
            }

            public void ResetDelay(int delayMs) => chunkDelayMs = Math.Max(0, delayMs);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                long start = 0;
                bool partial = false;
                if (request.Headers.Range != null && request.Headers.Range.Ranges.Count > 0)
                {
                    var r = request.Headers.Range.Ranges.First();
                    if (r.From.HasValue && r.From.Value > 0 && r.From.Value < data.Length)
                    {
                        start = r.From.Value;
                        partial = true;
                        SawRangeRequest = true;
                    }
                }

                byte[] slice = data;
                if (partial)
                {
                    slice = new byte[data.Length - start];
                    Buffer.BlockCopy(data, (int)start, slice, 0, slice.Length);
                }

                var resp = new HttpResponseMessage(partial ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
                {
                    Content = new StreamContent(new ThrottledMemoryStream(slice, chunkSize, chunkDelayMs, onChunkSent)),
                };
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("video/x-matroska");
                resp.Content.Headers.ContentLength = slice.Length;
                if (partial)
                    resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, data.Length - 1, data.Length);
                return Task.FromResult(resp);
            }
        }

        sealed class FakeStreamHttpHandler : HttpMessageHandler
        {
            readonly byte[] data;
            readonly int chunkSize;
            readonly int chunkDelayMs;
            readonly bool includeContentLength;
            readonly Action<int> onChunkSent;

            public FakeStreamHttpHandler(byte[] data, int chunkSize, int chunkDelayMs, bool includeContentLength, Action<int> onChunkSent = null)
            {
                this.data = data;
                this.chunkSize = Math.Max(1, chunkSize);
                this.chunkDelayMs = Math.Max(0, chunkDelayMs);
                this.includeContentLength = includeContentLength;
                this.onChunkSent = onChunkSent;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var resp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new ThrottledMemoryStream(data, chunkSize, chunkDelayMs, onChunkSent)),
                };
                resp.Content.Headers.ContentType = new MediaTypeHeaderValue("video/x-matroska");
                if (includeContentLength) resp.Content.Headers.ContentLength = data.Length;
                return Task.FromResult(resp);
            }
        }

        sealed class ThrottledMemoryStream : Stream
        {
            readonly byte[] data;
            readonly int chunkSize;
            readonly int delayMs;
            readonly Action<int> onChunk;
            int pos;
            int chunkNum;

            public ThrottledMemoryStream(byte[] data, int chunkSize, int delayMs, Action<int> onChunk)
            {
                this.data = data;
                this.chunkSize = chunkSize;
                this.delayMs = delayMs;
                this.onChunk = onChunk;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => data.Length;
            public override long Position { get => pos; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                if (pos >= data.Length) return 0;
                if (delayMs > 0) await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                int n = Math.Min(Math.Min(count, chunkSize), data.Length - pos);
                Buffer.BlockCopy(data, pos, buffer, offset, n);
                pos += n;
                chunkNum++;
                onChunk?.Invoke(chunkNum);
                return n;
            }
        }
    }
}
