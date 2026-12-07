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
    // The in-bar editor, undo and redo, crop end to end, mute in the export, the right-click menu, the quicker
    // bars and Pin keeping its shape.
    static partial class Test
    {
        static bool Near(RectangleF a, RectangleF b, float e = 0.002f) =>
            Math.Abs(a.X - b.X) < e && Math.Abs(a.Y - b.Y) < e && Math.Abs(a.Width - b.Width) < e && Math.Abs(a.Height - b.Height) < e;

        static bool MpvCropNear(string v, int w, int h, int x, int y)
        {
            var m = System.Text.RegularExpressions.Regex.Match(v ?? "", @"^(\d+)x(\d+)\+(\d+)\+(\d+)$");
            if (!m.Success) return false;
            int[] n = Enumerable.Range(1, 4).Select(i => int.Parse(m.Groups[i].Value)).ToArray();
            return Math.Abs(n[0] - w) <= 2 && Math.Abs(n[1] - h) <= 2 && Math.Abs(n[2] - x) <= 2 && Math.Abs(n[3] - y) <= 2 && n[0] % 2 == 0 && n[1] % 2 == 0;
        }

        static string Parts(EditTimeline tl) => string.Join(" ", tl.Segments.Select(s => s.Start.ToString("0.#") + "-" + s.End.ToString("0.#") + (s.Keep ? "" : "x")));

        static void EditHistory_()
        {
            var tl = new EditTimeline();
            tl.Reset(100);
            var h = new EditHistory(tl);
            Ok(!h.CanUndo && !h.CanRedo, "starts with nothing to undo or redo");

            // trims
            Ok(h.Do("Start", () => tl.SetIn(10)), "Start is an edit");
            Ok(h.Do("End", () => tl.SetOut(90)), "End is an edit");
            Eq("10-90", Parts(tl), "trimmed");
            Ok(h.Undo() && Parts(tl) == "10-100", "undo the End");
            Ok(h.Undo() && Parts(tl) == "0-100", "undo the Start");
            Ok(!h.CanUndo && h.CanRedo, "back at the start, redo waiting");
            Ok(h.Redo() && Parts(tl) == "10-100", "redo the Start");
            Ok(h.Redo() && Parts(tl) == "10-90", "redo the End");
            Ok(!h.Redo(), "nothing more to redo");

            // splits, keep or cut, delete, reorder
            Ok(h.Do("Split", () => tl.SplitAt(40)) && h.Do("Split", () => tl.SplitAt(60)), "two splits");
            Eq("10-40 40-60 60-90", Parts(tl), "three parts");
            tl.SelectIndex(1);
            Ok(h.Do("Keep or cut", () => tl.ToggleKeep()), "cut the middle");
            Ok(h.Do("Move part", () => tl.Move(2, 0)), "move the last part first");
            Eq("60-90 10-40 40-60x", Parts(tl), "reordered");
            Ok(h.Do("Delete part", () => tl.RemoveSegment(2)), "delete the cut part");
            Eq("60-90 10-40", Parts(tl), "deleted");
            Eq("Delete part", h.UndoName, "names the step it would undo");
            h.Undo(); Eq("60-90 10-40 40-60x", Parts(tl), "undo delete brings the part back where it was");
            h.Undo(); Eq("10-40 40-60x 60-90", Parts(tl), "undo reorder");
            h.Undo(); Eq("10-40 40-60 60-90", Parts(tl), "undo cut");
            h.Undo(); h.Undo(); Eq("10-90", Parts(tl), "undo both splits");
            h.Redo(); h.Redo(); h.Redo(); h.Redo(); h.Redo();
            Eq("60-90 10-40", Parts(tl), "redo all the way");

            // a change that changes nothing, or a failed one, is not a step
            int n = h.UndoCount;
            Ok(!h.Do("Split", () => tl.SplitAt(5)), "a split outside every part is no step");
            tl.SelectIndex(0);
            Ok(!h.Do("Start", () => tl.SetIn(60)), "setting what is already there is no step");
            Eq(n, h.UndoCount, "history unchanged");
            tl.SelectIndex(1);
            Eq(n, h.UndoCount, "picking a part is not an edit");

            // a new edit drops what could be redone
            h.Undo();
            Ok(h.CanRedo, "something to redo");
            h.Do("Split", () => tl.SplitAt(20));
            Ok(!h.CanRedo, "a fresh edit clears redo");

            // crop: a drag is one step, presets are steps, undo brings the old frame back
            h.Clear();
            tl.Reset(100);
            Ok(!h.CanUndo && h.Crop == null, "a new video starts clean");
            h.Begin("Crop");
            h.Crop = new RectangleF(0.1f, 0, 0.8f, 1);
            h.Crop = new RectangleF(0.2f, 0, 0.6f, 1);
            Ok(h.InGesture && !h.CanUndo, "mid-drag: not yet a step");
            Ok(h.End() && h.UndoCount == 1, "letting go makes one step");
            h.Do("Crop", () => { h.Crop = new RectangleF(0.25f, 0.1f, 0.5f, 0.8f); return true; });
            h.Undo();
            Ok(h.Crop.HasValue && Near(h.Crop.Value, new RectangleF(0.2f, 0, 0.6f, 1)), "undo crop: the frame from before");
            h.Undo();
            Ok(h.Crop == null, "undo again: no crop");
            h.Redo();
            Ok(h.Crop.HasValue && Near(h.Crop.Value, new RectangleF(0.2f, 0, 0.6f, 1)), "redo crop");

            // a trim drag is one step too, and Reset is undoable
            h.Begin("Start");
            tl.SetIn(5); tl.SetIn(8); tl.SetIn(12);
            h.End();
            Eq("12-100", Parts(tl), "dragged Start");
            h.Undo();
            Eq("0-100", Parts(tl), "one undo takes back the whole drag");
            h.Do("Split", () => tl.SplitAt(50));
            h.Do("Reset", () => { tl.Reset(100); h.Crop = null; return true; });
            Ok(Parts(tl) == "0-100" && h.Crop == null, "Reset clears parts and crop");
            h.Undo();
            Ok(Parts(tl) == "0-50 50-100" && h.Crop.HasValue, "undo Reset brings parts and crop back");
            Ok(!h.End(), "End with no drag is harmless");
        }

        static void CropMath_()
        {
            // letterboxed: a 2.4:1 film in a 16:9 host has bars top and bottom; the frame maps to the picture only
            var host = new Size(1600, 900);
            var box = EditCrop.FitRect(host, 1920, 800);
            Ok(box.X == 0 && Math.Abs(box.Height - 666.67f) < 1 && Math.Abs(box.Y - 116.67f) < 1, "letterbox found: " + box);
            var rightHalf = new RectangleF(800, box.Y, 800, box.Height);
            var n = EditCrop.Normalize(rightHalf, box);
            Ok(Near(n, new RectangleF(0.5f, 0, 0.5f, 1)), "screen frame to a fraction of the picture: " + n);
            var px = EditCrop.ToPixels(n, 1920, 800);
            Ok(px.X == 960 && px.Y == 0 && px.W == 960 && px.H == 800, "fraction to export pixels: " + px);
            Ok(Near(EditCrop.Denormalize(n, box), rightHalf, 0.5f), "and back on screen");
            var overBars = EditCrop.Normalize(new RectangleF(0, 0, 1600, 900), box);
            Ok(Near(overBars, EditCrop.Full), "a frame dragged over the black bars stops at the picture");

            // even sizes, inside the frame
            var odd = EditCrop.ToPixels(new RectangleF(0.3333f, 0.1111f, 0.3333f, 0.7777f), 1279, 719);
            Ok(odd.W % 2 == 0 && odd.H % 2 == 0 && odd.X + odd.W <= 1279 && odd.Y + odd.H <= 719, "odd source: even crop inside it " + odd);
            Ok(EditCrop.ForExport(EditCrop.Full, 1920, 1080, 0) == null && EditCrop.ForExport(null, 1920, 1080, 0) == null, "whole picture = no crop");

            // rotation: four quarter turns come back; a quarter turn moves the left strip to the top
            var left = new RectangleF(0, 0, 0.25f, 1);
            Ok(Near(EditCrop.Rotate(left, 90), new RectangleF(0, 0, 1, 0.25f)), "turned right, the left strip is on top");
            var some = new RectangleF(0.1f, 0.2f, 0.3f, 0.4f);
            Ok(Near(EditCrop.Rotate(EditCrop.Rotate(EditCrop.Rotate(EditCrop.Rotate(some, 90), 90), 90), 90), some), "four turns: unchanged");
            Ok(Near(EditCrop.Rotate(EditCrop.Rotate(some, 90), 270), some), "a turn and its opposite cancel");

            // a phone video: stored 1920x1080, rotation 90, so ffmpeg (auto-rotate) filters 1080x1920 frames
            Eq(new Size(1080, 1920), EditCrop.FrameSize(1920, 1080, 90), "frame of a rotated phone video");
            var top = new RectangleF(0, 0, 1, 0.5f);
            var ex = EditCrop.ForExport(top, 1920, 1080, 90).Value;
            Ok(ex.W == 1080 && ex.H == 960 && ex.X == 0 && ex.Y == 0, "export crop in the turned frame: " + ex.ToMpv());
            var mpv = EditCrop.ForMpv(top, 1920, 1080, 90);
            Ok(mpv.W == 960 && mpv.H == 1080 && mpv.X == 0 && mpv.Y == 0, "mpv's live crop in stored pixels (the frame's top is the stored left): " + mpv.ToMpv());

            // presets in real pixels
            var sq = EditCrop.ApplyAspect(EditCrop.Full, "1:1", 1920, 1080);
            var sqp = EditCrop.ToPixels(sq, 1920, 1080);
            Ok(sqp.W == 1080 && sqp.H == 1080 && sqp.X == 420, "1:1 square, centred: " + sqp.ToMpv());
            var tall = EditCrop.ToPixels(EditCrop.ApplyAspect(EditCrop.Full, "9:16", 1920, 1080), 1920, 1080);
            Ok(Math.Abs(tall.W / (double)tall.H - 9.0 / 16) < 0.01, "9:16 for shorts: " + tall.ToMpv());
            Ok(Near(EditCrop.ApplyAspect(some, "free", 1920, 1080), some), "Free leaves the frame alone");

            // the overlay itself: drag the right edge in, the readout and the fraction follow
            using (var o = new CropOverlay(1f))
            {
                RectangleF? last = null; bool final = false;
                o.CropChanged += (c, f) => { last = c; final = f; };
                o.Configure(new Rectangle(0, 0, 1600, 900), box, 1920, 800, EditCrop.Full);
                var d = o.DisplayBox;
                o.DragForTest(CropHandle.Right, new Point((int)d.Right, 450), new Point((int)d.Right - 800, 450));
                Ok(last.HasValue && final && Near(last.Value, new RectangleF(0, 0, 0.5f, 1)), "dragging the right edge halves the frame: " + last);
                Eq("960x800", o.PixelCrop.W + "x" + o.PixelCrop.H, "live pixel readout in export pixels");
                o.SetVideoBox(new RectangleF(100, 150, 1400, 583.33f));
                Ok(Near(o.Crop, new RectangleF(0, 0, 0.5f, 1)) && Math.Abs(o.DisplayBox.Width - 700) < 1, "the frame follows the picture when it moves");
                o.PressPill("aspect:1:1");
                Ok(final && Math.Abs(o.PixelCrop.W - o.PixelCrop.H) <= 2, "1:1 pill squares it: " + o.PixelCrop.ToMpv());
                var pills = o.PillsForTest;
                Ok(new[] { "aspect:free", "aspect:16:9", "aspect:9:16", "aspect:4:3", "aspect:1:1", "bars", "reset", "done" }.All(pills.ContainsKey) && !Overlaps(pills), "presets, Match black bars, Reset, Done; no overlap");
                o.Width = 420;
                Ok(!Overlaps(o.PillsForTest) && o.PillsForTest.Values.All(r => r.Right <= 420), "small window: the pills still fit");
            }
        }

        static void CropExport_()
        {
            // crop reaches ffmpeg on every path: one part, many parts, lossless asked, two passes
            var crop = new CropRect(1080, 1080, 420, 0);
            var one = new ExportRequest
            {
                SourcePath = @"C:\v\a.mkv", OutputPath = @"C:\v\a - cropped.mp4", Mode = ExportMode.LosslessCopy, SourceDuration = 60,
                SourceWidth = 1920, SourceHeight = 1080, Crop = crop, Segments = new List<EditSegment> { new EditSegment { Start = 5, End = 25 } },
            };
            Ok(FfmpegArgs.RequiresReencode(one), "a crop can't be a stream copy: it re-encodes");
            var p1 = FfmpegArgs.Build(one, "libx264", sandbox);
            Ok(!p1.IsLosslessCopy && p1.Steps.Count == 1 && p1.Steps[0].Args.Contains("-vf \"crop=1080:1080:420:0\""), "one part: -vf crop=w:h:x:y " + p1.Steps[0].Args);
            one.Segments.Add(new EditSegment { Start = 40, End = 50 });
            var p2 = FfmpegArgs.Build(one, "libx264", sandbox).Steps[0].Args;
            Ok(p2.Contains("[0:v]crop=1080:1080:420:0[v0]") && p2.Contains("[1:v]crop=1080:1080:420:0[v1]") && p2.Contains("concat=n=2"), "two parts: each input cropped in the filter graph");
            one.Mode = ExportMode.TargetSize; one.TwoPass = true;
            var p3 = FfmpegArgs.Build(one, "libx264", sandbox);
            Ok(p3.Steps.Count == 2 && p3.Steps.All(s => s.Args.Contains("crop=1080:1080:420:0")), "both passes crop");

            // the editor's crop reaches the export dialog's request, for a rotated phone video too
            var tl = new EditTimeline(); tl.Reset(60);
            var info = new MediaInfo { Path = @"C:\v\phone.mp4", Duration = 60, Width = 1920, Height = 1080, SourceRotation = 90, HasVideo = true, HasAudio = true };
            var fromEditor = EditCrop.ForExport(new RectangleF(0, 0.25f, 1, 0.5f), info.Width, info.Height, info.SourceRotation);
            using (var form = new EditExportForm(1f, new Settings(), info.Path, tl, info, new double[0], null, 0, () => Task.FromResult<string>(null), null, _ => true, fromEditor))
            {
                var req = form.BuildRequest();
                Ok(req.Crop.HasValue && req.Crop.Value.W == 1080 && req.Crop.Value.H == 960 && req.Crop.Value.Y == 480, "portrait crop survives the dialog (not clamped to 1920x1080 the wrong way): " + req.Crop);
                Ok(req.SourceWidth == 1080 && req.SourceHeight == 1920, "the dialog works in the turned frame");
                var args = FfmpegArgs.Build(req, "libx264", sandbox).Steps.Last().Args;
                Ok(args.Contains("crop=1080:960:0:480"), "and ffmpeg gets it: " + args);
            }
        }

        static void MuteExport_()
        {
            string src = @"C:\v\a.mkv";
            ExportRequest Req(ExportMode m, string outExt, params EditSegment[] segs) => new ExportRequest
            {
                SourcePath = src, OutputPath = @"C:\v\a - out" + outExt, Mode = m, SourceDuration = 120, SourceWidth = 1920, SourceHeight = 1080,
                MuteAudio = true, Segments = segs.ToList(), Encoder = EncoderChoice.X264, TwoPass = true, TargetMb = 10,
            };
            var cut = FfmpegArgs.Build(Req(ExportMode.LosslessCopy, ".mp4", new EditSegment { Start = 10, End = 40 }), "copy", sandbox);
            Ok(cut.IsLosslessCopy && cut.Steps[0].Args.Contains("-c copy") && cut.Steps[0].Args.Contains("-an") && !cut.Steps[0].Args.Contains("0:a"), "lossless cut, muted: -an, no audio mapped: " + cut.Steps[0].Args);
            var mkv = FfmpegArgs.Build(Req(ExportMode.LosslessCopy, ".mkv", new EditSegment { Start = 10, End = 40 }), "copy", sandbox);
            Ok(mkv.Steps[0].Args.Contains("-map 0 -map -0:a -an"), ".mkv keeps every other stream but drops audio: " + mkv.Steps[0].Args);
            var merged = FfmpegArgs.Build(Req(ExportMode.LosslessCopy, ".mkv", new EditSegment { Start = 0, End = 20 }, new EditSegment { Start = 50, End = 60 }), "copy", sandbox);
            Ok(merged.Steps.All(s => s.Args.Contains("-an")), "lossless merge: every cut and the concat drop audio");
            var shrink = FfmpegArgs.Build(Req(ExportMode.TargetSize, ".mp4", new EditSegment { Start = 0, End = 120 }), "libx264", sandbox);
            Ok(shrink.Steps.All(s => s.Args.Contains("-an")) && !shrink.Steps.Any(s => s.Args.Contains("-c:a")), "shrink, muted: -an on both passes, no audio encoder");
            var multi = FfmpegArgs.Build(Req(ExportMode.Quality, ".mp4", new EditSegment { Start = 0, End = 20 }, new EditSegment { Start = 50, End = 60 }), "libx264", sandbox).Steps[0].Args;
            Ok(multi.Contains("concat=n=2:v=1:a=0[vout]") && multi.Contains("-map \"[vout]\" -an") && !multi.Contains("[0:a]"), "re-encoded merge, muted: video only concat");
            var keep = Req(ExportMode.LosslessCopy, ".mp4", new EditSegment { Start = 10, End = 40 }); keep.MuteAudio = false;
            Ok(!FfmpegArgs.Build(keep, "copy", sandbox).Steps[0].Args.Contains("-an"), "not muted: audio kept");

            // target size: muted gives the whole budget to the picture
            var with = BitrateMath.Calculate(120, 10, true);
            var without = BitrateMath.Calculate(120, 10, false);
            Ok(without.AudioKbps == 0 && without.VideoKbps == with.VideoKbps + with.AudioKbps, "muted: 0 kbps audio, its share goes to video (" + with.VideoKbps + "+" + with.AudioKbps + " -> " + without.VideoKbps + ")");
            Ok(shrink.Steps[1].Args.Contains("-b:v " + without.VideoKbps + "k"), "the encoder gets the bigger video budget");

            // the dialog's switch
            var tl = new EditTimeline(); tl.Reset(120);
            var info = new MediaInfo { Path = src, Duration = 120, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true };
            using (var form = new EditExportForm(1.25f, new Settings(), src, tl, info, new double[0], null, 0, () => Task.FromResult<string>(null), null, _ => true))
            {
                form.SetModeForTest(ExportMode.TargetSize);
                Ok(form.Hits.ContainsKey("mute") && !Overlaps(form.Hits), "Remove the audio switch, nothing overlaps");
                Ok(!form.BuildRequest().MuteAudio, "off by default");
                form.Press("mute");
                Ok(form.BuildRequest().MuteAudio && form.MuteAudio, "the switch mutes the export");
            }
            var silent = new MediaInfo { Path = src, Duration = 120, Width = 1920, Height = 1080, HasVideo = true, HasAudio = false };
            using (var form = new EditExportForm(1.25f, new Settings(), src, tl, silent, new double[0], null, 0, () => Task.FromResult<string>(null), null, _ => true))
            {
                Ok(!form.Hits.ContainsKey("mute"), "a video with no audio: the switch is off and can't be pressed");
                form.MuteAudio = true;
                Ok(!form.MuteAudio, "and stays off");
            }
        }

        static void EditorBar_()
        {
            var tl = new EditTimeline(); tl.Reset(1440); tl.SplitAt(600);
            var h = new EditHistory(tl);
            using (var bar = new BottomBar(1.25f) { Width = 1400, HasFile = true, Duration = 1440, Position = 700, Timeline = tl, History = h })
            {
                Ok(bar.Shows("anime4k") && !bar.Shows("setin"), "player row first");
                bar.EditMode = true;
                var hits = bar.Hits;
                var want = new[] { "play", "mute", "volume", "time", "setin", "setout", "split", "keep", "delpart", "crop", "snapkf", "parts", "undo", "redo", "export", "done", "in", "out", "seek" };
                Ok(want.All(hits.ContainsKey), "editor row: " + string.Join(",", want.Where(k => !hits.ContainsKey(k))) + " missing");
                Ok(!hits.ContainsKey("anime4k") && !hits.ContainsKey("subs"), "player buttons step aside in the editor");
                Ok(!bar.Swapping, "no animation when the bar is not on screen");
                Eq(bar.Height, (int)Math.Round(BottomBar.BarHeight * 1.25f), "same bar height");
                var fired = new List<string>();
                bar.EditorAction += (k, r) => fired.Add(k);
                foreach (var k in new[] { "setin", "split", "parts", "undo", "export", "done" }) bar.Press(k);
                Eq("setin,split,parts,undo,export,done", string.Join(",", fired), "editor buttons raise their own keys");
                Ok(!hits.ContainsKey("edit"), "no editor icon on the bar: Done closes the editor");
                Ok(bar.Tip("undo").Contains("Ctrl+Z") && bar.Tip("redo").Contains("Ctrl+Y") && bar.Tip("setin").Contains("["), "hints carry the keys");

                bool clean = true, inside = true, essential = true;
                string where = "";
                foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
                    using (var x = new BottomBar(scale) { HasFile = true, Duration = 7200, Timeline = tl, History = h })
                    {
                        x.EditMode = true;
                        for (int w = (int)(320 * scale); w <= (int)(1140 * scale); w += 7)
                        {
                            x.Width = w;
                            var hh = x.Hits;
                            var row = hh.Where(kv => kv.Key != "in" && kv.Key != "out").ToDictionary(kv => kv.Key, kv => kv.Value);
                            if (Overlaps(row) && clean) { clean = false; where = scale + "x at " + w + ": " + string.Join(" ", row.Where(kv => kv.Key != "seek").OrderBy(kv => kv.Value.X).Select(kv => kv.Key + "[" + kv.Value.X + "-" + kv.Value.Right + "]")); }
                            if (hh.Values.Any(r => r.Left < 0 || r.Right > w)) inside = false;
                            if (!hh.ContainsKey("play") || !hh.ContainsKey("done") || !hh.ContainsKey("export") || !hh.ContainsKey("seek")) essential = false;
                        }
                        x.Width = (int)(1120 * scale);
                        if (!x.Shows("volume") || !x.Shows("mute")) essential = false;
                    }
                Ok(clean, "editor row: no overlaps at any width or scale " + where);
                Ok(inside, "editor row stays inside the bar");
                Ok(essential, "play, Export, Done and seek always there; volume kept on a full bar");
                bar.EditMode = false;
                Ok(bar.Shows("anime4k") && !bar.Shows("done"), "Done: back to the player row");
            }

            // the Parts popup: list only, its changes are undoable
            tl.Reset(100); tl.SplitAt(40);
            h.Clear();
            using (var pp = new PartsPopup(1.25f, tl, h))
            {
                pp.DisableAutoCloseForTest();
                var ph = pp.Hits;
                Ok(ph.ContainsKey("part:0") && ph.ContainsKey("up:1") && ph.ContainsKey("down:0") && ph.ContainsKey("del:1") && ph.ContainsKey("keep:0"), "parts: pick, keep or cut, move, delete");
                Ok(!ph.ContainsKey("export") && !ph.ContainsKey("setin"), "nothing but the parts");
                Ok(!Overlaps(ph), "parts rows don't overlap");
                pp.Press("up:1");
                Eq(40.0, tl.Segments[0].Start, "moved up");
                Ok(h.CanUndo && h.UndoName == "Move part", "and it can be undone");
                h.Undo();
                Eq(0.0, tl.Segments[0].Start, "undone");
            }
        }

        static void EditorShortcuts_()
        {
            var m = new ShortcutMap();
            Eq("undo", m.Find(Keys.Control | Keys.Z), "Ctrl+Z undoes");
            Eq("redo", m.Find(Keys.Control | Keys.Y), "Ctrl+Y redoes");
            Eq("redo", m.Find(Keys.Control | Keys.Shift | Keys.Z), "Ctrl+Shift+Z redoes");
            Eq("markin", m.Find(Keys.OemOpenBrackets), "[ sets start");
            Eq("markout", m.Find(Keys.OemCloseBrackets), "] sets end");
            Eq("delpart", m.Find(Keys.Delete), "Delete deletes the part");
            Eq("keep", m.Find(Keys.K), "K keeps or cuts");
            Eq("crop", m.Find(Keys.C), "C crops");
            Eq("Ctrl+Y or Ctrl+Shift+Z", m.Text("redo"), "both redo keys shown");
            var editor = ShortcutMap.Actions.Where(a => a.Editor).Select(a => a.Id).ToList();
            Ok(new[] { "edit", "markin", "markout", "split", "keep", "delpart", "undo", "redo", "crop", "snapkf", "export", "exitedit" }.All(editor.Contains), "every editor action is in the Editor list");
            m.Assign("split", Keys.B);
            Eq("B", m.Text("split"), "rebind split");
            string ini = Path.Combine(sandbox, "keys.ini");
            var s = new Settings(); s.Shortcuts.Assign("undo", Keys.Control | Keys.U); s.Save(ini);
            Eq("undo", Settings.Load(ini).Shortcuts.Find(Keys.Control | Keys.U), "rebound undo is saved");
        }

        static void FasterBars_()
        {
            Ok(Math.Abs(Settings.DefaultHideDelay - 1.0 / 1.38) < 0.001, "hide delay is 1.38x quicker: " + Settings.DefaultHideDelay);
            Eq(725L, AutoHide.DefaultIdleMs, "725 ms");
            Ok(Math.Abs(OverlayWindow.FadeOutMs - 180 / 1.38) < 0.01, "fade out 1.38x quicker too");
            Eq(Settings.DefaultHideDelay, new Settings().HideDelay, "new settings use it");
            string f = Path.Combine(sandbox, "hide.ini");
            File.WriteAllText(f, "hidedelay=1\n");
            Eq(Settings.DefaultHideDelay, Settings.Load(f).HideDelay, "the old saved default of 1s becomes the new default");
            File.WriteAllText(f, "hidedelay=3\n");
            Eq(3.0, Settings.Load(f).HideDelay, "a delay picked by hand is kept");
            var s = new Settings(); s.Save(f);
            Ok(!File.ReadAllText(f).Contains("barhide") && !File.ReadAllText(f).Contains("hidedelay"), "the default isn't written, so it can improve later");
            s.HideDelay = 1; s.Save(f);
            Eq(1.0, Settings.Load(f).HideDelay, "picking 1s by hand now sticks");
            var a = new AutoHide();
            var moved = new BarSight { Over = true, Moved = true };
            var rest = new BarSight { Over = true };
            Ok(a.Visible(0, moved) && a.Visible(700, rest) && !a.Visible(730, rest), "bars leave 725 ms after the mouse rests, even paused");
        }

        static void Zoom_()
        {
            var z = new VideoZoom();
            Ok(!z.Zoomed && z.Percent == 100 && z.Mpv == "0", "starts at 100% (video-zoom 0)");
            z.Step(1); Eq(110, z.Percent, "one step in: 110%");
            z.Step(1); z.Step(1); Eq(130, z.Percent, "steps of about 10%, snapped to 5%");
            z.Step(-5); Eq(100, z.Percent, "zooming back out stops at 100% on the way");
            z.Step(-1); Eq(90, z.Percent, "then below");
            for (int i = 0; i < 40; i++) z.Step(1);
            Eq(400, z.Percent, "never past 400%");
            Ok(!z.Step(1), "at the top nothing changes");
            Eq("2", z.Mpv, "400% is video-zoom 2 (log2)");
            for (int i = 0; i < 40; i++) z.Step(-1);
            Eq(50, z.Percent, "never under 50%");
            Ok(z.Reset() && z.Percent == 100 && !z.Reset(), "reset to 100%");
            var m = new ShortcutMap();
            Eq("zoomin", m.Find(Keys.Control | Keys.Oemplus), "Ctrl+= zooms in");
            Eq("zoomin", m.Find(Keys.Add), "Num + zooms in");
            Eq("zoomout", m.Find(Keys.Control | Keys.OemMinus), "Ctrl+- zooms out");
            Eq("zoomout", m.Find(Keys.Subtract), "Num - zooms out");
            Eq("zoomreset", m.Find(Keys.Control | Keys.D0), "Ctrl+0 resets");
            Eq("zoomreset", m.Find(Keys.NumPad0), "Num 0 resets");
            Eq("Ctrl+= or Num +", m.Text("zoomin"), "shown plainly");
            Ok(!ShortcutMap.Action("zoomin").Editor, "zoom is a player shortcut");
        }

        static void ZoomWindow_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680) };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                fake.State.Duration = 600; f.Open(@"C:\v\a.mkv"); fake.Raise(); Pump(30);
                f.HandleKey(Keys.Control | Keys.Oemplus);
                Ok(fake.Get("video-zoom") == z(110), "Ctrl+= sets mpv's video-zoom: " + fake.Get("video-zoom"));
                Ok(f.VolumeHudForTest.Visible && f.VolumeHudForTest.ZoomPercent == 110, "the small HUD says 110%");
                Ok(!f.BarWindowForTest.Wanted && !f.TopWindowForTest.Wanted, "without waking the bars");
                f.HandleKey(Keys.Add); f.HandleKey(Keys.Subtract); f.HandleKey(Keys.Control | Keys.OemMinus);
                Eq(100, f.ZoomForTest.Percent, "Num +, Num -, Ctrl+- step back");
                f.ZoomWheelForTest = true;
                string vol = fake.Get("volume");
                f.WheelForTest(240);
                Ok(f.ZoomForTest.Percent == 120 && fake.Get("volume") == vol, "Ctrl+wheel zooms (two notches) and leaves the volume alone");
                f.ZoomWheelForTest = false;
                f.WheelForTest(120);
                Ok(f.ZoomForTest.Percent == 120 && fake.Get("volume") != vol, "the plain wheel is still volume");
                Ok(f.ZoomPage(null).Any(r => r.Text == "Reset zoom (120%)" && r.Detail == "Ctrl+0" && !r.Disabled), "right-click menu: reset zoom with its compact key");
                f.HandleKey(Keys.NumPad0);
                Ok(fake.Get("video-zoom") == "0" && f.ZoomForTest.Percent == 100, "Num 0 resets");
                f.HandleKey(Keys.Control | Keys.Oemplus);
                fake.Log.Clear();
                f.Open(@"C:\v\b.mkv");
                Ok(f.ZoomForTest.Percent == 110 && fake.Get("video-zoom") == z(110), "remembered session zoom stays across videos by default");
                st.RememberZoomInSession = false;
                fake.Log.Clear();
                f.Open(@"C:\v\c.mkv");
                Ok(fake.Log.Contains("set video-zoom=0") && f.ZoomForTest.Percent == 100, "with session zoom off, a new video starts unzoomed");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }

        static string z(int percent) => (Math.Log(percent / 100.0) / Math.Log(2)).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

        static void WindowFit_()
        {
            var four3 = WindowFit.Scale(new Size(800, 600), new Size(480, 270), new Size(320, 180), new Size(1920, 1040));
            Ok(Math.Abs(four3.Width / (double)four3.Height - 4.0 / 3) < 0.01, "mini keeps a 4:3 window's shape: " + four3);
            Ok(Math.Abs(four3.Width * four3.Height - 480 * 270) < 480 * 270 * 0.02, "at about the mini size's area");
            var tall = WindowFit.Scale(new Size(600, 1000), new Size(480, 270), new Size(320, 180), new Size(960, 520));
            Ok(tall.Height <= 520 && Math.Abs(tall.Width / (double)tall.Height - 0.6) < 0.01, "a portrait shape still fits the screen: " + tall);
            Ok(WindowFit.SameAspect(new Size(1600, 900), new Size(480, 271)) && !WindowFit.SameAspect(new Size(1600, 900), new Size(400, 300)), "same shape within 1%");
            var work = new Rectangle(0, 0, 1920, 1040);
            var corner = WindowFit.Anchor(new Rectangle(1428, 758, 480, 270), new Size(400, 300), work, true);
            Ok(corner.Right == 1908 && corner.Bottom == 1028, "a bottom-right mini stays in its corner: " + corner);
            var centred = WindowFit.Anchor(new Rectangle(100, 100, 1000, 600), new Size(800, 600), work, false);
            Eq(new Rectangle(200, 100, 800, 600), centred, "full size comes back centred where it was");
            Ok(work.Contains(WindowFit.Anchor(new Rectangle(1800, 900, 400, 400), new Size(600, 400), work, false)), "never off the screen");
        }

        // the real window with a stand-in player (hidden desktop only)
        static void EditorWindow_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            Theme.SetMode(ThemeMode.Dark);
            File.Delete(Paths.Settings);
            var st = new Settings { Window = new Rectangle(120, 90, 1200, 700) };
            var fake = new FakePlayer();
            var mouse = new Point(-4000, -4000);
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => mouse };
            try
            {
                f.Show(); Pump(200);
                fake.State.Duration = 600; fake.State.Position = 100; fake.State.VideoW = 1920; fake.State.VideoH = 1080;
                f.Open(@"C:\v\clip.mkv"); fake.Raise(); Pump(60);
                var bar = f.BarForTest;

                // in-bar editor: its shortcut swaps the row, no floating card
                f.HandleKey(Keys.E); Pump(30);
                Ok(f.EditModeForTest && bar.EditMode && bar.Shows("setin") && bar.Shows("done") && bar.Shows("volume"), "Editor: the bar's own row turns into the editor (volume kept)");
                Ok(Application.OpenForms.OfType<Form>().All(x => x == f || x is OverlayWindow || x is Toast || x is VolumeHud || x is HintWindow), "no floating editor window");

                // edits through the bar and keys, all undoable
                fake.State.Position = 100;
                f.EditorKeyForTest("setin"); Pump(20);
                fake.State.Position = 400;
                f.HandleKey(Keys.OemCloseBrackets); Pump(20);
                Eq("100-400", Parts(f.TimelineForTest), "[ and the Start button trim");
                fake.State.Position = 250;
                f.HandleKey(Keys.X);
                Eq("100-250 250-400", Parts(f.TimelineForTest), "X splits");
                f.HandleKey(Keys.K);
                Eq("100-250 250-400x", Parts(f.TimelineForTest), "K cuts the part");
                f.HandleKey(Keys.Control | Keys.Z);
                Eq("100-250 250-400", Parts(f.TimelineForTest), "Ctrl+Z undoes");
                f.HandleKey(Keys.Control | Keys.Z); f.HandleKey(Keys.Control | Keys.Z);
                Eq("100-600", Parts(f.TimelineForTest), "undo, undo: back past the split and the End");
                f.HandleKey(Keys.Control | Keys.Y);
                Eq("100-400", Parts(f.TimelineForTest), "Ctrl+Y redoes");
                f.HandleKey(Keys.Control | Keys.Shift | Keys.Z);
                Eq("100-250 250-400", Parts(f.TimelineForTest), "Ctrl+Shift+Z redoes too");
                f.HandleKey(Keys.Delete);
                Ok(f.TimelineForTest.Segments.Count == 1, "Delete removes the part");
                f.HandleKey(Keys.Control | Keys.Z);

                // the Parts popup hangs from its button
                f.EditorKeyForTest("parts"); Pump(60);
                var parts = f.PartsForTest;
                Ok(parts != null && parts.Visible && parts.Owner == f && parts.Bottom <= f.BarWindowForTest.Top + 2, "Parts pops up above its button: " + parts?.Bounds + " bar " + f.BarWindowForTest.Bounds);
                parts.DisableAutoCloseForTest();
                parts.Press("down:0"); Pump(20);
                Eq("250-400 100-250", Parts(f.TimelineForTest), "reorder from the popup");
                f.HandleKey(Keys.Control | Keys.Z);
                Eq("100-250 250-400", Parts(f.TimelineForTest), "undo a reorder");
                parts.ClosePopup(); Pump(40);

                // crop: the frame over the video, the live crop in mpv, the crop into the export
                fake.Props["video-params/w"] = "1920"; fake.Props["video-params/h"] = "1080"; fake.Props["video-params/rotate"] = "0";
                f.HandleKey(Keys.C); Pump(60);
                var ov = f.CropOverlayForTest;
                Ok(f.CropModeForTest && ov != null && ov.Visible && ov.Owner == f, "C opens the crop frame over the video");
                Ok(fake.Get("video-crop") == "" && fake.Get("panscan") == "0", "the whole picture under the frame (no crop, no zoom)");
                var video = f.VideoForTest.RectangleToScreen(f.VideoForTest.ClientRectangle);
                Eq(video, ov.Bounds, "the frame lies exactly on the video");
                var d = ov.DisplayBox;
                ov.DragForTest(CropHandle.Left, new Point((int)d.Left, (int)(d.Top + d.Height / 2)), new Point((int)(d.Left + d.Width / 4), (int)(d.Top + d.Height / 2)));
                Ok(f.HistoryForTest.Crop.HasValue && Math.Abs(f.HistoryForTest.Crop.Value.X - 0.25f) < 0.01, "dragging the left edge crops a quarter off: " + f.HistoryForTest.Crop);
                Ok(bar.HasEditCrop, "the bar says Crop on");
                f.HandleKey(Keys.Escape); Pump(30);
                Ok(!f.CropModeForTest && f.EditModeForTest, "Esc closes the crop frame first");
                Ok(MpvCropNear(fake.Get("video-crop"), 1440, 1080, 480, 0), "Done: mpv shows the crop live: " + fake.Get("video-crop"));
                var ex = f.ExportCropForTest(1920, 1080, 0);
                Ok(ex.HasValue && Math.Abs(ex.Value.W - 1440) <= 2 && Math.Abs(ex.Value.X - 480) <= 2 && ex.Value.H == 1080 && ex.Value.W % 2 == 0, "and the export gets the same region: " + ex);
                f.HandleKey(Keys.Control | Keys.Z);
                Ok(!f.HistoryForTest.Crop.HasValue && fake.Get("video-crop") == "", "undo the crop: whole picture again");
                f.HandleKey(Keys.Control | Keys.Y);
                Ok(MpvCropNear(fake.Get("video-crop"), 1440, 1080, 480, 0), "redo the crop");

                // right-click: the editor's own menu with keys
                f.ShowContextMenu(f.PointToScreen(new Point(300, 200))); Pump(60);
                var menu = PopupMenu.Current;
                Ok(menu != null && menu.Owner == f, "right-click opens Blend's own menu");
                menu?.DisableAutoCloseForTest();
                var rows = menu?.ItemsForTest.ToList() ?? new List<PopupItem>();
                PopupItem RowOf(string start) => rows.FirstOrDefault(r => r.Text != null && r.Text.StartsWith(start));
                Ok(RowOf("Set start")?.Detail == "[" && RowOf("Set end")?.Detail == "]" && RowOf("Split")?.Detail == "X", "editor menu: trims and split with their keys");
                Ok(RowOf("Undo")?.Detail == "Ctrl+Z" && RowOf("Redo")?.Detail.StartsWith("Ctrl+Y") == true && RowOf("Exit the editor") != null && RowOf("Export")?.Detail == "Ctrl+E", "undo, redo, export and exit with their keys");
                Ok(RowOf("Crop")?.Selected == true && RowOf("Snap to keyframes") != null, "crop shows it is on");
                menu?.CloseMenu(); Pump(30);
                st.Shortcuts.Assign("split", Keys.B);
                Ok(f.ContextPage((r, k) => { }).Any(r => r.Text != null && r.Text.StartsWith("Split") && r.Detail == "B"), "a rebound key shows in the menu at once");
                st.Shortcuts.Reset();

                // Done swaps back; the player menu
                f.EditorKeyForTest("done"); Pump(30);
                Ok(!f.EditModeForTest && !bar.EditMode && bar.Shows("anime4k") && !bar.Shows("setin"), "Done: the player row is back");
                Eq("", fake.Get("video-crop"), "leaving the editor drops the live crop");
                var player = f.ContextPage((r, k) => { });
                var seekSub = f.SeekPage(null);
                var skipSub = f.AutoSkipPage((r, k) => { }, null);
                var videoSub = f.VideoPage((r, k) => { }, null);
                string SeekDetail(string start) => seekSub.FirstOrDefault(r => r.Text != null && r.Text.StartsWith(start))?.Detail;
                Ok(player.FirstOrDefault(r => r.Text == "Play" || r.Text == "Pause")?.Detail == "Space" && skipSub.FirstOrDefault(r => r.Text == "Skip intro")?.Detail == "S" && SeekDetail("Back 5") == "Left" && SeekDetail("Forward 30") == "Shift+Right", "player menu: play, skip, seeks with compact keys");
                Ok(new[] { "Audio", "Subtitles", "Speed", "Video", "Zoom", "Seek", "Auto-skip", "Open editor", "Up next queue", "Open a video...", "Close video" }.All(t => player.Any(r => r.Text == t)), "player menu: compact top-level items");
                Ok(new[] { "Anime4K", "Remove black bars", "Smooth motion", "Copy frame", "Copy frame with subtitles", "Fullscreen" }.All(t => videoSub.Any(r => r.Text == t)), "video submenu: everything asked for");
                Ok(player.All(r => r.Text == null || !r.Text.Contains("\u2014")), "plain labels");
                Ok(f.HandleKey(Keys.Control | Keys.Z) == false, "Ctrl+Z does nothing outside the editor");

                // Esc order with fullscreen; closing while editing never comes back as the editor
                f.SetEditModeForTest(true);
                f.HandleKey(Keys.F); Pump(60);
                f.HandleKey(Keys.Escape); Pump(60);
                Ok(!f.FullscreenForTest && f.EditModeForTest, "Esc leaves fullscreen before the editor");
                f.HandleKey(Keys.Escape);
                Ok(!f.EditModeForTest, "then closes the editor");
                f.SetEditModeForTest(true); f.HandleKey(Keys.C); Pump(30);
                f.Close(); Pump(100);
                string saved = File.Exists(Paths.Settings) ? File.ReadAllText(Paths.Settings) : "";
                Ok(!saved.Split('\n').Any(l => l.StartsWith("edit") || l.StartsWith("crop") || l.StartsWith("parts")), "nothing about the editor is saved");
            }
            finally { if (!f.IsDisposed) f.Close(); Pump(50); }

            var again = new MainForm(Settings.Load(), null) { PlayerFactory = h => new FakePlayer(), ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                again.Show(); Pump(150);
                Ok(!again.EditModeForTest && !again.CropModeForTest && !again.BarForTest.EditMode && again.CropOverlayForTest == null, "reopens as the plain player");
            }
            finally { again.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }

        static void PinShape_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var st = new Settings { Window = new Rectangle(100, 80, 1000, 760), MiniWindow = new Rectangle(1300, 700, 480, 270) };
            var f = new MainForm(st, null) { PlayerFactory = h => new FakePlayer(), ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                double Shape() => f.ClientSize.Width / (double)f.ClientSize.Height;
                double before = Shape();
                f.SetPinForTest(true, true); Pump(100);
                Ok(f.MiniForTest && Math.Abs(Shape() / before - 1) < 0.02, "mini-player keeps the window's shape (" + before.ToString("0.00") + " -> " + Shape().ToString("0.00") + "), not the old 16:9 mini");
                Ok(Math.Abs(f.ClientSize.Width * f.ClientSize.Height - 480 * 270) < 480 * 270 * 0.15, "about the old mini's size: " + f.ClientSize);
                // he makes the mini wide, then unpins: the full window comes back in that shape
                f.Size = new Size(640, 300); Pump(60);
                double wide = Shape();
                f.SetPinForTest(false, false); Pump(100);
                Ok(!f.MiniForTest && Math.Abs(Shape() / wide - 1) < 0.02 && f.Width > 640, "unpin keeps the shape just picked: " + f.Bounds);
                var full = f.Bounds;
                f.SetPinForTest(true, true); Pump(60); f.SetPinForTest(false, false); Pump(60);
                Ok(Math.Abs(f.Width - full.Width) <= 2 && Math.Abs(f.Height - full.Height) <= 2, "pin and unpin without a resize comes back the same");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }
    }
}
