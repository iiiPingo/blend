using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class SafeReplaceTarget
    {
        public string TempPath;
        public string FinalPath;
        public bool ExtensionChanged;
    }

    sealed class SafeReplaceResult
    {
        public bool Ok, Canceled, ExtensionChanged, UsedFallback, CopiedToClipboard, UnloadedOriginal;
        public string FinalPath, Error, CodecUsed;
        public double NewDuration;
        public long OutputBytes;
    }

    // Safe in-place replacement for editor "Save":
    // 1) Export to a temp file in the same folder with the target container extension.
    // 2) Verify temp file exists, is non-empty, and ffprobe reports duration within 1s of planned length.
    // 3) Unload the playing video in mpv only after verification passes.
    // 4) Move original to Windows Recycle Bin (with brief lock retries), then rename temp to final path.
    // 5) Compute the adjusted playback position across any cuts before the current spot.
    static class SafeReplace
    {
        public const double DurationToleranceSec = 1.0;

        public static SafeReplaceTarget PlanTarget(string sourcePath, ExportRequest req, Func<string, bool> exists = null, string tempToken = null)
        {
            exists = exists ?? File.Exists;
            string dir = Path.GetDirectoryName(sourcePath ?? "") ?? "";
            string stem = Path.GetFileNameWithoutExtension(sourcePath ?? "video");
            if (string.IsNullOrEmpty(stem)) stem = "video";
            string origExt = Path.GetExtension(sourcePath ?? "");

            bool reenc = FfmpegArgs.RequiresReencode(req);
            string targetExt = OutputNamer.DefaultExtension(req.Mode, sourcePath, reenc);
            if (string.IsNullOrEmpty(targetExt)) targetExt = string.IsNullOrEmpty(origExt) ? ".mp4" : origExt;
            if (!targetExt.StartsWith(".")) targetExt = "." + targetExt;

            bool extChanged = !string.Equals(origExt, targetExt, StringComparison.OrdinalIgnoreCase);
            string finalPath;
            if (!extChanged)
            {
                finalPath = sourcePath;
            }
            else
            {
                string candidate = Path.Combine(dir, stem + targetExt);
                // Never overwrite an unrelated existing file when changing container extension
                for (int i = 2; exists(candidate) && !string.Equals(FullOrSame(candidate), FullOrSame(sourcePath), StringComparison.OrdinalIgnoreCase); i++)
                    candidate = Path.Combine(dir, stem + " (" + i + ")" + targetExt);
                finalPath = candidate;
            }

            string token = string.IsNullOrEmpty(tempToken) ? Guid.NewGuid().ToString("N").Substring(0, 8) : tempToken;
            string tempPath = Path.Combine(dir, "." + stem + ".blend-save-" + token + targetExt);
            for (int i = 2; exists(tempPath); i++)
                tempPath = Path.Combine(dir, "." + stem + ".blend-save-" + token + "-" + i + targetExt);

            return new SafeReplaceTarget
            {
                TempPath = tempPath,
                FinalPath = finalPath,
                ExtensionChanged = extChanged,
            };
        }

        // Maps a playback timestamp from the original video to the equivalent spot in the saved video
        // after cuts, trims, or segment reorders.
        public static double AdjustPosition(double originalPos, IReadOnlyList<EditSegment> keptSegments, double newDuration)
        {
            double pos = double.IsNaN(originalPos) || double.IsInfinity(originalPos) ? 0 : Math.Max(0, originalPos);
            double maxDur = newDuration > 0 && !double.IsNaN(newDuration) ? newDuration : double.PositiveInfinity;

            if (keptSegments == null || keptSegments.Count == 0)
                return Math.Max(0, Math.Min(pos, maxDur));

            double acc = 0;
            foreach (var seg in keptSegments)
            {
                if (seg == null) continue;
                double dur = seg.Duration;
                if (pos >= seg.Start - 0.001 && pos <= seg.End + 0.001)
                {
                    double mapped = acc + Math.Max(0, Math.Min(dur, pos - seg.Start));
                    return Math.Max(0, Math.Min(mapped, maxDur));
                }
                acc += dur;
            }

            // Original position was inside a cut region: land at the splice point of the next kept segment after it
            double bestStart = double.PositiveInfinity;
            double bestOffset = -1;
            double offset = 0;
            foreach (var seg in keptSegments)
            {
                if (seg == null) continue;
                if (seg.Start > pos && seg.Start < bestStart)
                {
                    bestStart = seg.Start;
                    bestOffset = offset;
                }
                offset += seg.Duration;
            }

            double fallback = bestOffset >= 0 ? bestOffset : acc;
            return Math.Max(0, Math.Min(fallback, maxDur));
        }

        public static async Task<SafeReplaceResult> ExecuteAsync(
            ExportRequest req,
            Func<ExportRequest, CancellationToken, Task<ExportResult>> exportToTemp,
            Func<string, CancellationToken, Task<MediaInfo>> probeTemp,
            Action unloadOriginal,
            Func<string, bool> recycleOriginal,
            Action<string, string> moveFile,
            Func<string, bool> clipboardFileSink,
            Action<string> onStatus,
            CancellationToken ct,
            int maxRetries = 8,
            int retryDelayMs = 120)
        {
            if (req == null || string.IsNullOrEmpty(req.SourcePath))
                return new SafeReplaceResult { Error = "Missing source file." };
            if (!File.Exists(req.SourcePath))
                return new SafeReplaceResult { Error = "Original file wasn't found." };

            var target = PlanTarget(req.SourcePath, req);
            bool copyClip = req.CopyToClipboard;
            req.OutputPath = target.TempPath;
            req.CopyToClipboard = false;

            var res = new SafeReplaceResult { ExtensionChanged = target.ExtensionChanged };
            bool tempMoved = false;

            try
            {
                // 1. Export to temp file in the same folder
                var exp = await exportToTemp(req, ct);
                res.CodecUsed = exp?.CodecUsed;
                res.UsedFallback = exp?.UsedFallback ?? false;
                if (exp == null)
                {
                    res.Error = "Save failed.";
                    return res;
                }
                if (exp.Canceled)
                {
                    res.Canceled = true;
                    return res;
                }
                if (!exp.Ok)
                {
                    res.Error = exp.Error ?? "Save failed.";
                    return res;
                }

                // 2. Verify temp file before touching the original
                ct.ThrowIfCancellationRequested();
                onStatus?.Invoke("Verifying saved video...");
                if (!File.Exists(target.TempPath))
                {
                    res.Error = "Saved file wasn't created. Original file left untouched.";
                    return res;
                }
                long bytes = new FileInfo(target.TempPath).Length;
                if (bytes <= 0)
                {
                    res.Error = "Saved file is empty. Original file left untouched.";
                    return res;
                }

                MediaInfo probed = probeTemp != null ? await probeTemp(target.TempPath, ct) : null;
                if (probed == null || probed.Duration <= 0)
                {
                    res.Error = "Could not verify saved file with ffprobe. Original file left untouched.";
                    return res;
                }

                double expected = req.OutputDuration;
                if (expected > 0 && Math.Abs(probed.Duration - expected) > DurationToleranceSec)
                {
                    res.Error = "Saved video length (" + probed.Duration.ToString("0.0", CultureInfo.InvariantCulture) +
                        "s) didn't match expected (" + expected.ToString("0.0", CultureInfo.InvariantCulture) + "s). Original file left untouched.";
                    return res;
                }

                // 3. Unload from mpv so Windows releases any file lock
                ct.ThrowIfCancellationRequested();
                onStatus?.Invoke("Replacing original file...");
                if (unloadOriginal != null)
                {
                    unloadOriginal();
                    res.UnloadedOriginal = true;
                }

                // 4. Send original to Recycle Bin (brief retries if Windows/mpv still holds a handle)
                var recycle = recycleOriginal ?? Native.SendToRecycleBin;
                bool recycled = false;
                int attempts = Math.Max(1, maxRetries);
                for (int i = 0; i < attempts; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (recycle(req.SourcePath))
                    {
                        recycled = true;
                        break;
                    }
                    if (i + 1 < attempts && retryDelayMs > 0)
                        await Task.Delay(retryDelayMs, ct);
                }

                if (!recycled)
                {
                    res.Error = "Couldn't move the original file to the Recycle Bin. It may be open in another app.";
                    return res;
                }

                // 5. Rename temp file to final name (brief retries for antivirus/handle lag)
                var mover = moveFile ?? File.Move;
                Exception moveErr = null;
                for (int i = 0; i < attempts; i++)
                {
                    try
                    {
                        mover(target.TempPath, target.FinalPath);
                        tempMoved = true;
                        moveErr = null;
                        break;
                    }
                    catch (Exception ex)
                    {
                        moveErr = ex;
                        if (i + 1 < attempts && retryDelayMs > 0)
                            await Task.Delay(retryDelayMs, ct);
                    }
                }

                if (!tempMoved)
                {
                    res.Error = "Moved original to Recycle Bin, but couldn't rename the new file (" +
                        (moveErr?.Message ?? "locked") + "). New file kept at " + Path.GetFileName(target.TempPath) + ".";
                    // Keep tempPath intact so the user never loses the saved video
                    tempMoved = true;
                    return res;
                }

                res.Ok = true;
                res.FinalPath = target.FinalPath;
                res.NewDuration = probed.Duration;
                res.OutputBytes = bytes;
                if (copyClip && clipboardFileSink != null)
                    res.CopiedToClipboard = clipboardFileSink(target.FinalPath);
                return res;
            }
            catch (OperationCanceledException)
            {
                res.Canceled = true;
                return res;
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                res.Error = ex.Message;
                return res;
            }
            finally
            {
                if (!tempMoved) TryDelete(target.TempPath);
            }
        }

        static string FullOrSame(string path)
        {
            try { return string.IsNullOrEmpty(path) ? "" : Path.GetFullPath(path); }
            catch { return path ?? ""; }
        }

        static void TryDelete(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
