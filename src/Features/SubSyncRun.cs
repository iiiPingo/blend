using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Auto subtitle sync, the ffmpeg part: the first 15 minutes of audio as 8 kHz mono, and an internal subtitle
    // track copied out to a temporary file that is always deleted again. Cancelled runs kill ffmpeg.
    static class SubSyncRun
    {
        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\\\"") + "\"";
        static string Secs => SubSync.MaxSeconds.ToString(CultureInfo.InvariantCulture);

        public static string AudioArgs(string file, int ffIndex) =>
            "-nostdin -v error -i " + Q(file) + " -map " + (ffIndex >= 0 ? "0:" + ffIndex : "0:a:0") + " -vn -sn -dn -t " + Secs +
            " -af highpass=f=300,lowpass=f=3400 -ac 1 -ar " + SubSync.SampleRate + " -f s16le -";

        public static string SubArgs(string file, int ffIndex, string codec, string outFile) =>
            "-nostdin -v error -y -i " + Q(file) + " -map 0:" + ffIndex + " -t " + Secs + " -c:s " + (IsAss(codec) ? "copy" : "srt") + " " + Q(outFile);

        static bool IsAss(string codec) => codec != null && (codec.Equals("ass", StringComparison.OrdinalIgnoreCase) || codec.Equals("ssa", StringComparison.OrdinalIgnoreCase));

        // subtitles made of text (picture ones like PGS cannot be read for timing here)
        public static bool TextCodec(string codec)
        {
            switch ((codec ?? "").ToLowerInvariant())
            {
                case "subrip": case "srt": case "ass": case "ssa": case "webvtt": case "vtt": case "mov_text": case "text": case "microdvd": case "subviewer": return true;
                default: return false;
            }
        }

        // the subtitle track picked right now, read whole: an external file as it is, an internal one through ffmpeg
        public static async Task<string> SubtitleTextAsync(string ffmpeg, string video, MediaTrack sub, CancellationToken ct)
        {
            if (sub == null) return null;
            if (sub.External && !string.IsNullOrEmpty(sub.ExternalFile))
                return File.Exists(sub.ExternalFile) ? ReadText(sub.ExternalFile) : null;
            if (sub.FfIndex < 0 || !TextCodec(sub.Codec)) return null;
            string tmp = Path.Combine(Path.GetTempPath(), "Blend-subsync-" + Guid.NewGuid().ToString("N") + (IsAss(sub.Codec) ? ".ass" : ".srt"));
            try
            {
                await RunAsync(ffmpeg, SubArgs(video, sub.FfIndex, sub.Codec, tmp), null, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                return File.Exists(tmp) ? ReadText(tmp) : null;
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        static string ReadText(string path)
        {
            var info = new FileInfo(path);
            if (info.Length > 20 * 1024 * 1024) return null;       // not a subtitle
            return File.ReadAllText(path, Encoding.UTF8);          // UTF-8 with a fallback to the BOM it finds
        }

        public static async Task<SubSync.Result> DetectAsync(string ffmpeg, string video, int audioFfIndex, string subtitleText, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(subtitleText)) return null;
            var pcm = new MemoryStream();
            await RunAsync(ffmpeg, AudioArgs(video, audioFfIndex), pcm, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            byte[] data = pcm.GetBuffer();
            int len = (int)pcm.Length;
            return await Task.Run(() => SubSync.DetectDetailed(data, len, subtitleText), ct).ConfigureAwait(false);
        }

        // ffmpeg with stdout copied into 'into' (or thrown away); killed on cancel or after two minutes
        static async Task RunAsync(string exe, string args, Stream into, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            using (ct.Register(() => Kill(p)))
            using (var timeout = new Timer(_ => Kill(p), null, 120000, Timeout.Infinite))
            {
                var err = p.StandardError.ReadToEndAsync();
                var outp = p.StandardOutput.BaseStream;
                var buf = new byte[65536];
                int n;
                while ((n = await outp.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                {
                    into?.Write(buf, 0, n);
                    if (into != null && into.Length > SubSync.MaxSeconds * SubSync.SampleRate * 2 + 65536) { Kill(p); break; }
                }
                await Task.Run(() => p.WaitForExit(5000)).ConfigureAwait(false);
                await Task.WhenAny(err, Task.Delay(2000)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
        }

        static void Kill(Process p) { try { if (!p.HasExited) p.Kill(); } catch { } }
    }
}
