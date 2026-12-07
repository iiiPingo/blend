using System;
using System.Collections.Generic;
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
        }
    }
}
