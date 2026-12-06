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
        static void BlendRecent_()
        {
            TextUndoHistory_();
            ArabicScriptAndFont_();
            EpisodeRenamerLocks_();
            AutoPlayEofLogic_();
            ShortcutRegistry_();
        }

        static void TextUndoHistory_()
        {
            var h = new TextUndoHistory("");
            long t = 1000;
            // 5+ distinct word/pause edits
            h.RecordChange("a", 1, 0, t); t += 50;
            h.RecordChange("ab", 2, 0, t); t += 600;       // pause > 500ms -> new snapshot
            h.RecordChange("ab ", 3, 0, t); t += 50;       // space boundary -> new snapshot
            h.RecordChange("ab c", 4, 0, t); t += 50;      // word after space -> new snapshot
            h.RecordChange("ab cd", 5, 0, t); t += 600;    // pause -> new snapshot
            h.RecordChange("ab cd!", 6, 0, t); t += 600;   // pause -> new snapshot
            h.RecordChange("ab cd! ef", 9, 0, t, forceNewStep: true); // paste/bulk

            Ok(h.UndoCount >= 5, "multi-step undo tracks 5+ distinct edits");

            // Snapshot immediately before Ctrl+Backspace word delete
            var del = TextInputs.DeletePrevWord(h.Current.Text, h.Current.Caret, 0);
            Eq("ab cd! ", del.Text, "Ctrl+Backspace deletes previous word");
            h.RecordChange(del.Text, del.Caret, 0, t + 10, forceNewStep: true);
            Eq("ab cd! ", h.Current.Text, "history records post-Ctrl+Backspace state");

            Ok(h.TryUndo(out var u1) && u1.Text == "ab cd! ef" && u1.Caret == 9, "first Ctrl+Z restores state before Ctrl+Backspace");
            Ok(h.TryUndo(out var u2) && u2.Text == "ab cd!", "second Ctrl+Z steps back another edit");
            Ok(h.TryUndo(out var u3) && u3.Text == "ab cd", "third Ctrl+Z steps back further");
            Ok(h.TryRedo(out var r1) && r1.Text == "ab cd!", "Ctrl+Y redoes one step");
            Ok(h.TryRedo(out var r2) && r2.Text == "ab cd! ef", "second Ctrl+Y redoes to pre-delete");
            Ok(h.TryRedo(out var r3) && r3.Text == "ab cd! ", "third Ctrl+Y redoes Ctrl+Backspace");
            Ok(!h.TryRedo(out _), "redo stops at newest state");

            // Cap at 80 states
            var cap = new TextUndoHistory("");
            for (int i = 1; i <= 100; i++)
                cap.RecordChange("s" + i, 2, 0, i * 1000L, forceNewStep: true);
            Eq(TextUndoHistory.MaxStates, cap.UndoCount, "undo history caps at 80 states");
        }

        static void ArabicScriptAndFont_()
        {
            Ok(Bidi.IsArabic('\u0639'), "recognizes Arabic letter");
            Ok(!Bidi.IsArabic('A'), "Latin letter is not Arabic");
            Ok(Bidi.HasArabic("Episode 01 \u0645\u0631\u062D\u0628\u0627"), "detects Arabic in mixed text");
            Ok(!Bidi.HasArabic("Frieren - 01.mkv"), "plain Latin text has no Arabic");
            Ok(Bidi.RtlParagraph("\u0645\u0631\u062D\u0628\u0627 Episode 1"), "Arabic-leading text is RTL paragraph");
            Ok(!Bidi.RtlParagraph("Episode 1 \u0645\u0631\u062D\u0628\u0627"), "Latin-leading text is LTR paragraph");

            var runs = Bidi.Runs("Blend \u0645\u0631\u062D\u0628\u0627 01", out bool rtl);
            Ok(!rtl, "mixed Latin-first string is LTR");
            Ok(runs.Any(r => r.Arabic && r.Rtl) && runs.Any(r => !r.Arabic && !r.Rtl), "splits mixed string into Arabic RTL and Latin LTR runs");

            var arFont = Theme.UiArabic(10f, 1f);
            Ok(arFont != null && arFont.Unit == GraphicsUnit.Pixel, "Arabic UI font is created in pixels");
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                Ok(AppFonts.ArabicMedium != null && AppFonts.ArabicBold != null, "embedded Noto Sans Arabic loads in both weights");
        }

        static void EpisodeRenamerLocks_()
        {
            var prevMove = EpisodeRename.FileMoveOverride;
            var prevSleep = EpisodeRename.SleepOverride;
            var prevOwner = EpisodeRename.LockOwnerResolver;
            try
            {
                var sleeps = new List<int>();
                EpisodeRename.SleepOverride = ms => sleeps.Add(ms);

                // Transient sharing violation (HResult 0x80070020) succeeds on 3rd try
                int attempts = 0;
                EpisodeRename.FileMoveOverride = (o, n) =>
                {
                    attempts++;
                    if (attempts < 3) throw new IOException("sharing", unchecked((int)0x80070020));
                };
                EpisodeRename.MoveWithRetry(@"C:\tmp\a.mkv", @"C:\tmp\b.mkv");
                Eq(3, attempts, "MoveWithRetry retries transient sharing violations until success");
                Eq(2, sleeps.Count, "MoveWithRetry backs off between sharing violation retries");

                // Currently playing file gets clear Blend label
                var lockEx = new IOException("in use", unchecked((int)0x80070020));
                EpisodeRename.LockOwnerResolver = _ => "qBittorrent";
                Eq("Currently playing in Blend: left as is",
                    EpisodeRename.Why(lockEx, @"C:\show\ep01.mkv", @"C:\show\ep01.mkv"),
                    "currently playing file shows Blend-specific status");

                // External process lock shows real process name from Restart Manager resolver
                Eq("In use by qBittorrent: left as is",
                    EpisodeRename.Why(lockEx, @"C:\show\ep02.mkv", @"C:\show\ep01.mkv"),
                    "external lock shows locking process name");

                // Fallback when resolver returns null
                EpisodeRename.LockOwnerResolver = _ => null;
                Eq("In use by another program: left as is",
                    EpisodeRename.Why(lockEx, @"C:\show\ep02.mkv", null),
                    "falls back cleanly when lock owner is unknown");
            }
            finally
            {
                EpisodeRename.FileMoveOverride = prevMove;
                EpisodeRename.SleepOverride = prevSleep;
                EpisodeRename.LockOwnerResolver = prevOwner;
            }

            // ThumbCache.CancelFolder cancels active extraction touching that folder
            string dir = Path.Combine(sandbox, "thumbcancel");
            Directory.CreateDirectory(dir);
            string vid = Path.Combine(dir, "ep01.mkv");
            File.WriteAllBytes(vid, new byte[] { 1, 2, 3, 4 });
            using (var tc = new ThumbCache(() => null, null))
            {
                bool cancelled = false;
                var started = new ManualResetEventSlim(false);
                tc.ExtractOverride = async (p, sec, ct) =>
                {
                    started.Set();
                    try { await Task.Delay(5000, ct); }
                    catch (OperationCanceledException) { cancelled = true; }
                    return null;
                };
                var task = tc.EnsureAsync(vid, 120, CancellationToken.None);
                Ok(started.Wait(2000), "thumbnail extraction starts");
                tc.CancelFolder(dir, 1500);
                task.Wait(2000);
                Ok(cancelled, "ThumbCache.CancelFolder cancels active extraction for that folder");
            }
        }

        static void AutoPlayEofLogic_()
        {
            // Pure keep-open=yes EOF detection helper
            Ok(MpvPlayer.ShouldFireEof(false, true, true, false), "fires EOF on eof-reached false->true with file loaded");
            Ok(!MpvPlayer.ShouldFireEof(true, true, true, false), "does not re-fire when already at EOF");
            Ok(!MpvPlayer.ShouldFireEof(false, true, false, false), "does not fire when no file is loaded");
            Ok(!MpvPlayer.ShouldFireEof(false, true, true, true), "does not double-fire when already signalled");
            Ok(!MpvPlayer.ShouldFireEof(true, false, true, false), "does not fire when leaving EOF");
        }

        static void BlendRecentWindow_()
        {
            // 1. AutoPlay=true + Repeat=Off advances to next local video at EOF
            var st1 = new Settings { AutoPlayNext = true, QueueRepeat = RepeatMode.Off, ResumePlayback = false };
            FakePlayer fp1 = null;
            using (var f = new MainForm(st1, null) { PlayerFactory = _ => fp1 = new FakePlayer() })
            {
                f.Show(); Pump(60);
                f.Open(@"C:\ap\ep1.mkv"); Pump(40);
                f.QueueForTest.Sync(@"C:\ap\ep1.mkv", new[] { @"C:\ap\ep1.mkv", @"C:\ap\ep2.mkv" });
                fp1.State.Eof = true; fp1.State.Paused = true;
                fp1.Raise(); Pump(40);
                Eq(@"C:\ap\ep2.mkv", fp1.State.Path, "AutoPlay=true advances from ep1 to ep2 at EOF");

                // At last video with Repeat=Off: stays paused at EOF
                fp1.State.Eof = true; fp1.State.Paused = true;
                fp1.Raise(); Pump(40);
                Eq(@"C:\ap\ep2.mkv", fp1.State.Path, "last video with Repeat=Off stays on ep2 at EOF");
                Ok(fp1.State.Eof, "last video remains at EOF so Play replays cleanly");
            }

            // 2. AutoPlay=true advances in multi-file stream mode too
            var st2 = new Settings { AutoPlayNext = true, QueueRepeat = RepeatMode.Off, ResumePlayback = false };
            FakePlayer fp2 = null;
            using (var f = new MainForm(st2, null) { PlayerFactory = _ => fp2 = new FakePlayer() })
            {
                f.Show(); Pump(60);
                string u1 = "http://127.0.0.1:8090/stream?id=1", u2 = "http://127.0.0.1:8090/stream?id=2";
                f.QueueForTest.SyncStream(u1, new[] { (u1, "Show - 01.mkv", 1), (u2, "Show - 02.mkv", 2) });
                f.Open(u1); Pump(40);
                f.QueueForTest.SyncStream(u1, new[] { (u1, "Show - 01.mkv", 1), (u2, "Show - 02.mkv", 2) });
                fp2.State.Eof = true; fp2.State.Paused = true;
                fp2.Raise(); Pump(40);
                Eq(u2, fp2.State.Path, "AutoPlay=true advances to next episode in multi-file stream queue");
            }

            // 3. Repeat One replays current; Repeat All wraps; StopAfterThis pauses once and disarms
            var st3 = new Settings { AutoPlayNext = true, QueueRepeat = RepeatMode.One, ResumePlayback = false };
            FakePlayer fp3 = null;
            using (var f = new MainForm(st3, null) { PlayerFactory = _ => fp3 = new FakePlayer() })
            {
                f.Show(); Pump(60);
                f.Open(@"C:\ap\ep1.mkv"); Pump(40);
                f.QueueForTest.Sync(@"C:\ap\ep1.mkv", new[] { @"C:\ap\ep1.mkv", @"C:\ap\ep2.mkv" });
                fp3.Log.Clear();
                fp3.State.Eof = true; fp3.State.Paused = true;
                fp3.Raise(); Pump(40);
                Eq(@"C:\ap\ep1.mkv", fp3.State.Path, "Repeat One stays on ep1");
                Ok(fp3.Log.Any(x => x.StartsWith("seek 0")), "Repeat One seeks back to 0 when paused at EOF");

                // Stop after this episode pauses once and disarms
                st3.QueueRepeat = RepeatMode.Off;
                f.QueueForTest.SetRepeat(RepeatMode.Off);
                f.RunAction("stopafter");
                Ok(f.StopAfterCurrentForTest, "stopafter shortcut arms Stop after this episode");
                fp3.State.Eof = true; fp3.State.Paused = true;
                fp3.Raise(); Pump(40);
                Eq(@"C:\ap\ep1.mkv", fp3.State.Path, "Stop after this episode prevents advancing to ep2");
                Ok(!f.StopAfterCurrentForTest, "Stop after this episode disarms itself after EOF");
            }

            // 4. AutoPlay=false stays at EOF without advancing
            var st4 = new Settings { AutoPlayNext = false, QueueRepeat = RepeatMode.Off, ResumePlayback = false };
            FakePlayer fp4 = null;
            using (var f = new MainForm(st4, null) { PlayerFactory = _ => fp4 = new FakePlayer() })
            {
                f.Show(); Pump(60);
                f.Open(@"C:\ap\ep1.mkv"); Pump(40);
                f.QueueForTest.Sync(@"C:\ap\ep1.mkv", new[] { @"C:\ap\ep1.mkv", @"C:\ap\ep2.mkv" });
                fp4.State.Eof = true; fp4.State.Paused = true;
                fp4.Raise(); Pump(40);
                Eq(@"C:\ap\ep1.mkv", fp4.State.Path, "AutoPlay=false does not advance at EOF");
            }
        }

        static void ShortcutRegistry_()
        {
            var map = new ShortcutMap();

            // Central registry has categories and all key new actions defaulting to Unassigned
            Ok(ShortcutMap.Categories.Length >= 5, "central registry defines shortcut categories");
            string[] expectedUnassigned = { "submenu", "subsecondary", "subsync", "audiomenu", "anime4k", "smoothmotion", "blackbars", "dialogueboost", "pin", "cast", "stopafter", "copysubs" };
            foreach (var id in expectedUnassigned)
            {
                Ok(ShortcutMap.Action(id) != null, "registry contains action: " + id);
                Ok(map.IsUnassigned(id), id + " starts Unassigned");
                Eq("Unassigned", map.DisplayText(id), id + " displays as Unassigned");
                Eq("", map.Text(id), id + " has empty menu shortcut text when unassigned");
            }

            // No clashes among defaults
            Ok(ShortcutMap.Actions.SelectMany(a => a.Defaults).GroupBy(k => k).All(g => g.Count() == 1), "no default shortcut clashes");

            // Assign, conflict transfer, clear via Keys.None, and settings.ini round-trip
            map.Assign("submenu", Keys.Control | Keys.Shift | Keys.C);
            Eq("submenu", map.Find(Keys.Control | Keys.Shift | Keys.C), "newly assigned submenu shortcut resolves");
            Eq("submenu", map.UsedBy(Keys.Control | Keys.Shift | Keys.C, "audiomenu"), "UsedBy detects conflict");

            // Reassigning same key moves it to the new action cleanly
            map.Assign("audiomenu", Keys.Control | Keys.Shift | Keys.C);
            Ok(map.IsUnassigned("submenu"), "reassigning key clears previous owner");
            Eq("audiomenu", map.Find(Keys.Control | Keys.Shift | Keys.C), "new owner holds key");

            // Clearing via Keys.None returns to Unassigned
            map.Assign("audiomenu", Keys.None);
            Ok(map.IsUnassigned("audiomenu"), "Assign(Keys.None) clears back to Unassigned");

            // Save/load round-trip: unassign a default key (play) + assign an unassigned action (submenu)
            string ini = Path.Combine(sandbox, "shortcuts-roundtrip.ini");
            var s1 = new Settings();
            s1.Shortcuts.Clear("play");
            s1.Shortcuts.Assign("submenu", Keys.F9);
            s1.Save(ini);

            var s2 = Settings.Load(ini);
            Ok(s2.Shortcuts.IsUnassigned("play"), "cleared default shortcut stays Unassigned after save/load");
            Eq("submenu", s2.Shortcuts.Find(Keys.F9), "assigned submenu shortcut survives save/load");
            Ok(s2.Shortcuts.IsUnassigned("cast"), "untouched unassigned action stays Unassigned after save/load");
        }
    }
}
