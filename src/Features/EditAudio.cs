using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Blend
{
    enum AudioLayerKind { Embedded, External }

    sealed class AudioEnvelopePoint
    {
        public double TimeSec;
        public double Gain = EditAudio.DefaultGain;

        public AudioEnvelopePoint Clone() => new AudioEnvelopePoint { TimeSec = TimeSec, Gain = Gain };
    }

    sealed class AudioLayer
    {
        public string Id;
        public AudioLayerKind Kind = AudioLayerKind.Embedded;
        public int EmbeddedStreamIndex;
        public string FilePath;
        public string DisplayName;
        public double StartOffsetSec;
        public double TrimStartSec;
        public double TrimEndSec;
        public double SourceDurationSec;
        public bool Muted;
        public bool Solo;
        public double Gain = EditAudio.DefaultGain;
        public readonly List<AudioEnvelopePoint> Envelope = new List<AudioEnvelopePoint>();

        public bool HasEnvelopeEdits => Envelope.Any(p => Math.Abs(p.Gain - EditAudio.DefaultGain) > 1e-4);

        public double EvaluateGain(double timeSec)
        {
            if (Envelope.Count == 0) return EditAudio.DefaultGain;
            if (Envelope.Count == 1) return EditAudio.ClampGain(Envelope[0].Gain);
            double t = double.IsNaN(timeSec) || double.IsInfinity(timeSec) ? 0 : timeSec;
            if (t <= Envelope[0].TimeSec) return EditAudio.ClampGain(Envelope[0].Gain);
            var last = Envelope[Envelope.Count - 1];
            if (t >= last.TimeSec) return EditAudio.ClampGain(last.Gain);

            for (int i = 0; i < Envelope.Count - 1; i++)
            {
                var a = Envelope[i];
                var b = Envelope[i + 1];
                if (t >= a.TimeSec && t <= b.TimeSec)
                {
                    double span = b.TimeSec - a.TimeSec;
                    if (span <= 1e-6) return EditAudio.ClampGain(b.Gain);
                    double frac = (t - a.TimeSec) / span;
                    return EditAudio.ClampGain(a.Gain + (b.Gain - a.Gain) * frac);
                }
            }
            return EditAudio.ClampGain(last.Gain);
        }

        public double EvaluateEffectiveGain(double timeSec, double sectionMultiplier = 1.0) =>
            EditAudio.ClampGain(EditAudio.ClampGain(Gain) * EvaluateGain(timeSec) * EditAudio.ClampGain(sectionMultiplier));

        public bool AddOrUpdatePoint(double timeSec, double gain, double mergeToleranceSec = 0.05)
        {
            double t = Math.Max(0, double.IsNaN(timeSec) || double.IsInfinity(timeSec) ? 0 : timeSec);
            double g = EditAudio.ClampGain(gain);
            double tol = Math.Max(0, mergeToleranceSec);
            int existing = -1;
            double bestDist = double.PositiveInfinity;
            for (int i = 0; i < Envelope.Count; i++)
            {
                double d = Math.Abs(Envelope[i].TimeSec - t);
                if (d <= tol && d < bestDist)
                {
                    bestDist = d;
                    existing = i;
                }
            }
            if (existing >= 0)
            {
                Envelope[existing].TimeSec = t;
                Envelope[existing].Gain = g;
            }
            else
            {
                Envelope.Add(new AudioEnvelopePoint { TimeSec = t, Gain = g });
            }
            Envelope.Sort((a, b) => a.TimeSec.CompareTo(b.TimeSec));
            return true;
        }

        public bool RemovePoint(int index)
        {
            if (index < 0 || index >= Envelope.Count) return false;
            Envelope.RemoveAt(index);
            return true;
        }

        public bool RemovePointNear(double timeSec, double toleranceSec = 0.05)
        {
            int best = -1;
            double bestDist = double.PositiveInfinity;
            for (int i = 0; i < Envelope.Count; i++)
            {
                double d = Math.Abs(Envelope[i].TimeSec - timeSec);
                if (d <= toleranceSec && d < bestDist) { bestDist = d; best = i; }
            }
            return best >= 0 && RemovePoint(best);
        }

        public bool ResetEnvelope()
        {
            if (Envelope.Count == 0) return false;
            Envelope.Clear();
            return true;
        }

        public AudioLayer Clone()
        {
            var copy = new AudioLayer
            {
                Id = Id,
                Kind = Kind,
                EmbeddedStreamIndex = EmbeddedStreamIndex,
                FilePath = FilePath,
                DisplayName = DisplayName,
                StartOffsetSec = StartOffsetSec,
                TrimStartSec = TrimStartSec,
                TrimEndSec = TrimEndSec,
                SourceDurationSec = SourceDurationSec,
                Muted = Muted,
                Solo = Solo,
                Gain = Gain,
            };
            foreach (var p in Envelope) copy.Envelope.Add(p.Clone());
            return copy;
        }

        public bool ContentEquals(AudioLayer other)
        {
            if (other == null) return false;
            if (Id != other.Id || Kind != other.Kind || EmbeddedStreamIndex != other.EmbeddedStreamIndex) return false;
            if (!string.Equals(FilePath, other.FilePath, StringComparison.OrdinalIgnoreCase)) return false;
            if (DisplayName != other.DisplayName || Muted != other.Muted || Solo != other.Solo) return false;
            if (Math.Abs(StartOffsetSec - other.StartOffsetSec) > 1e-5) return false;
            if (Math.Abs(TrimStartSec - other.TrimStartSec) > 1e-5) return false;
            if (Math.Abs(TrimEndSec - other.TrimEndSec) > 1e-5) return false;
            if (Math.Abs(SourceDurationSec - other.SourceDurationSec) > 1e-5) return false;
            if (Math.Abs(Gain - other.Gain) > 1e-5) return false;
            if (Envelope.Count != other.Envelope.Count) return false;
            for (int i = 0; i < Envelope.Count; i++)
            {
                if (Math.Abs(Envelope[i].TimeSec - other.Envelope[i].TimeSec) > 1e-5) return false;
                if (Math.Abs(Envelope[i].Gain - other.Envelope[i].Gain) > 1e-5) return false;
            }
            return true;
        }
    }

    sealed class AudioFilterGraphResult
    {
        public bool HasAudioOutput;
        public bool AllMuted;
        public readonly List<string> ExtraInputPaths = new List<string>();
        public readonly List<string> FilterChains = new List<string>();
        public string OutputLabel;

        public string FilterComplex => string.Join(";", FilterChains);
    }

    // Multi-layer editor audio model (embedded tracks + external audio files, volume envelopes,
    // per-section gain/mute multipliers, Mute/Solo resolution, and pure FFmpeg filter_complex builder).
    sealed class EditAudio
    {
        public const double MinGain = 0.0;
        public const double MaxGain = 2.0;
        public const double DefaultGain = 1.0;

        public static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".opus" };

        public readonly List<AudioLayer> Layers = new List<AudioLayer>();
        public readonly Dictionary<int, double> SectionGains = new Dictionary<int, double>();
        int initialEmbeddedCount;

        public static bool IsSupportedAudioFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string ext = Path.GetExtension(path);
            if (string.IsNullOrEmpty(ext)) return false;
            foreach (var s in SupportedExtensions)
                if (string.Equals(ext, s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static double ClampGain(double gain)
        {
            if (double.IsNaN(gain) || double.IsInfinity(gain)) return DefaultGain;
            return Math.Max(MinGain, Math.Min(MaxGain, gain));
        }

        public bool HasExternalLayers => Layers.Any(l => l.Kind == AudioLayerKind.External);

        public bool HasCustomAudioEdits
        {
            get
            {
                if (SectionGains.Values.Any(g => Math.Abs(g - DefaultGain) > 1e-4)) return true;
                if (initialEmbeddedCount > 0 && Layers.Count != initialEmbeddedCount) return true;
                foreach (var l in Layers)
                {
                    if (l.Kind == AudioLayerKind.External) return true;
                    if (l.Muted || l.Solo) return true;
                    if (Math.Abs(l.Gain - DefaultGain) > 1e-4) return true;
                    if (l.HasEnvelopeEdits) return true;
                }
                return false;
            }
        }

        public void ResetDefault(bool hasAudio = true)
        {
            Layers.Clear();
            SectionGains.Clear();
            initialEmbeddedCount = 0;
            if (hasAudio)
            {
                Layers.Add(new AudioLayer
                {
                    Id = "emb:0",
                    Kind = AudioLayerKind.Embedded,
                    EmbeddedStreamIndex = 0,
                    DisplayName = "Audio 1",
                    Gain = DefaultGain,
                });
                initialEmbeddedCount = 1;
            }
        }

        public void ResetFromStreams(IReadOnlyList<AudioStreamInfo> streams)
        {
            Layers.Clear();
            SectionGains.Clear();
            initialEmbeddedCount = 0;
            if (streams == null || streams.Count == 0) return;
            for (int i = 0; i < streams.Count; i++)
            {
                var s = streams[i];
                int idx = s != null ? s.AudioIndex : i;
                string label = !string.IsNullOrWhiteSpace(s?.Label) ? s.Label : MediaProbe.AudioStreamLabel(idx, s?.Title, s?.Language, s?.Channels ?? 0);
                Layers.Add(new AudioLayer
                {
                    Id = "emb:" + idx,
                    Kind = AudioLayerKind.Embedded,
                    EmbeddedStreamIndex = idx,
                    DisplayName = label,
                    Gain = DefaultGain,
                });
            }
            initialEmbeddedCount = Layers.Count;
        }

        public AudioLayer FindLayer(string layerId)
        {
            if (string.IsNullOrEmpty(layerId)) return null;
            for (int i = 0; i < Layers.Count; i++)
                if (string.Equals(Layers[i].Id, layerId, StringComparison.Ordinal)) return Layers[i];
            return null;
        }

        public List<AudioLayer> ActiveLayers()
        {
            bool anySolo = Layers.Any(l => l.Solo);
            var active = new List<AudioLayer>();
            foreach (var l in Layers)
            {
                if (l.Muted) continue;
                if (anySolo && !l.Solo) continue;
                active.Add(l);
            }
            return active;
        }

        public bool IsAllMuted(IReadOnlyList<EditSegment> keptSegments = null)
        {
            var active = ActiveLayers();
            if (active.Count == 0) return true;
            if (active.All(l => ClampGain(l.Gain) <= 1e-4)) return true;
            if (keptSegments != null && keptSegments.Count > 0 && keptSegments.All(s => s != null && GetSectionGain(s.Id) <= 1e-4))
                return true;
            return false;
        }

        public AudioLayer AddExternalLayer(
            string filePath,
            double startOffsetSec = 0,
            double trimStartSec = 0,
            double trimEndSec = 0,
            double sourceDurationSec = 0,
            string displayName = null)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return null;
            string name = !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : Path.GetFileName(filePath);
            var layer = new AudioLayer
            {
                Id = "ext:" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = AudioLayerKind.External,
                FilePath = filePath,
                DisplayName = string.IsNullOrWhiteSpace(name) ? "External Audio" : name,
                StartOffsetSec = Math.Max(0, double.IsNaN(startOffsetSec) ? 0 : startOffsetSec),
                TrimStartSec = Math.Max(0, double.IsNaN(trimStartSec) ? 0 : trimStartSec),
                TrimEndSec = Math.Max(0, double.IsNaN(trimEndSec) ? 0 : trimEndSec),
                SourceDurationSec = Math.Max(0, double.IsNaN(sourceDurationSec) ? 0 : sourceDurationSec),
                Gain = DefaultGain,
            };
            Layers.Add(layer);
            return layer;
        }

        public bool RemoveLayer(string layerId)
        {
            int idx = Layers.FindIndex(l => string.Equals(l.Id, layerId, StringComparison.Ordinal));
            if (idx < 0) return false;
            Layers.RemoveAt(idx);
            return true;
        }

        public bool SetMuted(string layerId, bool muted)
        {
            var l = FindLayer(layerId);
            if (l == null || l.Muted == muted) return false;
            l.Muted = muted;
            return true;
        }

        public bool SetSolo(string layerId, bool solo)
        {
            var l = FindLayer(layerId);
            if (l == null || l.Solo == solo) return false;
            l.Solo = solo;
            return true;
        }

        public bool SetGain(string layerId, double gain)
        {
            var l = FindLayer(layerId);
            if (l == null) return false;
            double g = ClampGain(gain);
            if (Math.Abs(l.Gain - g) < 1e-5) return false;
            l.Gain = g;
            return true;
        }

        public bool SetOffset(string layerId, double startOffsetSec)
        {
            var l = FindLayer(layerId);
            if (l == null || l.Kind != AudioLayerKind.External) return false;
            double off = Math.Max(0, double.IsNaN(startOffsetSec) || double.IsInfinity(startOffsetSec) ? 0 : startOffsetSec);
            if (Math.Abs(l.StartOffsetSec - off) < 1e-5) return false;
            l.StartOffsetSec = off;
            return true;
        }

        public bool SetTrim(string layerId, double trimStartSec, double trimEndSec)
        {
            var l = FindLayer(layerId);
            if (l == null || l.Kind != AudioLayerKind.External) return false;
            double ts = Math.Max(0, double.IsNaN(trimStartSec) || double.IsInfinity(trimStartSec) ? 0 : trimStartSec);
            double te = Math.Max(0, double.IsNaN(trimEndSec) || double.IsInfinity(trimEndSec) ? 0 : trimEndSec);
            if (te > 0 && te <= ts) te = 0;
            if (Math.Abs(l.TrimStartSec - ts) < 1e-5 && Math.Abs(l.TrimEndSec - te) < 1e-5) return false;
            l.TrimStartSec = ts;
            l.TrimEndSec = te;
            return true;
        }

        public bool AddOrUpdateEnvelopePoint(string layerId, double timeSec, double gain, double mergeToleranceSec = 0.05)
        {
            var l = FindLayer(layerId);
            return l != null && l.AddOrUpdatePoint(timeSec, gain, mergeToleranceSec);
        }

        public bool RemoveEnvelopePoint(string layerId, int pointIndex)
        {
            var l = FindLayer(layerId);
            return l != null && l.RemovePoint(pointIndex);
        }

        public bool ResetEnvelope(string layerId)
        {
            var l = FindLayer(layerId);
            return l != null && l.ResetEnvelope();
        }

        public bool ResetAllEdits()
        {
            if (!HasCustomAudioEdits) return false;
            Layers.RemoveAll(l => l.Kind == AudioLayerKind.External);
            foreach (var l in Layers)
            {
                l.Muted = false;
                l.Solo = false;
                l.Gain = DefaultGain;
                l.Envelope.Clear();
            }
            SectionGains.Clear();
            return true;
        }

        public double GetSectionGain(int sectionId) =>
            SectionGains.TryGetValue(sectionId, out double g) ? ClampGain(g) : DefaultGain;

        public bool SetSectionGain(int sectionId, double gain)
        {
            double g = ClampGain(gain);
            double prev = GetSectionGain(sectionId);
            if (Math.Abs(prev - g) < 1e-5) return false;
            if (Math.Abs(g - DefaultGain) < 1e-4) SectionGains.Remove(sectionId);
            else SectionGains[sectionId] = g;
            return true;
        }

        public bool IsSectionMuted(int sectionId) => GetSectionGain(sectionId) <= 1e-4;

        public bool ToggleSectionMute(int sectionId) =>
            SetSectionGain(sectionId, IsSectionMuted(sectionId) ? DefaultGain : MinGain);

        public void CopySectionGain(int fromSectionId, int toSectionId)
        {
            if (SectionGains.TryGetValue(fromSectionId, out double g))
                SectionGains[toSectionId] = g;
        }

        public string SummaryText(IReadOnlyList<EditSegment> keptSegments = null)
        {
            if (!HasCustomAudioEdits) return null;
            if (IsAllMuted(keptSegments)) return "All audio layers muted";
            int count = ActiveLayers().Count;
            return "Includes custom audio levels (" + count + (count == 1 ? " layer)" : " layers)");
        }

        public EditAudio Clone()
        {
            var copy = new EditAudio { initialEmbeddedCount = initialEmbeddedCount };
            foreach (var l in Layers) copy.Layers.Add(l.Clone());
            foreach (var kv in SectionGains) copy.SectionGains[kv.Key] = kv.Value;
            return copy;
        }

        public void RestoreFrom(EditAudio snapshot)
        {
            Layers.Clear();
            SectionGains.Clear();
            if (snapshot == null)
            {
                initialEmbeddedCount = 0;
                return;
            }
            initialEmbeddedCount = snapshot.initialEmbeddedCount;
            foreach (var l in snapshot.Layers) Layers.Add(l.Clone());
            foreach (var kv in snapshot.SectionGains) SectionGains[kv.Key] = kv.Value;
        }

        public static bool ContentEquals(EditAudio a, EditAudio b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.initialEmbeddedCount != b.initialEmbeddedCount) return false;
            if (a.Layers.Count != b.Layers.Count) return false;
            for (int i = 0; i < a.Layers.Count; i++)
                if (!a.Layers[i].ContentEquals(b.Layers[i])) return false;
            if (a.SectionGains.Count != b.SectionGains.Count) return false;
            foreach (var kv in a.SectionGains)
            {
                if (!b.SectionGains.TryGetValue(kv.Key, out double g) || Math.Abs(kv.Value - g) > 1e-5) return false;
            }
            return true;
        }

        // ---------------------------------------------------------------- FFmpeg filter_complex builder

        static string Fmt(double v)
        {
            if (Math.Abs(v) < 1e-6) return "0";
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        // Builds a pure FFmpeg volume filter for a layer over [windowStartSec, windowStartSec + windowDurationSec].
        // Filter time t starts at 0 (representing windowStartSec in the layer's timeline).
        public static string BuildVolumeFilter(AudioLayer layer, double windowStartSec, double windowDurationSec, double sectionMultiplier = 1.0)
        {
            if (layer == null) return null;
            double dur = Math.Max(0, windowDurationSec);
            double mult = ClampGain(sectionMultiplier);
            double baseGain = ClampGain(layer.Gain);
            if (baseGain <= 1e-4 || mult <= 1e-4) return "volume=0";

            var knots = new List<(double t, double g)>();
            knots.Add((0, layer.EvaluateEffectiveGain(windowStartSec, mult)));
            foreach (var pt in layer.Envelope)
            {
                double rel = pt.TimeSec - windowStartSec;
                if (rel > 1e-4 && (dur <= 0 || rel < dur - 1e-4))
                    knots.Add((rel, ClampGain(baseGain * ClampGain(pt.Gain) * mult)));
            }
            if (dur > 1e-4)
                knots.Add((dur, layer.EvaluateEffectiveGain(windowStartSec + dur, mult)));

            return BuildVolumeFromKnots(knots);
        }

        static string BuildVolumeForExternal(AudioLayer layer, EditAudio audio, IReadOnlyList<EditSegment> keptSegments, double totalOutDur)
        {
            double baseGain = ClampGain(layer.Gain);
            if (baseGain <= 1e-4) return "volume=0";

            bool hasSectionGains = keptSegments != null && keptSegments.Count > 0 &&
                keptSegments.Any(s => s != null && Math.Abs(audio.GetSectionGain(s.Id) - DefaultGain) > 1e-4);
            if (!hasSectionGains)
                return BuildVolumeFilter(layer, 0, totalOutDur, 1.0);

            // Build per-section intervals in output timeline space [outStart, outEnd]
            var pieces = new List<(double t0, double t1, string expr)>();
            double cursor = 0;
            foreach (var seg in keptSegments)
            {
                if (seg == null || seg.Duration <= 1e-4) continue;
                double sStart = cursor;
                double sEnd = cursor + seg.Duration;
                double secMult = audio.GetSectionGain(seg.Id);
                var subTimes = new List<double> { sStart };
                foreach (var pt in layer.Envelope)
                {
                    if (pt.TimeSec > sStart + 1e-4 && pt.TimeSec < sEnd - 1e-4)
                        subTimes.Add(pt.TimeSec);
                }
                subTimes.Add(sEnd);
                for (int i = 0; i < subTimes.Count - 1; i++)
                {
                    double t0 = subTimes[i], t1 = subTimes[i + 1];
                    double g0 = layer.EvaluateEffectiveGain(t0, secMult);
                    double g1 = layer.EvaluateEffectiveGain(t1, secMult);
                    string ramp = Math.Abs(g1 - g0) < 1e-4
                        ? Fmt(g0)
                        : Fmt(g0) + "+(" + Fmt(g1 - g0) + ")*(t-" + Fmt(t0) + ")/" + Fmt(t1 - t0);
                    pieces.Add((t0, t1, ramp));
                }
                cursor = sEnd;
            }
            if (pieces.Count == 0) return null;
            string first = pieces[0].expr;
            if (pieces.All(p => p.expr == first) && double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out double flat))
                return Math.Abs(flat - 1.0) < 1e-4 ? null : "volume=" + Fmt(flat);

            string expr = pieces[pieces.Count - 1].expr;
            for (int i = pieces.Count - 1; i >= 0; i--)
            {
                var p = pieces[i];
                expr = "if(between(t," + Fmt(p.t0) + "," + Fmt(p.t1) + ")," + p.expr + "," + expr + ")";
            }
            return "volume='" + expr + "':eval=frame";
        }

        static string BuildVolumeFromKnots(List<(double t, double g)> knots)
        {
            if (knots == null || knots.Count == 0) return null;
            double gFirst = knots[0].g;
            if (knots.All(k => Math.Abs(k.g - gFirst) < 1e-4))
                return Math.Abs(gFirst - 1.0) < 1e-4 ? null : "volume=" + Fmt(gFirst);

            string expr = Fmt(knots[knots.Count - 1].g);
            for (int i = knots.Count - 2; i >= 0; i--)
            {
                double t0 = knots[i].t, g0 = knots[i].g;
                double t1 = knots[i + 1].t, g1 = knots[i + 1].g;
                double span = t1 - t0;
                if (span <= 1e-6) continue;
                string ramp = Math.Abs(g1 - g0) < 1e-4
                    ? Fmt(g0)
                    : Fmt(g0) + "+(" + Fmt(g1 - g0) + ")*(t-" + Fmt(t0) + ")/" + Fmt(span);
                expr = "if(between(t," + Fmt(t0) + "," + Fmt(t1) + ")," + ramp + "," + expr + ")";
            }
            return "volume='" + expr + "':eval=frame";
        }

        // Generates a complete FFmpeg audio filter_complex graph for the active embedded & external layers
        // across keptSegments. Caller provides baseInputCount (number of video/source inputs before external audio)
        // and sourceInputOffset (first input index containing the source video's audio streams).
        public static AudioFilterGraphResult BuildFilterGraph(
            EditAudio audio,
            IReadOnlyList<EditSegment> keptSegments,
            bool sourceHasAudio,
            int baseInputCount,
            bool multiSegmentSource = false,
            int sourceInputOffset = 0)
        {
            var res = new AudioFilterGraphResult();
            if (audio == null || keptSegments == null || keptSegments.Count == 0)
            {
                res.AllMuted = true;
                return res;
            }

            var active = audio.ActiveLayers();
            var usable = new List<AudioLayer>();
            foreach (var l in active)
            {
                if (ClampGain(l.Gain) <= 1e-4) continue;
                if (l.Kind == AudioLayerKind.Embedded && !sourceHasAudio) continue;
                if (l.Kind == AudioLayerKind.External && string.IsNullOrWhiteSpace(l.FilePath)) continue;
                usable.Add(l);
            }

            if (usable.Count == 0 || keptSegments.All(s => s == null || audio.GetSectionGain(s.Id) <= 1e-4))
            {
                res.AllMuted = true;
                return res;
            }

            double totalOutDur = keptSegments.Sum(s => s != null ? s.Duration : 0);
            var layerLabels = new List<string>();
            bool anyBoosted = false;
            int nextExtInput = baseInputCount;

            for (int li = 0; li < usable.Count; li++)
            {
                var layer = usable[li];
                string outLabel = "[al" + li + "]";
                if (layer.Gain > 1.0001 || layer.Envelope.Any(p => p.Gain > 1.0001)) anyBoosted = true;

                if (layer.Kind == AudioLayerKind.Embedded)
                {
                    int streamIdx = Math.Max(0, layer.EmbeddedStreamIndex);
                    if (!multiSegmentSource || keptSegments.Count == 1)
                    {
                        var seg = keptSegments[0];
                        double secMult = audio.GetSectionGain(seg.Id);
                        if (secMult > 1.0001) anyBoosted = true;
                        string vol = BuildVolumeFilter(layer, seg.Start, seg.Duration, secMult);
                        string filter = string.IsNullOrEmpty(vol) ? "anull" : vol;
                        res.FilterChains.Add("[" + sourceInputOffset + ":a:" + streamIdx + "]" + filter + outLabel);
                    }
                    else
                    {
                        var segLabels = new List<string>();
                        for (int si = 0; si < keptSegments.Count; si++)
                        {
                            var seg = keptSegments[si];
                            double secMult = audio.GetSectionGain(seg.Id);
                            if (secMult > 1.0001) anyBoosted = true;
                            string segLabel = "[el" + li + "_s" + si + "]";
                            string vol = BuildVolumeFilter(layer, seg.Start, seg.Duration, secMult);
                            string filter = string.IsNullOrEmpty(vol) ? "anull" : vol;
                            res.FilterChains.Add("[" + (sourceInputOffset + si) + ":a:" + streamIdx + "]" + filter + segLabel);
                            segLabels.Add(segLabel);
                        }
                        res.FilterChains.Add(string.Concat(segLabels) + "concat=n=" + keptSegments.Count + ":v=0:a=1" + outLabel);
                    }
                    layerLabels.Add(outLabel);
                }
                else
                {
                    int inIdx = nextExtInput++;
                    res.ExtraInputPaths.Add(layer.FilePath);
                    var ops = new List<string>();
                    if (layer.TrimStartSec > 0.001 || layer.TrimEndSec > 0.001)
                    {
                        string trim = "atrim=start=" + Fmt(Math.Max(0, layer.TrimStartSec));
                        if (layer.TrimEndSec > layer.TrimStartSec + 0.001)
                            trim += ":end=" + Fmt(layer.TrimEndSec);
                        ops.Add(trim);
                    }
                    ops.Add("asetpts=PTS-STARTPTS");
                    if (layer.StartOffsetSec > 0.001)
                    {
                        long delayMs = (long)Math.Round(layer.StartOffsetSec * 1000.0);
                        if (delayMs > 0) ops.Add("adelay=" + delayMs + ":all=1");
                    }
                    string vol = BuildVolumeForExternal(layer, audio, keptSegments, totalOutDur);
                    if (!string.IsNullOrEmpty(vol)) ops.Add(vol);
                    if (totalOutDur > 0.001) ops.Add("atrim=end=" + Fmt(totalOutDur));
                    res.FilterChains.Add("[" + inIdx + ":a:0]" + string.Join(",", ops) + outLabel);
                    layerLabels.Add(outLabel);
                }
            }

            if (layerLabels.Count == 1)
            {
                if (anyBoosted)
                {
                    res.FilterChains.Add(layerLabels[0] + "alimiter=limit=0.98[aout]");
                    res.OutputLabel = "[aout]";
                }
                else
                {
                    res.OutputLabel = layerLabels[0];
                }
            }
            else
            {
                res.FilterChains.Add(string.Concat(layerLabels) + "amix=inputs=" + layerLabels.Count + ":duration=longest:normalize=0,alimiter=limit=0.98[aout]");
                res.OutputLabel = "[aout]";
            }
            res.HasAudioOutput = true;
            return res;
        }
    }
}
