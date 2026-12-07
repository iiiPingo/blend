using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class WaveformData
    {
        public float[] Peaks = new float[0];
        public float RawMaxPeak;
        public double DurationSec;
        public int SampleRate = AudioWaveform.SampleRate;
    }

    // Fast low-priority background waveform scanner using a single ffmpeg PCM pipe pass.
    // Produces a compact normalized float[] peak array (400..800 buckets, ~3 KB per track).
    static class AudioWaveform
    {
        public const int SampleRate = 8000;
        public const int MinBuckets = 400;
        public const int DefaultBuckets = 600;
        public const int MaxBuckets = 800;

        const int BlockSamples = 128; // 16 ms per coarse block at 8 kHz

        public static int ClampBuckets(int bucketCount) =>
            bucketCount <= 0 ? DefaultBuckets : Math.Max(MinBuckets, Math.Min(MaxBuckets, bucketCount));

        public static string BuildFfmpegArgs(string filePath, int audioStreamIndex = 0)
        {
            string map = audioStreamIndex >= 0 ? "-map 0:a:" + audioStreamIndex + " " : "-map 0:a:0? ";
            return "-nostdin -hide_banner -loglevel error -i \"" + (filePath ?? "").Replace("\"", "\\\"") + "\" " +
                map + "-vn -ac 1 -ar " + SampleRate + " -f s16le pipe:1";
        }

        // Pure peak-bucketing for synthetic or in-memory 16-bit signed PCM samples.
        public static float[] BucketPeaks(short[] samples, int bucketCount = DefaultBuckets, bool normalize = true)
        {
            if (samples == null || samples.Length == 0 || bucketCount <= 0) return new float[0];
            int buckets = Math.Min(bucketCount, samples.Length);
            var peaks = new float[buckets];
            float maxPeak = 0f;

            for (int b = 0; b < buckets; b++)
            {
                int start = (int)((long)b * samples.Length / buckets);
                int end = (int)((long)(b + 1) * samples.Length / buckets);
                if (end <= start) end = Math.Min(samples.Length, start + 1);
                int maxAbs = 0;
                for (int i = start; i < end; i++)
                {
                    int v = samples[i];
                    int abs = v < 0 ? -v : v;
                    if (abs > maxAbs) maxAbs = abs;
                }
                float p = Math.Min(1f, maxAbs / 32768f);
                peaks[b] = p;
                if (p > maxPeak) maxPeak = p;
            }

            if (normalize && maxPeak > 0f)
            {
                for (int i = 0; i < buckets; i++)
                    peaks[i] = Math.Min(1f, peaks[i] / maxPeak);
            }
            return peaks;
        }

        // Pure peak-bucketing directly from little-endian s16le PCM bytes.
        public static float[] BucketPeaksFromPcm16(byte[] pcmBytes, int byteCount, int bucketCount = DefaultBuckets, bool normalize = true)
        {
            if (pcmBytes == null || byteCount < 2 || bucketCount <= 0) return new float[0];
            int count = Math.Min(byteCount, pcmBytes.Length) / 2;
            if (count <= 0) return new float[0];
            var samples = new short[count];
            for (int i = 0; i < count; i++)
                samples[i] = (short)(pcmBytes[i * 2] | (pcmBytes[i * 2 + 1] << 8));
            return BucketPeaks(samples, bucketCount, normalize);
        }

        internal static float[] DownsampleBlocks(List<float> blockPeaks, int bucketCount, bool normalize, out float rawMax)
        {
            rawMax = 0f;
            if (blockPeaks == null || blockPeaks.Count == 0 || bucketCount <= 0) return new float[0];
            int n = blockPeaks.Count;
            int buckets = Math.Min(bucketCount, n);
            var peaks = new float[buckets];
            for (int b = 0; b < buckets; b++)
            {
                int start = (int)((long)b * n / buckets);
                int end = (int)((long)(b + 1) * n / buckets);
                if (end <= start) end = Math.Min(n, start + 1);
                float m = 0f;
                for (int i = start; i < end; i++)
                    if (blockPeaks[i] > m) m = blockPeaks[i];
                peaks[b] = m;
                if (m > rawMax) rawMax = m;
            }
            if (normalize && rawMax > 0f)
            {
                for (int i = 0; i < buckets; i++)
                    peaks[i] = Math.Min(1f, peaks[i] / rawMax);
            }
            return peaks;
        }

        public static Task<WaveformData> ScanAsync(
            string ffmpegExe,
            string filePath,
            int audioStreamIndex = 0,
            int bucketCount = DefaultBuckets,
            CancellationToken ct = default(CancellationToken))
        {
            int targetBuckets = ClampBuckets(bucketCount);
            if (string.IsNullOrEmpty(ffmpegExe) || string.IsNullOrEmpty(filePath) || !File.Exists(ffmpegExe) || !File.Exists(filePath))
                return Task.FromResult(new WaveformData());

            return Task.Run(() => ScanSync(ffmpegExe, filePath, audioStreamIndex, targetBuckets, ct), ct);
        }

        static WaveformData ScanSync(string ffmpegExe, string filePath, int audioStreamIndex, int targetBuckets, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(ffmpegExe, BuildFfmpegArgs(filePath, audioStreamIndex))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            var blocks = new List<float>(4096);
            long totalSamples = 0;
            int blockSampleCount = 0;
            int blockMaxAbs = 0;
            bool hasCarryByte = false;
            byte carryByte = 0;

            try
            {
                using (var p = new Process { StartInfo = psi })
                {
                    p.ErrorDataReceived += (o, e) => { };
                    if (!p.Start()) return new WaveformData();
                    try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                    p.BeginErrorReadLine();

                    using (ct.Register(() => TryKill(p)))
                    {
                        var stream = p.StandardOutput.BaseStream;
                        var buf = new byte[16384];
                        int read;
                        while (!ct.IsCancellationRequested && (read = stream.Read(buf, 0, buf.Length)) > 0)
                        {
                            int pos = 0;
                            if (hasCarryByte)
                            {
                                int v = (short)(carryByte | (buf[0] << 8));
                                int abs = v < 0 ? -v : v;
                                if (abs > blockMaxAbs) blockMaxAbs = abs;
                                totalSamples++;
                                if (++blockSampleCount >= BlockSamples)
                                {
                                    blocks.Add(Math.Min(1f, blockMaxAbs / 32768f));
                                    blockSampleCount = 0;
                                    blockMaxAbs = 0;
                                }
                                hasCarryByte = false;
                                pos = 1;
                            }

                            int limit = read - 1;
                            for (; pos < limit; pos += 2)
                            {
                                int v = (short)(buf[pos] | (buf[pos + 1] << 8));
                                int abs = v < 0 ? -v : v;
                                if (abs > blockMaxAbs) blockMaxAbs = abs;
                                totalSamples++;
                                if (++blockSampleCount >= BlockSamples)
                                {
                                    blocks.Add(Math.Min(1f, blockMaxAbs / 32768f));
                                    blockSampleCount = 0;
                                    blockMaxAbs = 0;
                                }
                            }

                            if (pos < read)
                            {
                                hasCarryByte = true;
                                carryByte = buf[pos];
                            }
                        }

                        if (ct.IsCancellationRequested)
                        {
                            TryKill(p);
                            ct.ThrowIfCancellationRequested();
                        }

                        if (!p.WaitForExit(3000)) TryKill(p);
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Crash(ex);
                return new WaveformData();
            }

            if (blockSampleCount > 0)
                blocks.Add(Math.Min(1f, blockMaxAbs / 32768f));

            var peaks = DownsampleBlocks(blocks, targetBuckets, true, out float rawMax);
            return new WaveformData
            {
                Peaks = peaks,
                RawMaxPeak = rawMax,
                DurationSec = totalSamples / (double)SampleRate,
                SampleRate = SampleRate,
            };
        }

        static void TryKill(Process p)
        {
            try { if (p != null && !p.HasExited) p.Kill(); } catch { }
        }
    }

    // Tracks and cancels active waveform scan tasks so closing the editor or switching videos
    // immediately kills any running ffmpeg.exe process.
    sealed class AudioWaveformScanner : IDisposable
    {
        readonly object gate = new object();
        readonly HashSet<CancellationTokenSource> active = new HashSet<CancellationTokenSource>();
        bool disposed;

        public async Task<WaveformData> ScanAsync(
            string ffmpegExe,
            string filePath,
            int audioStreamIndex = 0,
            int bucketCount = AudioWaveform.DefaultBuckets,
            CancellationToken ct = default(CancellationToken))
        {
            CancellationTokenSource linked;
            lock (gate)
            {
                if (disposed) return new WaveformData();
                linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
                active.Add(linked);
            }
            try
            {
                return await AudioWaveform.ScanAsync(ffmpegExe, filePath, audioStreamIndex, bucketCount, linked.Token);
            }
            finally
            {
                lock (gate) active.Remove(linked);
                linked.Dispose();
            }
        }

        public void CancelAll()
        {
            CancellationTokenSource[] list;
            lock (gate)
            {
                list = new CancellationTokenSource[active.Count];
                active.CopyTo(list);
            }
            foreach (var cts in list)
            {
                try { cts.Cancel(); } catch { }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
            }
            CancelAll();
        }
    }
}
