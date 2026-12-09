using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Auto subtitle sync, the ffmpeg part: the first 15 minutes of audio as 8 kHz mono, and an internal subtitle
    // track copied out to a temporary file that is always deleted again. Cancelled runs kill ffmpeg.
    // A stream is read over http for one three minute window only.
    static class SubSyncRun
    {
        // a stream as mpv is playing it: its address, and the headers and proxy it needs
        public sealed class StreamSource
        {
            public string Url;
            public IDictionary<string, string> Headers;
            public string Proxy;
        }

        public const int StreamTimeoutMs = 90000;

        public static bool IsHttp(string url) => url != null &&
            (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        // One argument, quoted the way Windows programs split a command line: an address or a header that came from a web page
        // can hold quotes, and must never turn into extra ffmpeg options.
        public static string Arg(string s)
        {
            var sb = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s ?? "")
            {
                if (c == '\\') { slashes++; continue; }
                sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        // the audio window to stdout, and (subOut set) the same window of an internal subtitle track to a file
        public static string StreamArgs(StreamSource src, int audioFfIndex, double start, int subFfIndex = -1, string subCodec = null, string subOut = null)
        {
            var a = new StringBuilder("-nostdin -v error -y -protocol_whitelist http,https,tcp,tls,crypto,httpproxy,data");
            if (src.Headers != null)
            {
                var lines = new List<string>(SourceClient.MpvHeaderLines(src.Headers));
                foreach (var kv in src.Headers)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value) || kv.Value.IndexOfAny(new[] { '\r', '\n' }) >= 0) continue;
                    if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase)) lines.Insert(0, "Referer: " + kv.Value);
                    else if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) a.Append(" -user_agent ").Append(Arg(kv.Value));
                }
                if (lines.Count > 0) a.Append(" -headers ").Append(Arg(string.Concat(lines.Select(l => l + "\r\n"))));
            }
            if (!string.IsNullOrEmpty(src.Proxy)) a.Append(" -http_proxy ").Append(Arg(src.Proxy));
            a.Append(" -ss ").Append(start.ToString("0.###", CultureInfo.InvariantCulture))
             .Append(" -t ").Append(SubSync.StreamSeconds.ToString(CultureInfo.InvariantCulture))
             .Append(" -i ").Append(Arg(src.Url))
             .Append(" -map ").Append(audioFfIndex >= 0 ? "0:" + audioFfIndex : "0:a:0")
             .Append(" -vn -sn -dn -af highpass=f=300,lowpass=f=3400 -ac 1 -ar ").Append(SubSync.SampleRate).Append(" -f s16le -");
            // (avoid_negative_ts: a line already on screen when the window starts must not push every later time along)
            if (subOut != null) a.Append(" -map 0:").Append(subFfIndex).Append(" -c:s ").Append(IsAss(subCodec) ? "copy" : "srt").Append(" -avoid_negative_ts disabled ").Append(Arg(subOut));
            return a.ToString();
        }

        // externalText: the picked subtitle when it is a file; null when it is a track inside the stream
        public static async Task<SubSync.Result> DetectStreamAsync(string ffmpeg, StreamSource src, int audioFfIndex, MediaTrack sub, string externalText,
            double position, double duration, CancellationToken ct)
        {
            if (!IsHttp(src?.Url)) return new SubSync.Result { Reason = "Couldn't read audio from this stream" };
            var all = externalText != null ? SubSync.Intervals(externalText) : null;
            if (all != null && all.Count < 5) return new SubSync.Result { Reason = "Not enough dialogue lines in this subtitle track" };
            double start = SubSync.StreamWindowStart(all, position, duration);
            string tmp = all != null ? null : Path.Combine(Path.GetTempPath(), "Blend-subsync-" + Guid.NewGuid().ToString("N") + (IsAss(sub.Codec) ? ".ass" : ".srt"));
            try
            {
                var pcm = new MemoryStream();
                await RunAsync(ffmpeg, StreamArgs(src, audioFfIndex, start, sub.FfIndex, sub.Codec, tmp), pcm, ct, StreamTimeoutMs).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (pcm.Length < SubSync.StreamMinSeconds * SubSync.SampleRate * 2) return new SubSync.Result { Reason = "Couldn't read audio from this stream" };
                // ffmpeg's own subtitle times already count from the window's start
                var cues = all != null ? SubSync.InWindow(all, start) : SubSync.Intervals(File.Exists(tmp) ? ReadText(tmp) : null);
                if (cues.Count < 5) return new SubSync.Result { Reason = "Not enough dialogue around this point, try again during a talking scene" };
                byte[] data = pcm.GetBuffer();
                int len = (int)pcm.Length;
                return await Task.Run(() => SubSync.DetectCues(data, len, cues), ct).ConfigureAwait(false);
            }
            finally { try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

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

        // ffmpeg with stdout copied into 'into' (or thrown away); killed on cancel or after timeoutMs
        static async Task RunAsync(string exe, string args, Stream into, CancellationToken ct, int timeoutMs = 120000)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            using (ct.Register(() => Kill(p)))
            using (var timeout = new Timer(_ => Kill(p), null, timeoutMs, Timeout.Infinite))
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
