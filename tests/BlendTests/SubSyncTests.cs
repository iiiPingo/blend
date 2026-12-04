using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    // Auto subtitle sync: the parsers, the voice envelope and the shift search, on made-up speech.
    static partial class Test
    {
        // a made-up conversation: lines of 0.8-4 s with 0.3-3 s pauses
        static List<SubSync.Interval> Talk(int seed, double seconds)
        {
            var rnd = new Random(seed);
            var list = new List<SubSync.Interval>();
            double t = 2 + rnd.NextDouble() * 3;
            while (t < seconds - 5)
            {
                double len = 0.8 + rnd.NextDouble() * 3.2;
                list.Add(new SubSync.Interval(t, t + len));
                t += len + 0.3 + rnd.NextDouble() * 2.7;
            }
            return list;
        }

        // 8 kHz 16-bit audio: loud noise while someone talks (a little softer between words), quiet hiss otherwise
        static byte[] Audio(List<SubSync.Interval> talk, double seconds, int seed)
        {
            var rnd = new Random(seed);
            int n = (int)(seconds * SubSync.SampleRate);
            var pcm = new byte[n * 2];
            int at = 0;
            for (int i = 0; i < n; i++)
            {
                double t = i / (double)SubSync.SampleRate;
                while (at < talk.Count && talk[at].End < t) at++;
                bool on = at < talk.Count && t >= talk[at].Start && t < talk[at].End;
                double amp = on ? 3000 + 2500 * Math.Sin(t * 9) * Math.Sin(t * 9) : 150;
                short v = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, (rnd.NextDouble() * 2 - 1) * amp * 1.7));
                pcm[i * 2] = (byte)(v & 0xFF); pcm[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
            }
            return pcm;
        }

        static string Ts(double s, char sep = ',')
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, s));
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}{3}{4:000}", (int)t.TotalHours, t.Minutes, t.Seconds, sep, t.Milliseconds);
        }

        // the same lines as an .srt, moved by 'shift' and each edge a little off, like a real timing job
        static string Srt(List<SubSync.Interval> talk, double shift, int seed)
        {
            var rnd = new Random(seed);
            var sb = new StringBuilder();
            int n = 1;
            foreach (var i in talk)
            {
                double a = i.Start + shift + (rnd.NextDouble() - 0.5) * 0.3, b = i.End + shift + (rnd.NextDouble() - 0.5) * 0.3;
                if (b <= 0) continue;
                sb.Append(n++).Append("\r\n").Append(Ts(a)).Append(" --> ").Append(Ts(b)).Append("\r\n").Append("Some words\r\n\r\n");
            }
            return sb.ToString();
        }

        static void SubSync_()
        {
            // ---- parsing
            var srt = SubSync.Intervals("1\r\n00:00:01,000 --> 00:00:02,500\r\nHello there\r\n\r\n2\r\n00:00:05,000 --> 00:00:06,000\r\n[music]\r\n\r\n" +
                "3\r\n00:00:07,000 --> 00:00:08,000\r\n♪ la la ♪\r\n\r\n4\r\n00:00:09,000 --> 00:00:10,000\r\n<i>Hi</i>\r\n\r\n5\r\n00:00:09,500 --> 00:00:11,000\r\nagain\r\n");
            Eq("1.00-2.50 9.00-11.00", string.Join(" ", srt), "srt: [music] and songs left out, overlaps joined");
            var vtt = SubSync.Intervals("WEBVTT\n\n00:01.000 --> 00:02.000 align:start\nOne\n\n1:00:00.500 --> 1:00:01.250\nTwo\n");
            Eq("1.00-2.00 3600.50-3601.25", string.Join(" ", vtt), "vtt: short and long times, cue settings ignored");
            var ass = SubSync.Intervals("[Script Info]\nTitle: x\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n" +
                "Dialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,Hello, with a comma\n" +
                "Dialogue: 0,0:00:03.00,0:00:04.00,Signs,,0,0,0,,{\\an8}A STREET\n" +
                "Dialogue: 0,0:00:05.00,0:00:06.00,Default,,0,0,0,,{\\pos(10,10)}TOWN HALL\n" +
                "Dialogue: 0,0:00:07.00,0:00:08.00,Default,,0,0,0,,{\\p1}m 0 0 l 10 10{\\p0}\n" +
                "Dialogue: 0,0:00:09.00,0:00:10.00,OP Romaji,,0,0,0,,{\\k20}la{\\k20}la\n" +
                "Comment: 0,0:00:11.00,0:00:12.00,Default,,0,0,0,,note\n" +
                "Dialogue: 0,0:00:13.00,0:00:14.50,Main,,0,0,0,,Two\\Nlines\n" +
                "Dialogue: 0,0:00:20.00,0:00:59.00,Default,,0,0,0,,a very long note\n");
            Eq("1.00-2.00 13.00-14.50", string.Join(" ", ass), "ass: signs, positioned text, drawings, songs, comments and overlong lines left out");
            Ok(SubSync.Intervals("").Count == 0 && SubSync.Intervals(null).Count == 0, "nothing in, nothing out");
            Eq(3723.45, SubSync.Time("1:02:03,45"), "time with a comma");

            // ---- envelope and voice detection
            var talk = Talk(7, 600);
            var pcm = Audio(talk, 600, 8);
            var env = SubSync.Envelope(pcm, pcm.Length);
            Eq(12000, env.Length, "one level per 50 ms");
            var voice = SubSync.Voice(env);
            var truth = SubSync.Mask(talk, env.Length);
            double agree = voice.Zip(truth, (a, b) => a == b ? 1.0 : 0).Average();
            Ok(agree > 0.9, "voice detection matches the talking (" + agree.ToString("0.00", CultureInfo.InvariantCulture) + ")");
            Ok(SubSync.Voice(SubSync.Envelope(new byte[160000], 160000)).All(v => v == 0), "silence has no voice");

            // ---- positive offset: subtitles 1.4 s early, so they need to come 1.4 s later
            var r = SubSync.Detect(pcm, pcm.Length, Srt(talk, -1.4, 9));
            Ok(r != null && Math.Abs(r.Offset - 1.4) <= 0.06, "early subtitles found +1.4s (" + r + ")");
            Ok(r != null && r.Outcome == SubSync.Outcome.Synced, "and it is sure enough to apply");
            Eq("Synced subtitles (+1.4s)", SubSync.Message(r), "toast text");

            // ---- negative offset: 2.35 s late
            r = SubSync.Detect(pcm, pcm.Length, Srt(talk, 2.35, 10));
            Ok(r != null && Math.Abs(r.Offset + 2.35) <= 0.06, "late subtitles found -2.35s (" + r + ")");
            Ok(r != null && r.Outcome == SubSync.Outcome.Synced, "sure enough to apply");
            Ok(SubSync.Message(r).StartsWith("Synced subtitles (-2.", StringComparison.Ordinal), "minus sign in the toast: " + SubSync.Message(r));

            // ---- far but inside the window
            r = SubSync.Detect(pcm, pcm.Length, Srt(talk, -12.6, 11));
            Ok(r != null && Math.Abs(r.Offset - 12.6) <= 0.06 && r.Confident, "12.6 s found too (" + r + ")");

            // ---- already in sync
            r = SubSync.Detect(pcm, pcm.Length, Srt(talk, 0, 12));
            Ok(r != null && Math.Abs(r.Offset) < SubSync.MinOffset, "in-sync subtitles stay put (" + r + ")");
            Eq(SubSync.Outcome.InSync, r?.Outcome, "reported as in sync");
            Eq("Subtitles already in sync", SubSync.Message(r), "in-sync text");
            r = SubSync.Detect(pcm, pcm.Length, Srt(talk, 0.15, 13));
            Eq(SubSync.Outcome.InSync, r?.Outcome, "0.15 s is under the 0.25 s floor");

            // ---- low confidence: subtitles from another video entirely
            r = SubSync.Detect(pcm, pcm.Length, Srt(Talk(99, 600), 0, 14));
            Ok(r == null || r.Outcome == SubSync.Outcome.NoMatch, "unrelated subtitles are not applied (" + r + ")");
            Eq("Could not detect subtitle offset", SubSync.Message(r), "no-match text");
            for (int seed = 20; seed < 26; seed++)
            {
                var other = SubSync.Detect(pcm, pcm.Length, Srt(Talk(seed * 13, 600), 0, seed));
                Ok(other == null || other.Outcome == SubSync.Outcome.NoMatch, "unrelated subtitles, try " + seed + " (" + other + ")");
            }
            // and silent audio
            var quiet = new byte[600 * SubSync.SampleRate * 2];
            r = SubSync.Detect(quiet, quiet.Length, Srt(talk, 1, 15));
            Ok(r == null || r.Outcome == SubSync.Outcome.NoMatch, "silent audio: no guess");
            // too few lines to tell
            Ok(SubSync.Detect(pcm, pcm.Length, Srt(talk.Take(3).ToList(), 1, 16)) == null, "three lines are not enough");
            // a shift past the window is not invented as a near one
            r = SubSync.Detect(pcm, pcm.Length, Srt(talk, -40, 17));
            Ok(r == null || r.Outcome == SubSync.Outcome.NoMatch || Math.Abs(r.Offset - 40) < 0.1, "40 s off is out of reach, so no wrong answer (" + r + ")");

            // ---- what gets applied, given the delay already set
            var found = new SubSync.Result { Offset = 1.4, Peak = 0.6, Z = 12, Lead = 0.2 };
            Eq(1.4, SubSync.Decide(found, 0, out string msg), "applies the offset");
            Eq("Synced subtitles (+1.4s)", msg, "with its toast");
            Ok(SubSync.Decide(found, 1.3, out msg) == null && msg == "Subtitles already in sync", "already set by hand: left alone");
            var none = new SubSync.Result { Offset = 0.1, Peak = 0.6, Z = 12, Lead = 0.2 };
            Ok(SubSync.Decide(none, 2, out msg) == 0 && msg == "Synced subtitles (back to 0.0s)", "a wrong hand-set delay goes back to zero");
            var weak = new SubSync.Result { Offset = 3, Peak = 0.05, Z = 2, Lead = 0.001 };
            Ok(SubSync.Decide(weak, 0, out msg) == null && msg == "Could not detect subtitle offset", "low confidence changes nothing");
            Ok(SubSync.Decide(null, 0, out msg) == null && msg == "Could not detect subtitle offset", "no result changes nothing");

            // ---- ffmpeg arguments
            string a = SubSyncRun.AudioArgs(@"C:\v\a b.mkv", 2);
            Ok(a.Contains("-map 0:2 ") && a.Contains("-ac 1 -ar 8000 -f s16le") && a.Contains("-t 900") && a.Contains("\"C:\\v\\a b.mkv\""), "audio args: " + a);
            Ok(SubSyncRun.AudioArgs("x.mp4", -1).Contains("-map 0:a:0 "), "no stream index: first audio");
            string s = SubSyncRun.SubArgs("x.mkv", 3, "ass", @"C:\t\o.ass");
            Ok(s.Contains("-map 0:3 ") && s.Contains("-c:s copy") && s.EndsWith("\"C:\\t\\o.ass\"", StringComparison.Ordinal), "ass copied as it is: " + s);
            Ok(SubSyncRun.SubArgs("x.mkv", 3, "subrip", "o.srt").Contains("-c:s srt"), "others become srt");
            Ok(SubSyncRun.TextCodec("subrip") && SubSyncRun.TextCodec("ass") && SubSyncRun.TextCodec("webvtt") && SubSyncRun.TextCodec("mov_text"), "text subtitles can be read");
            Ok(!SubSyncRun.TextCodec("hdmv_pgs_subtitle") && !SubSyncRun.TextCodec("dvd_subtitle") && !SubSyncRun.TextCodec(null), "picture subtitles cannot");
        }

        // the editor playhead: taller than the track with a cap above it, a dark halo on the bright selected part,
        // and keyframe ticks fainter than it
        static void EditorPlayhead_()
        {
            var tl = new EditTimeline(); tl.Reset(100);
            using (var bar = new BottomBar(1f) { Width = 900, HasFile = true, Duration = 100, Position = 50, Timeline = tl, History = new EditHistory(tl), Keyframes = new[] { 10.0, 20, 30, 40, 60, 70 } })
            {
                bar.EditMode = true;
                bar.CreateControl();
                using (var bmp = new Bitmap(bar.Width, bar.Height))
                {
                    bar.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                    var ph = bar.PlayheadRect;
                    var sr = bar.SeekRect;
                    float trackTop = sr.Y + (sr.Height - 8) / 2f, trackBottom = trackTop + 8;
                    Ok(ph.Width > 0 && ph.Top < trackTop - 5 && ph.Bottom > trackBottom + 3, "playhead stands above and below the track: " + ph);
                    Ok(ph.Width >= 10, "with a cap wider than the needle");
                    int cx = (int)Math.Round(ph.X + ph.Width / 2), my = (int)Math.Round(trackTop + 4);
                    float Lum(Color c) => (0.3f * c.R + 0.59f * c.G + 0.11f * c.B) / 255f;
                    var needle = bmp.GetPixel(cx, my);
                    var halo = bmp.GetPixel(cx + 2, my);
                    var seg = bmp.GetPixel(cx + 12, my);
                    Ok(Lum(needle) > 0.8f, "needle is bright (" + needle + ")");
                    Ok(Lum(halo) < 0.15f && Lum(seg) > Lum(halo) + 0.25f, "a dark halo between the needle and the bright part (" + halo + " vs " + seg + ")");
                    var cap = bmp.GetPixel(cx, (int)Math.Round(ph.Top + 3));
                    Ok(Lum(cap) > 0.8f, "cap is bright (" + cap + ")");
                    int kx = (int)Math.Round(sr.X + sr.Width * 0.3f);
                    float kfBright = 0;
                    for (int y = (int)trackBottom + 2; y < (int)trackBottom + 6; y++) kfBright = Math.Max(kfBright, Lum(bmp.GetPixel(kx, y)));
                    Ok(kfBright < Lum(needle) - 0.3f, "keyframe ticks are fainter than the playhead (" + kfBright.ToString("0.00") + ")");
                }
            }
        }

        // in the window: on open when the setting is on, Undo, the manual item and its messages, and cancelling
        static void SubSyncWindow_()
        {
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            KeepAwake.SetOverride = flags => 0;
            var fake = new FakePlayer();
            var st = new Settings { Window = new Rectangle(120, 90, 1100, 680), AutoSyncSubs = true };
            var f = new MainForm(st, null) { PlayerFactory = h => fake, ClipboardSink = b => true, CursorSource = () => new Point(-4000, -4000) };
            int runs = 0;
            SubSync.Result next = new SubSync.Result { Offset = 1.4, Peak = 0.6, Z = 12, Lead = 0.2 };
            var gate = new TaskCompletionSource<bool>();
            bool useGate = false;
            f.SubSyncOverrideForTest = async (path, sub) => { runs++; if (useGate) await gate.Task; return next; };
            try
            {
                f.Show(); Pump(150);
                fake.State.Duration = 1500;
                fake.State.Tracks.Add(new MediaTrack { Id = 1, Type = "audio", Selected = true, FfIndex = 1 });
                fake.State.Tracks.Add(new MediaTrack { Id = 2, Type = "sub", Codec = "subrip", Selected = true, FfIndex = 2 });
                f.Open(@"C:\v\a.mkv"); fake.Raise(); Pump(1600);
                Eq(1, runs, "runs once after the video opens");
                Eq("1.4", fake.Get("sub-delay"), "sub-delay set to the offset");
                var t = f.SkipToastForTest;
                Ok(t.Visible && t.Message == "Synced subtitles (+1.4s)" && t.ActionText == "Undo", "toast with Undo: " + t.Message);
                t.Invoke_();
                Eq("0", fake.Get("sub-delay"), "Undo puts the old delay back");

                // manual, nothing to change
                next = new SubSync.Result { Offset = 0.05, Peak = 0.6, Z = 12, Lead = 0.2 };
                var item = f.SubsPage((r, k) => { }, () => { }).First(i => i.Text == "Auto-sync now");
                Ok(!item.Disabled, "Auto-sync now is there with a subtitle track on");
                item.Click(); Pump(200);
                Ok(f.NoteToastForTest.Message == "Subtitles already in sync" && fake.Get("sub-delay") == "0", "manual: already in sync: " + f.NoteToastForTest.Message);
                next = new SubSync.Result { Offset = 4, Peak = 0.05, Z = 2, Lead = 0.001 };
                item.Click(); Pump(200);
                Ok(f.NoteToastForTest.Message == "Could not detect subtitle offset" && fake.Get("sub-delay") == "0", "manual: low confidence changes nothing");

                // a new video stops a running sync, and its result is never applied
                next = new SubSync.Result { Offset = -3, Peak = 0.6, Z = 12, Lead = 0.2 };
                useGate = true;
                item.Click(); Pump(50);
                Ok(f.SubSyncRunning, "running in the background");
                Ok(f.SubsPage((r, k) => { }, () => { }).First(i => i.Text == "Auto-sync now").Disabled, "and the item waits meanwhile");
                st.AutoSyncSubs = false;
                f.Open(@"C:\v\b.mkv"); fake.Raise(); Pump(50);
                Ok(!f.SubSyncRunning, "opening another video cancels it");
                gate.SetResult(true); Pump(200);
                Eq("0", fake.Get("sub-delay"), "the old video's offset is not applied to the new one");
                Pump(1400);
                Eq(4, runs, "auto-sync off: nothing runs on open");

                // no subtitle track: the item is greyed out
                foreach (var tr in fake.State.Tracks) tr.Selected = tr.Type != "sub";
                Ok(f.SubsPage((r, k) => { }, () => { }).First(i => i.Text == "Auto-sync now").Disabled, "no subtitle track on: item greyed out");
            }
            finally { f.Close(); Pump(60); KeepAwake.SetOverride = null; }
        }
    }
}
