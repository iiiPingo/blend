using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Season packs: which files count, what is ticked, and the one-at-a-time download queue (temp folder, fake server).
    static partial class Test
    {
        static void BlendBatchTests_()
        {
            BatchAllowList_();
            BatchExtras_();
            BatchSelection_();
            BatchQueue_();
            BatchPickerClicks_();       // last: it is the only part that makes a control
        }

        static List<BatchEpisode> BatchOf(params string[] paths) =>
            BatchPlan.Build(paths.Select((p, i) => new BatchFile { Id = i + 1, Path = p, FileName = p.Substring(p.LastIndexOf('/') + 1), Size = 1000 }));

        static void BatchAllowList_()
        {
            foreach (var n in new[] { "a.mkv", "a.mp4", "a.webm", "a.avi", "a.mov", "a.m4v", "A.MKV" })
                Ok(BatchPlan.IsVideo(n) && BatchPlan.IsAllowed(n), "video allowed: " + n);
            foreach (var n in new[] { "a.ass", "a.srt", "a.vtt" })
                Ok(BatchPlan.IsSubtitle(n) && BatchPlan.IsAllowed(n), "subtitle allowed: " + n);
            foreach (var n in new[] { "a.exe", "a.mkv.exe", "a.scr", "a.lnk", "a.bat", "a.zip", "a.nfo", "a.txt", "a.ts", "mkv", "", null })
                Ok(!BatchPlan.IsAllowed(n), "file ignored: " + (n ?? "(null)"));

            var info = TorrEngine.ParseTorrentInfo("{\"hash\":\"abc\",\"title\":\"Show\",\"file_stats\":[" +
                "{\"id\":1,\"path\":\"Show/Show - 01.mkv\",\"length\":10},{\"id\":2,\"path\":\"Show/Show - 01.en.ass\",\"length\":1}," +
                "{\"id\":3,\"path\":\"Show/setup.exe\",\"length\":5},{\"id\":4,\"path\":\"Show/readme.txt\",\"length\":1}]}");
            Eq(1, info.VideoFiles.Count, "torrent: one video");
            Eq(1, info.SubtitleFiles.Count, "torrent: one subtitle");
            var list = BatchPlan.Build(BatchPlan.Files(info));
            Eq(1, list.Count, "picker lists only the video");
            Eq(1, list[0].Subtitles.Count, "its subtitle goes with it");
            Eq("Show - 01.en.ass,Show - 01.mkv", string.Join(",", BatchPlan.DownloadList(list).Select(x => x.SaveName)), "subtitle saved before its video, nothing else");

            var loose = BatchOf("P/Show - 02.mkv", "P/Subs/ar/02.ass");
            Eq("Show - 02.02.ass", BatchPlan.DownloadList(loose)[0].SaveName, "a subtitle with its own name is renamed to match the video");

            Ok(BatchPlan.IsSafeLink("https://host.example/d/x/Show%20-%2001.mkv"), "video link accepted");
            Ok(!BatchPlan.IsSafeLink("https://host.example/d/x/Show.rar") && !BatchPlan.IsSafeLink("file:///c:/a.mkv"), "archive and local links refused");
            Eq("Show S01 1080p", BatchPlan.SafeFolder("Show S01: 1080p").Replace("  ", " "), "folder name is made safe");
            Eq("Season pack", BatchPlan.SafeFolder(".."), "a folder can never climb out of Downloads");
        }

        static void BatchExtras_()
        {
            var list = BatchOf(
                "Show + Extras/[G] Show - 01 [1080p].mkv",
                "Show + Extras/[G] Show - 02 [1080p].mkv",
                "Show + Extras/[G] Show - NCOP [1080p].mkv",
                "Show + Extras/[G] Show - NCED1 [1080p].mkv",
                "Show + Extras/[G] Show - PV 02 [1080p].mkv",
                "Show + Extras/[G] Show - CM [1080p].mkv",
                "Show + Extras/[G] Show - Preview 01.mkv",
                "Show + Extras/Extras/Interview.mkv");
            Eq(8, list.Count, "extras are still listed");
            Eq(2, list.Count(e => e.Checked), "only the two episodes start ticked (the pack's own name does not count)");
            Ok(list.Take(2).All(e => e.Checked && !e.IsExtra), "episodes come first");
            Eq("Ep 01", list[0].Label, "episode label");
            Ok(!BatchPlan.IsExtraName("Byousoku 5 cm per Second.mkv"), "lower-case cm is not an advert");
            Ok(!BatchPlan.IsExtraName("MPV test - 01.mkv"), "PV inside a word is not a trailer");
            Eq(2, BatchOf("Extras/Extras S01E01.mkv", "Extras/Extras S01E02.mkv").Count(e => e.Checked), "a show called Extras is not all extras");
        }

        static void BatchSelection_()
        {
            var list = BatchOf("S/Show - 10.mkv", "S/Show - 2.mkv", "S/Show - 01.mkv", "S/Show - 03.mkv", "S/Show - 04.mkv", "S/Show - NCOP.mkv");
            Eq("1,2,3,4,10,0", string.Join(",", list.Select(e => e.Episode)), "natural episode order, extras last");
            BatchPlan.SelectFrom(list, 3);
            Eq("3,4,10", string.Join(",", list.Where(e => e.Checked).Select(e => e.Episode)), "From Ep 03 ticks 3 onwards");
            BatchPlan.SelectFrom(list, 11);
            Eq(0, list.Count(e => e.Checked), "From past the end ticks nothing");
            BatchPlan.SelectAll(list);
            Eq(5, list.Count(e => e.Checked), "All episodes leaves the extra unticked");
            BatchPlan.Clear(list);
            BatchPlan.SelectRange(list, 3, 1, true);
            Eq("2,3,4", string.Join(",", list.Where(e => e.Checked).Select(e => e.Episode)), "a range works in either direction");
            Eq(7, BatchPlan.Numbers("07. The Journey.mkv").Episode, "a leading number is an episode");
            Eq(12, BatchPlan.Numbers("[G] Show 12 [720p].mkv").Episode, "a trailing number is an episode");

            Ok(BatchPlan.LooksLikeSingleEpisode("[G] Show - 05 [1080p]"), "one episode downloads straight away");
            Ok(!BatchPlan.LooksLikeSingleEpisode("[G] Show (01-12) [Batch]"), "a batch asks");
            Ok(!BatchPlan.LooksLikeSingleEpisode("Show S02 1080p"), "a season asks");
        }

        // ---------------------------------------------------------------- the queue
        sealed class BatchServer : HttpMessageHandler
        {
            public const int Size = 5000;
            public volatile string Stall;                   // the file that sends 1000 bytes and then waits
            public readonly List<string> Requests = new List<string>();

            public string Asked() { lock (Requests) return string.Join(",", Requests); }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                string name = Uri.UnescapeDataString(request.RequestUri.Segments.Last());
                lock (Requests) Requests.Add(name);
                long from = request.Headers.Range?.Ranges.First().From ?? 0;
                int left = Size - (int)from;
                var resp = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK);
                resp.Content = Stall == name ? new StreamContent(new StallingStream()) : (HttpContent)new ByteArrayContent(new byte[left]);
                resp.Content.Headers.ContentLength = left;
                if (from > 0) resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, Size - 1, Size);
                return Task.FromResult(resp);
            }
        }

        sealed class StallingStream : Stream
        {
            bool sent;
            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            {
                if (!sent) { sent = true; return Math.Min(1000, count); }
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
                return 0;
            }
            public override int Read(byte[] buffer, int offset, int count) => 0;
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        static bool BatchUntil(Func<bool> done)
        {
            for (int i = 0; i < 500; i++)
            {
                if (done()) return true;
                Thread.Sleep(10);
            }
            return done();
        }

        static BatchDownloadFile BatchLink(string name) => new BatchDownloadFile
        {
            FileName = name,
            SizeBytes = BatchServer.Size,
            ResolveUrl = _ => Task.FromResult("http://batch.test/" + Uri.EscapeDataString(name)),
        };

        static void BatchQueue_()
        {
            string root = Path.Combine(sandbox, "batch-downloads");
            var server = new BatchServer { Stall = "Show - 02.mkv" };
            using (var mgr = new DownloadManager(server))
            {
                var done = new List<DownloadItem>();
                mgr.Completed += i => { lock (done) done.Add(i); };
                var item = mgr.StartBatch(root, "My Show", new[]
                {
                    BatchLink("Show - 01.en.ass"), BatchLink("Show - 01.mkv"), BatchLink("setup.exe"),
                    BatchLink("Show - 02.mkv"), BatchLink("Show - 03.mkv"),
                }, DownloadMode.DownloadOnly, isP2P: true, torrentHash: "abc123");
                string dir = Path.Combine(root, "My Show");
                string part = Path.Combine(dir, "Show - 02.mkv.part");
                Eq(3, item.BatchTotal, "the batch counts episodes, not subtitles or junk");

                Ok(BatchUntil(() => File.Exists(part)), "episode 2 starts after episode 1");
                Ok(File.Exists(Path.Combine(dir, "Show - 01.mkv")) && File.Exists(Path.Combine(dir, "Show - 01.en.ass")), "episode 1 is playable while the rest wait");
                Eq("Show - 01.en.ass,Show - 01.mkv,Show - 02.mkv", server.Asked(), "one file at a time, episode 3 not asked for yet");
                Eq(1, mgr.ActiveCount, "one row for the whole batch");
                Ok((mgr.GetBatchPillText() ?? "").StartsWith("2/3 · "), "top bar says 2/3: " + mgr.GetBatchPillText());
                Ok(mgr.UsesTorrent("ABC123"), "its torrent is kept loaded");

                Ok(mgr.Pause(item.Id), "pause");
                Ok(mgr.WaitForItemAsync(item.Id).Wait(5000), "paused run ends");
                Eq(DownloadState.Paused, mgr.GetItem(item.Id).State, "state: paused");
                Ok(File.Exists(part), "pause keeps the part file");

                server.Stall = null;
                Ok(mgr.Resume(item.Id), "resume");
                Ok(BatchUntil(() => mgr.GetItem(item.Id).State == DownloadState.Completed), "state: completed");
                Ok(mgr.WaitForItemAsync(item.Id).Wait(5000), "run ends");
                Eq((long)BatchServer.Size, new FileInfo(Path.Combine(dir, "Show - 02.mkv")).Length, "resumed file is whole");
                Ok(File.Exists(Path.Combine(dir, "Show - 03.mkv")), "episode 3 saved");
                Eq(0, Directory.GetFiles(dir, "*.part").Length, "no part files left");
                Eq(0, Directory.GetFiles(dir, "*.exe*").Length, "the exe was never saved");
                lock (done)
                {
                    Eq(3, done.Count, "one finished notice per episode");
                    Ok(done.Count == 3 && done[2].BatchFinished && !done[0].BatchFinished, "only the last one ends the batch");
                }
                Eq(0, mgr.ActiveCount, "row gone");
                Ok(mgr.GetBatchPillText() == null && !mgr.UsesTorrent("abc123"), "pill and torrent released");

                // cancel: finished episodes stay, only the part file goes
                server.Stall = "B - 02.mkv";
                var second = mgr.StartBatch(root, "Cancelled", new[] { BatchLink("B - 01.mkv"), BatchLink("B - 02.mkv"), BatchLink("B - 03.mkv") });
                string cdir = Path.Combine(root, "Cancelled");
                Ok(BatchUntil(() => File.Exists(Path.Combine(cdir, "B - 02.mkv.part"))), "second batch reaches episode 2");
                var run = mgr.WaitForItemAsync(second.Id);
                Ok(mgr.Cancel(second.Id), "cancel");
                Ok(run.Wait(5000), "cancelled run ends");
                Ok(BatchUntil(() => !File.Exists(Path.Combine(cdir, "B - 02.mkv.part"))), "cancel deletes the part file");
                Ok(File.Exists(Path.Combine(cdir, "B - 01.mkv")), "cancel keeps the finished episode");
                Ok(!server.Asked().Contains("B - 03.mkv"), "nothing after a cancel");
                Eq(DownloadState.Cancelled, mgr.GetItem(second.Id).State, "state: cancelled");

                // a missing subtitle is skipped; a missing episode stops the batch until Resume
                server.Stall = null;
                bool works = false;
                var third = mgr.StartBatch(root, "Retry", new[]
                {
                    new BatchDownloadFile { FileName = "C - 01.srt", ResolveUrl = _ => Task.FromException<string>(new IOException("gone")) },
                    BatchLink("C - 01.mkv"),
                    new BatchDownloadFile { FileName = "C - 02.mkv", ResolveUrl = _ => works ? BatchLink("C - 02.mkv").ResolveUrl(_) : Task.FromException<string>(new IOException("gone")) },
                });
                Ok(BatchUntil(() => mgr.GetItem(third.Id).State == DownloadState.Failed), "state: failed on episode 2");
                Ok(File.Exists(Path.Combine(root, "Retry", "C - 01.mkv")), "the missing subtitle did not hold episode 1 up");
                works = true;
                Ok(mgr.Resume(third.Id), "resume after a failure");
                Ok(BatchUntil(() => mgr.GetItem(third.Id).State == DownloadState.Completed), "retry completes");
            }
        }

        static void BatchPickerClicks_()
        {
            var list = BatchOf("S/Show - 01.mkv", "S/Show - 02.mkv", "S/Show - 03.mkv", "S/Show - 04.mkv", "S/Show - NCED.mkv");
            using (var panel = new BatchPickerPanel(1.5f) { Size = new Size(1100, 800) })
            {
                DownloadMode? mode = null;
                BatchEpisode clicked = null;
                panel.Chosen += (m, e) => { mode = m; clicked = e; };
                panel.ShowEpisodes("Show", list, 3);
                using (var bmp = new Bitmap(panel.Width, panel.Height))
                    panel.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                Ok(panel.HitsForTest.ContainsKey("pill:from"), "From Ep 03 offered when My List knows the next episode");
                panel.ClickForTest("pill:from");
                Eq("3,4", string.Join(",", list.Where(e => e.Checked).Select(e => e.Episode)), "From Ep pill");
                panel.ClickForTest("pill:clear");
                panel.ClickForTest("btn:play");
                Ok(mode == null, "nothing ticked: Play selected does nothing");
                panel.ClickForTest("check:0");
                panel.ClickForTest("check:2", shift: true);
                Eq("1,2,3", string.Join(",", list.Where(e => e.Checked).Select(e => e.Episode)), "Shift+Click ticks the range");
                panel.ClickForTest("row:3");
                Ok(mode == DownloadMode.StreamOnly && clicked == list[3], "clicking a row plays it");
                panel.ClickForTest("btn:folder");
                Ok(mode == DownloadMode.DownloadOnly && clicked == null, "Download folder");
                panel.ShowEpisodes("Show", list, 0);
                Ok(!panel.HitsForTest.ContainsKey("pill:from"), "no From Ep pill without My List");
            }
        }
    }
}
