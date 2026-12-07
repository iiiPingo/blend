using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    static partial class Test
    {
        static void BlendOriginalsVault_()
        {
            // 1. Settings defaults, clamping & round-trip
            var def = new Settings();
            Ok(!def.KeepOriginalOnSave, "KeepOriginalOnSave defaults to false");
            Eq(10, def.OriginalsVaultMaxGb, "OriginalsVaultMaxGb defaults to 10");

            string sf = Path.Combine(sandbox, "originals-settings.ini");
            var s1 = new Settings { KeepOriginalOnSave = true, OriginalsVaultMaxGb = 25 };
            s1.Save(sf);
            var s2 = Settings.Load(sf);
            Ok(s2.KeepOriginalOnSave, "KeepOriginalOnSave round-trips true");
            Eq(25, s2.OriginalsVaultMaxGb, "OriginalsVaultMaxGb round-trips 25");

            s2.KeepOriginalOnSave = false;
            s2.OriginalsVaultMaxGb = 0; // Unlimited
            s2.Save(sf);
            var s3 = Settings.Load(sf);
            Ok(!s3.KeepOriginalOnSave, "KeepOriginalOnSave round-trips false");
            Eq(0, s3.OriginalsVaultMaxGb, "OriginalsVaultMaxGb round-trips 0 (Unlimited)");

            File.WriteAllText(sf, "keeporiginalonsave=1\noriginalsvaultmaxgb=999\n");
            var s4 = Settings.Load(sf);
            Ok(s4.KeepOriginalOnSave, "keeporiginalonsave=1 parses true");
            Eq(10, s4.OriginalsVaultMaxGb, "invalid OriginalsVaultMaxGb clamps back to 10");

            // 2. Fast fingerprint stability & rename/move fallback matching
            string workDir = Path.Combine(sandbox, "orig-work");
            string vaultDir = Path.Combine(sandbox, "orig-vault");
            Directory.CreateDirectory(workDir);
            var vault = new OriginalsVault(vaultDir);

            byte[] origBytes = MakePatternBytes(200 * 1024, 0x11);
            byte[] edit1Bytes = MakePatternBytes(180 * 1024, 0x42);
            byte[] edit2Bytes = MakePatternBytes(160 * 1024, 0x77);
            string vidPath = Path.Combine(workDir, "clip.mp4");
            File.WriteAllBytes(vidPath, origBytes);

            string fpA = OriginalsVault.ComputeFingerprint(vidPath);
            string fpB = OriginalsVault.ComputeFingerprint(vidPath);
            Ok(!string.IsNullOrEmpty(fpA) && fpA == fpB, "fast fingerprint is deterministic");

            // 3. Full Save-with-vault -> recipe persistence -> rename fallback -> Revert round-trip
            var tl = new EditTimeline();
            tl.Reset(60);
            tl.SplitAt(20);
            tl.SplitAt(40);
            tl.ToggleKeep(1); // cut middle section
            tl.Move(2, 0);    // reorder last section first
            tl.Audio.ResetDefault(true);
            tl.Audio.SetGain("emb:0", 1.35);
            tl.Audio.AddOrUpdateEnvelopePoint("emb:0", 5.0, 0.5);
            tl.Audio.SetSectionGain(tl.Segments[0].Id, 0.75);
            string extAudioPath = Path.Combine(workDir, "bgm.mp3");
            File.WriteAllBytes(extAudioPath, new byte[] { 1, 2, 3, 4 });
            var extLayer = tl.Audio.AddExternalLayer(extAudioPath, startOffsetSec: 2.5, trimStartSec: 1.0, trimEndSec: 12.0, sourceDurationSec: 30.0);
            extLayer.Gain = 0.8;
            var recipe1 = EditRecipe.Capture(tl, new RectangleF(0.1f, 0.15f, 0.8f, 0.7f), 90);

            var req1 = new ExportRequest
            {
                SourcePath = vidPath,
                Mode = ExportMode.LosslessCopy,
                Segments = tl.Kept,
                SourceDuration = 60,
            };

            bool unloaded = false;
            var recycledPaths = new List<string>();
            var saveRes1 = SafeReplace.ExecuteAsync(
                req1,
                (r, ct) =>
                {
                    File.WriteAllBytes(r.OutputPath, edit1Bytes);
                    return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath, OutputBytes = edit1Bytes.Length });
                },
                (p, ct) => Task.FromResult(new MediaInfo { Path = p, Duration = req1.OutputDuration }),
                () => unloaded = true,
                p => { recycledPaths.Add(p); if (File.Exists(p)) File.Delete(p); return true; },
                File.Move,
                null,
                null,
                CancellationToken.None,
                maxRetries: 2,
                retryDelayMs: 1,
                keepOriginalInVault: true,
                originalsVault: vault,
                originalsMaxGb: 10,
                editRecipe: recipe1).GetAwaiter().GetResult();

            Ok(saveRes1.Ok && saveRes1.OriginalKept && !string.IsNullOrEmpty(saveRes1.VaultEntryId), "first save keeps original in vault");
            Ok(unloaded, "save unloaded player before moving files");
            Ok(File.ReadAllBytes(vidPath).SequenceEqual(edit1Bytes), "edited bytes written to target path");
            Eq(0, recycledPaths.Count, "first save moves original to vault instead of recycling it");

            // Match by path + fingerprint, and also after renaming/moving the edited file
            var found1 = vault.FindForVideo(vidPath);
            Ok(found1 != null && found1.Id == saveRes1.VaultEntryId, "vault matches edited file by path + fingerprint");
            string backupFile = found1.BackupPath(vaultDir);
            Ok(File.Exists(backupFile) && File.ReadAllBytes(backupFile).SequenceEqual(origBytes), "vault backup holds exact uncut original bytes");

            // Verify edit recipe round-trip
            var loadedRecipe = vault.LoadRecipe(found1);
            Ok(loadedRecipe != null && loadedRecipe.Segments.Count == 3, "recipe restores all 3 segments");
            Eq(90, loadedRecipe.RotateDegrees, "recipe restores rotation");
            Ok(loadedRecipe.Crop.HasValue && Math.Abs(loadedRecipe.Crop.Value.X - 0.1f) < 0.001f && Math.Abs(loadedRecipe.Crop.Value.Width - 0.8f) < 0.001f, "recipe restores crop rectangle");
            var restoredTl = new EditTimeline();
            restoredTl.Reset(60);
            loadedRecipe.ApplyTo(restoredTl, out var rCrop, out int rRot, File.Exists);
            Eq(3, restoredTl.Segments.Count, "applied recipe restores 3 timeline segments");
            Ok(Math.Abs(restoredTl.Segments[0].Start - 40) < 0.01 && !restoredTl.Segments[2].Keep, "applied recipe preserves segment order and cut flag");
            Ok(Math.Abs(restoredTl.Audio.Layers[0].Gain - 1.35) < 0.01, "applied recipe restores embedded audio gain");
            Ok(restoredTl.Audio.Layers[0].Envelope.Count == 1 && Math.Abs(restoredTl.Audio.Layers[0].Envelope[0].Gain - 0.5) < 0.01, "applied recipe restores audio envelope");
            Ok(restoredTl.Audio.Layers.Any(l => l.Kind == AudioLayerKind.External && string.Equals(l.FilePath, extAudioPath, StringComparison.OrdinalIgnoreCase)), "applied recipe restores external audio layer");
            Ok(Math.Abs(restoredTl.Audio.GetSectionGain(restoredTl.Segments[0].Id) - 0.75) < 0.01, "applied recipe restores per-section volume");

            // Rename/move fallback
            string movedDir = Path.Combine(sandbox, "moved-dir");
            Directory.CreateDirectory(movedDir);
            string renamedPath = Path.Combine(movedDir, "renamed-clip.mp4");
            File.Move(vidPath, renamedPath);
            var foundRenamed = vault.FindForVideo(renamedPath);
            Ok(foundRenamed != null && foundRenamed.Id == saveRes1.VaultEntryId, "fingerprint fallback matches after rename/move");

            // 4. Repeat-edit safety: saving twice keeps the first uncut original untouched
            var tl2 = new EditTimeline();
            tl2.Reset(60);
            tl2.SetIn(5);
            tl2.SetOut(25);
            var recipe2 = EditRecipe.Capture(tl2, null, 180);
            var req2 = new ExportRequest
            {
                SourcePath = renamedPath,
                Mode = ExportMode.LosslessCopy,
                Segments = tl2.Kept,
                SourceDuration = 60,
            };
            var saveRes2 = SafeReplace.ExecuteAsync(
                req2,
                (r, ct) =>
                {
                    File.WriteAllBytes(r.OutputPath, edit2Bytes);
                    return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath, OutputBytes = edit2Bytes.Length });
                },
                (p, ct) => Task.FromResult(new MediaInfo { Path = p, Duration = req2.OutputDuration }),
                () => { },
                p => { recycledPaths.Add(p); if (File.Exists(p)) File.Delete(p); return true; },
                File.Move,
                null,
                null,
                CancellationToken.None,
                maxRetries: 2,
                retryDelayMs: 1,
                keepOriginalInVault: true,
                originalsVault: vault,
                originalsMaxGb: 10,
                editRecipe: recipe2).GetAwaiter().GetResult();

            Ok(saveRes2.Ok && saveRes2.OriginalKept && saveRes2.VaultEntryId == saveRes1.VaultEntryId, "repeat save reuses existing vault entry without stacking");
            Eq(1, vault.SnapshotEntries().Count, "vault still has exactly 1 entry after repeat edit");
            Ok(File.ReadAllBytes(backupFile).SequenceEqual(origBytes), "first uncut original bytes remain completely untouched after repeat edit");
            var loadedRecipe2 = vault.LoadRecipe(vault.FindForVideo(renamedPath));
            Ok(loadedRecipe2 != null && loadedRecipe2.RotateDegrees == 180, "repeat save updates recipe to latest edit");

            // 5. Revert-to-original round-trip
            bool revertUnloaded = false;
            int prevRecycled = recycledPaths.Count;
            var entryToRevert = vault.FindForVideo(renamedPath);
            var revRes = vault.RevertToOriginalAsync(
                entryToRevert,
                renamedPath,
                () => revertUnloaded = true,
                p => { recycledPaths.Add(p); if (File.Exists(p)) File.Delete(p); return true; },
                maxRetries: 2,
                retryDelayMs: 1).GetAwaiter().GetResult();

            Ok(revRes.Ok && revertUnloaded, "revert succeeds after unloading");
            Ok(File.Exists(revRes.RestoredPath) && File.ReadAllBytes(revRes.RestoredPath).SequenceEqual(origBytes), "revert restores exact original bytes");
            Ok(recycledPaths.Count == prevRecycled + 1, "revert sends edited video to Recycle Bin");
            Eq(0, vault.SnapshotEntries().Count, "revert cleans up vault entry");
            Ok(!File.Exists(backupFile), "revert removes backup from vault");

            // 6. Size cap eviction (oldest first; newest/protected never evicted) & ClearAll
            string capDir = Path.Combine(sandbox, "orig-cap");
            var capVault = new OriginalsVault(capDir);
            string AddDummy(string name, int sizeBytes, long ageSecondsAgo)
            {
                string bp = capVault.ReserveBackupPath(".mp4", out string id, out string bn);
                File.WriteAllBytes(bp, MakePatternBytes(sizeBytes, (byte)name[0]));
                string ed = Path.Combine(workDir, name + ".mp4");
                File.WriteAllBytes(ed, MakePatternBytes(1024, (byte)(name[0] + 1)));
                var entry = capVault.RegisterNew(id, bn, ".mp4", ed, OriginalsVault.ComputeFingerprint(ed), new EditRecipe { RotateDegrees = 0 });
                return entry.Id;
            }

            string idOld = AddDummy("a_old", 40 * 1024, 300);
            Thread.Sleep(15);
            string idMid = AddDummy("b_mid", 40 * 1024, 150);
            Thread.Sleep(15);
            string idNew = AddDummy("c_new", 60 * 1024, 0);

            // Cap at 50 KB while protecting idNew (which itself is 60 KB): idOld and idMid evicted, idNew preserved!
            int evicted = capVault.EnforceCapBytes(50 * 1024, protectEntryId: idNew);
            Eq(2, evicted, "size cap evicts 2 oldest entries");
            Ok(capVault.FindById(idOld) == null && capVault.FindById(idMid) == null, "oldest entries removed from vault");
            Ok(capVault.FindById(idNew) != null, "newest/protected entry is never evicted");

            var statsBefore = capVault.GetStats();
            Eq(1, statsBefore.VideoCount, "stats report 1 remaining video");
            Ok(statsBefore.DisplayText().Contains("1 video"), "stats display text formatted cleanly");

            int cleared = capVault.ClearAll();
            Eq(1, cleared, "ClearAll removes remaining entry");
            Eq(0, capVault.GetStats().VideoCount, "vault empty after ClearAll");
            Eq("No saved originals", capVault.GetStats().DisplayText(), "empty vault text says No saved originals");

            // 7. Corrupt/missing vault index safety
            string corruptDir = Path.Combine(sandbox, "orig-corrupt");
            Directory.CreateDirectory(corruptDir);
            File.WriteAllText(Path.Combine(corruptDir, "index.ini"), "garbage\0\0\n[entry]\nid=\n===\nnot valid");
            var corruptVault = new OriginalsVault(corruptDir);
            Eq(0, corruptVault.GetStats().VideoCount, "corrupt index.ini never crashes and yields 0 entries");
            Ok(corruptVault.FindForVideo(vidPath) == null, "corrupt index lookup returns null safely");

            var missingVault = new OriginalsVault(Path.Combine(sandbox, "does-not-exist-vault"));
            Eq(0, missingVault.GetStats().VideoCount, "missing vault dir never crashes");

            // 8. BottomBar Original pill visibility
            using (var bar = new BottomBar(1f) { Width = 1100, HasFile = true, Duration = 120, EditMode = true })
            {
                Ok(!bar.Shows("original"), "Original pill hidden when no saved original");
                bar.HasSavedOriginal = true;
                Ok(bar.Shows("original"), "Original pill shown when video has a saved original");
                Ok(!Overlaps(bar.Hits), "Original pill does not overlap any editor bar control");
            }
        }

        static byte[] MakePatternBytes(int length, byte seed)
        {
            var data = new byte[length];
            for (int i = 0; i < length; i++)
                data[i] = (byte)((seed + i * 31) & 0xFF);
            return data;
        }
    }
}
