using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Blend
{
    // Undo and redo for the editor (pure, tested). Every edit (Start, End, Split, Keep or cut, Delete, reorder, crop,
    // Reset) is a snapshot of the parts and the crop taken before it; picking a part is not an edit.
    sealed class EditHistory
    {
        public const int Depth = 200;

        sealed class Snapshot
        {
            public List<EditSegment> Segments;
            public int Selected;
            public RectangleF? Crop;
            public EditAudio Audio;
            public string Name;
        }

        readonly EditTimeline timeline;
        readonly List<Snapshot> undo = new List<Snapshot>(), redo = new List<Snapshot>();
        Snapshot gesture;                       // a drag in progress: one step for the whole drag

        public RectangleF? Crop;                // the editor crop, a fraction of the frame (null = whole picture)

        public EditHistory(EditTimeline timeline) { this.timeline = timeline; }

        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;
        public string UndoName => CanUndo ? undo[undo.Count - 1].Name : null;
        public string RedoName => CanRedo ? redo[redo.Count - 1].Name : null;
        public int UndoCount => undo.Count;

        Snapshot Take(string name) => new Snapshot
        {
            Segments = timeline.Segments.Select(s => s.Clone()).ToList(),
            Selected = timeline.Selected,
            Crop = Crop,
            Audio = timeline.Audio.Clone(),
            Name = name,
        };

        static bool Same(Snapshot a, Snapshot b)
        {
            if (a.Crop.HasValue != b.Crop.HasValue) return false;
            if (a.Crop.HasValue && !Near(a.Crop.Value, b.Crop.Value)) return false;
            if (!EditAudio.ContentEquals(a.Audio, b.Audio)) return false;
            if (a.Segments.Count != b.Segments.Count) return false;
            for (int i = 0; i < a.Segments.Count; i++)
            {
                var x = a.Segments[i]; var y = b.Segments[i];
                if (x.Keep != y.Keep || Math.Abs(x.Start - y.Start) > 1e-6 || Math.Abs(x.End - y.End) > 1e-6) return false;
            }
            return true;
        }

        static bool Near(RectangleF a, RectangleF b) =>
            Math.Abs(a.X - b.X) < 1e-5 && Math.Abs(a.Y - b.Y) < 1e-5 && Math.Abs(a.Width - b.Width) < 1e-5 && Math.Abs(a.Height - b.Height) < 1e-5;

        void Restore(Snapshot s)
        {
            timeline.Restore(s.Segments.Select(x => x.Clone()), s.Selected);
            timeline.Audio.RestoreFrom(s.Audio);
            Crop = s.Crop;
        }

        void Push(Snapshot before)
        {
            undo.Add(before);
            if (undo.Count > Depth) undo.RemoveAt(0);
            redo.Clear();
        }

        // run one edit; it becomes an undo step only when it changed something
        public bool Do(string name, Func<bool> change)
        {
            var before = Take(name);
            if (!change()) return false;
            if (Same(before, Take(name))) return false;
            Push(before);
            return true;
        }

        // a drag (trim handles, crop frame): Begin on press, End on release
        public void Begin(string name) { if (gesture == null) gesture = Take(name); }

        public bool End()
        {
            var before = gesture;
            gesture = null;
            if (before == null || Same(before, Take(before.Name))) return false;
            Push(before);
            return true;
        }

        public bool InGesture => gesture != null;

        public bool Undo()
        {
            End();
            if (!CanUndo) return false;
            var s = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            var now = Take(s.Name);
            redo.Add(now);
            Restore(s);
            return true;
        }

        public bool Redo()
        {
            End();
            if (!CanRedo) return false;
            var s = redo[redo.Count - 1];
            redo.RemoveAt(redo.Count - 1);
            undo.Add(Take(s.Name));
            Restore(s);
            return true;
        }

        // a new video: nothing to undo into
        public void Clear() { undo.Clear(); redo.Clear(); gesture = null; Crop = null; }
    }
}
