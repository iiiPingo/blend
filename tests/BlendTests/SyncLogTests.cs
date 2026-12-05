using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;

namespace Blend
{
    // "MAL doesn't sync on its own": every automatic step writes why it did or didn't update the list
    static partial class Test
    {
        static void SyncLog_()
        {
            // Mark as Watching says what happened on each site instead of swallowing errors
            var vault = new TokenVault(Path.Combine(sandbox, "synclog.dat"));
            vault.Set("mal", new TrackerToken { Access = "t", Refresh = "r", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 86400 });
            var sync = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "synclog-queue.ini"));
            sync.Get("mal").Http = (m, u, b, a) => m == "GET" ? "{\"id\":4224,\"my_list_status\":{\"status\":\"watching\",\"num_episodes_watched\":2}}" : throw new InvalidOperationException("MAL refused the update (400)");
            var r1 = sync.MarkWatchingAsync(new JikanCandidate { MalId = 4224 }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(r1 != null && r1.Count == 1 && r1[0].Contains("MAL") && r1[0].Contains("already watching"), "mark watching: MAL already Watching is reported (" + (r1 == null ? "null" : string.Join("; ", r1)) + ")");
            sync.Get("mal").Http = (m, u, b, a) => m == "GET" ? "{\"id\":4224}" : throw new InvalidOperationException("MAL refused the update (400)");
            var r2 = sync.MarkWatchingAsync(new JikanCandidate { MalId = 4224 }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(r2 != null && r2.Count == 1 && r2[0].Contains("failed") && r2[0].Contains("400"), "mark watching: a MAL error is reported, not swallowed (" + (r2 == null ? "null" : string.Join("; ", r2)) + ")");

            // through the real window: reaching 80% without enough watch time writes why it waits
            new TokenVault(Paths.Trackers).Set("mal", new TrackerToken { Access = "t", Refresh = "r", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 30 * 86400 });
            var tora = AniSkipService.ParseAniListResults(ToradoraAniList)[0];
            string dir = TempFolder("synclog-Toradora");
            string ep2 = Path.Combine(dir, "Toradora - 02.mkv");
            Touch(ep2);
            var st = new Settings { TrackWhen = "percent", TrackPercent = 80, TrackMinMinutes = 3 };
            FakePlayer fp = null;
            long logStart = File.Exists(Paths.CrashLog) ? new FileInfo(Paths.CrashLog).Length : 0;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                f.TrackersForTest.Get("mal").Http = (m, u, b, a) => "{\"id\":4224}";
                f.AniSkipForTest.PostOverride = (u, body, c) => ToradoraAniList;
                f.AniSkipForTest.FetchOverride = (u, c) => null;
                f.AnimeFoldersForTest.Confirm(dir, tora);
                f.Show();
                Pump(80);
                fp.State.Duration = 1420; fp.State.Position = 1200; fp.State.Paused = false;   // seeked straight to 85%
                f.Open(ep2);
                var w = System.Diagnostics.Stopwatch.StartNew();
                while (w.ElapsedMilliseconds < 1000) { fp.RaiseState(); Pump(20); }
            }
            string log = File.Exists(Paths.CrashLog) ? ReadFrom(Paths.CrashLog, logStart) : "";
            Ok(log.Contains("tracker sync: waiting") && log.Contains("needs 180"), "at 80% after a seek, the log says it waits for watch time");
            new TokenVault(Paths.Trackers).Set("mal", null);
        }

        static string ReadFrom(string path, long at)
        {
            using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                s.Position = Math.Min(at, s.Length);
                using (var r = new StreamReader(s)) return r.ReadToEnd();
            }
        }
    }
}
