using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Blend
{
    sealed class ExportProgress
    {
        public string Phase;
        public double Fraction;     // 0..1, or -1 if indeterminate
        public double Speed;        // e.g. 2.4x (NaN when unknown)
        public double EtaSeconds;   // NaN when unknown
        public string Detail;
    }

    sealed class ExportResult
    {
        public bool Ok, Canceled, CopiedToClipboard, UsedFallback;
        public string OutputPath, Error, CodecUsed;
        public long OutputBytes;
    }

    // Parses ffmpeg stderr status lines cleanly (pure, tested).
    static class FfmpegProgress
    {
        static readonly Regex TimeRx = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex SpeedRx = new Regex(@"speed=\s*([\d.]+)x", RegexOptions.Compiled);

        public static bool TryParse(string line, out double timeSec, out double speed)
        {
            timeSec = -1;
            speed = double.NaN;
            if (string.IsNullOrEmpty(line)) return false;
            var tm = TimeRx.Match(line);
            if (!tm.Success) return false;
            if (!int.TryParse(tm.Groups[1].Value, out int h) || !int.TryParse(tm.Groups[2].Value, out int m) ||
                !double.TryParse(tm.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
                return false;
            timeSec = h * 3600.0 + m * 60.0 + sec;
            var sm = SpeedRx.Match(line);
            if (sm.Success && double.TryParse(sm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sp) && sp > 0)
                speed = sp;
            return true;
        }

        public static double EstimateEta(double overallFraction, double elapsedSec)
        {
            if (overallFraction <= 0.02 || overallFraction >= 1 || elapsedSec <= 0.5) return double.NaN;
            return Math.Max(0, elapsedSec * (1.0 - overallFraction) / overallFraction);
        }

        public static string FormatEta(double etaSec)
        {
            if (double.IsNaN(etaSec) || double.IsInfinity(etaSec) || etaSec < 0) return "";
            if (etaSec < 60) return ((int)Math.Ceiling(etaSec)) + "s left";
            int mins = (int)(etaSec / 60);
            int secs = (int)(etaSec % 60);
            return mins + "m " + secs.ToString("00") + "s left";
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }
    }

    // Probes GPU encoders once, executes lossless or re-encoded ffmpeg pipelines cleanly in %TEMP%,
    // falls back from GPU to libx264 automatically, kills process + cleans incomplete outputs on cancel.
    sealed class VideoExporter
    {
        static readonly string[] GpuCandidates = { "h264_nvenc", "h264_qsv", "h264_amf" };
        static string[] cachedGpuEncoders;
        static readonly object gpuGate = new object();

        public Func<string, string, CancellationToken, Action<string>, Task<int>> RunStepOverride = null;

        public static bool CopyFileToClipboard(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                var files = new StringCollection();
                files.Add(path);
                Clipboard.SetFileDropList(files);
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
        }

        public static string[] ProbeGpuEncoders(string ffmpegExe)
        {
            lock (gpuGate)
            {
                if (cachedGpuEncoders != null) return cachedGpuEncoders;
                if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe)) return cachedGpuEncoders = new string[0];
                var ok = new List<string>();
                foreach (var enc in GpuCandidates)
                    if (ProbeEncoder(ffmpegExe, enc)) ok.Add(enc);
                return cachedGpuEncoders = ok.ToArray();
            }
        }

        public static string EncoderLabel(string codec)
        {
            switch (codec)
            {
                case "h264_nvenc": return "NVENC";
                case "h264_qsv": return "QSV";
                case "h264_amf": return "AMF";
                case "libx264": return "x264";
                case "copy": return "Lossless";
                default: return codec ?? "";
            }
        }

        static bool ProbeEncoder(string ffmpegExe, string codec)
        {
            try
            {
                var psi = new ProcessStartInfo(ffmpegExe,
                    "-hide_banner -loglevel error -f lavfi -i color=c=black:s=256x256:d=0.1 -frames:v 1 -c:v " + codec + " -f null -")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardError.ReadToEnd();
                    p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return false; }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        public async Task<ExportResult> ExportAsync(
            string ffmpegExe,
            ExportRequest req,
            string[] detectedGpu,
            Action<ExportProgress> onProgress,
            Func<string, bool> clipboardFileSink,
            CancellationToken ct)
        {
            if (string.IsNullOrEmpty(ffmpegExe) || !File.Exists(ffmpegExe))
                return new ExportResult { Error = "ffmpeg.exe wasn't found." };
            if (string.IsNullOrEmpty(req.SourcePath) || string.IsNullOrEmpty(req.OutputPath))
                return new ExportResult { Error = "Missing source or output path." };

            string codec = FfmpegArgs.ResolveCodec(req.Encoder, detectedGpu);
            bool allowGpuFallback = FfmpegArgs.RequiresReencode(req) && codec != "libx264" && req.Encoder == EncoderChoice.Auto;

            var attempt = await RunPlanAsync(ffmpegExe, req, codec, onProgress, ct);
            if (!attempt.Ok && !attempt.Canceled && allowGpuFallback)
            {
                onProgress?.Invoke(new ExportProgress
                {
                    Phase = EncoderLabel(codec) + " failed, retrying with CPU (x264)...",
                    Fraction = 0, Speed = double.NaN, EtaSeconds = double.NaN,
                });
                attempt = await RunPlanAsync(ffmpegExe, req, "libx264", onProgress, ct);
                attempt.UsedFallback = attempt.Ok;
            }

            if (attempt.Ok && req.CopyToClipboard && clipboardFileSink != null)
                attempt.CopiedToClipboard = clipboardFileSink(attempt.OutputPath);

            return attempt;
        }

        async Task<ExportResult> RunPlanAsync(string ffmpegExe, ExportRequest req, string codec, Action<ExportProgress> onProgress, CancellationToken ct)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "blend-exp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tempDir);
            string outDir = Path.GetDirectoryName(req.OutputPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            var plan = FfmpegArgs.Build(req, codec, tempDir);
            var clock = Stopwatch.StartNew();
            string lastErr = null;
            bool completed = false;

            try
            {
                // Write concat manifest if needed
                string concatFile = plan.TempPaths.FirstOrDefault(p => p.EndsWith("concat.txt", StringComparison.OrdinalIgnoreCase));
                if (concatFile != null)
                {
                    var parts = plan.TempPaths.Where(p => !p.EndsWith("concat.txt", StringComparison.OrdinalIgnoreCase)).ToList();
                    File.WriteAllText(concatFile, FfmpegArgs.ConcatFileBody(parts), new UTF8Encoding(false));
                }

                double totalWeight = Math.Max(0.01, plan.Steps.Sum(s => s.Weight));
                double doneWeight = 0;

                foreach (var step in plan.Steps)
                {
                    ct.ThrowIfCancellationRequested();
                    string stepErr = null;
                    double stepWeight = step.Weight / totalWeight;
                    double baseFrac = doneWeight / totalWeight;

                    onProgress?.Invoke(new ExportProgress
                    {
                        Phase = step.Description + (plan.IsLosslessCopy ? "" : " (" + EncoderLabel(plan.CodecUsed) + ")"),
                        Fraction = baseFrac,
                        Speed = double.NaN,
                        EtaSeconds = double.NaN,
                    });

                    int exitCode = await ExecuteStepAsync(ffmpegExe, step.Args, tempDir, ct, line =>
                    {
                        if (string.IsNullOrWhiteSpace(line)) return;
                        if (line.IndexOf("Error", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            line.IndexOf("Invalid", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            line.IndexOf("Conversion failed", StringComparison.OrdinalIgnoreCase) >= 0)
                            stepErr = line.Trim();

                        if (FfmpegProgress.TryParse(line, out double timeSec, out double speed))
                        {
                            double stepFrac = step.DurationSec > 0 ? Math.Max(0, Math.Min(1, timeSec / step.DurationSec)) : 0;
                            double overall = Math.Max(0, Math.Min(0.999, baseFrac + stepFrac * stepWeight));
                            double eta = FfmpegProgress.EstimateEta(overall, clock.Elapsed.TotalSeconds);
                            onProgress?.Invoke(new ExportProgress
                            {
                                Phase = step.Description + (plan.IsLosslessCopy ? "" : " (" + EncoderLabel(plan.CodecUsed) + ")"),
                                Fraction = overall,
                                Speed = speed,
                                EtaSeconds = eta,
                                Detail = ((int)Math.Round(overall * 100)) + "%",
                            });
                        }
                        else if (line.IndexOf("frame=", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            lastErr = line.Trim();
                        }
                    });

                    ct.ThrowIfCancellationRequested();
                    if (exitCode != 0)
                    {
                        string msg = stepErr ?? lastErr ?? ("ffmpeg exited with code " + exitCode);
                        return new ExportResult { Error = msg, CodecUsed = plan.CodecUsed };
                    }
                    doneWeight += step.Weight;
                }

                if (!File.Exists(req.OutputPath) || new FileInfo(req.OutputPath).Length == 0)
                    return new ExportResult { Error = "Export finished without creating an output file.", CodecUsed = plan.CodecUsed };

                completed = true;
                long size = new FileInfo(req.OutputPath).Length;
                onProgress?.Invoke(new ExportProgress
                {
                    Phase = "Done",
                    Fraction = 1,
                    Speed = double.NaN,
                    EtaSeconds = 0,
                    Detail = FfmpegProgress.FormatBytes(size),
                });
                return new ExportResult
                {
                    Ok = true,
                    OutputPath = req.OutputPath,
                    OutputBytes = size,
                    CodecUsed = plan.CodecUsed,
                };
            }
            catch (OperationCanceledException)
            {
                return new ExportResult { Canceled = true, CodecUsed = plan.CodecUsed };
            }
            catch (Exception ex)
            {
                Log.Crash(ex);
                return new ExportResult { Error = ex.Message, CodecUsed = plan.CodecUsed };
            }
            finally
            {
                if (!completed) TryDeleteFile(req.OutputPath);
                TryDeleteDir(tempDir);
            }
        }

        Task<int> ExecuteStepAsync(string ffmpegExe, string args, string workDir, CancellationToken ct, Action<string> onLine)
        {
            if (RunStepOverride != null) return RunStepOverride(ffmpegExe, args, ct, onLine);
            return Task.Run(() =>
            {
                var psi = new ProcessStartInfo(ffmpegExe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true,
                    StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = workDir,
                };
                using (var p = new Process { StartInfo = psi })
                {
                    p.ErrorDataReceived += (o, e) => { if (e.Data != null) onLine?.Invoke(e.Data); };
                    p.OutputDataReceived += (o, e) => { };
                    p.Start();
                    p.BeginErrorReadLine();
                    p.BeginOutputReadLine();
                    using (ct.Register(() => { try { if (!p.HasExited) p.Kill(); } catch { } }))
                    {
                        p.WaitForExit();
                    }
                    ct.ThrowIfCancellationRequested();
                    return p.ExitCode;
                }
            }, ct);
        }

        static void TryDeleteFile(string path) { try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { } }
        static void TryDeleteDir(string dir) { try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    }
}
