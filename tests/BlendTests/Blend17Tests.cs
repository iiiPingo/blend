using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // 1.7.0: torrent batches in Up next, next-season hop
    static partial class Test
    {
        // Show\E01,E02  Show\PART2\E13,E14  Show\PART2\S3\E01  Show\Subs\a.ass  Show\NCOP\op.mkv
        static string MakeSeasonTree(string name)
        {
            string show = Path.Combine(sandbox, name, "Show");
            foreach (var rel in new[] { "E01.mkv", "E02.mkv", @"PART2\E13.mkv", @"PART2\E14.mkv", @"PART2\S3\E01.mkv", @"Subs\a.ass", @"NCOP\op.mkv" })
            {
                string p = Path.Combine(show, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                File.WriteAllBytes(p, new byte[16]);
            }
            return show;
        }

        static string Names(UpNextQueue q) => string.Join(",", q.Items.Select(i => Path.GetFileName(Path.GetDirectoryName(i.Path)) + "\\" + Path.GetFileName(i.Path)));

        static void Blend17Season_()
        {
            string show = MakeSeasonTree("season-a");
            Eq(Path.Combine(show, "PART2", "E13.mkv"), FolderList.NextSeasonFirst(show), "the next season is the one subfolder with videos in it");
            Eq(Path.Combine(show, "PART2", "S3", "E01.mkv"), FolderList.NextSeasonFirst(Path.Combine(show, "PART2")), "a season finds the one after it");
            Eq(null, FolderList.NextSeasonFirst(Path.Combine(show, "Subs")), "a folder with no subfolders has no next season");

            var q = new UpNextQueue { NextSeasonLookup = FolderList.NextSeasonFirst };
            q.Sync(Path.Combine(show, "E01.mkv"));
            q.NextSeasonTask.Wait(); Pump(30);
            Eq(@"Show\E01.mkv,Show\E02.mkv,PART2\E13.mkv", Names(q), "Up next ends with the next season's first episode");
            Ok(q.Items.Last().IsNextSeason && !q.Items[0].IsNextSeason, "only the last row is the next-season row");

            q.SetShuffle(true);
            Ok(q.Items.Last().IsNextSeason, "shuffle keeps the next-season row last");
            q.SetShuffle(false);
            q.SetOrder(QueueOrder.NameDesc);
            Ok(q.Items.Last().IsNextSeason && Path.GetFileName(q.Items[0].Path) == "E02.mkv", "sorting moves only the normal rows");
            q.SetOrder(QueueOrder.Auto);
            q.Rescan();
            Ok(q.Items.Count == 3 && q.Items.Last().IsNextSeason, "a rescan keeps the row (cached, no second row)");

            // repeat all loops the folder; the row is entered only by hand or by Repeat off
            q.SetCurrent(Path.Combine(show, "E02.mkv"));
            q.SetRepeat(RepeatMode.All);
            Eq("E01.mkv", Path.GetFileName(q.Next().Path), "Repeat all wraps to the first episode, not the next season");
            Eq("E13.mkv", Path.GetFileName(q.ManualNext().Path), "Next by hand still goes on to the next season");
            q.SetRepeat(RepeatMode.Off);
            Eq("E13.mkv", Path.GetFileName(q.Next().Path), "end of the season plays the next season's first episode");

            // playing the row moves the queue into that folder, which finds its own next season
            q.SetCurrent(Path.Combine(show, "PART2", "E13.mkv"));
            q.NextSeasonTask.Wait(); Pump(30);
            Eq(@"PART2\E13.mkv,PART2\E14.mkv,S3\E01.mkv", Names(q), "the queue follows into the next season's folder");
            Ok(q.Items[0].IsCurrent, "the episode played is the current row");

            // the lookup never blocks, and a late answer for a closed video is dropped
            string show2 = MakeSeasonTree("season-b");
            using (var gate = new ManualResetEventSlim(false))
            {
                var slow = new UpNextQueue { NextSeasonLookup = d => { gate.Wait(5000); return FolderList.NextSeasonFirst(d); } };
                slow.Sync(Path.Combine(show2, "E01.mkv"));
                Eq(2, slow.Items.Count, "Up next is there at once while the next season is still being looked up");
                gate.Set();
                slow.NextSeasonTask.Wait(); Pump(30);
                Eq(3, slow.Items.Count, "the row appears when the lookup is done");

                var closed = new UpNextQueue { NextSeasonLookup = d => { gate.Wait(5000); return FolderList.NextSeasonFirst(d); } };
                gate.Reset();
                closed.Sync(Path.Combine(show2, "E01.mkv"));
                closed.Reset();
                gate.Set();
                closed.NextSeasonTask.Wait(); Pump(30);
                Eq(0, closed.Items.Count, "a late answer after the video was closed adds nothing");
            }

            // removing the row keeps it removed; a stream queue never gets one
            string show3 = MakeSeasonTree("season-c");
            var rm = new UpNextQueue { NextSeasonLookup = FolderList.NextSeasonFirst };
            rm.Sync(Path.Combine(show3, "E01.mkv"));
            rm.NextSeasonTask.Wait(); Pump(30);
            rm.Remove(rm.Items.Last().Path);
            rm.Rescan();
            Eq(2, rm.Items.Count, "a removed next-season row stays removed");
            rm.SyncStream("u/a", new[] { ("u/a", "A.mkv", 1) });
            Ok(!rm.Items.Any(i => i.IsNextSeason), "a stream queue has no next-season row");

            // two candidates: no guess. Subs and the NCOP folder never count.
            string show4 = MakeSeasonTree("season-d");
            Directory.CreateDirectory(Path.Combine(show4, "PART3"));
            File.WriteAllBytes(Path.Combine(show4, "PART3", "E30.mkv"), new byte[16]);
            Eq(null, FolderList.NextSeasonFirst(show4), "two season folders: no guess");
            Directory.Delete(Path.Combine(show4, "PART3"), true);
            Directory.Delete(Path.Combine(show4, "PART2"), true);
            Eq(null, FolderList.NextSeasonFirst(show4), "Subs and an NCOP folder are not seasons");
            Eq(null, FolderList.NextSeasonFirst(Path.Combine(sandbox, "no-such-folder")), "a missing folder has no next season");
            Eq(null, FolderList.NextSeasonFirst(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")), "Downloads is never read for seasons");
        }

        static void Blend17SeasonWindow_()
        {
            string show = MakeSeasonTree("season-w");
            var fp = new FakePlayer();
            using (var f = new MainForm(new Settings(), null) { PlayerFactory = _ => fp })
            {
                f.Show();
                Pump(60);
                fp.State.Duration = 1440;
                f.Open(Path.Combine(show, "E01.mkv"));
                Pump(60);
                f.QueueForTest.NextSeasonTask.Wait(); Pump(60);
                Eq(@"Show\E01.mkv,Show\E02.mkv,PART2\E13.mkv", Names(f.QueueForTest), "the player's Up next lists the next season last");
                f.RunAction("nextvideo"); Pump(60);
                Eq("E02.mkv", Path.GetFileName(fp.State.Path), "Next plays the second episode");
                fp.State.Position = 1440; fp.State.Eof = true;
                fp.Raise(); Pump(80);
                Eq("E13.mkv", Path.GetFileName(fp.State.Path), "the end of the season auto-plays the next season's first episode");
                f.QueueForTest.NextSeasonTask.Wait(); Pump(60);
                Eq(@"PART2\E13.mkv,PART2\E14.mkv,S3\E01.mkv", Names(f.QueueForTest), "Up next now lists that season, then the one after");
            }
        }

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
