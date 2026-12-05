using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    static partial class Test
    {
        static void BlendStream_()
        {
            // 1. Settings defaults: Streaming is OFF by default, cache defaults to 128 MB
            var defSt = new Settings();
            Ok(!defSt.Streaming, "streaming is OFF by default");
            Eq(128, defSt.StreamCacheMb, "stream cache defaults to 128 MB");
            Eq(Settings.DefaultNyaaUrl, defSt.EffectiveNyaaUrl, "effective nyaa url falls back to default");

            string sf = Path.Combine(sandbox, "stream-settings.ini");
            var st1 = new Settings { Streaming = true, StreamCacheMb = 256, NyaaUrl = "https://mirror.example/?page=rss&c=1_2&q={query}" };
            st1.Save(sf);
            var st2 = Settings.Load(sf);
            Ok(st2.Streaming, "streaming flag round-trips");
            Eq(256, st2.StreamCacheMb, "stream cache 256 round-trips");
            Eq("https://mirror.example/?page=rss&c=1_2&q={query}", st2.NyaaUrl, "custom nyaa url round-trips");
            File.WriteAllText(sf, "streaming=0\nstreamcache=999\n");
            var st3 = Settings.Load(sf);
            Ok(!st3.Streaming && st3.StreamCacheMb == 128, "invalid stream cache clamps to 128 MB");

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

                // CloseVideo clears stream state and restores local mpv defaults
                f.CloseVideo();
                Pump(60);
                Ok(!f.IsStream && f.CurrentDisplayName == null, "CloseVideo clears stream state");
                Eq("auto", fp.Get("cache"), "local default cache=auto restored");
                Eq("no", fp.Get("force-seekable"), "local default force-seekable=no restored");
            }
            rpc.Dispose();
        }
    }
}
