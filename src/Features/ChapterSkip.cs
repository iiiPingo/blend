using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    enum SkipKind { Intro, Outro }

    sealed class SkipSegment
    {
        public SkipKind Kind;
        public double Start, End;
        public SkipSegment(SkipKind kind, double start, double end) { Kind = kind; Start = start; End = end; }
        public override string ToString() => Kind + " " + Start + "-" + End;
    }

    // Finds the intro and outro in a video's chapters (pure, tested). Chapter names decide first; when a file's
    // chapters don't say, a chapter of about a minute and a half near the start or the end is taken for one.
    static class ChapterSkip
    {
        public const double MinOpening = 75, MaxOpening = 105, TypicalOpening = 90;
        public const double LongestIntro = 300, LongestOutro = 900;    // a "Credits" chapter in a film can be long
        public const double ShortestForGuess = 480;                     // under 8 minutes, length alone proves nothing

        enum Said { Nothing, Intro, MaybeIntro, Outro, Preview }

        // "OP" and "ED" count as the whole name, or in capitals inside one ("NCOP", "ED 2")
        static readonly Regex OpWhole = new Regex(@"^\s*(nc)?op\s*\d{0,2}(\s*v\d)?\s*$", RegexOptions.IgnoreCase);
        static readonly Regex OpWord = new Regex(@"\b(NC)?OP\d{0,2}\b");
        static readonly Regex EdWhole = new Regex(@"^\s*(nc)?ed\s*\d{0,2}(\s*v\d)?\s*$", RegexOptions.IgnoreCase);
        static readonly Regex EdWord = new Regex(@"\b(NC)?ED\d{0,2}\b");
        static readonly Regex Opening = new Regex(@"\bopening\b", RegexOptions.IgnoreCase);
        static readonly Regex Intro = new Regex(@"\bintro\b", RegexOptions.IgnoreCase);
        static readonly Regex Ending = new Regex(@"\b(ending|outro|credits)\b", RegexOptions.IgnoreCase);
        static readonly Regex PreviewWord = new Regex(@"\b(preview|next episode)\b", RegexOptions.IgnoreCase);

        static Said Read(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return Said.Nothing;
            if (OpWhole.IsMatch(title) || OpWord.IsMatch(title) || Opening.IsMatch(title)) return Said.Intro;
            if (Intro.IsMatch(title)) return Said.MaybeIntro;
            if (EdWhole.IsMatch(title) || EdWord.IsMatch(title) || Ending.IsMatch(title)) return Said.Outro;
            if (PreviewWord.IsMatch(title)) return Said.Preview;
            return Said.Nothing;
        }

        sealed class Part { public double Start, End; public Said Said; public double Length => End - Start; }

        public static List<SkipSegment> Detect(IList<double> chapters, IList<string> titles, double duration)
        {
            var found = new List<SkipSegment>();
            if (duration <= 0 || !Navigation.HasMarkers(chapters)) return found;
            var starts = chapters.Select((t, i) => new { Start = t, Title = titles != null && i < titles.Count ? titles[i] : null })
                .Where(c => c.Start >= 0 && c.Start < duration).OrderBy(c => c.Start).ToList();
            var parts = starts.Select((c, i) => new Part { Start = c.Start, End = i + 1 < starts.Count ? starts[i + 1].Start : duration, Said = Read(c.Title) })
                .Where(p => p.Length >= 5).ToList();

            bool IntroFits(Part p) => p.Length <= LongestIntro && p.Start < duration * 0.6;
            bool OutroFits(Part p) => p.Length <= LongestOutro && p.Start >= duration * 0.5;

            // an "Intro" next to a real "OP" is the cold open, which is story: leave it alone.
            // A generic "Intro" at t=0 or longer than MaxOpening (105s) without an explicit OP is also likely a cold open.
            bool hasOpening = parts.Any(p => p.Said == Said.Intro && IntroFits(p));
            foreach (var p in parts)
            {
                if (p.Said == Said.Intro && IntroFits(p)) found.Add(new SkipSegment(SkipKind.Intro, p.Start, p.End));
                else if (p.Said == Said.MaybeIntro && !hasOpening && p.Start >= 5 && p.Length <= MaxOpening && IntroFits(p)) found.Add(new SkipSegment(SkipKind.Intro, p.Start, p.End));
                else if ((p.Said == Said.Outro || p.Said == Said.Preview) && OutroFits(p)) found.Add(new SkipSegment(SkipKind.Outro, p.Start, p.End));
            }

            if (duration >= ShortestForGuess)
            {
                bool OpeningSized(Part p) => p.Length >= MinOpening && p.Length <= MaxOpening;
                if (!found.Any(f => f.Kind == SkipKind.Intro))
                {
                    var guess = parts.Where(p => p.Said == Said.Nothing && OpeningSized(p) && p.Start <= Math.Min(duration * 0.35, 600))
                        .OrderBy(p => Math.Abs(p.Length - TypicalOpening)).ThenBy(p => p.Start).FirstOrDefault();
                    if (guess != null) found.Add(new SkipSegment(SkipKind.Intro, guess.Start, guess.End));
                }
                // a named preview says nothing about where the ending theme is, so that can still be found by length
                if (!parts.Any(p => p.Said == Said.Outro && OutroFits(p)))
                {
                    var guess = parts.Where(p => p.Said == Said.Nothing && OpeningSized(p) && p.Start >= duration * 0.5 && p.End >= duration - 240
                            && !found.Any(f => Math.Abs(f.Start - p.Start) < 1))
                        .LastOrDefault();
                    if (guess != null) found.Add(new SkipSegment(SkipKind.Outro, guess.Start, guess.End));
                }
            }

            // "ED" followed by "Preview" is one thing to skip
            var merged = new List<SkipSegment>();
            foreach (var f in found.OrderBy(f => f.Start))
            {
                var last = merged.Count > 0 ? merged[merged.Count - 1] : null;
                if (last != null && last.Kind == f.Kind && f.Start - last.End < 1) last.End = f.End;
                else merged.Add(f);
            }
            return merged;
        }

        // the segment the position is inside, or null
        public static SkipSegment At(IEnumerable<SkipSegment> segments, double position) =>
            segments.FirstOrDefault(x => position >= x.Start - 0.5 && position < x.End - 1);
    }

    // Decides when an auto-skip happens (pure, tested): only as playback enters a segment, and once per segment
    // for each video, so Undo or seeking back into it is never fought.
    sealed class AutoSkip
    {
        public const double EntryWindow = 3, WorthSkipping = 2;
        string path;
        readonly HashSet<string> done = new HashSet<string>();

        public void Arm(string file) { path = file; done.Clear(); }
        public void Disarm() { path = null; done.Clear(); }

        public SkipSegment Check(string file, double position, bool playing, IEnumerable<SkipSegment> segments, bool intro, bool outro)
        {
            if (path == null || file != path || !playing) return null;
            foreach (var s in segments)
            {
                if (s.Kind == SkipKind.Intro ? !intro : !outro) continue;
                if (position < s.Start - 0.05 || position >= s.Start + EntryWindow || s.End - position <= WorthSkipping) continue;
                if (done.Add(s.Kind + ":" + Math.Round(s.Start))) return s;
            }
            return null;
        }
    }
}
