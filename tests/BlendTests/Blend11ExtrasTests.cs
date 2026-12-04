using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // Dual subtitles (secondary-sid) and the subtitle offset remembered per folder.
    static partial class Test
    {
        static void Blend11Extras_()
        {
            SecondarySubLogic();
            SubOffsetStoreChecks();
            ClipMathChecks();
            ClipSettingsChecks();
            ClipFilesChecks();
            ClipDialogChecks();
            if (OnHiddenDesktop) ExtrasWindow();
        }

        static void ClipMathChecks()
        {
            Eq("10 MB,25 MB,50 MB,100 MB,500 MB,Original", string.Join(",", ClipMath.Presets.Select(ClipMath.Label)), "the presets");
            foreach (int mb in ClipMath.Presets.Where(m => m != ClipMath.Original))
                foreach (bool audio in new[] { true, false })
                {
                    var b = ClipMath.Budget(60, mb, audio);
                    Ok(b.Ok && b.LimitBytes == mb * 1048576L && b.TargetBytes == (long)Math.Floor(b.LimitBytes * 0.94), mb + " MB: aims 6% under");
                    Ok((b.Bitrate.VideoKbps + b.Bitrate.AudioKbps) * 125.0 * 60 <= b.TargetBytes, mb + " MB: the bitrates fit the aim");
                    Ok(audio ? b.Bitrate.AudioKbps > 0 : b.Bitrate.AudioKbps == 0, mb + " MB: audio share");
                }
            Eq("9.4 MB", ClipMath.SizeText(ClipMath.Budget(60, 10, true).TargetBytes), "10 MB aims for 9.4");
            Ok(ClipMath.Budget(60, 10, true).TargetBytes < 10000000, "under a decimal 10 MB too");

            var longest = ClipMath.Budget(480, 10, true);
            Ok(longest.Ok && longest.Cap == ResolutionCap.P480, "8 minutes in 10 MB: works, at 480p");
            var tooLong = ClipMath.Budget(3 * 3600, 10, true);
            Ok(!tooLong.Ok && tooLong.Bitrate == null && tooLong.Error.StartsWith("Too long for 10 MB") && tooLong.Error.Contains("bigger size"), "3 hours in 10 MB is refused: " + tooLong.Error);
            Ok(!ClipMath.Budget(100 * 3600, 500, true).Ok && ClipMath.Budget(100 * 3600, 500, true).Error.Contains("pick Original"), "too long for the biggest size");
            double edge = ClipMath.Budget(1, 10, true).TargetBytes * 8.0 / 1000 / 164;
            Ok(ClipMath.Budget(edge - 1, 10, true).Ok && !ClipMath.Budget(edge + 1, 10, true).Ok, "the guard sits at the shortest watchable bitrate");
            Ok(!ClipMath.Budget(0, 10, true).Ok && !ClipMath.Budget(double.NaN, 10, true).Ok, "unknown duration is refused");

            Eq(6000, ClipMath.Budget(5, 500, true, 3000).Bitrate.VideoKbps, "a short clip isn't blown up past twice the source");
            Eq(ClipMath.MaxVideoKbps, ClipMath.Budget(1, 500, true).Bitrate.VideoKbps, "and never past the ceiling");
            Ok(ClipMath.Budget(60, 10, true, 0, 0.8).Bitrate.VideoKbps < ClipMath.Budget(60, 10, true).Bitrate.VideoKbps, "shrink lowers the aim");
            Eq(ResolutionCap.P720, ClipMath.Tighter(ResolutionCap.P1080, ResolutionCap.P720), "the smaller picture wins");
            Eq(ResolutionCap.P480, ClipMath.Tighter(ResolutionCap.P480, ResolutionCap.Original), "Original never loosens a cap");
        }

        static void ClipSettingsChecks()
        {
            string ini = Path.Combine(sandbox, "extras", "clip-settings.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(ini));
            Eq(10, new Settings().ClipSizeMb, "default 10 MB");
            File.WriteAllText(ini, "clipsize=777\n");
            Eq(10, Settings.Load(ini).ClipSizeMb, "junk reads as the default");
            var a = Settings.Load(ini);
            var b = Settings.Load(ini);
            a.ClipSizeMb = ClipMath.Original; a.Save(ini);
            b.Volume = 55; b.Save(ini);
            var read = Settings.Load(ini);
            Ok(read.ClipSizeMb == ClipMath.Original && read.Volume == 55, "saved, and another window's save keeps it");
            Ok(File.ReadAllText(ini).Contains("clipsize=original"), "stored as a word");
            read.ClipSizeMb = 500; read.Save(ini);
            Eq(500, Settings.Load(ini).ClipSizeMb, "500 round-trips");
        }

        static void ClipFilesChecks()
        {
            string dir = Path.Combine(sandbox, "extras", "clips");
            Directory.CreateDirectory(dir);
            string old = Path.Combine(dir, "old.mp4"), held = Path.Combine(dir, "held.mp4"), fresh = Path.Combine(dir, "fresh.mp4"), other = Path.Combine(dir, "note.txt");
            foreach (var f in new[] { old, held, fresh, other }) File.WriteAllText(f, "x");
            foreach (var f in new[] { old, held, other }) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-2));
            ClipFiles.Cleanup(dir, null, DateTime.UtcNow);
            Ok(File.Exists(old), "clipboard unreadable: nothing is deleted");
            ClipFiles.Cleanup(dir, new[] { held.ToUpperInvariant() }, DateTime.UtcNow);
            Ok(!File.Exists(old) && File.Exists(held) && File.Exists(fresh) && File.Exists(other), "old clips go; the copied one, fresh ones and other files stay");
            string one = ClipFiles.Reserve(dir, @"C:\v\My show.mkv"), two = ClipFiles.Reserve(dir, @"C:\v\My show.mkv");
            Ok(one.EndsWith(@"\My show.mp4") && two.EndsWith(@"\My show (2).mp4") && File.Exists(two), "named after the video, never reused");
            Ok(!string.Equals(ClipFiles.Reserve(dir, held), held, StringComparison.OrdinalIgnoreCase), "a clip made from a clip doesn't overwrite it");
            Ok(ClipFiles.Reserve(Path.Combine(held, "under-a-file"), @"C:\v\a.mkv") == null, "an impossible folder: no crash");
        }

        static void ClipDialogChecks()
        {
            var realClipboard = ClipFiles.ClipboardFiles;
            ClipFiles.ClipboardFiles = () => new string[0];
            try
            {
                string ffmpeg = Path.Combine(sandbox, "extras", "ffmpeg.exe");
                File.WriteAllText(ffmpeg, "stub");
                var info = new MediaInfo { Path = @"C:\v\a.mkv", Duration = 60, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true };
                var tl = new EditTimeline(); tl.Reset(60);
                var st = new Settings();
                var copied = new List<string>();
                var runs = new List<string>();
                var sizes = new Queue<long>();
                bool failCopy = false;
                Func<string, string, CancellationToken, Action<string>, System.Threading.Tasks.Task<int>> run = (exe, args, ct, line) =>
                {
                    runs.Add(args);
                    if (failCopy && args.Contains("-c copy")) return System.Threading.Tasks.Task.FromResult(1);
                    if (!args.EndsWith("NUL"))
                    {
                        int end = args.LastIndexOf('"'), start = args.LastIndexOf('"', end - 1);
                        using (var f = new FileStream(args.Substring(start + 1, end - start - 1), FileMode.Create)) f.SetLength(sizes.Count > 0 ? sizes.Dequeue() : 9 * 1048576L);
                    }
                    return System.Threading.Tasks.Task.FromResult(0);
                };
                EditExportForm Form(EditTimeline t, MediaInfo i)
                {
                    var form = new EditExportForm(1f, st, i.Path, t, i, new double[0], null, 0, () => System.Threading.Tasks.Task.FromResult(ffmpeg), null, p => { copied.Add(p); return true; });
                    form.SetDetectedGpuForTest();
                    form.ExporterForTest.RunStepOverride = run;
                    return form;
                }

                using (var form = Form(tl, info))
                {
                    var b = form.FooterButtonsForTest;
                    for (float scale = 1f; scale <= 1.5f; scale += 0.5f)
                    {
                        form.SetScale(scale);
                        b = form.FooterButtonsForTest;
                        Ok(b.All(r => r.Left >= 0 && r.Right <= form.ClientSize.Width) && !b.Any(r => b.Any(o => o != r && o.IntersectsWith(r))), "footer buttons fit at " + scale);
                    }
                    Eq("Clip size,10 MB,25 MB,50 MB,100 MB,500 MB,Original", string.Join(",", form.ClipSizeItems().Select(i => i.Text)), "the size list");
                    form.CopyClipAsync().Wait(5000);
                    Ok(copied.Count == 1 && copied[0].StartsWith(Paths.Clips) && copied[0].EndsWith("a.mp4") && File.Exists(copied[0]), "the clip lands in the clips folder and on the clipboard");
                    Eq("Copied to clipboard (9.0 MB)", form.StatusForTest, "status");
                    Ok(runs.Count == 2 && runs[1].Contains("-c:v libx264") && runs[1].Contains("-c:a aac") && runs[1].Contains("-b:v " + ClipMath.Budget(60, 10, true).Bitrate.VideoKbps + "k") && runs[1].Contains("scale=1280:720"), "two-pass H.264 + AAC at the clip budget: " + runs.LastOrDefault());
                    Ok(!form.Exported, "copying a clip doesn't close the editor");

                    runs.Clear(); copied.Clear(); sizes.Enqueue(11 * 1048576L);
                    form.CopyClipAsync().Wait(5000);
                    Ok(runs.Count == 4 && copied.Count == 1 && new FileInfo(copied[0]).Length <= 10 * 1048576L, "over the limit: encoded again, lower");

                    runs.Clear(); copied.Clear();
                    int before = Directory.GetFiles(Paths.Clips).Length;
                    for (int i = 0; i < 3; i++) sizes.Enqueue(11 * 1048576L);
                    form.CopyClipAsync().Wait(5000);
                    Ok(copied.Count == 0 && form.StatusForTest.StartsWith("Couldn't get the clip under 10 MB") && Directory.GetFiles(Paths.Clips).Length == before, "never under: no file left, nothing copied");

                    runs.Clear(); failCopy = true;
                    form.ClipSizeItems().First(i => i.Text == "Original").Click();
                    form.CopyClipAsync().Wait(5000);
                    Ok(runs.Count == 2 && runs[0].Contains("-c copy") && runs[0].Contains("-sn") && runs[1].Contains("-crf 18") && copied.Count == 1, "Original: a copy, or a quality encode when .mp4 can't hold the source");
                    failCopy = false;
                }

                st.ClipSizeMb = 10; runs.Clear(); copied.Clear();
                var movie = new EditTimeline(); movie.Reset(3 * 3600);
                using (var form = Form(movie, new MediaInfo { Path = @"C:\v\movie.mkv", Duration = 3 * 3600, Width = 1920, Height = 1080, HasVideo = true, HasAudio = true }))
                {
                    form.CopyClipAsync().Wait(5000);
                    Ok(runs.Count == 0 && copied.Count == 0 && form.StatusForTest.StartsWith("Too long for 10 MB") && !File.Exists(Path.Combine(Paths.Clips, "movie.mp4")), "too long: a plain message and no file");
                }
            }
            finally { ClipFiles.ClipboardFiles = realClipboard; }
        }

        static MediaTrack Sub(int id, string lang, string title = null, bool selected = false, bool external = false) =>
            new MediaTrack { Id = id, Type = "sub", Lang = lang, Title = title, Selected = selected, External = external, Codec = "subrip" };

        static void SecondarySubLogic()
        {
            var o = MpvPlayer.Options(1, 100);
            Eq("no", Enumerable.Range(0, o.GetLength(0)).Where(i => o[i, 0] == "secondary-sid").Select(i => o[i, 1]).FirstOrDefault(), "secondary-sid starts off");
            var fake = new FakePlayer();
            Eq("no", fake.SecondarySid(), "unset reads as no");
            fake.Set("secondary-sid", "3");
            Eq("3", fake.SecondarySid(), "reads the picked id");

            var props = new Dictionary<string, string> { { "track-list/count", "3" }, { "secondary-sid", "2" } };
            for (int i = 0; i < 3; i++)
            {
                props["track-list/" + i + "/id"] = (i + 1).ToString();
                props["track-list/" + i + "/type"] = "sub";
                props["track-list/" + i + "/selected"] = i < 2 ? "yes" : "no";
            }
            Func<string, string> get = n => props.TryGetValue(n, out var v) ? v : null;
            var read = MpvPlayer.ReadTracks(get);
            Ok(read[0].Selected && !read[0].Secondary, "the main subtitle stays Selected");
            Ok(!read[1].Selected && read[1].Secondary, "the second one is marked Secondary, not Selected");
            props.Remove("secondary-sid");
            props["track-list/0/main-selection"] = "1"; props["track-list/1/main-selection"] = "0";
            read = MpvPlayer.ReadTracks(get);
            Ok(read[0].Secondary && !read[0].Selected && read[1].Selected, "main-selection tells them apart, whatever the ids");

            var tracks = new List<MediaTrack> { Sub(1, "eng", "Full", true), Sub(2, "jpn", "Japanese"), Sub(3, "ara"), new MediaTrack { Id = 1, Type = "audio" } };
            Eq("2,3", string.Join(",", TrackPicker.SecondaryChoices(tracks).Select(t => t.Id)), "every subtitle but the main one");
            Eq(2, TrackPicker.SameSubtitle(Sub(5, "JPN", "japanese"), tracks, 1)?.Id ?? -1, "same language and title in the next video");
            Ok(TrackPicker.SameSubtitle(Sub(2, "fre", "French"), tracks, 1) == null, "a video without it: off, even with the same id");
            Ok(TrackPicker.SameSubtitle(Sub(1, "eng", "Full"), tracks, 1) == null, "never the main track");
            Ok(TrackPicker.SameSubtitle(Sub(2, null), tracks, 1) == null, "an unlabelled track can't be recognised");
            Eq(4, TrackPicker.SameSubtitle(Sub(4, "jpn", "Ep 1.ja", external: true), new[] { Sub(4, "jpn", "Ep 2.ja", external: true) }, 1)?.Id ?? -1, "external files match by language");
        }

        static void SubOffsetStoreChecks()
        {
            string ini = Path.Combine(sandbox, "extras", "suboffsets.ini");
            var store = new SubOffsetStore(ini);
            long clock = 1000;
            store.UtcNow = () => ++clock;
            Ok(store.Get(@"C:\shows\A") == null, "missing file: nothing saved");
            Ok(store.Set(@"C:\Shows\A\", 1.5), "saves");
            Eq(1.5, new SubOffsetStore(ini).Get(@"c:\shows\a") ?? 0, "loads, whatever the case or trailing slash");
            Eq(SubOffsetStore.FolderOf(@"C:\Shows\A\ep1.mkv"), SubOffsetStore.Normalize(@"c:\shows\x\..\A"), "paths are normalized");
            Ok(SubOffsetStore.FolderOf("https://example.com/a.mkv") == null && SubOffsetStore.FolderOf(null) == null && SubOffsetStore.FolderOf("") == null, "streams and empty paths have no folder");
            Ok(store.Set(@"C:\shows\A", -0.7) && store.Get(@"C:\shows\A") == -0.7, "replaces, negative too");
            Ok(!store.Set(@"C:\shows\B", double.NaN) && store.Get(@"C:\shows\B") == null, "NaN is refused");
            Ok(store.Remove(@"C:\SHOWS\a") && store.Get(@"C:\shows\A") == null, "clear removes");
            store.Set(@"C:\shows\A", 2);
            Ok(store.Set(@"C:\shows\A", 0) && store.Get(@"C:\shows\A") == null, "saving zero forgets the folder");

            for (int i = 0; i < SubOffsetStore.MaxEntries + 5; i++) store.Set(@"C:\many\" + i, 1);
            Eq(SubOffsetStore.MaxEntries, File.ReadAllLines(ini).Count(l => !l.StartsWith("#")), "capped at 200 folders");
            Ok(store.Get(@"C:\many\0") == null && store.Get(@"C:\many\204") == 1, "the oldest are dropped");

            File.WriteAllText(ini, "garbage\n|||\n5|abc|C:\\x\n5|NaN|C:\\y\n5|2.5|\n5|2.5|C:\\good\n\0\u0001\u0002", Encoding.UTF8);
            Eq(2.5, store.Get(@"C:\good") ?? 0, "corrupt lines are skipped");
            File.WriteAllBytes(ini, new byte[] { 0, 255, 254, 13, 10, 124, 124 });
            Ok(store.Get(@"C:\good") == null && store.Set(@"C:\good", 3) && store.Get(@"C:\good") == 3, "a binary file is read as empty and rewritten");
            using (new FileStream(ini, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Ok(store.Get(@"C:\good") == null && !store.Set(@"C:\other", 1), "a locked file: no crash, no save");
            Eq(3.0, store.Get(@"C:\good") ?? 0, "and it was not overwritten");
            var nowhere = new SubOffsetStore(Path.Combine(ini, "under-a-file.ini"));
            Ok(!nowhere.Set(@"C:\good", 1) && nowhere.Get(@"C:\good") == null, "an impossible path: no crash");
        }

        static void ExtrasWindow()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680), AutoSyncSubs = false };
            var store = new SubOffsetStore(Paths.SubOffsets);
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            try
            {
                f.Show(); Pump(150);
                fake.State.Duration = 1500;
                fake.State.Tracks.Add(Sub(1, "eng", "Full", true));
                fake.State.Tracks.Add(Sub(2, "jpn", "Japanese"));
                f.Open(@"C:\extras\one\a.mkv"); fake.Raise(); Pump(100);
                Eq("no", fake.Get("secondary-sid"), "a new video starts without a second subtitle");
                Eq("0", fake.Get("sub-delay"), "no saved offset: no delay");

                List<PopupItem> turned = null;
                MainForm.PageTurn turn = (rows, keep) => turned = rows;
                var menu = f.SubsPage(turn, null);
                Ok(!menu.Any(i => i.Text == "Apply offset to this folder" || i.Text == "Clear folder offset"), "no folder rows at zero delay");
                menu.First(i => i.Text == "Secondary subtitle").Click();
                Ok(turned.Any(i => i.Text == "Off" && i.Selected), "second subtitle starts at Off");
                Ok(turned.Count(i => i.Kind == PopupKind.Item) == 2, "the main track is not offered");
                turned.Last(i => i.Kind == PopupKind.Item).Click();
                Eq("2", fake.Get("secondary-sid"), "picking sets secondary-sid");

                f.Open(@"C:\extras\one\b.mkv"); Pump(100);
                Eq("2", fake.Get("secondary-sid"), "carried to a video with the same track");
                f.SecondarySubsPage(() => { }).First(i => i.Text == "Off").Click();
                Eq("no", fake.Get("secondary-sid"), "Off resets");
                f.SecondarySubsPage(() => { }).Last(i => i.Kind == PopupKind.Item).Click();
                f.SubsPage(turn, null).Where(i => i.Kind == PopupKind.Item).ElementAt(2).Click();     // Off, track 1, track 2
                Ok(fake.Get("sid") == "2" && fake.Get("secondary-sid") == "no", "making the second one the main one frees it");
                f.SecondarySubsPage(() => { }).Last(i => i.Kind == PopupKind.Item).Click();
                fake.State.Tracks.RemoveAll(t => t.Id == 2);
                f.Open(@"C:\extras\one\c.mkv"); Pump(100);
                Eq("no", fake.Get("secondary-sid"), "a video without the track resets");

                menu = f.SubsPage(turn, null);
                turned = null;
                menu.First(i => i.Kind == PopupKind.Stepper).Plus();
                Ok(turned != null && turned.Any(i => i.Text == "Apply offset to this folder"), "the apply row appears once the delay moves");
                fake.Set("sub-delay", "1.5");
                f.SubsPage(turn, null).First(i => i.Text == "Apply offset to this folder").Click();
                Eq(1.5, store.Get(@"C:\extras\one") ?? 0, "saved for the folder");
                Eq("Saved +1.5s offset for this folder", f.NoteToastForTest.Message, "save toast");

                f.Open(@"C:\extras\two\a.mkv"); Pump(100);
                Eq("0", fake.Get("sub-delay"), "another folder is untouched");
                f.Open(@"C:\extras\one\d.mkv"); Pump(100);
                Eq("1.5", fake.Get("sub-delay"), "applied on load");
                Eq("Folder sub offset: +1.5s", f.NoteToastForTest.Message, "load toast");
                f.SubsPage(turn, null).First(i => i.Text == "Clear folder offset").Click();
                Ok(fake.Get("sub-delay") == "0" && store.Get(@"C:\extras\one") == null, "clear removes it and resets the delay");
                Ok(!f.SubsPage(turn, null).Any(i => i.Text == "Clear folder offset"), "the clear row is gone");
                f.CloseVideo();
                Eq("no", fake.Get("secondary-sid"), "closing the video resets");
            }
            finally { f.Close(); Pump(60); f.Dispose(); KeepAwake.SetOverride = null; }
        }
    }
}
