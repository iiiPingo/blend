using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Blend
{
    // Complete editor state persisted alongside a saved original so "Edit original again"
    // restores trim handles, splits/reorders/cuts, crop rectangle, rotation, and EditAudio layers.
    sealed class EditRecipe
    {
        public double SourceDurationSec;
        public List<EditSegment> Segments = new List<EditSegment>();
        public int SelectedSegment;
        public RectangleF? Crop;
        public int RotateDegrees;
        public EditAudio Audio = new EditAudio();

        public static EditRecipe Capture(EditTimeline timeline, RectangleF? crop, int rotateDegrees)
        {
            var r = new EditRecipe
            {
                SourceDurationSec = timeline?.TotalDuration ?? 0,
                SelectedSegment = timeline?.Selected ?? 0,
                Crop = crop,
                RotateDegrees = MediaProbe.NormalizeRotation(rotateDegrees),
                Audio = timeline?.Audio != null ? timeline.Audio.Clone() : new EditAudio(),
            };
            if (timeline?.Segments != null)
            {
                foreach (var seg in timeline.Segments)
                    if (seg != null) r.Segments.Add(seg.Clone());
            }
            return r;
        }

        public EditRecipe Clone()
        {
            var copy = new EditRecipe
            {
                SourceDurationSec = SourceDurationSec,
                SelectedSegment = SelectedSegment,
                Crop = Crop,
                RotateDegrees = MediaProbe.NormalizeRotation(RotateDegrees),
                Audio = Audio != null ? Audio.Clone() : new EditAudio(),
            };
            foreach (var seg in Segments)
                if (seg != null) copy.Segments.Add(seg.Clone());
            return copy;
        }

        public void ApplyTo(EditTimeline timeline, out RectangleF? crop, out int rotateDegrees, Func<string, bool> fileExists = null)
        {
            crop = Crop;
            rotateDegrees = MediaProbe.NormalizeRotation(RotateDegrees);
            if (timeline == null) return;

            var exists = fileExists ?? File.Exists;
            var restoredSegs = new List<EditSegment>();
            var idMap = new Dictionary<int, int>();

            foreach (var s in Segments)
            {
                if (s == null) continue;
                var ns = new EditSegment { Start = s.Start, End = s.End, Keep = s.Keep };
                idMap[s.Id] = ns.Id;
                restoredSegs.Add(ns);
            }

            if (restoredSegs.Count > 0)
                timeline.Restore(restoredSegs, SelectedSegment);

            if (Audio == null) return;

            // Restore embedded & external layers cleanly onto timeline.Audio
            foreach (var l in Audio.Layers)
            {
                if (l == null) continue;
                if (l.Kind == AudioLayerKind.Embedded)
                {
                    var emb = timeline.Audio.Layers.FirstOrDefault(x => x.Kind == AudioLayerKind.Embedded && x.EmbeddedStreamIndex == l.EmbeddedStreamIndex);
                    if (emb == null)
                    {
                        emb = new AudioLayer
                        {
                            Id = "emb:" + l.EmbeddedStreamIndex,
                            Kind = AudioLayerKind.Embedded,
                            EmbeddedStreamIndex = l.EmbeddedStreamIndex,
                            DisplayName = string.IsNullOrWhiteSpace(l.DisplayName) ? "Audio " + (l.EmbeddedStreamIndex + 1) : l.DisplayName,
                        };
                        timeline.Audio.Layers.Add(emb);
                    }
                    emb.Muted = l.Muted;
                    emb.Solo = l.Solo;
                    emb.Gain = EditAudio.ClampGain(l.Gain);
                    emb.Envelope.Clear();
                    foreach (var pt in l.Envelope)
                        emb.AddOrUpdatePoint(pt.TimeSec, pt.Gain, mergeToleranceSec: 0.001);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(l.FilePath)) continue;
                    bool ok;
                    try { ok = exists(l.FilePath); } catch { ok = false; }
                    if (!ok) continue;
                    var added = timeline.Audio.AddExternalLayer(l.FilePath, l.StartOffsetSec, l.TrimStartSec, l.TrimEndSec, l.SourceDurationSec, l.DisplayName);
                    if (added == null) continue;
                    added.Muted = l.Muted;
                    added.Solo = l.Solo;
                    added.Gain = EditAudio.ClampGain(l.Gain);
                    foreach (var pt in l.Envelope)
                        added.AddOrUpdatePoint(pt.TimeSec, pt.Gain, mergeToleranceSec: 0.001);
                }
            }

            // Restore per-section gains mapped by segment order
            timeline.Audio.SectionGains.Clear();
            for (int i = 0; i < Segments.Count && i < timeline.Segments.Count; i++)
            {
                double g = Audio.GetSectionGain(Segments[i].Id);
                if (Math.Abs(g - EditAudio.DefaultGain) > 1e-4)
                    timeline.Audio.SetSectionGain(timeline.Segments[i].Id, g);
            }
        }
    }

    sealed class OriginalsVaultEntry
    {
        public string Id;
        public string EditedPath;
        public string OriginalExt;
        public string BackupFileName;
        public string RecipeFileName;
        public string EditedFingerprint;
        public long BackupBytes;
        public long CreatedUtcTicks;
        public long UpdatedUtcTicks;

        public string BackupPath(string vaultDir) => Path.Combine(vaultDir, BackupFileName ?? "");
        public string RecipePath(string vaultDir) => Path.Combine(vaultDir, RecipeFileName ?? "");
    }

    sealed class OriginalsVaultStats
    {
        public long TotalBytes;
        public int VideoCount;

        public string DisplayText()
        {
            if (VideoCount <= 0) return "No saved originals";
            return FormatSize(TotalBytes) + " used · " + VideoCount + (VideoCount == 1 ? " video" : " videos");
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 MB";
            double mb = bytes / (1024.0 * 1024.0);
            if (mb < 1024.0)
                return mb < 10.0
                    ? Math.Max(0.1, mb).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
                    : Math.Round(mb).ToString("0", CultureInfo.InvariantCulture) + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }
    }

    sealed class RevertOriginalResult
    {
        public bool Ok;
        public bool UnloadedCurrent;
        public string RestoredPath;
        public string Error;
    }

    // Stores uncut original videos + edit recipes under %LOCALAPPDATA%\Blend\originals (injectable for tests).
    // Uses atomic temp-then-replace index persistence, fast rename-safe partial SHA-256 fingerprints,
    // automatic oldest-first size cap eviction, and never logs personal file paths to crash.log.
    sealed class OriginalsVault
    {
        const int FingerprintChunkBytes = 64 * 1024;
        const string IndexFileName = "index.ini";

        readonly string customDir;
        readonly object gate = new object();
        readonly List<OriginalsVaultEntry> entries = new List<OriginalsVaultEntry>();
        bool loaded;

        public OriginalsVault(string directory = null)
        {
            customDir = directory;
        }

        public string VaultDir => !string.IsNullOrEmpty(customDir) ? customDir : Paths.Originals;
        string IndexPath => Path.Combine(VaultDir, IndexFileName);

        public static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string p = path.Trim();
            try { p = Path.GetFullPath(p); } catch { }
            return p.ToLowerInvariant();
        }

        // Fast rename-safe fingerprint: (fileSize, SHA-256 of first 64 KB + last 64 KB).
        public static string ComputeFingerprint(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            try
            {
                if (!File.Exists(filePath)) return null;
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sha = SHA256.Create())
                {
                    long len = fs.Length;
                    byte[] buf = new byte[FingerprintChunkBytes];
                    int headTarget = (int)Math.Min(FingerprintChunkBytes, len);
                    int headRead = ReadExact(fs, buf, headTarget);
                    if (headRead > 0)
                        sha.TransformBlock(buf, 0, headRead, null, 0);

                    long tailStart = Math.Max(0, len - FingerprintChunkBytes);
                    fs.Seek(tailStart, SeekOrigin.Begin);
                    int tailTarget = (int)Math.Min(FingerprintChunkBytes, len - tailStart);
                    int tailRead = ReadExact(fs, buf, tailTarget);
                    sha.TransformFinalBlock(buf, 0, tailRead);

                    return len.ToString(CultureInfo.InvariantCulture) + ":" + ToHex(sha.Hash);
                }
            }
            catch
            {
                return null;
            }
        }

        static int ReadExact(FileStream fs, byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = fs.Read(buf, total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        static string ToHex(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "";
            var c = new char[bytes.Length * 2];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                c[i * 2] = hex[bytes[i] >> 4];
                c[i * 2 + 1] = hex[bytes[i] & 0xF];
            }
            return new string(c);
        }

        // Safe cross-drive file move: File.Move first, falling back to verified copy-then-delete.
        public static void MoveFileSafe(string src, string dst)
        {
            string dstDir = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dstDir)) Directory.CreateDirectory(dstDir);
            try
            {
                File.Move(src, dst);
                return;
            }
            catch (IOException)
            {
                // Cross-volume or locked destination fallback: copy to temp in destination dir, verify size, move, then delete src
                string tmp = dst + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                try
                {
                    long srcLen = new FileInfo(src).Length;
                    File.Copy(src, tmp, overwrite: true);
                    long tmpLen = new FileInfo(tmp).Length;
                    if (tmpLen != srcLen)
                        throw new IOException("Copied file size did not match original.");
                    if (File.Exists(dst))
                    {
                        try { File.Replace(tmp, dst, null); }
                        catch
                        {
                            File.Delete(dst);
                            File.Move(tmp, dst);
                        }
                    }
                    else
                    {
                        File.Move(tmp, dst);
                    }
                    File.Delete(src);
                }
                catch
                {
                    TryDeleteQuiet(tmp);
                    throw;
                }
            }
        }

        public string ReserveBackupPath(string originalExt, out string entryId, out string backupFileName)
        {
            string ext = string.IsNullOrEmpty(originalExt) ? ".mkv" : (originalExt.StartsWith(".") ? originalExt : "." + originalExt);
            Directory.CreateDirectory(VaultDir);
            for (int i = 0; i < 16; i++)
            {
                string id = Guid.NewGuid().ToString("N").Substring(0, 12);
                string fileName = id + ext;
                string full = Path.Combine(VaultDir, fileName);
                if (!File.Exists(full))
                {
                    entryId = id;
                    backupFileName = fileName;
                    return full;
                }
            }
            entryId = Guid.NewGuid().ToString("N");
            backupFileName = entryId + ext;
            return Path.Combine(VaultDir, backupFileName);
        }

        public OriginalsVaultEntry FindById(string entryId)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return null;
            lock (gate)
            {
                EnsureLoadedLocked();
                var e = entries.FirstOrDefault(x => string.Equals(x.Id, entryId, StringComparison.OrdinalIgnoreCase));
                if (e == null) return null;
                if (!File.Exists(e.BackupPath(VaultDir))) return null;
                return CloneEntry(e);
            }
        }

        // Lookup order: normalized edited path + fingerprint first, falling back to fingerprint-only (rename/move safe).
        public OriginalsVaultEntry FindForVideo(string editedPath, string precomputedFingerprint = null)
        {
            if (string.IsNullOrWhiteSpace(editedPath) && string.IsNullOrWhiteSpace(precomputedFingerprint))
                return null;

            string fp = !string.IsNullOrEmpty(precomputedFingerprint) ? precomputedFingerprint : ComputeFingerprint(editedPath);
            string norm = NormalizePath(editedPath);

            lock (gate)
            {
                EnsureLoadedLocked();
                if (!string.IsNullOrEmpty(norm) && !string.IsNullOrEmpty(fp))
                {
                    var exact = entries
                        .Where(e => string.Equals(NormalizePath(e.EditedPath), norm, StringComparison.Ordinal) &&
                                    string.Equals(e.EditedFingerprint, fp, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(e => e.UpdatedUtcTicks)
                        .FirstOrDefault(e => File.Exists(e.BackupPath(VaultDir)));
                    if (exact != null) return CloneEntry(exact);
                }

                if (!string.IsNullOrEmpty(fp))
                {
                    var byFp = entries
                        .Where(e => string.Equals(e.EditedFingerprint, fp, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(e => e.UpdatedUtcTicks)
                        .FirstOrDefault(e => File.Exists(e.BackupPath(VaultDir)));
                    if (byFp != null) return CloneEntry(byFp);
                }

                return null;
            }
        }

        public OriginalsVaultEntry RegisterNew(
            string entryId,
            string backupFileName,
            string originalExt,
            string editedPath,
            string editedFingerprint,
            EditRecipe recipe)
        {
            if (string.IsNullOrWhiteSpace(entryId) || string.IsNullOrWhiteSpace(backupFileName)) return null;
            string backupFull = Path.Combine(VaultDir, backupFileName);
            long backupBytes = 0;
            try { if (File.Exists(backupFull)) backupBytes = new FileInfo(backupFull).Length; } catch { }

            string recipeFileName = entryId + ".recipe";
            long now = DateTime.UtcNow.Ticks;
            var entry = new OriginalsVaultEntry
            {
                Id = entryId,
                EditedPath = editedPath ?? "",
                OriginalExt = string.IsNullOrEmpty(originalExt) ? Path.GetExtension(backupFileName) : originalExt,
                BackupFileName = backupFileName,
                RecipeFileName = recipeFileName,
                EditedFingerprint = editedFingerprint ?? "",
                BackupBytes = backupBytes,
                CreatedUtcTicks = now,
                UpdatedUtcTicks = now,
            };

            lock (gate)
            {
                EnsureLoadedLocked();
                if (recipe != null) SaveRecipeLocked(entry.RecipePath(VaultDir), recipe);
                entries.RemoveAll(e => string.Equals(e.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
                entries.Add(entry);
                PersistIndexLocked();
                return CloneEntry(entry);
            }
        }

        public OriginalsVaultEntry UpdateExisting(
            string entryId,
            string editedPath,
            string editedFingerprint,
            EditRecipe recipe)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return null;
            lock (gate)
            {
                EnsureLoadedLocked();
                var entry = entries.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
                if (entry == null) return null;
                entry.EditedPath = editedPath ?? entry.EditedPath;
                if (!string.IsNullOrEmpty(editedFingerprint)) entry.EditedFingerprint = editedFingerprint;
                entry.UpdatedUtcTicks = DateTime.UtcNow.Ticks;
                if (string.IsNullOrEmpty(entry.RecipeFileName)) entry.RecipeFileName = entry.Id + ".recipe";
                try
                {
                    string bp = entry.BackupPath(VaultDir);
                    if (File.Exists(bp)) entry.BackupBytes = new FileInfo(bp).Length;
                }
                catch { }
                if (recipe != null) SaveRecipeLocked(entry.RecipePath(VaultDir), recipe);
                PersistIndexLocked();
                return CloneEntry(entry);
            }
        }

        public EditRecipe LoadRecipe(OriginalsVaultEntry entry)
        {
            if (entry == null || string.IsNullOrEmpty(entry.RecipeFileName)) return null;
            lock (gate)
            {
                return LoadRecipeLocked(entry.RecipePath(VaultDir));
            }
        }

        public bool RemoveEntry(string entryId, bool deleteBackup = true)
        {
            if (string.IsNullOrWhiteSpace(entryId)) return false;
            lock (gate)
            {
                EnsureLoadedLocked();
                var entry = entries.FirstOrDefault(e => string.Equals(e.Id, entryId, StringComparison.OrdinalIgnoreCase));
                if (entry == null) return false;
                if (deleteBackup) TryDeleteQuiet(entry.BackupPath(VaultDir));
                TryDeleteQuiet(entry.RecipePath(VaultDir));
                entries.Remove(entry);
                PersistIndexLocked();
                return true;
            }
        }

        public int EnforceCap(int maxGb, string protectEntryId = null)
        {
            if (maxGb <= 0) return 0;
            long maxBytes = (long)maxGb * 1024L * 1024L * 1024L;
            return EnforceCapBytes(maxBytes, protectEntryId);
        }

        public int EnforceCapBytes(long maxBytes, string protectEntryId = null)
        {
            if (maxBytes <= 0) return 0;
            lock (gate)
            {
                EnsureLoadedLocked();
                bool dirty = false;

                // Prune missing backups and refresh sizes
                for (int i = entries.Count - 1; i >= 0; i--)
                {
                    var e = entries[i];
                    string bp = e.BackupPath(VaultDir);
                    if (!File.Exists(bp))
                    {
                        TryDeleteQuiet(e.RecipePath(VaultDir));
                        entries.RemoveAt(i);
                        dirty = true;
                        continue;
                    }
                    try
                    {
                        long len = new FileInfo(bp).Length;
                        if (len != e.BackupBytes) { e.BackupBytes = len; dirty = true; }
                    }
                    catch { }
                }

                long total = entries.Sum(e => Math.Max(0, e.BackupBytes));
                int evicted = 0;
                if (total > maxBytes)
                {
                    var candidates = entries
                        .Where(e => string.IsNullOrEmpty(protectEntryId) || !string.Equals(e.Id, protectEntryId, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e => e.UpdatedUtcTicks)
                        .ThenBy(e => e.CreatedUtcTicks)
                        .ToList();

                    foreach (var c in candidates)
                    {
                        if (total <= maxBytes) break;
                        TryDeleteQuiet(c.BackupPath(VaultDir));
                        TryDeleteQuiet(c.RecipePath(VaultDir));
                        entries.Remove(c);
                        total -= Math.Max(0, c.BackupBytes);
                        evicted++;
                        dirty = true;
                    }
                }

                if (dirty) PersistIndexLocked();
                return evicted;
            }
        }

        public OriginalsVaultStats GetStats()
        {
            lock (gate)
            {
                EnsureLoadedLocked();
                long total = 0;
                int count = 0;
                foreach (var e in entries)
                {
                    string bp = e.BackupPath(VaultDir);
                    try
                    {
                        if (File.Exists(bp))
                        {
                            total += new FileInfo(bp).Length;
                            count++;
                        }
                    }
                    catch { }
                }
                return new OriginalsVaultStats { TotalBytes = total, VideoCount = count };
            }
        }

        public int ClearAll()
        {
            lock (gate)
            {
                EnsureLoadedLocked();
                int removed = entries.Count;
                foreach (var e in entries)
                {
                    TryDeleteQuiet(e.BackupPath(VaultDir));
                    TryDeleteQuiet(e.RecipePath(VaultDir));
                }
                entries.Clear();
                try
                {
                    if (Directory.Exists(VaultDir))
                    {
                        foreach (string file in Directory.GetFiles(VaultDir))
                        {
                            if (string.Equals(Path.GetFileName(file), IndexFileName, StringComparison.OrdinalIgnoreCase))
                                continue;
                            TryDeleteQuiet(file);
                        }
                    }
                }
                catch { }
                PersistIndexLocked();
                return removed;
            }
        }

        public List<OriginalsVaultEntry> SnapshotEntries()
        {
            lock (gate)
            {
                EnsureLoadedLocked();
                return entries.Select(CloneEntry).ToList();
            }
        }

        public async Task<RevertOriginalResult> RevertToOriginalAsync(
            OriginalsVaultEntry entry,
            string currentEditedPath,
            Action unloadCurrent,
            Func<string, bool> recycleEdited = null,
            Action<string> deleteFile = null,
            int maxRetries = 8,
            int retryDelayMs = 120)
        {
            var res = new RevertOriginalResult();
            if (entry == null || string.IsNullOrWhiteSpace(currentEditedPath))
            {
                res.Error = "No saved original found for this video.";
                return res;
            }

            string backupPath = entry.BackupPath(VaultDir);
            if (!File.Exists(backupPath))
            {
                RemoveEntry(entry.Id, deleteBackup: false);
                res.Error = "The saved original file is no longer in the vault.";
                return res;
            }

            string dir = Path.GetDirectoryName(currentEditedPath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(currentEditedPath);
            if (string.IsNullOrEmpty(stem)) stem = "video";
            string editedExt = Path.GetExtension(currentEditedPath) ?? "";
            string origExt = !string.IsNullOrEmpty(entry.OriginalExt) ? entry.OriginalExt : Path.GetExtension(backupPath);
            if (!string.IsNullOrEmpty(origExt) && !origExt.StartsWith(".")) origExt = "." + origExt;

            bool extChanged = !string.Equals(editedExt, origExt, StringComparison.OrdinalIgnoreCase);
            string restoredPath = currentEditedPath;
            if (extChanged)
            {
                string cand = Path.Combine(dir, stem + origExt);
                for (int i = 2; File.Exists(cand) && !string.Equals(NormalizePath(cand), NormalizePath(currentEditedPath), StringComparison.Ordinal); i++)
                    cand = Path.Combine(dir, stem + " (" + i + ")" + origExt);
                restoredPath = cand;
            }

            string token = Guid.NewGuid().ToString("N").Substring(0, 8);
            string holdPath = Path.Combine(dir, "." + stem + ".blend-revert-" + token + editedExt);
            for (int i = 2; File.Exists(holdPath); i++)
                holdPath = Path.Combine(dir, "." + stem + ".blend-revert-" + token + "-" + i + editedExt);

            try
            {
                if (unloadCurrent != null)
                {
                    unloadCurrent();
                    res.UnloadedCurrent = true;
                }

                int attempts = Math.Max(1, maxRetries);
                bool movedEdited = false;
                if (File.Exists(currentEditedPath))
                {
                    Exception holdErr = await TryWithRetries(() => File.Move(currentEditedPath, holdPath), attempts, retryDelayMs);
                    if (holdErr != null)
                    {
                        res.Error = "Couldn't replace the edited file (" + holdErr.Message + "). It may be open in another app.";
                        return res;
                    }
                    movedEdited = true;
                }

                Exception restoreErr = await TryWithRetries(() => MoveFileSafe(backupPath, restoredPath), attempts, retryDelayMs);
                if (restoreErr != null)
                {
                    if (movedEdited)
                        await TryWithRetries(() => File.Move(holdPath, currentEditedPath), attempts, retryDelayMs);
                    res.Error = "Couldn't restore the original video (" + restoreErr.Message + ").";
                    return res;
                }

                if (movedEdited)
                {
                    var recycle = recycleEdited ?? Native.SendToRecycleBin;
                    bool recycled = false;
                    for (int i = 0; i < attempts && !recycled; i++)
                    {
                        try { recycled = recycle(holdPath); } catch { }
                        if (!recycled && i + 1 < attempts && retryDelayMs > 0)
                            await Task.Delay(retryDelayMs);
                    }
                    if (!recycled)
                    {
                        var del = deleteFile ?? File.Delete;
                        await TryWithRetries(() => { if (File.Exists(holdPath)) del(holdPath); }, attempts, retryDelayMs);
                    }
                }

                RemoveEntry(entry.Id, deleteBackup: false);
                res.Ok = true;
                res.RestoredPath = restoredPath;
                return res;
            }
            catch (Exception ex)
            {
                res.Error = ex.Message;
                return res;
            }
        }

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

        // ---------------------------------------------------------------- index & recipe persistence
        void EnsureLoadedLocked()
        {
            if (loaded) return;
            loaded = true;
            entries.Clear();
            string path = IndexPath;
            try
            {
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                OriginalsVaultEntry cur = null;
                foreach (string raw in lines)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string line = raw.Trim();
                    if (line.StartsWith("#") || line.StartsWith(";")) continue;
                    if (line == "[entry]")
                    {
                        cur = new OriginalsVaultEntry();
                        entries.Add(cur);
                        continue;
                    }
                    if (cur == null) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1);
                    switch (k)
                    {
                        case "id": cur.Id = Unescape(v); break;
                        case "path": cur.EditedPath = Unescape(v); break;
                        case "ext": cur.OriginalExt = Unescape(v); break;
                        case "backup": cur.BackupFileName = Unescape(v); break;
                        case "recipe": cur.RecipeFileName = Unescape(v); break;
                        case "fp": cur.EditedFingerprint = Unescape(v); break;
                        case "bytes": long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cur.BackupBytes); break;
                        case "created": long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cur.CreatedUtcTicks); break;
                        case "updated": long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cur.UpdatedUtcTicks); break;
                    }
                }
                entries.RemoveAll(e => string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.BackupFileName));
            }
            catch
            {
                entries.Clear();
            }
        }

        void PersistIndexLocked()
        {
            try
            {
                Directory.CreateDirectory(VaultDir);
                var sb = new StringBuilder();
                sb.AppendLine("# Blend saved originals vault index");
                foreach (var e in entries)
                {
                    sb.AppendLine("[entry]");
                    sb.Append("id=").AppendLine(Escape(e.Id));
                    sb.Append("path=").AppendLine(Escape(e.EditedPath));
                    sb.Append("ext=").AppendLine(Escape(e.OriginalExt));
                    sb.Append("backup=").AppendLine(Escape(e.BackupFileName));
                    sb.Append("recipe=").AppendLine(Escape(e.RecipeFileName));
                    sb.Append("fp=").AppendLine(Escape(e.EditedFingerprint));
                    sb.Append("bytes=").AppendLine(e.BackupBytes.ToString(CultureInfo.InvariantCulture));
                    sb.Append("created=").AppendLine(e.CreatedUtcTicks.ToString(CultureInfo.InvariantCulture));
                    sb.Append("updated=").AppendLine(e.UpdatedUtcTicks.ToString(CultureInfo.InvariantCulture));
                }
                WriteAtomic(IndexPath, sb.ToString());
            }
            catch
            {
                // Swallow I/O errors without logging personal paths.
            }
        }

        static void SaveRecipeLocked(string recipePath, EditRecipe recipe)
        {
            if (string.IsNullOrEmpty(recipePath) || recipe == null) return;
            try
            {
                string dir = Path.GetDirectoryName(recipePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var sb = new StringBuilder();
                sb.AppendLine("# Blend edit recipe");
                sb.Append("dur=").AppendLine(Fmt(recipe.SourceDurationSec));
                sb.Append("sel=").AppendLine(recipe.SelectedSegment.ToString(CultureInfo.InvariantCulture));
                sb.Append("rot=").AppendLine(MediaProbe.NormalizeRotation(recipe.RotateDegrees).ToString(CultureInfo.InvariantCulture));
                if (recipe.Crop.HasValue)
                {
                    var c = recipe.Crop.Value;
                    sb.Append("crop=")
                      .Append(Fmt(c.X)).Append(',')
                      .Append(Fmt(c.Y)).Append(',')
                      .Append(Fmt(c.Width)).Append(',')
                      .AppendLine(Fmt(c.Height));
                }
                foreach (var seg in recipe.Segments)
                {
                    if (seg == null) continue;
                    sb.Append("seg=")
                      .Append(Fmt(seg.Start)).Append('|')
                      .Append(Fmt(seg.End)).Append('|')
                      .AppendLine(seg.Keep ? "1" : "0");
                }
                if (recipe.Audio != null)
                {
                    foreach (var l in recipe.Audio.Layers)
                    {
                        if (l == null) continue;
                        if (l.Kind == AudioLayerKind.Embedded)
                        {
                            sb.Append("emb=")
                              .Append(l.EmbeddedStreamIndex.ToString(CultureInfo.InvariantCulture)).Append('|')
                              .Append(l.Muted ? "1" : "0").Append('|')
                              .Append(l.Solo ? "1" : "0").Append('|')
                              .Append(Fmt(EditAudio.ClampGain(l.Gain))).Append('|')
                              .AppendLine(FormatEnvelope(l.Envelope));
                        }
                        else
                        {
                            sb.Append("ext=")
                              .Append(Escape(l.FilePath)).Append('|')
                              .Append(Fmt(l.StartOffsetSec)).Append('|')
                              .Append(Fmt(l.TrimStartSec)).Append('|')
                              .Append(Fmt(l.TrimEndSec)).Append('|')
                              .Append(Fmt(l.SourceDurationSec)).Append('|')
                              .Append(l.Muted ? "1" : "0").Append('|')
                              .Append(l.Solo ? "1" : "0").Append('|')
                              .Append(Fmt(EditAudio.ClampGain(l.Gain))).Append('|')
                              .AppendLine(FormatEnvelope(l.Envelope));
                        }
                    }

                    var secPairs = new List<string>();
                    for (int i = 0; i < recipe.Segments.Count; i++)
                    {
                        var seg = recipe.Segments[i];
                        if (seg == null) continue;
                        double g = recipe.Audio.GetSectionGain(seg.Id);
                        if (Math.Abs(g - EditAudio.DefaultGain) > 1e-4)
                            secPairs.Add(i.ToString(CultureInfo.InvariantCulture) + ":" + Fmt(g));
                    }
                    if (secPairs.Count > 0)
                        sb.Append("sec=").AppendLine(string.Join(",", secPairs));
                }
                WriteAtomic(recipePath, sb.ToString());
            }
            catch
            {
            }
        }

        static EditRecipe LoadRecipeLocked(string recipePath)
        {
            if (string.IsNullOrEmpty(recipePath) || !File.Exists(recipePath)) return null;
            try
            {
                var r = new EditRecipe();
                r.Audio.Layers.Clear();
                string[] lines = File.ReadAllLines(recipePath, Encoding.UTF8);
                var pendingSectionGains = new List<KeyValuePair<int, double>>();

                foreach (string raw in lines)
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    string line = raw.Trim();
                    if (line.StartsWith("#") || line.StartsWith(";")) continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim();
                    string v = line.Substring(eq + 1);
                    switch (k)
                    {
                        case "dur": r.SourceDurationSec = ParseDbl(v, 0); break;
                        case "sel": int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out r.SelectedSegment); break;
                        case "rot": if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rot)) r.RotateDegrees = MediaProbe.NormalizeRotation(rot); break;
                        case "crop":
                            var cp = v.Split(',');
                            if (cp.Length == 4)
                            {
                                double cx = ParseDbl(cp[0], -1), cy = ParseDbl(cp[1], -1), cw = ParseDbl(cp[2], -1), ch = ParseDbl(cp[3], -1);
                                if (cx >= 0 && cy >= 0 && cw > 0 && ch > 0)
                                    r.Crop = EditCrop.Clamp01(new RectangleF((float)cx, (float)cy, (float)cw, (float)ch));
                            }
                            break;
                        case "seg":
                            var sp = v.Split('|');
                            if (sp.Length >= 3)
                            {
                                double st = ParseDbl(sp[0], 0), en = ParseDbl(sp[1], 0);
                                if (en > st)
                                    r.Segments.Add(new EditSegment { Start = Math.Max(0, st), End = en, Keep = sp[2] != "0" });
                            }
                            break;
                        case "emb":
                            var ep = v.Split('|');
                            if (ep.Length >= 4 && int.TryParse(ep[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int sIdx))
                            {
                                var emb = new AudioLayer
                                {
                                    Id = "emb:" + Math.Max(0, sIdx),
                                    Kind = AudioLayerKind.Embedded,
                                    EmbeddedStreamIndex = Math.Max(0, sIdx),
                                    DisplayName = "Audio " + (Math.Max(0, sIdx) + 1),
                                    Muted = ep[1] == "1",
                                    Solo = ep[2] == "1",
                                    Gain = EditAudio.ClampGain(ParseDbl(ep[3], EditAudio.DefaultGain)),
                                };
                                if (ep.Length >= 5) ParseEnvelope(ep[4], emb.Envelope);
                                r.Audio.Layers.Add(emb);
                            }
                            break;
                        case "ext":
                            var xp = v.Split('|');
                            if (xp.Length >= 8)
                            {
                                string fp = Unescape(xp[0]);
                                if (!string.IsNullOrWhiteSpace(fp))
                                {
                                    var ext = r.Audio.AddExternalLayer(fp, ParseDbl(xp[1], 0), ParseDbl(xp[2], 0), ParseDbl(xp[3], 0), ParseDbl(xp[4], 0));
                                    if (ext != null)
                                    {
                                        ext.Muted = xp[5] == "1";
                                        ext.Solo = xp[6] == "1";
                                        ext.Gain = EditAudio.ClampGain(ParseDbl(xp[7], EditAudio.DefaultGain));
                                        if (xp.Length >= 9) ParseEnvelope(xp[8], ext.Envelope);
                                    }
                                }
                            }
                            break;
                        case "sec":
                            foreach (string tok in v.Split(','))
                            {
                                int col = tok.IndexOf(':');
                                if (col <= 0) continue;
                                if (int.TryParse(tok.Substring(0, col), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx))
                                    pendingSectionGains.Add(new KeyValuePair<int, double>(idx, EditAudio.ClampGain(ParseDbl(tok.Substring(col + 1), EditAudio.DefaultGain))));
                            }
                            break;
                    }
                }

                foreach (var kv in pendingSectionGains)
                {
                    if (kv.Key >= 0 && kv.Key < r.Segments.Count)
                        r.Audio.SetSectionGain(r.Segments[kv.Key].Id, kv.Value);
                }
                return r;
            }
            catch
            {
                return null;
            }
        }

        static void WriteAtomic(string path, string content)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            if (File.Exists(path))
            {
                try { File.Replace(tmp, path, null); }
                catch
                {
                    File.Delete(path);
                    File.Move(tmp, path);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
        }

        static OriginalsVaultEntry CloneEntry(OriginalsVaultEntry e) => new OriginalsVaultEntry
        {
            Id = e.Id,
            EditedPath = e.EditedPath,
            OriginalExt = e.OriginalExt,
            BackupFileName = e.BackupFileName,
            RecipeFileName = e.RecipeFileName,
            EditedFingerprint = e.EditedFingerprint,
            BackupBytes = e.BackupBytes,
            CreatedUtcTicks = e.CreatedUtcTicks,
            UpdatedUtcTicks = e.UpdatedUtcTicks,
        };

        static string FormatEnvelope(List<AudioEnvelopePoint> pts)
        {
            if (pts == null || pts.Count == 0) return "";
            return string.Join(",", pts.Select(p => Fmt(p.TimeSec) + ":" + Fmt(p.Gain)));
        }

        static void ParseEnvelope(string raw, List<AudioEnvelopePoint> dest)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            foreach (string tok in raw.Split(','))
            {
                int col = tok.IndexOf(':');
                if (col <= 0) continue;
                double t = ParseDbl(tok.Substring(0, col), -1);
                double g = ParseDbl(tok.Substring(col + 1), EditAudio.DefaultGain);
                if (t >= 0) dest.Add(new AudioEnvelopePoint { TimeSec = t, Gain = EditAudio.ClampGain(g) });
            }
        }

        static double ParseDbl(string s, double fallback) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) && !double.IsInfinity(v) ? v : fallback;

        static string Fmt(double v) => Math.Abs(v) < 1e-6 ? "0" : v.ToString("0.####", CultureInfo.InvariantCulture);

        static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("|", "\\p").Replace("\r", "").Replace("\n", "");
        }

        static string Unescape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char next = s[++i];
                    sb.Append(next == 'p' ? '|' : next);
                }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        static void TryDeleteQuiet(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); }
            catch { }
        }
    }
}
