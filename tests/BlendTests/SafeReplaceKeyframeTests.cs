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
        // Save verification for lossless copies, which start on a keyframe and so run longer than the cut.
        // The measured lengths below come from real ffmpeg stream-copy cuts of a file with a keyframe every 5.005s.
        static void SafeSaveKeyframes_()
        {
            var kfs = Enumerable.Range(0, 19).Select(i => i * 5.005).ToArray();
            ExportRequest Req(ExportMode m, params double[] startEnd)
            {
                var r = new ExportRequest { SourcePath = "x.mp4", Mode = m, SourceDuration = 90, Keyframes = kfs };
                for (int i = 0; i < startEnd.Length; i += 2) r.Segments.Add(new EditSegment { Start = startEnd[i], End = startEnd[i + 1], Keep = true });
                return r;
            }
            bool Fits(ExportRequest r, double d) { SafeReplace.DurationRange(r, out double lo, out double hi); return d >= lo && d <= hi; }

            var late = Req(ExportMode.LosslessCopy, 17.215, 64.215);          // 47s cut, 2.2s past a keyframe
            Ok(Math.Abs(SafeReplace.KeyframeLeadIn(late) - 2.2) < 0.001, "lead-in is the distance back to the keyframe");
            Ok(Fits(late, 49.2) && Fits(late, 49.38) && Fits(late, 47.0), "lossless: keyframe lead-in passes, so does an exact length");
            Ok(!Fits(late, 45.5) && !Fits(late, 12) && !Fits(late, 0), "lossless: a truncated file still fails");
            Ok(!Fits(late, 52) && !Fits(late, 90), "lossless: a wildly long file still fails");

            var onKf = Req(ExportMode.LosslessCopy, 15.015, 62.015);          // MKV seeks back one whole group here
            Ok(Fits(onKf, 47.17) && Fits(onKf, 52.43), "lossless: a start on a keyframe may include the group before it");

            var multi = Req(ExportMode.LosslessCopy, 12.2, 20.2, 34.5, 42.5, 61.9, 69.9);
            Ok(Fits(multi, 33.17), "lossless: lead-in adds up over every part");
            Ok(!Fits(multi, 22) && !Fits(multi, 36), "lossless multi-part: short and overlong fail");

            var head = Req(ExportMode.LosslessCopy, 0, 47);
            Eq(0.0, SafeReplace.KeyframeLeadIn(head), "a part from the very start has no lead-in");
            Ok(!Fits(head, 49.2), "no lead-in, no extra allowance");

            var unknown = Req(ExportMode.LosslessCopy, 17.215, 64.215);
            unknown.Keyframes = null;
            Ok(Fits(unknown, 47.5) && !Fits(unknown, 49.2), "unknown keyframes keep the tight check");

            var sparse = Req(ExportMode.LosslessCopy, 500, 547);
            sparse.Keyframes = new[] { 0.0 };
            Eq(SafeReplace.MaxLeadInSec, SafeReplace.KeyframeLeadIn(sparse), "lead-in is capped");

            foreach (var m in new[] { ExportMode.TargetSize, ExportMode.Quality })
            {
                var re = Req(m, 17.215, 64.215);
                Ok(Fits(re, 47.9) && !Fits(re, 48.1) && !Fits(re, 49.2) && !Fits(re, 45.9), m + " keeps the 1s tolerance");
            }
            var cropped = Req(ExportMode.LosslessCopy, 17.215, 64.215);
            cropped.Crop = new CropRect(100, 100, 0, 0);
            Ok(!Fits(cropped, 49.2), "a cropped lossless request re-encodes, so stays strict");

            // end to end through the real swap
            string dir = Path.Combine(sandbox, "safekf");
            Directory.CreateDirectory(dir);
            string orig = Path.Combine(dir, "clip.mp4");
            SafeReplaceResult Save(ExportMode m, double savedLength)
            {
                File.WriteAllText(orig, "ORIGINAL");
                var r = Req(m, 17.215, 64.215);
                r.SourcePath = orig;
                return SafeReplace.ExecuteAsync(r,
                    (t, ct) => { File.WriteAllText(t.OutputPath, "NEW"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = t.OutputPath }); },
                    (p, ct) => Task.FromResult(new MediaInfo { Duration = savedLength }),
                    null, p => { File.Delete(p); return true; }, File.Move, null, null, CancellationToken.None, maxRetries: 1, retryDelayMs: 0).GetAwaiter().GetResult();
            }
            var ok = Save(ExportMode.LosslessCopy, 49.2);
            Ok(ok.Ok && File.ReadAllText(orig) == "NEW", "lossless save with a 2.2s lead-in replaces the original");
            var cut = Save(ExportMode.LosslessCopy, 30);
            Ok(!cut.Ok && File.ReadAllText(orig) == "ORIGINAL", "truncated lossless save leaves the original");
            var strict = Save(ExportMode.Quality, 49.2);
            Ok(!strict.Ok && File.ReadAllText(orig) == "ORIGINAL", "re-encoded save with the same length is rejected");
            Eq(1, Directory.GetFiles(dir).Length, "no temp or backup files left");
        }
    }
}
