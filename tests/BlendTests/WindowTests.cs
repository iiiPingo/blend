using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // Checks that need real windows. They only ever run on DeskRun's hidden desktop, with a stand-in player and a
    // stand-in clipboard (the clipboard is shared with the real desktop, so tests must never touch it).
    static partial class Test
    {
        [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(int threadId);
        [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder info, int length, out int needed);

        static bool OnHiddenDesktop
        {
            get
            {
                var name = new StringBuilder(256);
                return GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2 /* UOI_NAME */, name, 512, out _) && name.ToString().StartsWith("BlendTest-");
            }
        }

        static void Pump(int ms)
        {
            var w = Stopwatch.StartNew();
            do { Application.DoEvents(); Thread.Sleep(5); } while (w.ElapsedMilliseconds < ms);
        }

        // a child window owned by another thread, standing in for mpv's
        sealed class ForeignChild : IDisposable
        {
            public IntPtr Handle;
            readonly Thread thread;
            ApplicationContext loop;
            Control sync;

            public ForeignChild(IntPtr parent, Size size)
            {
                var ready = new ManualResetEvent(false);
                thread = new Thread(() =>
                {
                    var w = new NativeWindow();
                    w.CreateHandle(new CreateParams { ClassName = "STATIC", Parent = parent, Style = 0x40000000 | 0x10000000 | 0x100 /* child, visible, notify */, Width = size.Width, Height = size.Height });
                    sync = new Control(); var _ = sync.Handle;
                    Handle = w.Handle;
                    loop = new ApplicationContext();
                    ready.Set();
                    Application.Run(loop);
                    w.DestroyHandle();
                    sync.Dispose();
                }) { IsBackground = true };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                // creating a child talks to the parent's thread: keep pumping while it happens
                var wait = Stopwatch.StartNew();
                while (!ready.WaitOne(5) && wait.ElapsedMilliseconds < 5000) Application.DoEvents();
            }

            public void Dispose()
            {
                sync?.BeginInvoke((Action)(() => loop.ExitThread()));
                var wait = Stopwatch.StartNew();
                while (!thread.Join(5) && wait.ElapsedMilliseconds < 5000) Application.DoEvents();
            }
        }

        static void VideoInput_()
        {
            using (var f = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(100, 100, 400, 300) })
            {
                var v = new VideoHost { Dock = DockStyle.Fill };
                f.Controls.Add(v);
                f.Show();
                Pump(50);
                using (var child = new ForeignChild(v.Handle, v.Size))
                {
                    var middle = v.PointToScreen(new Point(200, 150));
                    Ok(child.Handle != IntPtr.Zero, "made a stand-in for mpv's window");
                    Pump(100);
                    Ok(!Native.IsWindowEnabled(child.Handle), "a new video child is switched off for input at once");
                    Native.EnableWindow(child.Handle, true);
                    Eq(child.Handle, Native.WindowFromPoint(middle), "(an enabled child would take the mouse)");
                    Eq(1, v.PassThrough(), "pass-through switches it off again");
                    Eq(v.Handle, Native.WindowFromPoint(middle), "so the mouse reaches Blend's video panel");
                    Eq(0, v.PassThrough(), "nothing left to do");
                }
            }
        }

        static void Window_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            Theme.SetMode(ThemeMode.Dark);
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680) };
            var fake = new FakePlayer();
            Size copied = Size.Empty;
            var mouse = new Point(-4000, -4000);          // a stand-in mouse: the real one is never read or moved
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => { copied = b.Size; return true; }, CursorSource = () => mouse };
            // moving the stand-in over the middle of the video brings the bars up
            void Wake() { var c = f.RectangleToScreen(f.ClientRectangle); var mid = new Point(c.X + c.Width / 2, c.Y + c.Height / 2); mouse = mid; Pump(80); mouse = new Point(mid.X + 6, mid.Y); Pump(130); }
            bool Both() => f.TopWindowForTest.Wanted && f.BarWindowForTest.Wanted;
            bool Neither() => !f.TopWindowForTest.Wanted && !f.BarWindowForTest.Wanted;
            try
            {
                f.Show();
                Pump(200);
                var start = f.Bounds;
                Eq(new Rectangle(120, 90, 1100, 680), start, "opens where it was");
                var client = f.RectangleToScreen(f.ClientRectangle);
                Eq(start.Y, client.Y, "no Windows title bar: the video starts at the window's top");
                Ok(client.X == start.X + Native.FrameX && client.Right == start.Right - Native.FrameX && client.Bottom == start.Bottom - Native.FrameY, "resize edges kept on the sides and bottom: " + client);
                Ok(fake.Get("sub-ass-override") == "no" && fake.Get("alang") == "", "player starts with .ASS protected");

                Ok(Neither(), "startup: nothing over the window until the mouse moves");
                mouse = new Point(client.X + 300, client.Y + 200); Pump(1400);
                Ok(Neither(), "a mouse that only sits there shows nothing");
                Wake();
                Ok(Both(), "moving over the window shows both bars");
                MainForm.OverlayLayout(client, f.DeviceDpi / 96f, out var top, out var bottom);
                Eq(top, f.TopWindowForTest.Bounds, "top bar sits over the video's top");
                Eq(bottom, f.BarWindowForTest.Bounds, "bottom bar floats over the video's bottom");
                Ok(f.TopWindowForTest.Owner == f && f.BarWindowForTest.Owner == f, "the bars belong to the window");

                // ---------------- opening, with subtitles dropped alongside
                fake.Log.Clear();
                f.OpenFiles(new[] { @"C:\v\ep1.srt", @"C:\v\ep1.mkv" });
                Pump(50);
                string log = string.Join(";", fake.Log);
                Ok(log.IndexOf("set audio-delay=0") >= 0 && log.IndexOf("set sub-delay=0") >= 0 && log.IndexOf("set video-rotate=0") >= 0, "each video starts without old sync or rotation");
                Ok(log.IndexOf(@"load C:\v\ep1.mkv") >= 0 && log.IndexOf(@"sub-add C:\v\ep1.srt select") > log.IndexOf("load "), "video first, then its subtitles");
                fake.Log.Clear();
                f.OpenFiles(new[] { @"C:\v\more.ass" });
                Ok(fake.Log.Contains(@"sub-add C:\v\more.ass select") && !fake.Log.Any(l => l.StartsWith("load ")), "dropping a subtitle keeps the video");

                fake.State.Duration = 1440; fake.State.Position = 20; fake.State.Paused = false;
                fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "audio", Lang = "jpn", Codec = "aac", Selected = true });
                fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "sub", Lang = "eng", Codec = "ass", Selected = true });
                st.Subs.Position = 130;
                fake.Raise();
                Eq("100", fake.Get("sub-pos"), "an .ASS track keeps its own position");
                fake.State.Tracks[1].Codec = "subrip";
                fake.Raise();
                Eq("130", fake.Get("sub-pos"), "switching to .srt applies the chosen position");
                Ok(f.TopForTest.Title != null || f.Text.Contains("ep1"), "file name shown");

                // ---------------- shortcuts
                string Key(Keys k) { fake.Log.Clear(); bool took = f.HandleKey(k); return took ? string.Join(";", fake.Log) : "(ignored)"; }
                Eq("cycle pause", Key(Keys.Space), "Space");
                Eq("seek -5 relative+exact", Key(Keys.Left), "Left");
                Eq("seek 5 relative+exact", Key(Keys.Right), "Right");
                Eq("seek -30 relative+exact", Key(Keys.Shift | Keys.Left), "Shift+Left");
                Eq("seek 30 relative+exact", Key(Keys.Shift | Keys.Right), "Shift+Right");
                Eq("seek -30 relative+exact", Key(Keys.J), "J");
                Eq("seek 30 relative+exact", Key(Keys.L), "L");
                Eq("seek 85 relative+exact", Key(Keys.PageDown), "PageDown without chapters: +85s");
                Eq("seek -85 relative+exact", Key(Keys.PageUp), "PageUp without chapters");
                fake.State.Chapters.AddRange(new double[] { 0, 110, 700 });
                Eq("seek 110 absolute+exact", Key(Keys.Tab), "Tab: next chapter");
                Eq("seek 110 absolute+exact", Key(Keys.PageDown), "PageDown: next chapter");
                Eq("seek 0 absolute+exact", Key(Keys.PageUp), "PageUp: previous chapter");
                Eq("frame-step", Key(Keys.OemPeriod), "frame forward");
                Eq("frame-back-step", Key(Keys.Oemcomma), "frame back");
                Eq("add volume 5", Key(Keys.Up), "volume up");
                Eq("add volume -5", Key(Keys.Down), "volume down");
                Eq("(ignored)", Key(Keys.W), "other keys left alone");
                Eq("(ignored)", Key(Keys.Escape), "Esc does nothing in a window");
                Eq("seek 110 absolute+exact", Key(Keys.S), "S: skip intro goes to the next chapter");
                Ok(!f.BarForTest.Shows("skip"), "no Skip intro button unless Settings turns it on");
                Ok(f.MorePage((rows, keep) => { }).Any(i => i.Text == "Skip intro" && i.Detail == "S"), "More still offers it, with its key");
                st.ShowSkip = true; f.ApplySettingsForTest();
                fake.Log.Clear();
                f.BarForTest.Press("skip");
                Eq("seek 110 absolute+exact", string.Join(";", fake.Log), "Skip intro button");
                st.Shortcuts.Assign("skipintro", Keys.Q);
                Eq("seek 110 absolute+exact", Key(Keys.Q), "a rebound key works at once");
                Eq("(ignored)", Key(Keys.S), "and the old one lets go");
                st.Shortcuts.Reset();
                fake.State.Chapters.Clear();
                st.SkipSeconds = 70;
                Eq("seek 70 relative+exact", Key(Keys.S), "no chapters: the skip length from Settings");
                st.SkipSeconds = 85;

                fake.Frame = Solid(320, 180, 1, 2, 3);
                f.HandleKey(Keys.Control | Keys.C);
                var wait = Stopwatch.StartNew();
                while (copied.IsEmpty && wait.ElapsedMilliseconds < 3000) Pump(20);
                Eq(new Size(320, 180), copied, "Ctrl+C copies the frame");
                Eq("video", fake.LastScreenshotMode, "clean frame, no subtitles");

                // ---------------- mouse on the video
                Pump(400);
                fake.Log.Clear();
                f.VideoDownForTest(MouseButtons.Left, 1); f.VideoUpForTest(MouseButtons.Left);
                Pump(450);
                Eq(1, fake.Log.Count(l => l == "cycle pause"), "click on the video pauses");
                fake.State.Speed = 1;
                fake.Log.Clear();
                f.VideoDownForTest(MouseButtons.Left, 1);
                Pump(550);
                Eq("2", fake.Get("speed"), "holding the video plays at 2x");
                f.VideoUpForTest(MouseButtons.Left);
                Pump(350);
                Ok(fake.Get("speed") == "1" && !fake.Log.Contains("cycle pause"), "release snaps back without pausing");
                f.VideoDownForTest(MouseButtons.XButton1, 1);
                Eq("2", fake.Get("speed"), "side button: 2x");
                f.VideoUpForTest(MouseButtons.XButton1);
                Eq("1", fake.Get("speed"), "side button released");
                st.Hold2x = false; f.ApplySettingsForTest();
                f.VideoDownForTest(MouseButtons.XButton2, 1);
                Eq("1", fake.Get("speed"), "turned off in Settings");
                f.VideoUpForTest(MouseButtons.XButton2);
                st.Hold2x = true; f.ApplySettingsForTest();

                // ---------------- fullscreen, maximize, minimize
                var screen = Screen.FromControl(f).Bounds;
                var work = Screen.FromControl(f).WorkingArea;
                fake.Log.Clear();
                f.VideoDownForTest(MouseButtons.Left, 1); f.VideoUpForTest(MouseButtons.Left);
                f.VideoDownForTest(MouseButtons.Left, 2); f.VideoUpForTest(MouseButtons.Left);
                Pump(450);
                Ok(f.FullscreenForTest && !fake.Log.Contains("cycle pause"), "double click: fullscreen, without pausing");
                Eq(screen, f.Bounds, "fullscreen covers the screen");
                Eq(screen, f.RectangleToScreen(f.ClientRectangle), "with no frame at all");
                Eq(screen.Width, f.TopWindowForTest.Width, "the bars follow");
                Ok(f.HandleKey(Keys.Escape), "Esc leaves fullscreen");
                Pump(100);
                Eq(start, f.Bounds, "back to the same window");
                f.HandleKey(Keys.F); Pump(60); f.HandleKey(Keys.F); Pump(60);
                Eq(start, f.Bounds, "F in and out keeps the size");

                for (int i = 0; i < 3; i++) { f.WindowState = FormWindowState.Minimized; Pump(60); f.WindowState = FormWindowState.Normal; Pump(60); }
                Eq(start, f.Bounds, "minimize and restore never grows the window");
                f.ToggleMaximizeForTest(); Pump(100);
                var max = f.RectangleToScreen(f.ClientRectangle);
                Eq(work, max, "maximized: the video fills the work area exactly");
                f.WindowState = FormWindowState.Minimized; Pump(60);
                f.WindowState = FormWindowState.Maximized; Pump(60);
                Eq(work, f.RectangleToScreen(f.ClientRectangle), "still right after minimizing");
                f.HandleKey(Keys.F); Pump(100);
                Eq(screen, f.RectangleToScreen(f.ClientRectangle), "fullscreen from maximized");
                f.HandleKey(Keys.F); Pump(100);
                Ok(f.WindowState == FormWindowState.Maximized, "and back to maximized");
                f.ToggleMaximizeForTest(); Pump(100);
                Eq(start, f.Bounds, "restore gives the old window back");

                // ---------------- Pin: mini-player and keep on top
                f.SetPinForTest(true, true); Pump(150);
                Ok(f.TopMost && f.MiniForTest && f.TopForTest.Pinned, "Pin: mini-player on top");
                Ok(f.Width < start.Width / 2 + 100 && work.Contains(f.Bounds), "small, in a corner of the screen: " + f.Bounds);
                var mini = f.Bounds;
                Ok(f.BarWindowForTest.Bounds.Width <= f.Width && !f.BarForTest.Shows("compare"), "the bar slims down");
                var more = f.MorePage((rows, keep) => { });
                Ok(more.Any(i => i.Text == "Anime4K") && more.Any(i => i.Text == "Copy frame"), "what no longer fits is in More");
                f.SetPinForTest(true, false); Pump(100);
                Ok(f.TopMost && !f.MiniForTest && f.Bounds == start, "keep on top at full size");
                f.SetPinForTest(false, false); Pump(100);
                Ok(!f.TopMost && !f.TopForTest.Pinned, "unpinned");

                // ---------------- popups
                Wake();
                f.BarForTest.Press("speed"); Pump(50);
                var menu = PopupMenu.Current;
                Ok(menu != null, "Speed popup opens");
                menu.DisableAutoCloseForTest();
                Ok(menu.Owner == f && menu.Bottom <= f.BarWindowForTest.Bottom, "above the bar, owned by the window");
                menu.ActivateForTest(menu.ItemsForTest.ToList().FindIndex(i => i.Text == "1.5x"));
                Ok(fake.Get("speed") == "1.5" && PopupMenu.Current == null, "picking a speed applies it and closes");

                f.BarForTest.Press("subs"); Pump(50);
                menu = PopupMenu.Current; menu.DisableAutoCloseForTest();
                int Row(string text) => menu.ItemsForTest.ToList().FindIndex(i => i.Text == text);
                Ok(Row("Off") >= 0 && Row("English") >= 0 && Row("Load a subtitle file...") >= 0 && Row("Subtitle sync") >= 0, "subtitle tracks, loading and sync");
                menu.ItemsForTest[Row("Subtitle sync")].Plus(); menu.ItemsForTest[Row("Subtitle sync")].Plus();
                Eq("0.2", fake.Get("sub-delay"), "+0.1s twice");
                menu.ItemsForTest[Row("Subtitle sync")].Reset();
                Eq("0", fake.Get("sub-delay"), "sync reset");
                menu.ActivateForTest(Row("Style")); Pump(30);
                Ok(Row("Force style on .ASS") >= 0 && !menu.ItemsForTest[Row("Force style on .ASS")].On(), "style page, Force style off by default");
                menu.ItemsForTest[Row("Size")].SetNumber(60);
                Eq("60", fake.Get("sub-font-size"), "size applies live");
                menu.ItemsForTest[Row("Text colour")].Pick(Subtitles.TextColors[1]);
                Eq("#FFE96B", fake.Get("sub-color"), "colour applies live");
                menu.ActivateForTest(Row("Background box"));
                Eq("background-box", fake.Get("sub-border-style"), "box applies live");
                menu.ActivateForTest(Row("Force style on .ASS"));
                Eq("force", fake.Get("sub-ass-override"), "Force style on .ASS");
                menu.ActivateForTest(Row("Reset style"));
                Ok(st.Subs.IsDefault && fake.Get("sub-ass-override") == "no" && fake.Get("sub-font-size") == "44", "one-click reset");
                menu.ActivateForTest(Row("Font")); Pump(30);
                Ok(menu.ItemsForTest.Count > 5 && Row("Default") >= 0, "font picker lists installed fonts");
                menu.ActivateForTest(Row("Arial"));
                Ok(fake.Get("sub-font") == "Arial" && !menu.IsDisposed, "a font applies and the list stays");
                PopupMenu.CloseCurrent(); Pump(700);
                Eq("Arial", Settings.Load().Subs.Font, "style saved");

                f.BarForTest.Press("audio"); Pump(50);
                menu = PopupMenu.Current; menu.DisableAutoCloseForTest();
                menu.ItemsForTest[Row("Audio sync")].Minus();
                Eq("-0.05", fake.Get("audio-delay"), "audio sync -50ms");
                PopupMenu.CloseCurrent(); Pump(300);
                f.BarForTest.Press("more"); Pump(50);
                menu = PopupMenu.Current; menu.DisableAutoCloseForTest();
                menu.ActivateForTest(Row("Rotate 90°"));
                Eq("90", fake.Get("video-rotate"), "quick rotate");
                menu.ActivateForTest(Row("Rotate 90°")); menu.ActivateForTest(Row("Rotate 90°")); menu.ActivateForTest(Row("Rotate 90°"));
                Eq("0", fake.Get("video-rotate"), "four turns come back round");
                // a click on the video only dismisses a popup
                fake.Log.Clear();
                f.VideoDownForTest(MouseButtons.Left, 1); f.VideoUpForTest(MouseButtons.Left); Pump(450);
                Ok(PopupMenu.Current == null && !fake.Log.Contains("cycle pause"), "clicking away closes the popup without pausing");

                // ---------------- auto-hide: only the mouse brings the bars
                fake.State.Paused = false; fake.State.Speed = 1; fake.Raise();
                Wake();
                Ok(Both(), "mouse moving: bars up");
                Pump(1600);
                Ok(Neither(), "gone a second after it rests, playing");
                Ok(!f.BarWindowForTest.Visible && !f.TopWindowForTest.Visible, "and nothing left over the video");
                Ok(f.VideoForTest.Cursor != Cursors.Default, "the pointer goes with them");
                f.HandleKey(Keys.Right); Pump(150);
                Ok(Neither(), "keys don't bring them up");
                fake.State.Paused = true; fake.Raise();
                Wake();
                Ok(Both() && f.VideoForTest.Cursor == Cursors.Default, "moving brings bars and pointer back");
                Pump(1600);
                Ok(Neither() && f.VideoForTest.Cursor != Cursors.Default, "paused: they leave just the same");
                Wake();
                mouse = new Point(-4000, -4000); Pump(120);
                Ok(Neither(), "the mouse leaving Blend hides them right away");
                Wake();
                var onBar = f.BarWindowForTest.Bounds;
                mouse = new Point(onBar.X + onBar.Width / 2, onBar.Y + 8); Pump(1600);
                Ok(Both(), "resting on a bar keeps them");
                f.BarForTest.Press("speed"); Pump(60);
                PopupMenu.Current.DisableAutoCloseForTest();
                mouse = new Point(onBar.X + 20, onBar.Y - 200); Pump(1600);
                Ok(Both(), "an open popup keeps them");
                PopupMenu.CloseCurrent(); Pump(1600);
                Ok(Neither(), "closed, and resting: gone");
                st.HideDelay = 3; f.ApplySettingsForTest();
                Wake(); Pump(1600);
                Ok(Both(), "a longer delay from Settings");
                st.HideDelay = 1; f.ApplySettingsForTest();
                Wake(); Pump(1600);

                // ---------------- the wheel: volume and its own small bar, without the control bars
                fake.Props["volume"] = "100"; fake.Props["mute"] = "no";
                fake.Log.Clear();
                f.WheelForTest(120);
                Eq("set volume=105", string.Join(";", fake.Log), "one notch up");
                Ok(f.VolumeHudForTest.Visible && f.VolumeHudForTest.Volume == 105, "the volume bar shows");
                Pump(100);
                Ok(Neither(), "without waking the control bars");
                st.ScrollStep = 20;
                f.WheelForTest(120); f.WheelForTest(120); f.WheelForTest(120);
                Eq("150", fake.Get("volume"), "the step from Settings, up to 150");
                f.WheelForTest(-120);
                Eq("130", fake.Get("volume"), "and down");
                fake.Props["mute"] = "yes";
                f.WheelForTest(120);
                Ok(fake.Get("mute") == "no" && !f.VolumeHudForTest.Muted, "scrolling up unmutes");
                st.ScrollStep = 5;
                Pump(2500);
                Ok(!f.VolumeHudForTest.Visible, "and the volume bar fades away");

                // ---------------- auto-skip with Undo
                fake.OnRefresh = () =>
                {
                    fake.State.Duration = 1440; fake.State.Position = 0; fake.State.Paused = false;
                    fake.State.Chapters.Clear(); fake.State.Chapters.AddRange(new double[] { 0, 120, 210, 1300, 1390 });
                    fake.State.ChapterTitles.Clear(); fake.State.ChapterTitles.AddRange(new[] { "Prologue", "Opening", "Part A", "Ending", "Preview" });
                };
                st.AutoSkipIntro = true;
                f.Open(@"C:\v\ep2.mkv"); Pump(50);
                fake.Log.Clear();
                fake.State.Position = 60; fake.Raise();
                Eq("", string.Join(";", fake.Log.Where(l => l.StartsWith("seek"))), "nothing before the intro");
                fake.State.Position = 120.4; fake.Raise(); Pump(60);
                Eq("seek 210 absolute+exact", string.Join(";", fake.Log.Where(l => l.StartsWith("seek"))), "the intro is skipped");
                var skipped = f.SkipToastForTest;
                Ok(skipped.Visible && skipped.Message == "Skipped intro" && skipped.ActionText == "Undo", "with a note offering Undo");
                fake.Log.Clear();
                skipped.Invoke_();
                Eq("seek 120.4 absolute+exact", string.Join(";", fake.Log), "Undo goes back");
                fake.Log.Clear();
                fake.State.Position = 120.6; fake.Raise();
                Ok(!fake.Log.Any(l => l.StartsWith("seek")), "and it is not skipped again");
                fake.State.Position = 1300.2; fake.Raise();
                Ok(!fake.Log.Any(l => l.StartsWith("seek")), "outro off: it plays");
                st.AutoSkipOutro = true; fake.Raise();
                Eq("seek 1439.5 absolute+exact", fake.Log.LastOrDefault(l => l.StartsWith("seek")), "outro and preview skip to the end");
                fake.State.Position = 150;
                Eq("seek 210 absolute+exact", Key(Keys.S), "S inside the intro leaves it");
                st.AutoSkipIntro = st.AutoSkipOutro = false;

                // ---------------- preferred tracks on every new video
                fake.OnRefresh = () =>
                {
                    fake.State.Tracks.Clear();
                    fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "audio", Lang = "eng", Default = true, Selected = true });
                    fake.State.Tracks.Add(new MediaTrack { Id = 2, Type = "audio", Lang = "jpn" });
                    fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "sub", Lang = "eng", Title = "Signs & Songs", Codec = "ass", Forced = true, Selected = true });
                    fake.State.Tracks.Add(new MediaTrack { Id = 2, Type = "sub", Lang = "eng", Title = "Full", Codec = "subrip" });
                    fake.State.Tracks.Add(new MediaTrack { Id = 3, Type = "sub", Lang = "eng", Title = "Full", Codec = "ass" });
                };
                st.Watch = WatchMode.Sub; f.ApplySettingsForTest();
                fake.Log.Clear();
                f.Open(@"C:\v\ep3.mkv"); Pump(50);
                log = string.Join(";", fake.Log);
                Ok(log.IndexOf("set sid=auto") < log.IndexOf("load ") && fake.Get("aid") == "2" && fake.Get("sid") == "3", "Sub: Japanese audio and full styled subtitles on load: " + log);
                st.Watch = WatchMode.Dub; f.ApplySettingsForTest();
                Ok(fake.Get("aid") == "1" && fake.Get("sid") == "1" && fake.Get("alang") == "eng,en", "switching to Dub applies to the open video");
                fake.Set("sid", "2");                     // picked by hand in the popup
                fake.Log.Clear();
                st.HideDelay = 1.5; f.ApplySettingsForTest(); st.HideDelay = 1; f.ApplySettingsForTest();
                Ok(!fake.Log.Any(l => l.StartsWith("set sid") || l.StartsWith("set aid")), "other settings leave a hand pick alone");
                fake.OnRefresh = null;
                st.Watch = WatchMode.Custom; f.ApplySettingsForTest();

                Theme.SetMode(ThemeMode.Oled); Theme.SetAccent(Theme.Presets[3]); f.ApplySettingsForTest(); Pump(60);
                Eq(Color.Black.ToArgb(), f.BackColor.ToArgb(), "OLED applies to the open window");
                Theme.SetMode(ThemeMode.Dark); Theme.SetAccent(Theme.DefaultAccent);

                // ---------------- closing remembers the full-size window, whatever state it is in
                f.SetPinForTest(true, true); Pump(100);
                f.HandleKey(Keys.F); Pump(60);
                f.Close(); Pump(100);
                var saved = Settings.Load();
                Eq(start, saved.Window, "remembers the full-size window");
                Ok(saved.KeepOnTop && saved.Mini && saved.MiniWindow.Width == mini.Width, "and that it was a mini-player: " + saved.MiniWindow);

                var again = new MainForm(saved, null) { PlayerFactory = h => new FakePlayer(), ClipboardSink = b => true };
                again.Show(); Pump(200);
                Ok(again.MiniForTest && again.TopMost && again.Bounds == saved.MiniWindow, "reopens as the mini-player");
                again.SetPinForTest(false, false); Pump(100);
                Eq(start, again.Bounds, "unpin goes back to full size");
                again.Close(); Pump(100);

                var big = new MainForm(new Settings { Window = new Rectangle(start.X, start.Y, -start.Width, -start.Height) }, null) { PlayerFactory = h => new FakePlayer(), ClipboardSink = b => true };
                big.Show(); Pump(200);
                Ok(big.WindowState == FormWindowState.Maximized && big.RectangleToScreen(big.ClientRectangle) == work, "reopens maximized");
                big.ToggleMaximizeForTest(); Pump(100);
                Eq(start, big.Bounds, "and restores to the size from before");
                big.ToggleMaximizeForTest(); Pump(60); big.ToggleMaximizeForTest(); Pump(60);
                Eq(start, big.Bounds, "again, unchanged");
                big.Close(); Pump(100);
            }
            finally
            {
                if (!f.IsDisposed) f.Dispose();
                PopupMenu.CloseCurrent();
                KeepAwake.SetOverride = null;
                Theme.SetMode(ThemeMode.Dark);
                Theme.SetAccent(Theme.DefaultAccent);
            }
        }
    }
}
