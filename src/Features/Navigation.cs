using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Blend
{
    // Skip intro and next / previous chapter. Videos with chapter markers (MKV) jump marker to marker;
    // without them the same buttons jump a typical anime opening (85 seconds, or what Settings says).
    static class Navigation
    {
        public const double NoMarkerJump = 85;

        // a lone marker at the very start is not really a chapter list
        public static bool HasMarkers(IList<double> chapters) => chapters != null && (chapters.Count > 1 || (chapters.Count == 1 && chapters[0] > 1));

        // the next marker ahead, or null (the second of slack keeps "just landed on it" from jumping to itself)
        public static double? Next(IList<double> chapters, double position)
        {
            if (!HasMarkers(chapters)) return null;
            var ahead = chapters.Where(c => c > position + 1.0).OrderBy(c => c).ToList();
            return ahead.Count > 0 ? ahead[0] : (double?)null;
        }

        // like a music player: first back to the start of this chapter, then to the one before
        public static double? Previous(IList<double> chapters, double position)
        {
            if (!HasMarkers(chapters)) return null;
            var behind = chapters.Where(c => c <= position + 0.001).OrderByDescending(c => c).ToList();
            if (behind.Count == 0) return 0;
            if (position - behind[0] > 3) return behind[0];
            return behind.Count > 1 ? behind[1] : 0;
        }

        // dir +1 / -1. Returns the toast text.
        public static string Jump(IPlayer p, int dir, double seconds = NoMarkerJump)
        {
            var st = p.State;
            double pos;
            List<double> chapters;
            lock (st) { pos = st.Position; chapters = st.Chapters.ToList(); }
            double? target = dir > 0 ? Next(chapters, pos) : Previous(chapters, pos);
            if (target.HasValue)
            {
                p.Command("seek", target.Value.ToString("0.###", CultureInfo.InvariantCulture), "absolute+exact");
                return dir > 0 ? "Next chapter" : "Previous chapter";
            }
            p.Command("seek", (dir * seconds).ToString(CultureInfo.InvariantCulture), "relative+exact");
            return (dir > 0 ? "+" : "-") + seconds.ToString(CultureInfo.InvariantCulture) + "s";
        }
    }
}
