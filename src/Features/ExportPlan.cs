using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Blend
{
    enum ExportMode { LosslessCopy, TargetSize, Quality }
    enum ResolutionCap { Original = 0, P1080 = 1080, P720 = 720, P480 = 480 }
    enum EncoderChoice { Auto, Nvenc, Qsv, Amf, X264 }
    enum CropChoice { None, BlackBars, Custom }

    sealed class BitratePlan
    {
        public int VideoKbps, AudioKbps, TotalKbps;
        public long TargetBytes;
        public bool IsTight, IsTooSmall;
        public string Warning;
    }

    sealed class ExportRequest
    {
        public string SourcePath, OutputPath;
        public ExportMode Mode = ExportMode.LosslessCopy;
        public List<EditSegment> Segments = new List<EditSegment>();
        public double SourceDuration;
        public int SourceWidth, SourceHeight;
        public bool HasAudio = true;
        public bool MuteAudio;                          // Remove audio: -an, and the whole size budget goes to the picture
        public EditAudio Audio;                         // Multi-layer editor audio model (null or untouched => pure stream copy)
        public bool HasCustomAudio => !MuteAudio && Audio != null && Audio.HasCustomAudioEdits;
        public bool KeepsAudio
        {
            get
            {
                if (MuteAudio) return false;
                if (Audio != null && Audio.HasCustomAudioEdits)
                {
                    if (Audio.IsAllMuted(Segments)) return false;
                    return HasAudio || Audio.HasExternalLayers;
                }
                return HasAudio;
            }
        }
        public CropRect? Crop;
        public int RotateDegrees;                       // 0, 90, 180, 270 clockwise
        public ResolutionCap ResolutionCap = ResolutionCap.Original;
        public double TargetMb = 25;
        public int Crf = 22;                            // Quality mode: 18 (high), 22 (balanced), 26 (compact)
        public EncoderChoice Encoder = EncoderChoice.Auto;
        public bool TwoPass = true;                     // Used for libx264 in TargetSize mode
        public bool CopyToClipboard;
        public BitratePlan Budget;                      // TargetSize: a ready-made budget (Copy clip); null = worked out from TargetMb
        public bool ForClip;                            // lossless copy keeps one picture and the audio only, so any source fits in .mp4
        public IReadOnlyList<double> Keyframes;         // source keyframe times (sorted); Save uses them to check a lossless copy's length

        public double OutputDuration => Segments != null && Segments.Count > 0 ? Segments.Sum(s => s.Duration) : Math.Max(0, SourceDuration);
    }

    sealed class ExportStep
    {
        public string Args;
        public string Description;
        public double DurationSec;
        public double Weight = 1;
        public bool IsPass1;
    }

    sealed class ExportExecutionPlan
    {
        public readonly List<ExportStep> Steps = new List<ExportStep>();
        public readonly List<string> TempPaths = new List<string>();
        public bool IsLosslessCopy;
        public string CodecUsed;
    }

    // Target-size bitrate budgeting (pure, tested): leaves container overhead headroom so outputs fit size limits reliably.
    static class BitrateMath
    {
        public const double OverheadFactor = 0.955;      // ~4.5% headroom for MP4 muxing overhead + VBR swing
        public const int MinVideoKbps = 32;

        public static BitratePlan Calculate(double durationSec, double targetMb, bool hasAudio)
        {
            var plan = new BitratePlan();
            if (durationSec <= 0 || double.IsNaN(durationSec) || targetMb <= 0 || double.IsNaN(targetMb))
            {
                plan.IsTooSmall = true;
                plan.Warning = "Missing clip duration or target size.";
                return plan;
            }
            // Binary MiB (1024*1024) with 0.955 safety also stays safely under decimal MB caps for common presets (10/25/50 MB)
            long targetBytes = (long)Math.Floor(targetMb * 1024.0 * 1024.0);
            plan.TargetBytes = targetBytes;
            double totalKbps = targetBytes * 8.0 * OverheadFactor / durationSec / 1000.0;
            int audioKbps = !hasAudio ? 0 : totalKbps < 200 ? 64 : totalKbps < 420 ? 96 : 128;
            double rawVideo = totalKbps - audioKbps;

            plan.TotalKbps = (int)Math.Max(MinVideoKbps, Math.Floor(totalKbps));
            plan.AudioKbps = audioKbps;
            plan.VideoKbps = (int)Math.Max(MinVideoKbps, Math.Floor(rawVideo));

            if (rawVideo < 50)
            {
                plan.IsTooSmall = true;
                plan.IsTight = true;
                plan.Warning = targetMb.ToString("0.#", CultureInfo.InvariantCulture) + " MB is unrealistically small for " +
                    BottomBar.Time(durationSec) + " (" + Math.Max(1, (int)Math.Floor(rawVideo)) + " kbps video). Trim shorter or pick a larger size.";
            }
            else if (rawVideo < 140)
            {
                plan.IsTight = true;
                plan.Warning = "Very low bitrate (" + plan.VideoKbps + " kbps video). Lowering resolution or trimming will look much sharper.";
            }
            return plan;
        }
    }

    static class OutputNamer
    {
        public static string DefaultExtension(ExportMode mode, string sourcePath, bool reencode)
        {
            if (mode == ExportMode.LosslessCopy && !reencode)
            {
                string ext = Path.GetExtension(sourcePath ?? "");
                if (!string.IsNullOrEmpty(ext)) return ext;
            }
            return ".mp4";
        }

        public static string Tag(ExportRequest req)
        {
            if (req.Mode == ExportMode.TargetSize) return req.TargetMb.ToString("0.#", CultureInfo.InvariantCulture) + "MB";
            if (req.Mode == ExportMode.Quality) return req.Crop.HasValue ? "cropped" : "compressed";
            if (req.Segments != null && req.Segments.Count > 1) return "merged";
            bool trimmed = req.Segments != null && req.Segments.Count == 1 &&
                (req.Segments[0].Start > 0.05 || (req.SourceDuration > 0 && req.SourceDuration - req.Segments[0].End > 0.05));
            if (trimmed) return "cut";
            if (req.Crop.HasValue) return "cropped";
            if (MediaProbe.NormalizeRotation(req.RotateDegrees) != 0) return "rotated";
            return "export";
        }

        public static string FreePath(string sourcePath, string exportFolder, string tag, string ext, Func<string, bool> exists = null)
        {
            exists = exists ?? File.Exists;
            string dir = !string.IsNullOrWhiteSpace(exportFolder) ? exportFolder.Trim() : Path.GetDirectoryName(sourcePath ?? "");
            if (string.IsNullOrWhiteSpace(dir)) dir = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            string stem = Path.GetFileNameWithoutExtension(sourcePath ?? "video");
            if (string.IsNullOrEmpty(stem)) stem = "video";
            if (string.IsNullOrEmpty(ext)) ext = ".mp4";
            if (!ext.StartsWith(".")) ext = "." + ext;

            bool Taken(string p) => exists(p) || string.Equals(Path.GetFullPath(p), Path.GetFullPath(sourcePath ?? ""), StringComparison.OrdinalIgnoreCase);

            string candidate = Path.Combine(dir, stem + " - " + tag + ext);
            for (int i = 2; Taken(candidate); i++)
                candidate = Path.Combine(dir, stem + " - " + tag + " (" + i + ")" + ext);
            return candidate;
        }
    }

    // Pure ffmpeg command builder for lossless cut/merge, metadata/pixel rotate, crop, resolution cap, and shrink.
    static class FfmpegArgs
    {
        public static bool RequiresReencode(ExportRequest req) =>
            req.Mode != ExportMode.LosslessCopy || req.Crop.HasValue || req.ResolutionCap != ResolutionCap.Original;

        public static string ResolveCodec(EncoderChoice choice, ICollection<string> availableGpu)
        {
            bool Has(string c) => availableGpu != null && availableGpu.Contains(c);
            switch (choice)
            {
                case EncoderChoice.Nvenc: return "h264_nvenc";
                case EncoderChoice.Qsv: return "h264_qsv";
                case EncoderChoice.Amf: return "h264_amf";
                case EncoderChoice.X264: return "libx264";
                default:
                    if (Has("h264_nvenc")) return "h264_nvenc";
                    if (Has("h264_qsv")) return "h264_qsv";
                    if (Has("h264_amf")) return "h264_amf";
                    return "libx264";
            }
        }

        public static string VideoFilter(CropRect? crop, int rotateDegrees, ResolutionCap cap, int srcW, int srcH)
        {
            var filters = new List<string>();
            int w = srcW, h = srcH;
            if (crop.HasValue)
            {
                var c = crop.Value;
                int cw = c.W & ~1, ch = c.H & ~1;
                if (cw > 2 && ch > 2)
                {
                    filters.Add("crop=" + cw + ":" + ch + ":" + c.X + ":" + c.Y);
                    w = cw; h = ch;
                }
            }
            int rot = MediaProbe.NormalizeRotation(rotateDegrees);
            if (rot == 90) { filters.Add("transpose=1"); int tmp = w; w = h; h = tmp; }
            else if (rot == 180) filters.Add("transpose=1,transpose=1");
            else if (rot == 270) { filters.Add("transpose=2"); int tmp = w; w = h; h = tmp; }

            int maxShort = (int)cap;
            if (maxShort > 0)
            {
                if (w > 0 && h > 0)
                {
                    int shortSide = Math.Min(w, h);
                    if (shortSide > maxShort)
                    {
                        double ratio = maxShort / (double)shortSide;
                        int nw = Math.Max(2, ((int)Math.Round(w * ratio)) & ~1);
                        int nh = Math.Max(2, ((int)Math.Round(h * ratio)) & ~1);
                        filters.Add("scale=" + nw + ":" + nh + ":flags=lanczos");
                    }
                }
                else
                {
                    filters.Add("scale='if(gte(iw,ih),-2,min(" + maxShort + ",iw))':'if(gte(iw,ih),min(" + maxShort + ",ih),-2)':flags=lanczos");
                }
            }
            return string.Join(",", filters);
        }

        // FFmpeg -display_rotation takes counter-clockwise degrees (CW 90 => -90, CW 270 => 90, 180 => 180).
        public static string DisplayRotationPrefix(int rotateDegrees)
        {
            int rot = MediaProbe.NormalizeRotation(rotateDegrees);
            if (rot == 90) return "-display_rotation:v:0 -90 ";
            if (rot == 180) return "-display_rotation:v:0 180 ";
            if (rot == 270) return "-display_rotation:v:0 90 ";
            return "";
        }

        public static string ConcatFileBody(IEnumerable<string> segmentPaths) =>
            string.Join(Environment.NewLine, segmentPaths.Select(p => "file '" + (p ?? "").Replace("'", "'\\''") + "'"));

        // a lossless copy keeps the audio streams, or drops them all when muted
        static string Audio(ExportRequest req) => req.MuteAudio ? "-an " : "-map 0:a? ";
        static string Video(ExportRequest req) => req.ForClip ? "-map 0:v:0 " : "-map 0:v ";
        static string Subs(ExportRequest req) => req.ForClip ? "-sn " : "-map 0:s? ";

        static string Fmt(double seconds) => Math.Max(0, seconds).ToString("0.###", CultureInfo.InvariantCulture);
        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\\\"") + "\"";
        static bool IsMp4Like(string path)
        {
            string e = Path.GetExtension(path ?? "").ToLowerInvariant();
            return e == ".mp4" || e == ".m4v" || e == ".mov";
        }

        public static ExportExecutionPlan Build(ExportRequest req, string codec, string tempDir)
        {
            var plan = new ExportExecutionPlan();
            bool reencode = RequiresReencode(req);
            var segs = req.Segments != null && req.Segments.Count > 0
                ? req.Segments
                : new List<EditSegment> { new EditSegment { Start = 0, End = Math.Max(0, req.SourceDuration), Keep = true } };
            bool isSingleFull = segs.Count == 1 && segs[0].Start <= 0.05 && (req.SourceDuration <= 0 || req.SourceDuration - segs[0].End <= 0.05);
            string outExt = Path.GetExtension(req.OutputPath ?? "").ToLowerInvariant();
            string mp4Flags = IsMp4Like(req.OutputPath) ? " -movflags +faststart" : "";
            string rotPrefix = !reencode ? DisplayRotationPrefix(req.RotateDegrees) : "";

            if (!reencode)
            {
                plan.IsLosslessCopy = true;
                plan.CodecUsed = "copy";
                bool customAudio = req.HasCustomAudio;
                if (segs.Count == 1)
                {
                    var seg = segs[0];
                    string ss = !isSingleFull ? "-ss " + Fmt(seg.Start) + " " : "";
                    string t = !isSingleFull && seg.Duration > 0 ? "-t " + Fmt(seg.Duration) + " " : "";
                    if (!customAudio)
                    {
                        string map = outExt == ".mkv" ? (req.MuteAudio ? "-map 0 -map -0:a -an " : "-map 0 ") : Video(req) + Audio(req) + Subs(req);
                        plan.Steps.Add(new ExportStep
                        {
                            Description = isSingleFull ? "Writing lossless copy" : "Trimming clip",
                            DurationSec = Math.Max(1, seg.Duration > 0 ? seg.Duration : req.SourceDuration),
                            Args = "-nostdin -hide_banner -loglevel warning -stats -y " + rotPrefix + ss + "-i " + Q(req.SourcePath) + " " +
                                t + map + "-c copy -avoid_negative_ts make_zero" + mp4Flags + " " + Q(req.OutputPath),
                        });
                    }
                    else
                    {
                        var graph = EditAudio.BuildFilterGraph(req.Audio, segs, req.HasAudio, 1, false, 0);
                        if (graph.AllMuted || !graph.HasAudioOutput)
                        {
                            string map = outExt == ".mkv" ? "-map 0 -map -0:a -an " : Video(req) + "-an " + Subs(req);
                            plan.Steps.Add(new ExportStep
                            {
                                Description = isSingleFull ? "Writing lossless copy" : "Trimming clip",
                                DurationSec = Math.Max(1, seg.Duration > 0 ? seg.Duration : req.SourceDuration),
                                Args = "-nostdin -hide_banner -loglevel warning -stats -y " + rotPrefix + ss + "-i " + Q(req.SourcePath) + " " +
                                    t + map + "-c copy -avoid_negative_ts make_zero" + mp4Flags + " " + Q(req.OutputPath),
                            });
                        }
                        else
                        {
                            string srcIn = ss + t + "-i " + Q(req.SourcePath);
                            string extIns = string.Concat(graph.ExtraInputPaths.Select(p => " -i " + Q(p)));
                            plan.Steps.Add(new ExportStep
                            {
                                Description = isSingleFull ? "Writing video copy with custom audio" : "Trimming clip with custom audio",
                                DurationSec = Math.Max(1, seg.Duration > 0 ? seg.Duration : req.SourceDuration),
                                Args = "-nostdin -hide_banner -loglevel warning -stats -y " + rotPrefix + srcIn + extIns +
                                    " -filter_complex " + Q(graph.FilterComplex) + " " + Video(req) + "-map " + Q(graph.OutputLabel) + " " + Subs(req) +
                                    "-c:v copy -c:a aac -b:a 192k -avoid_negative_ts make_zero" + mp4Flags + " " + Q(req.OutputPath),
                            });
                        }
                    }
                }
                else
                {
                    // Multi-segment lossless copy: cut each kept segment into %TEMP%, then concat cleanly
                    string srcExt = Path.GetExtension(req.SourcePath ?? "");
                    if (string.IsNullOrEmpty(srcExt)) srcExt = outExt.Length > 0 ? outExt : ".mp4";
                    var partFiles = new List<string>();
                    double totalDur = Math.Max(1, segs.Sum(x => x.Duration));
                    string partAudio = customAudio ? "-an " : Audio(req);
                    for (int i = 0; i < segs.Count; i++)
                    {
                        var seg = segs[i];
                        string part = Path.Combine(tempDir, "seg_" + i.ToString("000", CultureInfo.InvariantCulture) + srcExt);
                        partFiles.Add(part);
                        plan.TempPaths.Add(part);
                        plan.Steps.Add(new ExportStep
                        {
                            Description = "Cutting part " + (i + 1) + " of " + segs.Count,
                            DurationSec = Math.Max(0.5, seg.Duration),
                            Weight = Math.Max(0.1, seg.Duration / totalDur) * 0.7,
                            Args = "-nostdin -hide_banner -loglevel warning -stats -y " + rotPrefix + "-ss " + Fmt(seg.Start) + " -i " + Q(req.SourcePath) +
                                " -t " + Fmt(seg.Duration) + " " + Video(req) + partAudio + Subs(req) + "-c copy -avoid_negative_ts make_zero " + Q(part),
                        });
                    }
                    string concatList = Path.Combine(tempDir, "concat.txt");
                    plan.TempPaths.Add(concatList);
                    if (!customAudio)
                    {
                        plan.Steps.Add(new ExportStep
                        {
                            Description = "Merging " + segs.Count + " parts",
                            DurationSec = totalDur,
                            Weight = 0.3,
                            Args = "-nostdin -hide_banner -loglevel warning -stats -y -f concat -safe 0 -i " + Q(concatList) +
                                " -c copy " + (req.MuteAudio ? "-an " : "") + (req.ForClip ? "-sn " : "") + "-avoid_negative_ts make_zero" + mp4Flags + " " + Q(req.OutputPath),
                        });
                    }
                    else
                    {
                        var graph = EditAudio.BuildFilterGraph(req.Audio, segs, req.HasAudio, 1 + segs.Count, true, 1);
                        if (graph.AllMuted || !graph.HasAudioOutput)
                        {
                            plan.Steps.Add(new ExportStep
                            {
                                Description = "Merging " + segs.Count + " parts",
                                DurationSec = totalDur,
                                Weight = 0.3,
                                Args = "-nostdin -hide_banner -loglevel warning -stats -y -f concat -safe 0 -i " + Q(concatList) +
                                    " -c copy -an " + (req.ForClip ? "-sn " : "") + "-avoid_negative_ts make_zero" + mp4Flags + " " + Q(req.OutputPath),
                            });
                        }
                        else
                        {
                            string segIns = string.Concat(segs.Select(seg => " -ss " + Fmt(seg.Start) + " -t " + Fmt(seg.Duration) + " -i " + Q(req.SourcePath)));
                            string extIns = string.Concat(graph.ExtraInputPaths.Select(p => " -i " + Q(p)));
                            plan.Steps.Add(new ExportStep
                            {
                                Description = "Merging " + segs.Count + " parts with custom audio",
                                DurationSec = totalDur,
                                Weight = 0.3,
                                Args = "-nostdin -hide_banner -loglevel warning -stats -y -f concat -safe 0 -i " + Q(concatList) + segIns + extIns +
                                    " -filter_complex " + Q(graph.FilterComplex) + " -map 0:v:0 -map " + Q(graph.OutputLabel) + " " + (req.ForClip ? "-sn " : "-map 0:s? ") +
                                    "-c:v copy -c:a aac -b:a 192k -avoid_negative_ts make_zero" + mp4Flags + " " + Q(req.OutputPath),
                            });
                        }
                    }
                }
                return plan;
            }

            plan.CodecUsed = string.IsNullOrEmpty(codec) ? "libx264" : codec;
            double outDur = Math.Max(0.5, segs.Sum(x => x.Duration));
            string vf = VideoFilter(req.Crop, req.RotateDegrees, req.ResolutionCap, req.SourceWidth, req.SourceHeight);
            string inputArgs, pass1InputArgs, mapArgs, filterArgs = "", pass1FilterArgs = "";
            bool customReencAudio = req.HasCustomAudio;

            if (segs.Count == 1)
            {
                var seg = segs[0];
                string ss = !isSingleFull ? "-ss " + Fmt(seg.Start) + " " : "";
                string t = !isSingleFull && seg.Duration > 0 ? "-t " + Fmt(seg.Duration) + " " : "";
                if (!customReencAudio)
                {
                    inputArgs = pass1InputArgs = ss + "-i " + Q(req.SourcePath) + " " + t;
                    if (!string.IsNullOrEmpty(vf)) filterArgs = pass1FilterArgs = "-vf " + Q(vf) + " ";
                    mapArgs = "-map 0:v:0 " + (req.KeepsAudio ? "-map 0:a:0? " : "-an ");
                }
                else
                {
                    string baseIn = ss + t + "-i " + Q(req.SourcePath);
                    pass1InputArgs = baseIn + " ";
                    pass1FilterArgs = !string.IsNullOrEmpty(vf) ? "-vf " + Q(vf) + " " : "";
                    var graph = EditAudio.BuildFilterGraph(req.Audio, segs, req.HasAudio, 1, false, 0);
                    if (graph.AllMuted || !graph.HasAudioOutput)
                    {
                        inputArgs = pass1InputArgs;
                        filterArgs = pass1FilterArgs;
                        mapArgs = "-map 0:v:0 -an ";
                    }
                    else
                    {
                        string extIns = string.Concat(graph.ExtraInputPaths.Select(p => " -i " + Q(p)));
                        inputArgs = baseIn + extIns + " ";
                        if (!string.IsNullOrEmpty(vf))
                        {
                            filterArgs = "-filter_complex " + Q("[0:v:0]" + vf + "[vout];" + graph.FilterComplex) + " ";
                            mapArgs = "-map \"[vout]\" -map " + Q(graph.OutputLabel) + " ";
                        }
                        else
                        {
                            filterArgs = "-filter_complex " + Q(graph.FilterComplex) + " ";
                            mapArgs = "-map 0:v:0 -map " + Q(graph.OutputLabel) + " ";
                        }
                    }
                }
            }
            else
            {
                var ins = new List<string>();
                var fc = new List<string>();
                for (int i = 0; i < segs.Count; i++)
                {
                    var seg = segs[i];
                    ins.Add("-ss " + Fmt(seg.Start) + " -t " + Fmt(seg.Duration) + " -i " + Q(req.SourcePath));
                    string vLabel = "[v" + i + "]";
                    fc.Add(string.IsNullOrEmpty(vf) ? "[" + i + ":v]null" + vLabel : "[" + i + ":v]" + vf + vLabel);
                    if (!customReencAudio && req.KeepsAudio) fc.Add("[" + i + ":a]anull[a" + i + "]");
                }
                pass1InputArgs = string.Join(" ", ins) + " ";
                pass1FilterArgs = BuildVideoOnlyConcatFilter(segs.Count, vf);

                if (!customReencAudio)
                {
                    string concatIn = string.Concat(Enumerable.Range(0, segs.Count).Select(i => req.KeepsAudio ? "[v" + i + "][a" + i + "]" : "[v" + i + "]"));
                    fc.Add(concatIn + "concat=n=" + segs.Count + ":v=1:a=" + (req.KeepsAudio ? "1" : "0") + (req.KeepsAudio ? "[vout][aout]" : "[vout]"));
                    inputArgs = pass1InputArgs;
                    filterArgs = "-filter_complex " + Q(string.Join(";", fc)) + " ";
                    mapArgs = "-map \"[vout]\" " + (req.KeepsAudio ? "-map \"[aout]\" " : "-an ");
                }
                else
                {
                    string vConcatIn = string.Concat(Enumerable.Range(0, segs.Count).Select(i => "[v" + i + "]"));
                    fc.Add(vConcatIn + "concat=n=" + segs.Count + ":v=1:a=0[vout]");
                    var graph = EditAudio.BuildFilterGraph(req.Audio, segs, req.HasAudio, segs.Count, true, 0);
                    if (graph.AllMuted || !graph.HasAudioOutput)
                    {
                        inputArgs = pass1InputArgs;
                        filterArgs = "-filter_complex " + Q(string.Join(";", fc)) + " ";
                        mapArgs = "-map \"[vout]\" -an ";
                    }
                    else
                    {
                        string extIns = string.Concat(graph.ExtraInputPaths.Select(p => " -i " + Q(p)));
                        inputArgs = string.Join(" ", ins) + extIns + " ";
                        filterArgs = "-filter_complex " + Q(string.Join(";", fc) + ";" + graph.FilterComplex) + " ";
                        mapArgs = "-map \"[vout]\" -map " + Q(graph.OutputLabel) + " ";
                    }
                }
            }

            // clear input display matrix rotation if we baked pixel changes / re-encoded with transpose
            string metaClear = req.RotateDegrees != 0 ? "-metadata:s:v:0 rotate=0 " : "";
            int audioKbps = 192;
            string videoArgs;
            bool runTwoPass = false;
            if (req.Mode == ExportMode.TargetSize)
            {
                var br = req.Budget ?? BitrateMath.Calculate(outDur, req.TargetMb, req.KeepsAudio);
                audioKbps = br.AudioKbps;
                int vKbps = Math.Max(BitrateMath.MinVideoKbps, br.VideoKbps);
                int maxKbps = (int)Math.Ceiling(vKbps * 1.15);
                int bufKbps = vKbps * 2;
                runTwoPass = req.TwoPass && plan.CodecUsed == "libx264";
                videoArgs = CodecArgs(plan.CodecUsed, vKbps, maxKbps, bufKbps, null);
            }
            else
            {
                int q = req.Mode == ExportMode.Quality ? Math.Max(14, Math.Min(36, req.Crf)) : 19;
                videoArgs = CodecArgs(plan.CodecUsed, 0, 0, 0, q);
            }

            string audioArgs = !req.KeepsAudio ? "" : "-c:a aac -b:a " + audioKbps + "k ";
            string pixFmt = "-pix_fmt yuv420p ";

            if (runTwoPass)
            {
                string passLog = Path.Combine(tempDir, "blend-pass");
                plan.TempPaths.Add(passLog + "-0.log");
                plan.TempPaths.Add(passLog + "-0.log.mbtree");
                // Pass 1 omits audio for speed and writes to NUL
                string pass1Map = segs.Count > 1 ? "-map \"[vout]\" -an " : "-map 0:v:0 -an ";
                plan.Steps.Add(new ExportStep
                {
                    Description = "Pass 1 of 2 (analyzing)",
                    DurationSec = outDur,
                    Weight = 0.42,
                    IsPass1 = true,
                    Args = "-nostdin -hide_banner -loglevel warning -stats -y " + pass1InputArgs + pass1FilterArgs + pass1Map +
                        videoArgs + " -pix_fmt yuv420p -pass 1 -passlogfile " + Q(passLog) + " -f null NUL",
                });
                plan.Steps.Add(new ExportStep
                {
                    Description = "Pass 2 of 2 (encoding)",
                    DurationSec = outDur,
                    Weight = 0.58,
                    Args = "-nostdin -hide_banner -loglevel warning -stats -y " + inputArgs + filterArgs + mapArgs +
                        videoArgs + " " + pixFmt + audioArgs + metaClear + "-pass 2 -passlogfile " + Q(passLog) + mp4Flags + " " + Q(req.OutputPath),
                });
            }
            else
            {
                plan.Steps.Add(new ExportStep
                {
                    Description = req.Mode == ExportMode.TargetSize ? "Shrinking video" : "Encoding video",
                    DurationSec = outDur,
                    Weight = 1,
                    Args = "-nostdin -hide_banner -loglevel warning -stats -y " + inputArgs + filterArgs + mapArgs +
                        videoArgs + " " + pixFmt + audioArgs + metaClear + mp4Flags.TrimStart() + (mp4Flags.Length > 0 ? " " : "") + Q(req.OutputPath),
                });
            }
            return plan;
        }

        static string BuildVideoOnlyConcatFilter(int segCount, string vf)
        {
            var fc = new List<string>();
            for (int i = 0; i < segCount; i++)
                fc.Add(string.IsNullOrEmpty(vf) ? "[" + i + ":v]null[v" + i + "]" : "[" + i + ":v]" + vf + "[v" + i + "]");
            string concatIn = string.Concat(Enumerable.Range(0, segCount).Select(i => "[v" + i + "]"));
            fc.Add(concatIn + "concat=n=" + segCount + ":v=1:a=0[vout]");
            return "-filter_complex " + Q(string.Join(";", fc)) + " ";
        }

        static string CodecArgs(string codec, int vKbps, int maxKbps, int bufKbps, int? crf)
        {
            if (crf.HasValue)
            {
                switch (codec)
                {
                    case "h264_nvenc": return "-c:v h264_nvenc -preset p5 -rc vbr -cq " + crf.Value + " -multipass fullres";
                    case "h264_qsv": return "-c:v h264_qsv -preset medium -global_quality " + crf.Value;
                    case "h264_amf": return "-c:v h264_amf -quality quality -rc cqp -qp_i " + crf.Value + " -qp_p " + crf.Value;
                    default: return "-c:v libx264 -preset medium -crf " + crf.Value;
                }
            }
            switch (codec)
            {
                case "h264_nvenc": return "-c:v h264_nvenc -preset p5 -rc vbr -b:v " + vKbps + "k -maxrate " + maxKbps + "k -bufsize " + bufKbps + "k -multipass fullres";
                case "h264_qsv": return "-c:v h264_qsv -preset medium -b:v " + vKbps + "k -maxrate " + maxKbps + "k -bufsize " + bufKbps + "k";
                case "h264_amf": return "-c:v h264_amf -quality quality -rc vbr_latency -b:v " + vKbps + "k -maxrate " + maxKbps + "k -bufsize " + bufKbps + "k";
                default: return "-c:v libx264 -preset medium -b:v " + vKbps + "k -maxrate " + maxKbps + "k -bufsize " + bufKbps + "k";
            }
        }
    }
}
