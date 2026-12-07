using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace Blend
{
    static partial class Test
    {
        static void BlendEditorAudio_()
        {
            // 1. MediaProbe multi-track audio stream detection
            const string multiTrackProbe = @"
[STREAM]
index=0
codec_type=video
codec_name=h264
width=1920
height=1080
[/STREAM]
[STREAM]
index=1
codec_type=audio
codec_name=aac
channels=2
bit_rate=192000
TAG:title=Game
TAG:language=eng
[/STREAM]
[STREAM]
index=2
codec_type=audio
codec_name=opus
channels=1
bit_rate=96000
TAG:title=Mic
[/STREAM]
[STREAM]
index=3
codec_type=audio
codec_name=aac
channels=2
TAG:language=und
[/STREAM]
[FORMAT]
duration=60.0
size=12345678
format_name=matroska,webm
[/FORMAT]";
            var info = MediaProbe.ParseMediaInfo("clip.mkv", multiTrackProbe);
            Ok(info.HasAudio && info.AudioStreams.Count == 3, "MediaProbe detects all 3 embedded audio streams");
            Eq("Track 1 (Game)", info.AudioStreams[0].Label, "stream 0 titled label");
            Eq("Track 2 (Mic)", info.AudioStreams[1].Label, "stream 1 titled label");
            Eq("Audio 3", info.AudioStreams[2].Label, "stream 2 fallback label ignores und");
            Eq(1, info.AudioStreams[0].StreamIndex, "stream 0 global index");
            Eq(0, info.AudioStreams[0].AudioIndex, "stream 0 audio index");
            Eq(1, info.AudioStreams[1].AudioIndex, "stream 1 audio index");
            Eq(2, info.AudioStreams[0].Channels, "stream 0 channels");
            Eq(1, info.AudioStreams[1].Channels, "stream 1 channels");

            // 2. AudioWaveform PCM peak normalization and bucketing
            Eq(0, AudioWaveform.BucketPeaks(null, 400).Length, "null PCM returns empty");
            Eq(0, AudioWaveform.BucketPeaks(new short[0], 400).Length, "empty PCM returns empty");

            var silent = new short[800];
            var silentPeaks = AudioWaveform.BucketPeaks(silent, 400);
            Eq(400, silentPeaks.Length, "silence bucket count");
            Ok(silentPeaks.All(p => p == 0f), "silence stays 0");

            var synth = new short[400];
            synth[10] = 8192;            // quarter scale in first quarter
            synth[205] = short.MinValue; // full negative peak in third quarter (tests no Abs overflow)
            var synthPeaks = AudioWaveform.BucketPeaks(synth, 4);
            Eq(4, synthPeaks.Length, "synthetic 4 buckets");
            Ok(Math.Abs(synthPeaks[0] - 0.25f) < 0.01f, "bucket 0 normalized to 0.25");
            Eq(0f, synthPeaks[1], "bucket 1 silent");
            Eq(1f, synthPeaks[2], "bucket 2 normalized to 1.0 (short.MinValue)");
            Eq(0f, synthPeaks[3], "bucket 3 silent");

            // Little-endian s16le byte helper
            var pcmBytes = new byte[8];
            pcmBytes[0] = 0x00; pcmBytes[1] = 0x40; // +16384
            pcmBytes[2] = 0x00; pcmBytes[3] = 0x00; // 0
            pcmBytes[4] = 0x00; pcmBytes[5] = 0x80; // -32768
            pcmBytes[6] = 0x00; pcmBytes[7] = 0x00; // 0
            var bytePeaks = AudioWaveform.BucketPeaksFromPcm16(pcmBytes, pcmBytes.Length, 2);
            Eq(2, bytePeaks.Length, "s16le 2 buckets");
            Ok(Math.Abs(bytePeaks[0] - 0.5f) < 0.01f && Math.Abs(bytePeaks[1] - 1.0f) < 0.01f, "s16le normalization matches");
            Ok(AudioWaveform.BuildFfmpegArgs(@"C:\v\a.mp4", 1).Contains("-map 0:a:1 -vn -ac 1 -ar 8000 -f s16le pipe:1"), "waveform ffmpeg args");

            // 3. EditAudio envelope sorting, piecewise-linear interpolation, clamping, Mute/Solo
            var audio = new EditAudio();
            audio.ResetFromStreams(info.AudioStreams);
            Ok(!audio.HasCustomAudioEdits, "fresh multi-track audio has no custom edits");
            Eq(3, audio.Layers.Count, "3 embedded layers created");

            var l0 = audio.Layers[0];
            Eq(1.0, l0.EvaluateGain(5.0), "empty envelope evaluates to 1.0");
            l0.AddOrUpdatePoint(10.0, 2.8);  // clamps to 2.0
            l0.AddOrUpdatePoint(2.0, -0.5);  // clamps to 0.0, sorted before 10.0
            Eq(2, l0.Envelope.Count, "2 envelope points");
            Eq(2.0, l0.Envelope[0].TimeSec, "envelope sorted ascending");
            Eq(0.0, l0.Envelope[0].Gain, "negative gain clamped to 0.0");
            Eq(2.0, l0.Envelope[1].Gain, "excess gain clamped to 2.0");
            Eq(0.0, l0.EvaluateGain(0.5), "before first point holds first gain");
            Eq(2.0, l0.EvaluateGain(15.0), "after last point holds last gain");
            Ok(Math.Abs(l0.EvaluateGain(6.0) - 1.0) < 1e-6, "midpoint interpolates linearly to 1.0");
            Ok(Math.Abs(l0.EvaluateGain(4.0) - 0.5) < 1e-6, "quarter point interpolates linearly to 0.5");
            Ok(audio.HasCustomAudioEdits, "envelope edit sets HasCustomAudioEdits");

            l0.RemovePoint(0);
            Eq(1, l0.Envelope.Count, "RemovePoint removes index");
            l0.ResetEnvelope();
            Eq(0, l0.Envelope.Count, "ResetEnvelope clears points");
            Ok(!audio.HasCustomAudioEdits, "resetting envelope clears HasCustomAudioEdits");

            // Mute / Solo resolution
            audio.SetSolo(audio.Layers[1].Id, true);
            var soloed = audio.ActiveLayers();
            Eq(1, soloed.Count, "solo picks only soloed layer");
            Eq(audio.Layers[1].Id, soloed[0].Id, "soloed layer is Track 2");
            audio.SetMuted(audio.Layers[1].Id, true);
            Eq(0, audio.ActiveLayers().Count, "muting soloed layer yields 0 active layers");
            Ok(audio.IsAllMuted(), "IsAllMuted true when no active layers");
            audio.SetSolo(audio.Layers[1].Id, false);
            Eq(2, audio.ActiveLayers().Count, "clearing solo leaves 2 unmuted layers");

            // 4. EditTimeline + EditHistory undo/redo for audio edits
            var tl = new EditTimeline();
            tl.Reset(30.0);
            var hist = new EditHistory(tl);
            var mainLayerId = tl.Audio.Layers[0].Id;

            Ok(hist.Do("Audio volume", () => tl.Audio.SetGain(mainLayerId, 1.5)), "undoable gain change");
            Eq(1.5, tl.Audio.Layers[0].Gain, "gain applied");

            string extId = null;
            Ok(hist.Do("Add audio", () => { var x = tl.Audio.AddExternalLayer(@"C:\music\bgm.mp3", 2.0, 1.0, 12.0); extId = x?.Id; return x != null; }), "undoable add external layer");
            Eq(2, tl.Audio.Layers.Count, "external layer added");

            Ok(hist.Do("Move audio", () => tl.Audio.SetOffset(extId, 4.5)), "undoable offset move");
            Eq(4.5, tl.Audio.FindLayer(extId).StartOffsetSec, "offset updated");

            Ok(hist.Do("Add envelope", () => tl.Audio.AddOrUpdateEnvelopePoint(mainLayerId, 5.0, 0.25)), "undoable envelope point");
            int sec0Id = tl.Segments[0].Id;
            Ok(hist.Do("Section volume", () => tl.Audio.SetSectionGain(sec0Id, 0.5)), "undoable section gain");
            Eq(0.5, tl.Audio.GetSectionGain(sec0Id), "section gain applied");

            Ok(hist.Undo(), "undo section gain");
            Eq(1.0, tl.Audio.GetSectionGain(sec0Id), "section gain restored");
            Ok(hist.Undo(), "undo envelope point");
            Eq(0, tl.Audio.Layers[0].Envelope.Count, "envelope restored");
            Ok(hist.Undo(), "undo offset move");
            Eq(2.0, tl.Audio.FindLayer(extId).StartOffsetSec, "offset restored");
            Ok(hist.Undo(), "undo add external layer");
            Eq(1, tl.Audio.Layers.Count, "external layer removed on undo");
            Ok(hist.Undo(), "undo gain change");
            Eq(1.0, tl.Audio.Layers[0].Gain, "base gain restored");
            Ok(!tl.Audio.HasCustomAudioEdits, "all undone => untouched audio");

            Ok(hist.Redo() && hist.Redo(), "redo gain + add external layer");
            Eq(2, tl.Audio.Layers.Count, "external layer restored on redo");
            Eq(1.5, tl.Audio.Layers[0].Gain, "gain restored on redo");

            // 5. FFmpeg filter_complex & Lossless Cut / Re-encode plans
            string tmp = Path.Combine(sandbox, "exp-audio");
            Directory.CreateDirectory(tmp);

            // 5a. Untouched single track => pure -c copy
            var untouchedTl = new EditTimeline();
            untouchedTl.Reset(20.0);
            var reqPure = new ExportRequest
            {
                SourcePath = @"C:\v\game.mp4",
                OutputPath = @"C:\v\game - cut.mp4",
                Mode = ExportMode.LosslessCopy,
                Segments = untouchedTl.Kept,
                SourceDuration = 20.0,
                HasAudio = true,
                Audio = untouchedTl.Audio,
            };
            var planPure = FfmpegArgs.Build(reqPure, "libx264", tmp);
            Ok(planPure.IsLosslessCopy && planPure.Steps.Count == 1, "untouched audio stays single-step lossless");
            Ok(planPure.Steps[0].Args.Contains("-c copy") && !planPure.Steps[0].Args.Contains("-filter_complex"), "untouched audio uses pure -c copy");

            // 5b. Single track with area volume curve => -c:v copy + -c:a aac
            var curveAudio = untouchedTl.Audio.Clone();
            curveAudio.AddOrUpdateEnvelopePoint(curveAudio.Layers[0].Id, 4.0, 1.0);
            curveAudio.AddOrUpdateEnvelopePoint(curveAudio.Layers[0].Id, 8.0, 0.2);
            var reqCurve = new ExportRequest
            {
                SourcePath = @"C:\v\game.mp4",
                OutputPath = @"C:\v\game - cut.mp4",
                Mode = ExportMode.LosslessCopy,
                Segments = untouchedTl.Kept,
                SourceDuration = 20.0,
                HasAudio = true,
                Audio = curveAudio,
            };
            Ok(!FfmpegArgs.RequiresReencode(reqCurve), "custom audio does not force video re-encode");
            var planCurve = FfmpegArgs.Build(reqCurve, "libx264", tmp);
            string curveArgs = planCurve.Steps[0].Args;
            Ok(curveArgs.Contains("-c:v copy") && curveArgs.Contains("-c:a aac -b:a 192k"), "lossless cut + curve copies video and re-encodes audio");
            Ok(curveArgs.Contains("-filter_complex") && curveArgs.Contains("between(t,") && curveArgs.Contains("eval=frame"), "curve uses piecewise-linear between(t) eval=frame");

            // 5c. Multi-track embedded mix (2 active tracks, 1 muted)
            var mixAudio = new EditAudio();
            mixAudio.ResetFromStreams(info.AudioStreams);
            mixAudio.SetMuted(mixAudio.Layers[2].Id, true);
            mixAudio.SetGain(mixAudio.Layers[1].Id, 1.4);
            var reqMix = new ExportRequest
            {
                SourcePath = @"C:\v\obs.mkv",
                OutputPath = @"C:\v\obs - cut.mkv",
                Mode = ExportMode.LosslessCopy,
                Segments = untouchedTl.Kept,
                SourceDuration = 20.0,
                HasAudio = true,
                Audio = mixAudio,
            };
            var planMix = FfmpegArgs.Build(reqMix, "libx264", tmp);
            string mixArgs = planMix.Steps[0].Args;
            Ok(mixArgs.Contains("[0:a:0]") && mixArgs.Contains("[0:a:1]") && !mixArgs.Contains("[0:a:2]"), "mix maps only unmuted embedded tracks");
            Ok(mixArgs.Contains("amix=inputs=2:duration=longest:normalize=0") && mixArgs.Contains("alimiter"), "multi-track mix uses amix + alimiter");

            // 5d. All-muted guard => -an without filter errors
            var mutedAudio = untouchedTl.Audio.Clone();
            mutedAudio.SetMuted(mutedAudio.Layers[0].Id, true);
            var reqMuted = new ExportRequest
            {
                SourcePath = @"C:\v\game.mp4",
                OutputPath = @"C:\v\game - cut.mp4",
                Mode = ExportMode.LosslessCopy,
                Segments = untouchedTl.Kept,
                SourceDuration = 20.0,
                HasAudio = true,
                Audio = mutedAudio,
            };
            Ok(!reqMuted.KeepsAudio, "all-muted audio sets KeepsAudio false");
            var planMuted = FfmpegArgs.Build(reqMuted, "libx264", tmp);
            Ok(planMuted.Steps[0].Args.Contains("-an") && !planMuted.Steps[0].Args.Contains("-filter_complex"), "all-muted emits -an cleanly");

            // 5e. External audio layer with start offset + trim in Quality mode
            var extAudio = untouchedTl.Audio.Clone();
            extAudio.AddExternalLayer(@"C:\music\track.mp3", startOffsetSec: 2.5, trimStartSec: 1.0, trimEndSec: 12.0);
            var reqExt = new ExportRequest
            {
                SourcePath = @"C:\v\game.mp4",
                OutputPath = @"C:\v\game - compressed.mp4",
                Mode = ExportMode.Quality,
                Segments = untouchedTl.Kept,
                SourceDuration = 20.0,
                HasAudio = true,
                Audio = extAudio,
            };
            var planExt = FfmpegArgs.Build(reqExt, "libx264", tmp);
            string extArgs = planExt.Steps[0].Args;
            Ok(extArgs.Contains("-i \"C:\\music\\track.mp3\""), "external audio added as ffmpeg input");
            Ok(extArgs.Contains("atrim=start=1:end=12") && extArgs.Contains("adelay=2500:all=1"), "external audio applies trim + adelay");
            Ok(extArgs.Contains("amix=inputs=2:duration=longest:normalize=0"), "external audio mixes with embedded audio");

            // 5f. TargetSize 2-pass omits audio in Pass 1 and includes filter_complex in Pass 2
            var reqShrink = new ExportRequest
            {
                SourcePath = @"C:\v\game.mp4",
                OutputPath = @"C:\v\game - 25MB.mp4",
                Mode = ExportMode.TargetSize,
                TargetMb = 25,
                TwoPass = true,
                Segments = untouchedTl.Kept,
                SourceDuration = 20.0,
                HasAudio = true,
                Audio = extAudio,
            };
            var planShrink = FfmpegArgs.Build(reqShrink, "libx264", tmp);
            Eq(2, planShrink.Steps.Count, "TargetSize x264 uses 2 passes");
            Ok(planShrink.Steps[0].Args.Contains("-an") && !planShrink.Steps[0].Args.Contains("track.mp3"), "Pass 1 omits audio and external input");
            Ok(planShrink.Steps[1].Args.Contains("track.mp3") && planShrink.Steps[1].Args.Contains("-filter_complex"), "Pass 2 includes external audio filter graph");

            // 6. Stage 3B: Envelope hit-test priority over scrub (Trim > Point > Line > Scrub) & 100% soft snap
            var hitLayer = new AudioLayer { Id = "emb:0", Kind = AudioLayerKind.Embedded, Gain = 1.0 };
            hitLayer.AddOrUpdatePoint(30.0, 1.5);
            var seekRect = new RectangleF(18, 8, 600, 20);
            var trackRect = new RectangleF(18, 10, 600, 16);
            var trimIn = new Rectangle(11, 6, 14, 24);
            var trimOut = new Rectangle(611, 6, 14, 24);
            float padPx = 1.5f;
            float ptX = AudioEnvelopeMath.TimeToX(30.0, 60.0, trackRect);
            float ptY = AudioEnvelopeMath.GainToY(1.5, trackRect, padPx);

            var hitPt = AudioEnvelopeMath.HitTest(new PointF(ptX, ptY), seekRect, trackRect, trimIn, trimOut, hitLayer, 60.0, 1f);
            Eq(TimelineHitKind.EnvelopePoint, hitPt.Kind, "existing envelope point wins over scrub");
            Eq(0, hitPt.PointIndex, "hit envelope point index matches");

            float lineX = AudioEnvelopeMath.TimeToX(10.0, 60.0, trackRect);
            float lineY = AudioEnvelopeMath.GainToY(hitLayer.EvaluateGain(10.0), trackRect, padPx);
            var hitLine = AudioEnvelopeMath.HitTest(new PointF(lineX, lineY), seekRect, trackRect, trimIn, trimOut, hitLayer, 60.0, 1f);
            Eq(TimelineHitKind.EnvelopeLine, hitLine.Kind, "envelope line wins over scrub");

            // Far from the 1.5 gain line (near bottom of track) falls through to scrub
            var hitScrub = AudioEnvelopeMath.HitTest(new PointF(lineX, trackRect.Bottom - 1f), seekRect, trackRect, trimIn, trimOut, hitLayer, 60.0, 1f);
            Eq(TimelineHitKind.Scrub, hitScrub.Kind, "off-line click falls through to timeline scrub");

            // Trim handle wins over envelope line near start
            var hitTrim = AudioEnvelopeMath.HitTest(new PointF(18, lineY), seekRect, trackRect, trimIn, trimOut, hitLayer, 60.0, 1f);
            Eq(TimelineHitKind.TrimIn, hitTrim.Kind, "trim handle keeps priority over envelope line");

            // Soft snap near 100%
            float midY = AudioEnvelopeMath.GainToY(1.0, trackRect, padPx);
            Eq(1.0, AudioEnvelopeMath.YToGain(midY + 0.2f, trackRect, padPx, softSnap: true), "soft snap locks near 100%");
            Eq("1:14 \u00B7 65%", AudioEnvelopeMath.FormatTooltip(74.0, 0.65), "envelope tooltip formats time and percent");

            // 7. Stage 3B: Undo-batching per drag (many pixel moves -> 1 undo step)
            var dragTl = new EditTimeline();
            dragTl.Reset(60.0);
            var dragHist = new EditHistory(dragTl);
            var dragLayer = dragTl.Audio.Layers[0];
            dragHist.Begin("Audio levels");
            dragLayer.AddOrUpdatePoint(15.0, 1.0, mergeToleranceSec: 0.01);
            var ptRef = dragLayer.Envelope[0];
            for (int step = 1; step <= 20; step++)
            {
                ptRef.TimeSec = 15.0 + step * 0.5;
                ptRef.Gain = EditAudio.ClampGain(1.0 - step * 0.03);
            }
            Ok(dragHist.End(), "batched envelope drag commits one undo step");
            Eq(1, dragHist.UndoCount, "20 drag moves collapse into exactly 1 undo step");
            Ok(dragHist.Undo(), "single undo reverts entire envelope drag");
            Eq(0, dragTl.Audio.Layers[0].Envelope.Count, "envelope restored to empty after single undo");

            // 8. Stage 3B: Multi-layer lane layout/bounds math
            var barRect = new Rectangle(200, 900, 960, 78);
            var workArea = new Rectangle(0, 0, 1920, 1040);
            var b1 = AudioLaneLayout.ComputeDrawerBounds(barRect, workArea, 1, 1f);
            var b3 = AudioLaneLayout.ComputeDrawerBounds(barRect, workArea, 3, 1f);
            var b6 = AudioLaneLayout.ComputeDrawerBounds(barRect, workArea, 6, 1f);
            Ok(b1.Bottom <= barRect.Top, "drawer anchors cleanly above edit dock");
            Ok(b3.Height > b1.Height, "3-layer drawer is taller than 1-layer drawer");
            Eq(AudioLaneLayout.ComputeDrawerHeight(AudioLaneLayout.MaxVisibleLanes, 1f), b6.Height, "drawer caps visible height at MaxVisibleLanes");
            Ok(!AudioLaneLayout.NeedsScroll(4) && AudioLaneLayout.NeedsScroll(5), "scroll activates above MaxVisibleLanes");
            Ok(b6.Left >= workArea.Left && b6.Right <= workArea.Right && b6.Top >= workArea.Top, "drawer bounds stay inside screen working area");

            var extLayer = new AudioLayer { Id = "ext:1", Kind = AudioLayerKind.External, DisplayName = "bgm.mp3", StartOffsetSec = 10.0, SourceDurationSec = 20.0 };
            var listRect = new Rectangle(8, 34, 944, 192);
            var rowRects = AudioLaneLayout.ComputeLaneRects(listRect, 0, 0, false, extLayer, 60.0, 1f);
            Ok(!rowRects.Mute.IntersectsWith(rowRects.Solo) && !rowRects.Solo.IntersectsWith(rowRects.Gain), "Mute/Solo/Gain controls do not overlap");
            Ok(!rowRects.Gain.IntersectsWith(rowRects.Track) && !rowRects.Remove.IsEmpty, "External layer has remove button and non-overlapping track");
            Ok(rowRects.ClipBar.X > rowRects.Track.X && rowRects.ClipBar.Right < rowRects.Track.Right, "External offset clip bar sits inside track proportionally");

            // 9. Stage 3B: Live preview & Edit-exit audio state restore
            var fp = new FakePlayer();
            fp.Props["aid"] = "2";
            fp.State.Tracks.Add(new MediaTrack { Id = 1, Type = "audio", Title = "Game", Selected = false });
            fp.State.Tracks.Add(new MediaTrack { Id = 2, Type = "audio", Title = "Mic", Selected = true });
            var prevTl = new EditTimeline();
            prevTl.Reset(60.0);
            prevTl.Audio.ResetFromStreams(new[]
            {
                new AudioStreamInfo { AudioIndex = 0, StreamIndex = 1, Label = "Track 1 (Game)" },
                new AudioStreamInfo { AudioIndex = 1, StreamIndex = 2, Label = "Track 2 (Mic)" },
            });

            var preview = new EditAudioPreview();
            preview.Enter(fp);
            Eq("2", preview.SavedAid, "captures pre-edit aid on enter");

            // Multi-layer embedded mix wires lavfi-complex
            Ok(preview.Sync(fp, prevTl, 5.0, out string fb), "multi-layer embedded sync succeeds");
            Ok(fb == null && preview.MultiLayerGraphActive, "multi-layer graph activates without fallback");
            Ok(fp.Props.TryGetValue("lavfi-complex", out string lavfi) && lavfi.Contains("[aid1]") && lavfi.Contains("[aid2]") && lavfi.Contains("amix=inputs=2"), "lavfi-complex mixes active embedded tracks");

            // Adding external audio triggers audio-add and mixes when track appears
            var addedExt = prevTl.Audio.AddExternalLayer(@"C:\music\sfx.mp3", startOffsetSec: 2.0);
            preview.Sync(fp, prevTl, 5.0, out _);
            Ok(fp.Log.Any(l => l.StartsWith("audio-add ") && l.Contains("sfx.mp3")), "external audio calls libmpv audio-add");
            fp.State.Tracks.Add(new MediaTrack { Id = 3, Type = "audio", External = true, ExternalFile = @"C:\music\sfx.mp3" });
            Ok(preview.Sync(fp, prevTl, 5.0, out _), "sync with external track present builds 3-input graph");
            Ok(fp.Props["lavfi-complex"].Contains("[aid3]") && fp.Props["lavfi-complex"].Contains("adelay=2000:all=1"), "external track delay wired into lavfi-complex");

            // Mute layers 1 & 2 -> single-track preview clears lavfi-complex and applies @blendedit volume filter
            prevTl.Audio.SetMuted(prevTl.Audio.Layers[1].Id, true);
            prevTl.Audio.SetMuted(addedExt.Id, true);
            prevTl.Audio.SetGain(prevTl.Audio.Layers[0].Id, 0.5);
            preview.Sync(fp, prevTl, 5.0, out _);
            Ok(!preview.MultiLayerGraphActive && fp.Props["lavfi-complex"] == "", "single-track mode clears lavfi-complex");
            Ok(fp.Log.Any(l => l.Contains("af add @blendedit:lavfi=[volume=0.5]")), "single-track mode applies @blendedit volume filter");

            // Exit edit mode restores original aid, removes @blendedit, clears lavfi-complex, and removes added external audio track
            fp.Log.Clear();
            preview.Exit(fp);
            Ok(!preview.Active, "preview inactive after exit");
            Eq("2", fp.Props["aid"], "exit restores saved aid");
            Ok(fp.Log.Any(l => l == "af remove @blendedit"), "exit removes @blendedit filter");
            Ok(fp.Log.Any(l => l == "audio-remove 3"), "exit removes added external audio track");
        }
    }
}
