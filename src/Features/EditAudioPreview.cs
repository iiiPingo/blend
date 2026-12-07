using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Blend
{
    enum TimelineHitKind
    {
        None,
        TrimIn,
        TrimOut,
        EnvelopePoint,
        EnvelopeLine,
        Scrub,
    }

    struct TimelineHitResult
    {
        public TimelineHitKind Kind;
        public int PointIndex;
    }

    // Pure geometry and hit-testing helpers for the interactive area-volume envelope curve.
    static class AudioEnvelopeMath
    {
        public const double SnapToleranceGain = 0.05;

        public static float GainToY(double gain, RectangleF track, float padPx)
        {
            double g = EditAudio.ClampGain(gain);
            float top = track.Y + padPx;
            float bot = track.Bottom - padPx;
            if (bot <= top) return track.Y + track.Height * 0.5f;
            float frac = (float)((g - EditAudio.MinGain) / (EditAudio.MaxGain - EditAudio.MinGain));
            return bot - frac * (bot - top);
        }

        public static double YToGain(float y, RectangleF track, float padPx, bool softSnap = true)
        {
            float top = track.Y + padPx;
            float bot = track.Bottom - padPx;
            if (bot <= top) return EditAudio.DefaultGain;
            float frac = Math.Max(0f, Math.Min(1f, (bot - y) / (bot - top)));
            double gain = EditAudio.MinGain + frac * (EditAudio.MaxGain - EditAudio.MinGain);
            if (softSnap && Math.Abs(gain - EditAudio.DefaultGain) <= SnapToleranceGain)
                gain = EditAudio.DefaultGain;
            return EditAudio.ClampGain(gain);
        }

        public static float TimeToX(double timeSec, double durationSec, RectangleF track)
        {
            if (durationSec <= 0 || track.Width <= 0) return track.X;
            double f = Math.Max(0.0, Math.Min(1.0, timeSec / durationSec));
            return track.X + (float)(track.Width * f);
        }

        public static double XToTime(float x, double durationSec, RectangleF track)
        {
            if (durationSec <= 0 || track.Width <= 0) return 0.0;
            double f = Math.Max(0.0, Math.Min(1.0, (x - track.X) / (double)track.Width));
            return f * durationSec;
        }

        public static string FormatTooltip(double timeSec, double gain)
        {
            int pct = (int)Math.Round(EditAudio.ClampGain(gain) * 100.0);
            return BottomBar.Time(timeSec) + " \u00B7 " + pct + "%";
        }

        // Priority order: trim handles > existing envelope point > envelope curve line > timeline scrub.
        public static TimelineHitResult HitTest(
            PointF p,
            RectangleF seekHitRect,
            RectangleF track,
            Rectangle? trimInRect,
            Rectangle? trimOutRect,
            AudioLayer layer,
            double durationSec,
            float scale,
            bool allowEnvelope = true)
        {
            bool hitIn = trimInRect.HasValue && trimInRect.Value.Contains((int)Math.Round(p.X), (int)Math.Round(p.Y));
            bool hitOut = trimOutRect.HasValue && trimOutRect.Value.Contains((int)Math.Round(p.X), (int)Math.Round(p.Y));
            if (hitIn && hitOut)
            {
                float ci = trimInRect.Value.X + trimInRect.Value.Width * 0.5f;
                float co = trimOutRect.Value.X + trimOutRect.Value.Width * 0.5f;
                return new TimelineHitResult
                {
                    Kind = Math.Abs(p.X - ci) <= Math.Abs(p.X - co) ? TimelineHitKind.TrimIn : TimelineHitKind.TrimOut,
                    PointIndex = -1,
                };
            }
            if (hitIn) return new TimelineHitResult { Kind = TimelineHitKind.TrimIn, PointIndex = -1 };
            if (hitOut) return new TimelineHitResult { Kind = TimelineHitKind.TrimOut, PointIndex = -1 };

            if (!seekHitRect.Contains(p)) return new TimelineHitResult { Kind = TimelineHitKind.None, PointIndex = -1 };

            if (allowEnvelope && layer != null && durationSec > 0 && track.Width > 4f)
            {
                float pad = Math.Max(1.5f, 1.5f * scale);
                float ptRadius = Math.Max(6f, 7f * scale);
                float ptRadiusSq = ptRadius * ptRadius;
                int bestIdx = -1;
                float bestDistSq = float.MaxValue;
                for (int i = 0; i < layer.Envelope.Count; i++)
                {
                    var pt = layer.Envelope[i];
                    float px = TimeToX(pt.TimeSec, durationSec, track);
                    float py = GainToY(pt.Gain, track, pad);
                    float dx = p.X - px, dy = p.Y - py;
                    float d2 = dx * dx + dy * dy;
                    if (d2 <= ptRadiusSq && d2 < bestDistSq)
                    {
                        bestDistSq = d2;
                        bestIdx = i;
                    }
                }
                if (bestIdx >= 0)
                    return new TimelineHitResult { Kind = TimelineHitKind.EnvelopePoint, PointIndex = bestIdx };

                if (p.X >= track.X - 2f && p.X <= track.Right + 2f)
                {
                    double t = XToTime(p.X, durationSec, track);
                    float lineY = GainToY(layer.EvaluateGain(t), track, pad);
                    float lineTol = Math.Max(4f, 4.5f * scale);
                    if (Math.Abs(p.Y - lineY) <= lineTol)
                        return new TimelineHitResult { Kind = TimelineHitKind.EnvelopeLine, PointIndex = -1 };
                }
            }

            return new TimelineHitResult { Kind = TimelineHitKind.Scrub, PointIndex = -1 };
        }
    }

    sealed class AudioLaneRowRects
    {
        public Rectangle Row;
        public Rectangle Label;
        public Rectangle Mute;
        public Rectangle Solo;
        public Rectangle Gain;
        public Rectangle Remove;
        public Rectangle Track;
        public RectangleF ClipBar;
    }

    // Pure layout math for the stacked smoked-glass multi-layer audio drawer (tested directly).
    static class AudioLaneLayout
    {
        public const int MaxVisibleLanes = 4;

        public static int HeaderHeight(float s) => (int)Math.Round(34 * s);
        public static int LaneHeight(float s) => (int)Math.Round(48 * s);
        public static int BottomPad(float s) => (int)Math.Round(8 * s);
        public static int ControlColumnWidth(float s) => (int)Math.Round(164 * s);

        public static int ComputeDrawerHeight(int layerCount, float s)
        {
            int count = Math.Max(1, layerCount);
            int visible = Math.Min(MaxVisibleLanes, count);
            return HeaderHeight(s) + visible * LaneHeight(s) + BottomPad(s);
        }

        public static int ComputeContentHeight(int layerCount, float s) =>
            Math.Max(1, layerCount) * LaneHeight(s);

        public static bool NeedsScroll(int layerCount) => layerCount > MaxVisibleLanes;

        public static Rectangle ComputeDrawerBounds(Rectangle barScreenBounds, Rectangle workingArea, int layerCount, float s)
        {
            int gap = (int)Math.Round(6 * s);
            int minW = (int)Math.Round(420 * s);
            int w = Math.Max(minW, barScreenBounds.Width);
            if (workingArea.Width > 0)
                w = Math.Min(w, Math.Max(minW, workingArea.Width - gap * 2));
            int h = ComputeDrawerHeight(layerCount, s);
            if (workingArea.Height > 0)
                h = Math.Min(h, Math.Max(HeaderHeight(s) + LaneHeight(s), workingArea.Height - gap * 2));

            int x = barScreenBounds.X + (barScreenBounds.Width - w) / 2;
            int y = barScreenBounds.Top - gap - h;

            if (workingArea.Width > 0 && workingArea.Height > 0)
            {
                x = Math.Max(workingArea.Left + gap, Math.Min(x, workingArea.Right - w - gap));
                if (y < workingArea.Top + gap)
                    y = Math.Max(workingArea.Top + gap, Math.Min(barScreenBounds.Bottom + gap, workingArea.Bottom - h - gap));
            }
            return new Rectangle(x, y, w, h);
        }

        public static AudioLaneRowRects ComputeLaneRects(
            Rectangle listRect,
            int laneIndex,
            int scrollOffset,
            bool hasScrollbar,
            AudioLayer layer,
            double timelineDurationSec,
            float s)
        {
            int S(float v) => (int)Math.Round(v * s);
            int laneH = LaneHeight(s);
            int barPad = hasScrollbar ? S(10) : 0;
            int rowY = listRect.Y + laneIndex * laneH - scrollOffset;
            var row = new Rectangle(listRect.X, rowY, Math.Max(S(240), listRect.Width - barPad), laneH - S(4));

            int ctrlW = Math.Min(ControlColumnWidth(s), Math.Max(S(120), row.Width / 2));
            int padX = S(8);
            int topY = row.Y + S(4);
            int btnH = S(18);
            int btnY = row.Bottom - btnH - S(4);

            bool isExt = layer != null && layer.Kind == AudioLayerKind.External;
            int remW = isExt ? S(18) : 0;
            var labelRect = new Rectangle(row.X + padX, topY, Math.Max(S(40), ctrlW - padX * 2 - (isExt ? remW + S(4) : 0)), S(16));
            var remRect = isExt ? new Rectangle(row.X + ctrlW - padX - remW, topY, remW, S(16)) : Rectangle.Empty;

            int bx = row.X + padX;
            var muteRect = new Rectangle(bx, btnY, S(22), btnH);
            bx = muteRect.Right + S(4);
            var soloRect = new Rectangle(bx, btnY, S(22), btnH);
            bx = soloRect.Right + S(6);
            var gainRect = new Rectangle(bx, btnY, Math.Max(S(40), row.X + ctrlW - padX - bx), btnH);

            int trackX = row.X + ctrlW + S(6);
            int trackW = Math.Max(S(40), row.Right - S(8) - trackX);
            var trackRect = new Rectangle(trackX, row.Y + S(5), trackW, Math.Max(S(20), row.Height - S(10)));

            RectangleF clipBar = RectangleF.Empty;
            if (isExt && timelineDurationSec > 0.001 && trackRect.Width > 4)
            {
                double startFrac = Math.Max(0.0, Math.Min(0.98, layer.StartOffsetSec / timelineDurationSec));
                double effDur = layer.SourceDurationSec > 0.05
                    ? Math.Max(0.1, (layer.TrimEndSec > layer.TrimStartSec ? layer.TrimEndSec : layer.SourceDurationSec) - layer.TrimStartSec)
                    : Math.Max(0.1, timelineDurationSec - layer.StartOffsetSec);
                double endFrac = Math.Max(startFrac + 0.02, Math.Min(1.0, (layer.StartOffsetSec + effDur) / timelineDurationSec));
                float cx = trackRect.X + (float)(trackRect.Width * startFrac);
                float cw = Math.Max(S(14), (float)(trackRect.Width * (endFrac - startFrac)));
                if (cx + cw > trackRect.Right) cw = Math.Max(S(8), trackRect.Right - cx);
                clipBar = new RectangleF(cx, trackRect.Y, cw, trackRect.Height);
            }

            return new AudioLaneRowRects
            {
                Row = row,
                Label = labelRect,
                Mute = muteRect,
                Solo = soloRect,
                Gain = gainRect,
                Remove = remRect,
                Track = trackRect,
                ClipBar = clipBar,
            };
        }
    }

    // Manages live audio preview while in Edit Mode and restores normal libmpv audio cleanly on exit.
    // Pure over IPlayer so unit tests can verify single-track gain, multi-layer lavfi-complex, and exit restore.
    sealed class EditAudioPreview
    {
        public const string EditFilterLabel = "@blendedit";

        public bool Active { get; private set; }
        public string SavedAid { get; private set; }
        public bool MultiLayerGraphActive { get; private set; }
        public bool MultiMixFallbackNotified { get; private set; }
        public double LastAppliedGain { get; private set; } = 1.0;

        string lastGraphSignature;
        string lastSelectedAid;
        readonly Dictionary<string, string> addedExternalPaths = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly HashSet<int> addedExternalTrackIds = new HashSet<int>();

        public void Enter(IPlayer player)
        {
            if (Active) return;
            Active = true;
            MultiLayerGraphActive = false;
            MultiMixFallbackNotified = false;
            LastAppliedGain = 1.0;
            lastGraphSignature = null;
            lastSelectedAid = null;
            addedExternalPaths.Clear();
            addedExternalTrackIds.Clear();

            if (player != null)
            {
                string aid = null;
                try { aid = player.Get("aid"); } catch { }
                if (string.IsNullOrWhiteSpace(aid))
                {
                    var sel = player.State.Tracks.FirstOrDefault(t => t.Type == "audio" && t.Selected);
                    aid = sel != null ? sel.Id.ToString(CultureInfo.InvariantCulture) : "auto";
                }
                SavedAid = aid;
            }
            else
            {
                SavedAid = "auto";
            }
        }

        public bool Sync(IPlayer player, EditTimeline timeline, double positionSec, out string fallbackToast)
        {
            fallbackToast = null;
            if (!Active || player == null || timeline == null) return false;

            var audio = timeline.Audio;
            var active = audio.ActiveLayers();

            // Register any newly added external audio files with libmpv (auto = add without switching aid).
            foreach (var layer in audio.Layers)
            {
                if (layer.Kind == AudioLayerKind.External && !string.IsNullOrWhiteSpace(layer.FilePath) && !addedExternalPaths.ContainsKey(layer.Id))
                {
                    addedExternalPaths[layer.Id] = layer.FilePath;
                    Log.Safe(() => player.Command("audio-add", layer.FilePath, "auto"));
                }
            }

            // Track IDs of external audio tracks currently present in libmpv so Exit can remove them cleanly.
            var mpvAudioTracks = GetAudioTracks(player);
            foreach (var t in mpvAudioTracks)
            {
                if (t.External && !string.IsNullOrEmpty(t.ExternalFile) &&
                    addedExternalPaths.Values.Any(p => string.Equals(p, t.ExternalFile, StringComparison.OrdinalIgnoreCase)))
                {
                    addedExternalTrackIds.Add(t.Id);
                }
            }

            if (active.Count == 0 || audio.IsAllMuted(timeline.Kept))
            {
                ClearMultiLayerGraph(player);
                ApplySingleGainFilter(player, 0.0);
                return true;
            }

            bool needsMultiMix = active.Count > 1 ||
                (active.Count == 1 && active[0].Kind == AudioLayerKind.External &&
                 (active[0].StartOffsetSec > 0.001 || active[0].TrimStartSec > 0.001 || active[0].TrimEndSec > 0.001));

            if (!needsMultiMix)
            {
                ClearMultiLayerGraph(player);
                var sole = active[0];
                int? aid = ResolveTrackId(sole, mpvAudioTracks);
                if (aid.HasValue)
                {
                    string aidStr = aid.Value.ToString(CultureInfo.InvariantCulture);
                    if (lastSelectedAid != aidStr)
                    {
                        lastSelectedAid = aidStr;
                        Log.Safe(() => player.Set("aid", aidStr));
                    }
                }
                UpdatePositionGain(player, timeline, positionSec);
                return true;
            }

            // Multi-layer live mix via libmpv lavfi-complex
            string graph = BuildMpvLavfiGraph(audio, active, mpvAudioTracks, timeline.TotalDuration, out bool missingTrack);
            if (string.IsNullOrEmpty(graph))
            {
                // External track may still be loading via audio-add; fall back to primary track until track-list updates
                if (!missingTrack && !MultiMixFallbackNotified)
                {
                    MultiMixFallbackNotified = true;
                    fallbackToast = "Live multi-track mix unavailable here (export will still mix all layers)";
                }
                ClearMultiLayerGraph(player);
                UpdatePositionGain(player, timeline, positionSec);
                return false;
            }

            if (lastGraphSignature != graph)
            {
                // Remove single-track filter before applying multi-layer lavfi-complex
                RemoveSingleGainFilter(player);
                lastGraphSignature = graph;
                MultiLayerGraphActive = true;
                Log.Safe(() => player.Set("lavfi-complex", graph));
            }
            return true;
        }

        public void UpdatePositionGain(IPlayer player, EditTimeline timeline, double positionSec)
        {
            if (!Active || player == null || timeline == null || MultiLayerGraphActive) return;
            var audio = timeline.Audio;
            var active = audio.ActiveLayers();
            if (active.Count == 0 || audio.IsAllMuted(timeline.Kept))
            {
                ApplySingleGainFilter(player, 0.0);
                return;
            }

            var sole = active[0];
            double secMult = 1.0;
            for (int i = 0; i < timeline.Segments.Count; i++)
            {
                var seg = timeline.Segments[i];
                if (positionSec >= seg.Start - 0.001 && positionSec <= seg.End + 0.001)
                {
                    secMult = audio.GetSectionGain(seg.Id);
                    break;
                }
            }
            double effGain = sole.EvaluateEffectiveGain(positionSec, secMult);
            ApplySingleGainFilter(player, effGain);
        }

        public void Exit(IPlayer player)
        {
            if (!Active) return;
            Active = false;
            string restoreAid = string.IsNullOrWhiteSpace(SavedAid) ? "auto" : SavedAid;

            if (player != null)
            {
                if (MultiLayerGraphActive)
                    Log.Safe(() => player.Set("lavfi-complex", ""));
                RemoveSingleGainFilter(player);

                // Remove any external audio tracks added during edit mode
                var currentTracks = GetAudioTracks(player);
                foreach (var t in currentTracks)
                {
                    if (t.External && !string.IsNullOrEmpty(t.ExternalFile) &&
                        addedExternalPaths.Values.Any(p => string.Equals(p, t.ExternalFile, StringComparison.OrdinalIgnoreCase)))
                    {
                        addedExternalTrackIds.Add(t.Id);
                    }
                }
                foreach (int extId in addedExternalTrackIds)
                {
                    string idStr = extId.ToString(CultureInfo.InvariantCulture);
                    Log.Safe(() => player.Command("audio-remove", idStr));
                }

                Log.Safe(() => player.Set("aid", restoreAid));
            }

            MultiLayerGraphActive = false;
            MultiMixFallbackNotified = false;
            LastAppliedGain = 1.0;
            lastGraphSignature = null;
            lastSelectedAid = null;
            addedExternalPaths.Clear();
            addedExternalTrackIds.Clear();
        }

        void ClearMultiLayerGraph(IPlayer player)
        {
            if (!MultiLayerGraphActive) return;
            MultiLayerGraphActive = false;
            lastGraphSignature = null;
            Log.Safe(() => player.Set("lavfi-complex", ""));
        }

        void ApplySingleGainFilter(IPlayer player, double gain)
        {
            double g = EditAudio.ClampGain(gain);
            bool crossingUnity = (Math.Abs(g - 1.0) < 0.01) != (Math.Abs(LastAppliedGain - 1.0) < 0.01);
            bool crossingMute = (g <= 0.005) != (LastAppliedGain <= 0.005);
            if (!crossingUnity && !crossingMute && Math.Abs(g - LastAppliedGain) < 0.02) return;

            LastAppliedGain = g;
            if (Math.Abs(g - 1.0) < 0.01)
            {
                RemoveSingleGainFilter(player);
            }
            else
            {
                string spec = EditFilterLabel + ":lavfi=[volume=" + g.ToString("0.###", CultureInfo.InvariantCulture) + "]";
                Log.Safe(() => player.Command("af", "add", spec));
            }
        }

        void RemoveSingleGainFilter(IPlayer player)
        {
            LastAppliedGain = 1.0;
            Log.Safe(() => player.Command("af", "remove", EditFilterLabel));
        }

        static List<MediaTrack> GetAudioTracks(IPlayer player)
        {
            var list = new List<MediaTrack>();
            if (player == null) return list;
            lock (player.State)
            {
                foreach (var t in player.State.Tracks)
                    if (t != null && t.Type == "audio") list.Add(t);
            }
            return list;
        }

        public static int? ResolveTrackId(AudioLayer layer, IReadOnlyList<MediaTrack> audioTracks)
        {
            if (layer == null) return null;
            if (layer.Kind == AudioLayerKind.Embedded)
            {
                var embedded = audioTracks.Where(t => !t.External).OrderBy(t => t.Id).ToList();
                if (layer.EmbeddedStreamIndex >= 0 && layer.EmbeddedStreamIndex < embedded.Count)
                    return embedded[layer.EmbeddedStreamIndex].Id;
                return layer.EmbeddedStreamIndex + 1;
            }
            if (!string.IsNullOrWhiteSpace(layer.FilePath))
            {
                var match = audioTracks.FirstOrDefault(t =>
                    t.External && !string.IsNullOrEmpty(t.ExternalFile) &&
                    string.Equals(t.ExternalFile, layer.FilePath, StringComparison.OrdinalIgnoreCase));
                if (match != null) return match.Id;
            }
            return null;
        }

        public static string BuildMpvLavfiGraph(
            EditAudio audio,
            IReadOnlyList<AudioLayer> activeLayers,
            IReadOnlyList<MediaTrack> mpvAudioTracks,
            double totalDurationSec,
            out bool missingTrack)
        {
            missingTrack = false;
            if (audio == null || activeLayers == null || activeLayers.Count == 0) return null;

            var chains = new List<string>();
            var outputs = new List<string>();
            for (int i = 0; i < activeLayers.Count; i++)
            {
                var layer = activeLayers[i];
                int? tid = ResolveTrackId(layer, mpvAudioTracks);
                if (!tid.HasValue)
                {
                    missingTrack = true;
                    return null;
                }

                var ops = new List<string>();
                if (layer.Kind == AudioLayerKind.External)
                {
                    if (layer.TrimStartSec > 0.001 || layer.TrimEndSec > 0.001)
                    {
                        string trim = "atrim=start=" + Fmt(Math.Max(0, layer.TrimStartSec));
                        if (layer.TrimEndSec > layer.TrimStartSec + 0.001)
                            trim += ":end=" + Fmt(layer.TrimEndSec);
                        ops.Add(trim);
                        ops.Add("asetpts=PTS-STARTPTS");
                    }
                    if (layer.StartOffsetSec > 0.001)
                    {
                        long delayMs = (long)Math.Round(layer.StartOffsetSec * 1000.0);
                        if (delayMs > 0) ops.Add("adelay=" + delayMs + ":all=1");
                    }
                }

                string vol = EditAudio.BuildVolumeFilter(layer, 0, Math.Max(0, totalDurationSec), 1.0);
                if (!string.IsNullOrEmpty(vol)) ops.Add(vol);
                if (ops.Count == 0) ops.Add("anull");

                string outLbl = "[al" + i + "]";
                chains.Add("[aid" + tid.Value.ToString(CultureInfo.InvariantCulture) + "]" + string.Join(",", ops) + outLbl);
                outputs.Add(outLbl);
            }

            if (outputs.Count == 1)
            {
                chains.Add(outputs[0] + "alimiter=limit=0.98[ao]");
            }
            else
            {
                chains.Add(string.Concat(outputs) + "amix=inputs=" + outputs.Count + ":duration=longest:normalize=0,alimiter=limit=0.98[ao]");
            }
            return string.Join(";", chains);
        }

        static string Fmt(double v) => Math.Abs(v) < 1e-6 ? "0" : v.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
