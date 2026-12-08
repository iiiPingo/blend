using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Blend
{
    // 1.7.0: torrent batches in Up next
    static partial class Test
    {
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
