using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        static void BlendStage2_()
        {
            RecentMediaStore_();
            EmptyViewRecentCards_();
        }

        static void RecentMediaStore_()
        {
            string dir = Path.Combine(sandbox, "recent-stage2");
            Directory.CreateDirectory(dir);
            string ini = Path.Combine(dir, "recent.ini");
            string thumbs = Path.Combine(dir, "thumbs");
            long fakeNow = 1700000000;

            var store = new RecentMediaStore(ini, thumbs) { UtcNow = () => ++fakeNow };

            // Add, dedupe (case-insensitive / normalized path), and cap at 12
            for (int i = 1; i <= 15; i++)
            {
                string p = Path.Combine(dir, $"Episode {i:00}.mkv");
                store.AddOrUpdate(p, $"Show - Ep {i:00}", i * 60, 1440);
            }
            Eq(RecentMediaStore.MaxEntries, store.Count, "recent list caps at 12 entries");
            Ok(store.Items[0].Path.EndsWith("Episode 15.mkv", StringComparison.OrdinalIgnoreCase), "newest entry is first");
            Ok(store.Items[store.Count - 1].Path.EndsWith("Episode 04.mkv", StringComparison.OrdinalIgnoreCase), "oldest entries dropped past 12");

            // Re-adding an older entry with different casing moves it to the top without duplicating
            string ep05Upper = Path.Combine(dir, "EPISODE 05.MKV");
            store.AddOrUpdate(ep05Upper, "Show - Ep 05 Updated", 321.5, 1440);
            Eq(RecentMediaStore.MaxEntries, store.Count, "dedupe keeps count at 12");
            Ok(store.Items[0].Title == "Show - Ep 05 Updated" && Math.Abs(store.Items[0].Position - 321.5) < 0.01, "re-added item moves to top with updated progress");

            // Round-trip reload from disk
            var reloaded = new RecentMediaStore(ini, thumbs);
            reloaded.Load();
            Eq(RecentMediaStore.MaxEntries, reloaded.Count, "reloaded recent list preserves all 12 entries");
            Eq("Show - Ep 05 Updated", reloaded.Items[0].Title, "reloaded title matches");
            Ok(Math.Abs(reloaded.Items[0].Position - 321.5) < 0.01 && Math.Abs(reloaded.Items[0].Duration - 1440) < 0.01, "reloaded pos & duration match");

            // Stream URLs are ignored
            reloaded.AddOrUpdate("http://127.0.0.1:8090/stream/abc", "Stream", 10, 100);
            reloaded.AddOrUpdate("stream:deadbeef:1", "StreamKey", 10, 100);
            Eq(RecentMediaStore.MaxEntries, reloaded.Count, "streams are not added to local recent list");

            // Missing-file skip on Spacebar resume target selection
            string realFile = Path.Combine(dir, "Episode 12.mkv");
            File.WriteAllText(realFile, "fake video");
            var target = reloaded.PickResumeTarget(File.Exists);
            Ok(target != null && string.Equals(target.Path, realFile, StringComparison.OrdinalIgnoreCase), "PickResumeTarget skips missing files and picks newest existing");

            File.Delete(realFile);
            Ok(reloaded.PickResumeTarget(File.Exists) == null, "PickResumeTarget returns null when no recent files exist");

            // Thumbnail cache save + orphan pruning on remove and clear
            string ep15 = Path.Combine(dir, "Episode 15.mkv");
            string ep14 = Path.Combine(dir, "Episode 14.mkv");
            using (var bmp = new Bitmap(640, 360))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(Color.CornflowerBlue);
                Ok(reloaded.SaveThumbFromBitmap(ep15, bmp), "saves 16:9 jpeg thumbnail");
                Ok(reloaded.SaveThumbFromBitmap(ep14, bmp), "saves second thumbnail");
            }
            string orphanThumb = Path.Combine(thumbs, "00000000000000000000000000000000.jpg");
            File.WriteAllBytes(orphanThumb, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            Ok(File.Exists(reloaded.ThumbPathFor(ep15)) && File.Exists(orphanThumb), "active and orphan thumbs exist before prune");

            int pruned = reloaded.PruneOrphanedThumbs();
            Ok(pruned >= 1 && !File.Exists(orphanThumb) && File.Exists(reloaded.ThumbPathFor(ep15)), "prune deletes orphan but keeps active thumb");

            Ok(reloaded.Remove(ep15), "remove deletes matching entry");
            Ok(!File.Exists(reloaded.ThumbPathFor(ep15)) && File.Exists(reloaded.ThumbPathFor(ep14)), "removing entry prunes its thumbnail");

            reloaded.Clear();
            Eq(0, reloaded.Count, "clear empties recent list");
            Ok(!File.Exists(reloaded.ThumbPathFor(ep14)), "clear prunes all remaining thumbnails");

            // Corrupt file safety
            string corruptIni = Path.Combine(dir, "corrupt.ini");
            File.WriteAllText(corruptIni, "not|valid\n\n#comment\nabc|def|ghi|jkl|mno\n1700000001|NaN|-5|Title With \\p Pipe|" + Path.Combine(dir, "Good.mkv") + "\n");
            var safe = new RecentMediaStore(corruptIni, thumbs);
            safe.Load();
            Eq(1, safe.Count, "corrupt lines skipped without crashing, valid line parsed");
            Eq("Title With | Pipe", safe.Items[0].Title, "escaped pipe in title unescapes cleanly");
        }

        static void EmptyViewRecentCards_()
        {
            var items = new List<RecentMediaEntry>();
            for (int i = 0; i < 6; i++)
            {
                items.Add(new RecentMediaEntry
                {
                    Path = $@"C:\Videos\Anime_{i + 1:00}.mkv",
                    Title = i == 0 ? "مسلسل أنمي - الحلقة 01" : $"Anime Episode {i + 1:00}",
                    Position = 420 + i * 60,
                    Duration = 1440,
                    LastPlayedUtc = 1700000000 - i * 100,
                });
            }

            foreach (float scale in new[] { 1.0f, 1.5f })
            {
                int w = (int)Math.Round(1060 * scale);
                int h = (int)Math.Round(660 * scale);
                using (var ev = new EmptyView(scale) { Size = new Size(w, h), ShowStream = true })
                {
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides strip when empty at {scale}x");

                    ev.SetRecentItems(items);
                    Ok(ev.ShowsRecentStrip, $"EmptyView shows recent strip at {scale}x");
                    Ok(ev.VisibleRecentCardCount >= 4 && ev.VisibleRecentCardCount <= 5, $"EmptyView shows 4-5 cards at {scale}x (got {ev.VisibleRecentCardCount})");

                    var c0 = ev.RecentCardRectForTest(0);
                    var rm0 = ev.RecentRemoveRectForTest(0);
                    var clr = ev.RecentClearRectForTest;
                    Ok(!c0.IsEmpty && !rm0.IsEmpty && !clr.IsEmpty, $"card, remove, and clear rects non-empty at {scale}x");
                    Ok(c0.Contains(rm0), $"remove button sits inside card 0 at {scale}x");
                    Eq(0, ev.HitTestRecentCard(new Point(c0.X + c0.Width / 2, c0.Y + c0.Height / 2)), $"card 0 hit-test matches at {scale}x");
                    Eq(0, ev.HitTestRecentRemove(new Point(rm0.X + rm0.Width / 2, rm0.Y + rm0.Height / 2)), $"remove 0 hit-test matches at {scale}x");

                    // Cards do not overlap Browse button or each other
                    Ok(c0.Top > ev.BrowseRect.Bottom, $"recent cards sit below Browse button at {scale}x");
                    for (int i = 1; i < ev.VisibleRecentCardCount; i++)
                        Ok(!ev.RecentCardRectForTest(i - 1).IntersectsWith(ev.RecentCardRectForTest(i)), $"recent cards {i - 1} and {i} do not overlap at {scale}x");

                    // Small window hides strip gracefully
                    ev.Size = new Size((int)Math.Round(420 * scale), (int)Math.Round(300 * scale));
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides recent strip gracefully on small window at {scale}x");

                    // Clearing hides strip completely
                    ev.Size = new Size(w, h);
                    ev.SetRecentItems(null);
                    Ok(!ev.ShowsRecentStrip, $"EmptyView hides recent strip after clear at {scale}x");
                }
            }
        }
    }
}
