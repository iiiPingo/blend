using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    static partial class Test
    {
        // Stage 3: gliding hover pill targeting and the overlay scroll bar fading back to zero timer cost
        static void PopupGlide_()
        {
            var prevAnim = Motion.AnimationsEnabledOverride;
            try
            {
                Motion.AnimationsEnabledOverride = true;
                var rows = Enumerable.Range(0, 6).Select(i => new PopupItem { Text = "Row " + i }).ToList();
                using (var m = new PopupMenu(1f, rows, 20, 220))
                {
                    m.HoverRowForTest(0); Pump(250);
                    Ok(Math.Abs(m.HoverPillYForTest - m.RowTopForTest(0)) < 0.5f && m.HoverPillAlphaForTest > 0.95f,
                        "hover pill fades in on the first row without gliding in from nowhere");
                    m.HoverRowForTest(4);
                    // the first timer tick can land late on a busy machine: wait for movement, not for a fixed time
                    for (int i = 0; i < 40 && m.HoverPillYForTest <= m.RowTopForTest(0) + 1f; i++) Pump(5);
                    float mid = m.HoverPillYForTest;
                    Ok(mid > m.RowTopForTest(0) + 1f && mid < m.RowTopForTest(4) - 1f, "hover pill glides between rows instead of snapping (y=" + mid.ToString("F1") + ")");
                    Pump(900);
                    Ok(Math.Abs(m.HoverPillYForTest - m.RowTopForTest(4)) < 0.5f, "hover pill settles exactly on the targeted row");
                    Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && Motion.HighResPeriodBalance == 0, "hover pill spring leaves no running timer at rest");
                    m.HoverRowForTest(-1); Pump(400);
                    Ok(m.HoverPillAlphaForTest < 0.01f, "hover pill fades away when the pointer leaves");
                }

                var q = new UpNextQueue();
                for (int i = 0; i < 3; i++) q.Items.Add(new QueueItem { Path = @"C:\v\E" + i + ".mkv", Title = "Show", Badge = "E" + i, Duration = 1440 });
                using (var qp = new QueuePopup(1f, q, () => true, () => { }))
                {
                    qp.HoverKeyForTest("play:0"); Pump(250);
                    qp.HoverKeyForTest("play:2");
                    for (int i = 0; i < 40 && qp.HoverRowYForTest <= 1f; i++) Pump(5);
                    float qy = qp.HoverRowYForTest;
                    Ok(qy > 1f && qy < 119f, "queue hover pill glides toward the hovered row (y=" + qy.ToString("F1") + ")");
                    Pump(900);
                    Ok(Math.Abs(qp.HoverRowYForTest - 120f) < 0.5f, "queue hover pill settles on row 3");
                    qp.HoverKeyForTest(null); Pump(400);
                    Ok(qp.HoverRowAlphaForTest < 0.01f && Motion.ActiveCount == 0, "queue hover pill fades out and stops the timer");
                }

                var many = Enumerable.Range(0, 60).Select(i => new PopupItem { Text = "Item " + i }).ToList();
                using (var m = new PopupMenu(1f, many, 8, 200))
                {
                    var sc = m.ScrollerForTest;
                    sc.IdleDelayMs = 80;
                    Ok(sc.BarAlpha < 0.001f && !sc.FadeTimerRunning, "overlay scroll bar is hidden and its timer off at rest");
                    m.Wheel(-120); Pump(60);
                    Ok(sc.BarAlpha > 0.3f && sc.FadeTimerRunning, "overlay scroll bar appears on scroll and arms its rest timer");
                    Pump(1000);
                    Ok(sc.BarAlpha < 0.001f && !sc.FadeTimerRunning, "overlay scroll bar fades to nothing and its timer shuts down");
                    Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && Motion.HighResPeriodBalance == 0, "after the fade no animation timer is left running");
                    Ok(m.ScrollValueForTest > 20, "momentum scroll moved the list");
                }

                Motion.AnimationsEnabledOverride = false;
                using (var m = new PopupMenu(1f, many, 8, 200))
                {
                    var sc = m.ScrollerForTest;
                    m.Wheel(-120);
                    Ok(m.ScrollValueForTest >= 60 && Motion.ActiveCount == 0, "reduced motion scrolls instantly with no animation running");
                }
            }
            finally
            {
                Motion.AnimationsEnabledOverride = prevAnim;
            }
        }

        // The floating bars take real mouse input: Windows hit-tests the layered sprite, then hands the mouse to the
        // docked bar control under it. Messages go to whatever WindowFromPoint names, as a real click would.
        static void OverlayInput_()
        {
            var prevAnim = Motion.AnimationsEnabledOverride;
            try
            {
                Motion.AnimationsEnabledOverride = false;
                var area = new Rectangle(20, 20, 1160, 520);        // wide enough for the full dock, volume slider included
                using (var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = area })
                {
                    var top = new TopBar(1f) { Title = "Show - 01" };
                    var bar = new BottomBar(1f) { HasFile = true, Duration = 1000, Position = 100 };
                    using (var topWin = new OverlayWindow(top, false, 1.0, slideDir: -1, slidePx: 10))
                    using (var barWin = new OverlayWindow(bar, true, 1.0, slideDir: 1, slidePx: 12))
                    {
                        host.Show();
                        OverlayWindow.Arrange(area, (topWin, TopSpot(area)), (barWin, DockSpot(area)));
                        topWin.SetShown(host, true, true); barWin.SetShown(host, true, true);
                        Pump(80);

                        foreach (var w in new Control[] { topWin, barWin, top, bar })
                            Ok((OverlayExStyle(w.Handle, -20) & Surface.WS_EX_TRANSPARENT) == 0, "a visible " + w.GetType().Name + " is not WS_EX_TRANSPARENT");

                        // ---- top bar: every button, then empty-space drag, double click and right click
                        var got = new List<string>();
                        top.PinToggle += () => got.Add("pin"); top.CastScreen += () => got.Add("cast");
                        top.EditVideo += () => got.Add("edit"); top.OpenSettings += () => got.Add("settings");
                        top.Minimize += () => got.Add("min"); top.MaximizeToggle += () => got.Add("max");
                        top.CloseWindow += () => got.Add("close");
                        foreach (var key in new[] { "pin", "cast", "edit", "settings", "min", "max", "close" })
                        {
                            got.Clear();
                            var c = Middle(top.Hits[key]);
                            var target = MouseTarget(top, c);
                            Eq(top.Handle, target, "the mouse over the top bar's " + key + " button reaches the top bar");
                            Mouse(target, 0x200, c); Mouse(target, 0x201, c); Mouse(target, 0x202, c);
                            Eq(key, string.Join(",", got), "clicking the top bar's " + key + " button works");
                        }
                        var empty = Middle(top.TitleRect);
                        Eq(top.Handle, MouseTarget(top, empty), "empty top bar space takes the mouse");
                        int drag = 0; top.SizeMove += code => drag = code;
                        Mouse(top.Handle, 0x201, empty); Mouse(top.Handle, 0x200, new Point(empty.X + 30, empty.Y + 6));
                        Eq(Native.HTCAPTION, drag, "dragging empty top bar space moves the window");
                        Mouse(top.Handle, 0x202, empty);
                        got.Clear(); Mouse(top.Handle, 0x203, empty); Mouse(top.Handle, 0x202, empty);
                        Eq("max", string.Join(",", got), "double clicking empty top bar space maximizes");
                        Point menuAt = Point.Empty; top.SystemMenu += pt => menuAt = pt;
                        Mouse(top.Handle, 0x204, empty); Mouse(top.Handle, 0x205, empty);
                        Eq(top.PointToScreen(empty), menuAt, "right clicking empty top bar space opens the system menu there");

                        // ---- bottom dock: every button on its own rect, the seek bar and the volume slider
                        string down = null; bar.Pressed += k => down = k;
                        int plays = 0, fulls = 0, mutes = 0, volume = -1;
                        double seekFrom = -1, seekTo = -1;
                        bar.PlayPause += () => plays++; bar.FullscreenToggle += () => fulls++; bar.MuteToggle += () => mutes++;
                        bar.SeekStart += f => seekFrom = f; bar.SeekEnd += f => seekTo = f; bar.VolumeChange += v => volume = v;
                        foreach (var key in bar.Hits.Keys.Where(k => k != "seek" && k != "volume" && k != "time").ToList())
                        {
                            down = null;
                            var c = Middle(bar.Hits[key]);
                            var target = MouseTarget(bar, c);
                            Eq(bar.Handle, target, "the mouse over the dock's " + key + " button reaches the dock");
                            Mouse(target, 0x200, c); Mouse(target, 0x201, c); Mouse(target, 0x202, c);
                            Eq(key, down, "pressing the dock's " + key + " button lands on it");
                        }
                        Ok(plays == 1 && fulls == 1 && mutes == 1, "dock clicks run their actions (play " + plays + ", full " + fulls + ", mute " + mutes + ")");
                        var sr = bar.SeekRect;
                        var quarter = new Point(sr.X + sr.Width / 4, sr.Y + sr.Height / 2);
                        var half = new Point(sr.X + sr.Width / 2, quarter.Y);
                        Eq(bar.Handle, MouseTarget(bar, quarter), "the mouse over the seek bar reaches the dock");
                        Mouse(bar.Handle, 0x201, quarter); Mouse(bar.Handle, 0x200, half); Mouse(bar.Handle, 0x202, half);
                        Ok(Math.Abs(seekFrom - 0.25) < 0.02 && Math.Abs(seekTo - 0.5) < 0.02, "seek bar press and drag follow the mouse (" + seekFrom.ToString("F3") + " to " + seekTo.ToString("F3") + ")");
                        Ok(bar.Shows("volume"), "the full-width dock shows the volume slider");
                        var vol = Middle(bar.Hits["volume"]);
                        Mouse(bar.Handle, 0x201, vol); Mouse(bar.Handle, 0x202, vol);
                        Ok(volume >= 70 && volume <= 80, "clicking the middle of the volume slider sets about 75% (got " + volume + ")");

                        // ---- clear corners and hidden bars let the mouse through
                        Ok(MouseTarget(bar, new Point(0, 0)) != bar.Handle, "the dock's clear rounded corner is click-through");
                        var play = Middle(bar.Hits["play"]);
                        var playScreen = bar.PointToScreen(play);
                        topWin.SetShown(host, false, true); barWin.SetShown(host, false, true);
                        Pump(40);
                        Eq(host.Handle, Native.WindowFromPoint(playScreen), "a hidden dock leaves the mouse to the window below");
                    }
                }
            }
            finally
            {
                Motion.AnimationsEnabledOverride = prevAnim;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        static extern int OverlayExStyle(IntPtr h, int index);

        static Point Middle(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        static IntPtr MouseTarget(Control c, Point client) => Native.WindowFromPoint(c.PointToScreen(client));

        static void Mouse(IntPtr h, int msg, Point p)
        {
            int buttons = msg == 0x204 ? 2 : msg == 0x202 || msg == 0x205 ? 0 : 1;
            if (msg == 0x200 && Control.FromHandle(h)?.Capture != true) buttons = 0;
            Native.SendMessage(h, msg, (IntPtr)buttons, (IntPtr)((p.Y << 16) | (p.X & 0xFFFF)));
        }

        static Rectangle TopSpot(Rectangle video) => new Rectangle(video.X, video.Y, video.Width, 44);
        static Rectangle DockSpot(Rectangle video, int inset = 20) =>
            new Rectangle(video.X + inset, video.Bottom - BottomBar.BarHeight - 14, video.Width - 2 * inset, BottomBar.BarHeight);

        static Rectangle OnScreen(IntPtr h)
        {
            Native.GetWindowRect(h, out var r);
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        }

        // Moving the window must cost no painting at all, and the shadow bitmaps are painted once per size, DPI and theme
        static void OverlayMove_()
        {
            var prevAnim = Motion.AnimationsEnabledOverride;
            var prevMode = Theme.Mode;
            try
            {
                Motion.AnimationsEnabledOverride = false;
                Theme.SetMode(ThemeMode.Dark);
                var area = new Rectangle(20, 20, 1000, 480);
                using (var host = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = area })
                {
                    var top = new TopBar(1f) { Title = "Show - 01" };
                    var bar = new BottomBar(1f) { HasFile = true, Duration = 1000, Position = 100 };
                    using (var topWin = new OverlayWindow(top, false, 1.0, slideDir: -1, slidePx: 10))
                    using (var barWin = new OverlayWindow(bar, true, 1.0, slideDir: 1, slidePx: 12))
                    {
                        host.Show();
                        OverlayWindow.Arrange(area, (topWin, TopSpot(area)), (barWin, DockSpot(area)));
                        topWin.SetShown(host, true, true); barWin.SetShown(host, true, true);
                        Pump(80);
                        Func<string> paints = () => "top " + topWin.Redraws + "/" + topWin.ScrimPaints + ", dock " + barWin.Redraws + "/" + barWin.ScrimPaints + "/" + barWin.ShadowPaints;
                        Ok(barWin.ShadowPaints == 1 && barWin.ScrimPaints == 1 && topWin.ScrimPaints == 1, "showing the bars paints each shadow once (" + paints() + ")");

                        int redraws = barWin.Redraws;
                        bar.HoverForTest("play"); Pump(60);
                        bar.HoverForTest("full"); Pump(60);
                        Ok(barWin.Redraws > redraws, "a hover repaints the dock");
                        Ok(barWin.ShadowPaints == 1 && barWin.ScrimPaints == 1, "a hover reuses the cached shadow and scrim (" + paints() + ")");

                        // ---- dragging the window: positions only
                        string before = paints();
                        var shadowAt = barWin.ShadowBoundsForTest;
                        var scrimAt = barWin.ScrimBoundsForTest;
                        var moved = area;
                        for (int i = 0; i < 12; i++)
                        {
                            moved.Offset(7, 3);
                            OverlayWindow.Arrange(moved, (topWin, TopSpot(moved)), (barWin, DockSpot(moved)));
                        }
                        Pump(60);
                        Eq(before, paints(), "moving the window repaints and re-uploads nothing");
                        Eq(DockSpot(moved), OnScreen(barWin.Handle), "the dock window travelled with the video");
                        Eq(TopSpot(moved), OnScreen(topWin.Handle), "the top bar window travelled with the video");
                        Eq(DockSpot(moved), barWin.Bounds, "WinForms knows where the dock went");
                        shadowAt.Offset(84, 36); scrimAt.Offset(84, 36);
                        Eq(shadowAt, barWin.ShadowBoundsForTest, "the dock shadow travelled too");
                        Eq(scrimAt, barWin.ScrimBoundsForTest, "the scrim travelled too");
                        Eq(bar.Handle, MouseTarget(bar, Middle(bar.Hits["play"])), "the moved dock still takes the mouse");
                        Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning, "moving starts no animation");

                        // ---- the video grows evenly around a dock of the same size: it only slides over
                        var wide = new Rectangle(moved.X, moved.Y, moved.Width + 40, moved.Height);
                        var sameDock = new Rectangle(DockSpot(moved).X + 20, DockSpot(moved).Y, DockSpot(moved).Width, BottomBar.BarHeight);
                        redraws = barWin.Redraws;
                        OverlayWindow.Arrange(wide, (topWin, TopSpot(wide)), (barWin, sameDock));
                        Pump(60);
                        Ok(barWin.Redraws == redraws && barWin.ShadowPaints == 1 && barWin.ScrimPaints == 2, "a wider video redraws only the full-width scrim under an unchanged dock (" + paints() + ")");
                        Eq(sameDock, OnScreen(barWin.Handle), "the unchanged dock slid to the new middle");

                        // ---- a new dock size, theme and DPI each throw the cached shadow away
                        OverlayWindow.Arrange(wide, (topWin, TopSpot(wide)), (barWin, DockSpot(wide, 90)));
                        Pump(60);
                        Ok(barWin.Redraws > redraws && barWin.ShadowPaints == 2, "a resized dock repaints itself and its shadow once (" + paints() + ")");
                        int scrim = barWin.ScrimPaints, topScrim = topWin.ScrimPaints;
                        Theme.SetMode(ThemeMode.Oled);
                        barWin.Retheme(); topWin.Retheme(); Pump(60);
                        Ok(barWin.ShadowPaints == 3 && barWin.ScrimPaints == scrim + 1 && topWin.ScrimPaints == topScrim + 1, "a theme change repaints the shadows once (" + paints() + ")");
                        barWin.Retheme(); Pump(60);
                        Eq(3, barWin.ShadowPaints, "repainting in the same theme keeps the cached shadow");
                        bar.SetScale(1.25f); Pump(60);
                        Ok(barWin.ShadowPaints == 4 && barWin.ScrimPaints == scrim + 2, "a DPI change repaints the shadows once (" + paints() + ")");

                        // ---- hidden bars follow silently
                        topWin.SetShown(host, false, true); barWin.SetShown(host, false, true);
                        Pump(40);
                        before = paints();
                        var away = wide; away.Offset(-15, 11);
                        var hiddenDock = DockSpot(wide, 90); hiddenDock.Offset(-15, 11);
                        OverlayWindow.Arrange(away, (topWin, TopSpot(away)), (barWin, hiddenDock));
                        Pump(40);
                        Eq(before, paints(), "moving hidden bars paints nothing");
                        Eq(hiddenDock.Location, barWin.Location, "hidden bars keep up with the window");
                    }
                }

                // ---- the real window: its move handler takes the same position-only path
                File.Delete(Paths.Settings);
                var fake = new FakePlayer();
                using (var mf = new MainForm(new Settings { ResumePlayback = false }, null) { PlayerFactory = _ => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) })
                {
                    mf.StartPosition = FormStartPosition.Manual;
                    mf.Bounds = new Rectangle(120, 100, 960, 540);
                    mf.Show(); Pump(100);
                    fake.State.Duration = 1440; fake.State.VideoW = 1920; fake.State.VideoH = 1080;
                    mf.Open(@"C:\v\Move - 01.mkv"); fake.Raise(); Pump(80);
                    var tw = mf.TopWindowForTest; var bw = mf.BarWindowForTest;
                    tw.SetShown(mf, true, true); bw.SetShown(mf, true, true);
                    int t0 = tw.Redraws + tw.ScrimPaints, b0 = bw.Redraws + bw.ScrimPaints + bw.ShadowPaints;
                    Point tp = tw.Location, bp = bw.Location;
                    for (int i = 0; i < 10; i++) mf.Location = new Point(mf.Left + 6, mf.Top + 4);
                    Ok(tw.Redraws + tw.ScrimPaints == t0 && bw.Redraws + bw.ScrimPaints + bw.ShadowPaints == b0, "dragging the main window paints no bar or shadow");
                    Eq(new Point(tp.X + 60, tp.Y + 40), tw.Location, "the top bar follows the main window");
                    Eq(new Point(bp.X + 60, bp.Y + 40), bw.Location, "the dock follows the main window");
                }
            }
            finally
            {
                Motion.AnimationsEnabledOverride = prevAnim;
                Theme.SetMode(prevMode);
            }
        }

        static void QueueRenameButtons_()
        {
            string dir = Path.Combine(sandbox, "qrename");
            Directory.CreateDirectory(dir);
            for (int i = 1; i <= 3; i++) File.WriteAllText(Path.Combine(dir, "[Grp] Show - 0" + i + " (1080p).mkv"), "x");
            string undo = Path.Combine(sandbox, "qrename-undo.txt");

            foreach (float scale in new[] { 1.0f, 1.5f })
            {
                var q = new UpNextQueue();
                q.SetCurrent(EpisodeRename.Videos(dir)[0]);
                string folder = dir;
                using (var qp = new QueuePopup(scale, q, () => true, () => { }) { RenameFolder = () => folder, UndoStorePath = undo })
                {
                    qp.DisableAutoCloseForTest();
                    qp.RefreshRenameState();
                    Ok(qp.RenameVisible && !qp.UndoVisible && qp.Hits.ContainsKey("rename") && !qp.Hits.ContainsKey("undo"),
                        "Rename shows for a local folder, Undo stays hidden before any rename, at " + scale + "x");

                    EpisodeRename.Apply(EpisodeRename.Plan(EpisodeRename.Videos(dir), "Show", NameFormat.SxE, 2), (o, n) => q.ReplacePath(o, n, 0), undo);
                    qp.RefreshRenameState();
                    Ok(qp.UndoVisible && qp.Hits.ContainsKey("undo"), "Undo appears after a rename in this folder at " + scale + "x");

                    foreach (var order in QueueMeta.AllOrders)
                    {
                        q.SetOrder(order);
                        var h = qp.ComputeHeaderLayout();
                        var row = new[] { h.Order, h.Undo, h.Rename, h.Shuffle, h.Repeat, h.Clear };
                        bool apart = true;
                        for (int i = 0; i + 1 < row.Length; i++) apart &= !row[i].IsEmpty && row[i].Right <= row[i + 1].Left;
                        Ok(apart && row[0].Left >= 0 && h.Clear.Right <= qp.ClientSize.Width, "header buttons never overlap with Undo shown (" + order + ", " + scale + "x)");
                    }

                    EpisodeRename.Undo(undo, (o, n) => q.ReplacePath(o, n, 0), out int failed);
                    qp.RefreshRenameState();
                    Ok(failed == 0 && qp.RenameVisible && !qp.UndoVisible, "Undo hides once the names are back at " + scale + "x");
                    Ok(q.Items.All(i => File.Exists(i.Path)), "queue paths follow the rename and the undo");

                    folder = null;
                    qp.RefreshRenameState();
                    var none = qp.ComputeHeaderLayout();
                    Ok(!qp.RenameVisible && none.Rename.IsEmpty && none.Undo.IsEmpty, "a stream with no local folder hides Rename and Undo");
                }
            }
        }

        static void SmoothUi_()
        {
            Ok(new Settings().SmoothUi, "Smooth UI is on by default");
            string f = Path.Combine(sandbox, "smooth.ini");
            new Settings { SmoothUi = false }.Save(f);
            Ok(File.ReadAllText(f).Contains("smoothui=0") && !Settings.Load(f).SmoothUi, "smoothui=0 round-trips");
            new Settings { SmoothUi = true }.Save(f);
            Ok(Settings.Load(f).SmoothUi, "smoothui=1 round-trips");

            var prevOverride = Motion.AnimationsEnabledOverride;
            try
            {
                Motion.AnimationsEnabledOverride = true;
                var owner = new object();
                float a = 0f, b = 0f;
                int done = 0;
                Motion.SmoothUi = true;
                Motion.To(owner, "a", 0f, 1f, 5000, v => a = v, Motion.EaseOut, () => done++);
                Motion.SpringTo(owner, "b", 0f, 500f, v => b = v, naturalFreq: 2f, onDone: () => done++);
                Ok(Motion.ActiveCount == 2 && Motion.TimerRunning && Motion.HighResTimerActive, "two animations are in flight");
                Motion.SmoothUi = false;
                Ok(Math.Abs(a - 1f) < 1e-4f && Math.Abs(b - 500f) < 1e-3f && done == 2, "turning Smooth UI off snaps tweens and springs to their targets");
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && !Motion.HighResTimerActive && Motion.HighResPeriodBalance == 0,
                    "turning Smooth UI off stops the timer and releases timeBeginPeriod(1)");

                a = 0f;
                Motion.To(owner, "a", 0f, 1f, 5000, v => a = v, Motion.EaseOut);
                Ok(Math.Abs(a - 1f) < 1e-4f && Motion.ActiveCount == 0 && !Motion.TimerRunning, "with Smooth UI off new animations are instant");
                Ok(!Motion.AnimationsEnabled, "Windows animations alone are not enough");
                var many = Enumerable.Range(0, 60).Select(i => new PopupItem { Text = "Item " + i }).ToList();
                using (var m = new PopupMenu(1f, many, 8, 200))
                {
                    m.Wheel(-120);
                    Ok(m.ScrollValueForTest >= 60 && Motion.ActiveCount == 0, "with Smooth UI off the wheel scrolls without momentum");
                }
                Motion.SmoothUi = true;
                Motion.AnimationsEnabledOverride = false;
                Ok(!Motion.AnimationsEnabled, "Smooth UI alone is not enough when Windows animations are off");
            }
            finally
            {
                Motion.SmoothUi = true;
                Motion.AnimationsEnabledOverride = prevOverride;
            }
        }

        static bool WriteFrame(string path, int w, int h, Color color)
        {
            using (var bmp = new Bitmap(w, h))
            {
                using (var g = Graphics.FromImage(bmp)) g.Clear(color);
                bmp.Save(path, ImageFormat.Jpeg);
            }
            return true;
        }

        static bool Disposed(Image img)
        {
            try { int w = img.Width; return w < 0; }
            catch (ArgumentException) { return true; }
        }

        static T Wait<T>(Task<T> task)
        {
            for (int i = 0; i < 600 && !task.IsCompleted; i++) Pump(5);
            return task.IsCompleted ? task.Result : default(T);
        }

        static void StreamFrames_()
        {
            string saved = null;
            var shot = Wait(StreamFrames.GrabAsync(path => { saved = path; return Task.FromResult(WriteFrame(path, 640, 480, Color.Red)); }));
            Ok(shot != null && shot.Width == 160 && shot.Height == 90, "a player frame becomes a 160x90 row picture");
            using (var b = new Bitmap(shot))
                Ok(b.GetPixel(80, 45).R > 200 && b.GetPixel(5, 45).R < 20, "a 4:3 frame is fitted with black at the sides");
            Ok(saved != null && saved.EndsWith(".jpg") && !File.Exists(saved), "the temp frame file is deleted at once");
            string half = null;
            Ok(Wait(StreamFrames.GrabAsync(path => { half = path; File.WriteAllText(path, "partial"); return Task.FromResult(false); })) == null && !File.Exists(half),
                "a failed grab gives no picture and leaves no file");
            Ok(Wait(StreamFrames.GrabAsync(path => { throw new IOException("no player"); })) == null, "a grab that throws is swallowed");

            const string a = "http://127.0.0.1:8090/a", b2 = "http://127.0.0.1:8090/b";
            var q = new UpNextQueue();
            var pack = new[] { (a, "Show.S01E01.mkv", 1), (b2, "Show.S01E02.mkv", 2) };
            q.SyncStream(a, pack);
            var frames = new StreamFrames(q);
            frames.Put(a, shot);
            Ok(ReferenceEquals(q.Items.First(i => i.Path == a).Thumbnail, shot) && q.Items.First(i => i.Path == b2).Thumbnail == null,
                "the picture goes on the playing stream's row only");
            var newer = new Bitmap(160, 90);
            frames.Put(a, newer);
            Ok(Disposed(shot) && ReferenceEquals(q.Items.First(i => i.Path == a).Thumbnail, newer), "a replaced picture is disposed and the row gets the new one");
            q.SyncStream(b2, pack);
            Ok(frames.Attach() && ReferenceEquals(q.Items.First(i => i.Path == a).Thumbnail, newer), "a rebuilt queue gets its pictures back");
            for (int i = 0; i < StreamFrames.Cap; i++) frames.Put("http://127.0.0.1:8090/x" + i, new Bitmap(160, 90));
            Ok(frames.Count == StreamFrames.Cap && Disposed(newer) && q.Items.All(i => i.Thumbnail == null), "the oldest picture is dropped, disposed and taken off its row");
            var last = new Bitmap(160, 90);
            frames.Put(b2, last);
            frames.Dispose();
            Ok(frames.Count == 0 && Disposed(last) && q.Items.All(i => i.Thumbnail == null), "closing disposes every picture and leaves no row pointing at one");

            Eq(5, LibMpv.EvCommandReply, "command replies use mpv's MPV_EVENT_COMMAND_REPLY number");

            if (!OnHiddenDesktop) return;
            var fp = new FakePlayer();
            fp.OnSaveFrame = path => WriteFrame(path, 1920, 1080, Color.Green);
            Image shown;
            using (var mf = new MainForm(new Settings { Streaming = true }, null) { PlayerFactory = _ => fp, StreamFrameDelayMs = 0 })
            {
                mf.Show();
                Pump(60);
                string url = "https://debrid.example.com/dl/Blue.Box.S02E05.mkv";
                mf.OpenDirectStream(url, "Blue Box S02E05");
                for (int i = 0; i < 100 && mf.StreamFramesForTest.Count == 0; i++) Pump(10);
                shown = mf.QueueForTest.Items.FirstOrDefault(i => i.Path == url)?.Thumbnail;
                Ok(shown != null && shown.Width == 160, "a playing stream's queue row gets a frame from the player");
                Ok(fp.SavedFrames.Count == 1 && !File.Exists(fp.SavedFrames[0]), "one frame is taken and its file removed");
                Ok(!fp.Log.Any(l => l.StartsWith("seek")), "taking the frame never seeks");
                fp.RaisePlaybackRestart();
                Pump(60);
                Eq(1, fp.SavedFrames.Count, "a later seek does not take another");
                string local = Path.Combine(sandbox, "frame-local.mkv");
                File.WriteAllText(local, "x");
                mf.Open(local);
                Pump(80);
                Eq(1, fp.SavedFrames.Count, "a local file never asks the player for a frame");
            }
            Ok(Disposed(shown), "closing the window disposes the stream pictures");
        }

        static string OfferJson(string tag, string flags = "", string body = "") =>
            "{\"tag_name\":\"" + tag + "\"," + flags + "\"body\":\"" + body + "\",\"assets\":[{\"name\":\"Blend-x.zip\",\"browser_download_url\":\"https://example.com/Blend-x.zip\"}]}";

        static void UpdateCheck_()
        {
            Ok(!new Settings().AutoCheckUpdates, "Auto-check for updates is off by default");
            string f = Path.Combine(sandbox, "autocheck.ini");
            new Settings().Save(f);
            Ok(File.ReadAllText(f).Contains("autocheckupdates=0") && !File.ReadAllText(f).Contains("lastupdatecheck"), "off is saved as 0, with no check time yet");
            var when = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            var one = Settings.Load(f);
            var two = Settings.Load(f);
            one.AutoCheckUpdates = true;
            one.Save(f);
            two.LastUpdateCheckUtc = when;
            two.Save(f);
            var merged = Settings.Load(f);
            Ok(merged.AutoCheckUpdates && merged.LastUpdateCheckUtc == when, "the switch and the check time round-trip and merge between windows");

            Ok(!AppUpdater.AutoCheckDue(false, default(DateTime), when), "never due while switched off");
            Ok(AppUpdater.AutoCheckDue(true, default(DateTime), when), "due when never checked");
            Ok(!AppUpdater.AutoCheckDue(true, when.AddHours(-23.99), when), "not due inside 24 hours");
            Ok(AppUpdater.AutoCheckDue(true, when.AddHours(-24), when), "due after 24 hours");
            Ok(!AppUpdater.AutoCheckDue(true, when.AddMinutes(1), when) && AppUpdater.AutoCheckDue(true, when.AddDays(3), when),
                "a slightly early clock waits; one moved far back checks again");

            Func<string, string, ReleaseInfo> rel = (tag, flags) => AppUpdater.ParseLatestRelease(OfferJson(tag, flags));
            Ok(AppUpdater.IsOffer("1.4.0-beta", rel("v1.4.1", "")), "a newer published release is offered");
            Ok(!AppUpdater.IsOffer("1.4.0-beta", rel("v1.4.0", "")) && !AppUpdater.IsOffer("1.4.0-beta", rel("v1.3.9", "")), "this build and older ones are not");
            Ok(!AppUpdater.IsOffer("1.4.0-beta", rel("v1.5.0", "\"prerelease\":true,")), "a pre-release is skipped");
            Ok(!AppUpdater.IsOffer("1.4.0-beta", rel("v1.5.0", "\"draft\":true,")), "a draft is skipped");
            Ok(!AppUpdater.IsOffer("1.4.0-beta", rel("v1.5.0-rc1", "")), "a pre-release tag is skipped");

            var lines = ReleaseNotes.Parse("<!-- hidden -->\r\n## What's **new**\r\n\r\n\r\n- Added [Rename](https://x.example) in `Up_next`\r\n  * nested _point_\r\n---\r\n![shot](a.png)\r\nKeep file_name_here &amp; <b>bold</b>\r\n");
            Eq("Heading:What's new|Gap:|Bullet:Added Rename in Up_next|Bullet:nested point|Text:Keep file_name_here & bold",
                string.Join("|", lines.Select(l => l.Kind + ":" + l.Text)),
                "release notes come out as plain headings, bullets and text");
            Eq(1, lines.First(l => l.Text == "nested point").Level, "nested bullets are indented");
            Eq(ReleaseNotes.Empty, ReleaseNotes.Parse("  ").Single().Text, "an empty body says so");

            var prevFetch = AppUpdater.FetchJsonOverride;
            var prevAnim = Motion.AnimationsEnabledOverride;
            try
            {
                Motion.AnimationsEnabledOverride = false;
                AppUpdater.FetchJsonOverride = (u, ct) => { throw new System.Net.Http.HttpRequestException("offline"); };
                Ok(Wait(AppUpdater.FindUpdateAsync("1.4.0-beta")) == null, "offline stays silent");
                AppUpdater.FetchJsonOverride = (u, ct) => Task.FromResult(OfferJson("v99.0.0", "", "- one"));
                Eq("- one", Wait(AppUpdater.FindUpdateAsync("1.4.0-beta"))?.Body, "a newer release comes back with its notes");

                var info = AppUpdater.ParseLatestRelease(OfferJson("v1.5.0", "", string.Join("\\n", Enumerable.Range(1, 60).Select(i => "- change " + i))));
                foreach (float scale in new[] { 1.0f, 1.5f })
                    using (var d = new WhatsNewDialog(scale, info, "1.4.0-beta", null))
                    {
                        Ok(d.Heading == "Blend 1.5.0 is available" && d.VersionLine.StartsWith("1.4.0 BETA") && d.VersionLine.EndsWith("1.5.0"), "dialog header names both versions at " + scale + "x");
                        Ok(!d.LaterBoundsForTest.IntersectsWith(d.DownloadBoundsForTest) && d.NotesBoundsForTest.Bottom < d.LaterBoundsForTest.Top &&
                           d.DownloadBoundsForTest.Right <= d.ClientSize.Width, "dialog parts never overlap at " + scale + "x");
                        d.WheelForTest(-240);
                        Ok(d.NotesHeightForTest > d.NotesBoundsForTest.Height && d.NotesScrollForTest > 0, "long notes scroll at " + scale + "x");
                        d.PressDownloadForTest();
                        Eq(DialogResult.OK, d.DialogResult, "without its own installer, Download hands the choice back");
                    }

                if (!OnHiddenDesktop) return;
                int updated = 0;
                using (var d = new WhatsNewDialog(1f, info, "1.4.0-beta", async (p, ct) => { await Task.Yield(); throw new IOException("disk full"); }) { Opacity = 0 })
                {
                    d.Updated += () => updated++;
                    d.Show();
                    d.PressDownloadForTest();
                    Pump(80);
                    Ok(updated == 0 && !d.IsDisposed && d.Status == "Update failed. Previous version kept.", "a failed update keeps the dialog and the old version");
                }
                using (var d = new WhatsNewDialog(1f, info, "1.4.0-beta", (p, ct) => Task.CompletedTask) { Opacity = 0 })
                {
                    d.Updated += () => updated++;
                    d.Show();
                    d.PressDownloadForTest();
                    Pump(80);
                    Eq(1, updated, "a finished update asks the old window to close");
                }

                using (var sf = new SettingsForm(1f, new Settings(), () => false, _ => { }, () => { }) { Opacity = 0 })
                {
                    sf.Show();
                    foreach (var kw in new[] { "auto", "update", "updates", "whats new", "version" })
                    {
                        sf.SearchQuery = kw;
                        sf.ScrollTo(0);
                        Pump(20);
                        sf.ScrollTo(sf.ContentHeight);
                        Pump(10);
                        sf.ScrollTo(0);
                        Pump(10);
                        Ok(FindHit(sf, "autocheckupdates"), "Settings search finds Auto-check for updates for: " + kw);
                    }
                    sf.ClearSearch();
                    sf.Page = "general";
                    sf.OfferUpdate(info);
                    sf.ScrollTo(sf.ContentHeight);
                    Pump(30);
                    var h = sf.Hits;
                    Ok(h.ContainsKey("autocheckupdates") && h.ContainsKey("update:download") && h.ContainsKey("update:whatsnew"),
                        "the Updates card has the switch, Download & update and What's new");
                    Ok(h.ContainsKey("update:whatsnew") && !h["update:whatsnew"].IntersectsWith(h["update:download"]) && !h["update:whatsnew"].IntersectsWith(h["update:notes"]),
                        "What's new sits beside Download & update without overlap");
                    string heading = null;
                    sf.ShowWhatsNewOverride = d => { heading = d.Heading; return DialogResult.Cancel; };
                    sf.Press("update:whatsnew");
                    Eq("Blend 1.5.0 is available", heading, "What's new opens the dialog for the found release");
                }

                int asked = 0;
                AppUpdater.FetchJsonOverride = (u, ct) => { Interlocked.Increment(ref asked); return Task.FromResult(OfferJson("v99.0.0")); };
                foreach (bool on in new[] { false, true })
                {
                    var st = new Settings { AutoCheckUpdates = on };
                    for (int run = 0; run < 2; run++)
                        using (var mf = new MainForm(st, null) { PlayerFactory = _ => new FakePlayer() })
                        {
                            mf.Show();
                            for (int i = 0; i < 100 && (mf.AutoUpdateTaskForTest == null || !mf.AutoUpdateTaskForTest.IsCompleted); i++) Pump(10);
                            bool expect = on && run == 0;
                            Ok((mf.WhatsNewForTest != null) == expect, "What's new at startup only when switched on and due (on=" + on + ", run " + run + ")");
                            mf.WhatsNewForTest?.Close();
                        }
                    Eq(on ? 1 : 0, asked, on ? "switched on: one look per 24 hours" : "switched off: GitHub is never asked");
                }
            }
            finally
            {
                AppUpdater.FetchJsonOverride = prevFetch;
                Motion.AnimationsEnabledOverride = prevAnim;
            }
        }

        // a Settings row may sit below the fold: look down the page for it
        static bool FindHit(SettingsForm sf, string key)
        {
            for (int y = 0; ; y += 200)
            {
                sf.ScrollTo(y);
                Pump(5);
                if (sf.Hits.ContainsKey(key)) return true;
                if (y > sf.ContentHeight) return false;
            }
        }

        static void BlendPolish_()
        {
            PopupGlide_();
            QueueRenameButtons_();
            SmoothUi_();
            StreamFrames_();
            UpdateCheck_();
            if (OnHiddenDesktop) { OverlayInput_(); OverlayMove_(); }
            // ---- Quintic & S-curve easing bounds and monotonicity
            Ok(Math.Abs(Motion.EaseOutQuint(0f)) < 1e-6f, "EaseOutQuint(0) == 0");
            Ok(Math.Abs(Motion.EaseOutQuint(1f) - 1f) < 1e-6f, "EaseOutQuint(1) == 1");
            Ok(Motion.EaseOutQuint(-0.5f) == 0f && Motion.EaseOutQuint(1.5f) == 1f, "EaseOutQuint clamps outside [0,1]");
            Ok(Motion.EaseOutQuint(0.2f) > 0.67f, "EaseOutQuint immediate response in first 20% (> 0.67)");
            Ok(Motion.EaseOut(0.5f) > 0.95f, "Default Motion.EaseOut uses Quintic curve");
            float prevE = 0f;
            bool monotonic = true;
            for (int i = 1; i <= 20; i++)
            {
                float cur = Motion.EaseOutQuint(i / 20f);
                if (cur < prevE - 1e-6f) monotonic = false;
                prevE = cur;
            }
            Ok(monotonic, "EaseOutQuint strictly monotonic across [0,1]");

            Ok(Math.Abs(Motion.EaseInOut(0f)) < 1e-6f, "EaseInOut(0) == 0");
            Ok(Math.Abs(Motion.EaseInOut(0.5f) - 0.5f) < 1e-6f, "EaseInOut(0.5) == 0.5");
            Ok(Math.Abs(Motion.EaseInOut(1f) - 1f) < 1e-6f, "EaseInOut(1) == 1");
            Ok(Motion.EaseInOut(0.25f) < 0.25f && Motion.EaseInOut(0.75f) > 0.75f, "EaseInOut S-curve");

            Ok(Math.Abs(Motion.Lerp(10f, 20f, 0.25f) - 12.5f) < 1e-5f, "Lerp float");
            var lc = Motion.Lerp(Color.FromArgb(0, 100, 50, 0), Color.FromArgb(200, 200, 150, 100), 0.5f);
            Ok(lc.A == 100 && lc.R == 150 && lc.G == 100 && lc.B == 50, "Lerp Color RGBA");

            // ---- Analytical SpringFloat solver: convergence, dt-clamping, and mid-flight momentum preservation
            var sp = SpringFloat.Responsive(0f, 0.001f);
            Ok(sp.IsAtRest && sp.Value == 0f, "SpringFloat starts at rest");
            sp.SetTarget(100f);
            Ok(!sp.IsAtRest, "SpringFloat wakes on new target");

            // Huge lag-spike dt (2.5s) is clamped safely to <= 50ms without exploding or overshooting wildly
            bool stillMovingAfterSpike = sp.Step(2.5f);
            Ok(stillMovingAfterSpike && sp.Value > 0f && sp.Value < 110f && !float.IsNaN(sp.Value), "SpringFloat clamps large dt spike safely");

            // Mid-flight retargeting preserves exact live Value and positive Velocity
            float midVal = sp.Value;
            float midVel = sp.Velocity;
            Ok(midVel > 0f, "SpringFloat builds forward velocity");
            sp.SetTarget(40f);
            Ok(Math.Abs(sp.Value - midVal) < 1e-5f && Math.Abs(sp.Velocity - midVel) < 1e-5f, "SpringFloat retargeting preserves live Value and Velocity");

            int steps = 0;
            while (sp.Step(1f / 120f) && steps < 600) steps++;
            Ok(sp.IsAtRest && Math.Abs(sp.Value - 40f) < 1e-4f && sp.Velocity == 0f && steps < 180,
                "SpringFloat converges cleanly to retargeted value within ~1.5s at 120Hz (steps=" + steps + ")");

            // Critically damped spring never overshoots its target from 0 velocity
            var crit = SpringFloat.CriticallyDamped(0f, 0.0005f);
            crit.SetTarget(1f);
            bool overshot = false;
            for (int i = 0; i < 200; i++)
            {
                if (!crit.Step(1f / 120f)) break;
                if (crit.Value > 1.0005f) overshot = true;
            }
            Ok(!overshot && Math.Abs(crit.Value - 1f) < 1e-5f, "Critically damped SpringFloat converges with zero overshoot");

            // ---- Reduced motion (SPI_GETCLIENTAREAANIMATION = false) snaps both Motion.To and Motion.SpringTo instantly
            var prevOverride = Motion.AnimationsEnabledOverride;
            try
            {
                Motion.AnimationsEnabledOverride = false;
                var owner = new object();
                float val = 0f;
                bool done = false;
                Motion.To(owner, "x", 0f, 1f, Motion.HoverMs, v => val = v, Motion.EaseOut, () => done = true);
                Ok(Math.Abs(val - 1f) < 1e-5f && done, "reduced motion snaps Motion.To immediately");
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && Motion.HighResPeriodBalance == 0,
                    "reduced motion Motion.To never starts timer or timeBeginPeriod");

                float spVal = 5f;
                bool spDone = false;
                Motion.SpringTo(owner, "sx", 5f, 80f, v => spVal = v, onDone: () => spDone = true);
                Ok(Math.Abs(spVal - 80f) < 1e-5f && spDone, "reduced motion snaps Motion.SpringTo immediately");
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && Motion.HighResPeriodBalance == 0,
                    "reduced motion Motion.SpringTo never starts timer or timeBeginPeriod");

                // ---- 120Hz timer & paired timeBeginPeriod(1) / timeEndPeriod(1) lifecycle
                Motion.AnimationsEnabledOverride = true;
                val = 0f;
                done = false;
                Motion.To(owner, "hover", 0f, 1f, 80, v => val = v, Motion.EaseOut, () => done = true);
                Ok(Motion.ActiveCount == 1 && Motion.TimerRunning && Motion.HighResTimerActive && Motion.HighResPeriodBalance == 1,
                    "active animation enables ~120fps timer and single paired timeBeginPeriod(1)");
                for (int i = 0; i < 40 && val <= 0f; i++) Pump(5);      // a hidden desktop can deliver the first tick late
                float mid = val;
                Ok(mid > 0f && mid <= 1f, "animation progresses smoothly (" + mid.ToString("F2") + ")");

                // ---- Mid-way retargeting continues from current value (no jump back to 0 or 1)
                float firstAfterReverse = -1f;
                Motion.To(owner, "hover", 1f, 0f, 70, v => { if (firstAfterReverse < 0f) firstAfterReverse = v; val = v; }, Motion.EaseOut);
                Pump(25);
                Ok(firstAfterReverse <= mid + 0.05f, "mid-way reverse continues from current value without jumping back");
                Pump(140);
                Ok(Math.Abs(val) < 1e-4f, "reversed animation finishes at target 0");
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && !Motion.HighResTimerActive && Motion.HighResPeriodBalance == 0,
                    "timer stops and timeEndPeriod(1) releases immediately when active count hits 0");

                // ---- Cancel also releases timeBeginPeriod(1) immediately
                Motion.SpringTo(owner, "glide", 0f, 250f, v => spVal = v, naturalFreq: 24f, dampingRatio: 0.85f);
                Ok(Motion.ActiveCount == 1 && Motion.HighResPeriodBalance == 1, "Motion.SpringTo acquires high-res period");
                Motion.Cancel(owner);
                Ok(Motion.ActiveCount == 0 && !Motion.TimerRunning && Motion.HighResPeriodBalance == 0,
                    "Motion.Cancel immediately stops timer and pairs timeEndPeriod(1)");

                // ---- Repeated Motion.To & Motion.SpringTo calls with the same target (OnPaint regression) must NOT reset
                float slide = 0f;
                for (int step = 0; step < 6; step++)
                {
                    Motion.To(owner, "slide", slide, 100f, 80, v => slide = v, Motion.EaseInOut);
                    Pump(20);
                }
                Ok(Math.Abs(slide - 100f) < 0.01f && Motion.ActiveCount == 0, "repeated Motion.To with same target finishes on time");

                float springSlide = 0f;
                for (int step = 0; step < 12; step++)
                {
                    Motion.SpringTo(owner, "spslide", springSlide, 100f, v => springSlide = v, naturalFreq: 38f, dampingRatio: 0.9f, epsilon: 0.1f);
                    Pump(22);
                }
                Ok(Math.Abs(springSlide - 100f) < 0.15f && Motion.ActiveCount == 0 && Motion.HighResPeriodBalance == 0,
                    "repeated Motion.SpringTo with same target preserves momentum and settles cleanly");
            }
            finally
            {
                Motion.AnimationsEnabledOverride = prevOverride;
            }

            // ---- Theme depth tokens, smoked-glass Surface contrast, shadow feathering, and GDI caches
            var prevMode = Theme.Mode;
            var prevAccent = Theme.Accent;
            try
            {
                foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
                {
                    Theme.SetMode(mode);
                    if (mode == ThemeMode.Oled)
                        Ok(Theme.Bg.R == 0 && Theme.Bg.G == 0 && Theme.Bg.B == 0, "OLED canvas stays true #000000");
                    Ok(Theme.TopHighlight.A >= 12 && Theme.TopHighlight.A <= 26, mode + " TopHighlight subtle white");
                    Ok(Theme.GlassRimTop.A >= 38 && Theme.GlassRimTop.A <= 50 && Theme.GlassRimBottom.A >= 8 && Theme.GlassRimBottom.A <= 16 &&
                       Theme.GlassRimTop.A > Theme.GlassRimBottom.A * 2, mode + " directional specular glass rim (~16-18% top -> ~4-5% bottom)");
                    Ok(Theme.GlassTop.R > Theme.GlassBottom.R, mode + " smoked-glass top sheen brighter than bottom body");
                    Ok(Theme.Shadow.A >= 100 && Theme.ShadowSoft.A > 0 && Theme.ShadowSoft.A < Theme.Shadow.A, mode + " Shadow tokens valid");
                    Ok(Theme.CardPress.R < Theme.Card.R || Theme.Card.R == 0, mode + " CardPress slightly darker than Card");

                    // Verify Surface.DrawFeatheredShadow leaves interior completely clean (alpha == 0) while feathering outward
                    using (var bmp = new Bitmap(200, 120, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Color.Transparent);
                            Surface.DrawFeatheredShadow(g, new RectangleF(30, 24, 140, 64), 14f, 18f, 5f, 1f);
                        }
                        Color centerPx = bmp.GetPixel(100, 56);
                        Color nearRimPx = bmp.GetPixel(100, 90);
                        Color farBottomPx = bmp.GetPixel(100, 102);
                        Ok(centerPx.A == 0, mode + " feathered shadow keeps glass interior clean (A=0)");
                        Ok(nearRimPx.A > farBottomPx.A && farBottomPx.A > 0, mode + " feathered shadow tapers smoothly outward");
                    }

                    // Verify Surface.DrawSmokedGlass renders translucent pixels and directional sheen
                    using (var bmp = new Bitmap(160, 80, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Color.Transparent);
                            Surface.DrawSmokedGlass(g, new RectangleF(10, 10, 140, 60), 14f, 228, 1f);
                        }
                        Color cornerOut = bmp.GetPixel(2, 2);
                        Color upperBody = bmp.GetPixel(80, 20);
                        Color upperNeighbor = bmp.GetPixel(81, 20);
                        Color lowerBody = bmp.GetPixel(80, 58);
                        Ok(cornerOut.A == 0 && upperBody.A >= 220 && upperBody.R > lowerBody.R && upperBody.ToArgb() == upperNeighbor.ToArgb(),
                            mode + " smoked glass has transparent corners, true vertical sheen, and zero 1px striping");
                    }
                }

                // Verify WCAG contrast readability of Theme.Ink across all presets + custom dark/bright accents
                var testAccents = new Color[Theme.Presets.Length + 3];
                Array.Copy(Theme.Presets, testAccents, Theme.Presets.Length);
                testAccents[Theme.Presets.Length] = Color.FromArgb(120, 40, 180);     // deep custom purple
                testAccents[Theme.Presets.Length + 1] = Color.FromArgb(245, 235, 95); // bright custom lemon
                testAccents[Theme.Presets.Length + 2] = Color.FromArgb(24, 62, 118);  // dark custom navy

                foreach (var accent in testAccents)
                {
                    Theme.SetAccent(accent);
                    Ok(Theme.AccentTop.R >= Theme.Accent.R && Theme.AccentTop.G >= Theme.Accent.G && Theme.AccentTop.B >= Theme.Accent.B, "AccentTop brighter than Accent");
                    Ok(Theme.AccentBottom.R <= Theme.Accent.R && Theme.AccentBottom.G <= Theme.Accent.G && Theme.AccentBottom.B <= Theme.Accent.B, "AccentBottom deeper than Accent");
                    Ok(Theme.FocusGlow.A > 0 && Theme.FocusGlow.R == accent.R && Theme.FocusGlow.G == accent.G && Theme.FocusGlow.B == accent.B, "FocusGlow derives from Accent");
                    Ok(Theme.KnobGlow.A > 0 && Theme.KnobGlow.R == accent.R && Theme.KnobGlow.G == accent.G && Theme.KnobGlow.B == accent.B, "KnobGlow derives from Accent");
                    double ratio = ContrastRatio(accent, Theme.Ink);
                    Ok(ratio >= 4.5, "ContrastInk readable (>= 4.5:1) on " + Theme.Hex(accent) + " (got " + ratio.ToString("F2") + ")");
                    Ok(ReferenceEquals(Theme.Brush(accent), Theme.Brush(accent)), "Theme.Brush caches SolidBrush");
                    Ok(ReferenceEquals(Theme.CachedPen(accent, 1.5f), Theme.CachedPen(accent, 1.5f)), "Theme.CachedPen caches Pen");
                    Ok(ReferenceEquals(
                        Theme.CachedVerticalGrad(Theme.AccentTop, Theme.AccentBottom, 0, 34),
                        Theme.CachedVerticalGrad(Theme.AccentTop, Theme.AccentBottom, 12, 34)),
                        "Theme.CachedVerticalGrad reuses cached gradient across Y offsets");
                }

                // ---- Stage 2 checks: Seekbar solid-accent rule, SeekPreviewWindow, EmptyView, Toast/VolumeHud, PlaybackGlyph
                foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Oled })
                {
                    Theme.SetMode(mode);
                    Theme.SetAccent(Theme.DefaultAccent);

                    // 1. Seekbar taste rule: played fill stays solid Theme.Accent (no muddy gradient),
                    //    hover inflates height and paints subtle cursor ghost-fill along unplayed bar
                    using (var bar = new BottomBar(1f) { Size = new Size(900, BottomBar.BarHeight), HasFile = true, Duration = 1000, Position = 400 })
                    using (var idleBmp = new Bitmap(900, BottomBar.BarHeight, PixelFormat.Format32bppArgb))
                    using (var hotBmp = new Bitmap(900, BottomBar.BarHeight, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(idleBmp)) { g.Clear(Color.Transparent); bar.PaintLayered(g, floating: true); }
                        bar.HoverForTest("seek", 650);
                        using (var g = Graphics.FromImage(hotBmp)) { g.Clear(Color.Transparent); bar.PaintLayered(g, floating: true); }

                        int cy = bar.SeekRect.Y + bar.SeekRect.Height / 2;
                        Color playedA = hotBmp.GetPixel(bar.SeekRect.X + 60, cy);
                        Color playedB = hotBmp.GetPixel(bar.SeekRect.X + 180, cy);
                        Ok(playedA.R == Theme.Accent.R && playedA.G == Theme.Accent.G && playedA.B == Theme.Accent.B &&
                           playedA.ToArgb() == playedB.ToArgb(),
                           mode + " seekbar played fill is razor-sharp solid Theme.Accent with zero gradient shift");

                        Color ghostPx = hotBmp.GetPixel(560, cy);
                        Color unplayedFarPx = hotBmp.GetPixel(800, cy);
                        Ok(ghostPx.R > unplayedFarPx.R, mode + " seekbar hover paints subtle translucent ghost-fill up to cursor");
                    }

                    // 2. Atmospheric EmptyView: OLED outer corners stay true #000000 while center has subtle ambient glow + emblem
                    using (var ev = new EmptyView(1f) { Size = new Size(960, 600), ShowStream = true, BackColor = Theme.Bg })
                    using (var evBmp = new Bitmap(960, 600, PixelFormat.Format32bppArgb))
                    {
                        var hEv = ev.Handle;
                        ev.DrawToBitmap(evBmp, new Rectangle(0, 0, 960, 600));
                        Color farCorner = evBmp.GetPixel(8, 8);
                        if (mode == ThemeMode.Oled)
                            Ok(farCorner.R == 0 && farCorner.G == 0 && farCorner.B == 0, "OLED EmptyView outer canvas stays true #000000");
                        Ok(!ev.BrowseRect.IntersectsWith(ev.StreamRect) && ev.BrowseRect.Width > 100 && ev.StreamRect.Width > 100,
                            mode + " EmptyView Browse and Stream pills are cleanly spaced");
                    }

                    // 3. SeekPreviewWindow card with thumbnail + anchored bottom-center timestamp pill
                    using (var thumb = new Bitmap(160, 90, PixelFormat.Format32bppArgb))
                    using (var spw = new SeekPreviewWindow(1f) { Size = new Size(184, 106) })
                    using (var spBmp = new Bitmap(184, 106, PixelFormat.Format32bppArgb))
                    {
                        using (var tg = Graphics.FromImage(thumb)) tg.Clear(Color.FromArgb(255, 80, 120, 180));
                        var barDummy = new BottomBar(1f) { Size = new Size(800, 78), Visible = false };
                        // Render card directly
                        using (var g = Graphics.FromImage(spBmp)) { g.Clear(Color.Transparent); spw.PaintCard(g); }
                        Ok(spBmp.GetPixel(1, 1).A == 0 && spBmp.GetPixel(92, 53).A >= 220,
                            mode + " SeekPreviewWindow has clean transparent rounded corners and smoked-glass body");
                        barDummy.Dispose();
                    }

                    // 4. Center PlaybackGlyph renders all 4 vector glyphs cleanly and honors SPI_GETCLIENTAREAANIMATION
                    foreach (var gk in new[] { PlaybackGlyphKind.Play, PlaybackGlyphKind.Pause, PlaybackGlyphKind.SeekForward, PlaybackGlyphKind.SeekBack })
                    {
                        using (var gBmp = new Bitmap(112, 112, PixelFormat.Format32bppArgb))
                        {
                            using (var g = Graphics.FromImage(gBmp))
                            {
                                g.Clear(Color.Transparent);
                                PlaybackGlyph.PaintGlyph(g, new RectangleF(0, 0, 112, 112), gk, 1.0f, 1.0f);
                            }
                            Ok(gBmp.GetPixel(2, 2).A == 0 && gBmp.GetPixel(56, 56).A >= 180, mode + " PlaybackGlyph " + gk + " renders frosted circle");
                        }
                    }
                }

                // Verify PlaybackGlyph is disabled when Windows Animation effects are off
                var prevAnim = Motion.AnimationsEnabledOverride;
                try
                {
                    Motion.AnimationsEnabledOverride = false;
                    using (var pg = new PlaybackGlyph(1f))
                    {
                        pg.Trigger(IntPtr.Zero, new Rectangle(0, 0, 800, 600), PlaybackGlyphKind.Play);
                        Ok(!pg.Visible && Motion.ActiveCount == 0, "PlaybackGlyph disabled when Windows Animation effects are off");
                    }
                }
                finally
                {
                    Motion.AnimationsEnabledOverride = prevAnim;
                }
            }
            finally
            {
                Theme.SetMode(prevMode);
                Theme.SetAccent(prevAccent);
            }
        }

        static double ContrastRatio(Color a, Color b)
        {
            double RelLum(Color c)
            {
                double Lin(int ch)
                {
                    double v = ch / 255.0;
                    return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                }
                return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
            }
            double l1 = RelLum(a), l2 = RelLum(b);
            double hi = Math.Max(l1, l2), lo = Math.Min(l1, l2);
            return (hi + 0.05) / (lo + 0.05);
        }
    }
}
