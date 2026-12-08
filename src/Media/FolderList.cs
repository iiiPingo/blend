using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Blend
{
    // Next / Previous = the neighbouring videos in the same folder, in Explorer's order.
    static class FolderList
    {
        public static readonly string[] VideoExts =
            { ".mkv", ".mp4", ".m4v", ".webm", ".avi", ".mov", ".wmv", ".flv", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".3gp", ".ogv" };

        public static bool IsVideo(string path) => VideoExts.Contains((Path.GetExtension(path) ?? "").ToLowerInvariant());
        public static bool IsSubtitle(string path) => new[] { ".srt", ".ass", ".ssa", ".vtt", ".sub" }.Contains((Path.GetExtension(path) ?? "").ToLowerInvariant());

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);

        public static int Compare(string a, string b)
        {
            try { return StrCmpLogicalW(a, b); } catch { return string.Compare(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        public static List<string> Sorted(IEnumerable<string> files)
        {
            var l = files.Where(IsVideo).ToList();
            l.Sort((x, y) => Compare(Path.GetFileName(x), Path.GetFileName(y)));
            return l;
        }

        // folders that hold extras beside a season, not the next one
        static readonly Regex RxBonusFolder = new Regex(@"^(extras?|specials?|ovas?|oads?|ncops?\d*|nceds?\d*|pvs?|bonus|movies?)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // the first video of the one subfolder that looks like the following season ("Show\PART2"), else null.
        // Only direct subfolders with a video directly inside count; Subs, Fonts and extras folders do not. Two candidates: no guess.
        // shortcut: a season under an ignored folder (Show\Special\S3) is not reached, walk deeper if people hit it
        public static string NextSeasonFirst(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            try
            {
                if (AniSkipService.IsDropFolder(dir) || AniSkipService.IsGenericFolder(dir)) return null;
                string found = null;
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    if (RxBonusFolder.IsMatch((Path.GetFileName(sub) ?? "").Trim())) continue;
                    string first = Sorted(Directory.EnumerateFiles(sub)).FirstOrDefault();
                    if (first == null) continue;
                    if (found != null) return null;
                    found = first;
                }
                return found;
            }
            catch { return null; }
        }

        // the neighbour of current (step +1 or -1), or null at the ends
        public static string Neighbour(string current, int step) => Neighbour(current, step, SafeList(current));

        public static string Neighbour(string current, int step, List<string> sorted)
        {
            if (string.IsNullOrEmpty(current) || sorted.Count == 0) return null;
            int i = sorted.FindIndex(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return null;
            int j = i + step;
            return j >= 0 && j < sorted.Count ? sorted[j] : null;
        }

        static List<string> SafeList(string current)
        {
            try { return Sorted(Directory.EnumerateFiles(Path.GetDirectoryName(current))); } catch { return new List<string>(); }
        }
    }
}
