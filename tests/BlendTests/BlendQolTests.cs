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
        static void BlendQol_()
        {
            // 1. Settings defaults, persistence & multi-window safe merge
            var def = new Settings();
            Ok(!def.ShowAnime4KOnBar, "ShowAnime4KOnBar defaults to false");
            Ok(def.RememberZoomInSession, "RememberZoomInSession defaults to true");
            Ok(def.ShowTaskbarProgress, "ShowTaskbarProgress defaults to true");

            string f = Path.Combine(sandbox, "qol-settings.ini");
            var s1 = new Settings { ShowAnime4KOnBar = true, RememberZoomInSession = false, ShowTaskbarProgress = false };
            s1.Save(f);
            string raw = File.ReadAllText(f);
            Ok(raw.Contains("showanime4konbar=1"), "showanime4konbar=1 persisted");
            Ok(raw.Contains("rememberzoomsession=0"), "rememberzoomsession=0 persisted");
            Ok(raw.Contains("taskbarprogress=0"), "taskbarprogress=0 persisted");
            Ok(!raw.Contains("zoomfactor") && !raw.Contains("zoompercent") && !raw.Contains("video-zoom"), "zoom percentage is never written to settings.ini");

            var back = Settings.Load(f);
            Ok(back.ShowAnime4KOnBar, "ShowAnime4KOnBar round-trip true");
            Ok(!back.RememberZoomInSession, "RememberZoomInSession round-trip false");
            Ok(!back.ShowTaskbarProgress, "ShowTaskbarProgress round-trip false");

            // Multi-window safe merge: window A changes ShowAnime4KOnBar while window B changes ShowTaskbarProgress
            var winA = Settings.Load(f);
            var winB = Settings.Load(f);
            winA.ShowAnime4KOnBar = false;
            winA.Save(f);
            winB.ShowTaskbarProgress = true;
            winB.Save(f);
            var merged = Settings.Load(f);
            Ok(!merged.ShowAnime4KOnBar && merged.ShowTaskbarProgress && !merged.RememberZoomInSession, "multi-window safe merge preserves sibling QoL toggles");

            // 2. Manual section reorder + undo/redo + PartsPopup scaling
            var tl = new EditTimeline();
            tl.Reset(120);
            tl.SplitAt(40);
            tl.SplitAt(80);
            var hist = new EditHistory(tl);
            Eq(3, tl.Segments.Count, "3 split sections");
            using (var pp = new PartsPopup(1.0f, tl, hist))
            {
                int w100 = pp.ClientSize.Width;
                pp.Press("down:0");
                Eq(40.0, tl.Segments[0].Start, "Move Down moves section 0 after section 1");
                Eq(0.0, tl.Segments[1].Start, "Section 0 is now at index 1");
                Ok(hist.CanUndo, "Move Down recorded in EditHistory");
                Ok(hist.Undo(), "Ctrl+Z undoes Move Down");
                Eq(0.0, tl.Segments[0].Start, "Undo restores original section order");
                Ok(hist.Redo(), "Ctrl+Y redoes Move Down");
                Eq(40.0, tl.Segments[0].Start, "Redo re-applies section order");
                pp.Press("up:1");
                Eq(0.0, tl.Segments[0].Start, "Move Up moves section back to top");
                pp.Press("keep:2");
                Ok(!tl.Segments[2].Keep, "Keep/Cut toggle works in PartsPopup");
                hist.Undo();
                Ok(tl.Segments[2].Keep, "Undo restores Keep state");
                pp.SetScale(1.5f);
                Ok(pp.ClientSize.Width > w100, "PartsPopup scales cleanly from 100% to 150% DPI");
            }

            // 3. Anime4KController last preset restore & BottomBar optional button
            var fp = new FakePlayer();
            var ac = new Anime4KController(fp, @"D:\shaders", Anime4KMode.Off);
            Eq(Anime4KMode.Balanced, ac.LastPreset, "Anime4K last preset defaults to Balanced");
            Eq(Anime4KMode.Balanced, ac.Toggle(), "Toggle from Off restores Balanced");
            Eq(Anime4KMode.Balanced, ac.Mode, "Anime4K active Balanced");
            ac.SetMode(Anime4KMode.HQ);
            Eq(Anime4KMode.HQ, ac.LastPreset, "Selecting HQ updates LastPreset");
            Eq(Anime4KMode.Off, ac.Toggle(), "Toggle from HQ turns Off");
            Eq(Anime4KMode.HQ, ac.Toggle(), "Toggle from Off restores remembered HQ preset");

            using (var bar = new BottomBar(1f) { Width = 1100, HasFile = true, Duration = 600 })
            {
                Ok(!bar.Shows("anime4kbar") && bar.Shows("anime4k"), "ShowAnime4KOnBar=false leaves BottomBar unchanged");
                bar.ShowAnime4KOnBar = true;
                Ok(bar.Shows("anime4kbar") && !bar.Shows("anime4k"), "ShowAnime4KOnBar=true shows compact anime4kbar pill");
                int toggles = 0;
                bar.Anime4KToggle += () => toggles++;
                bar.Press("anime4kbar");
                Eq(1, toggles, "Left-clicking anime4kbar raises Anime4KToggle");
            }

            // 4. VideoZoom in-memory session switch
            var vz = new VideoZoom();
            vz.Step(2);
            int zoomedPct = vz.Percent;
            Ok(zoomedPct > 100, "VideoZoom steps up");
            Ok(!vz.OnVideoSwitch(true) && vz.Percent == zoomedPct, "OnVideoSwitch(true) preserves in-memory zoom");
            Ok(vz.OnVideoSwitch(false) && vz.Percent == 100, "OnVideoSwitch(false) resets zoom to 100%");

            // 5. Taskbar progress state & throttle math
            var tpPlay = TaskbarProgressState.Compute(true, true, false, 30, 120);
            Eq(TaskbarProgressMode.Normal, tpPlay.Mode, "Playing with duration > 0 -> TBPF_NORMAL");
            Eq(250, tpPlay.Value, "30/120 -> 250/1000");

            var tpPause = TaskbarProgressState.Compute(true, true, true, 60, 120);
            Eq(TaskbarProgressMode.Paused, tpPause.Mode, "Paused with duration > 0 -> TBPF_PAUSED");
            Eq(500, tpPause.Value, "60/120 -> 500/1000");

            var tpNoFile = TaskbarProgressState.Compute(true, false, false, 10, 100);
            Eq(TaskbarProgressMode.NoProgress, tpNoFile.Mode, "No media -> TBPF_NOPROGRESS");
            Eq(0, tpNoFile.Value, "No media value = 0");

            var tpZeroDur = TaskbarProgressState.Compute(true, true, false, 10, 0);
            Eq(TaskbarProgressMode.NoProgress, tpZeroDur.Mode, "Duration <= 0 -> TBPF_NOPROGRESS");

            var tpOff = TaskbarProgressState.Compute(false, true, false, 30, 120);
            Eq(TaskbarProgressMode.NoProgress, tpOff.Mode, "Setting OFF -> TBPF_NOPROGRESS");

            var throttle = new TaskbarProgressThrottle();
            Ok(throttle.ShouldUpdate(tpPlay), "First progress update emits");
            Ok(!throttle.ShouldUpdate(tpPlay), "Identical state+value throttled (0 COM calls)");
            Ok(throttle.ShouldUpdate(tpPause), "State change Normal -> Paused emits");
            Ok(!throttle.ShouldUpdate(tpPause), "Repeated Paused at same value throttled");
            Ok(throttle.ShouldUpdate(tpOff), "Clearing to NoProgress emits");
            throttle.Reset();
            Ok(throttle.ShouldUpdate(tpOff), "After Reset (TaskbarButtonCreated), update re-emits");

            // 5. Editor Sections popup: where focus went decides whether it closes (the pure rule)
            Ok(!PartsPopup.ShouldCloseOnFocusLost(true, true, true), "focus still on Sections: it stays");
            Ok(!PartsPopup.ShouldCloseOnFocusLost(false, true, true), "Blend took focus while the pointer is on the popup, its button or the gap: it stays");
            Ok(PartsPopup.ShouldCloseOnFocusLost(false, true, false), "a click elsewhere on Blend closes it");
            Ok(PartsPopup.ShouldCloseOnFocusLost(false, false, true), "another app coming forward closes it");
            Ok(PartsPopup.ShouldCloseOnFocusLost(false, false, false), "a click outside closes it");
            Ok(!PartsPopup.HoldsBars(null), "no popup holds the bars up");
            using (var held = new PartsPopup(1.0f, tl, hist))
            {
                Ok(PartsPopup.HoldsBars(held), "an open Sections popup holds the bars up (auto-hide paused)");
                held.ClosePopup();
                Ok(!PartsPopup.HoldsBars(held), "a closed one does not");
            }

            // 6. Taskbar Jump List: Blend asks the shell for an empty list, and a shell that is missing or fails is a quiet no-op
            var realBackend = JumpListGuard.Backend;
            try
            {
                int ran = 0;
                JumpListGuard.Backend = () => { ran++; return true; };
                Ok(JumpListGuard.Clear() && ran == 1, "Clear asks the shell once and reports it");
                JumpListGuard.Backend = () => false;
                Ok(!JumpListGuard.Clear(), "a shell without the objects is a no-op, not an error");
                int fails = JumpListGuard.Failures;
                JumpListGuard.Backend = () => throw new System.Runtime.InteropServices.COMException("no shell", unchecked((int)0x80040154));
                bool threw = false, did = true;
                try { did = JumpListGuard.Clear(); } catch { threw = true; }
                Ok(!threw && !did && JumpListGuard.Failures == fails + 1, "a COM failure never escapes Clear");
                JumpListGuard.Backend = () => throw new InvalidOperationException("boom");
                threw = false;
                try { JumpListGuard.ClearSoon(0); System.Threading.Thread.Sleep(150); } catch { threw = true; }
                Ok(!threw, "a failure inside the background clear never escapes either");

                System.Threading.ApartmentState? apt = null;
                var done = new System.Threading.ManualResetEventSlim();
                System.Threading.Thread.Sleep(100);
                JumpListGuard.Backend = () => { apt = System.Threading.Thread.CurrentThread.GetApartmentState(); done.Set(); return true; };
                JumpListGuard.ClearSoon(0);
                Ok(done.Wait(3000) && apt == System.Threading.ApartmentState.STA, "the background clear runs on an STA thread");

                JumpListGuard.Backend = realBackend;
                bool realThrew = false;
                try { JumpListGuard.Clear(); JumpListGuard.ClearSoon(0); } catch { realThrew = true; }
                Ok(!realThrew, "the real shell backend never throws here (sandboxed or not Windows: it does nothing)");
                Ok(!JumpListGuard.Clear(), "a sandboxed run never touches the real taskbar");
            }
            finally { JumpListGuard.Backend = realBackend; }

            if (OnHiddenDesktop) BlendQolWindow_();
        }

        static void BlendQolWindow_()
        {
            KeepAwake.SetOverride = _ => 0;
            FakePlayer fake = null;
            var st = new Settings { AutoPlayNext = true, QueueRepeat = RepeatMode.All, RememberZoomInSession = true, ShowTaskbarProgress = true };
            var f = new MainForm(st, null)
            {
                PlayerFactory = h => fake = new FakePlayer(),
                ShowInTaskbar = false,
            };
            try
            {
                f.Show();
                Pump(40);
                string dir = Path.Combine(sandbox, "qol-vids");
                Directory.CreateDirectory(dir);
                string v1 = Path.Combine(dir, "ep01.mkv");
                string v2 = Path.Combine(dir, "ep02.mkv");
                File.WriteAllText(v1, "a");
                File.WriteAllText(v2, "b");

                f.OpenFiles(new[] { v1, v2 });
                fake.State.Duration = 100;
                fake.State.Position = 50;
                Pump(40);

                // Enter edit mode, split once, then simulate EOF at right end
                f.SetEditModeForTest(true);
                Pump(20);
                f.EditorKeyForTest("split");
                Eq(2, f.TimelineForTest.Segments.Count, "Edit mode has 2 split sections");
                fake.State.Position = 100;
                fake.State.Eof = true;
                fake.Raise();
                Pump(40);
                Eq(v1, fake.State.Path, "Edit mode EOF keeps current video loaded (no Up Next / Repeat All advance)");
                Eq("yes", fake.Get("pause"), "Edit mode EOF pauses cleanly at end");
                Eq(2, f.TimelineForTest.Segments.Count, "Edit mode EOF preserves split sections");

                // Exit edit mode: normal AutoPlayNext resumes
                f.SetEditModeForTest(false);
                Pump(20);
                fake.State.Eof = true;
                fake.Raise();
                Pump(40);
                Eq(v2, fake.State.Path, "Exiting edit mode resumes normal AutoPlayNext on EOF");

                // Session zoom memory: ON by default keeps zoom across videos, right-click Zoom menu synced
                f.HandleKey(Keys.Control | Keys.Oemplus);
                Eq(110, f.ZoomForTest.Percent, "Zoomed to 110%");
                var zoomMenu = f.ZoomPage(null);
                var memItem = zoomMenu.FirstOrDefault(r => r.Text == "Remember zoom until closed");
                Ok(memItem != null && memItem.Selected, "Zoom submenu has synced Remember zoom until closed checkmark (ON)");
                f.Open(v1);
                Pump(20);
                Eq(110, f.ZoomForTest.Percent, "Switching video with RememberZoomInSession=true preserves 110% zoom");

                // Toggle OFF via right-click menu item
                memItem.Click();
                Ok(!st.RememberZoomInSession, "Clicking Zoom submenu item toggles RememberZoomInSession off");
                f.Open(v2);
                Pump(20);
                Eq(100, f.ZoomForTest.Percent, "Switching video with RememberZoomInSession=false resets zoom to 100%");

                // Taskbar progress reflects live player state and setting toggle
                fake.State.Duration = 200;
                fake.State.Position = 100;
                fake.State.Paused = false;
                fake.State.Eof = false;
                Eq(TaskbarProgressMode.Normal, f.TaskbarProgressForTest.Mode, "Window taskbar progress reports Normal while playing");
                Eq(500, f.TaskbarProgressForTest.Value, "Window taskbar progress reports 500/1000");
                fake.State.Paused = true;
                Eq(TaskbarProgressMode.Paused, f.TaskbarProgressForTest.Mode, "Window taskbar progress reports Paused");
                st.ShowTaskbarProgress = false;
                f.ApplySettingsForTest();
                Eq(TaskbarProgressMode.NoProgress, f.TaskbarProgressForTest.Mode, "Turning ShowTaskbarProgress OFF clears immediately");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }

            // Sections popup stays up moving from its button into it, and while its controls are used
            {
                var wtl = new EditTimeline();
                wtl.Reset(120);
                wtl.SplitAt(40);
                wtl.SplitAt(80);
                var whist = new EditHistory(wtl);
                var anchor = new Rectangle(600, 700, 90, 30);
                using (var pop = new PartsPopup(1f, wtl, whist))
                {
                    var pointer = anchor.Location;
                    pop.CursorSource = () => pointer;
                    pop.ForegroundSource = () => IntPtr.Zero;       // Blend has focus (a hidden desktop has no foreground window)
                    pop.OpenAt(null, anchor);
                    Pump(60);
                    bool Up() => !pop.IsClosingOrDisposed;

                    pointer = new Point(anchor.X + 10, anchor.Y + 5);          // on the Sections button
                    Call(pop, "OnDeactivate", EventArgs.Empty); Pump(40);
                    Ok(Up(), "focus lost to Blend with the pointer on the Sections button: stays open");
                    pointer = new Point(pop.Left + pop.Width / 2, pop.Bottom + 3);   // in the gap between popup and bar
                    Call(pop, "OnDeactivate", EventArgs.Empty); Pump(40);
                    Ok(Up(), "focus lost to Blend with the pointer in the gap: stays open");
                    pointer = new Point(pop.Left + 30, pop.Top + 50);
                    Call(pop, "OnDeactivate", EventArgs.Empty); Pump(40);
                    Ok(Up(), "focus lost to Blend with the pointer on the popup: stays open");

                    foreach (var key in new[] { "keep:1", "down:0", "up:1", "vol:0" })
                    {
                        Ok(pop.Hits.TryGetValue(key, out var kr), "Sections popup has " + key);
                        ClickAt(pop, Mid(kr)); Pump(30);
                        Ok(Up(), "using " + key + " leaves the popup open");
                    }
                    pop.Wheel(-120); Pump(20);
                    Ok(Up(), "scrolling leaves it open");

                    pointer = new Point(10, 10);                                // a click far away
                    Call(pop, "OnDeactivate", EventArgs.Empty); Pump(80);
                    Ok(!Up(), "focus lost with the pointer far away closes it");
                }
                using (var pop = new PartsPopup(1f, wtl, whist))
                {
                    pop.CursorSource = () => anchor.Location;
                    pop.ForegroundSource = () => IntPtr.Zero;
                    pop.OpenAt(null, anchor);
                    Pump(40);
                    var msg = new Message();
                    object[] args = { msg, Keys.Escape };
                    typeof(PartsPopup).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(pop, args);
                    Pump(80);
                    Ok(pop.IsClosingOrDisposed, "Esc closes the Sections popup");
                }
                // why it closed on a mouse move: the seek preview and the tooltips that appear on the way from the
                // button to the popup took focus off it. Showing them must leave focus where it is.
                using (var host = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(100, 600, 900, 200) })
                using (var pop = new PartsPopup(1f, wtl, whist))
                using (var seek = new SeekPreviewWindow(1f))
                using (var tip = new HintWindow(1f))
                {
                    host.Show();
                    pop.CursorSource = () => new Point(10, 10);                 // nowhere near the popup or its button
                    pop.ForegroundSource = () => IntPtr.Zero;
                    int lost = 0;
                    pop.Deactivate += (o, e) => lost++;
                    pop.OpenAt(null, anchor);
                    Pump(120);
                    lost = 0;
                    seek.ShowAt(host, new Rectangle(10, 10, 800, 10), 200, 30.0, null);
                    Pump(200);
                    Ok(seek.Visible && lost == 0 && !pop.IsClosingOrDisposed, "the seek preview appearing leaves Sections open and focused");
                    tip.Point(host, new Rectangle(500, 40, 90, 30), "Sections", true);
                    Pump(800);
                    Ok(tip.Visible && lost == 0 && !pop.IsClosingOrDisposed, "a tooltip appearing leaves Sections open and focused");
                    seek.HidePreview();
                    tip.Cancel();
                    pop.ClosePopup();
                }
            }
        }
    }
}
