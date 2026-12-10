using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Blend
{
    // Reset speed, the queue popup staying open, the top bar's Edit video button and the picture sliders.
    static partial class Test
    {
        static void SpeedReset_()
        {
            var map = new ShortcutMap();
            var reset = ShortcutMap.Action("speedreset");
            Eq("Reset speed (1x)", reset?.Label, "the action exists with its label");
            Ok(reset != null && !reset.Editor, "it is a player shortcut");
            Eq("speedreset", map.Find(Keys.Control | Keys.D), "Ctrl+D resets the speed");
            Eq(1, ShortcutMap.Actions.Count(a => a.Defaults.Contains(Keys.Control | Keys.D)), "no other action starts out on Ctrl+D");
            Ok(!ShortcutMap.CanBind(Keys.Back), "Backspace stays unbindable (it clears and deletes)");

            string ini = Path.Combine(sandbox, "speedreset.ini");
            var st = new Settings();
            st.Shortcuts.Assign("speedreset", Keys.Shift | Keys.F9);
            st.Save(ini);
            Eq("speedreset", Settings.Load(ini).Shortcuts.Find(Keys.Shift | Keys.F9), "a rebound key survives settings.ini");

            using (var bar = new BottomBar(1f) { Width = 1100, HasFile = true, Shortcuts = new ShortcutMap() })
                Ok(bar.Tip("speed").Contains("Ctrl+D for 1x"), "the speed button's hint names the reset key");
        }

        static void QueueStayOpenLogic_()
        {
            Eq(QueuePopup.FocusLoss.Stay, QueuePopup.OnFocusLost(true, true, false), "focus still on the popup: stays");
            Eq(QueuePopup.FocusLoss.TakeBack, QueuePopup.OnFocusLost(false, true, true), "Blend took focus with the pointer on the popup: takes it back");
            Eq(QueuePopup.FocusLoss.Close, QueuePopup.OnFocusLost(false, true, false), "a click elsewhere on Blend: closes");
            Eq(QueuePopup.FocusLoss.Close, QueuePopup.OnFocusLost(false, false, true), "another app comes forward: closes");
            Eq(QueuePopup.FocusLoss.Close, QueuePopup.OnFocusLost(false, false, false), "a click outside: closes");
        }

        static void Call(object target, string method, params object[] args) =>
            target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, args);

        static void ClickAt(Control c, Point p, int clicks = 1)
        {
            Call(c, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, clicks, p.X, p.Y, 0));
            Call(c, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, clicks, p.X, p.Y, 0));
        }

        static Point Mid(Rectangle r) => new Point(r.X + r.Width / 2, r.Y + r.Height / 2);

        static void QueueStayOpen_()
        {
            var q = new UpNextQueue();
            var paths = Enumerable.Range(1, 5).Select(i => @"C:\stay\Ep 0" + i + ".mkv").ToArray();
            q.Sync(paths[0], paths);

            var pop = new QueuePopup(1f, q, () => true, () => { });
            var pointer = Point.Empty;
            pop.CursorSource = () => pointer;
            pop.ForegroundSource = () => IntPtr.Zero;        // a hidden desktop has no foreground window
            string played = null;
            pop.PlayVideo += p => played = p;
            pop.RemoveVideo += p => q.Remove(p);
            pop.OpenAt(null, new Rectangle(500, 600, 36, 36));
            pointer = new Point(pop.Left + 20, pop.Top + 20);
            Pump(60);
            bool Up() => !pop.IsClosingOrDisposed;

            ClickAt(pop, Mid(pop.Hits["autoplay"])); ClickAt(pop, Mid(pop.Hits["shuffle"])); ClickAt(pop, Mid(pop.Hits["repeat"])); Pump(30);
            Ok(Up(), "Auto-play, Shuffle and Repeat leave it open");
            ClickAt(pop, new Point(pop.Width / 2, 6)); pop.Wheel(-120); Pump(30);
            Ok(Up(), "empty space and scrolling leave it open");
            ClickAt(pop, Mid(pop.Hits["play:1"])); Pump(30);
            Ok(played != null && Up(), "picking a video plays it and leaves the popup open");

            // focus loss with the pointer on the popup, then away from it
            Call(pop, "OnDeactivate", EventArgs.Empty); Pump(40);
            Ok(Up(), "a stray focus loss under the pointer does not close it");

            // the Order dropdown
            ClickAt(pop, Mid(pop.Hits["order"])); Pump(60);
            var menu = pop.SubMenuForTest;
            Ok(menu != null && Up(), "the Order dropdown opens over a popup that stays");
            Call(pop, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, Mid(pop.Hits["order"]).X, Mid(pop.Hits["order"]).Y, 0));
            menu.CloseMenu(); Pump(30);                      // what the press's focus change does on a real desktop
            Call(pop, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, Mid(pop.Hits["order"]).X, Mid(pop.Hits["order"]).Y, 0));
            Pump(40);
            Ok(pop.SubMenuForTest == null && Up(), "a second click on Order puts the dropdown away without reopening it");
            System.Threading.Thread.Sleep(300);
            ClickAt(pop, Mid(pop.Hits["order"])); Pump(60);
            Ok(pop.SubMenuForTest != null, "a later click opens it again");
            pop.SubMenuForTest.ActivateForTest(1); Pump(80);
            Ok(pop.SubMenuForTest == null && Up(), "picking an order keeps the popup");

            // remove and clear never pull the popup out from under the pointer
            var before = pop.Bounds;
            ClickAt(pop, Mid(pop.Hits["del:2"])); Pump(30);
            Eq(4, q.Items.Count, "x removes the video");
            Eq(before, pop.Bounds, "and the popup keeps its place and height");
            ClickAt(pop, Mid(pop.Hits["clear"])); Pump(30);
            Ok(Up() && q.Items.Count == 0, "Clear empties it and leaves it open");
            Eq(before, pop.Bounds, "Clear keeps its place and height too");

            // a click outside
            pointer = new Point(pop.Left - 200, pop.Top - 200);
            Call(pop, "OnDeactivate", EventArgs.Empty); Pump(60);
            Ok(pop.IsClosingOrDisposed, "focus lost with the pointer outside closes it");

            var second = new QueuePopup(1f, q, () => true, () => { }) { ForegroundSource = () => IntPtr.Zero };
            second.OpenAt(null, new Rectangle(500, 600, 36, 36)); Pump(40);
            var esc = Message.Create(second.Handle, 0x0100, (IntPtr)(int)Keys.Escape, IntPtr.Zero);
            second.PreProcessMessage(ref esc); Pump(40);
            Ok(second.IsClosingOrDisposed, "Esc closes it");

            QueueStayOpenWindow();
        }

        static void QueueStayOpenWindow()
        {
            string dir = Path.Combine(sandbox, "staywin");
            Directory.CreateDirectory(dir);
            var files = Enumerable.Range(1, 3).Select(i => Path.Combine(dir, "Ep 0" + i + ".mkv")).ToArray();
            foreach (var p in files) File.WriteAllText(p, "x");
            File.Delete(Paths.Settings);
            var st = new Settings { HideDelay = 0.5, ResumePlayback = false, AutoPlayNext = false };
            var fake = new FakePlayer();
            var mouse = new Point(-4000, -4000);
            using (var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => mouse })
            {
                f.Show(); Pump(150);
                fake.State.Duration = 600; fake.State.VideoW = 1920; fake.State.VideoH = 1080;

                Ok(!f.HandleKey(Keys.Control | Keys.D) && !fake.Log.Contains("set speed=1"), "Reset speed does nothing without a video");

                f.Open(files[0]); fake.Raise(); Pump(80);
                fake.State.Speed = 1.75; f.BarForTest.Speed = 1.75; fake.Log.Clear();
                Ok(f.HandleKey(Keys.Control | Keys.D), "Ctrl+D is handled with a video open");
                Ok(fake.Log.Contains("set speed=1"), "speed goes back to 1x");
                Eq(1.0, f.BarForTest.Speed, "the bar's speed label follows");
                Eq("Speed 1x", f.NoteToastForTest.Message, "and a toast says so");
                f.HandleKey(Keys.D); f.HandleKey(Keys.D); f.HandleKey(Keys.Control | Keys.D); fake.Log.Clear();
                f.HandleKey(Keys.D);
                Ok(fake.Log.Contains("set speed=1.05"), "stepping starts over from 1x right after a reset");
                Ok(f.SpeedPage(null, null).Any(i => i.Text == "Normal" && i.Detail == "Ctrl+D"), "the speed popup shows the key");

                // Edit video on the top bar, nothing for it left on the bottom bar or its overflow
                int exports = 0;
                f.ExportOpener = () => exports++;
                Ok(f.TopForTest.Hits.ContainsKey("edit") && f.TopForTest.Tip("edit") == "Edit video", "the top bar has Edit video");
                Eq(f.TopForTest.Hits["settings"].Left - 2, f.TopForTest.Hits["edit"].Right, "right beside Settings");
                f.TopForTest.Press("edit"); Pump(40);
                Ok(f.EditModeForTest && exports == 0, "it opens the editor, not the export window");
                f.TopForTest.Press("edit"); Pump(40);
                Ok(!f.EditModeForTest, "and closes it again");
                Ok(!f.BarForTest.Hits.ContainsKey("edit"), "no editor button on the bottom bar");
                Ok(!f.MorePage(null).Any(i => i.Text == "Edit and cut"), "nor in its More menu");
                f.HandleKey(Keys.E); Pump(30);
                Ok(f.EditModeForTest, "the editor shortcut still works");
                f.HandleKey(Keys.E); Pump(30);

                // the queue holds the bars up, follows the video and closes from its own button
                f.RunAction("queue"); Pump(100);
                var pop = f.QueuePopupForTest;
                Ok(pop != null, "Q opens the queue");
                if (pop == null) return;
                pop.ForegroundSource = () => pop.Handle;
                Pump(1300);
                Ok(f.BarWindowForTest.Wanted && !pop.IsClosingOrDisposed, "the bars do not hide while the queue is open, wherever the mouse is");
                ClickAt(pop, Mid(pop.Hits["play:1"])); Pump(120);
                Eq(files[1], fake.State.Path, "a row plays its video");
                Ok(f.QueuePopupForTest == pop, "the same popup is still open");
                Ok(f.QueueForTest.Items.First(x => x.IsCurrent).Path == files[1], "its highlight moved to the new video");
                f.BarForTest.Press("queue"); Pump(60);
                Ok(f.QueuePopupForTest == null && pop.IsClosingOrDisposed, "the queue button closes it, with no reopen");
                System.Threading.Thread.Sleep(320);
                f.BarForTest.Press("queue"); Pump(80);
                Ok(f.QueuePopupForTest != null, "and opens it again afterwards");
                f.CloseVideo(); Pump(60);
                Ok(f.QueuePopupForTest == null, "closing the video closes it");
                f.TopForTest.Press("edit"); Pump(40);
                Ok(!f.EditModeForTest && exports == 0, "Edit video without a video opens nothing");
                Eq("Open a video first", f.NoteToastForTest.Message, "it says why");
            }
        }

        static void PictureValues_()
        {
            var st = new Settings();
            Ok(PictureAdjust.IsDefault(st), "all five start at 0");
            Eq("brightness,contrast,saturation,gamma,hue", string.Join(",", PictureAdjust.Names), "the five mpv properties");
            st.Brightness = 500; st.Contrast = -500; st.Saturation = 100; st.Gamma = -100; st.Hue = 101;
            st.Clamp();
            Eq("100,-100,100,-100,100", PictureAdjust.Signature(st), "values clamp to -100..100");
            Eq("0", PictureAdjust.Format(0), "zero reads 0");
            Eq("+12", PictureAdjust.Format(12), "positive carries a plus");
            Eq("-5", PictureAdjust.Format(-5), "negative carries a minus");
            PictureAdjust.Reset(st);
            Ok(PictureAdjust.IsDefault(st), "reset puts all five back to 0");

            string ini = Path.Combine(sandbox, "picture.ini");
            var a = new Settings { Brightness = 12, Contrast = -5, Saturation = 30, Gamma = -40, Hue = 7 };
            a.Save(ini);
            Eq("12,-5,30,-40,7", PictureAdjust.Signature(Settings.Load(ini)), "settings.ini round-trip");
            File.WriteAllText(ini, "brightness=+9\ncontrast=999\nsaturation=-999\ngamma=abc\n");
            Eq("9,100,-100,0,0", PictureAdjust.Signature(Settings.Load(ini)), "hand-edited values are clamped or ignored");

            // two windows: each only writes what it changed
            File.Delete(ini);
            new Settings().Save(ini);
            var one = Settings.Load(ini);
            var two = Settings.Load(ini);
            one.Brightness = 20; one.Save(ini);
            two.Hue = -30; two.Save(ini);
            Eq("20,0,0,0,-30", PictureAdjust.Signature(Settings.Load(ini)), "two windows merge their picture changes");
            one = Settings.Load(ini);
            PictureAdjust.Reset(one); one.Save(ini);
            Ok(PictureAdjust.IsDefault(Settings.Load(ini)), "a reset is saved");

            var fake = new FakePlayer();
            PictureAdjust.Apply(fake, new Settings { Gamma = 15, Hue = -3 });
            Ok(fake.Props["gamma"] == "15" && fake.Props["hue"] == "-3" && fake.Props["brightness"] == "0", "all five are sent to the player");
        }

        static void PictureWindow_()
        {
            File.Delete(Paths.Settings);
            var st = new Settings();
            int applied = 0, live = 0;
            using (var f = new SettingsForm(1f, st, () => false, _ => { }, () => applied++, () => live++) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                f.Show(); f.Page = "video"; Pump(80);
                var view = f.Controls[0];
                Ok(PictureAdjust.Names.All(f.Hits.ContainsKey) && f.Hits.ContainsKey("picturereset"), "Video & Audio has the five sliders and Reset to default");
                f.Press("picturereset");
                Eq(0, applied, "Reset to default does nothing while all are 0");

                f.SetValue("brightness", 40, false);
                Ok(st.Brightness == 40 && live == 1 && applied == 0, "dragging changes the picture live without the full apply");
                f.SetValue("brightness", 40);
                Ok(applied == 1 && Settings.Load().Brightness == 40, "letting go saves it");
                f.SetValue("contrast", 1000);
                Eq(100, st.Contrast, "a slider clamps");

                var track = f.Hits["brightness"];
                ClickAt(view, new Point(track.Right - 8, Mid(track).Y), 2); Pump(30);
                Ok(st.Brightness == 0 && st.Contrast == 100, "a double click resets that slider only");
                Eq(0, Settings.Load().Brightness, "and saves it");

                f.SetValue("hue", -25);
                f.Press("picturereset");
                Ok(PictureAdjust.IsDefault(st) && PictureAdjust.IsDefault(Settings.Load()), "Reset to default clears and saves all five");

                // a monitor with another scale
                f.SetScale(1.5f); Pump(60);
                Ok(PictureAdjust.Names.All(n => f.Hits[n].Right <= f.ClientSize.Width), "sliders stay inside the window at 150%");
            }

            File.Delete(Paths.Settings);
            var main = new Settings { Brightness = 15, Hue = -8, ResumePlayback = false, SmoothMotion = true };
            var fake = new FakePlayer();
            using (var f = new MainForm(main, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) })
            {
                f.Show(); Pump(150);
                Ok(fake.Log.Contains("set brightness=15") && fake.Log.Contains("set hue=-8"), "applied at startup");
                fake.Log.Clear();
                fake.State.Duration = 600;
                f.Open(@"C:\v\picture.mkv"); Pump(60);
                Ok(fake.Log.Contains("set brightness=15"), "applied again when a file opens");
                fake.Log.Clear();
                f.ApplySettingsForTest();
                Ok(!fake.Log.Any(l => l.StartsWith("set brightness=")), "unchanged values are not resent");
                main.Saturation = 44; f.ApplySettingsForTest();
                Ok(fake.Log.Contains("set saturation=44"), "a change reaches the video");
                Eq("display-resample", fake.Get("video-sync"), "Smooth motion is left alone");
            }
        }

        static void Blend12Audit_()
        {
            // 1. Discord opt-in defaults: turning on Discord status alone never sends titles online
            var def = new Settings();
            Ok(!def.DiscordEpisodeTitle && def.DiscordLink == "none" && !def.DiscordPoster && !def.DiscordRpc,
                "DiscordEpisodeTitle defaults false and DiscordLink defaults none");
            string emptyIni = Path.Combine(sandbox, "blend12-empty.ini");
            File.WriteAllText(emptyIni, "");
            var loaded = Settings.Load(emptyIni);
            Ok(!loaded.DiscordEpisodeTitle && loaded.DiscordLink == "none", "empty settings.ini keeps opt-in Discord defaults");
            var sample = new JikanCandidate { AniListId = 4224, MalId = 4224, Title = "Toradora!" };
            Ok(DiscordRpc.AnimePage(sample, "none") == null && DiscordRpc.AnimePage(sample, "") == null && DiscordRpc.AnimePage(sample, null) == null,
                "DiscordRpc.AnimePage returns null for none, empty, or null");

            string dDir = TempFolder("b12-discord-private");
            string dEp = Path.Combine(dDir, "Toradora - 01.mkv");
            Touch(dEp);
            var dSt = new Settings { DiscordRpc = true };
            int netCalls = 0;
            FakePlayer dFp = null;
            using (var f = new MainForm(dSt, null) { PlayerFactory = _ => dFp = new FakePlayer(), CursorSource = () => new Point(-4000, -4000) })
            {
                f.AniSkipForTest.PostOverride = (u, b, c) => { netCalls++; return ToradoraAniList; };
                f.AniSkipForTest.FetchOverride = (u, c) => { netCalls++; return "{\"data\":{\"mal_id\":1,\"title\":\"Tiger\"}}"; };
                f.Show();
                Pump(80);
                dFp.State.Duration = 1400; dFp.State.Position = 30; dFp.State.Paused = false;
                f.Open(dEp);
                Pump(160);
            }
            Eq(0, netCalls, "Discord status alone makes zero AniList or Jikan lookups");

            // 2. EpisodeRename .5 subtitle edge case: Show - 01.mkv must never grab Show - 01.5.srt
            string rDir = TempFolder("b12-sub-edge");
            string v1 = Path.Combine(rDir, "Show - 01.mkv");
            string s1 = Path.Combine(rDir, "Show - 01.srt");
            string s1En = Path.Combine(rDir, "Show - 01.en.srt");
            string s15 = Path.Combine(rDir, "Show - 01.5.srt");
            string s15En = Path.Combine(rDir, "Show - 01.5.en.srt");
            var plan = EpisodeRename.Plan(
                new[] { v1 },
                "My Show",
                NameFormat.Dash,
                2,
                _ => false,
                new[] { v1, s1, s1En, s15, s15En });
            Eq(1, plan.Count, "one video row planned");
            var subNames = plan[0].Subs.Select(kv => Path.GetFileName(kv.Key)).OrderBy(x => x).ToList();
            Eq("Show - 01.en.srt,Show - 01.srt", string.Join(",", subNames), "Show - 01.mkv grabs exact and .en subs only, never .5 subs");

            // 3. MAL expired or revoked refresh token produces a clear reconnect message
            var vault = new TokenVault(Path.Combine(sandbox, "b12-mal-revoked.dat"));
            vault.Set("mal", new TrackerToken { Access = "old-access", Refresh = "revoked-refresh", ExpiresUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60 });
            var sync = new TrackerSync(new Settings(), vault, Path.Combine(sandbox, "b12-mal-queue.ini"));
            var mal = (MalTracker)sync.Get("mal");
            mal.ClientId = "cid";
            mal.Http = (m, u, b, a) => u.Contains("/oauth2/token")
                ? "{\"error\":\"invalid_grant\",\"message\":\"The refresh token is invalid.\"}"
                : "{\"id\":4224}";
            string authErr = null;
            try { mal.GetAsync(4224, System.Threading.CancellationToken.None).GetAwaiter().GetResult(); }
            catch (TrackerAuthExpired ex) { authErr = ex.Message; }
            Ok(authErr != null && authErr.IndexOf("Reconnect MAL", StringComparison.OrdinalIgnoreCase) >= 0,
                "revoked MAL refresh token throws TrackerAuthExpired asking to reconnect (" + authErr + ")");

            var outcome = sync.SyncAsync(new JikanCandidate { MalId = 4224, Episodes = 25 }, 3, rDir, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            Ok(outcome.Failed.Count == 1 && outcome.Failed[0].Contains("MAL") && outcome.Failed[0].Contains("reconnect"),
                "TrackerSync reports MAL reconnect message (" + string.Join(", ", outcome.Failed) + ")");

            // 4. AnimePickerForm uses custom-drawn controls (zero ListView / ComboBox / Button / FixedSingle TextBox) and rescales on DPI change
            Touch(v1);
            var svc = new AniSkipService(Path.Combine(sandbox, "b12-picker-skip.ini")) { Folders = new AnimeFolderStore(Path.Combine(sandbox, "b12-picker-folders.ini")) };
            using (var pf = new AnimePickerForm(1f, svc, new Settings(), rDir, PickerMode.Rename))
            {
                var all = AllControls(pf).ToList();
                Eq(0, all.OfType<ListView>().Count(), "AnimePickerForm has zero native ListView controls");
                Eq(0, all.OfType<ComboBox>().Count(), "AnimePickerForm has zero native ComboBox controls");
                Eq(0, all.OfType<Button>().Count(), "AnimePickerForm has zero native Button controls");
                Eq(0, all.OfType<TextBox>().Count(tb => tb.BorderStyle != BorderStyle.None), "AnimePickerForm has zero boxy FixedSingle TextBoxes");
                int w1 = pf.ClientSize.Width;
                pf.SetScaleForTest(1.5f);
                Ok(pf.ClientSize.Width > w1 + 200, "AnimePickerForm rescales cleanly on DPI change (" + w1 + " -> " + pf.ClientSize.Width + ")");
            }
            using (var ds = new DiscordSetupForm(1f, ""))
            {
                var all = AllControls(ds).ToList();
                Eq(0, all.OfType<Button>().Count(), "DiscordSetupForm has zero native Button controls");
                Eq(0, all.OfType<TextBox>().Count(tb => tb.BorderStyle != BorderStyle.None), "DiscordSetupForm has zero boxy FixedSingle TextBoxes");
                int dw1 = ds.ClientSize.Width;
                ds.SetScale(1.5f);
                Ok(ds.ClientSize.Width > dw1 + 150, "DiscordSetupForm rescales cleanly on DPI change (" + dw1 + " -> " + ds.ClientSize.Width + ")");
            }
        }

        static void Blend12Stage2_()
        {
            // 1. OSD timer clamping and multi-window safe settings.ini persistence
            var st = new Settings();
            Eq(Settings.DefaultOsdSeconds, st.OsdSeconds, "OSD timer defaults to 2s");
            st.OsdSeconds = 0.01; st.Clamp();
            Eq(Settings.MinOsdSeconds, st.OsdSeconds, "OSD timer clamps low values to MinOsdSeconds");
            st.OsdSeconds = 99.0; st.Clamp();
            Eq(Settings.MaxOsdSeconds, st.OsdSeconds, "OSD timer clamps high values to MaxOsdSeconds");
            st.OsdSeconds = double.NaN; st.Clamp();
            Eq(Settings.DefaultOsdSeconds, st.OsdSeconds, "OSD timer resets NaN to default");

            string ini = Path.Combine(sandbox, "b12-osd.ini");
            new Settings { OsdSeconds = 3.0 }.Save(ini);
            Eq(3.0, Settings.Load(ini).OsdSeconds, "OSD timer round-trips through settings.ini");
            var w1 = Settings.Load(ini);
            var w2 = Settings.Load(ini);
            w1.OsdSeconds = 1.5; w1.Save(ini);
            w2.SeekShort = 12; w2.Save(ini);
            var merged = Settings.Load(ini);
            Ok(Math.Abs(merged.OsdSeconds - 1.5) < 0.001 && merged.SeekShort == 12, "OSD timer merges safely across two windows");

            // 2. Settings 7-section reorganization (including Streaming) + live search filter & synonyms
            Eq(7, SettingsForm.PageNames.Length, "Settings has 7 clean sections");
            Eq("General,Playback,Video & Audio,Discord,Anime & Tracking,Streaming,Shortcuts",
                string.Join(",", SettingsForm.PageNames.Select(p => p.Value)), "exact 7 section names");

            var s2 = new Settings();
            int applied = 0;
            using (var sf = new SettingsForm(1f, s2, () => false, _ => { }, () => applied++) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                sf.Show(); Pump(60);

                // OSD timer pills work live in Settings > Playback
                sf.Page = "playback"; Pump(30);
                Ok(sf.Hits.ContainsKey("osdseconds:1") && sf.Hits.ContainsKey("osdseconds:1.5") && sf.Hits.ContainsKey("osdseconds:2") && sf.Hits.ContainsKey("osdseconds:3") && sf.Hits.ContainsKey("osdseconds:5"),
                    "Playback has all 5 OSD timer pills");
                sf.Press("osdseconds:3");
                Eq(3.0, s2.OsdSeconds, "clicking 3s pill updates OsdSeconds immediately");

                // Search synonyms: osd, color, mal, discord, zoom, sub, skip, share
                sf.SearchQuery = "osd"; Pump(30);
                Ok(sf.Hits.ContainsKey("osdseconds:2") && sf.Hits.ContainsKey("search:clear"), "searching 'osd' finds OSD timer and shows clear button");
                sf.Press("osdseconds:1.5");
                Eq(1.5, s2.OsdSeconds, "clicking a setting directly inside search results applies it");

                sf.SearchQuery = "color"; Pump(30);
                Ok(sf.Hits.ContainsKey("brightness") && sf.Hits.ContainsKey("subcolor:0"), "searching 'color' finds Picture sliders and Subtitle color");

                sf.SearchQuery = "zoom"; Pump(30);
                Ok(sf.Hits.ContainsKey("zoomstep:10"), "searching 'zoom' finds Zoom step");

                sf.SearchQuery = "discord"; Pump(30);
                Ok(sf.Hits.ContainsKey("discordrpc"), "searching 'discord' finds Discord status");

                sf.SearchQuery = "mal"; Pump(30);
                Ok(sf.Hits.ContainsKey("trackwhen:percent") || sf.Hits.ContainsKey("discordlink:mal"), "searching 'mal' finds MAL/tracking settings");

                sf.SearchQuery = "dialogue"; Pump(30);
                Ok(sf.Hits.ContainsKey("dialogueboost:medium"), "searching 'dialogue' finds Dialogue boost");
                sf.Press("dialogueboost:medium");
                Ok(s2.DialogueBoost == DialogueBoostLevel.Medium, "selecting Dialogue boost inside search results works");

                sf.SearchQuery = "xyznonexistent999"; Pump(30);
                Ok(!sf.Hits.ContainsKey("osdseconds:2") && sf.Hits.ContainsKey("search:clear"), "non-matching search shows empty results cleanly");

                // Clearing restores active tab cleanly
                sf.Page = "video";
                sf.SearchQuery = "zoom"; Pump(20);
                sf.ClearSearch(); Pump(20);
                Eq("", sf.SearchQuery, "ClearSearch empties query");
                Eq("video", sf.Page, "clearing search restores the active tab");
                Ok(sf.Hits.ContainsKey("dialogueboost:off") && !sf.Hits.ContainsKey("search:clear"), "restored tab shows its controls and hides clear button");
            }

            // 3. Toast and VolumeHud honor OsdSeconds immediately via MainForm.ApplySettings
            var mst = new Settings { OsdSeconds = 3.0 };
            var fake = new FakePlayer();
            using (var mf = new MainForm(mst, null) { PlayerFactory = _ => fake, CursorSource = () => new Point(-4000, -4000) })
            {
                mf.Show(); Pump(100);
                Eq(3.0, mf.NoteToastForTest.HoldSeconds, "Toast starts with settings OsdSeconds");
                Eq(3.0, mf.VolumeHudForTest.HoldSeconds, "VolumeHud starts with settings OsdSeconds");
                mst.OsdSeconds = 1.0;
                mf.ApplySettingsForTest();
                Eq(1.0, mf.NoteToastForTest.HoldSeconds, "Toast updates immediately on ApplySettings");
                Eq(1.0, mf.VolumeHudForTest.HoldSeconds, "VolumeHud updates immediately on ApplySettings");
            }
        }

        static void Blend12Stage3A_()
        {
            // 1. TopBar Cast button bounds, hit-testing, DPI scaling, tooltip, and click behavior
            using (var tb = new TopBar(1f) { Width = 960, Title = "Episode 01.mkv", ShowEdit = true })
            {
                Ok(tb.Hits.ContainsKey("cast"), "TopBar has Cast button");
                Eq("Cast screen (Win+K)", tb.Tip("cast"), "Cast button tooltip matches");
                Eq(tb.Hits["edit"].Left - 2, tb.Hits["cast"].Right, "Cast button sits directly beside Editor at 100% DPI");
                Eq(tb.Hits["cast"].Left - 2, tb.Hits["pin"].Right, "Pin sits directly beside Cast at 100% DPI");
                Ok(tb.TitleRect.Right < tb.Hits["pin"].Left, "Title area stays clear of buttons");
                Ok(tb.Hits["cast"].Height == 36 && tb.Hits["cast"].Width == 36, "Cast button is 36x36 at 100% DPI");

                int castClicks = 0;
                tb.CastScreen += () => castClicks++;
                ClickAt(tb, Mid(tb.Hits["cast"]));
                Eq(1, castClicks, "clicking Cast button invokes CastScreen");

                // Empty space drag / maximize still hits no button at 100% and 150% DPI
                int maxClicks = 0;
                tb.MaximizeToggle += () => maxClicks++;
                ClickAt(tb, new Point(tb.TitleRect.X + 40, tb.Height / 2), 2);
                Eq(1, maxClicks, "double-clicking empty TopBar maximizes at 100% DPI");

                tb.SetScale(1.5f);
                tb.Width = 1440;
                Eq(54, tb.Hits["cast"].Width, "Cast button scales cleanly to 54px at 150% DPI");
                Eq(tb.Hits["edit"].Left - 3, tb.Hits["cast"].Right, "Cast button stays beside Editor at 150% DPI");
                ClickAt(tb, new Point(tb.TitleRect.X + 40, tb.Height / 2), 2);
                Eq(2, maxClicks, "double-clicking empty TopBar maximizes at 150% DPI");
            }

            // 2. Pin stay-in-place setting default, persistence, Settings search, and placement math
            var def = new Settings();
            Ok(def.PinStayInPlace, "PinStayInPlace defaults to true");

            string pinIni = Path.Combine(sandbox, "b12-pinstay.ini");
            new Settings { PinStayInPlace = false }.Save(pinIni);
            Ok(!Settings.Load(pinIni).PinStayInPlace, "pinstay=0 round-trips through settings.ini");
            var pw1 = Settings.Load(pinIni);
            var pw2 = Settings.Load(pinIni);
            pw1.PinStayInPlace = true; pw1.Save(pinIni);
            pw2.SeekShort = 8; pw2.Save(pinIni);
            var pMerged = Settings.Load(pinIni);
            Ok(pMerged.PinStayInPlace && pMerged.SeekShort == 8, "PinStayInPlace merges safely across two windows");

            // Pure placement math: stays at current (X, Y) and clamps inside working area
            var wa = new Rectangle(0, 0, 1920, 1040);
            var stayed = WindowFit.StayInPlace(new Rectangle(240, 180, 960, 540), new Size(480, 270), wa);
            Eq(new Rectangle(240, 180, 480, 270), stayed, "StayInPlace keeps top-left when shrinking");
            var clamped = WindowFit.StayInPlace(new Rectangle(1600, 820, 480, 270), new Size(960, 540), wa);
            Eq(new Rectangle(960, 500, 960, 540), clamped, "StayInPlace clamps safely inside working area when expanding near edge");
            var clampedNeg = WindowFit.StayInPlace(new Rectangle(-50, -30, 480, 270), new Size(480, 270), wa);
            Eq(new Rectangle(0, 0, 480, 270), clampedNeg, "StayInPlace clamps off-screen top-left into working area");

            // Settings > General toggle & search indexing
            var sst = new Settings();
            using (var sf = new SettingsForm(1f, sst, () => false, _ => { }, () => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                sf.Show(); Pump(50);
                sf.Page = "general"; Pump(20);
                Ok(sf.Hits.ContainsKey("pinstay"), "Settings > General has pinstay toggle");
                sf.Press("pinstay");
                Ok(!sst.PinStayInPlace && !Settings.Load().PinStayInPlace, "toggling pinstay turns it off and saves immediately");
                sf.Press("pinstay");
                Ok(sst.PinStayInPlace && Settings.Load().PinStayInPlace, "toggling pinstay turns it back on and saves immediately");

                foreach (var q in new[] { "pin", "top", "mini", "position", "place", "stay" })
                {
                    sf.SearchQuery = q; Pump(15);
                    Ok(sf.Hits.ContainsKey("pinstay"), "Settings search '" + q + "' finds Keep window in place when pinning");
                }
            }

            // 3. Live MainForm: Cast button, Pin stay-in-place ON vs OFF, and compact right-click menu
            File.Delete(Paths.Settings);
            var mst = new Settings
            {
                PinStayInPlace = true,
                MiniWindow = new Rectangle(900, 420, 480, 270),
                ResumePlayback = false,
            };
            var fake = new FakePlayer();
            using (var mf = new MainForm(mst, null) { PlayerFactory = _ => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) })
            {
                mf.StartPosition = FormStartPosition.Manual;
                mf.Bounds = new Rectangle(120, 100, 960, 540);
                mf.Show(); Pump(100);
                fake.State.Duration = 1440; fake.State.VideoW = 1920; fake.State.VideoH = 1080;
                mf.Open(@"C:\v\Stage3A - 01.mkv"); fake.Raise(); Pump(80);

                // Cast button failure shows toast cleanly
                int castAttempts = 0;
                mf.CastOpener = () => { castAttempts++; return false; };
                mf.TopForTest.Press("cast"); Pump(30);
                Eq(1, castAttempts, "TopBar Cast press calls CastOpener");
                Eq("Couldn't open Cast", mf.NoteToastForTest.Message, "failed Cast shows brief toast");

                // Pin stay-in-place ON: keeps current (120, 100), never jumps to saved MiniWindow (900, 420)
                mf.SetPinForTest(true, true); Pump(80);
                Eq(120, mf.Left, "Pin ON (stay in place) keeps current Left instead of jumping to saved MiniWindow");
                Eq(100, mf.Top, "Pin ON (stay in place) keeps current Top instead of jumping to saved MiniWindow");
                mf.Location = new Point(260, 190); Pump(30);
                mf.SetPinForTest(false, false); Pump(80);
                Eq(260, mf.Left, "Unpin (stay in place) stays at moved Left");
                Eq(190, mf.Top, "Unpin (stay in place) stays at moved Top");

                // Pin stay-in-place OFF: jumps to saved MiniWindow and restores back to beforeMini
                mst.PinStayInPlace = false;
                mst.MiniWindow = new Rectangle(620, 320, 480, 270);
                mf.Bounds = new Rectangle(120, 100, 960, 540); Pump(40);
                mf.SetPinForTest(true, true); Pump(80);
                Eq(620, mf.Left, "Pin ON (stay OFF) jumps to saved MiniWindow Left");
                Eq(320, mf.Top, "Pin ON (stay OFF) jumps to saved MiniWindow Top");
                mf.SetPinForTest(false, false); Pump(80);
                Eq(120, mf.Left, "Unpin (stay OFF) restores beforeMini Left");
                Eq(100, mf.Top, "Unpin (stay OFF) restores beforeMini Top");

                // Compact right-click menu structure, item count, and shortened shortcut labels
                Eq("Shift+Left", MainForm.ShortKey("Shift+Left or J"), "ShortKey trims alternate key for Shift+Left");
                Eq("Ctrl+0", MainForm.ShortKey("Ctrl+0 or Num 0"), "ShortKey trims alternate key for Ctrl+0");
                Eq("Space", MainForm.ShortKey("Space"), "ShortKey leaves single key unchanged");

                var ctx = mf.ContextPage((r, k) => { });
                var actionRows = ctx.Where(i => i.Kind != PopupKind.Separator).ToList();
                Ok(actionRows.Count <= 14, "top-level context menu is compact (" + actionRows.Count + " rows <= 14)");
                Ok(new[] { "Audio", "Subtitles", "Speed", "Video", "Zoom", "Seek", "Auto-skip", "Open editor", "Up next queue", "Open a video...", "Close video", "Open file location", "Copy file" }
                    .All(t => actionRows.Any(i => i.Text == t)), "top-level menu has all expected compact entries");

                var seekSub = mf.SeekPage(null);
                Eq(4, seekSub.Count(i => i.Kind == PopupKind.Item), "Seek submenu has all 4 seek items");
                Ok(seekSub.Any(i => i.Detail == "Shift+Left") && seekSub.Any(i => i.Detail == "Shift+Right"), "Seek submenu uses shortened shortcut labels");

                var zoomSub = mf.ZoomPage(null);
                Eq(4, zoomSub.Count(i => i.Kind == PopupKind.Item), "Zoom submenu has Zoom in, Zoom out, Reset zoom, Remember zoom until closed");
                Ok(zoomSub.Any(i => i.Detail == "Ctrl+0"), "Zoom submenu uses shortened Ctrl+0 label");

                var videoSub = mf.VideoPage((r, k) => { }, null);
                Ok(new[] { "Anime4K", "Remove black bars", "Smooth motion", "Copy frame", "Copy frame with subtitles" }
                    .All(t => videoSub.Any(i => i.Text == t)), "Video submenu has all video and frame options");

                var skipSub = mf.AutoSkipPage((r, k) => { }, null);
                Ok(new[] { "Auto-skip intro", "Auto-skip outro" }.All(t => skipSub.Any(i => i.Text == t)), "Auto-skip submenu has both toggles");

                // Verify compact popup dimensions and optionally render review screenshots
                using (var pm = new PopupMenu(1f, ctx, 22, 220))
                {
                    Ok(pm.ClientSize.Width <= 260, "compact right-click menu width is realistic (" + pm.ClientSize.Width + "px)");
                    Ok(pm.ClientSize.Height <= 450, "compact right-click menu height is realistic (" + pm.ClientSize.Height + "px)");

                    string shotDir = Environment.GetEnvironmentVariable("BLEND_STAGE3A_SHOTS");
                    if (!string.IsNullOrEmpty(shotDir))
                    {
                        Directory.CreateDirectory(shotDir);
                        pm.ShowForTest(hoverIndex: 5); Pump(40);
                        using (var bmp = new Bitmap(pm.Width, pm.Height))
                        {
                            pm.DrawToBitmap(bmp, new Rectangle(0, 0, pm.Width, pm.Height));
                            bmp.Save(Path.Combine(shotDir, "compact-context-menu.png"));
                        }
                        using (var tbShot = new TopBar(1.5f) { Width = 960, Title = "Frieren - 01.mkv", ShowEdit = true })
                        {
                            tbShot.HoverForTest("cast");
                            using (var bmp = new Bitmap(tbShot.Width, tbShot.Height))
                            {
                                tbShot.DrawToBitmap(bmp, new Rectangle(0, 0, tbShot.Width, tbShot.Height));
                                bmp.Save(Path.Combine(shotDir, "topbar-cast.png"));
                            }
                        }
                    }
                }
            }
        }

        static void Blend12Stage3B_()
        {
            // 1. Beta DisplayVersion formatting stays intact
            Eq("1.2.0 BETA", SettingsForm.FormatDisplayVersion("1.2.0-beta"), "DisplayVersion formats 1.2.0-beta as 1.2.0 BETA");
            Eq("1.2.0 BETA", SettingsForm.FormatDisplayVersion("1.2.0"), "DisplayVersion keeps BETA label");
            Ok(SettingsForm.DisplayVersion.EndsWith(" BETA", StringComparison.Ordinal), "DisplayVersion keeps BETA suffix");

            // 2. Screen-share progress bar toggle defaults false, persists, and merges safely across windows
            var def = new Settings();
            Ok(!def.ScreenShareProgressBar, "ScreenShareProgressBar defaults to false");

            string ini = Path.Combine(sandbox, "b12-screenshare.ini");
            new Settings { ScreenShareProgressBar = true }.Save(ini);
            Ok(Settings.Load(ini).ScreenShareProgressBar, "screensharebar=1 round-trips through settings.ini");
            new Settings { ScreenShareProgressBar = false }.Save(ini);
            Ok(!Settings.Load(ini).ScreenShareProgressBar, "screensharebar=0 round-trips through settings.ini");

            var w1 = Settings.Load(ini);
            var w2 = Settings.Load(ini);
            w1.ScreenShareProgressBar = true; w1.Save(ini);
            w2.SeekShort = 9; w2.Save(ini);
            var merged = Settings.Load(ini);
            Ok(merged.ScreenShareProgressBar && merged.SeekShort == 9, "ScreenShareProgressBar merges safely across two windows");

            // 3. Settings > General toggle & live search keywords (share, screen, discord, progress, bar)
            File.Delete(Paths.Settings);
            var sst = new Settings();
            using (var sf = new SettingsForm(1f, sst, () => false, _ => { }, () => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                sf.Show(); Pump(50);
                sf.Page = "general"; Pump(20);
                Ok(sf.Hits.ContainsKey("screensharebar"), "Settings > General has screensharebar toggle");
                sf.Press("screensharebar");
                Ok(sst.ScreenShareProgressBar && Settings.Load().ScreenShareProgressBar, "toggling screensharebar turns it ON and saves immediately");
                sf.Press("screensharebar");
                Ok(!sst.ScreenShareProgressBar && !Settings.Load().ScreenShareProgressBar, "toggling screensharebar turns it OFF and saves immediately");

                foreach (var q in new[] { "share", "screen", "discord", "progress", "bar" })
                {
                    sf.SearchQuery = q; Pump(15);
                    Ok(sf.Hits.ContainsKey("screensharebar"), "Settings search '" + q + "' finds Show progress bar in screen share");
                }
            }

            // 4. Live MainForm: OFF keeps floating OverlayWindow, ON docks BottomBar cleanly inside MainForm below VideoHost
            File.Delete(Paths.Settings);
            var mst = new Settings { ScreenShareProgressBar = false, ResumePlayback = false };
            var fake = new FakePlayer();
            using (var mf = new MainForm(mst, null) { PlayerFactory = _ => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) })
            {
                mf.StartPosition = FormStartPosition.Manual;
                mf.Bounds = new Rectangle(120, 100, 960, 540);
                mf.Show(); Pump(100);
                fake.State.Duration = 1440; fake.State.VideoW = 1920; fake.State.VideoH = 1080;
                mf.Open(@"C:\v\ScreenShare - 01.mkv"); fake.Raise(); Pump(80);

                // OFF (default): untouched floating overlay behavior
                Ok(!mf.BarDockedForTest, "default mode does not dock BottomBar");
                Ok(mf.BarForTest.Parent == mf.BarWindowForTest, "default mode keeps BottomBar inside OverlayWindow");
                Ok(!mf.DockBarForTest.Visible, "default mode keeps DockBarHost hidden");
                Eq(mf.ClientSize.Height, mf.VideoForTest.Height, "default mode gives VideoHost the full client height");

                // Switch ON live: BottomBar moves into MainForm's DockBarHost with zero overlap over VideoHost
                mst.ScreenShareProgressBar = true;
                mf.ApplySettingsForTest(); Pump(60);
                Ok(mf.BarDockedForTest, "turning toggle ON docks BottomBar inside MainForm immediately");
                Ok(mf.BarForTest.Parent == mf.DockBarForTest && mf.DockBarForTest.Parent == mf, "BottomBar is a child inside MainForm's client tree");
                Ok(mf.DockBarForTest.Visible && mf.BarForTest.Visible, "docked bar is visible inside MainForm");
                Ok(!mf.BarWindowForTest.Wanted && !mf.BarWindowForTest.Visible, "floating bar OverlayWindow stays hidden while docked");
                Ok(mf.VideoForTest.Bottom <= mf.DockBarForTest.Top, "VideoHost does not overlap DockBarHost (zero DXGI flicker)");
                Ok(!mf.BarForTest.TabStop, "BottomBar does not steal keyboard focus when docked");

                // Mouse click on Play/Pause inside docked bar still controls playback cleanly
                fake.Log.Clear();
                mf.BarForTest.Press("play"); Pump(30);
                Ok(fake.Log.Any(l => l.Contains("pause")), "clicking Play/Pause on docked bar still reaches the player");

                // Switch OFF live: cleanly restores floating OverlayWindow
                mst.ScreenShareProgressBar = false;
                mf.ApplySettingsForTest(); Pump(60);
                Ok(!mf.BarDockedForTest, "turning toggle OFF restores floating OverlayWindow immediately");
                Ok(mf.BarForTest.Parent == mf.BarWindowForTest, "BottomBar returns to OverlayWindow");
                Ok(!mf.DockBarForTest.Visible, "DockBarHost hides again when OFF");
                Eq(mf.ClientSize.Height, mf.VideoForTest.Height, "VideoHost reclaims full client height when OFF");
            }

            // 5. Starting MainForm with ScreenShareProgressBar=true docks cleanly from launch
            var stOn = new Settings { ScreenShareProgressBar = true, ResumePlayback = false };
            var fake2 = new FakePlayer();
            using (var mf2 = new MainForm(stOn, null) { PlayerFactory = _ => fake2, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) })
            {
                mf2.StartPosition = FormStartPosition.Manual;
                mf2.Bounds = new Rectangle(120, 100, 960, 540);
                mf2.Show(); Pump(80);
                Ok(mf2.BarDockedForTest && mf2.DockBarForTest.Visible && mf2.BarForTest.Parent == mf2.DockBarForTest,
                    "launching with screensharebar=1 docks BottomBar from startup");
                Ok(mf2.VideoForTest.Bottom <= mf2.DockBarForTest.Top, "VideoHost stays above DockBarHost from startup");
            }
        }
    }
}
