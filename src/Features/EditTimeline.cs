using System;
using System.Collections.Generic;
using System.Linq;

namespace Blend
{
    sealed class EditSegment
    {
        public double Start, End;
        public bool Keep = true;
        public double Duration => Math.Max(0, End - Start);
        public EditSegment Clone() => new EditSegment { Start = Start, End = End, Keep = Keep };
    }

    // Timeline trim & multi-segment model (pure, tested). Segments are ordered and non-overlapping inside [0, TotalDuration].
    sealed class EditTimeline
    {
        public const double MinSegmentSec = 0.1;

        public double TotalDuration { get; private set; }
        public readonly List<EditSegment> Segments = new List<EditSegment>();
        public int Selected { get; private set; } = -1;

        public EditSegment Current => Selected >= 0 && Selected < Segments.Count ? Segments[Selected] : null;
        public bool HasContent => TotalDuration > MinSegmentSec && Segments.Count > 0;
        public List<EditSegment> Kept => Segments.Where(s => s.Keep && s.Duration >= MinSegmentSec).Select(s => s.Clone()).ToList();
        public double KeptDuration => Kept.Sum(s => s.Duration);

        public bool IsTrimmed
        {
            get
            {
                if (TotalDuration <= MinSegmentSec) return false;
                var kept = Kept;
                if (kept.Count != 1 || Segments.Any(s => !s.Keep)) return true;
                return kept[0].Start > 0.05 || TotalDuration - kept[0].End > 0.05;
            }
        }

        public void Reset(double duration)
        {
            TotalDuration = Math.Max(0, double.IsNaN(duration) ? 0 : duration);
            Segments.Clear();
            Selected = -1;
            if (TotalDuration >= MinSegmentSec)
            {
                Segments.Add(new EditSegment { Start = 0, End = TotalDuration, Keep = true });
                Selected = 0;
            }
        }

        public void SelectIndex(int index)
        {
            if (Segments.Count == 0) { Selected = -1; return; }
            Selected = ((index % Segments.Count) + Segments.Count) % Segments.Count;
        }

        public int SelectAt(double time)
        {
            for (int i = 0; i < Segments.Count; i++)
                if (time >= Segments[i].Start - 0.001 && time <= Segments[i].End + 0.001) { Selected = i; return i; }
            return Selected;
        }

        public void Cycle(int delta)
        {
            if (Segments.Count > 0) SelectIndex(Selected + delta);
        }

        public bool SetIn(double time, IReadOnlyList<double> keyframes = null, bool snapKeyframe = false)
        {
            var cur = Current;
            if (cur == null) return false;
            if (snapKeyframe && keyframes != null && keyframes.Count > 0)
                time = SnapToKeyframe(time, keyframes, true, 2.5);
            double min = Selected > 0 ? Segments[Selected - 1].End : 0;
            double max = cur.End - MinSegmentSec;
            if (max < min) return false;
            cur.Start = Math.Max(min, Math.Min(max, time));
            return true;
        }

        public bool SetOut(double time, IReadOnlyList<double> keyframes = null, bool snapKeyframe = false)
        {
            var cur = Current;
            if (cur == null) return false;
            if (snapKeyframe && keyframes != null && keyframes.Count > 0)
                time = SnapToKeyframe(time, keyframes, false, 2.5);
            double min = cur.Start + MinSegmentSec;
            double max = Selected + 1 < Segments.Count ? Segments[Selected + 1].Start : TotalDuration;
            if (max < min) return false;
            cur.End = Math.Max(min, Math.Min(max, time));
            return true;
        }

        public bool SplitAt(double time)
        {
            int idx = Segments.FindIndex(s => time - s.Start >= MinSegmentSec && s.End - time >= MinSegmentSec);
            if (idx < 0) return false;
            var seg = Segments[idx];
            var first = new EditSegment { Start = seg.Start, End = time, Keep = seg.Keep };
            var second = new EditSegment { Start = time, End = seg.End, Keep = seg.Keep };
            Segments[idx] = first;
            Segments.Insert(idx + 1, second);
            Selected = idx + 1;
            return true;
        }

        public bool ToggleKeep(int index = -1)
        {
            int idx = index >= 0 ? index : Selected;
            if (idx < 0 || idx >= Segments.Count) return false;
            Segments[idx].Keep = !Segments[idx].Keep;
            return true;
        }

        public bool RemoveSegment(int index = -1)
        {
            int idx = index >= 0 ? index : Selected;
            if (Segments.Count <= 1 || idx < 0 || idx >= Segments.Count) return false;
            Segments.RemoveAt(idx);
            Selected = Math.Min(idx, Segments.Count - 1);
            return true;
        }

        public static double SnapToKeyframe(double time, IReadOnlyList<double> keyframes, bool preferBefore, double maxSnapSec = 2.0)
        {
            if (keyframes == null || keyframes.Count == 0) return time;
            int idx = BinarySearchNearest(keyframes, time);
            if (preferBefore)
            {
                // prefer largest keyframe <= time when within maxSnapSec, else nearest within maxSnapSec
                int prev = idx;
                while (prev >= 0 && keyframes[prev] > time + 0.001) prev--;
                if (prev >= 0 && time - keyframes[prev] <= maxSnapSec) return keyframes[prev];
            }
            double best = keyframes[idx];
            return Math.Abs(best - time) <= maxSnapSec ? best : time;
        }

        public static double? PrecedingKeyframeDelta(double time, IReadOnlyList<double> keyframes)
        {
            if (keyframes == null || keyframes.Count == 0) return null;
            int idx = BinarySearchNearest(keyframes, time);
            while (idx >= 0 && keyframes[idx] > time + 0.02) idx--;
            if (idx < 0) return null;
            return Math.Max(0, time - keyframes[idx]);
        }

        static int BinarySearchNearest(IReadOnlyList<double> sorted, double target)
        {
            int lo = 0, hi = sorted.Count - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (sorted[mid] < target) lo = mid + 1;
                else hi = mid;
            }
            if (lo > 0 && Math.Abs(sorted[lo - 1] - target) < Math.Abs(sorted[lo] - target)) return lo - 1;
            return lo;
        }

        // During Edit Mode playback: when crossing out of a kept region into a dropped section or end gap,
        // return the start of the next kept segment (or null to keep playing normally).
        public double? PreviewSkipTarget(double prevPos, double curPos)
        {
            if (!IsTrimmed || curPos <= prevPos) return null;
            var kept = Kept;
            if (kept.Count == 0) return null;
            for (int i = 0; i < kept.Count; i++)
            {
                var k = kept[i];
                if (curPos >= k.Start && curPos < k.End) return null;   // currently inside a kept segment
                if (curPos < k.Start)
                {
                    // jump forward if we crossed into this pre-segment gap, or came from a prior kept segment's end
                    bool enteredFromBefore = prevPos <= 0.05 && curPos >= 0.05 && i == 0;
                    bool leftPreviousKept = i > 0 && prevPos <= kept[i - 1].End + 0.25 && curPos >= kept[i - 1].End - 0.05;
                    bool enteredDropped = Segments.Any(s => !s.Keep && prevPos < s.Start + 0.2 && curPos >= s.Start && curPos < s.End);
                    if (enteredFromBefore || leftPreviousKept || enteredDropped) return k.Start;
                    return null;
                }
            }
            return null;
        }
    }
}
