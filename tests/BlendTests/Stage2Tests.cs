using System;
using System.Collections.Generic;
using System.Drawing;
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
            Eq(90.0, tl.PreviewSkipTarget(29.9, 30.1), "playback preview skips dropped middle section");
            Ok(tl.PreviewSkipTarget(45.0, 45.2) == null, "seeking manually inside dropped section doesn't jump away mid-section");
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
                    new EditSegment { Start = 0, End = 30 },
                    new EditSegment { Start = 90, End = 180 },
                },
            };
            var mergePlan = FfmpegArgs.Build(mergeReq, "copy", sandbox);
            Eq(3, mergePlan.Steps.Count, "2-segment lossless merge runs 2 cut steps + 1 concat step");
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
            tl.SetIn(15); tl.SetOut(85);
            using (var bar = new BottomBar(1.25f) { Width = 1100, HasFile = true, Duration = 100, Position = 50, EditMode = true, Timeline = tl })
            {
                bar.Height = bar.DesiredHeight;
                var hits = bar.Hits;
                Ok(hits.ContainsKey("in") && hits.ContainsKey("out") && hits.ContainsKey("split") && hits.ContainsKey("export"),
                    "edit bottom bar exposes trim handles and edit actions");
                Ok(!hits["in"].IntersectsWith(hits["out"]), "trim handles do not fight or overlap at distinct In/Out");
                var nonTrack = hits.Where(kv => kv.Key != "seek" && kv.Key != "in" && kv.Key != "out").ToDictionary(kv => kv.Key, kv => kv.Value);
                Ok(!Overlaps(nonTrack), "edit bar buttons never overlap");
            }

            // EditExportForm renders cleanly with zero hit overlaps across Lossless Cut and Shrink modes
            var st = new Settings();
            using (var form = new Blend.EditExportForm(1.25f, st, @"C:\v\ep01.mkv", tl,
                new MediaInfo { Path = @"C:\v\ep01.mkv", Duration = 100, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true, VideoCodec = "h264", AudioCodec = "aac" },
                new[] { 0.0, 15.0, 50.0, 85.0 }, null, 0, () => Task.FromResult<string>(null), null, _ => true))
            {
                form.SetModeForTest(ExportMode.TargetSize);
                Ok(form.Hits.ContainsKey("mb:25") && form.Hits.ContainsKey("enc:auto") && form.Hits.ContainsKey("copyclip"),
                    "export dialog exposes size presets, encoder options, and clipboard toggle");
                Ok(!Overlaps(form.Hits), "export dialog controls do not overlap");
                form.Press("rot:90");
                var built = form.BuildRequest();
                Eq(90, built.RotateDegrees, "clicking 90 rotates export request");
            }
        }
    }
}
