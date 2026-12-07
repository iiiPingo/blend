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
    sealed class AudioStreamInfo
    {
        public int StreamIndex;
        public int AudioIndex;
        public string Codec;
        public int Channels;
        public int BitrateKbps;
        public string Language;
        public string Title;
        public string Label;
    }

    sealed class MediaInfo
    {
        public string Path;
        public double Duration;
        public long SizeBytes;
        public int Width, Height, SourceRotation;
        public string VideoCodec, AudioCodec, FormatName;
        public int AudioBitrateKbps;
        public bool HasVideo, HasAudio, HasSubs;
        public readonly List<AudioStreamInfo> AudioStreams = new List<AudioStreamInfo>();
    }

    // Reads container/stream metadata and packet keyframe timestamps via ffprobe (pure parsers + thin async cache).
    static class MediaProbe
    {
        public static string InfoArgs(string path) =>
            "-v error -show_entries format=duration,size,format_name:stream=index,codec_type,codec_name,width,height,channels,bit_rate:stream_tags=language,title:stream_side_data=rotation -of default=noprint_wrappers=0 \"" + path + "\"";

        public static string AudioStreamsArgs(string path) =>
            "-v error -select_streams a -show_entries stream=index,codec_type,codec_name,channels,bit_rate:stream_tags=language,title -of default=noprint_wrappers=0 \"" + path + "\"";

        public static string AudioStreamLabel(int audioIndex, string title, string language, int channels = 0)
        {
            int num = Math.Max(0, audioIndex) + 1;
            string t = (title ?? "").Trim();
            if (t.Length > 0) return "Track " + num + " (" + t + ")";
            string lang = (language ?? "").Trim();
            if (lang.Length > 0 && !string.Equals(lang, "und", StringComparison.OrdinalIgnoreCase))
                return "Track " + num + " (" + lang + ")";
            return "Audio " + num;
        }

        public static List<AudioStreamInfo> ParseAudioStreams(string ffprobeOutput) =>
            ParseMediaInfo(null, ffprobeOutput).AudioStreams;

        public static string KeyframeArgs(string path) =>
            "-v error -select_streams v:0 -show_entries packet=pts_time,dts_time,flags -of csv=p=0 \"" + path + "\"";

        public static MediaInfo ParseMediaInfo(string path, string ffprobeOutput)
        {
            var info = new MediaInfo { Path = path };
            try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) info.SizeBytes = new FileInfo(path).Length; } catch { }
            if (string.IsNullOrEmpty(ffprobeOutput)) return info;

            string block = null, streamType = null, streamCodec = null, streamLang = null, streamTitle = null;
            int streamIdx = -1, streamW = 0, streamH = 0, streamChannels = 0, streamBps = 0, streamRot = 0;

            void FlushStream()
            {
                if (streamType == "video" && !info.HasVideo)
                {
                    info.HasVideo = true;
                    info.VideoCodec = streamCodec;
                    info.Width = streamW;
                    info.Height = streamH;
                    info.SourceRotation = NormalizeRotation(streamRot);
                }
                else if (streamType == "audio")
                {
                    int audioIdx = info.AudioStreams.Count;
                    int kbps = streamBps > 0 ? Math.Max(1, streamBps / 1000) : 0;
                    info.AudioStreams.Add(new AudioStreamInfo
                    {
                        StreamIndex = streamIdx >= 0 ? streamIdx : audioIdx,
                        AudioIndex = audioIdx,
                        Codec = streamCodec,
                        Channels = streamChannels,
                        BitrateKbps = kbps,
                        Language = streamLang,
                        Title = streamTitle,
                        Label = AudioStreamLabel(audioIdx, streamTitle, streamLang, streamChannels),
                    });
                    if (!info.HasAudio)
                    {
                        info.HasAudio = true;
                        info.AudioCodec = streamCodec;
                        if (kbps > 0) info.AudioBitrateKbps = kbps;
                    }
                }
                else if (streamType == "subtitle") info.HasSubs = true;
                streamType = streamCodec = streamLang = streamTitle = null;
                streamIdx = -1;
                streamW = streamH = streamChannels = streamBps = streamRot = 0;
            }

            foreach (var raw in ffprobeOutput.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line == "[STREAM]")
                {
                    block = "stream";
                    streamType = streamCodec = streamLang = streamTitle = null;
                    streamIdx = -1;
                    streamW = streamH = streamChannels = streamBps = streamRot = 0;
                    continue;
                }
                if (line == "[/STREAM]") { FlushStream(); block = null; continue; }
                if (line == "[FORMAT]") { block = "format"; continue; }
                if (line == "[/FORMAT]") { block = null; continue; }
                if (line.StartsWith("[")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (v == "N/A") continue;

                if (block == "format")
                {
                    if (k == "duration" && Dbl(v, out double d) && d > 0) info.Duration = d;
                    else if (k == "size" && long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out long sz) && sz > 0) info.SizeBytes = sz;
                    else if (k == "format_name") info.FormatName = v;
                }
                else if (block == "stream")
                {
                    if (k == "index" && int.TryParse(v, out int idx)) streamIdx = idx;
                    else if (k == "codec_type") streamType = v;
                    else if (k == "codec_name") streamCodec = v;
                    else if (k == "width" && int.TryParse(v, out int w)) streamW = w;
                    else if (k == "height" && int.TryParse(v, out int h)) streamH = h;
                    else if (k == "channels" && int.TryParse(v, out int ch)) streamChannels = ch;
                    else if (k == "bit_rate" && int.TryParse(v, out int bps)) streamBps = bps;
                    else if (k == "rotation" && Dbl(v, out double rot)) streamRot = (int)Math.Round(rot);
                    else if (string.Equals(k, "TAG:language", StringComparison.OrdinalIgnoreCase)) streamLang = v;
                    else if (string.Equals(k, "TAG:title", StringComparison.OrdinalIgnoreCase)) streamTitle = v;
                }
            }
            return info;
        }

        public static int NormalizeRotation(int deg) => ((deg % 360) + 360) % 360;

        public static List<double> ParseKeyframes(string csvOutput)
        {
            var list = new List<double>();
            if (string.IsNullOrEmpty(csvOutput)) return list;
            foreach (var raw in csvOutput.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                var parts = line.Split(',');
                if (parts.Length >= 3)
                {
                    // packet=pts_time,dts_time,flags
                    if (parts[2].IndexOf('K') < 0) continue;
                    if ((Dbl(parts[0], out double t) || Dbl(parts[1], out t)) && t >= 0) list.Add(t);
                }
                else if (parts.Length == 2)
                {
                    if (parts[1].IndexOf('K') < 0) continue;
                    if (Dbl(parts[0], out double t) && t >= 0) list.Add(t);
                }
                else if (Dbl(parts[0], out double t) && t >= 0) list.Add(t);
            }
            list.Sort();
            var deduped = new List<double>(list.Count);
            foreach (var t in list)
                if (deduped.Count == 0 || t - deduped[deduped.Count - 1] > 0.001) deduped.Add(t);
            return deduped;
        }

        static bool Dbl(string s, out double d) =>
            double.TryParse((s ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && !double.IsNaN(d) && !double.IsInfinity(d);
    }

    sealed class MediaProber
    {
        readonly Func<Task<string>> findFfprobe;
        readonly Dictionary<string, MediaInfo> infoCache = new Dictionary<string, MediaInfo>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, double[]> kfCache = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);

        public Func<string, CancellationToken, Task<MediaInfo>> InfoOverride = null;
        public Func<string, CancellationToken, Task<double[]>> KeyframeOverride = null;

        public MediaProber(Func<Task<string>> findFfprobe) { this.findFfprobe = findFfprobe; }

        public MediaInfo TryCachedInfo(string path) => !string.IsNullOrEmpty(path) && infoCache.TryGetValue(path, out var v) ? v : null;
        public double[] TryCachedKeyframes(string path) => !string.IsNullOrEmpty(path) && kfCache.TryGetValue(path, out var v) ? v : null;

        public void Invalidate(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            infoCache.Remove(path);
            kfCache.Remove(path);
        }

        public async Task<MediaInfo> ProbeInfoAsync(string path, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(path)) return new MediaInfo();
            if (infoCache.TryGetValue(path, out var cached)) return cached;
            MediaInfo info;
            if (InfoOverride != null) info = await InfoOverride(path, ct);
            else
            {
                string exe = await findFfprobe();
                if (string.IsNullOrEmpty(exe)) info = MediaProbe.ParseMediaInfo(path, "");
                else
                {
                    string outText = await RunProbeAsync(exe, MediaProbe.InfoArgs(path), 15000, ct);
                    info = MediaProbe.ParseMediaInfo(path, outText);
                }
            }
            infoCache[path] = info;
            return info;
        }

        public async Task<double[]> ProbeKeyframesAsync(string path, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(path)) return new double[0];
            if (kfCache.TryGetValue(path, out var cached)) return cached;
            double[] kf;
            if (KeyframeOverride != null) kf = await KeyframeOverride(path, ct);
            else
            {
                string exe = await findFfprobe();
                if (string.IsNullOrEmpty(exe)) return new double[0];
                string outText = await RunProbeAsync(exe, MediaProbe.KeyframeArgs(path), 45000, ct);
                kf = MediaProbe.ParseKeyframes(outText).ToArray();
            }
            if (kf.Length > 0) kfCache[path] = kf;
            return kf;
        }

        static Task<string> RunProbeAsync(string exe, string args, int timeoutMs, CancellationToken ct) => Task.Run(() =>
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            using (ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } }))
            {
                var stdout = p.StandardOutput.ReadToEndAsync();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } }
                ct.ThrowIfCancellationRequested();
                return stdout.Wait(2000) ? stdout.Result : "";
            }
        }, ct);
    }
}
