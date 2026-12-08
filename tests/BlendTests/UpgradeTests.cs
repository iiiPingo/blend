using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Blend
{
    // Auto-hide, intro / outro detection, Sub / Dub track picking, shortcuts, bar settings, wheel volume,
    // quiet registration.
    static partial class Test
    {
        static void AutoHide_()
        {
            var a = new AutoHide();
            var still = new BarSight { Over = true };
            var moved = new BarSight { Over = true, Moved = true };
            var away = new BarSight();
            Eq(725L, a.IdleMs, "bars leave after 0.725s by default (1.38x quicker than 1s)");
            Ok(!a.Visible(0, still), "nothing shows for a mouse that just sits there (startup, paused or playing)");
            Ok(a.Visible(1000, moved), "moving over Blend shows them");
            Ok(a.Visible(1724, still), "still up just under 0.725s later");
            Ok(!a.Visible(2000, still), "gone after 0.725s of rest");
            Ok(!a.Visible(60000, still), "and they stay gone");
            a.Visible(70000, moved);
            Ok(!a.Visible(70010, away), "leaving the window hides them at once");
            Ok(!a.Visible(70020, still), "and coming back without moving shows nothing");
            Ok(!a.Visible(70030, new BarSight { Moved = true }), "movement outside Blend shows nothing");
            Ok(a.Visible(80000, new BarSight { Over = true, OnBar = true }) && a.Visible(90000, new BarSight { Over = true, OnBar = true }), "resting on a bar keeps them");
            Ok(a.Visible(90700, still) && !a.Visible(90800, still), "off the bar onto the video: 0.725s more");
            Ok(a.Visible(100000, new BarSight { Dragging = true }) && a.Visible(120000, new BarSight { Dragging = true }), "a held seek bar keeps them, even dragged outside");
            Ok(!a.Visible(120050, away), "released outside: gone");
            Ok(a.Visible(130000, new BarSight { Over = true, Menu = true }) && a.Visible(150000, new BarSight { Menu = true }), "an open popup keeps them");
            Ok(a.Visible(150500, still) && !a.Visible(151100, still), "and a second after it closes they leave");
            a.IdleMs = 3000;
            a.Visible(200000, moved);
            Ok(a.Visible(202900, still) && !a.Visible(203100, still), "the delay from Settings is used");
            a.Visible(210000, moved); a.Clear();
            Ok(!a.Visible(210001, still), "cleared after a dialog");
        }

        static List<SkipSegment> Found(double duration, params object[] pairs)
        {
            var times = new List<double>();
            var names = new List<string>();
            for (int i = 0; i < pairs.Length; i += 2) { times.Add(Convert.ToDouble(pairs[i])); names.Add((string)pairs[i + 1]); }
            return ChapterSkip.Detect(times, names, duration);
        }

        static string Text(IEnumerable<SkipSegment> found) => string.Join("; ", found.Select(f => f.ToString()));

        static void ChapterSkip_()
        {
            Eq("Intro 60-150; Outro 1300-1420", Text(Found(1420, 0, "Intro", 60, "OP", 150, "Part A", 700, "Part B", 1300, "ED", 1390, "Preview")),
                "OP and ED by name; the cold open called Intro is story; ED and Preview skip as one");
            Eq("Intro 0-90; Outro 1320-1440", Text(Found(1440, 0, "Opening", 90, "Episode", 1320, "Ending")), "Opening and Ending");
            Eq("Intro 30-100", Text(Found(1440, 0, "Chapter 1", 30, "Intro", 100, "Chapter 3")), "a lone Intro is the intro");
            Eq("Outro 1350-1440", Text(Found(1440, 0, "Story", 600, "More", 1350, "Outro")), "Outro");
            Eq("Intro 100-190; Outro 1300-1390", Text(Found(1440, 0, "", 100, "NCOP", 190, "", 700, "", 1300, "ED 2", 1390, "Epilogue")), "NCOP and ED 2");
            Eq("Outro 6700-7200", Text(Found(7200, 0, "Opening Night", 900, "Act 2", 6700, "End Credits").Where(f => f.Kind == SkipKind.Outro)), "long credits in a film");
            Eq("", Text(Found(1440, 0, "Introduction to Ed", 500, "Edward's Part", 900, "Operation")), "words that only look alike");
            Eq("", Text(Found(1440, 0, "Credits", 600, "Story")), "credits at the very start are not an outro");
            Eq("", Text(Found(3600, 0, "OP", 900, "Rest")), "a 15 minute chapter is never an intro");

            Eq("Intro 120-210; Outro 1300-1390", Text(Found(1440, 0, null, 120, null, 210, null, 700, null, 1300, null, 1390, null)), "no names: 90s chapters near the start and end");
            Eq("Intro 80-170", Text(Found(1440, 0, "Chapter 1", 80, "Chapter 2", 170, "Chapter 3", 700, "Chapter 4")), "of two, the one nearest 90s");
            Eq("Intro 0-75; Outro 1335-1440", Text(Found(1440, 0, "A", 75, "B", 700, "C", 1335, "D")), "75s and 105s still count");
            Eq("", Text(Found(1440, 0, "A", 74, "B", 700, "C", 1334, "D")), "74s and 106s don't");
            Eq("", Text(Found(1440, 0, "A", 650, "B", 740, "C", 900, "D")), "90s in the middle is just a chapter");
            Eq("", Text(Found(300, 0, "A", 90, "B", 200, "C")), "a short video is left alone");
            Eq("Outro 1300-1420", Text(Found(1420, 0, "A", 400, "B", 1300, "C", 1390, "Next Episode Preview")), "ED by length, then the named preview");
            Eq("", Text(ChapterSkip.Detect(new List<double>(), null, 1440)), "no chapters: nothing to detect");
            Eq("", Text(ChapterSkip.Detect(new List<double> { 0 }, null, 1440)), "one start marker is no chapter list");
            Eq("Intro 0-90", Text(ChapterSkip.Detect(new List<double> { 0, 90, 180, 700 }, new List<string> { "a" }, 1440)), "a short list of names is fine");
            Eq("", Text(ChapterSkip.Detect(new List<double> { 0, 90, 180, 700 }, null, 0)), "length not known yet: wait");

            var found = Found(1440, 0, "A", 120, "OP", 210, "B", 1300, "ED", 1390, "C");
            Ok(ChapterSkip.At(found, 150)?.Kind == SkipKind.Intro && ChapterSkip.At(found, 1301)?.Kind == SkipKind.Outro && ChapterSkip.At(found, 500) == null && ChapterSkip.At(found, 209.5) == null, "which one the position is in");

            var auto = new AutoSkip();
            SkipSegment Check(double at, bool playing = true, bool intro = true, bool outro = true, string file = "a") => auto.Check(file, at, playing, found, intro, outro);
            Ok(Check(120.2) == null, "nothing before it is armed for a video");
            auto.Arm("a");
            Ok(Check(60) == null, "not before the intro");
            Ok(Check(120.2, false) == null, "not while paused");
            Ok(Check(120.2, true, false) == null, "not with auto-skip intro off");
            Ok(Check(120.2, file: "b") == null, "not for another video's chapters");
            Ok(Check(160) == null, "seeking into the middle of it is left alone");
            Ok(Check(120.2)?.Kind == SkipKind.Intro, "entering the intro skips it");
            Ok(Check(120.4) == null, "once only, so Undo is not fought");
            Ok(Check(1300.5, true, true, false) == null, "outro off");
            Ok(Check(1300.5)?.Kind == SkipKind.Outro, "outro on");
            auto.Arm("a");
            Ok(Check(120) != null, "a new load skips again");
            auto.Disarm();
            Ok(Check(1300) == null, "disarmed");

            var props = new Dictionary<string, string> { { "chapter-list/count", "2" }, { "chapter-list/0/time", "0.000000" }, { "chapter-list/0/title", "OP" }, { "chapter-list/1/time", "90.5" } };
            var times = MpvPlayer.ReadChapters(k => props.TryGetValue(k, out var v) ? v : null, out var titles);
            Ok(times.SequenceEqual(new[] { 0.0, 90.5 }) && titles.Count == 2 && titles[0] == "OP" && titles[1] == null, "chapter times and names from the player");

            var p = new FakePlayer();
            Eq("+60s", Navigation.Jump(p, 1, 60), "the skip length from Settings");
            Eq("seek 60 relative+exact", p.Log.Last(), "and it seeks that far");
        }

        static MediaTrack Au(int id, string lang, string title = null, bool def = false) => new MediaTrack { Id = id, Type = "audio", Lang = lang, Title = title, Codec = "aac", Default = def };
        static MediaTrack Su(int id, string lang, string title = null, string codec = "ass", bool forced = false, bool def = false) =>
            new MediaTrack { Id = id, Type = "sub", Lang = lang, Title = title, Codec = codec, Forced = forced, Default = def };
        static string Picked(TrackChoice c) => "a" + (c.Audio?.Id.ToString() ?? "-") + " s" + (!c.SetSubs ? "-" : c.Subs?.Id.ToString() ?? "off");

        static void TrackPicker_()
        {
            // a typical dual audio anime MKV: the English dub and signs track are flagged as defaults
            var dual = new List<MediaTrack>
            {
                Au(1, "eng", "English Dub", true), Au(2, "jpn", "Japanese"),
                Su(1, "eng", "Signs & Songs", forced: true, def: true), Su(2, "eng", "Full Subtitles", "subrip"), Su(3, "eng", "Full Subtitles"), Su(4, "ara", null, "subrip"),
            };
            Eq("a2 s3", Picked(TrackPicker.Pick(WatchMode.Sub, "", "eng,en", dual)), "Sub: Japanese audio, full styled English subtitles");
            Eq("a2 s4", Picked(TrackPicker.Pick(WatchMode.Sub, "eng,en", "ara,ar", dual)), "Sub in Arabic: the dub language is not used");
            Eq("a2 s3", Picked(TrackPicker.Pick(WatchMode.Sub, "", "", dual)), "Sub with Auto subtitles means English");
            Eq("a1 s1", Picked(TrackPicker.Pick(WatchMode.Dub, "eng,en", "eng,en", dual)), "Dub: English audio, signs and songs only");
            Eq("a1 s1", Picked(TrackPicker.Pick(WatchMode.Dub, "", "ara,ar", dual)), "Dub with Arabic subtitles falls back to the English signs");
            var noSigns = dual.Where(t => !(t.Type == "sub" && t.Id == 1)).ToList();
            Eq("a1 soff", Picked(TrackPicker.Pick(WatchMode.Dub, "eng,en", "eng,en", noSigns)), "Dub without a signs track: subtitles off, never full dialogue");
            var noDub = TrackPicker.Pick(WatchMode.Dub, "ara,ar", "eng,en", dual);
            Eq("a2 s3", Picked(noDub), "no dub in that language: watch it subbed");
            Eq("No Arabic dub, using subtitles", noDub.Note, "and say so");
            Eq("a2 s3", Picked(TrackPicker.Pick(WatchMode.Custom, "jpn,ja", "eng,en", dual)), "Custom: chosen audio, full subtitles");
            Eq("a- s-", Picked(TrackPicker.Pick(WatchMode.Custom, "", "", dual)), "Custom with Auto leaves the player's pick");
            Eq("a- s-", Picked(TrackPicker.Pick(WatchMode.Custom, "fre,fra,fr", "ger,deu,de", dual)), "Custom with languages it hasn't got");
            Eq("a- s4", Picked(TrackPicker.Pick(WatchMode.Custom, "", "ara,eng", dual)), "a hand-edited list keeps its order");

            // short codes, regions, untagged tracks, commentary
            var odd = new List<MediaTrack> { Au(1, "en-US"), Au(2, "ja", "Commentary", true), Au(3, "ja"), Su(1, null, "English", "subrip"), Su(2, "en", "English SDH"), Su(3, "en", "Songs & Signs") };
            Eq("a3 s1", Picked(TrackPicker.Pick(WatchMode.Sub, "", "eng,en", odd)), "ja / en codes; commentary passed over; plain full before SDH");
            Eq("a3 s2", Picked(TrackPicker.Pick(WatchMode.Sub, "", "eng,en", odd.Where(t => !(t.Type == "sub" && t.Id == 1)).ToList())), "SDH dialogue still beats signs");
            Eq("a3 s1", Picked(TrackPicker.Pick(WatchMode.Sub, "", "eng,en", odd.Where(t => !(t.Type == "sub" && t.Id == 2)).ToList())), "an untagged track named English counts");
            Eq("a1 s3", Picked(TrackPicker.Pick(WatchMode.Dub, "eng,en", "eng,en", odd)), "en-US is the dub");

            var signsOnly = new List<MediaTrack> { Au(1, "jpn"), Su(1, "eng", "Signs") };
            Eq("a1 s1", Picked(TrackPicker.Pick(WatchMode.Sub, "", "eng,en", signsOnly)), "Sub with nothing but signs still shows them");
            var other = new List<MediaTrack> { Au(1, "kor", null, true), Su(1, "spa"), Su(2, "eng") };
            Eq("a1 s2", Picked(TrackPicker.Pick(WatchMode.Sub, "", "ara,ar", other)), "no Japanese: the original audio; no Arabic: English");
            var untagged = new List<MediaTrack> { Au(1, null), Su(1, null, null, "subrip") };
            Eq("a1 s1", Picked(TrackPicker.Pick(WatchMode.Dub, "eng,en", "eng,en", untagged)), "unlabelled tracks are never turned off for a dub that may not exist");
            Eq("a- s-", Picked(TrackPicker.Pick(WatchMode.Sub, "", "eng,en", new List<MediaTrack>())), "no tracks, no changes");

            foreach (var title in new[] { "Signs", "Songs", "Signs & Songs", "S&S", "English (Signs/Songs)", "Forced" })
                Ok(TrackPicker.IsSignsOnly(Su(1, "eng", title)), title + " is not the dialogue");
            foreach (var title in new[] { null, "English", "Full Subtitles + Signs", "Dialogue and Songs", "Design" })
                Ok(!TrackPicker.IsSignsOnly(Su(1, "eng", title)), (title ?? "untitled") + " is dialogue");
            Ok(TrackPicker.IsSignsOnly(Su(1, "eng", null, forced: true)), "the forced flag counts");

            foreach (var m in new[] { WatchMode.Sub, WatchMode.Dub, WatchMode.Custom }) Eq(m, TrackPicker.ParseMode(TrackPicker.ModeName(m)), m + " name round-trip");
            var p = new FakePlayer();
            Languages.Apply(p, WatchMode.Sub, "eng,en", "");
            Ok(p.Get("alang") == "jpn,ja" && p.Get("slang") == "eng,en", "Sub tells the player Japanese audio");
            Languages.Apply(p, WatchMode.Dub, "", "ara,ar");
            Ok(p.Get("alang") == "eng,en" && p.Get("slang") == "ara,ar", "Dub tells it the dub language");
        }

        static void Shortcuts_()
        {
            var m = new ShortcutMap();
            Eq("skipintro", m.Find(Keys.S), "S skips the intro");
            Eq("play", m.Find(Keys.Space), "Space plays");
            Ok(m.Find(Keys.J) == "back30" && m.Find(Keys.Shift | Keys.Left) == "back30" && m.Find(Keys.PageDown) == "nextchapter" && m.Find(Keys.Control | Keys.C) == "copy", "the keys Blend always had");
            Ok(ShortcutMap.Actions.SelectMany(a => a.Defaults).GroupBy(k => k).All(g => g.Count() == 1), "no two defaults clash");
            Ok(ShortcutMap.Actions.SelectMany(a => a.Defaults).All(k => ShortcutMap.TryParse(ShortcutMap.Name(k), out var back) && back == k), "every default survives its name");
            foreach (var k in new[] { Keys.D5, Keys.NumPad3, Keys.F11, Keys.Control | Keys.Alt | Keys.Shift | Keys.M, Keys.Oemcomma, Keys.OemPeriod, Keys.OemQuestion, Keys.PageUp, Keys.Enter, Keys.Add, Keys.Control | Keys.Back })
                Ok(ShortcutMap.TryParse(ShortcutMap.Name(k), out var back) && back == k, "round trip " + ShortcutMap.Name(k));
            Eq("Shift+Left or J", m.Text("back30"), "how two keys read");
            Eq(".", m.Text("framenext"), "punctuation shows as itself");
            Eq("Shift+Left,J", m.Stored("back30"), "and is stored by name");
            foreach (var bad in new[] { Keys.Escape, Keys.Back, Keys.ShiftKey | Keys.Shift, Keys.ControlKey | Keys.Control, Keys.Alt | Keys.F4, Keys.LWin })
                Ok(!ShortcutMap.CanBind(bad), "can't be bound: " + bad);
            Ok(!ShortcutMap.TryParse("banana", out _) && !ShortcutMap.TryParse("Hyper+A", out _) && !ShortcutMap.TryParse("42", out _) && !ShortcutMap.TryParse("Esc", out _), "junk is refused");

            Eq("play", m.UsedBy(Keys.Space, "skipintro"), "conflict spotted");
            Ok(m.UsedBy(Keys.S, "skipintro") == null, "an action's own key is no conflict");
            m.Assign("skipintro", Keys.Space);
            Ok(m.Find(Keys.Space) == "skipintro" && m.Get("play").Count == 0 && m.Find(Keys.S) == null, "assigning moves the key");
            m.Assign("mute", Keys.J);
            Ok(m.Get("back30").SequenceEqual(new[] { Keys.Shift | Keys.Left }), "only the taken key leaves a two key action");
            m.Clear("forward");
            Ok(m.Find(Keys.Right) == null && m.Text("forward") == "", "cleared");
            Ok(!m.IsDefault("play") && !m.AllDefault, "changed");
            m.Reset();
            Ok(m.AllDefault && m.Find(Keys.S) == "skipintro", "reset to defaults");

            var st = new Settings();
            st.Shortcuts.Assign("skipintro", Keys.Control | Keys.Oemcomma);
            st.Shortcuts.Assign("mute", Keys.M);
            st.Shortcuts.Clear("fullscreen");
            string f = Path.Combine(sandbox, "keys.ini");
            st.Save(f);
            var text = File.ReadAllText(f);
            Ok(text.Contains("key.skipintro=Ctrl+Comma") && text.Contains("key.mute=M") && text.Contains("key.fullscreen=\r\n") && !text.Contains("key.play="), "only changed keys are written");
            var load = Settings.Load(f);
            Ok(load.Shortcuts.Find(Keys.Control | Keys.Oemcomma) == "skipintro" && load.Shortcuts.Find(Keys.M) == "mute" && load.Shortcuts.Get("fullscreen").Count == 0 && load.Shortcuts.Find(Keys.Space) == "play", "shortcuts round-trip");
            File.WriteAllText(f, "key.play=banana\nkey.back=A,A,zzz\nkey.nothing=B\n");
            load = Settings.Load(f);
            Ok(load.Shortcuts.IsDefault("play") && load.Shortcuts.Get("back").SequenceEqual(new[] { Keys.A }), "a bad line keeps the default, good parts are used");
            File.WriteAllText(f, "key.mute=Space\n");
            load = Settings.Load(f);
            Ok(load.Shortcuts.Clashes("mute") && load.Shortcuts.Clashes("play") && !load.Shortcuts.Clashes("back"), "a hand-edited clash is marked");
        }

        static void BarSettings_()
        {
            var d = new Settings();
            Ok(!d.ShowSkip && d.ShowAnime4K && d.ShowCompare && d.ShowBarsButton && d.ShowCopy && d.ShowSpeed && d.ChapterTicks, "Skip intro button off by default, the rest on");
            Ok(d.HideDelay == Settings.DefaultHideDelay && d.ScrollStep == 5 && d.SkipSeconds == 85 && !d.AutoSkipIntro && !d.AutoSkipOutro && d.Watch == WatchMode.Custom && d.AutoRegister, "other defaults");
            var a = new Settings { ShowSkip = true, ShowAnime4K = false, ShowCompare = false, ShowBarsButton = false, ShowCopy = false, ShowSpeed = false, ChapterTicks = false,
                HideDelay = 2.5, ScrollStep = 10, AutoSkipIntro = true, AutoSkipOutro = true, SkipSeconds = 60, Watch = WatchMode.Dub, AutoRegister = false };
            string f = Path.Combine(sandbox, "bar.ini");
            a.Save(f);
            var b = Settings.Load(f);
            Ok(b.ShowSkip && !b.ShowAnime4K && !b.ShowCompare && !b.ShowBarsButton && !b.ShowCopy && !b.ShowSpeed && !b.ChapterTicks, "bar buttons round-trip");
            Ok(b.HideDelay == 2.5 && b.ScrollStep == 10 && b.AutoSkipIntro && b.AutoSkipOutro && b.SkipSeconds == 60 && b.Watch == WatchMode.Dub && !b.AutoRegister, "playback settings round-trip");
            File.WriteAllText(f, "hidedelay=0\nscrollstep=900\nintroskip=1\nwatch=banana\n");
            b = Settings.Load(f);
            Ok(b.HideDelay == Settings.MinHideDelay && b.ScrollStep == Settings.MaxScrollStep && b.SkipSeconds == Settings.MinSkipSeconds && b.Watch == WatchMode.Custom, "bad values are clamped");

            using (var bar = new BottomBar(1f) { Width = 1100, HasFile = true, Duration = 1440 })
            {
                Ok(!bar.Shows("skip") && bar.Shows("anime4k") && bar.Shows("compare") && bar.Shows("bars") && bar.Shows("copy") && bar.Shows("speed"), "default bar");
                bar.ShowSkip = true; Ok(bar.Shows("skip"), "Skip intro turned on");
                bar.ShowAnime4K = false; Ok(!bar.Shows("anime4k") && bar.Shows("compare"), "pill off, compare stays");
                bar.ShowCompare = false; bar.ShowBarsButton = false; bar.ShowCopy = false; bar.ShowSpeed = false;
                Ok(!bar.Shows("compare") && !bar.Shows("bars") && !bar.Shows("copy") && !bar.Shows("speed"), "each button can go");
                Ok(bar.Shows("play") && bar.Shows("audio") && bar.Shows("subs") && bar.Shows("more") && bar.Shows("full"), "the essentials stay");
                bar.Shortcuts.Assign("skipintro", Keys.K);
                Eq("Skip intro (K)", bar.Tip("skip"), "hints name the bound key");
                bar.Shortcuts.Clear("play");
                Eq("Play", bar.Tip("play"), "and none when cleared");
            }
            bool clean = true;
            for (int mask = 0; mask < 64; mask++)
                using (var bar = new BottomBar(1.25f) { HasFile = true, Duration = 7200, ShowSkip = (mask & 1) != 0, ShowAnime4K = (mask & 2) != 0, ShowCompare = (mask & 4) != 0, ShowBarsButton = (mask & 8) != 0, ShowCopy = (mask & 16) != 0, ShowSpeed = (mask & 32) != 0 })
                    for (int w = 400; w <= 1400; w += 23)
                    {
                        bar.Width = w;
                        var h = bar.Hits;
                        if (Overlaps(h) || h.Values.Any(r => r.Left < 0 || r.Right > w)) clean = false;
                    }
            Ok(clean, "no combination of buttons overlaps or falls off");
        }

        static void Volume_()
        {
            var w = new VolumeWheel();
            Eq(1, w.Notches(120), "a notch up");
            Eq(-2, w.Notches(-240), "two down");
            Eq(0, w.Notches(40) + w.Notches(40), "touchpad crumbs add up");
            Eq(1, w.Notches(40), "to a notch");
            w.Notches(100);
            Eq(0, w.Notches(-60), "turning round starts clean");
            Eq(105, VolumeWheel.Level(100, 1, 5), "+5");
            Eq(150, VolumeWheel.Level(148, 1, 5), "up to 150");
            Eq(0, VolumeWheel.Level(3, -1, 5), "down to 0");
            Eq(80, VolumeWheel.Level(100, -2, 10), "the step from Settings");
            using (var hud = new VolumeHud(1f))
            {
                hud.Prepare(135, false);
                Ok(hud.Volume == 135 && hud.Size == new Size(VolumeHud.HudWidth, VolumeHud.HudHeight), "compact");
            }
            using (var t = new Toast(1f, true))
            {
                int runs = 0;
                t.Prepare("Skipped intro", "Undo", () => runs++);
                Ok(t.ActionText == "Undo" && !t.ActionRect.IsEmpty && new Rectangle(Point.Empty, t.Size).Contains(t.ActionRect), "Undo fits inside the toast");
                t.Invoke_(); t.Invoke_();
                Eq(1, runs, "and runs once");
            }
        }

        static void AutoRegister_()
        {
            string exe = Path.Combine(sandbox, "Blend.exe"), moved = Path.Combine(sandbox, "Moved.exe");
            File.WriteAllText(exe, "x"); File.WriteAllText(moved, "x");
            var st = new Settings();
            Ok(!FileAssoc.IsRegistered(), "(clean sandbox)");
            Ok(FileAssoc.AutoRegister(st, exe) && FileAssoc.IsRegistered() && st.RegisteredPlayer, "first start registers quietly");
            Eq(exe, FileAssoc.RegisteredExe(), "pointing at this exe");
            Ok(!FileAssoc.AutoRegister(st, moved), "already registered: left alone");
            File.Delete(exe);
            Ok(FileAssoc.AutoRegister(st, moved) && FileAssoc.RegisteredExe() == moved, "a moved exe is registered again");
            FileAssoc.Choose(st, moved, false);
            Ok(!FileAssoc.IsRegistered() && !st.AutoRegister && !Settings.Load().AutoRegister, "Unregister is remembered");
            Ok(!FileAssoc.AutoRegister(Settings.Load(), moved) && !FileAssoc.IsRegistered(), "and the next start respects it");
            FileAssoc.Choose(st, moved, true);
            Ok(FileAssoc.IsRegistered() && Settings.Load().AutoRegister, "Register turns it back on");
            FileAssoc.Unregister(moved);
            Settings locked;
            using (new FileStream(Paths.Settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) locked = Settings.Load();
            Ok(!FileAssoc.AutoRegister(locked, moved) && !FileAssoc.IsRegistered(), "unreadable settings: no guessing");
            File.Delete(Paths.Settings);
        }

        static void SettingsWindow_()
        {
            var st = new Settings();
            bool reg = false; int changes = 0;
            using (var f = new SettingsForm(1f, st, () => reg, on => reg = on, () => changes++))
            {
                Eq("general", f.Page, "opens on General");
                var h = f.Hits;
                Ok(h.ContainsKey("theme:dark") && h.ContainsKey("theme:oled") && h.ContainsKey("accent:custom") && h.Keys.Count(k => k.StartsWith("accent:")) == Theme.Presets.Length + 1, "theme, presets and custom accent");
                var wanted = new Dictionary<string, string[]>
                {
                    { "general", new[] { "theme:dark", "register", "foldermenu", "showskip", "showanime4k", "showcompare", "showbars", "showcopy", "showspeed", "hidedelay" } },
                    { "playback", new[] { "resume", "hold2x", "scrollstep", "seekshort", "seeklong", "zoomstep:10", "osdseconds:2", "chapterticks", "seekpreview", "autoskipintro", "autoskipoutro", "introskip", "watch:sub", "watch:dub", "watch:custom", "audiolang", "sublang" } },
                    { "video", new[] { "anime4k:off", "anime4k:hq", "blackbars", "smoothmotion", "brightness", "picturereset", "dialogueboost:off", "nightmode", "eqpreset:flat", "audiochannels:auto", "audiobalance", "audioreset", "subfont", "subsize", "subpos", "subcolor:0", "suboutline", "subshadow", "subbox", "forceass", "subreset", "autosyncsubs" } },
                    { "discord", new[] { "discordrpc", "discordposter", "discordeptitle", "discordlink:none" } },
                    { "anime", new[] { "aniskip", "aniskipask", "noaskreset", "trackwhen:percent", "trackwhen:manual", "trackpercent", "trackminutes", "trackwatching", "fm:add", "renameformat", "renamepad:2", "renamepad:3", "renamefolder", "seasonfolders", "animetitle" } },
                    { "streaming", new[] { "streaming", "streamcache", "streaming:remove", "rss:url", "hideanimeinmovies", "debridprovider:none", "debridapikey", "streamtrackers", "doh", "dohprovider:cloudflare", "dohprovider:google", "dohprovider:quad9", "dohprovider:system" } },
                    { "shortcuts", ShortcutMap.Actions.Select(a => "key:" + a.Id).Concat(new[] { "keysreset" }).ToArray() },
                };
                foreach (var page in SettingsForm.PageNames)
                {
                    f.Press("nav:" + page.Key);
                    int tall = Math.Max(f.ClientSize.Height, f.ContentHeight);
                    h = f.Hits;
                    Ok(f.Page == page.Key && SettingsForm.PageNames.All(p => h.ContainsKey("nav:" + p.Key)), "page " + page.Value);
                    Ok(wanted[page.Key].All(h.ContainsKey), page.Value + " has its controls: missing " + string.Join(",", wanted[page.Key].Where(k => !h.ContainsKey(k))));
                    Ok(h.Values.All(r => r.Left >= 0 && r.Right <= f.ClientSize.Width && r.Top >= 0 && r.Bottom <= tall), page.Value + " controls stay inside");
                    Ok(!Overlaps(h), page.Value + " controls don't overlap");
                }
                f.ScrollTo(10000);
                Ok(f.Hits["keysreset"].Bottom <= f.ClientSize.Height, "a long page scrolls to its end");
                f.Press("nav:general");
                Eq(0, changes, "looking around changes nothing");

                f.Press("theme:oled");
                Ok(Theme.Mode == ThemeMode.Oled && st.Theme == "oled" && Settings.Load().Theme == "oled", "OLED applies and saves");
                f.Press("accent:8");
                Ok(Theme.Accent == Theme.Presets[8] && st.Accent == Theme.Hex(Theme.Presets[8]), "accent applies");
                f.Press("accent:0");
                Eq("", st.Accent, "default accent saves as empty");
                f.Press("hold2x");
                Ok(!st.Hold2x && !Settings.Load().Hold2x, "hold for 2x toggles");
                f.LanguagePage("sublang").First(i => i.Text == "English").Click();
                f.LanguagePage("audiolang").First(i => i.Text == "Japanese").Click();
                Ok(st.SubLang == "eng,en" && st.AudioLang == "jpn,ja", "preferred languages");
                Eq(6, changes, "each change is applied live");

                f.Press("showskip"); f.Press("chapterticks"); f.Press("autoskipintro"); f.Press("autoskipoutro"); f.Press("blackbars");
                f.Press("anime4k:hq"); f.Press("watch:dub");
                var s = Settings.Load();
                Ok(s.ShowSkip && !s.ChapterTicks && s.AutoSkipIntro && s.AutoSkipOutro && s.BlackBars && s.Anime4K == Anime4KMode.HQ && s.Watch == WatchMode.Dub, "bar and playback choices save");
                f.SetValue("hidedelay", 2.4);
                Eq(2.5, st.HideDelay, "slider snaps to its step");
                f.SetValue("hidedelay", 100); f.SetValue("scrollstep", 8); f.SetValue("introskip", 62);
                s = Settings.Load();
                Ok(s.HideDelay == 10 && s.ScrollStep == 8 && s.SkipSeconds == 60, "sliders clamp and save");
                changes = 0; f.SetValue("subsize", 60, false);
                Ok(st.Subs.Size == 60 && changes == 1 && Settings.Load().Subs.Size == 44, "while dragging: live, not yet saved");
                f.SetValue("subsize", 60);
                Eq(60, Settings.Load().Subs.Size, "saved on release");
                Ok(!st.AutoSyncSubs && !Settings.Load().AutoSyncSubs, "auto-sync starts off"); f.Press("autosyncsubs");
                Ok(st.AutoSyncSubs && Settings.Load().AutoSyncSubs, "auto-sync turns on and saves");
                f.Press("subcolor:1"); f.Press("subbox"); f.Press("forceass"); f.SetValue("subpos", 120); f.SetValue("suboutline", 3.5); f.SetValue("subshadow", 1.5);
                f.FontPage().First(i => i.Text == "Arial").Click();
                s = Settings.Load();
                Ok(s.Subs.Color == "#FFE96B" && s.Subs.Box && s.Subs.ForceAss && s.Subs.Position == 120 && s.Subs.Outline == 3.5 && s.Subs.Shadow == 1.5 && s.Subs.Font == "Arial", "subtitle style from Settings");
                f.Press("subreset");
                Ok(st.Subs.IsDefault && Settings.Load().Subs.IsDefault, "reset style");

                f.Press("nav:shortcuts");
                f.Press("key:skipintro");
                Eq("skipintro", f.Listening, "click a shortcut to listen");
                f.CaptureKey(Keys.ShiftKey | Keys.Shift);
                Eq("skipintro", f.Listening, "a modifier alone keeps listening");
                f.CaptureKey(Keys.Space);
                Ok(f.Listening == "skipintro" && f.Warning.Contains("Play or pause") && st.Shortcuts.Find(Keys.Space) == "play", "a taken key warns first");
                Ok(!Overlaps(f.Hits), "the warning makes room for itself");
                f.CaptureKey(Keys.Space);
                Ok(f.Listening == null && st.Shortcuts.Find(Keys.Space) == "skipintro" && Settings.Load().Shortcuts.Find(Keys.Space) == "skipintro", "pressed again it moves, and saves");
                f.Press("key:play"); f.CaptureKey(Keys.Escape);
                Ok(f.Listening == null && st.Shortcuts.Get("play").Count == 0, "Esc cancels");
                f.Press("key:play"); f.CaptureKey(Keys.Control | Keys.P);
                Eq("play", st.Shortcuts.Find(Keys.Control | Keys.P), "a combo is taken");
                f.Press("key:play"); f.CaptureKey(Keys.Back);
                Ok(st.Shortcuts.Get("play").Count == 0 && Settings.Load().Shortcuts.Get("play").Count == 0, "Backspace clears");
                f.Press("keysreset");
                Ok(st.Shortcuts.AllDefault && Settings.Load().Shortcuts.AllDefault, "reset to defaults");

                f.Press("nav:general");
                f.Press("register");
                Ok(reg && f.Hits.ContainsKey("unregister") && f.Hits.ContainsKey("defaults"), "register swaps the buttons");
                f.Press("unregister");
                Ok(!reg && f.Hits.ContainsKey("register"), "unregister");
                f.Press("theme:dark");
            }
            // no em dashes in anything the user reads
            var shown = ShortcutMap.Actions.Select(a => a.Label).Concat(SettingsForm.PageNames.Select(p => p.Value)).Concat(Languages.All.Select(l => l.Key));
            Ok(shown.All(x => !x.Contains("—")), "plain labels");
            // the family swatches, matching Minibar's list
            foreach (var hex in new[] { "#F2C14E", "#D99A62", "#4CA8FF", "#3DDBB0", "#5FD068", "#FF8A3D", "#D0644A", "#F25F5C", "#FF5C9E", "#B07CFF", "#C8C8C8" })
                Ok(Theme.Presets.Any(c => Theme.Hex(c) == hex), "preset " + hex);
        }
    }
}
