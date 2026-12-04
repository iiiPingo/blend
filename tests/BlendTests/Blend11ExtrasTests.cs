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
            if (OnHiddenDesktop) ExtrasWindow();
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
