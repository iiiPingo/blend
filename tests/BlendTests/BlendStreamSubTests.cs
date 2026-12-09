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
    // online subtitles that load by themselves on streams, and subtitle sync on streams
    static partial class Test
    {
        static void BlendStreamSub_()
        {
            StreamSubSettings();
            StreamSubSkipLogic();
            StreamSubMatching();
            StreamSyncWindow();
            if (OnHiddenDesktop) StreamSubWindow();
            else { fail++; Say("  FAIL  stream subtitle window checks skipped: run this through DeskRun.exe"); }
        }

        static void StreamSubSettings()
        {
            Ok(!new Settings().AutoLoadStreamSubtitles, "auto-load on streams is off by default");
            string f = Path.Combine(sandbox, "streamsubs.ini");
            new Settings().Save(f);
            Ok(File.ReadAllText(f).Contains("autoloadstreamsubs=0") && !Settings.Load(f).AutoLoadStreamSubtitles, "saved off");
            new Settings { AutoLoadStreamSubtitles = true }.Save(f);
            Ok(File.ReadAllText(f).Contains("autoloadstreamsubs=1") && Settings.Load(f).AutoLoadStreamSubtitles, "on round-trips");
            File.Delete(f);
            new Settings().Save(f);
            Settings one = Settings.Load(f), two = Settings.Load(f);
            one.Save(f); two.Save(f);
            one.AutoLoadStreamSubtitles = true; one.Save(f);
            two.Volume = 55; two.Save(f);
            var both = Settings.Load(f);
            Ok(both.AutoLoadStreamSubtitles && both.Volume == 55, "another window saving does not switch it back off");
        }

        static MediaTrack SubTrack(string lang, string title = null, bool forced = false) =>
            new MediaTrack { Id = 1, Type = "sub", Lang = lang, Title = title, Forced = forced };

        static void StreamSubSkipLogic()
        {
            var arEn = StreamSubtitles.WantedLanguages("", "ar,en");
            var none = new List<MediaTrack>();
            Ok(StreamSubtitles.ShouldLookUp(false, none, arEn), "no subtitles at all: look one up");
            Ok(!StreamSubtitles.ShouldLookUp(true, none, arEn), "hidden subtitles: nothing happens");
            Ok(!StreamSubtitles.ShouldLookUp(false, new[] { SubTrack("ara") }, arEn), "an Arabic track already there");
            Ok(!StreamSubtitles.ShouldLookUp(false, new[] { SubTrack("eng") }, arEn), "an English track already there");
            Ok(!StreamSubtitles.ShouldLookUp(false, new[] { SubTrack(null, "English") }, arEn), "a source's file labelled English counts");
            Ok(StreamSubtitles.ShouldLookUp(false, new[] { SubTrack("jpn") }, arEn), "only Japanese: look one up");
            Ok(StreamSubtitles.ShouldLookUp(false, new[] { SubTrack("eng", "Signs & Songs") }, arEn), "signs only is not enough");
            var arabic = StreamSubtitles.WantedLanguages("ara,ar", "en");
            Ok(StreamSubtitles.ShouldLookUp(false, new[] { SubTrack("eng") }, arabic), "the preferred language wins over the online filter");
            var any = StreamSubtitles.WantedLanguages("", "all");
            Ok(!StreamSubtitles.ShouldLookUp(false, new[] { SubTrack("jpn") }, any) && StreamSubtitles.ShouldLookUp(false, none, any), "filter All: any track will do");
        }

        static void StreamSubMatching()
        {
            var arEn = StreamSubtitles.WantedLanguages("", "ar,en");
            var items = new[]
            {
                new OnlineSubItem { LangCode = "fr", ReleaseName = "a" },
                new OnlineSubItem { LangCode = "en", ReleaseName = "b" },
                new OnlineSubItem { LangCode = "ar", ReleaseName = "c" },
            };
            Eq("c", StreamSubtitles.PickTop(items, arEn, "x")?.ReleaseName, "Arabic first for AR,EN");
            Eq("b", StreamSubtitles.PickTop(items, StreamSubtitles.WantedLanguages("eng,en", "ar"), "x")?.ReleaseName, "preferred English");
            Ok(StreamSubtitles.PickTop(items.Take(1), arEn, "x") == null, "no wanted language, nothing picked");

            var titles = new[]
            {
                new OnlineSubTitleItem { Id = "tt1", Title = "Fargo", Type = "Series", Year = "2014" },
                new OnlineSubTitleItem { Id = "tt2", Title = "Fargo", Type = "Movie", Year = "1996" },
                new OnlineSubTitleItem { Id = "tt3", Title = "Something Else", Type = "Movie", Year = "2000" },
            };
            Eq("tt1", StreamSubtitles.PickTitle(titles, "Fargo.S01E02.1080p.WEB.mkv")?.Id, "an episode picks the series");
            Eq("tt2", StreamSubtitles.PickTitle(titles, "Fargo.1996.1080p.BluRay.mkv")?.Id, "no episode picks the movie");
            Ok(StreamSubtitles.PickTitle(titles, "Unknown Film 2020.mkv") == null, "a title that doesn't match is never guessed");
        }

        static void StreamSyncWindow()
        {
            var cues = new List<SubSync.Interval> { new SubSync.Interval(95, 97), new SubSync.Interval(200, 202), new SubSync.Interval(500, 503) };
            Eq(85d, SubSync.StreamWindowStart(cues, 0, 1440), "at 0:00 it starts just before the first line");
            Eq(0d, SubSync.StreamWindowStart(null, 0, 1440), "unknown cues start at the beginning");
            Eq(510d, SubSync.StreamWindowStart(cues, 600, 1440), "mid-video: centred on where you are");
            Eq(0d, SubSync.StreamWindowStart(cues, 30, 1440), "never before the start");
            Eq(1260d, SubSync.StreamWindowStart(cues, 1430, 1440), "never past the end");
            Eq(0d, SubSync.StreamWindowStart(cues, 80, 100), "a short video is read from the start");
            Eq(510d, SubSync.StreamWindowStart(cues, 600, 0), "unknown length");
            var inside = SubSync.InWindow(cues, 85);
            Ok(inside.Count == 2 && inside[0].Start == 10 && inside[0].End == 12 && inside[1].Start == 115, "cue times count from the window's start");

            var src = new SubSyncRun.StreamSource
            {
                Url = "https://example.invalid/v.mkv",
                Headers = new Dictionary<string, string> { { "Referer", "https://example.invalid/" }, { "User-Agent", "UA \"x\"" }, { "Cookie", "a=1" } },
            };
            string args = SubSyncRun.StreamArgs(src, -1, 510);
            Ok(args.Contains(" -ss 510 -t 180 -i \"https://example.invalid/v.mkv\""), "seeks before the input and reads three minutes only");
            Ok(args.Contains("Referer: https://example.invalid/\r\nCookie: a=1\r\n") && args.Contains("-user_agent \"UA \\\"x\\\"\""), "sends the source's headers, quoted safely");
            Eq("\"a\\\" -y b\\\\\"", SubSyncRun.Arg("a\" -y b\\"), "a quote in an address cannot add options");
            Ok(SubSyncRun.StreamArgs(src, -1, 510, 2, "subrip", "o.srt").EndsWith("-map 0:2 -c:s srt -avoid_negative_ts disabled \"o.srt\""),
                "a track inside the stream is cut to the same window, keeping its times");
        }

        static void StreamSubWindow()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            string kept = Path.Combine(sandbox, "kept-subs");
            SubtitleFiles.DirOverride = kept;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680), Streaming = true, AutoLoadStreamSubtitles = true, AniSkip = false };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000), StreamSubDelayMs = 20 };
            int lookups = 0;
            StreamMediaId asked = null;
            var gate = new TaskCompletionSource<bool>();
            f.StreamSubFetchForTest = async (name, media, ct) =>
            {
                lookups++; asked = media;
                await gate.Task;
                string file = Path.Combine(sandbox, "found-" + lookups + ".srt");
                File.WriteAllText(file, "1\n00:00:01,000 --> 00:00:02,000\nhi\n");
                return new StreamSubtitles.Found { Path = file, Lang = "ar" };
            };
            bool Added() => fake.Log.Any(l => l.StartsWith("sub-add "));
            try
            {
                f.Show(); Pump(150);
                f.PickMediaForTest(new StreamMediaId { ImdbId = "tt7", IsSeries = true, Season = 1, Episode = 2 });
                f.OpenDirectStream("http://127.0.0.1:9/one.mkv", "Show S01E02"); Pump(200);
                Ok(lookups == 1 && f.StreamSubLookupRunning && asked?.ImdbId == "tt7", "a stream without subtitles is looked up, with the picked IMDb id");
                f.Open(@"C:\v\local.mkv"); Pump(50);
                Ok(!f.StreamSubLookupRunning && f.PlayingMediaForTest == null, "opening a local file cancels the lookup");
                gate.SetResult(true); Pump(200);
                Ok(!Added(), "and the stream's subtitle never reaches the local file");

                f.OpenDirectStream("http://127.0.0.1:9/two.mkv", "Show S01E03"); Pump(300);
                Ok(asked == null, "the earlier pick is not carried to another stream");
                string add = fake.Log.LastOrDefault(l => l.StartsWith("sub-add ")) ?? "";
                Ok(add.Contains(kept) && add.Contains(" select "), "the subtitle is added from the stream's own temp folder: " + add);
                var t = f.SkipToastForTest;
                Ok(t.Message == "Auto-loaded Arabic subtitle" && t.ActionText == "Sync", "toast with Sync: " + t.Message);

                fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "sub", Codec = "subrip", Lang = "ar", Selected = true, External = true });
                f.SubSyncOverrideForTest = (path, sub) => Task.FromResult(new SubSync.Result { Offset = 1.4, Peak = 0.6, Z = 12, Lead = 0.2 });
                f.SyncSubtitlesNow(); Pump(200);
                Eq("1.4", fake.Get("sub-delay"), "sync works on a stream");

                int before = lookups;
                f.OpenDirectStream("http://127.0.0.1:9/three.mkv", "Show S01E04"); Pump(200);
                Eq(before, lookups, "an Arabic track already there: no lookup");
                fake.State.Tracks.Clear();
                fake.Props["sub-visibility"] = "no";
                f.OpenDirectStream("http://127.0.0.1:9/four.mkv", "Show S01E05"); Pump(200);
                Eq(before, lookups, "hidden subtitles: no lookup");
                fake.Props["sub-visibility"] = "yes";
                st.AutoLoadStreamSubtitles = false;
                f.OpenDirectStream("http://127.0.0.1:9/five.mkv", "Show S01E06"); Pump(200);
                Eq(before, lookups, "setting off: no lookup");

                st.AutoLoadStreamSubtitles = true;
                gate = new TaskCompletionSource<bool>();
                f.OpenDirectStream("http://127.0.0.1:9/six.mkv", "Show S01E07"); Pump(200);
                f.CloseVideo(); Pump(50);
                Ok(!f.StreamSubLookupRunning, "closing the video cancels the lookup");
                int adds = fake.Log.Count(l => l.StartsWith("sub-add "));
                gate.SetResult(true); Pump(150);
                Eq(adds, fake.Log.Count(l => l.StartsWith("sub-add ")), "nothing added after closing");
            }
            finally
            {
                f.Close(); f.Dispose(); Pump(50);
                SubtitleFiles.DirOverride = null;
                KeepAwake.SetOverride = null;
            }
        }
    }
}
