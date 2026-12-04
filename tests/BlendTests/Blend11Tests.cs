using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Tests for Blend 1.1.0 features and bug fixes.
    static partial class Test
    {
        static void SeekScrubber_()
        {
            // Paused scrub: silences audio (mute=yes, volume=0), throttles drag seeks, exact seek on release, restores exact mute & volume
            var p = new FakePlayer();
            p.State.Path = @"C:\v\clip.mp4"; p.State.Idle = false; p.State.Duration = 8.0; p.State.Paused = true; p.State.Volume = 82; p.State.Muted = false;
            p.Props["pause"] = "yes"; p.Props["volume"] = "82"; p.Props["mute"] = "no";

            var sc = new SeekScrubber();
            sc.Begin(p, 0.5, 1000);
            Ok(sc.Active && sc.MutedForScrub, "paused scrub activates and mutes");
            Eq("yes", p.Get("mute"), "muted during paused scrub");
            Eq("0", p.Get("volume"), "volume zeroed during paused scrub");
            Eq("seek 4 absolute+keyframes", p.Log.Last(), "initial preview seek");

            // Throttled moves (< 60ms) don't spam seeks
            p.Log.Clear();
            sc.Move(p, 0.7, 1020);
            sc.Move(p, 0.8, 1050);
            Eq(0, p.Log.Count, "moves inside throttle window are skipped");

            // Move past throttle fires one preview seek
            sc.Move(p, 0.85, 1070);
            Eq(1, p.Log.Count, "move past throttle sends one seek");
            Eq("seek 6.8 absolute+keyframes", p.Log[0], "throttled preview seek at 85%");

            // Release sends exact seek and puts mute & volume back exactly as they were
            p.Log.Clear();
            sc.End(p, 0.88);
            Ok(!sc.Active && !sc.MutedForScrub, "end clears active and mute state");
            Eq("seek 7.04 absolute+exact", p.Log.First(l => l.StartsWith("seek ")), "release does exact seek to 88% of 8s clip");
            Eq("82", p.Get("volume"), "original volume restored");
            Eq("no", p.Get("mute"), "original unmuted state restored");

            // Already muted at 50%: stays muted at 50% after release
            p.Props["volume"] = "50"; p.Props["mute"] = "yes"; p.State.Muted = true; p.State.Volume = 50;
            sc.Begin(p, 0.25, 2000);
            sc.End(p, 0.75);
            Eq("50", p.Get("volume"), "previously muted volume restored");
            Eq("yes", p.Get("mute"), "previously muted flag stays muted");

            // Playing scrub: does NOT mute audio
            p.Props["pause"] = "no"; p.State.Paused = false; p.Props["mute"] = "no"; p.State.Muted = false; p.Props["volume"] = "100";
            sc.Begin(p, 0.5, 3000);
            Ok(sc.Active && !sc.MutedForScrub, "playing scrub does not mute");
            Eq("no", p.Get("mute"), "mute untouched while playing");
            sc.End(p, 0.6);
            Eq("seek 4.8 absolute+exact", p.Log.Last(), "playing scrub also ends with exact seek");
        }

        static void BlackBars11_()
        {
            // 4:3 content baked into 16:9: crop side bars only, NEVER zoom/panscan (keeps subtitles intact)
            Eq(0.0, CropDetect.Panscan(1440, 1080, 1920, 1080), "4:3 in 16:9 fullscreen: no zoom");
            Eq(0.0, CropDetect.Panscan(1440, 1080, 2560, 1600), "4:3 in 16:10 screen: no zoom");
            Eq(0.0, CropDetect.Panscan(1440, 1080, 1500, 1000), "4:3 in 3:2 window: no zoom");
            Eq(0.0, CropDetect.Panscan(1920, 800, 1920, 1080), "21:9 in 16:9: keeps cinematic shape");
            Eq(1.0, CropDetect.Panscan(1920, 800, 2560, 1080), "21:9 in 21:9 ultrawide: fills screen");

            // Refit re-applies BOTH video-crop and panscan (e.g. after fullscreen toggle)
            var p = new FakePlayer();
            p.State.Path = @"C:\v\bleach.mkv"; p.State.Idle = false; p.State.Duration = 1440; p.State.VideoW = 1920; p.State.VideoH = 1080;
            var bb = new BlackBars(p, () => Task.FromResult<string>(null))
            {
                SampleOverride = (f, d) => Task.FromResult(Enumerable.Repeat(new CropRect(1440, 1080, 240, 0), 10).ToList()),
            };
            bb.SetAsync(true, 1100, 680).GetAwaiter().GetResult();
            Eq("1440x1080+240+0", p.Get("video-crop"), "4:3 baked side bars cropped");
            Eq("0", p.Get("panscan"), "4:3 does not zoom in windowed mode");

            p.Log.Clear();
            bb.Refit(1920, 1080);
            Ok(p.Log.Contains("set video-crop=1440x1080+240+0") && p.Log.Contains("set panscan=0"), "Refit re-applies both video-crop and panscan on fullscreen");

            // Zero VideoW before dimensions arrive must NOT permanently cache null
            var p2 = new FakePlayer();
            p2.State.Path = @"C:\v\slow.mkv"; p2.State.Idle = false; p2.State.Duration = 1440; p2.State.VideoW = 0; p2.State.VideoH = 0;
            int calls = 0;
            var bb2 = new BlackBars(p2, () => Task.FromResult<string>(null))
            {
                SampleOverride = (f, d) => { calls++; return Task.FromResult(Enumerable.Repeat(new CropRect(1440, 1080, 240, 0), 10).ToList()); },
            };
            bb2.SetAsync(true, 1920, 1080).GetAwaiter().GetResult();
            Eq(0, calls, "skips detection when video dimensions are not ready yet");
            p2.State.VideoW = 1920; p2.State.VideoH = 1080;
            bb2.ApplyForCurrentAsync(1920, 1080).GetAwaiter().GetResult();
            Eq(1, calls, "detects once dimensions arrive");
            Eq("1440x1080+240+0", p2.Get("video-crop"), "applies crop once dimensions arrive");
        }

        static void SubSync11_()
        {
            // Style named "Subtitle" or "Subtitles" must NOT be filtered out by SignStyle's "title" match
            var ass = SubSync.Intervals("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
                "Dialogue: 0,0:00:01.00,0:00:03.00,Subtitle,,0,0,0,,Ichigo!\n" +
                "Dialogue: 0,0:00:05.00,0:00:07.00,Subtitles,,0,0,0,,Watch out!\n" +
                "Dialogue: 0,0:00:09.00,0:00:11.00,Episode Title,,0,0,0,,The Day I Became a Shinigami\n");
            Eq("1.00-3.00 5.00-7.00", string.Join(" ", ass), "Subtitle/Subtitles style kept while Episode Title is skipped");

            // Borderline peak right at 0s -> "Subtitles already look in sync" without touching sub-delay
            var looks = new SubSync.Result { Offset = 0.05, Peak = 0.09, Z = 3.8, Lead = 0.025 };
            Eq(SubSync.Outcome.LooksInSync, looks.Outcome, "borderline near-zero peak classified as LooksInSync");
            Eq("Subtitles already look in sync", SubSync.Message(looks), "LooksInSync message");
            Ok(SubSync.Decide(looks, 0, out string msg) == null && msg == "Subtitles already look in sync", "Decide leaves delay alone and reports LooksInSync");

            // Detailed detection gives plain reasons for too few dialogue lines or silent audio
            var noDlg = SubSync.DetectDetailed(new byte[160000], 160000, "1\r\n00:00:01,000 --> 00:00:02,000\r\nHi\r\n");
            Ok(noDlg != null && noDlg.Outcome == SubSync.Outcome.NoMatch && SubSync.Message(noDlg).Contains("Not enough dialogue"), "too few dialogue lines explains why: " + SubSync.Message(noDlg));
            var talk = Talk(42, 600);
            var noSpeech = SubSync.DetectDetailed(new byte[600 * SubSync.SampleRate * 2], 600 * SubSync.SampleRate * 2, Srt(talk, 0, 42));
            Ok(noSpeech != null && SubSync.Message(noSpeech).Contains("No speech"), "silent audio explains why: " + SubSync.Message(noSpeech));

            // AudioArgs includes speech bandpass filter
            Ok(SubSyncRun.AudioArgs("ep1.mkv", 1).Contains("highpass=f=300,lowpass=f=3400"), "audio args apply speech bandpass filter");
        }

        static void SubtitleMatcher_()
        {
            string vid = @"C:\Anime\[SubsPlease] Show - 05 (1080p).mkv";
            Eq(5, SubtitleMatcher.EpisodeNumber(vid), "video episode 05");
            Eq(5, SubtitleMatcher.EpisodeNumber("Show - 05.ass"), "Show - 05.ass");
            Eq(5, SubtitleMatcher.EpisodeNumber("Show S01E05.srt"), "Show S01E05.srt");
            Eq(5, SubtitleMatcher.EpisodeNumber("05.ass"), "05.ass");
            Eq(5, SubtitleMatcher.EpisodeNumber("05.en.vtt"), "05.en.vtt");
            Eq(1, SubtitleMatcher.EpisodeNumber("[Erai-raws] Bleach - 001 [1080p][MultiSub].mkv"), "Bleach 001");

            // Exact unique matches
            Eq(@"C:\Anime\Show - 05.ass", SubtitleMatcher.MatchUnique(vid, new[] { @"C:\Anime\Show - 04.ass", @"C:\Anime\Show - 05.ass", @"C:\Anime\Show - 06.ass" }), "matches Show - 05.ass");
            Eq(@"C:\Anime\Subs\Show S01E05.srt", SubtitleMatcher.MatchUnique(vid, new[] { @"C:\Anime\Subs\Show S01E05.srt", @"C:\Anime\Subs\Show S01E06.srt" }), "matches Show S01E05.srt in Subs");
            Eq(@"C:\Anime\subtitles\05.ass", SubtitleMatcher.MatchUnique(vid, new[] { @"C:\Anime\subtitles\04.ass", @"C:\Anime\subtitles\05.ass" }), "matches 05.ass in subtitles");

            // Multiple matches for episode 5 -> load none (never guess wrong)
            Ok(SubtitleMatcher.MatchUnique(vid, new[] { @"C:\Anime\Show - 05.ass", @"C:\Anime\Subs\05.srt" }) == null, "multiple matches returns null");

            // Non-subtitle extensions ignored
            Ok(SubtitleMatcher.MatchUnique(vid, new[] { @"C:\Anime\05.txt", @"C:\Anime\05.mkv" }) == null, "non-subtitle files ignored");

            // Real folder test with Subs subfolder (tests NTFS case-insensitive deduplication of Subs vs subs)
            string dir = Path.Combine(sandbox, "submatch");
            string subDir = Path.Combine(dir, "Subs");
            Directory.CreateDirectory(subDir);
            string realVid = Path.Combine(dir, "[SubsPlease] Show - 05 (1080p).mkv");
            string realSub = Path.Combine(subDir, "05.ass");
            File.WriteAllText(realVid, "v");
            File.WriteAllText(realSub, "s");
            string found = SubtitleMatcher.FindForVideo(realVid);
            Ok(string.Equals(realSub, found, StringComparison.OrdinalIgnoreCase), "FindForVideo finds unique sub in Subs without double-counting case variants: " + found);

            // Adding a second matching sub in Subtitles causes FindForVideo to return null
            string subDir2 = Path.Combine(dir, "Subtitles");
            Directory.CreateDirectory(subDir2);
            File.WriteAllText(Path.Combine(subDir2, "Show S01E05.srt"), "s2");
            Ok(SubtitleMatcher.FindForVideo(realVid) == null, "FindForVideo returns null when two subfolders match");

            // MpvPlayer options include sub-file-paths
            var opts = MpvPlayer.Options(1, 100);
            var map = new Dictionary<string, string>();
            for (int i = 0; i < opts.GetLength(0); i++) map[opts[i, 0]] = opts[i, 1];
            Ok(map.ContainsKey("sub-file-paths") && map["sub-file-paths"].Contains("Subs") && map["sub-file-paths"].Contains("Subtitles"), "mpv sub-file-paths includes subfolders");
        }

        static void ResumeStore_()
        {
            string file = Path.Combine(sandbox, "resume.ini");
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
            {
                { @"C:\v\ep1.mkv", 500_000_000L },
                { @"C:\v\ep2.mkv", 600_000_000L },
            };
            long now = 10000;
            var store = new ResumeStore { SizeLookup = p => sizes.TryGetValue(p, out var sz) ? sz : -1, UtcNow = () => now++ };
            store.Load(file);

            // Under 30s: not saved
            store.RecordProgress(@"C:\v\ep1.mkv", 25, 1440, null);
            Ok(store.GetPosition(@"C:\v\ep1.mkv") == null && !store.IsWatched(@"C:\v\ep1.mkv"), "under 30s is not saved");

            // At 12:34 (754s): saved and round-trips
            store.RecordProgress(@"C:\v\ep1.mkv", 754, 1440, null);
            Eq(754.0, store.GetPosition(@"C:\v\ep1.mkv"), "position saved at 754s");
            var reload = new ResumeStore { SizeLookup = store.SizeLookup };
            reload.Load(file);
            Eq(754.0, reload.GetPosition(@"C:\v\ep1.mkv"), "position survives reload");

            // File size changed -> different key, no false resume
            sizes[@"C:\v\ep1.mkv"] = 500_000_999L;
            Ok(reload.GetPosition(@"C:\v\ep1.mkv") == null, "size change invalidates resume key");
            sizes[@"C:\v\ep1.mkv"] = 500_000_000L;

            // Reaching 92% marks finished and clears resume position
            store.RecordProgress(@"C:\v\ep1.mkv", 1325, 1440, null);
            Ok(store.GetPosition(@"C:\v\ep1.mkv") == null && store.IsWatched(@"C:\v\ep1.mkv"), "92% clears position and marks watched");

            // Reaching outro chapter marks finished and clears resume position
            var outro = new List<SkipSegment> { new SkipSegment(SkipKind.Outro, 1300, 1390) };
            store.RecordProgress(@"C:\v\ep2.mkv", 400, 1440, outro);
            Eq(400.0, store.GetPosition(@"C:\v\ep2.mkv"), "before outro saves position");
            store.RecordProgress(@"C:\v\ep2.mkv", 1302, 1440, outro);
            Ok(store.GetPosition(@"C:\v\ep2.mkv") == null && store.IsWatched(@"C:\v\ep2.mkv"), "outro chapter marks watched and clears position");

            // Mark as unwatched clears watched tick
            store.MarkUnwatched(@"C:\v\ep2.mkv");
            Ok(!store.IsWatched(@"C:\v\ep2.mkv"), "MarkUnwatched clears watched state");

            // Cap at 500 entries dropping oldest
            string capFile = Path.Combine(sandbox, "resume-cap.ini");
            var capStore = new ResumeStore { SizeLookup = _ => 12345L, UtcNow = () => now++ };
            capStore.Load(capFile);
            for (int i = 0; i < 515; i++) capStore.RecordProgress(@"C:\v\f" + i + ".mkv", 120, 1440, null);
            Eq(ResumeStore.MaxEntries, capStore.Count, "capped at 500 entries");
            Ok(capStore.GetPosition(@"C:\v\f0.mkv") == null && capStore.GetPosition(@"C:\v\f514.mkv") == 120, "oldest dropped, newest kept");

            // Missing or corrupt resume.ini never crashes
            string bad = Path.Combine(sandbox, "bad-resume.ini");
            File.WriteAllText(bad, "not|valid\n|||x|\nabc|def|ghi|1|C:\\x.mkv\n");
            var safe = new ResumeStore { SizeLookup = _ => 100 };
            safe.Load(bad);
            Eq(0, safe.Count, "corrupt resume.ini loads cleanly with 0 entries");
            safe.Load(Path.Combine(sandbox, "does-not-exist.ini"));
            Eq(0, safe.Count, "missing resume.ini loads cleanly");

            // Toast "Start over" fits cleanly inside Toast bounds
            using (var t = new Toast(1f, true))
            {
                int clicks = 0;
                t.Prepare("Resumed at 12:34", "Start over", () => clicks++);
                Ok(t.ActionRect.Width >= 70 && new Rectangle(Point.Empty, t.Size).Contains(t.ActionRect), "Start over button fits inside Toast: " + t.ActionRect + " in " + t.Size);
                t.Invoke_();
                Eq(1, clicks, "Start over click invokes callback");
            }
        }

        static void PlaybackFx_()
        {
            var p = new FakePlayer();
            var a4k = new Anime4KController(p, @"C:\shaders", Anime4KMode.Fast);
            a4k.Apply();
            string shadersBefore = p.Get("glsl-shaders");

            SmoothMotion.Apply(p, true);
            Eq("display-resample", p.Get("video-sync"), "smooth motion on: video-sync");
            Eq("yes", p.Get("interpolation"), "smooth motion on: interpolation");
            Eq("oversample", p.Get("tscale"), "smooth motion on: tscale");
            Eq(shadersBefore, p.Get("glsl-shaders"), "smooth motion keeps Anime4K shaders intact");

            SmoothMotion.Apply(p, false);
            Eq("no", p.Get("interpolation"), "smooth motion off: interpolation");
            Eq("audio", p.Get("video-sync"), "smooth motion off: video-sync");
            Eq("mitchell", p.Get("tscale"), "smooth motion off: tscale");
            Eq(shadersBefore, p.Get("glsl-shaders"), "turning off smooth motion still keeps Anime4K");

            p.Log.Clear();
            DialogueBoost.Apply(p, true);
            Eq("af add @blendboost:dynaudnorm=f=250:g=15", p.Log.Last(), "dialogue boost adds labelled filter");
            DialogueBoost.Apply(p, false);
            Eq("af remove @blendboost", p.Log.Last(), "dialogue boost removes by label only");

            // Settings round-trip for Stage 1 settings
            string sf = Path.Combine(sandbox, "s11.ini");
            var def = new Settings();
            Ok(def.ResumePlayback && !def.SmoothMotion && !def.DialogueBoost, "Stage 1 defaults: resume on, smooth motion & dialogue boost off");
            def.ResumePlayback = false; def.SmoothMotion = true; def.DialogueBoost = true;
            def.Save(sf);
            var back = Settings.Load(sf);
            Ok(!back.ResumePlayback && back.SmoothMotion && back.DialogueBoost, "Stage 1 settings round-trip");
        }

        static void Stage1Window_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680) };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                fake.State.Duration = 1440; fake.State.Position = 100; fake.State.Paused = false;
                f.Open(@"C:\v\ep1.mkv"); fake.Raise(); Pump(50);

                // Right-click menu Auto-skip intro & outro sync with Settings and save immediately
                var ctx = f.ContextPage((rows, keep) => { });
                var introItem = ctx.FirstOrDefault(i => i.Text == "Auto-skip intro");
                var outroItem = ctx.FirstOrDefault(i => i.Text == "Auto-skip outro");
                Ok(introItem != null && outroItem != null && !introItem.Selected && !outroItem.Selected, "context menu has Auto-skip intro & outro checkboxes");
                introItem.Click();
                Ok(st.AutoSkipIntro && Settings.Load().AutoSkipIntro, "Auto-skip intro saves immediately");
                outroItem.Click();
                Ok(st.AutoSkipOutro && Settings.Load().AutoSkipOutro, "Auto-skip outro saves immediately");
                ctx = f.ContextPage((rows, keep) => { });
                Ok(ctx.First(i => i.Text == "Auto-skip intro").Selected && ctx.First(i => i.Text == "Auto-skip outro").Selected, "context menu reflects checked state");

                // Audio menu has Dialogue boost toggle that applies filter and saves
                var audio = f.AudioPage((rows, keep) => { }, null);
                var boostItem = audio.FirstOrDefault(i => i.Text == "Dialogue boost");
                Ok(boostItem != null && !boostItem.On(), "Audio menu has Dialogue boost switch, off by default");
                fake.Log.Clear();
                boostItem.Click();
                Ok(st.DialogueBoost && Settings.Load().DialogueBoost && fake.Log.Contains("af add @blendboost:dynaudnorm=f=250:g=15"), "Dialogue boost turns on, applies filter, and saves");
                boostItem.Click();
                Ok(!st.DialogueBoost && !Settings.Load().DialogueBoost && fake.Log.Contains("af remove @blendboost"), "Dialogue boost turns off and removes filter by label");

                // Smooth motion applies live from ApplySettings
                st.SmoothMotion = true; f.ApplySettingsForTest();
                Ok(fake.Get("video-sync") == "display-resample" && fake.Get("interpolation") == "yes" && fake.Get("tscale") == "oversample", "Smooth motion applies live");
                st.SmoothMotion = false; f.ApplySettingsForTest();
                Ok(fake.Get("interpolation") == "no" && fake.Get("video-sync") == "audio", "Smooth motion restores defaults live");

                // Resume on open shows "Resumed at 12:34" with "Start over"
                f.ResumeForTest.SizeLookup = _ => 987654321L;
                f.ResumeForTest.RecordProgress(@"C:\v\ep5.mkv", 754, 1440, null);
                fake.Log.Clear();
                f.Open(@"C:\v\ep5.mkv"); Pump(80);
                Ok(fake.Log.Contains("seek 754 absolute+exact"), "reopening jumps to saved spot");
                Ok(f.SkipToastForTest.Visible && f.SkipToastForTest.Message == "Resumed at 12:34" && f.SkipToastForTest.ActionText == "Start over", "shows Resumed at 12:34 toast with Start over");
                fake.Log.Clear();
                f.SkipToastForTest.Invoke_();
                Ok(fake.Log.Contains("seek 0 absolute+exact") && f.ResumeForTest.GetPosition(@"C:\v\ep5.mkv") == null, "Start over seeks to 0 and clears saved position");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }
    }
}
