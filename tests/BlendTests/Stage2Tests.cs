using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        static void MediaProbe_()
        {
            string probeOut =
                "[STREAM]\r\ncodec_type=video\r\ncodec_name=hevc\r\nwidth=1920\r\nheight=1080\r\n[SIDE_DATA]\r\nrotation=-90\r\n[/SIDE_DATA]\r\n[/STREAM]\r\n" +
                "[STREAM]\r\ncodec_type=audio\r\ncodec_name=aac\r\nbit_rate=192000\r\n[/STREAM]\r\n" +
                "[STREAM]\r\ncodec_type=subtitle\r\ncodec_name=ass\r\n[/STREAM]\r\n" +
                "[FORMAT]\r\nformat_name=matroska,webm\r\nduration=1442.500\r\nsize=419430400\r\n[/FORMAT]\r\n";
            var info = MediaProbe.ParseMediaInfo(@"C:\v\ep01.mkv", probeOut);
            Ok(info.HasVideo && info.HasAudio && info.HasSubs, "parses streams");
            Eq("hevc", info.VideoCodec, "video codec");
            Eq("aac", info.AudioCodec, "audio codec");
            Eq(192, info.AudioBitrateKbps, "audio bitrate kbps");
            Eq(270, info.SourceRotation, "normalizes -90 side data rotation");
            Eq(1442.5, info.Duration, "parses duration");
            Eq(419430400L, info.SizeBytes, "parses size");

            string csv = "0.000000,0.000000,K__\r\n0.042000,0.042000,___\r\nN/A,2.500000,K_D\r\n2.500400,2.500400,K__\r\n5.125000,5.125000,K__\r\n";
            var kfs = MediaProbe.ParseKeyframes(csv);
            Eq(3, kfs.Count, "filters keyframes and dedupes close timestamps");
            Eq(0.0, kfs[0], "first keyframe");
            Eq(2.5, kfs[1], "fallback dts keyframe");
            Eq(5.125, kfs[2], "third keyframe");

            string tmp = Path.Combine(sandbox, "tools-probe");
            Directory.CreateDirectory(tmp);
            string ff = Path.Combine(tmp, "ffmpeg.exe"), fp = Path.Combine(tmp, "ffprobe.exe");
            File.WriteAllText(ff, ""); File.WriteAllText(fp, "");
            var ti = new ToolInstaller(Path.Combine(sandbox, "empty-tools"));
            Eq(fp, ti.FindFfprobe(ff), "finds ffprobe next to ffmpeg");
        }

        static void EditTimeline_()
        {
            var tl = new EditTimeline();
            tl.Reset(120);
            Eq(1, tl.Segments.Count, "starts with 1 full segment");
            Ok(!tl.IsTrimmed, "unmodified timeline is not trimmed");

            var kfs = new[] { 0.0, 4.0, 8.0, 12.0, 20.0, 30.0, 60.0, 90.0, 116.0 };
            Ok(tl.SetIn(9.2, kfs, true), "SetIn snaps to preceding keyframe");
            Eq(8.0, tl.Current.Start, "snaps to 8.0 keyframe before 9.2");
            Ok(tl.SetOut(89.6, kfs, true), "SetOut snaps to nearest keyframe");
            Eq(90.0, tl.Current.End, "snaps to 90.0");
            Ok(tl.IsTrimmed, "trimmed after In/Out adjust");

            // Multi-segment: split middle intro out and drop it
            tl.Reset(180);
            Ok(tl.SplitAt(30), "split at 30");
            Ok(tl.SplitAt(90), "split at 90");
            Eq(3, tl.Segments.Count, "3 segments after two splits");
            tl.SelectAt(60);
            Eq(1, tl.Selected, "SelectAt picks middle segment");
            Ok(tl.ToggleKeep(), "drop middle segment");
            Eq(2, tl.Kept.Count, "2 kept segments remain");
            Eq(120.0, tl.KeptDuration, "kept duration sums 30 + 90");
            Ok(tl.PreviewSkipTarget(29.9, 30.1) == 90.0, "playback preview skips dropped middle section");
            Ok(tl.PreviewSkipTarget(45.0, 45.2) == null, "seeking manually inside dropped section doesn't jump away mid-section");

            // Delete guards & reordering
            Ok(!tl.CanRemove(0) || tl.CanRemove(1), "setup valid");
            Ok(tl.RemoveSegment(1), "deletes cut middle segment cleanly");
            Eq(2, tl.Segments.Count, "2 segments left after delete");
            Ok(tl.ToggleKeep(1), "make seg 1 cut -> only 1 kept remains");
            Ok(!tl.CanRemove(0) && !tl.RemoveSegment(0), "prevents deleting last remaining kept part");
            Ok(tl.ToggleKeep(1), "restore seg 1 to kept");
            tl.SelectIndex(1);
            Ok(tl.Move(1, 0), "moves part #2 before part #1");
            Eq(0, tl.Selected, "selection follows moved part");
            Ok(tl.Segments[0].Start > tl.Segments[1].Start, "reordered sequence puts later clip first");
        }

        static void EditCrop_()
        {
            var host = new Size(1400, 900);
            var vidBox = EditCrop.FitRect(host, 1920, 1080);
            Eq(0f, vidBox.X, "16:9 fits horizontally in 1400x900");
            Ok(Math.Abs(vidBox.Height - 787.5f) < 1f, "aspect fit height matches 16:9");

            // Display box in center -> source pixel crop clamped to even dimensions
            var disp = new RectangleF(vidBox.X + vidBox.Width * 0.125f, vidBox.Y, vidBox.Width * 0.75f, vidBox.Height);
            var px = EditCrop.DisplayToSource(disp, vidBox, 1920, 1080);
            Ok(px.W % 2 == 0 && px.H % 2 == 0, "crop width & height are even (" + px + ")");
            Ok(Math.Abs(px.W - 1440) <= 2 && Math.Abs(px.H - 1080) <= 2, "maps screen crop accurately to 1440x1080 (" + px + ")");

            var odd = EditCrop.ClampEven(new CropRect(1919, 1079, 50, 50), 1920, 1080);
            Ok(odd.W % 2 == 0 && odd.H % 2 == 0 && odd.X + odd.W <= 1920 && odd.Y + odd.H <= 1080, "ClampEven enforces bounds and even sizes");

            var sq = EditCrop.ApplyAspectPreset(new CropRect(1920, 1080, 0, 0), "1:1", 1920, 1080);
            Eq(1080, sq.W, "1:1 preset fits square");
            Eq(1080, sq.H, "1:1 preset height");

            var port = EditCrop.ApplyAspectPreset(new CropRect(1920, 1080, 0, 0), "9:16", 1920, 1080);
            Ok(Math.Abs(port.W / (double)port.H - 9.0 / 16.0) < 0.01 && port.W % 2 == 0, "9:16 portrait crop accurate (" + port + ")");
        }

        // regressions: the queue stayed at one video, and rows kept the grey placeholder
        static void QueuePickup_()
        {
            string dir = Path.Combine(sandbox, "pickup");
            Directory.CreateDirectory(dir);
            var eps = Enumerable.Range(1, 3).Select(i => Path.Combine(dir, "Show - S01E0" + i + ".mkv")).ToArray();
            foreach (var e in eps) File.WriteAllText(e, "x");

            var q = new UpNextQueue();
            q.SyncStream("http://127.0.0.1:8090/stream/a?index=1", new[] { ("http://127.0.0.1:8090/stream/a?index=1", "Blue.Box.S02E05.mkv", 1) });
            q.SetCurrent(eps[0]);
            Ok(!q.IsStreamMode && q.Items.Count == 3, "a local file after a stream loads its whole folder (got " + q.Items.Count + ")");
            Eq(eps[1], q.Next()?.Path, "Next goes to the folder's next episode, not back to the old stream");

            q.Reset();
            Eq(0, q.Items.Count, "closing the video empties the queue");
            q.SetCurrent(eps[0]);
            Eq(3, q.Items.Count, "reopening the same video fills the queue again");

            q.SetCurrent("https://debrid.example.com/dl/Blue.Box.S02E05.mkv?token=1");
            Ok(q.IsStreamMode && q.Items.Count == 1 && q.Items[0].IsCurrent, "a direct link is a queue of itself, with no stale folder rows");
            q.SyncSingleStream("https://debrid.example.com/dl/x", "Blue Box S02E05: Spring?");
            Eq("S02E05", q.Items[0].Badge, "a stream's display name is parsed even with characters a file can't have");

            var dropped = new UpNextQueue();
            dropped.Enqueue(new[] { eps[0], eps[1] });
            dropped.SetCurrent(eps[0]);
            Eq(3, dropped.Items.Count, "several dropped files still pick up their folder siblings");

            var slashed = new UpNextQueue();
            slashed.SetCurrent(eps[1].Replace('\\', '/'));
            Ok(slashed.Items.Count == 3 && slashed.Items.Count(i => i.IsCurrent) == 1, "a forward-slash path matches the folder listing");

            int before = slashed.Version;
            File.WriteAllText(Path.Combine(dir, "Show - S01E04.mkv"), "x");
            slashed.Refresh();
            Ok(slashed.Items.Count == 4 && slashed.Version != before, "a file that arrived later is picked up before calling it the last video");

            // a second fill pass starts while the cancelled first one is still extracting: rows must not stay blank
            byte[] png;
            using (var bmp = new Bitmap(160, 90))
            using (var ms = new MemoryStream())
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.SteelBlue);
                bmp.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }
            var tq = new UpNextQueue();
            tq.SetCurrent(eps[0]);
            using (var cache = new ThumbCache(() => null, null))
            using (var first = new CancellationTokenSource())
            using (var second = new CancellationTokenSource())
            {
                int calls = 0, changed = 0;
                cache.ExtractOverride = async (p, at, token) =>
                {
                    if (Interlocked.Increment(ref calls) == 1) await Task.Delay(Timeout.Infinite, token);
                    return png;
                };
                Func<QueueItem, string> source = it => it.Path;
                var a = QueueThumbs.FillAsync(tq, source, cache.EnsureAsync, () => changed++, () => false, first.Token);
                for (int i = 0; i < 100 && Volatile.Read(ref calls) == 0; i++) Pump(5);
                var b = QueueThumbs.FillAsync(tq, source, cache.EnsureAsync, () => changed++, () => false, second.Token);
                Pump(30);
                first.Cancel();
                for (int i = 0; i < 300 && !(a.IsCompleted && b.IsCompleted); i++) Pump(10);
                Ok(b.IsCompleted && tq.Items.All(i => i.Thumbnail != null), "the new pass takes over a cancelled extraction and every row gets a picture");
                Ok(changed >= tq.Items.Count, "each new picture asks for a repaint (" + changed + ")");

                var remote = new UpNextQueue();
                remote.SyncSingleStream("https://x.example.com/a.mkv", "A");
                int asked = 0;
                var c = QueueThumbs.FillAsync(remote, it => null, (p, d, t) => { asked++; return cache.EnsureAsync(p, d, t); }, () => { }, () => false, second.Token);
                for (int i = 0; i < 50 && !c.IsCompleted; i++) Pump(5);
                Ok(c.IsCompleted && asked == 0, "a remote stream with no local file keeps the placeholder");
                foreach (var e in eps) { try { File.Delete(ThumbCache.CachePathFor(e)); } catch { } }
            }
            Ok(ThumbCache.SeekPoints(1440).SequenceEqual(new double[] { 30, 2, 0 }), "a failed frame is retried earlier in the file");
        }

        static void UpNextQueue_()
        {
            QueuePickup_();
            var p1 = EpisodeParser.Parse(@"C:\Animes\[SubsPlease] Frieren - 02 (1080p) [A1B2C3D4].mkv");
            Eq("E02", p1.Badge, "parses - 02 episode badge");
            Eq("Frieren", p1.CleanTitle, "cleans group, resolution and CRC tags");

            var p2 = EpisodeParser.Parse(@"D:\Shows\Show.Name.S01E12.BluRay.x265.mkv");
            Eq("S01E12", p2.Badge, "parses S01E12 badge");
            Eq("Show Name", p2.CleanTitle, "cleans dot-separated title");

            var p3 = EpisodeParser.Parse(@"D:\Shows\Cool Show 2x04 HDTV.mp4");
            Eq("S02E04", p3.Badge, "parses 2x04 badge");

            var p4 = EpisodeParser.Parse(@"D:\Shows\Series Ep 5 [720p].mkv");
            Eq("E05", p4.Badge, "parses Ep 5 without mistaking [720p] as episode");

            var p5 = EpisodeParser.Parse(@"D:\Shows\Anime [09] [1080p].mkv");
            Eq("E09", p5.Badge, "parses [09]");

            var files = new[]
            {
                @"C:\q\Ep 10.mkv",
                @"C:\q\Ep 2.mkv",
                @"C:\q\Ep 1.mkv",
                @"C:\q\notes.txt",
            };
            var q = new UpNextQueue();
            q.Sync(@"C:\q\Ep 2.mkv", files);
            Eq(3, q.Items.Count, "excludes non-videos");
            Eq(@"C:\q\Ep 1.mkv", q.Items[0].Path, "natural sort puts Ep 1 first");
            Eq(@"C:\q\Ep 2.mkv", q.Items[1].Path, "Ep 2 comes before Ep 10");
            Eq(@"C:\q\Ep 10.mkv", q.Items[2].Path, "Ep 10 sorted last naturally");
            Ok(q.Items[1].IsCurrent, "marks current video");
            Eq(@"C:\q\Ep 10.mkv", q.Next().Path, "Next steps to Ep 10");
            Eq(@"C:\q\Ep 1.mkv", q.Previous().Path, "Previous steps back to Ep 1");
            Ok(q.Remove(@"C:\q\Ep 10.mkv"), "removes queued item");
            Ok(q.Next() == null, "Next skips removed item cleanly");
        }

        static void ExportPlan_()
        {
            // Target size bitrate math
            var normal = BitrateMath.Calculate(120, 25, true);
            Ok(!normal.IsTooSmall && !normal.IsTight && normal.AudioKbps == 128 && normal.VideoKbps > 1400 && normal.VideoKbps < 1800,
                "120s into 25MB budgets video + 128k audio (" + normal.VideoKbps + "k)");

            var tight = BitrateMath.Calculate(1800, 10, true);
            Ok(tight.IsTooSmall && !string.IsNullOrEmpty(tight.Warning), "warns clearly when target MB is unrealistically small for 30min");

            var silent = BitrateMath.Calculate(60, 10, false);
            Eq(0, silent.AudioKbps, "zero audio budget when no audio stream");

            // Non-destructive output naming
            string src = Path.Combine(sandbox, "ep01.mkv");
            File.WriteAllText(src, "x");
            string taken = Path.Combine(sandbox, "ep01 - cut.mkv");
            File.WriteAllText(taken, "y");
            string next = OutputNamer.FreePath(src, null, "cut", ".mkv");
            Ok(next.EndsWith("ep01 - cut (2).mkv"), "collision-free output path never overwrites: " + next);
            string customOut = OutputNamer.FreePath(src, Path.Combine(sandbox, "out"), "25MB", ".mp4", _ => false);
            Ok(customOut.EndsWith(Path.Combine("out", "ep01 - 25MB.mp4")), "honors custom export folder");

            // Lossless cut vs rotate-metadata vs multi-segment vs pixel filter crop/rotate/scale + 2-pass
            var cutReq = new ExportRequest
            {
                SourcePath = src, OutputPath = next, Mode = ExportMode.LosslessCopy, SourceDuration = 300,
                Segments = new List<EditSegment> { new EditSegment { Start = 10, End = 40 } },
                RotateDegrees = 90,
            };
            Ok(!FfmpegArgs.RequiresReencode(cutReq), "trim + metadata rotate stays lossless copy");
            var cutPlan = FfmpegArgs.Build(cutReq, "libx264", sandbox);
            Ok(cutPlan.IsLosslessCopy && cutPlan.Steps.Count == 1, "single lossless trim is 1 step");
            Ok(cutPlan.Steps[0].Args.Contains("-display_rotation:v:0 -90") && cutPlan.Steps[0].Args.Contains("-c copy") && cutPlan.Steps[0].Args.Contains("-avoid_negative_ts make_zero"),
                "lossless args include display_rotation, -c copy, and avoid_negative_ts: " + cutPlan.Steps[0].Args);

            var mergeReq = new ExportRequest
            {
                SourcePath = src, OutputPath = next, Mode = ExportMode.LosslessCopy, SourceDuration = 180,
                Segments = new List<EditSegment>
                {
                    new EditSegment { Start = 90, End = 180 },
                    new EditSegment { Start = 0, End = 30 },
                },
            };
            var mergePlan = FfmpegArgs.Build(mergeReq, "copy", sandbox);
            Eq(3, mergePlan.Steps.Count, "2-segment lossless merge runs 2 cut steps + 1 concat step");
            Ok(mergePlan.Steps[0].Args.Contains("-ss 90") && mergePlan.Steps[1].Args.Contains("-ss 0"),
                "export cuts parts strictly in user's reordered sequence");
            Ok(mergePlan.Steps[2].Args.Contains("-f concat -safe 0") && mergePlan.TempPaths.Any(p => p.EndsWith("concat.txt")),
                "concat manifest lives in temp dir");

            var vfPortrait = FfmpegArgs.VideoFilter(new CropRect(1080, 1440, 0, 240), 0, ResolutionCap.P720, 1080, 1920);
            Eq("crop=1080:1440:0:240,scale=720:960:flags=lanczos", vfPortrait, "crop + portrait 720p scale keeps even short side");

            var twoPassReq = new ExportRequest
            {
                SourcePath = src, OutputPath = Path.Combine(sandbox, "ep01 - 25MB.mp4"),
                Mode = ExportMode.TargetSize, TargetMb = 25, SourceDuration = 120, SourceWidth = 1920, SourceHeight = 1080,
                Crop = new CropRect(1920, 800, 0, 140), RotateDegrees = 90, Encoder = EncoderChoice.X264, TwoPass = true,
            };
            var twoPassPlan = FfmpegArgs.Build(twoPassReq, "libx264", sandbox);
            Eq(2, twoPassPlan.Steps.Count, "x264 TargetSize builds 2-pass plan");
            Ok(twoPassPlan.Steps[0].Args.Contains("-pass 1 -passlogfile") && twoPassPlan.Steps[0].Args.Contains("-f null NUL"), "pass 1 writes to NUL");
            Ok(twoPassPlan.Steps[1].Args.Contains("-pass 2 -passlogfile") && twoPassPlan.Steps[1].Args.Contains("crop=1920:800:0:140,transpose=1"), "pass 2 bakes crop + transpose");
            Ok(twoPassPlan.TempPaths.All(p => p.StartsWith(sandbox, StringComparison.OrdinalIgnoreCase)), "all pass logs stay inside temp dir");

            Eq("h264_nvenc", FfmpegArgs.ResolveCodec(EncoderChoice.Auto, new[] { "h264_qsv", "h264_nvenc" }), "Auto prefers nvenc");
            Eq("h264_amf", FfmpegArgs.ResolveCodec(EncoderChoice.Auto, new[] { "h264_amf" }), "Auto uses amf if available");
            Eq("libx264", FfmpegArgs.ResolveCodec(EncoderChoice.Auto, new string[0]), "Auto falls back to libx264 when no GPU");
        }

        static void VideoExporter_()
        {
            Ok(FfmpegProgress.TryParse("frame=  420 fps=110 q=26.0 size=   1536kB time=00:01:02.50 bitrate= 201.3kbits/s speed=3.45x", out double sec, out double spd),
                "parses ffmpeg progress");
            Eq(62.5, sec, "parsed time seconds");
            Eq(3.45, spd, "parsed speed");

            // Mocked exporter: GPU failure triggers libx264 fallback + clipboard sink + temp cleanup
            string fakeFfmpeg = Path.Combine(sandbox, "fake-ffmpeg.exe");
            File.WriteAllText(fakeFfmpeg, "stub");
            string src = Path.Combine(sandbox, "src.mkv"), dst = Path.Combine(sandbox, "out.mp4");
            File.WriteAllText(src, "src");
            var codecsTried = new List<string>();
            string copiedPath = null;

            var exp = new VideoExporter
            {
                RunStepOverride = (exe, args, ct, onLine) =>
                {
                    if (args.Contains("h264_nvenc")) { codecsTried.Add("nvenc"); onLine("[nvenc] error"); return Task.FromResult(1); }
                    codecsTried.Add("x264");
                    if (args.Contains("-f null NUL")) { onLine("time=00:00:05.00 speed=2.0x"); return Task.FromResult(0); }
                    File.WriteAllText(dst, "encoded mp4 bytes");
                    onLine("time=00:00:10.00 speed=2.0x");
                    return Task.FromResult(0);
                }
            };
            var req = new ExportRequest
            {
                SourcePath = src, OutputPath = dst, Mode = ExportMode.TargetSize, TargetMb = 10, SourceDuration = 10,
                Encoder = EncoderChoice.Auto, CopyToClipboard = true,
            };
            var res = exp.ExportAsync(fakeFfmpeg, req, new[] { "h264_nvenc" }, _ => { }, p => { copiedPath = p; return true; }, CancellationToken.None).GetAwaiter().GetResult();
            Ok(res.Ok && res.UsedFallback && res.CopiedToClipboard && copiedPath == dst, "GPU auto-fallback to libx264 works and invokes clipboard sink");
            Ok(codecsTried.Contains("nvenc") && codecsTried.Contains("x264"), "tried nvenc then x264");

            // Canceled export cleans partial file
            string partialDst = Path.Combine(sandbox, "canceled.mp4");
            var cts = new CancellationTokenSource();
            var cancelExp = new VideoExporter
            {
                RunStepOverride = (exe, args, ct, onLine) =>
                {
                    File.WriteAllText(partialDst, "half written");
                    cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(0);
                }
            };
            var cReq = new ExportRequest { SourcePath = src, OutputPath = partialDst, Mode = ExportMode.LosslessCopy, SourceDuration = 10 };
            var cRes = cancelExp.ExportAsync(fakeFfmpeg, cReq, new string[0], _ => { }, _ => false, cts.Token).GetAwaiter().GetResult();
            Ok(cRes.Canceled && !File.Exists(partialDst), "canceled export deletes incomplete output file");
        }

        static void EditUI_()
        {
            var tl = new EditTimeline();
            tl.Reset(100);
            tl.SplitAt(40);
            tl.SetIn(50); tl.SetOut(85);
            using (var bar = new BottomBar(1.25f) { Width = 1100, HasFile = true, Duration = 100, Position = 55, EditMode = true, Timeline = tl })
            {
                var hits = bar.Hits;
                Eq(bar.Height, (int)Math.Round(BottomBar.BarHeight * 1.25f), "bottom bar stays clean single-row height even in Edit Mode");
                Ok(hits.ContainsKey("in") && hits.ContainsKey("out") && hits.ContainsKey("setin") && hits.ContainsKey("split") && hits.ContainsKey("done"),
                    "the editor's controls live in the bar, with the trim handles on the seek bar");
                Ok(!hits["in"].IntersectsWith(hits["out"]), "trim handles do not fight or overlap at distinct In/Out");
            }

            // the Parts popup: reorder from the list
            using (var pp = new PartsPopup(1.25f, tl, new EditHistory(tl)))
            {
                pp.DisableAutoCloseForTest();
                Ok(!Overlaps(pp.Hits), "parts popup controls do not overlap");
                pp.Press("up:1");
                Eq(50.0, tl.Segments[0].Start, "moving part up in the Parts popup reorders segments");
            }

            // QueuePopup has Auto-play toggle, play rows, remove buttons, zero overlaps
            var q = new UpNextQueue();
            q.Sync(@"C:\v\Show - 01.mkv", new[] { @"C:\v\Show - 01.mkv", @"C:\v\Show - 02.mkv" });
            bool autoPlay = true;
            using (var qp = new QueuePopup(1.25f, q, () => autoPlay, () => autoPlay = !autoPlay))
            {
                qp.DisableAutoCloseForTest();
                var qh = qp.Hits;
                Ok(qh.ContainsKey("autoplay") && qh.ContainsKey("play:0") && qh.ContainsKey("del:1"), "queue popup exposes toggle and rows");
                Ok(!Overlaps(qh), "queue popup controls do not overlap");
                qp.Press("autoplay");
                Ok(!autoPlay, "Auto-play toggle flips cleanly");
            }

            // EditExportForm carries active edit crop cleanly into BuildRequest
            var st = new Settings();
            var initCrop = new CropRect(1440, 1080, 240, 0);
            using (var form = new Blend.EditExportForm(1.25f, st, @"C:\v\ep01.mkv", tl,
                new MediaInfo { Path = @"C:\v\ep01.mkv", Duration = 100, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true, VideoCodec = "h264", AudioCodec = "aac" },
                new[] { 0.0, 15.0, 50.0, 85.0 }, null, 0, () => Task.FromResult<string>(null), null, _ => true, initCrop))
            {
                form.SetModeForTest(ExportMode.TargetSize);
                Ok(form.Hits.ContainsKey("mb:25") && form.Hits.ContainsKey("enc:auto") && form.Hits.ContainsKey("copyclip"),
                    "export dialog exposes size presets, encoder options, and clipboard toggle");
                Ok(!Overlaps(form.Hits), "export dialog controls do not overlap");
                var built = form.BuildRequest();
                Ok(built.Crop.HasValue && built.Crop.Value.W == 1440 && built.Crop.Value.H == 1080, "carries interactive edit crop into Export");
            }
        }
    }
}
