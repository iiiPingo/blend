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
        public string BackupPath;
        public bool ExtensionChanged;
    }

    sealed class SafeReplaceResult
    {
        public bool Ok, Canceled, ExtensionChanged, UsedFallback, CopiedToClipboard, UnloadedOriginal, OriginalKept;
        public string FinalPath, Error, CodecUsed, BackupLeft, VaultEntryId;
        public double NewDuration;
        public long OutputBytes;
    }

    // Safe in-place replacement for editor "Save":
    // 1) Export to a temp file in the same folder with the target container extension.
    // 2) Verify temp file exists, is non-empty, and ffprobe reports duration within 1s of planned length.
    //    A lossless copy may also run longer by what each part picks up before its start (see DurationRange).
    // 3) Unload the playing video in mpv only after verification passes.
    // 4) Rename the original to a backup name in the same folder (brief lock retries), move the temp file into
    //    place, and roll the backup back if that move fails. Only once the new file is in place is the backup
    //    sent to the Recycle Bin (or deleted if recycling fails). From the backup rename on, Cancel is ignored
    //    and the temp file is never deleted, so a half-done swap can't lose both copies.
    // 5) Compute the adjusted playback position across any cuts before the current spot.
    static class SafeReplace
    {
        public const double DurationToleranceSec = 1.0;
        public const double SeekPrerollSec = 0.2;       // ffmpeg can seek ~0.13s before -ss, so a start sitting on a keyframe may pull in the group before it
        public const double PartSlackSec = 0.4;         // each extra stream-copied part adds a few frames of its own
        public const double MaxLeadInSec = 60;          // per part: a longer keyframe gap more likely means an incomplete keyframe list

        // How much extra footage stream copy can put in front of the kept parts: each one starts on a keyframe, not at its cut.
        // Zero for re-encodes, for parts that start at the beginning, and when the keyframes aren't known.
        public static double KeyframeLeadIn(ExportRequest req)
        {
            if (req == null || FfmpegArgs.RequiresReencode(req) || req.Segments == null || req.Keyframes == null || req.Keyframes.Count == 0) return 0;
            double total = 0;
            foreach (var seg in req.Segments)
            {
                if (seg == null || seg.Start <= 0.05) continue;
                double from = 0;
                for (int i = 0; i < req.Keyframes.Count && req.Keyframes[i] <= seg.Start - SeekPrerollSec; i++) from = req.Keyframes[i];
                total += Math.Min(MaxLeadInSec, seg.Start - from);
            }
            return total;
        }

        // Saved lengths that pass verification. Never shorter than planned (minus the tolerance), so truncated files still fail.
        public static void DurationRange(ExportRequest req, out double min, out double max)
        {
            double expected = req.OutputDuration;
            min = expected - DurationToleranceSec;
            max = expected + DurationToleranceSec;
            if (FfmpegArgs.RequiresReencode(req)) return;
            int parts = req.Segments?.Count ?? 0;
            max += KeyframeLeadIn(req) + PartSlackSec * Math.Max(0, parts - 1);
        }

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

            string backupExt = string.IsNullOrEmpty(origExt) ? "" : origExt;
            string backupPath = Path.Combine(dir, "." + stem + ".blend-orig-" + token + backupExt);
            for (int i = 2; exists(backupPath); i++)
                backupPath = Path.Combine(dir, "." + stem + ".blend-orig-" + token + "-" + i + backupExt);

            return new SafeReplaceTarget
            {
                TempPath = tempPath,
                FinalPath = finalPath,
                BackupPath = backupPath,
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
            int retryDelayMs = 120,
            Action<string> deleteFile = null,
            bool keepOriginalInVault = false,
            OriginalsVault originalsVault = null,
            int originalsMaxGb = 10,
            EditRecipe editRecipe = null,
            string replaceTargetPath = null,
            string existingVaultEntryId = null)
        {
            if (req == null || string.IsNullOrEmpty(req.SourcePath))
                return new SafeReplaceResult { Error = "Missing source file." };
            if (!File.Exists(req.SourcePath))
                return new SafeReplaceResult { Error = "Original file wasn't found." };

            bool editingFromOriginal = !string.IsNullOrEmpty(replaceTargetPath);
            string targetBasePath = editingFromOriginal ? replaceTargetPath : req.SourcePath;
            var target = PlanTarget(targetBasePath, req);
            bool copyClip = req.CopyToClipboard;
            req.OutputPath = target.TempPath;
            req.CopyToClipboard = false;

            OriginalsVaultEntry existingEntry = null;
            if (originalsVault != null)
            {
                if (!string.IsNullOrEmpty(existingVaultEntryId))
                    existingEntry = originalsVault.FindById(existingVaultEntryId);
                else if (keepOriginalInVault && !editingFromOriginal)
                    existingEntry = originalsVault.FindForVideo(req.SourcePath);
            }

            bool stashFirstOriginal = keepOriginalInVault && originalsVault != null && !editingFromOriginal && existingEntry == null;

            var res = new SafeReplaceResult { ExtensionChanged = target.ExtensionChanged };
            bool keepTemp = false, committed = false;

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
                DurationRange(req, out double minDur, out double maxDur);
                if (expected > 0 && (probed.Duration < minDur || probed.Duration > maxDur))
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

                // 4. Rename the original to a backup name (or move into the originals vault).
                //    From here on the cancel token is ignored and the temp file is never deleted in finally.
                keepTemp = true;
                var mover = moveFile ?? File.Move;
                int attempts = Math.Max(1, maxRetries);

                if (stashFirstOriginal)
                {
                    string origExt = Path.GetExtension(req.SourcePath ?? "");
                    string vaultBackupPath = originalsVault.ReserveBackupPath(origExt, out string vaultId, out string vaultBackupName);
                    Exception stashErr = await TryWithRetries(() => OriginalsVault.MoveFileSafe(req.SourcePath, vaultBackupPath), attempts, retryDelayMs);
                    if (stashErr != null)
                    {
                        keepTemp = false;
                        res.Error = "Couldn't keep the original file (" + stashErr.Message + "). It may be open in another app. Original file left untouched.";
                        return res;
                    }

                    Exception moveErr = await TryWithRetries(() => mover(target.TempPath, target.FinalPath), attempts, retryDelayMs);
                    if (moveErr != null)
                    {
                        Exception rollbackErr = await TryWithRetries(() => OriginalsVault.MoveFileSafe(vaultBackupPath, req.SourcePath), attempts, retryDelayMs);
                        if (rollbackErr == null)
                        {
                            keepTemp = false;
                            res.Error = "Couldn't put the new file in place (" + moveErr.Message + "). Original file restored.";
                        }
                        else
                        {
                            res.Error = "Couldn't put the new file in place (" + moveErr.Message + ") or restore the original (" + rollbackErr.Message +
                                "). Original copy is safely stored in Blend's originals vault, new video at " + Path.GetFileName(target.TempPath) + ".";
                        }
                        return res;
                    }
                    committed = true;

                    try
                    {
                        string newFp = OriginalsVault.ComputeFingerprint(target.FinalPath);
                        originalsVault.RegisterNew(vaultId, vaultBackupName, origExt, target.FinalPath, newFp, editRecipe);
                        originalsVault.EnforceCap(originalsMaxGb, protectEntryId: vaultId);
                        res.OriginalKept = true;
                        res.VaultEntryId = vaultId;
                    }
                    catch { }
                }
                else
                {
                    bool hadTargetToBackup = File.Exists(targetBasePath);
                    if (hadTargetToBackup)
                    {
                        Exception backupErr = await TryWithRetries(() => mover(targetBasePath, target.BackupPath), attempts, retryDelayMs);
                        if (backupErr != null)
                        {
                            // Original never moved: nothing to roll back, the verified temp copy isn't needed
                            keepTemp = false;
                            res.Error = "Couldn't replace the original file (" + backupErr.Message + "). It may be open in another app. Original file left untouched.";
                            return res;
                        }
                    }

                    // 5. Move the verified temp file into place; on failure put the previous file back
                    Exception moveErr = await TryWithRetries(() => mover(target.TempPath, target.FinalPath), attempts, retryDelayMs);
                    if (moveErr != null)
                    {
                        if (hadTargetToBackup)
                        {
                            Exception rollbackErr = await TryWithRetries(() => mover(target.BackupPath, targetBasePath), attempts, retryDelayMs);
                            if (rollbackErr == null)
                            {
                                keepTemp = false;
                                res.Error = "Couldn't put the new file in place (" + moveErr.Message + "). Original file restored.";
                            }
                            else
                            {
                                res.Error = "Couldn't put the new file in place (" + moveErr.Message + ") or restore the original (" + rollbackErr.Message +
                                    "). Both copies kept: original at " + Path.GetFileName(target.BackupPath) + ", new video at " + Path.GetFileName(target.TempPath) + ".";
                            }
                        }
                        else
                        {
                            res.Error = "Couldn't put the new file in place (" + moveErr.Message + ").";
                        }
                        return res;
                    }
                    committed = true;

                    // 6. New file is safely in place: send the old copy to the Recycle Bin, or delete it if that fails
                    if (hadTargetToBackup)
                    {
                        var recycle = recycleOriginal ?? Native.SendToRecycleBin;
                        bool recycled = false;
                        for (int i = 0; i < attempts && !recycled; i++)
                        {
                            try { recycled = recycle(target.BackupPath); } catch (Exception ex) { Log.Crash(ex); }
                            if (!recycled && i + 1 < attempts && retryDelayMs > 0)
                                await Task.Delay(retryDelayMs);
                        }
                        if (!recycled)
                        {
                            var del = deleteFile ?? File.Delete;
                            if (await TryWithRetries(() => { if (File.Exists(target.BackupPath)) del(target.BackupPath); }, attempts, retryDelayMs) != null)
                                res.BackupLeft = target.BackupPath;
                        }
                    }

                    // Repeat edit on an already-vaulted video or saving from "Edit original again":
                    // keep the first uncut original untouched and only update fingerprint, path, timestamp, and recipe.
                    if (originalsVault != null && existingEntry != null)
                    {
                        try
                        {
                            string newFp = OriginalsVault.ComputeFingerprint(target.FinalPath);
                            originalsVault.UpdateExisting(existingEntry.Id, target.FinalPath, newFp, editRecipe);
                            originalsVault.EnforceCap(originalsMaxGb, protectEntryId: existingEntry.Id);
                            res.OriginalKept = true;
                            res.VaultEntryId = existingEntry.Id;
                        }
                        catch { }
                    }
                }

                res.Ok = true;
                res.FinalPath = target.FinalPath;
                res.NewDuration = probed.Duration;
                res.OutputBytes = bytes;
                if (copyClip && clipboardFileSink != null)
                {
                    try { res.CopiedToClipboard = clipboardFileSink(target.FinalPath); } catch (Exception ex) { Log.Crash(ex); }
                }
                return res;
            }
            catch (OperationCanceledException) when (!keepTemp)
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
                if (!keepTemp && !committed) TryDelete(target.TempPath);
            }
        }

        // Runs a file operation up to 'attempts' times with a short pause between tries. Deliberately takes no
        // cancel token: it's only used once the original file has started moving. Returns the last error, or null.
        static async Task<Exception> TryWithRetries(Action op, int attempts, int delayMs)
        {
            Exception last = null;
            for (int i = 0; i < Math.Max(1, attempts); i++)
            {
                try { op(); return null; }
                catch (Exception ex)
                {
                    last = ex;
                    if (i + 1 < attempts && delayMs > 0) await Task.Delay(delayMs);
                }
            }
            return last;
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
