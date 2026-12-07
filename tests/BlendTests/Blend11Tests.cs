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
            // Single-in-flight scrub: silences audio during BOTH paused and playing scrubs,
            // sends at most one seek in flight at a time, coalesces to latest position on seek completion,
            // exact seek on release, and restores exact mute & volume afterwards.
            var p = new FakePlayer();
            p.State.Path = @"C:\v\clip.mp4"; p.State.Idle = false; p.State.Duration = 8.0; p.State.Paused = true; p.State.Volume = 82; p.State.Muted = false;

            var sc = new SeekScrubber();
            sc.Begin(p, 0.5, 1000);
            Ok(sc.Active && sc.MutedForScrub && sc.SeekInFlight, "paused scrub activates, mutes, and marks seek in flight");
            Eq("yes", p.Get("mute"), "muted during paused scrub");
            Eq("0", p.Get("volume"), "volume zeroed during paused scrub");
            Eq("seek 4 absolute+keyframes", p.Log.Last(), "initial preview seek");

            // While a seek is in flight, multiple moves do NOT queue extra seeks — only latest position is kept
            p.Log.Clear();
            sc.Move(p, 0.6, 1070);
            sc.Move(p, 0.7, 1140);
            sc.Move(p, 0.85, 1210);
            Eq(0, p.Log.Count, "moves while seek is in flight do not queue extra seeks");

            // When mpv finishes the seek, exactly ONE seek for the latest position (0.85) is dispatched
            sc.OnSeekComplete(p, 1250);
            Eq(1, p.Log.Count, "seek completion dispatches latest pending position");
            Eq("seek 6.8 absolute+keyframes", p.Log[0], "coalesced preview seek at 85%");
            Ok(sc.SeekInFlight, "new seek is now in flight");

            // Release sends exact seek, sets Settling until seek completes, and puts mute & volume back
            p.Log.Clear();
            sc.End(p, 0.88, 1300);
            Ok(!sc.Active && !sc.MutedForScrub && sc.Settling, "end clears active/mute and marks settling");
            Eq("seek 7.04 absolute+exact", p.Log.First(l => l.StartsWith("seek ")), "release does exact seek to 88% of 8s clip");
            Eq("82", p.Get("volume"), "original volume restored");
            Eq("no", p.Get("mute"), "original unmuted state restored");
            sc.OnSeekComplete(p, 1350);
            Ok(!sc.Settling, "seek completion clears settling");

            // Already muted at 50%: stays muted at 50% after release
            p.State.Muted = true; p.State.Volume = 50;
            sc.Begin(p, 0.25, 2000);
            sc.End(p, 0.75, 2100);
            Eq("50", p.Get("volume"), "previously muted volume restored");
            Eq("yes", p.Get("mute"), "previously muted flag stays muted");

            // Playing scrub ALSO silences audio during drag and restores exact mute/volume afterwards
            p.State.Paused = false; p.State.Muted = false; p.State.Volume = 100;
            sc.Begin(p, 0.5, 3000);
            Ok(sc.Active && sc.MutedForScrub, "playing scrub also mutes audio during drag");
            Eq("yes", p.Get("mute"), "muted while dragging playing video");
            Eq("0", p.Get("volume"), "volume zeroed while dragging playing video");
            sc.End(p, 0.6, 3100);
            Eq("100", p.Get("volume"), "playing scrub restores volume");
            Eq("no", p.Get("mute"), "playing scrub restores mute");
            Ok(p.Log.Contains("seek 4.8 absolute+exact"), "playing scrub ends with exact seek");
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
            Ok(p.Log.Last().StartsWith("af add @blendvoice:"), "dialogue boost adds labelled filter");
            DialogueBoost.Apply(p, false);
            Eq("af remove @blendvoice", p.Log.Last(), "dialogue boost removes by label only");

            // Settings round-trip for Stage 1 settings
            string sf = Path.Combine(sandbox, "s11.ini");
            var def = new Settings();
            Ok(def.ResumePlayback && !def.SmoothMotion && def.DialogueBoost == DialogueBoostLevel.Off, "Stage 1 defaults: resume on, smooth motion & dialogue boost off");
            def.ResumePlayback = false; def.SmoothMotion = true; def.DialogueBoost = DialogueBoostLevel.Medium;
            def.Save(sf);
            var back = Settings.Load(sf);
            Ok(!back.ResumePlayback && back.SmoothMotion && back.DialogueBoost == DialogueBoostLevel.Medium, "Stage 1 settings round-trip");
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
                var ctx = f.AutoSkipPage((rows, keep) => { }, null);
                var introItem = ctx.FirstOrDefault(i => i.Text == "Auto-skip intro");
                var outroItem = ctx.FirstOrDefault(i => i.Text == "Auto-skip outro");
                Ok(introItem != null && outroItem != null && !introItem.Selected && !outroItem.Selected, "context menu has Auto-skip intro & outro checkboxes");
                introItem.Click();
                Ok(st.AutoSkipIntro && Settings.Load().AutoSkipIntro, "Auto-skip intro saves immediately");
                outroItem.Click();
                Ok(st.AutoSkipOutro && Settings.Load().AutoSkipOutro, "Auto-skip outro saves immediately");
                ctx = f.AutoSkipPage((rows, keep) => { }, null);
                Ok(ctx.First(i => i.Text == "Auto-skip intro").Selected && ctx.First(i => i.Text == "Auto-skip outro").Selected, "context menu reflects checked state");

                // Audio menu has Dialogue boost submenu that applies filter and saves
                var audio = f.AudioPage((rows, keep) => { }, null);
                var boostItem = audio.FirstOrDefault(i => i.Text == "Dialogue boost");
                Ok(boostItem != null && boostItem.Detail == "Off", "Audio menu has Dialogue boost link, off by default");
                var boostPage = f.DialogueBoostPage((rows, keep) => { }, null);
                var medItem = boostPage.FirstOrDefault(i => i.Text == "Medium");
                var offItem = boostPage.FirstOrDefault(i => i.Text == "Off");
                fake.Log.Clear();
                medItem.Click();
                Ok(st.DialogueBoost == DialogueBoostLevel.Medium && Settings.Load().DialogueBoost == DialogueBoostLevel.Medium && fake.Log.Any(x => x.StartsWith("af add @blendvoice:")), "Dialogue boost turns on, applies filter, and saves");
                offItem.Click();
                Ok(st.DialogueBoost == DialogueBoostLevel.Off && Settings.Load().DialogueBoost == DialogueBoostLevel.Off && fake.Log.Contains("af remove @blendvoice"), "Dialogue boost turns off and removes filter by label");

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

        static void Stage2Logic_()
        {
            // ---- Custom seek step: defaults, clamp, round-trip, ShortcutMap.LabelFor
            var def = new Settings();
            Eq(5, def.SeekShort, "default short seek 5s");
            Eq(30, def.SeekLong, "default long seek 30s");
            Ok(!def.NewWindow && def.SeekPreview, "Stage 2 defaults: NewWindow off, SeekPreview on");

            string sf = Path.Combine(sandbox, "s11-stage2.ini");
            def.SeekShort = 12; def.SeekLong = 90; def.NewWindow = true; def.SeekPreview = false;
            def.Save(sf);
            var back = Settings.Load(sf);
            Eq(12, back.SeekShort, "SeekShort round-trip");
            Eq(90, back.SeekLong, "SeekLong round-trip");
            Ok(back.NewWindow && !back.SeekPreview, "NewWindow & SeekPreview round-trip");

            File.WriteAllText(sf, "seekshort=0\nseeklong=999\n");
            var clamped = Settings.Load(sf);
            Eq(Settings.MinSeekShort, clamped.SeekShort, "SeekShort clamps to 1");
            Eq(Settings.MaxSeekLong, clamped.SeekLong, "SeekLong clamps to 300");

            Eq("Back 1 second", ShortcutMap.LabelFor("back", 1, 30), "singular 1 second");
            Eq("Forward 12 seconds", ShortcutMap.LabelFor("forward", 12, 30), "custom short seek label");
            Eq("Back 90 seconds", ShortcutMap.LabelFor("back30", 5, 90), "custom long seek label");
            Eq("Forward 90 seconds", ShortcutMap.LabelFor("forward30", 5, 90), "custom forward long seek label");

            // ---- Multi-window Settings diff-based merge-save
            string mf = Path.Combine(sandbox, "multi-settings.ini");
            var seed = new Settings { Volume = 100, Theme = "dark", Anime4K = Anime4KMode.Off };
            seed.Save(mf);

            var win1 = Settings.Load(mf);
            var win2 = Settings.Load(mf);

            win1.Volume = 72;
            win1.Save(mf);

            win2.Theme = "oled";
            win2.Save(mf);

            win1.Anime4K = Anime4KMode.HQ;
            win1.Save(mf);

            var final = Settings.Load(mf);
            Eq(72, final.Volume, "multi-window merge keeps win1 volume");
            Eq("oled", final.Theme, "multi-window merge keeps win2 theme");
            Eq(Anime4KMode.HQ, final.Anime4K, "multi-window merge keeps win1 anime4k");

            // ---- SeekThumbCache: NearestIndex, FfmpegArgs, <60s skip, cached strip load
            Eq(0, SeekThumbCache.NearestIndex(0, 10), "0s -> frame 0");
            Eq(0, SeekThumbCache.NearestIndex(4.9, 10), "4.9s -> frame 0");
            Eq(1, SeekThumbCache.NearestIndex(5.1, 10), "5.1s -> frame 1");
            Eq(9, SeekThumbCache.NearestIndex(500, 10), "clamps to last frame");
            Eq(-1, SeekThumbCache.NearestIndex(10, 0), "empty strip -> -1");

            string ffa = SeekThumbCache.FrameFfmpegArgs(@"C:\v\ep1.mkv", 20, VideoColorKind.Sdr);
            Ok(ffa.Contains("-hwaccel none") && ffa.Contains("-threads 1") && ffa.Contains("-noaccurate_seek") && ffa.Contains("-c:v png") && ffa.Contains("160:90"), "seek preview SDR ffmpeg args: " + ffa);
            string ffaHdr = SeekThumbCache.FrameFfmpegArgs(@"C:\v\hdr.mkv", 20, VideoColorKind.Hdr);
            Ok(ffaHdr.Contains("tonemap=tonemap=hable") && ffaHdr.Contains("zscale=t=linear") && ffaHdr.Contains("format=rgb24"), "seek preview HDR tonemap args: " + ffaHdr);
            Eq(VideoColorKind.Hdr, SeekThumbCache.ClassifyColor("color_transfer=smpte2084\ncolor_primaries=bt2020\n"), "detects HDR10 PQ");
            Eq(VideoColorKind.DolbyVisionProfile5, SeekThumbCache.ClassifyColor("side_data_type=DOVI configuration record\ndv_profile=5\n"), "detects DoVi Profile 5");
            Eq(VideoColorKind.Sdr, SeekThumbCache.ClassifyColor("color_transfer=bt709\n"), "detects SDR");
            Eq(18.0, SeekThumbCache.IntervalFor(1620), "27-min 4K video caps to 90 frames (18s interval)");
            Ok(!SeekThumbCache.IsValidPngBytes(new byte[] { 1, 2, 3, 4 }), "rejects invalid PNG bytes");

            string shortVid = Path.Combine(sandbox, "short.mp4");
            File.WriteAllText(shortVid, "short video bytes");
            using (var stc = new SeekThumbCache(() => null))
            {
                bool okShort = stc.PrepareAsync(shortVid, 45, CancellationToken.None).GetAwaiter().GetResult();
                Ok(!okShort && stc.GetFrame(shortVid, 10) == null, "files under 1 minute are skipped");

                // Pre-populated cached PNG strip loads immediately without ffmpeg
                string longVid = Path.Combine(sandbox, "long.mp4");
                File.WriteAllText(longVid, "long video bytes");
                string stripDir = SeekThumbCache.StripDirFor(longVid);
                Directory.CreateDirectory(stripDir);
                using (var bmp = new Bitmap(160, 90))
                {
                    bmp.Save(Path.Combine(stripDir, "f0001.png"), System.Drawing.Imaging.ImageFormat.Png);
                    bmp.Save(Path.Combine(stripDir, "f0002.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                File.WriteAllText(Path.Combine(stripDir, "done.txt"), "10");

                bool okCached = stc.PrepareAsync(longVid, 120, CancellationToken.None).GetAwaiter().GetResult();
                Ok(okCached && stc.IsReadyFor(longVid), "loads existing cached PNG strip");
                var frame = stc.GetFrame(longVid, 11);
                Ok(frame != null && frame.Width == 160 && frame.Height == 90, "returns nearest 160x90 cached PNG frame");
                try { Directory.Delete(stripDir, true); } catch { }
            }
        }

        static void Stage2Window_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680), SeekShort = 10, SeekLong = 60 };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                string dir = Path.Combine(sandbox, "stopafter");
                Directory.CreateDirectory(dir);
                string ep1 = Path.Combine(dir, "Show - 01.mkv");
                string ep2 = Path.Combine(dir, "Show - 02.mkv");
                File.WriteAllText(ep1, "v1");
                File.WriteAllText(ep2, "v2");

                fake.State.Duration = 1440; fake.State.Position = 100; fake.State.Paused = false;
                f.Open(ep1); Pump(50);

                // Custom seek step used by keys and context menu
                fake.Log.Clear();
                f.HandleKey(Keys.Right);
                Eq("seek 10 relative+exact", fake.Log.Last(), "Right uses custom SeekShort=10");
                f.HandleKey(Keys.Left);
                Eq("seek -10 relative+exact", fake.Log.Last(), "Left uses custom SeekShort=-10");
                f.HandleKey(Keys.Shift | Keys.Right);
                Eq("seek 60 relative+exact", fake.Log.Last(), "Shift+Right uses custom SeekLong=60");
                f.HandleKey(Keys.J);
                Eq("seek -60 relative+exact", fake.Log.Last(), "J uses custom SeekLong=-60");

                var seekMenu = f.SeekPage(null);
                Ok(seekMenu.Any(i => i.Text == "Forward 10 seconds") && seekMenu.Any(i => i.Text == "Back 60 seconds"), "Context menu reflects custom seek steps");

                // Stop after this episode: arms indicator, prevents advancing Up next on EOF, pauses, disarms itself
                var stopItem = f.AutoSkipPage((rows, keep) => { }, null).FirstOrDefault(i => i.Text == "Stop after this episode");
                Ok(stopItem != null && !stopItem.Selected, "Context menu has Stop after this episode");
                stopItem.Click();
                Ok(f.StopAfterCurrentForTest && f.TopForTest.StopAfterCurrent && f.BarForTest.StopAfterCurrent, "arming sets indicator on TopBar and BottomBar");
                Ok(f.BarForTest.Tip("queue").Contains("stopping after this episode"), "queue tooltip reflects armed state");

                fake.Log.Clear();
                fake.State.Position = 1440; fake.State.Eof = true;
                fake.Raise(); Pump(80);
                Ok(!f.StopAfterCurrentForTest && !f.TopForTest.StopAfterCurrent && !f.BarForTest.StopAfterCurrent, "disarms itself after episode ends");
                Ok(!fake.Log.Any(l => l.StartsWith("load ")), "does not advance to ep2 when Stop after was armed");
                Eq("yes", fake.Get("pause"), "stays paused at the end");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }

        static void StageAFollowUp_()
        {
            // ---- Multi-monitor WindowFit.RescaleRect
            var fromWork = new Rectangle(0, 0, 2560, 1540);
            var toWork = new Rectangle(2560, 0, 2560, 1400);
            var scaled = WindowFit.RescaleRect(new Rectangle(640, 320, 1200, 750), fromWork, toWork, 1.5f, 1.0f, new Size(560, 360));
            Eq(800, scaled.Width, "RescaleRect scales width proportionally across DPI (150% -> 100%)");
            Eq(500, scaled.Height, "RescaleRect scales height proportionally across DPI");
            Ok(toWork.Contains(scaled), "RescaleRect stays inside target monitor work area: " + scaled);

            // ---- Native.MakeLParam handles negative multi-monitor coordinates cleanly
            var negPt = new Point(-320, -140);
            var lp = Native.MakeLParam(negPt);
            Eq(negPt, Native.LParamPoint(lp), "MakeLParam/LParamPoint round-trips negative coords");

            // ---- Empty screen + strict key guard + delayed PlaybackRestart resume
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer { AutoPlaybackRestart = false };
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680) };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                Ok(f.EmptyForTest.Visible && !f.EmptyForTest.TabStop, "EmptyView is visible and non-focusable when no media is open");
                Ok(f.EmptyForTest.BrowseRect.Width > 80 && f.EmptyForTest.BrowseRect.Height > 24, "EmptyView has a centred Browse button");

                // Playback & arrow/modifier keys do NOTHING when no media is open and no recent history exists (never open file picker)
                f.RecentMediaForTest.Clear();
                fake.Log.Clear();
                Ok(!f.HandleKey(Keys.Space), "Space ignored when no media open");
                Ok(!f.HandleKey(Keys.Enter), "Enter ignored when no media open");
                Ok(!f.HandleKey(Keys.Left), "Left ignored when no media open");
                Ok(!f.HandleKey(Keys.Right), "Right ignored when no media open");
                Ok(!f.HandleKey(Keys.Shift | Keys.Left), "Shift+Left ignored when no media open");
                Ok(!f.HandleKey(Keys.Shift | Keys.Right), "Shift+Right ignored when no media open");
                Ok(!f.HandleKey(Keys.Up), "Up ignored when no media open");
                Eq(0, fake.Log.Count, "no mpv commands sent when no media open");

                // Heavy file resume waits for BOTH FileLoaded AND PlaybackRestart + Duration > 0
                f.ResumeForTest.SizeLookup = _ => 4_000_000_000L;
                f.ResumeForTest.RecordProgress(@"C:\v\heavy4k.mkv", 612, 1620, null);
                fake.State.Duration = 0;
                fake.Log.Clear();
                f.Open(@"C:\v\heavy4k.mkv"); Pump(60);
                Ok(!fake.Log.Any(l => l.StartsWith("seek ")), "does not send resume seek before PlaybackRestart & duration");
                Ok(!f.EmptyForTest.Visible, "EmptyView hides once a file opens");

                fake.State.Duration = 1620;
                fake.RaisePlaybackRestart(); Pump(60);
                Ok(fake.Log.Contains("seek 612 absolute+exact"), "sends exact resume seek once PlaybackRestart + duration arrive");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }

        static void StageB_()
        {
            // ---- Zoom step: 2%, 5%, 10% (default), 25%, limits 50%..400%, snap to 100%, shortcut hints
            var def = new Settings();
            Eq(10, def.ZoomStep, "default zoom step is 10%");
            string zf = Path.Combine(sandbox, "zoomstep.ini");
            def.ZoomStep = 2; def.Save(zf);
            Eq(2, Settings.Load(zf).ZoomStep, "ZoomStep=2 round-trips");
            File.WriteAllText(zf, "zoomstep=17\n");
            Eq(10, Settings.Load(zf).ZoomStep, "invalid zoomstep falls back to 10");

            var z2 = new VideoZoom { StepPercent = 2 };
            z2.Step(1); Eq(102, z2.Percent, "2% step up -> 102%");
            z2.Step(-1); Eq(100, z2.Percent, "2% step back -> 100%");
            z2.Step(-1); Eq(98, z2.Percent, "2% step down -> 98%");
            z2.Step(2); Eq(100, z2.Percent, "crossing 100% snaps to 100%");

            var z5 = new VideoZoom { StepPercent = 5 };
            z5.Step(1); Eq(105, z5.Percent, "5% step up -> 105%");
            z5.Step(-2); Eq(100, z5.Percent, "5% crossing 100% snaps to 100%");

            var z25 = new VideoZoom { StepPercent = 25 };
            z25.Step(1); Eq(125, z25.Percent, "25% step up -> 125%");
            for (int i = 0; i < 20; i++) z25.Step(1);
            Eq(400, z25.Percent, "caps at 400%");
            for (int i = 0; i < 20; i++) z25.Step(-1);
            Eq(50, z25.Percent, "floors at 50%");

            Eq("Zoom in (5%)", ShortcutMap.LabelFor("zoomin", 5, 30, 5), "zoom in hint shows step");
            Eq("Zoom out (25%)", ShortcutMap.LabelFor("zoomout", 5, 30, 25), "zoom out hint shows step");

            // ---- Custom accent colour, HSV/RGB math, dynamic ContrastInk
            ColorPickerForm.RgbToHsv(Color.FromArgb(255, 80, 180), out double h, out double s, out double v);
            var back = ColorPickerForm.HsvToRgb(h, s, v);
            Ok(Math.Abs(back.R - 255) <= 1 && Math.Abs(back.G - 80) <= 1 && Math.Abs(back.B - 180) <= 1, "HSV <-> RGB round-trips cleanly: " + back);

            var lightInk = Theme.ContrastInk(Color.FromArgb(20, 30, 60));
            var darkInk = Theme.ContrastInk(Color.FromArgb(242, 193, 78));
            Ok(lightInk.R > 200, "dark custom accent gets light readable text");
            Ok(darkInk.R < 40, "bright accent gets dark readable text");

            // ---- Default dark grey-blue accent + logo follows accent
            var prevAccent = Theme.Accent;
            try
            {
                Theme.SetAccent(Theme.DefaultAccent);
                Ok(Logo.IsDefaultAccent, "default accent flagged as default");
                Eq(Logo.DefaultTileA, Logo.LogoA, "default accent keeps original LogoA (#284D73)");
                Eq(Logo.DefaultTileB, Logo.LogoB, "default accent keeps original LogoB (#13202F)");

                using (var bmp = new Bitmap(64, 64))
                using (var g = Graphics.FromImage(bmp))
                    Logo.Draw(g, new RectangleF(0, 0, 30, 30));
                Ok(Logo.CacheCount >= 1, "Logo.Draw caches rendered bitmap per size");

                var pink = Color.FromArgb(255, 92, 158);
                Theme.SetAccent(pink);
                Ok(!Logo.IsDefaultAccent, "non-default accent clears default flag");
                Eq(0, Logo.CacheCount, "accent change clears logo bitmap cache");
                Eq(Theme.Mix(pink, Color.Black, 0.55f), Logo.LogoA, "non-default LogoA = Mix(accent, Black, 0.55)");
                Eq(Theme.Mix(pink, Color.White, 0.08f), Logo.LogoB, "non-default LogoB = Mix(accent, White, 0.08)");
            }
            finally { Theme.SetAccent(prevAccent); }
        }

        static void StageC_()
        {
            // ---- Settings defaults: AniSkip and DiscordRpc both OFF by default
            var def = new Settings();
            Ok(!def.AniSkip && !def.DiscordRpc, "AniSkip and DiscordRpc are off by default");
            string sf = Path.Combine(sandbox, "stagec.ini");
            def.AniSkip = true; def.DiscordRpc = true; def.Save(sf);
            var back = Settings.Load(sf);
            Ok(back.AniSkip && back.DiscordRpc, "AniSkip and DiscordRpc round-trip");

            // ---- AniSkip filename parsing (English, S02E05, v2, Arabic, Japanese)
            var p1 = AniSkipService.ParseFileName(@"[SubsPlease] Sousou no Frieren - 05 [1080p].mkv");
            Eq("Sousou no Frieren", p1.Title, "parses [Group] Show - 05 [1080p] title");
            Eq(5, p1.Episode, "parses [Group] Show - 05 [1080p] ep");

            var p2 = AniSkipService.ParseFileName(@"Cyberpunk.Edgerunners.S02E02.2160p.NF.WEB-DL.DDP5.1.DV.HDR.H.265.mkv");
            Eq("Cyberpunk Edgerunners", p2.Title, "parses scene S02E02 title");
            Eq(2, p2.Season, "parses S02");
            Eq(2, p2.Episode, "parses E02");

            var p3 = AniSkipService.ParseFileName(@"Show - 05v2.mkv");
            Eq("Show", p3.Title, "parses Show - 05v2 title");
            Eq(5, p3.Episode, "parses 05v2 ep");

            var p4 = AniSkipService.ParseFileName(@"[Group] 葬送のフリーレン - 12 [1080p].mkv");
            Eq("葬送のフリーレン", p4.Title, "preserves Japanese title");
            Eq(12, p4.Episode, "parses Japanese ep");

            var p5 = AniSkipService.ParseFileName(@"هجوم العمالقة - 07.mkv");
            Eq("هجوم العمالقة", p5.Title, "preserves Arabic title");
            Eq(7, p5.Episode, "parses Arabic ep");

            // ---- Additional real-world filename cases (BUG-05)
            var p6 = AniSkipService.ParseFileName(@"AnimePahe_Code_Geass_-_Hangyaku_no_Lelouch_R2_-_06_BD_1080p_OZR.mp4");
            Eq("Code Geass - Hangyaku no Lelouch R2", p6.Title, "normalizes underscores and strips AnimePahe prefix");
            Eq(6, p6.Episode, "parses AnimePahe episode number");

            var p7 = AniSkipService.ParseFileName(@"[Reaktor] Fullmetal Alchemist Brotherhood - E01 v2 [1080p][x265][10-bit][Dual-Audio].mkv");
            Eq("Fullmetal Alchemist Brotherhood", p7.Title, "parses - E01 v2 title");
            Eq(1, p7.Episode, "parses - E01 v2 episode");

            var p8 = AniSkipService.ParseFileName(@"[MTBB] Hibike! Euphonium S2 - 02 [EEBB2A75].mkv");
            Eq("Hibike! Euphonium", p8.Title, "strips trailing S2 from base title");
            Eq(2, p8.Season, "extracts Season 2 from trailing S2");
            Eq(2, p8.Episode, "parses Hibike S2 episode");

            var p9 = AniSkipService.ParseFileName(@"C:\Anime\Frieren\S01E01.mkv");
            Eq("Frieren", p9.Title, "falls back to parent folder name for bare S01E01");
            Eq(1, p9.Season, "bare S01E01 season");
            Eq(1, p9.Episode, "bare S01E01 episode");

            var p10 = AniSkipService.ParseFileName(@"C:\Anime\Hibike Euphonium\Season 2\S02E03.mkv");
            Eq("Hibike Euphonium", p10.Title, "walks past Season 2 folder to show folder");
            Eq(2, p10.Season, "keeps Season 2 from bare S02E03");
            Eq(3, p10.Episode, "keeps ep 3 from bare S02E03");

            // ---- AniList GraphQL parsing
            string aniListJson = "{\"data\":{\"Page\":{\"media\":[{\"idMal\":52991,\"format\":\"TV\",\"episodes\":28,\"title\":{\"romaji\":\"Sousou no Frieren\",\"english\":\"Frieren: Beyond Journey's End\",\"native\":\"葬送のフリーレン\"},\"synonyms\":[\"Frieren\"]},{\"idMal\":99999,\"format\":\"ONA\",\"episodes\":10,\"title\":{\"romaji\":\"Frieren Mini Anime\",\"english\":null,\"native\":null},\"synonyms\":[]}]}}}";
            var alCands = AniSkipService.ParseAniListResults(aniListJson);
            Eq(2, alCands.Count, "parses AniList GraphQL candidates");
            Eq(52991, AniSkipService.PickBestMalId("Sousou no Frieren", null, alCands), "AniList picks clear exact match");
            Eq(28, alCands[0].Episodes, "AniList parses episode count");

            // ---- Jikan matching: clear winner vs ambiguous rejection
            string jikanJson = "{\"data\":[{\"mal_id\":52991,\"title\":\"Sousou no Frieren\",\"title_english\":\"Frieren: Beyond Journey's End\",\"title_japanese\":\"葬送のフリーレン\",\"type\":\"TV\"},{\"mal_id\":99999,\"title\":\"Frieren Mini Anime\",\"type\":\"ONA\"}]}";
            var cands = AniSkipService.ParseJikanResults(jikanJson);
            Eq(2, cands.Count, "parses Jikan candidates");
            Eq(52991, AniSkipService.PickBestMalId("Sousou no Frieren", null, cands), "picks clear exact match");
            Eq(52991, AniSkipService.PickBestMalId("葬送のフリーレン", null, cands), "picks Japanese title match");

            var ambiguous = new List<JikanCandidate>
            {
                new JikanCandidate { MalId = 1, Title = "Alpha Show", Type = "TV" },
                new JikanCandidate { MalId = 2, Title = "Alpha Show", Type = "TV" },
            };
            Ok(AniSkipService.PickBestMalId("Alpha Show", null, ambiguous) == null, "rejects exact ties safely");

            // Season 2 sequel must NOT be disqualified against Season 1 (BUG-05)
            var s2Cands = new List<JikanCandidate>
            {
                new JikanCandidate { MalId = 61990, Title = "Cyberpunk: Edgerunners 2", Type = "ONA" },
                new JikanCandidate { MalId = 42310, Title = "Cyberpunk: Edgerunners", Type = "ONA" },
            };
            Eq(61990, AniSkipService.PickBestMalId("Cyberpunk Edgerunners", 2, s2Cands), "picks Season 2 over Season 1 cleanly");

            // Partial-chapter merging: real chapter markers win, AniSkip fills missing OP or ED (BUG-06)
            var chOnlyEd = new List<SkipSegment> { new SkipSegment(SkipKind.Outro, 1340, 1430) };
            var onlineBoth = new List<SkipSegment>
            {
                new SkipSegment(SkipKind.Intro, 90, 180),
                new SkipSegment(SkipKind.Outro, 1330, 1420),
            };
            var merged = AniSkipService.MergeSegments(chOnlyEd, onlineBoth);
            Eq(2, merged.Count, "partial chapter merge fills missing Intro while keeping chapter Outro");
            Eq(SkipKind.Intro, merged[0].Kind, "merged[0] is online Intro");
            Eq(90.0, merged[0].Start, "online Intro start preserved");
            Eq(SkipKind.Outro, merged[1].Kind, "merged[1] is chapter Outro");
            Eq(1340.0, merged[1].Start, "real chapter Outro takes priority over online Outro");
            var weak = new List<JikanCandidate>
            {
                new JikanCandidate { MalId = 10, Title = "Totally Unrelated Movie", Type = "Movie" },
            };
            Ok(AniSkipService.PickBestMalId("Cyberpunk Edgerunners", 2, weak) == null, "rejects poor match");

            // ---- AniSkip v2 skip-times parsing + episode length tolerance
            string aniJson = "{\"found\":true,\"results\":[{\"interval\":{\"startTime\":0,\"endTime\":96.252},\"skipType\":\"op\",\"episodeLength\":1440.022},{\"interval\":{\"startTime\":1330.583,\"endTime\":1421.21},\"skipType\":\"ed\",\"episodeLength\":1426.06}]}";
            var segs = AniSkipService.ParseSkipTimes(aniJson, 1440);
            Eq(2, segs.Count, "accepts both OP and ED when episode length matches (~1440s)");
            Eq(SkipKind.Intro, segs[0].Kind, "op -> Intro");
            Eq(SkipKind.Outro, segs[1].Kind, "ed -> Outro");
            var mismatch = AniSkipService.ParseSkipTimes(aniJson, 2400);
            Eq(0, mismatch.Count, "rejects skip times when file length differs substantially");

            // ---- AniSkip AniList primary + Jikan fallback + episodeLength=0 + never caching timeouts
            string cacheFile = Path.Combine(sandbox, "aniskip.ini");
            int aniListCalls = 0, jikanCalls = 0;
            string lastSkipUrl = null;
            var svc = new AniSkipService(cacheFile)
            {
                PostOverride = (url, body, ct) =>
                {
                    if (url.Contains("anilist.co")) { aniListCalls++; return aniListJson; }
                    return null;
                },
                FetchOverride = (url, ct) =>
                {
                    if (url.Contains("jikan.moe")) { jikanCalls++; return jikanJson; }
                    if (url.Contains("aniskip.com")) { lastSkipUrl = url; return aniJson; }
                    return null;
                },
            };
            var r1 = svc.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 01 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(2, r1.Count, "lookup resolves MAL id via AniList and skip times");
            Eq(1, aniListCalls, "called AniList GraphQL once");
            Eq(0, jikanCalls, "did not call Jikan when AniList succeeded");
            Ok(lastSkipUrl != null && lastSkipUrl.Contains("episodeLength=0"), "requests episodeLength=0 from api.aniskip.com");
            var r2 = svc.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 02 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(2, r2.Count, "second episode returns skip times");
            Eq(1, aniListCalls, "second episode reused in-memory MAL id cache without calling AniList");

            var svc2 = new AniSkipService(cacheFile)
            {
                PostOverride = (url, body, ct) => throw new Exception("should not call anilist"),
                FetchOverride = (url, ct) => url.Contains("aniskip.com") ? aniJson : throw new Exception("should not call jikan"),
            };
            var r3 = svc2.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 03 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(2, r3.Count, "reloaded service reads MAL id from aniskip.ini disk cache");

            // Network timeout failure must NOT be cached: retry succeeds once network returns
            string cacheFile2 = Path.Combine(sandbox, "aniskip_retry.ini");
            bool online = false;
            var svcRetry = new AniSkipService(cacheFile2)
            {
                PostOverride = (url, body, ct) => online ? aniListJson : null,
                FetchOverride = (url, ct) => !online ? null : url.Contains("aniskip.com") ? aniJson : null,
            };
            var fail1 = svcRetry.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 01 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(0, fail1.Count, "returns empty on network timeout");
            Ok(!File.Exists(cacheFile2), "timeout failure never writes aniskip.ini");
            online = true;
            var okAfterRetry = svcRetry.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 01 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(2, okAfterRetry.Count, "retry after timeout succeeds without stale negative cache");

            // Jikan fallback works if AniList times out
            string cacheFile3 = Path.Combine(sandbox, "aniskip_fallback.ini");
            int fbJikan = 0;
            var svcFb = new AniSkipService(cacheFile3)
            {
                PostOverride = (url, body, ct) => null,
                FetchOverride = (url, ct) =>
                {
                    if (url.Contains("jikan.moe")) { fbJikan++; return jikanJson; }
                    if (url.Contains("aniskip.com")) return aniJson;
                    return null;
                },
            };
            var rFb = svcFb.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 01 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(2, rFb.Count, "falls back to Jikan when AniList fails");
            Eq(1, fbJikan, "called Jikan fallback once");

            // AniList answers with no match but the Jikan fallback times out: that miss must NOT be cached
            string cacheFile4 = Path.Combine(sandbox, "aniskip_jikanfail.ini");
            bool jikanUp = false;
            int jfJikanCalls = 0;
            var svcJf = new AniSkipService(cacheFile4)
            {
                PostOverride = (url, body, ct) => "{\"data\":{\"Page\":{\"media\":[]}}}",
                FetchOverride = (url, ct) =>
                {
                    if (url.Contains("jikan.moe")) { jfJikanCalls++; return jikanUp ? jikanJson : null; }
                    if (url.Contains("aniskip.com")) return aniJson;
                    return null;
                },
            };
            var jf1 = svcJf.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 01 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(0, jf1.Count, "returns empty when AniList has no match and Jikan fails");
            jikanUp = true;
            var jf2 = svcJf.LookupAsync(@"C:\Anime\[SubsPlease] Sousou no Frieren - 01 [1080p].mkv", 1440, CancellationToken.None).GetAwaiter().GetResult();
            Eq(2, jf2.Count, "retry finds skips once Jikan is back (failed fallback was not cached as a miss)");
            Eq(2, jfJikanCalls, "Jikan fallback was asked again on retry");

            // ---- BottomBar shows Skip outro when inside an outro
            using (var bar = new BottomBar(1f) { Width = 1100, HasFile = true, Duration = 1440, ShowSkip = false, ActiveSkip = SkipKind.Outro })
            {
                Ok(bar.Shows("skip"), "skip button appears when inside an outro segment");
                Ok(bar.Tip("skip").Contains("Skip outro"), "skip button tooltip says Skip outro");
            }

            // ---- Discord RPC: framing, Watching type=3, paused omits timestamps, never leaks path, 15s rate limit, built-in ID
            Ok(DiscordRpc.IsConfigured && DiscordRpc.ClientId == "1578528094682095666", "Blend's Discord Application ID is built in");
            Eq(DiscordRpc.ClientId, DiscordRpc.EffectiveClientId("  "), "blank discordclientid falls back to the built-in ID");
            byte[] frame = DiscordRpc.EncodeFrame(DiscordRpc.OpHandshake, DiscordRpc.BuildHandshakeJson("123456"));
            Ok(DiscordRpc.TryDecodeFrame(frame, out int op, out string decJson) && op == 0 && decJson.Contains("\"client_id\":\"123456\""), "Discord IPC 8-byte header + JSON round-trips");

            string playingJson = DiscordRpc.BuildActivityJson(42, "Sousou no Frieren", 5, false, 120, 1700000120, "n1");
            Ok(playingJson.Contains("\"type\":3") && playingJson.Contains("\"details\":\"Sousou no Frieren\"") && playingJson.Contains("\"state\":\"Episode 5\"") && playingJson.Contains("\"start\":1700000000"), "playing activity JSON has Watching type 3, details, Episode 5, and elapsed start timestamp");
            Ok(!playingJson.Contains("C:\\") && !playingJson.Contains(".mkv"), "never leaks file path");

            string pausedJson = DiscordRpc.BuildActivityJson(42, "Sousou no Frieren", 5, true, 120, 1700000120, "n2");
            Ok(pausedJson.Contains("\"state\":\"Paused at 02:00\"") && !pausedJson.Contains("timestamps"), "paused activity shows where it paused, with no timer");

            const string logoAssets = "\"assets\":{\"large_image\":\"blend_logo\",\"large_text\":\"Ep 5\"}}},\"nonce\"";   // round 2: the picture's text is the episode line
            Ok(playingJson.Contains(logoAssets) && pausedJson.Contains(logoAssets), "activity shows the Blend logo, playing or paused");

            string clearJson = DiscordRpc.BuildClearJson(42, "n3");
            Ok(clearJson.Contains("\"activity\":null"), "clear activity sets activity:null");

            Ok(!DiscordRpc.ShouldSend("A|Show|5|100", "A|Show|5|100", true, 50000, 0), "identical state does not resend");
            Ok(!DiscordRpc.ShouldSend("A|Show|5|100", "A|Show|5|101", true, 10000, 0), "rate-limits updates within 15s (a new episode is sooner, see DiscordCard)");
            Ok(DiscordRpc.ShouldSend("A|Show|5|100", "A|Show|6|100", true, 16000, 0), "allows update after 15s");
            Ok(DiscordRpc.ShouldSend("A|Show|5|100", "OFF", false, 2000, 0), "clearing sends immediately");
        }

        static void SpeedCycle_()
        {
            // Below 1.05x -> jumps to 1.05x
            Eq(1.05, PlaybackSpeed.StepForward(0.5), "0.5x jumps to 1.05x");
            Eq(1.05, PlaybackSpeed.StepForward(0.75), "0.75x jumps to 1.05x");
            Eq(1.05, PlaybackSpeed.StepForward(1.0), "1.0x jumps to 1.05x");
            Eq(1.05, PlaybackSpeed.StepForward(1.02), "1.02x jumps to 1.05x");

            // Exact 0.05 progression from 1.05x through 5.00x with zero floating-point drift
            double cur = 1.0;
            bool exactAll = true;
            for (int tick = 21; tick <= 100; tick++)
            {
                cur = PlaybackSpeed.StepForward(cur);
                double want = Math.Round(tick * 0.05, 2);
                if (Math.Abs(cur - want) > 1e-12) exactAll = false;
                string fmt = PlaybackSpeed.Format(cur);
                if (fmt.Length > 5 || !fmt.EndsWith("x")) exactAll = false;
            }
            Ok(exactAll, "all 80 steps from 1.05x to 5.00x are exact with zero float drift");
            Eq(5.0, cur, "reaches 5.00x");

            // Wrap 5.00x -> 1.00x
            Eq(1.0, PlaybackSpeed.StepForward(5.0), "5.00x wraps back to 1.00x");

            // Reverse stepping by 0.05x down to 1.00x
            Eq(4.95, PlaybackSpeed.StepBackward(5.0), "5.00x steps back to 4.95x");
            Eq(1.10, PlaybackSpeed.StepBackward(1.15), "1.15x steps back to 1.10x");
            Eq(1.05, PlaybackSpeed.StepBackward(1.10), "1.10x steps back to 1.05x");
            Eq(1.00, PlaybackSpeed.StepBackward(1.05), "1.05x steps back to 1.00x");
            Eq(1.00, PlaybackSpeed.StepBackward(1.00), "1.00x floors at 1.00x");
            Eq(1.00, PlaybackSpeed.StepBackward(0.5), "below 1.00x floors at 1.00x");

            // Clean speed label formatting (never 1.150000001x)
            Eq("1x", BottomBar.SpeedText(1.0), "1x format");
            Eq("1.05x", BottomBar.SpeedText(1.05), "1.05x format");
            Eq("1.1x", BottomBar.SpeedText(1.10), "1.1x format");
            Eq("1.15x", BottomBar.SpeedText(1.150000001), "1.15x drift cleaned");
            Eq("1.25x", BottomBar.SpeedText(1.25), "1.25x format");
            Eq("5x", BottomBar.SpeedText(5.0), "5x format");

            // Shortcut bindings exist and have zero clashes
            var map = new ShortcutMap();
            Eq("speedup", map.Find(Keys.D), "D bound to speedup");
            Eq("speeddown", map.Find(Keys.Shift | Keys.D), "Shift+D bound to speeddown");
            Ok(ShortcutMap.Actions.All(a => !map.Clashes(a.Id)), "no shortcut clashes with D / Shift+D");
        }

        static void SpeedAndSmoothWindow_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680) };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);

                // Speed shortcut does nothing when no media is open
                fake.Log.Clear();
                Ok(!f.HandleKey(Keys.D), "D ignored when no media is open");
                Ok(!f.HandleKey(Keys.Shift | Keys.D), "Shift+D ignored when no media is open");
                Eq(0, fake.Log.Count, "no mpv speed command sent with no media");

                // Open a video and test repeated D / Shift+D stepping (even before mpv echoes State.Speed)
                fake.State.Duration = 1440; fake.State.Position = 60; fake.State.Speed = 1.0; fake.State.Paused = false;
                f.Open(@"C:\v\ep1.mkv"); Pump(50);

                fake.Log.Clear();
                Ok(f.HandleKey(Keys.D), "D handled with media open");
                Eq("1.05", fake.Get("speed"), "first D sets 1.05");
                Eq(1.05, f.BarForTest.Speed, "BottomBar speed updated to 1.05");
                f.HandleKey(Keys.D);
                Eq("1.1", fake.Get("speed"), "second D sets 1.1");
                f.HandleKey(Keys.D);
                Eq("1.15", fake.Get("speed"), "third D sets 1.15");
                f.HandleKey(Keys.Shift | Keys.D);
                Eq("1.1", fake.Get("speed"), "Shift+D steps back to 1.1");
                f.HandleKey(Keys.Shift | Keys.D);
                Eq("1.05", fake.Get("speed"), "Shift+D steps back to 1.05");
                f.HandleKey(Keys.Shift | Keys.D);
                Eq("1", fake.Get("speed"), "Shift+D steps back to 1");

                // Right-click menu Smooth motion checkbox syncs with Settings and works alongside Anime4K
                st.Anime4K = Anime4KMode.Fast; f.ApplySettingsForTest();
                string shadersBefore = fake.Get("glsl-shaders");
                var ctx = f.VideoPage((rows, keep) => { }, null);
                var sm = ctx.FirstOrDefault(i => i.Text == "Smooth motion");
                Ok(sm != null && !sm.Selected, "context menu has Smooth motion checkbox (off by default)");
                sm.Click();
                Ok(st.SmoothMotion && Settings.Load().SmoothMotion, "Smooth motion context toggle saves immediately");
                Eq("display-resample", fake.Get("video-sync"), "Smooth motion applies display-resample");
                Eq("yes", fake.Get("interpolation"), "Smooth motion applies interpolation=yes");
                Eq("oversample", fake.Get("tscale"), "Smooth motion applies tscale=oversample");
                Eq(shadersBefore, fake.Get("glsl-shaders"), "Smooth motion keeps Anime4K shaders intact");
                ctx = f.VideoPage((rows, keep) => { }, null);
                Ok(ctx.First(i => i.Text == "Smooth motion").Selected, "context menu reflects Smooth motion on");

                // Toggling off from context menu restores defaults and syncs
                ctx.First(i => i.Text == "Smooth motion").Click();
                Ok(!st.SmoothMotion && !Settings.Load().SmoothMotion, "Smooth motion turns off and saves");
                Eq("no", fake.Get("interpolation"), "Smooth motion off restores interpolation=no");
                Eq("audio", fake.Get("video-sync"), "Smooth motion off restores video-sync=audio");

                // Toggling from Settings stays in sync with context menu
                st.SmoothMotion = true; f.ApplySettingsForTest();
                ctx = f.VideoPage((rows, keep) => { }, null);
                Ok(ctx.First(i => i.Text == "Smooth motion").Selected, "Settings toggle syncs to context menu");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }

        static void MultiWindowAccentIcon_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var origAccent = Theme.Accent;
            var st1 = new Settings { Window = new Rectangle(120, 90, 900, 580) };
            var st2 = new Settings { Window = new Rectangle(220, 140, 900, 580) };
            var f1 = new MainForm(st1, null) { PlayerFactory = h => new FakePlayer(), CursorSource = () => new Point(-4000, -4000) };
            var f2 = new MainForm(st2, null) { PlayerFactory = h => new FakePlayer(), CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f1.Show(); f2.Show(); Pump(120);
                Ok(f1.Icon != null && f2.Icon != null, "both windows have icons");
                Ok(!ReferenceEquals(f1.Icon, f2.Icon), "each window owns a distinct Icon instance");

                var accents = new[]
                {
                    Color.FromArgb(255, 92, 158),   // Fizz pink
                    Color.FromArgb(242, 193, 78),   // honey
                    Color.FromArgb(61, 219, 176),   // mint
                    Theme.DefaultAccent,            // default
                    Color.FromArgb(176, 124, 255),  // ube
                };

                foreach (var acc in accents)
                {
                    Theme.SetAccent(acc);
                    // Even before either window runs ApplySettings, neither window's Icon is disposed
                    using (var b1 = f1.Icon.ToBitmap())
                    using (var b2 = f2.Icon.ToBitmap())
                        Ok(b1.Width > 0 && b2.Width > 0, "open window icons stay valid immediately after Theme.SetAccent(" + Theme.Hex(acc) + ")");

                    st1.Accent = acc.ToArgb() == Theme.DefaultAccent.ToArgb() ? "" : Theme.Hex(acc);
                    f1.ApplySettingsForTest();
                    // Second window still hasn't refreshed; its icon must still be live
                    using (var b2 = f2.Icon.ToBitmap())
                        Ok(b2.Width > 0, "second window icon stays valid while first refreshes");

                    st2.Accent = st1.Accent;
                    f2.ApplySettingsForTest();
                    using (var b1 = f1.Icon.ToBitmap())
                    using (var b2 = f2.Icon.ToBitmap())
                        Ok(b1.Width > 0 && b2.Width > 0 && !ReferenceEquals(f1.Icon, f2.Icon), "both windows hold distinct live icons after refresh");
                }
            }
            finally
            {
                f1.Close(); f2.Close(); Pump(60);
                Theme.SetAccent(origAccent);
                KeepAwake.SetOverride = null;
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Blend.Dpi.RECT lParam);

        static void SendDpiChanged(Form f, int dpi, Rectangle suggested)
        {
            var r = new Blend.Dpi.RECT { Left = suggested.Left, Top = suggested.Top, Right = suggested.Right, Bottom = suggested.Bottom };
            IntPtr wp = (IntPtr)((dpi << 16) | (dpi & 0xFFFF));
            SendMessage(f.Handle, Blend.Dpi.WM_DPICHANGED, wp, ref r);
        }

        static void PerMonitorDpiDialogs_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

            // ---- Controls.cs: Toggle and FlatBtn scale fonts by their own scale, not Dpi.Primary
            using (var tog = new Toggle("Auto", 1.5f) { Hint = "Hint text" })
            using (var btn = new FlatBtn("Apply", 1.5f, true))
            using (var f15 = Theme.Ui(10f, 1.5f))
            using (var f10 = Theme.Ui(10f, 1.0f))
            {
                Ok(Math.Abs(tog.Font.Size - f15.Size) < 0.2f, "Toggle uses 1.5x font");
                Ok(Math.Abs(btn.Font.Size - f15.Size) < 0.2f, "FlatBtn uses 1.5x font");
                tog.SetScale(1.0f);
                btn.SetScale(1.0f);
                Ok(Math.Abs(tog.Font.Size - f10.Size) < 0.2f, "Toggle SetScale(1.0) updates font");
                Ok(Math.Abs(btn.Font.Size - f10.Size) < 0.2f, "FlatBtn SetScale(1.0) updates font");
            }

            // ---- SettingsForm: WM_DPICHANGED 150% -> 100% -> 150%, accent swatches never overlap, segments stay in content
            var st = new Settings();
            using (var sf = new SettingsForm(1.5f, st, () => false, _ => { }, () => { }) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                sf.Show(); Pump(80);
                Eq(1.5f, sf.ScaleForTest, "SettingsForm starts at 1.5x");
                Eq(new Size(1020, 870), sf.ClientSize, "SettingsForm 1.5x client size");

                // Move 150% -> 100%
                SendDpiChanged(sf, 96, new Rectangle(60, 60, 700, 620));
                Pump(60);
                Eq(1.0f, sf.ScaleForTest, "SettingsForm updates scale to 1.0x on WM_DPICHANGED");
                Eq(new Size(680, 580), sf.ClientSize, "SettingsForm 1.0x client size after move");
                var hits100 = sf.Hits;
                bool noOverlap100 = true;
                for (int i = 0; i < Theme.Presets.Length - 1; i++)
                {
                    if (hits100.TryGetValue("accent:" + i, out var a) && hits100.TryGetValue("accent:" + (i + 1), out var b))
                        if (a.Right > b.Left) noOverlap100 = false;
                }
                Ok(noOverlap100, "accent circles do not overlap after 150% -> 100% move");
                sf.Page = "video"; Pump(40);
                var pbHits = sf.Hits;
                Ok(pbHits.TryGetValue("anime4k:off", out var offSeg) && offSeg.Left >= SettingsForm.SideWidth, "Video & Audio segments stay right of sidebar at 100%");
                sf.Page = "general";

                // Move 100% -> 150%
                SendDpiChanged(sf, 144, new Rectangle(80, 80, 1050, 920));
                Pump(60);
                Eq(1.5f, sf.ScaleForTest, "SettingsForm updates scale to 1.5x on WM_DPICHANGED");
                Eq(new Size(1020, 870), sf.ClientSize, "SettingsForm 1.5x client size after move back");
                var hits150 = sf.Hits;
                bool noOverlap150 = true;
                for (int i = 0; i < Theme.Presets.Length - 1; i++)
                {
                    if (hits150.TryGetValue("accent:" + i, out var a) && hits150.TryGetValue("accent:" + (i + 1), out var b))
                        if (a.Right > b.Left) noOverlap150 = false;
                }
                Ok(noOverlap150, "accent circles do not overlap after 100% -> 150% move");
                sf.Close();
            }

            // ---- ColorPickerForm: WM_DPICHANGED 150% -> 100% -> 150%
            using (var cp = new ColorPickerForm(1.5f, Theme.DefaultAccent) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                cp.Show(); Pump(60);
                Eq(new Size(426, 474), cp.ClientSize, "ColorPickerForm 1.5x client size");
                SendDpiChanged(cp, 96, new Rectangle(60, 60, 300, 350));
                Pump(60);
                Eq(1.0f, cp.ScaleForTest, "ColorPickerForm updates scale to 1.0x");
                Eq(new Size(284, 316), cp.ClientSize, "ColorPickerForm 1.0x client size after move");
                foreach (Control c in cp.Controls)
                    Ok(c.Right <= cp.ClientSize.Width && c.Bottom <= cp.ClientSize.Height, "ColorPicker child stays inside client bounds after 150% -> 100%");
                SendDpiChanged(cp, 144, new Rectangle(80, 80, 440, 510));
                Pump(60);
                Eq(1.5f, cp.ScaleForTest, "ColorPickerForm updates scale back to 1.5x");
                Eq(new Size(426, 474), cp.ClientSize, "ColorPickerForm 1.5x client size after move back");
                cp.Close();
            }

            // ---- EditExportForm: WM_DPICHANGED 150% -> 100% -> 150%
            var info = new MediaInfo { Path = @"C:\v\clip.mkv", Duration = 120, Width = 1920, Height = 1080, HasAudio = true, VideoCodec = "h264", AudioCodec = "aac" };
            var tl = new EditTimeline(); tl.Reset(120);
            using (var ef = new EditExportForm(1.5f, new Settings(), info.Path, tl, info, new double[0], null, 0, null, null, _ => true) { StartPosition = FormStartPosition.Manual, Location = new Point(40, 40) })
            {
                ef.Show(); Pump(60);
                Eq(new Size(900, 1110), ef.ClientSize, "EditExportForm 1.5x client size");
                SendDpiChanged(ef, 96, new Rectangle(60, 60, 620, 780));
                Pump(60);
                Eq(1.0f, ef.ScaleForTest, "EditExportForm updates scale to 1.0x");
                Eq(new Size(600, 740), ef.ClientSize, "EditExportForm 1.0x client size after move");
                SendDpiChanged(ef, 144, new Rectangle(80, 80, 920, 1150));
                Pump(60);
                Eq(1.5f, ef.ScaleForTest, "EditExportForm updates scale back to 1.5x");
                Eq(new Size(900, 1110), ef.ClientSize, "EditExportForm 1.5x client size after move back");
                ef.Close();
            }

            // ---- Popups: SetScale updates size and scale cleanly
            using (var pm = new PopupMenu(1.0f, new[] { new PopupItem { Text = "Option A" }, new PopupItem { Text = "Option B" } }))
            {
                int w1 = pm.ClientSize.Width;
                pm.SetScale(1.5f);
                Eq(1.5f, pm.ScaleForTest, "PopupMenu SetScale(1.5)");
                Ok(pm.ClientSize.Width > w1, "PopupMenu widens at 1.5x");
            }
            var q = new UpNextQueue();
            using (var qp = new QueuePopup(1.0f, q, () => true, () => { }))
            {
                int w1 = qp.ClientSize.Width;
                qp.SetScale(1.5f);
                Eq(1.5f, qp.ScaleForTest, "QueuePopup SetScale(1.5)");
                Ok(qp.ClientSize.Width > w1, "QueuePopup widens at 1.5x");
            }
            using (var pp = new PartsPopup(1.0f, tl, new EditHistory(tl)))
            {
                int w1 = pp.ClientSize.Width;
                pp.SetScale(1.5f);
                Eq(1.5f, pp.ScaleForTest, "PartsPopup SetScale(1.5)");
                Ok(pp.ClientSize.Width > w1, "PartsPopup widens at 1.5x");
            }
        }

        static void QueueReliability_()
        {
            // 1. GDI text clipping flags & Ux.R EndEllipsis
            Ok((Ux.L & TextFormatFlags.PreserveGraphicsClipping) != 0, "Ux.L preserves graphics clipping");
            Ok((Ux.R & TextFormatFlags.PreserveGraphicsClipping) != 0, "Ux.R preserves graphics clipping");
            Ok((Ux.C & TextFormatFlags.PreserveGraphicsClipping) != 0, "Ux.C preserves graphics clipping");
            Ok((Ux.R & TextFormatFlags.EndEllipsis) != 0, "Ux.R has EndEllipsis");

            // 2. Header & row layout math across DPI scales + long GUID filenames
            var q37 = new UpNextQueue();
            string guidName = "6DF1C2DD-48B4-43CD-AFD0-2314F81A2B3C-998877665544.mkv";
            for (int i = 1; i <= 37; i++)
            {
                string name = i == 19 ? guidName : "Show Name - " + i.ToString("00") + " (1080p).mkv";
                string p = Path.Combine(@"C:\v37", name);
                var parsed = EpisodeParser.Parse(p);
                q37.Items.Add(new QueueItem
                {
                    Path = p,
                    Title = parsed.CleanTitle,
                    Badge = parsed.Badge,
                    Duration = 612 + i * 7,
                    IsCurrent = i == 19,
                    Watched = i < 19,
                });
            }

            foreach (float sc in new[] { 1.0f, 1.25f, 1.5f, 2.0f })
            {
                using (var qp = new QueuePopup(sc, q37, () => true, () => { }))
                {
                    qp.DisableAutoCloseForTest();
                    var hdr = qp.ComputeHeaderLayout();
                    Ok(!hdr.Title.IntersectsWith(hdr.Count), "header Title and Count do not overlap at " + sc + "x");
                    Ok(!hdr.Count.IntersectsWith(hdr.AutoPlay), "header Count and AutoPlay do not overlap at " + sc + "x");
                    Ok(!hdr.Title.IntersectsWith(hdr.AutoPlay), "header Title and AutoPlay do not overlap at " + sc + "x");
                    Ok(hdr.AutoPlay.Right <= qp.ClientSize.Width, "header AutoPlay stays inside popup at " + sc + "x");
                    Ok(hdr.AutoLabel.Right <= Math.Ceiling(hdr.AutoPill.Left), "Auto-play label does not overlap pill at " + sc + "x");

                    var lr = qp.ListAreaForTest;
                    var sampleRow = new Rectangle(lr.X, lr.Y, lr.Width - (int)Math.Round(10 * sc), (int)Math.Round(56 * sc));
                    var rlGuid = qp.ComputeRowLayout(sampleRow, q37.Items[18]);
                    Ok(rlGuid.Title.Right <= rlGuid.Del.Left, "long GUID title never runs under x button at " + sc + "x");
                    Ok(!rlGuid.Thumb.IntersectsWith(rlGuid.Title), "thumb and title do not overlap at " + sc + "x");
                    Ok(!rlGuid.Title.IntersectsWith(rlGuid.Del), "title and del do not overlap at " + sc + "x");

                    var rlWatched = qp.ComputeRowLayout(sampleRow, q37.Items[0]);
                    Ok(rlWatched.HasCheck, "watched row reserves checkmark space at " + sc + "x");
                    Ok(rlWatched.Title.Right < rlWatched.CheckCenter.X, "watched title stops before checkmark at " + sc + "x");
                    if (!rlWatched.Badge.IsEmpty)
                        Ok(!rlWatched.Badge.IntersectsWith(rlWatched.Title), "badge and title do not overlap at " + sc + "x");
                }
            }

            // 3. ScrollToCurrent brings Playing now fully into view for first, middle, and last items
            using (var qp = new QueuePopup(1.25f, q37, () => true, () => { }))
            {
                qp.DisableAutoCloseForTest();
                int rowH = (int)Math.Round(60 * 1.25f);
                foreach (int idx in new[] { 0, 18, 36 })
                {
                    for (int i = 0; i < q37.Items.Count; i++) q37.Items[i].IsCurrent = i == idx;
                    qp.ScrollToCurrent();
                    var lr = qp.ListAreaForTest;
                    int top = lr.Y + idx * rowH - qp.ScrollValue;
                    int bot = top + rowH - (int)Math.Round(4 * 1.25f);
                    Ok(top >= lr.Y && bot <= lr.Bottom, "Playing now row " + idx + " is fully inside list area (top=" + top + " bot=" + bot + " lr=" + lr.Y + ".." + lr.Bottom + ")");
                }

                // Optional screenshot capture of 37-video scrolled popup (for Stage A visual verification)
                string snapPath = Environment.GetEnvironmentVariable("BLEND_QUEUE_SNAP");
                if (!string.IsNullOrEmpty(snapPath))
                {
                    for (int i = 0; i < q37.Items.Count; i++) q37.Items[i].IsCurrent = i == 18;
                    qp.ScrollToCurrent();
                    // Nudge scroll slightly so the top visible row is half-clipped right under the header divider
                    qp.ScrollToForTest(qp.ScrollValue + (int)Math.Round(24 * 1.25f));
                    Directory.CreateDirectory(Path.GetDirectoryName(snapPath));
                    qp.CreateControl();
                    using (var bmp = new Bitmap(qp.ClientSize.Width, qp.ClientSize.Height))
                    {
                        qp.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                        bmp.Save(snapPath, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }

            // 4. Index vs path hit handling: mutating queue.Items after hits are built still plays the originally hit path
            var qMut = new UpNextQueue();
            qMut.Sync(@"C:\qm\Ep 01.mkv", new[] { @"C:\qm\Ep 01.mkv", @"C:\qm\Ep 02.mkv", @"C:\qm\Ep 03.mkv" });
            string playedPath = null;
            using (var qp = new QueuePopup(1.0f, qMut, () => true, () => { }))
            {
                qp.DisableAutoCloseForTest();
                qp.PlayVideo += p => playedPath = p;
                var hp = qp.HitPaths;
                Eq(@"C:\qm\Ep 02.mkv", hp["play:1"], "play:1 captured Ep 02 path");
                // Mutate list before click resolves: remove Ep 01 so Ep 03 shifts into index 1
                qMut.Remove(@"C:\qm\Ep 01.mkv");
                Eq(@"C:\qm\Ep 03.mkv", qMut.Items[1].Path, "index 1 now holds Ep 03 after mutation");
                qp.Press("play:1");
                Eq(@"C:\qm\Ep 02.mkv", playedPath, "Press uses captured path (Ep 02), not stale index (Ep 03)");
            }

            // 5. Stale paths + Rescan + cross-folder items
            string dirA = Path.Combine(sandbox, "qdirA");
            string dirB = Path.Combine(sandbox, "qdirB");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            string a1 = Path.Combine(dirA, "Ep 01.mkv");
            string a2 = Path.Combine(dirA, "Ep 02.mkv");
            string a3 = Path.Combine(dirA, "Ep 03.mkv");
            string b1 = Path.Combine(dirB, "Bonus.mkv");
            File.WriteAllText(a1, "x");
            File.WriteAllText(a2, "x");
            File.WriteAllText(b1, "x");

            var qReal = new UpNextQueue();
            qReal.Sync(a1);
            qReal.UpdateMetadata(a1, 612, null);
            qReal.Enqueue(new[] { b1 });
            Eq(3, qReal.Items.Count, "folder A + dropped folder B item");

            // Cross-folder click keeps the queue instead of wiping it to folder B
            qReal.SetCurrent(b1);
            Eq(3, qReal.Items.Count, "SetCurrent on dropped cross-folder item preserves queue");
            Ok(qReal.Items.First(x => string.Equals(x.Path, b1, StringComparison.OrdinalIgnoreCase)).IsCurrent, "dropped item marked current");

            // Delete a2 and add a3 on disk -> Rescan updates queue and preserves a1 duration
            File.Delete(a2);
            File.WriteAllText(a3, "x");
            qReal.Rescan();
            Ok(!qReal.Items.Any(x => string.Equals(x.Path, a2, StringComparison.OrdinalIgnoreCase)), "Rescan drops deleted file a2");
            Ok(qReal.Items.Any(x => string.Equals(x.Path, a3, StringComparison.OrdinalIgnoreCase)), "Rescan picks up newly added file a3");
            Eq(612.0, qReal.Items.First(x => string.Equals(x.Path, a1, StringComparison.OrdinalIgnoreCase)).Duration, "Rescan preserves cached metadata");

            // 6. MainForm.OpenFromQueue missing file & mpv FileFailed recovery
            var st = new Settings();
            FakePlayer fp = null;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer() })
            {
                f.Show();
                Pump(80);
                f.Open(a1);
                Pump(40);
                fp.State.Position = 42.0;
                fp.State.Duration = 600.0;
                f.QueueForTest.Sync(a1, new[] { a1, a2, a3 });
                Eq(3, f.QueueForTest.Items.Count, "queue seeded with a1, a2 (deleted), a3");

                // Clicking deleted a2 removes it, rescans, keeps a1 playing
                bool opened = f.OpenFromQueue(a2);
                Ok(!opened, "OpenFromQueue returns false for missing file");
                Eq(a1, fp.State.Path, "current video stays playing when queue target is missing");
                Ok(!f.QueueForTest.Items.Any(x => string.Equals(x.Path, a2, StringComparison.OrdinalIgnoreCase)), "missing file removed from queue");

                // Simulate mpv load error on a3: recovers back to a1 without wiping queue
                fp.FailLoad = p => string.Equals(p, a3, StringComparison.OrdinalIgnoreCase) ? "file not found" : null;
                f.Open(a3);
                Pump(40);
                Eq(a1, fp.State.Path, "FileFailed recovers back to previous video a1");
                Ok(f.QueueForTest.Items.Count >= 2, "FileFailed never wipes the queue");
            }
        }

        static void QueueOrderShuffleRepeat_()
        {
            // 1. Every sort order + date ties + dropped-in videos + switching order while playing
            var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var dates = new Dictionary<string, (DateTime C, DateTime M)>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\ord\Ep 1.mkv"] = (t0.AddDays(3), t0.AddDays(1)),
                [@"C:\ord\Ep 2.mkv"] = (t0.AddDays(1), t0.AddDays(3)),
                [@"C:\ord\Ep 10.mkv"] = (t0.AddDays(1), t0.AddDays(3)), // same created & modified as Ep 2 -> tie must keep Ep 2 before Ep 10
                [@"C:\other\Alpha.mkv"] = (t0.AddDays(2), t0.AddDays(2)),
            };
            var files = new[] { @"C:\ord\Ep 10.mkv", @"C:\ord\Ep 2.mkv", @"C:\ord\Ep 1.mkv" };

            var q = new UpNextQueue { DateProvider = p => dates.TryGetValue(p, out var d) ? d : (t0, t0), Rng = new Random(42) };
            q.Sync(@"C:\ord\Ep 2.mkv", files);
            q.Enqueue(new[] { @"C:\other\Alpha.mkv" }); // dropped-in video sorted alongside folder videos
            // Re-sync with explicit folder list + extra so dates and all 4 items are present
            q.Sync(@"C:\ord\Ep 2.mkv", files);
            Eq(4, q.Items.Count, "folder videos + dropped-in video in queue");

            // Auto (natural order): Alpha, Ep 1, Ep 2, Ep 10
            q.SetOrder(QueueOrder.Auto);
            Eq(@"C:\other\Alpha.mkv", q.Items[0].Path, "Auto[0] = Alpha");
            Eq(@"C:\ord\Ep 1.mkv", q.Items[1].Path, "Auto[1] = Ep 1");
            Eq(@"C:\ord\Ep 2.mkv", q.Items[2].Path, "Auto[2] = Ep 2");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[3].Path, "Auto[3] = Ep 10");

            // Name A to Z (ordinal case-insensitive): Alpha, Ep 1, Ep 10, Ep 2
            q.SetOrder(QueueOrder.NameAsc);
            Eq(@"C:\other\Alpha.mkv", q.Items[0].Path, "NameAsc[0] = Alpha");
            Eq(@"C:\ord\Ep 1.mkv", q.Items[1].Path, "NameAsc[1] = Ep 1");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[2].Path, "NameAsc[2] = Ep 10");
            Eq(@"C:\ord\Ep 2.mkv", q.Items[3].Path, "NameAsc[3] = Ep 2");
            Ok(q.Items[3].IsCurrent, "switching order keeps current video marked current");
            Eq(@"C:\ord\Ep 10.mkv", q.Previous().Path, "Previous follows new NameAsc order");

            // Name Z to A: Ep 2, Ep 10, Ep 1, Alpha
            q.SetOrder(QueueOrder.NameDesc);
            Eq(@"C:\ord\Ep 2.mkv", q.Items[0].Path, "NameDesc[0] = Ep 2");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[1].Path, "NameDesc[1] = Ep 10");
            Eq(@"C:\ord\Ep 1.mkv", q.Items[2].Path, "NameDesc[2] = Ep 1");
            Eq(@"C:\other\Alpha.mkv", q.Items[3].Path, "NameDesc[3] = Alpha");
            Eq(@"C:\ord\Ep 10.mkv", q.Next().Path, "Next follows new NameDesc order");

            // Date created (oldest first): Ep 2 & Ep 10 tied (day 1) -> Ep 2 before Ep 10 via Auto tie-break, then Alpha (day 2), then Ep 1 (day 3)
            q.SetOrder(QueueOrder.CreatedAsc);
            Eq(@"C:\ord\Ep 2.mkv", q.Items[0].Path, "CreatedAsc[0] = Ep 2 (tie falls back to Auto)");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[1].Path, "CreatedAsc[1] = Ep 10");
            Eq(@"C:\other\Alpha.mkv", q.Items[2].Path, "CreatedAsc[2] = Alpha");
            Eq(@"C:\ord\Ep 1.mkv", q.Items[3].Path, "CreatedAsc[3] = Ep 1");

            // Date created (newest first): Ep 1 (day 3), Alpha (day 2), then Ep 2 & Ep 10 tied (day 1 -> Ep 2 before Ep 10)
            q.SetOrder(QueueOrder.CreatedDesc);
            Eq(@"C:\ord\Ep 1.mkv", q.Items[0].Path, "CreatedDesc[0] = Ep 1");
            Eq(@"C:\other\Alpha.mkv", q.Items[1].Path, "CreatedDesc[1] = Alpha");
            Eq(@"C:\ord\Ep 2.mkv", q.Items[2].Path, "CreatedDesc[2] = Ep 2 (tie falls back to Auto)");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[3].Path, "CreatedDesc[3] = Ep 10");

            // Date modified (oldest first): Ep 1 (day 1), Alpha (day 2), Ep 2 & Ep 10 tied (day 3 -> Ep 2 before Ep 10)
            q.SetOrder(QueueOrder.ModifiedAsc);
            Eq(@"C:\ord\Ep 1.mkv", q.Items[0].Path, "ModifiedAsc[0] = Ep 1");
            Eq(@"C:\other\Alpha.mkv", q.Items[1].Path, "ModifiedAsc[1] = Alpha");
            Eq(@"C:\ord\Ep 2.mkv", q.Items[2].Path, "ModifiedAsc[2] = Ep 2 (tie falls back to Auto)");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[3].Path, "ModifiedAsc[3] = Ep 10");

            // Date modified (newest first): Ep 2 & Ep 10 tied (day 3 -> Ep 2 before Ep 10), Alpha (day 2), Ep 1 (day 1)
            q.SetOrder(QueueOrder.ModifiedDesc);
            Eq(@"C:\ord\Ep 2.mkv", q.Items[0].Path, "ModifiedDesc[0] = Ep 2 (tie falls back to Auto)");
            Eq(@"C:\ord\Ep 10.mkv", q.Items[1].Path, "ModifiedDesc[1] = Ep 10");
            Eq(@"C:\other\Alpha.mkv", q.Items[2].Path, "ModifiedDesc[2] = Alpha");
            Eq(@"C:\ord\Ep 1.mkv", q.Items[3].Path, "ModifiedDesc[3] = Ep 1");

            // 2. Shuffle on/off, no repeats until all played, removing while shuffled
            q.SetOrder(QueueOrder.Auto);
            q.SetShuffle(true);
            Eq(@"C:\ord\Ep 2.mkv", q.Items[0].Path, "Shuffle keeps current video at index 0");
            Ok(q.Items[0].IsCurrent, "current item remains current when shuffled");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { q.Items[0].Path };
            string cur = q.Items[0].Path;
            for (int step = 0; step < 3; step++)
            {
                var nxt = q.Next(cur);
                Ok(nxt != null && seen.Add(nxt.Path), "Shuffle step " + (step + 1) + " visits unique item");
                cur = nxt.Path;
            }
            Eq(4, seen.Count, "Shuffle visits all 4 items with zero repeats");
            Ok(q.Next(cur) == null, "Repeat Off stops after last shuffled item");
            Eq(q.Items[2].Path, q.Previous(cur).Path, "Previous walks back through shuffled order");

            // Removing a video while shuffled removes only that item and preserves order of remaining items
            string toRemove = @"C:\ord\Ep 10.mkv";
            var expectedRemaining = q.Items.Where(x => !string.Equals(x.Path, toRemove, StringComparison.OrdinalIgnoreCase)).Select(x => x.Path).ToList();
            Ok(q.Remove(toRemove), "remove item while shuffled");
            Eq(3, q.Items.Count, "3 items left after remove while shuffled");
            Ok(q.Items.Select(x => x.Path).SequenceEqual(expectedRemaining), "remaining shuffled order preserved after remove");

            // Turning shuffle off returns to chosen Order from current video
            q.SetShuffle(false);
            Eq(@"C:\other\Alpha.mkv", q.Items[0].Path, "Shuffle off restores Auto order[0]");
            Eq(@"C:\ord\Ep 1.mkv", q.Items[1].Path, "Shuffle off restores Auto order[1]");
            Eq(@"C:\ord\Ep 2.mkv", q.Items[2].Path, "Shuffle off restores Auto order[2]");
            Eq(@"C:\ord\Ep 2.mkv", q.CurrentPath, "current video preserved when turning shuffle off");

            // 3. Repeat cycling, Repeat All wrap-around, Repeat One
            Eq(RepeatMode.Off, q.Repeat, "Repeat starts Off");
            Eq(RepeatMode.All, q.CycleRepeat(), "CycleRepeat Off -> All");
            string lastPath = q.Items[q.Items.Count - 1].Path;
            string firstPath = q.Items[0].Path;
            Eq(firstPath, q.Next(lastPath).Path, "Repeat All wraps last -> first");
            Eq(lastPath, q.Previous(firstPath).Path, "Repeat All wraps first -> last");

            Eq(RepeatMode.One, q.CycleRepeat(), "CycleRepeat All -> One");
            Eq(firstPath, q.Next(firstPath).Path, "Repeat One replays current video on Next");
            Eq(firstPath, q.Previous(firstPath).Path, "Repeat One replays current video on Previous");
            Ok(!string.Equals(firstPath, q.ManualNext(firstPath).Path, StringComparison.OrdinalIgnoreCase), "ManualNext still advances during Repeat One");

            Eq(RepeatMode.Off, q.CycleRepeat(), "CycleRepeat One -> Off");

            // 4. Clearing the queue
            q.Clear();
            Eq(0, q.Items.Count, "Clear empties queue");
            Ok(q.Next() == null && q.Previous() == null, "Next/Previous null on cleared queue");
            q.Rescan(files);
            Eq(0, q.Items.Count, "Rescan does not repopulate a cleared queue on the same video");

            // 5. QueuePopup header layout with Order, Shuffle, Repeat, Clear across DPI scales (zero overlap)
            var qPop = new UpNextQueue();
            qPop.Sync(@"C:\p\Show - 01.mkv", new[] { @"C:\p\Show - 01.mkv", @"C:\p\Show - 02.mkv" });
            foreach (float sc in new[] { 1.0f, 1.25f, 1.5f, 2.0f })
            {
                using (var qp = new QueuePopup(sc, qPop, () => true, () => { }))
                {
                    qp.DisableAutoCloseForTest();
                    var h = qp.ComputeHeaderLayout();
                    Ok(!h.Order.IntersectsWith(h.Shuffle), "Order and Shuffle do not overlap at " + sc + "x");
                    Ok(!h.Shuffle.IntersectsWith(h.Repeat), "Shuffle and Repeat do not overlap at " + sc + "x");
                    Ok(!h.Repeat.IntersectsWith(h.Clear), "Repeat and Clear do not overlap at " + sc + "x");
                    Ok(h.Clear.Right <= qp.ClientSize.Width, "Clear stays inside popup at " + sc + "x");
                    Ok(!h.Title.IntersectsWith(h.Order), "Row 1 Title and Row 2 Order do not overlap at " + sc + "x");
                    Ok(!Overlaps(qp.Hits), "all QueuePopup hits non-overlapping at " + sc + "x");
                }
            }

            // 6. Settings persistence + shortcuts + MainForm Repeat without AutoPlayNext
            string ini = Path.Combine(sandbox, "queue-settings.ini");
            var s1 = new Settings { QueueOrder = QueueOrder.ModifiedDesc, QueueShuffle = true, QueueRepeat = RepeatMode.One };
            s1.Save(ini);
            var s2 = Settings.Load(ini);
            Eq(QueueOrder.ModifiedDesc, s2.QueueOrder, "QueueOrder persisted in settings.ini");
            Eq(true, s2.QueueShuffle, "QueueShuffle persisted in settings.ini");
            Eq(RepeatMode.One, s2.QueueRepeat, "QueueRepeat persisted in settings.ini");

            var sm = new ShortcutMap();
            Ok(!sm.Clashes("shuffle") && !sm.Clashes("repeat"), "shuffle and repeat shortcuts have no clashes");
            Eq("Shift+S", sm.Text("shuffle"), "Shuffle bound to Shift+S");
            Eq("R", sm.Text("repeat"), "Repeat bound to R");

            var st = new Settings { AutoPlayNext = false, QueueRepeat = RepeatMode.Off };
            FakePlayer fp = null;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer() })
            {
                f.Show();
                Pump(80);
                f.Open(@"C:\r\ep1.mkv");
                Pump(40);
                f.QueueForTest.Sync(@"C:\r\ep1.mkv", new[] { @"C:\r\ep1.mkv", @"C:\r\ep2.mkv" });

                // Repeat All works even when AutoPlayNext is off
                f.RunAction("repeat"); // Off -> All
                Eq(RepeatMode.All, st.QueueRepeat, "repeat shortcut cycles to Repeat All");
                Eq("no", fp.Get("loop-file"), "Repeat All keeps loop-file=no");
                fp.Raise(); // EndOfFile on ep1 -> advances to ep2 even with AutoPlayNext=false
                Pump(40);
                Eq(@"C:\r\ep2.mkv", fp.State.Path, "Repeat All advances to ep2 even when AutoPlayNext is off");
                fp.Raise(); // EndOfFile on ep2 -> wraps back to ep1
                Pump(40);
                Eq(@"C:\r\ep1.mkv", fp.State.Path, "Repeat All wraps from last back to first");

                // Repeat One sets mpv loop-file=inf
                f.RunAction("repeat"); // All -> One
                Eq(RepeatMode.One, st.QueueRepeat, "repeat shortcut cycles to Repeat One");
                Eq("inf", fp.Get("loop-file"), "Repeat One sets mpv loop-file=inf");

                // Shuffle shortcut toggles shuffle
                f.RunAction("shuffle");
                Ok(st.QueueShuffle && f.QueueForTest.Shuffle, "shuffle shortcut enables shuffle");
            }
        }

        static void SafeSave_()
        {
            // ---- 1. Name and extension rules
            var reqLosslessMkv = new ExportRequest { SourcePath = @"C:\v\clip.mkv", Mode = ExportMode.LosslessCopy, SourceDuration = 60 };
            var t1 = SafeReplace.PlanTarget(@"C:\v\clip.mkv", reqLosslessMkv, _ => false, "abcd1234");
            Eq(@"C:\v\clip.mkv", t1.FinalPath, "lossless copy keeps original path and extension");
            Ok(!t1.ExtensionChanged, "lossless copy does not change extension");
            Eq(@"C:\v", Path.GetDirectoryName(t1.TempPath), "temp file is in same folder as original");
            Ok(t1.TempPath.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase), "temp file uses target container extension");

            var reqReencMkv = new ExportRequest { SourcePath = @"C:\v\clip.mkv", Mode = ExportMode.TargetSize, SourceDuration = 60 };
            var t2 = SafeReplace.PlanTarget(@"C:\v\clip.mkv", reqReencMkv, _ => false, "abcd1234");
            Eq(@"C:\v\clip.mp4", t2.FinalPath, "re-encoded mkv changes extension to mp4");
            Ok(t2.ExtensionChanged, "re-encoded mkv flags ExtensionChanged");
            Ok(t2.TempPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase), "re-encoded mkv temp file uses .mp4");

            var reqReencMp4 = new ExportRequest { SourcePath = @"C:\v\clip.mp4", Mode = ExportMode.Quality, SourceDuration = 60 };
            var t3 = SafeReplace.PlanTarget(@"C:\v\clip.mp4", reqReencMp4, _ => false, "abcd1234");
            Eq(@"C:\v\clip.mp4", t3.FinalPath, "re-encoded mp4 keeps original path");
            Ok(!t3.ExtensionChanged, "re-encoded mp4 does not flag ExtensionChanged");

            // Extension change must not overwrite an unrelated existing .mp4
            var t4 = SafeReplace.PlanTarget(@"C:\v\clip.mkv", reqReencMkv, p => string.Equals(p, @"C:\v\clip.mp4", StringComparison.OrdinalIgnoreCase), "abcd1234");
            Eq(@"C:\v\clip (2).mp4", t4.FinalPath, "extension change picks free name when target mp4 already exists");
            Ok(t4.ExtensionChanged, "collision-avoided extension change still flags ExtensionChanged");

            // ---- 2. Timestamp adjustment after cuts
            var startCut = new List<EditSegment> { new EditSegment { Start = 10, End = 90, Keep = true } };
            Eq(15.0, SafeReplace.AdjustPosition(25.0, startCut, 80.0), "start cut shifts timestamp back by trimmed head");
            Eq(0.0, SafeReplace.AdjustPosition(5.0, startCut, 80.0), "position inside trimmed head lands at 0");

            var midCut = new List<EditSegment>
            {
                new EditSegment { Start = 0, End = 20, Keep = true },
                new EditSegment { Start = 40, End = 100, Keep = true },
            };
            Eq(12.0, SafeReplace.AdjustPosition(12.0, midCut, 80.0), "position before middle cut stays unchanged");
            Eq(20.0, SafeReplace.AdjustPosition(30.0, midCut, 80.0), "position inside middle cut lands at splice point");
            Eq(35.0, SafeReplace.AdjustPosition(55.0, midCut, 80.0), "position after middle cut shifts by cut length");

            var tailCut = new List<EditSegment> { new EditSegment { Start = 0, End = 50, Keep = true } };
            Eq(50.0, SafeReplace.AdjustPosition(80.0, tailCut, 50.0), "position past trimmed tail clamps to new end");

            var reordered = new List<EditSegment>
            {
                new EditSegment { Start = 60, End = 90, Keep = true },
                new EditSegment { Start = 10, End = 40, Keep = true },
            };
            Eq(45.0, SafeReplace.AdjustPosition(25.0, reordered, 60.0), "reordered segment maps position to its new offset");

            // ---- 3. Temp file verification failures leave original untouched
            string dir = Path.Combine(sandbox, "safesave");
            Directory.CreateDirectory(dir);
            string orig = Path.Combine(dir, "video.mp4");
            File.WriteAllText(orig, "ORIGINAL_CONTENT");

            // 3a. Empty temp file -> deleted, original untouched, never unloads or recycles
            bool unloaded = false, recycled = false;
            var reqFail = new ExportRequest
            {
                SourcePath = orig,
                Mode = ExportMode.LosslessCopy,
                SourceDuration = 60,
                Segments = new List<EditSegment> { new EditSegment { Start = 10, End = 50, Keep = true } },
            };
            var rEmpty = SafeReplace.ExecuteAsync(
                reqFail,
                (r, ct) => { File.WriteAllBytes(r.OutputPath, new byte[0]); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                (p, ct) => Task.FromResult(new MediaInfo { Duration = 40 }),
                () => unloaded = true,
                p => { recycled = true; return true; },
                File.Move, null, null, CancellationToken.None, maxRetries: 2, retryDelayMs: 0).GetAwaiter().GetResult();
            Ok(!rEmpty.Ok && !unloaded && !recycled, "empty temp file fails without unloading or recycling");
            Eq("ORIGINAL_CONTENT", File.ReadAllText(orig), "original intact after empty temp failure");
            Eq(1, Directory.GetFiles(dir).Length, "temp file cleaned up after empty temp failure");

            // 3b. Duration mismatch (> 1s off) -> deleted, original untouched
            var rBadDur = SafeReplace.ExecuteAsync(
                reqFail,
                (r, ct) => { File.WriteAllText(r.OutputPath, "SHORT_OUTPUT"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                (p, ct) => Task.FromResult(new MediaInfo { Duration = 12.0 }),
                () => unloaded = true,
                p => { recycled = true; return true; },
                File.Move, null, null, CancellationToken.None, maxRetries: 2, retryDelayMs: 0).GetAwaiter().GetResult();
            Ok(!rBadDur.Ok && !unloaded && !recycled && rBadDur.Error.Contains("12.0"), "duration mismatch fails before touching original");
            Eq("ORIGINAL_CONTENT", File.ReadAllText(orig), "original intact after duration mismatch");
            Eq(1, Directory.GetFiles(dir).Length, "temp file cleaned up after duration mismatch");

            // 3c. ffprobe returns null -> deleted, original untouched
            var rNoProbe = SafeReplace.ExecuteAsync(
                reqFail,
                (r, ct) => { File.WriteAllText(r.OutputPath, "BAD_OUTPUT"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                (p, ct) => Task.FromResult<MediaInfo>(null),
                () => unloaded = true,
                p => { recycled = true; return true; },
                File.Move, null, null, CancellationToken.None, maxRetries: 2, retryDelayMs: 0).GetAwaiter().GetResult();
            Ok(!rNoProbe.Ok && !unloaded && !recycled, "ffprobe failure leaves original intact");
            Eq("ORIGINAL_CONTENT", File.ReadAllText(orig), "original intact after ffprobe failure");
            Eq(1, Directory.GetFiles(dir).Length, "temp file cleaned up after ffprobe failure");

            // ---- 4. Happy path with brief lock retry on recycle
            int recycleTries = 0;
            var rOk = SafeReplace.ExecuteAsync(
                reqFail,
                (r, ct) => { File.WriteAllText(r.OutputPath, "NEW_SAVED_VIDEO"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                (p, ct) => Task.FromResult(new MediaInfo { Duration = 40.4 }),
                () => unloaded = true,
                p => { recycleTries++; if (recycleTries == 1) return false; File.Delete(p); return true; },
                File.Move, null, null, CancellationToken.None, maxRetries: 3, retryDelayMs: 0).GetAwaiter().GetResult();
            Ok(rOk.Ok && unloaded && recycleTries == 2 && !rOk.ExtensionChanged, "safe replace unloads, retries lock, and replaces in place");
            Eq(orig, rOk.FinalPath, "final path matches original");
            Eq("NEW_SAVED_VIDEO", File.ReadAllText(orig), "original replaced with verified new bytes");
            Eq(1, Directory.GetFiles(dir).Length, "no temp file left behind after replace");

            // ---- 5. Happy path with container extension change (.mkv -> .mp4)
            string mkv = Path.Combine(dir, "anime.mkv");
            File.WriteAllText(mkv, "OLD_MKV");
            var reqMkvSave = new ExportRequest
            {
                SourcePath = mkv,
                Mode = ExportMode.Quality,
                SourceDuration = 30,
                Segments = new List<EditSegment> { new EditSegment { Start = 0, End = 30, Keep = true } },
            };
            var rExt = SafeReplace.ExecuteAsync(
                reqMkvSave,
                (r, ct) => { File.WriteAllText(r.OutputPath, "NEW_MP4"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                (p, ct) => Task.FromResult(new MediaInfo { Duration = 29.8 }),
                () => { },
                p => { File.Delete(p); return true; },
                File.Move, null, null, CancellationToken.None, maxRetries: 2, retryDelayMs: 0).GetAwaiter().GetResult();
            Ok(rExt.Ok && rExt.ExtensionChanged, "mkv re-encode flags extension change");
            Eq(Path.Combine(dir, "anime.mp4"), rExt.FinalPath, "mkv re-encode writes anime.mp4");
            Ok(!File.Exists(mkv) && File.Exists(rExt.FinalPath), "old mkv recycled and new mp4 in place");

            // ---- 5b. Cancel pressed during the swap's retries: ignored, new file still lands, nothing lost
            string vc = Path.Combine(dir, "cancelme.mp4");
            File.WriteAllText(vc, "OLD_CANCEL");
            var reqCancel = new ExportRequest
            {
                SourcePath = vc,
                Mode = ExportMode.LosslessCopy,
                SourceDuration = 60,
                Segments = new List<EditSegment> { new EditSegment { Start = 10, End = 50, Keep = true } },
            };
            int moveCalls = 0, backupTries = 0, placeTries = 0;
            bool cancelRecycled = false;
            using (var cancelCts = new CancellationTokenSource())
            {
                var rCancel = SafeReplace.ExecuteAsync(
                    reqCancel,
                    (r, ct) => { File.WriteAllText(r.OutputPath, "NEW_CANCEL"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                    (p, ct) => Task.FromResult(new MediaInfo { Duration = 40 }),
                    () => { },
                    p => { cancelRecycled = true; File.Delete(p); return true; },
                    (from, to) =>
                    {
                        moveCalls++;
                        bool isBackup = to.IndexOf(".blend-orig-", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (isBackup && ++backupTries == 1) { cancelCts.Cancel(); throw new IOException("locked by mpv"); }
                        if (!isBackup && ++placeTries == 1) { cancelCts.Cancel(); throw new IOException("antivirus scan"); }
                        File.Move(from, to);
                    },
                    null, null, cancelCts.Token, maxRetries: 3, retryDelayMs: 0).GetAwaiter().GetResult();
                Ok(rCancel.Ok && !rCancel.Canceled, "Cancel during backup/rename retries is ignored once the swap starts");
                Ok(backupTries == 2 && placeTries == 2 && moveCalls == 4, "swap retried both the backup rename and the move into place");
                Eq("NEW_CANCEL", File.ReadAllText(vc), "new file is in place after a cancel during retries");
                Ok(cancelRecycled, "backup of the original goes to the Recycle Bin after the new file is in place");
                Ok(!Directory.GetFiles(dir).Any(f => Path.GetFileName(f).Contains(".blend-")), "no temp or backup file left after a canceled-but-committed swap");
            }

            // ---- 5c. Move into place keeps failing: backup is renamed back, original restored, never recycled
            string vr = Path.Combine(dir, "rollback.mp4");
            File.WriteAllText(vr, "OLD_ROLLBACK");
            var reqRollback = new ExportRequest
            {
                SourcePath = vr,
                Mode = ExportMode.LosslessCopy,
                SourceDuration = 60,
                Segments = new List<EditSegment> { new EditSegment { Start = 10, End = 50, Keep = true } },
            };
            bool rollbackRecycled = false;
            bool rollbackUnloaded = false;
            var rRollback = SafeReplace.ExecuteAsync(
                reqRollback,
                (r, ct) => { File.WriteAllText(r.OutputPath, "NEW_ROLLBACK"); return Task.FromResult(new ExportResult { Ok = true, OutputPath = r.OutputPath }); },
                (p, ct) => Task.FromResult(new MediaInfo { Duration = 40 }),
                () => rollbackUnloaded = true,
                p => { rollbackRecycled = true; return true; },
                (from, to) =>
                {
                    if (from.IndexOf(".blend-save-", StringComparison.OrdinalIgnoreCase) >= 0) throw new IOException("target locked");
                    File.Move(from, to);
                },
                null, null, CancellationToken.None, maxRetries: 2, retryDelayMs: 0).GetAwaiter().GetResult();
            Ok(!rRollback.Ok && rRollback.UnloadedOriginal && rollbackUnloaded, "failed move into place reports failure after unload");
            Ok(rRollback.Error != null && rRollback.Error.Contains("restored"), "error says the original was restored");
            Eq("OLD_ROLLBACK", File.ReadAllText(vr), "original content back at its own name after rollback");
            Ok(!rollbackRecycled, "original is never recycled when the new file couldn't be placed");
            Ok(!Directory.GetFiles(dir).Any(f => Path.GetFileName(f).Contains(".blend-")), "no temp or backup file left after rollback");

            // ---- 6. Queue ReplacePath and ResumeStore RemoveAllForPath
            var q = new UpNextQueue();
            q.Sync(mkv, new[] { mkv, orig });
            q.UpdateMetadata(mkv, 30, new Bitmap(16, 9));
            q.ReplacePath(mkv, rExt.FinalPath, 29.8);
            Eq(rExt.FinalPath, q.CurrentPath, "queue CurrentPath updated after Save");
            var qItem = q.Items.FirstOrDefault(x => string.Equals(x.Path, rExt.FinalPath, StringComparison.OrdinalIgnoreCase));
            Ok(qItem != null && qItem.Thumbnail == null && Math.Abs(qItem.Duration - 29.8) < 0.01, "queue item updated path, duration, and cleared stale thumbnail");

            var rs = new ResumeStore { SizeLookup = p => 1000 };
            rs.RecordProgress(orig, 45.0, 120.0, null);
            Ok(rs.GetPosition(orig).HasValue, "resume position recorded before save");
            rs.RemoveAllForPath(orig);
            Ok(!rs.GetPosition(orig).HasValue, "RemoveAllForPath clears old resume entry");

            // ---- 7. EditExportForm Save button disabled when no edits, enabled when edited
            var tlClean = new EditTimeline(); tlClean.Reset(120);
            var infoClean = new MediaInfo { Path = orig, Duration = 120, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true };
            using (var ef = new EditExportForm(1f, new Settings(), orig, tlClean, infoClean, new double[0], null, 0, null, null, _ => true))
            {
                Ok(!ef.SaveEnabledForTest, "Save button is disabled when opened with no edits");
                ef.Press("rot:90");
                Ok(ef.SaveEnabledForTest, "Save button enables after rotating");
                ef.Press("rot:0");
                ef.Press("mode:copy");
                Ok(!ef.SaveEnabledForTest, "Save button disables again when edits are cleared in Lossless Cut");
                ef.Press("mute");
                Ok(ef.SaveEnabledForTest, "Save button enables when audio is muted");
                ef.Press("mute");
                Ok(!ef.SaveEnabledForTest, "Save button disables when mute is turned back off");
                ef.Press("mode:size");
                Ok(ef.SaveEnabledForTest, "Save button enables when user chooses Shrink Size");
            }

            var tlTrim = new EditTimeline(); tlTrim.Reset(120); tlTrim.SetIn(10);
            using (var efTrim = new EditExportForm(1f, new Settings(), orig, tlTrim, infoClean, new double[0], null, 0, null, null, _ => true))
            {
                Ok(efTrim.SaveEnabledForTest, "Save button is enabled immediately when timeline is trimmed");
            }
        }

        static void LockVideoShape_()
        {
            var frame = new Size(16, 8);        // 2*fx=16, fy=8 (typical 100% Windows resize frame)
            var minWin = new Size(560, 360);
            var work = new Rectangle(0, 0, 1920, 1040);
            var hd = new Size(1920, 1080);      // 16:9
            double hdAspect = 16.0 / 9.0;

            double ClientAspect(Rectangle r) => (r.Width - frame.Width) / (double)(r.Height - frame.Height);
            bool AspectNear(Rectangle r, double target) => Math.Abs(ClientAspect(r) - target) < 0.015;

            // Starting window: client 800x450 -> window 816x458 at (200, 150)
            var cur = new Rectangle(200, 150, 816, 458);

            // 1. WMSZ_LEFT: right & top stay put, width drives height
            var rLeft = WindowFit.ConstrainResize(Rectangle.FromLTRB(100, 150, cur.Right, cur.Bottom), cur, Native.WMSZ_LEFT, hd, frame, minWin, work);
            Eq(cur.Right, rLeft.Right, "WMSZ_LEFT anchors Right edge");
            Eq(cur.Top, rLeft.Top, "WMSZ_LEFT anchors Top edge");
            Ok(rLeft.Width > cur.Width && AspectNear(rLeft, hdAspect), "WMSZ_LEFT keeps 16:9 client aspect");

            // 2. WMSZ_RIGHT: left & top stay put, width drives height
            var rRight = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left, cur.Top, cur.Right + 160, cur.Bottom), cur, Native.WMSZ_RIGHT, hd, frame, minWin, work);
            Eq(cur.Left, rRight.Left, "WMSZ_RIGHT anchors Left edge");
            Eq(cur.Top, rRight.Top, "WMSZ_RIGHT anchors Top edge");
            Ok(rRight.Width > cur.Width && AspectNear(rRight, hdAspect), "WMSZ_RIGHT keeps 16:9 client aspect");

            // 3. WMSZ_TOP: bottom & left stay put, height drives width
            var rTop = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left, cur.Top - 90, cur.Right, cur.Bottom), cur, Native.WMSZ_TOP, hd, frame, minWin, work);
            Eq(cur.Bottom, rTop.Bottom, "WMSZ_TOP anchors Bottom edge");
            Eq(cur.Left, rTop.Left, "WMSZ_TOP anchors Left edge");
            Ok(rTop.Height > cur.Height && AspectNear(rTop, hdAspect), "WMSZ_TOP keeps 16:9 client aspect");

            // 4. WMSZ_BOTTOM: top & left stay put, height drives width
            var rBot = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left, cur.Top, cur.Right, cur.Bottom + 90), cur, Native.WMSZ_BOTTOM, hd, frame, minWin, work);
            Eq(cur.Top, rBot.Top, "WMSZ_BOTTOM anchors Top edge");
            Eq(cur.Left, rBot.Left, "WMSZ_BOTTOM anchors Left edge");
            Ok(rBot.Height > cur.Height && AspectNear(rBot, hdAspect), "WMSZ_BOTTOM keeps 16:9 client aspect");

            // 5. WMSZ_TOPLEFT: right & bottom stay put, follows larger delta
            var rTL = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left - 160, cur.Top - 20, cur.Right, cur.Bottom), cur, Native.WMSZ_TOPLEFT, hd, frame, minWin, work);
            Eq(cur.Right, rTL.Right, "WMSZ_TOPLEFT anchors Right");
            Eq(cur.Bottom, rTL.Bottom, "WMSZ_TOPLEFT anchors Bottom");
            Ok(Math.Abs(rTL.Width - (cur.Width + 160)) <= 2 && AspectNear(rTL, hdAspect), "WMSZ_TOPLEFT follows width when width moved more");

            // 6. WMSZ_TOPRIGHT: left & bottom stay put, follows height when height moved more
            var rTR = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left, cur.Top - 120, cur.Right + 20, cur.Bottom), cur, Native.WMSZ_TOPRIGHT, hd, frame, minWin, work);
            Eq(cur.Left, rTR.Left, "WMSZ_TOPRIGHT anchors Left");
            Eq(cur.Bottom, rTR.Bottom, "WMSZ_TOPRIGHT anchors Bottom");
            Ok(Math.Abs(rTR.Height - (cur.Height + 120)) <= 2 && AspectNear(rTR, hdAspect), "WMSZ_TOPRIGHT follows height when height moved more");

            // 7. WMSZ_BOTTOMLEFT: right & top stay put
            var rBL = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left - 120, cur.Top, cur.Right, cur.Bottom + 10), cur, Native.WMSZ_BOTTOMLEFT, hd, frame, minWin, work);
            Eq(cur.Right, rBL.Right, "WMSZ_BOTTOMLEFT anchors Right");
            Eq(cur.Top, rBL.Top, "WMSZ_BOTTOMLEFT anchors Top");
            Ok(AspectNear(rBL, hdAspect), "WMSZ_BOTTOMLEFT keeps 16:9 client aspect");

            // 8. WMSZ_BOTTOMRIGHT: left & top stay put
            var rBR = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left, cur.Top, cur.Right + 10, cur.Bottom + 110), cur, Native.WMSZ_BOTTOMRIGHT, hd, frame, minWin, work);
            Eq(cur.Left, rBR.Left, "WMSZ_BOTTOMRIGHT anchors Left");
            Eq(cur.Top, rBR.Top, "WMSZ_BOTTOMRIGHT anchors Top");
            Ok(Math.Abs(rBR.Height - (cur.Height + 110)) <= 2 && AspectNear(rBR, hdAspect), "WMSZ_BOTTOMRIGHT follows height when height moved more");

            // 9. Minimum size clamp: shrinking below minWin stops cleanly at minWin while keeping aspect
            var rMin = WindowFit.ConstrainResize(Rectangle.FromLTRB(cur.Left, cur.Top, cur.Left + 200, cur.Bottom), cur, Native.WMSZ_RIGHT, hd, frame, minWin, work);
            Ok(rMin.Width >= minWin.Width && rMin.Height >= minWin.Height, "minimum size clamp enforces both min width and height");
            Eq(cur.Left, rMin.Left, "minimum clamp never jumps anchored Left");
            Eq(cur.Top, rMin.Top, "minimum clamp never jumps anchored Top");
            Ok(AspectNear(rMin, hdAspect), "minimum clamp preserves 16:9 aspect");

            // 10. Monitor working area clamp: dragging past right/bottom edge stops cleanly without jumping
            var nearEdge = new Rectangle(1200, 400, 656, 368);
            var rClamp = WindowFit.ConstrainResize(Rectangle.FromLTRB(nearEdge.Left, nearEdge.Top, 2400, nearEdge.Bottom), nearEdge, Native.WMSZ_RIGHT, hd, frame, minWin, work);
            Eq(nearEdge.Left, rClamp.Left, "work-area clamp keeps Left anchored (no jump)");
            Eq(nearEdge.Top, rClamp.Top, "work-area clamp keeps Top anchored (no jump)");
            Ok(rClamp.Right <= work.Right && rClamp.Bottom <= work.Bottom, "work-area clamp stays inside monitor working area");
            Ok(AspectNear(rClamp, hdAspect), "work-area clamp preserves 16:9 aspect");

            // 11. Rotated video (90° portrait: 1920x1080 -> 1080x1920, aspect 9:16)
            var portrait = WindowFit.DisplayedShape(1920, 1080, null, 90);
            Eq(new Size(1080, 1920), portrait, "90° rotation swaps width and height");
            var rPort = WindowFit.ConstrainResize(Rectangle.FromLTRB(200, 50, 700, 900), new Rectangle(200, 50, 500, 800), Native.WMSZ_BOTTOM, portrait, frame, minWin, work);
            Ok(AspectNear(rPort, 9.0 / 16.0), "rotated video locks to 9:16 portrait aspect");

            // 12. Cropped video ("Remove black bars": 4:3 inside 16:9, and 2.4:1 letterbox)
            var cropped43 = WindowFit.DisplayedShape(1920, 1080, new CropRect(1440, 1080, 240, 0), 0);
            Eq(new Size(1440, 1080), cropped43, "4:3 black-bar crop updates displayed shape");
            var rCrop43 = WindowFit.ConstrainResize(Rectangle.FromLTRB(100, 100, 900, 500), new Rectangle(100, 100, 800, 500), Native.WMSZ_RIGHT, cropped43, frame, minWin, work);
            Ok(AspectNear(rCrop43, 4.0 / 3.0), "cropped 4:3 video locks to 4:3 aspect");

            var croppedScope = WindowFit.DisplayedShape(1920, 1080, new CropRect(1920, 800, 0, 140), 0);
            var rCropScope = WindowFit.ConstrainResize(Rectangle.FromLTRB(100, 100, 1100, 600), new Rectangle(100, 100, 900, 500), Native.WMSZ_RIGHT, croppedScope, frame, minWin, work);
            Ok(AspectNear(rCropScope, 1920.0 / 800.0), "cropped 2.4:1 video locks to 2.4:1 aspect");

            // 13. Snap detection
            Ok(WindowFit.IsSnapped(new Rectangle(-8, 0, 976, 1048), work, 8, 8), "Win+Left half snap detected");
            Ok(WindowFit.IsSnapped(new Rectangle(952, 0, 976, 1048), work, 8, 8), "Win+Right half snap detected");
            Ok(WindowFit.IsSnapped(new Rectangle(-8, 0, 976, 528), work, 8, 8), "Top-left quarter snap detected");
            Ok(!WindowFit.IsSnapped(new Rectangle(200, 150, 816, 458), work, 8, 8), "Normal floating window is not snapped");

            // 14. Settings persistence (on by default)
            var st = new Settings();
            Ok(st.LockVideoShape, "LockVideoShape is on by default");
            string ini = Path.Combine(sandbox, "lockshape.ini");
            st.LockVideoShape = false;
            st.Save(ini);
            var st2 = Settings.Load(ini);
            Ok(!st2.LockVideoShape, "LockVideoShape=false persisted to settings.ini");
            st2.LockVideoShape = true;
            st2.Save(ini);
            Ok(Settings.Load(ini).LockVideoShape, "LockVideoShape=true persisted to settings.ini");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, ref Native.RECT l);

        static void LockVideoShapeWindow_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var st = new Settings { Window = new Rectangle(120, 100, 816, 458), LockVideoShape = true };
            FakePlayer fp = null;
            using (var f = new MainForm(st, null) { PlayerFactory = _ => fp = new FakePlayer(), ClipboardSink = _ => true, CursorSource = () => new Point(-4000, -4000) })
            {
                try
                {
                    f.Show();
                    Pump(100);
                    fp.State.VideoW = 1920; fp.State.VideoH = 1080;
                    f.Open(@"C:\v\ep1.mkv");
                    Pump(200);

                    // 1. WM_SIZING locks drag to 16:9 client aspect
                    var rect = new Native.RECT { Left = f.Left, Top = f.Top, Right = f.Left + 1000, Bottom = f.Bottom };
                    SendMessage(f.Handle, Native.WM_SIZING, (IntPtr)Native.WMSZ_RIGHT, ref rect);
                    int fx = Native.FrameXForDpi(f.Handle), fy = Native.FrameYForDpi(f.Handle);
                    double gotAspect = ((rect.Right - rect.Left) - 2 * fx) / (double)((rect.Bottom - rect.Top) - fy);
                    Ok(Math.Abs(gotAspect - 16.0 / 9.0) < 0.02, "WM_SIZING locks MainForm client area to 16:9 (" + gotAspect.ToString("0.00") + ")");

                    // 2. Shift held allows free resize for that drag
                    f.ShiftOverrideForTest = true;
                    var freeRect = new Native.RECT { Left = f.Left, Top = f.Top, Right = f.Left + 1000, Bottom = f.Bottom };
                    SendMessage(f.Handle, Native.WM_SIZING, (IntPtr)Native.WMSZ_RIGHT, ref freeRect);
                    Eq(f.Bottom, freeRect.Bottom, "holding Shift allows free resize without changing height");
                    f.ShiftOverrideForTest = null;
                    SendMessage(f.Handle, Native.WM_EXITSIZEMOVE, IntPtr.Zero, ref freeRect);

                    // 3. Context menu has synced "Lock window to video shape" checkbox
                    var ctx = f.VideoPage((rows, keep) => { }, null);
                    var item = ctx.FirstOrDefault(i => i.Text == "Lock window to video shape");
                    Ok(item != null && item.Selected, "context menu shows checked Lock window to video shape");
                    item.Click();
                    Ok(!st.LockVideoShape, "clicking context menu item toggles LockVideoShape off");
                    item.Click();
                    Ok(st.LockVideoShape, "clicking context menu item toggles LockVideoShape back on");

                    // 4. Mini-player stays locked to video shape on WM_SIZING
                    f.SetPinForTest(true, true);
                    Pump(100);
                    var miniRect = new Native.RECT { Left = f.Left, Top = f.Top, Right = f.Left + 520, Bottom = f.Bottom };
                    SendMessage(f.Handle, Native.WM_SIZING, (IntPtr)Native.WMSZ_RIGHT, ref miniRect);
                    double miniAspect = ((miniRect.Right - miniRect.Left) - 2 * fx) / (double)((miniRect.Bottom - miniRect.Top) - fy);
                    Ok(Math.Abs(miniAspect - 16.0 / 9.0) < 0.02, "mini-player WM_SIZING locks to 16:9 (" + miniAspect.ToString("0.00") + ")");
                    f.SetPinForTest(false, false);
                    Pump(100);

                    // 5. Next video with a different shape (4:3) smoothly resizes the window to 4:3
                    fp.State.VideoW = 1440; fp.State.VideoH = 1080;
                    f.Open(@"C:\v\ep2_4x3.mkv");
                    Pump(260);
                    double afterNext = f.ClientSize.Width / (double)f.ClientSize.Height;
                    Ok(Math.Abs(afterNext - 4.0 / 3.0) < 0.03, "next 4:3 video smoothly resizes window to 4:3 (" + afterNext.ToString("0.00") + ")");
                }
                finally
                {
                    f.Close();
                    Pump(60);
                    KeepAwake.SetOverride = null;
                }
            }
        }

        static void BugFixesAndUx11_()
        {
            // 1. BUG-10: ChapterSkip cold-open guard
            var elaina = ChapterSkip.Detect(new double[] { 0, 101, 571, 1348 }, new[] { "Intro", "Part A", "Part B", "ED" }, 1442);
            Eq(1, elaina.Count, "t=0 Intro cold open is not auto-skipped when no real OP exists");
            Eq(SkipKind.Outro, elaina[0].Kind, "ED chapter still detected as Outro");

            var longCold = ChapterSkip.Detect(new double[] { 0, 240, 1348 }, new[] { "Intro", "Part A", "ED" }, 1442);
            Eq(1, longCold.Count, "long 240s Intro cold open is not skipped");

            var midLong = ChapterSkip.Detect(new double[] { 0, 30, 230 }, new[] { "Chapter 1", "Intro", "Part A" }, 1440);
            Eq(0, midLong.Count, "200s Intro > MaxOpening is not skipped");

            var realMid = ChapterSkip.Detect(new double[] { 0, 30, 100 }, new[] { "Chapter 1", "Intro", "Chapter 3" }, 1440);
            Eq(1, realMid.Count, "opening-sized Intro after cold open still detected");
            Eq(SkipKind.Intro, realMid[0].Kind, "mid-start Intro classified as Intro");

            // 2. BUG-08: BlackBars cancellation on file switch and dispose
            var fp = new FakePlayer();
            fp.State.Path = @"C:\v\movie1.mkv"; fp.State.Idle = false; fp.State.Duration = 7200; fp.State.VideoW = 1920; fp.State.VideoH = 1080;
            bool tokenCancelled = false;
            var started = new ManualResetEventSlim(false);
            using (var bb = new BlackBars(fp, () => Task.FromResult<string>(null)))
            {
                bb.SampleOverrideCancellable = async (f, d, ct) =>
                {
                    started.Set();
                    try { await Task.Delay(5000, ct); }
                    catch (OperationCanceledException) { tokenCancelled = true; throw; }
                    return new List<CropRect> { new CropRect(1920, 800, 0, 140) };
                };
                var task = bb.SetAsync(true, 1920, 1080);
                Ok(started.Wait(1000), "BlackBars sample started");
                bb.ResetForFile();
                string msg = task.GetAwaiter().GetResult();
                Ok(tokenCancelled && msg == null && !bb.Busy, "ResetForFile cancels in-flight BlackBars sample cleanly");
            }

            // 3. BUG-07: DoVi Profile 5 libplacebo args & EnsureFfmpegAsync fallback
            string dvArgs = SeekThumbCache.FrameFfmpegArgs(@"C:\v\dv5.mkv", 15, VideoColorKind.DolbyVisionProfile5);
            Ok(dvArgs.Contains("-init_hw_device vulkan") && dvArgs.Contains("color_trc=bt709") && !dvArgs.Contains("color_transfer="), "DoVi Profile 5 uses vulkan init + color_trc=bt709");

            int ensureCalls = 0;
            string dummyVid = Path.Combine(sandbox, "ensure-thumb.mkv");
            File.WriteAllText(dummyVid, "video");
            using (var stc = new SeekThumbCache(() => null, ct => { ensureCalls++; return Task.FromResult<string>(null); }))
            {
                stc.PrepareAsync(dummyVid, 120, CancellationToken.None).GetAwaiter().GetResult();
                Eq(1, ensureCalls, "SeekThumbCache calls ensureFfmpeg when ffmpeg is missing");
            }

            // 4. UX-01: DiscordClientId persistence & effective ID
            Ok(DiscordRpc.IsConfiguredWith("123456789012345678"), "custom DiscordClientId marks RPC configured");
            Eq("999888777", DiscordRpc.EffectiveClientId(" 999888777 "), "EffectiveClientId trims custom ID");
            string dIni = Path.Combine(sandbox, "discord-id.ini");
            var ds = new Settings { DiscordClientId = "1234567890", DiscordRpc = true };
            ds.Save(dIni);
            var ds2 = Settings.Load(dIni);
            Eq("1234567890", ds2.DiscordClientId, "discordclientid round-trips in settings.ini");
            Ok(ds2.DiscordRpc, "discordrpc round-trips with custom client ID");

            // 5. UX-02: closevideo default shortcut Ctrl+W
            var sm = new ShortcutMap();
            Eq("closevideo", sm.Find(Keys.Control | Keys.W), "Ctrl+W maps to closevideo by default");
        }

        static void CloseVideoAndSkipLabelWindow_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680), ShowSkip = false };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                fake.State.Duration = 1440;
                fake.State.Chapters.AddRange(new double[] { 0, 60, 150, 1300, 1390 });
                fake.State.ChapterTitles.AddRange(new[] { "Cold Open", "OP", "Episode", "ED", "Preview" });
                fake.State.Position = 80;
                f.Open(@"C:\v\ep1.mkv"); fake.Raise(); Pump(60);

                // BUG-11: dynamic Skip intro / Skip outro in ContextPage and MorePage (narrow bar overflows skip into More)
                f.BarWindowForTest.Width = 220;
                var ctxIntro = f.ContextPage((rows, keep) => { });
                var moreIntro = f.MorePage((rows, keep) => { });
                Ok(ctxIntro.Any(i => i.Text == "Skip intro"), "ContextPage shows Skip intro inside OP");
                Ok(moreIntro.Any(i => i.Text == "Skip intro"), "MorePage shows Skip intro inside OP");
                Ok(ctxIntro.Any(i => i.Text == "Open a video...") && ctxIntro.Any(i => i.Text == "Close video"), "ContextPage has Open a video and Close video");
                Ok(moreIntro.Any(i => i.Text == "Open a video...") && moreIntro.Any(i => i.Text == "Close video"), "MorePage has Open a video and Close video");

                fake.State.Position = 1320;
                fake.Raise(); Pump(40);
                f.BarWindowForTest.Width = 220;
                var ctxOutro = f.ContextPage((rows, keep) => { });
                var moreOutro = f.MorePage((rows, keep) => { });
                Ok(ctxOutro.Any(i => i.Text == "Skip outro") && !ctxOutro.Any(i => i.Text == "Skip intro"), "ContextPage switches to Skip outro inside ED");
                Ok(moreOutro.Any(i => i.Text == "Skip outro") && !moreOutro.Any(i => i.Text == "Skip intro"), "MorePage switches to Skip outro inside ED");

                // UX-02: Esc stays non-destructive, Ctrl+W closes video back to No media screen
                Ok(!f.HandleKey(Keys.Escape) && fake.State.HasFile, "Esc does not close video in normal mode");
                fake.Log.Clear();
                Ok(f.HandleKey(Keys.Control | Keys.W), "Ctrl+W handled when video is open");
                Pump(40);
                Ok(fake.Log.Contains("stop"), "CloseVideo sends mpv stop");
                Ok(!fake.State.HasFile && f.EmptyForTest.Visible && f.Text == "Blend", "CloseVideo returns cleanly to centered No media screen");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }
    }
}
