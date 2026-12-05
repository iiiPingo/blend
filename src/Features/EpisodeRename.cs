using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Blend
{
    // The rename tool's name formats: every one reads back through AniSkipService.ParseFileName
    enum NameFormat { Dash, SxE, DashSxE, Ep, Episode }

    enum RenameFlag { None, NoEpisode, Duplicate, Exists, Same }

    sealed class RenameRow
    {
        public string OldPath, NewPath;
        public int? Episode;
        public RenameFlag Flag;
        public bool Include = true;      // the row's tick: false leaves the file out
        public List<KeyValuePair<string, string>> Subs = new List<KeyValuePair<string, string>>();   // companion subtitles, old -> new
        public string Result;            // after Apply: what happened to this file
        public bool Done;

        public bool CanRename => Flag == RenameFlag.None && Include;

        public string Status
        {
            get
            {
                if (Result != null) return Result;
                switch (Flag)
                {
                    case RenameFlag.NoEpisode: return "No episode number: left as is";
                    case RenameFlag.Duplicate: return "Same episode number as another file: left as is";
                    case RenameFlag.Exists: return "A file with the new name exists: left as is";
                    case RenameFlag.Same: return "Already named this way";
                    default: return Include ? "Will rename" + (Subs.Count > 0 ? " (+" + Subs.Count + " subtitle" + (Subs.Count > 1 ? "s" : "") + ")" : "") : "Left out";
                }
            }
        }
    }

    // Names every episode in a folder with one format the user picks, keeping each file's own extension,
    // its subtitles, its resume spot and watched tick. Never overwrites, and keeps an undo list.
    static class EpisodeRename
    {
        public static readonly NameFormat[] Formats = { NameFormat.Dash, NameFormat.SxE, NameFormat.DashSxE, NameFormat.Ep, NameFormat.Episode };
        static readonly string[] SubExts = { ".srt", ".ass", ".ssa", ".vtt" };

        public static string Key(NameFormat f)
        {
            switch (f)
            {
                case NameFormat.SxE: return "sxe";
                case NameFormat.DashSxE: return "dashsxe";
                case NameFormat.Ep: return "ep";
                case NameFormat.Episode: return "episode";
                default: return "dash";
            }
        }

        public static NameFormat Parse(string v) => Formats.FirstOrDefault(f => Key(f).Equals((v ?? "").Trim(), StringComparison.OrdinalIgnoreCase));

        public static string Label(NameFormat f)
        {
            switch (f)
            {
                case NameFormat.SxE: return "Title S01E01";
                case NameFormat.DashSxE: return "Title - S01E01";
                case NameFormat.Ep: return "Title EP 01";
                case NameFormat.Episode: return "Title - Episode 01";
                default: return "Title - 01";
            }
        }

        // a title that is safe in a filename: no \ / : * ? " < > |, no trailing dots or spaces
        public static string SafeTitle(string title)
        {
            var sb = new StringBuilder();
            var bad = Path.GetInvalidFileNameChars();
            foreach (char c in title ?? "") sb.Append(bad.Contains(c) ? ' ' : c);
            return Regex.Replace(sb.ToString(), @"\s+", " ").Trim(' ', '.', '-');
        }

        // the new name without extension. Formats without a season add one from season 2 on, so AniSkip can tell them apart.
        public static string Stem(string title, NameFormat f, int episode, int pad)
        {
            string baseTitle = AniSkipService.SplitSeason(SafeTitle(title), out int? season, out int? part);
            baseTitle = SafeTitle(baseTitle);
            string partTag = part.HasValue ? " Part " + part.Value : "";
            string ep = episode.ToString(new string('0', Math.Max(2, Math.Min(3, pad))), CultureInfo.InvariantCulture);
            string sxe = "S" + (season ?? 1).ToString("00", CultureInfo.InvariantCulture) + "E" + ep;
            string sTag = season.HasValue ? " S" + season.Value.ToString("00", CultureInfo.InvariantCulture) : "";
            switch (f)
            {
                case NameFormat.SxE: return baseTitle + partTag + " " + sxe;
                case NameFormat.DashSxE: return baseTitle + partTag + " - " + sxe;
                case NameFormat.Ep: return baseTitle + sTag + partTag + " EP " + ep;
                case NameFormat.Episode: return baseTitle + sTag + partTag + " - Episode " + ep;
                default: return baseTitle + sTag + partTag + " - " + ep;
            }
        }

        public static List<string> Videos(string folder)
        {
            try { return FolderList.Sorted(Directory.EnumerateFiles(folder).Where(FolderList.IsVideo)); }
            catch { return new List<string>(); }
        }

        // the preview: one row per video, rebuilt in full whenever the format, padding or title changes
        public static List<RenameRow> Plan(IList<string> videos, string title, NameFormat f, int pad, Func<string, bool> exists = null, IEnumerable<string> folderFiles = null)
        {
            exists = exists ?? File.Exists;
            var rows = videos.Select(v => new RenameRow { OldPath = v, Episode = AniSkipService.ParseFileName(v).Episode }).ToList();
            var dupes = new HashSet<int>(rows.Where(r => r.Episode.HasValue).GroupBy(r => r.Episode.Value).Where(g => g.Count() > 1).Select(g => g.Key));
            List<string> others = folderFiles?.ToList();
            foreach (var r in rows)
            {
                if (!r.Episode.HasValue || r.Episode.Value <= 0) { r.Flag = RenameFlag.NoEpisode; continue; }
                if (dupes.Contains(r.Episode.Value)) { r.Flag = RenameFlag.Duplicate; continue; }
                string dir = Path.GetDirectoryName(r.OldPath);
                string ext = Path.GetExtension(r.OldPath);     // kept exactly, letter case included
                string stem = Stem(title, f, r.Episode.Value, pad);
                r.NewPath = Path.Combine(dir, stem + ext);
                if (string.Equals(r.NewPath, r.OldPath, StringComparison.Ordinal)) { r.Flag = RenameFlag.Same; continue; }
                // a case-only change is the same file; anything else already there is never overwritten
                if (!string.Equals(r.NewPath, r.OldPath, StringComparison.OrdinalIgnoreCase) && exists(r.NewPath)) { r.Flag = RenameFlag.Exists; continue; }
                string oldStem = Path.GetFileNameWithoutExtension(r.OldPath);
                IEnumerable<string> files = others;
                if (files == null) { try { files = Directory.EnumerateFiles(dir).ToList(); } catch { files = new List<string>(); } }
                foreach (var sub in files)
                {
                    string name = Path.GetFileName(sub);
                    string subExt = Path.GetExtension(name);
                    if (!SubExts.Contains(subExt.ToLowerInvariant())) continue;
                    // "Show 01.srt" and "Show 01.en.srt": the stem, then an optional letter language tag and extension;
                    // never match "Show - 01.5.srt" (a .5 episode) when renaming "Show - 01.mkv"
                    if (!name.StartsWith(oldStem + ".", StringComparison.OrdinalIgnoreCase)) continue;
                    string tag = name.Substring(oldStem.Length, name.Length - oldStem.Length - subExt.Length);
                    if (tag.Length > 0 && (tag.Length < 2 || !char.IsLetter(tag[1]))) continue;
                    r.Subs.Add(new KeyValuePair<string, string>(sub, Path.Combine(dir, stem + name.Substring(oldStem.Length))));
                }
            }
            return rows;
        }

        // Renames the ticked rows. Each file gets its own result; one locked file never stops the rest.
        public static void Apply(IList<RenameRow> rows, Action<string, string> moved, string undoPath)
        {
            var undo = new List<KeyValuePair<string, string>>();
            foreach (var r in rows)
            {
                if (!r.CanRename) continue;
                try
                {
                    File.Move(r.OldPath, r.NewPath);   // never overwrites: throws when the target exists
                    r.Done = true;
                    r.Result = "Renamed";
                    undo.Add(new KeyValuePair<string, string>(r.OldPath, r.NewPath));
                    moved?.Invoke(r.OldPath, r.NewPath);
                }
                catch (Exception ex) { r.Result = Why(ex); continue; }
                int subFails = 0;
                foreach (var s in r.Subs)
                {
                    try
                    {
                        if (File.Exists(s.Value) && !string.Equals(s.Key, s.Value, StringComparison.OrdinalIgnoreCase)) { subFails++; continue; }
                        File.Move(s.Key, s.Value);
                        undo.Add(s);
                    }
                    catch { subFails++; }
                }
                if (subFails > 0) r.Result = "Renamed (" + subFails + " subtitle" + (subFails > 1 ? "s" : "") + " left as is)";
            }
            if (undo.Count > 0) WriteUndo(undoPath, undo);
        }

        static string Why(Exception ex)
        {
            if (ex is PathTooLongException) return "Path too long: left as is";
            if (ex is UnauthorizedAccessException) return "No permission (read-only?): left as is";
            if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return "File is gone: left as is";
            if (ex is IOException io && ((io.HResult & 0xFFFF) == 32 || (io.HResult & 0xFFFF) == 33)) return "In use by another program: left as is";
            if (ex is IOException) return "Couldn't rename (" + ex.Message.Trim() + ")";
            return "Couldn't rename";
        }

        static void WriteUndo(string path, List<KeyValuePair<string, string>> moves)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var sb = new StringBuilder("# Blend: the last rename, old<TAB>new (Undo puts these back)\r\n");
                foreach (var m in moves) sb.Append(m.Key).Append('\t').Append(m.Value).Append("\r\n");
                File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public static bool CanUndo(string path) => !string.IsNullOrEmpty(path) && File.Exists(path);

        // Puts the last rename back (new -> old), never over a file that took the old name since. Returns how many came back.
        public static int Undo(string path, Action<string, string> moved, out int failed)
        {
            int back = 0;
            failed = 0;
            if (!CanUndo(path)) return 0;
            string[] lines;
            try { lines = File.ReadAllLines(path, Encoding.UTF8); } catch { return 0; }
            var left = new List<string>();   // lines that couldn't go back but still can later (the renamed file is still there)
            foreach (var line in lines.Reverse())
            {
                var p = line.Split('\t');
                if (p.Length != 2 || line.StartsWith("#")) continue;
                try
                {
                    if (!File.Exists(p[1]) || File.Exists(p[0]) && !string.Equals(p[0], p[1], StringComparison.OrdinalIgnoreCase)) { failed++; if (File.Exists(p[1])) left.Insert(0, line); continue; }
                    File.Move(p[1], p[0]);
                    if (FolderList.IsVideo(p[0])) { back++; moved?.Invoke(p[1], p[0]); }
                }
                catch { failed++; left.Insert(0, line); }
            }
            try
            {
                if (left.Count == 0) File.Delete(path);
                else File.WriteAllLines(path, lines.Where(l => l.StartsWith("#")).Concat(left), Encoding.UTF8);
            }
            catch { }
            return back;
        }

        // the folder the last rename happened in, or null
        public static string UndoFolder(string path)
        {
            try
            {
                if (!CanUndo(path)) return null;
                var p = File.ReadLines(path, Encoding.UTF8).Where(l => !l.StartsWith("#")).Select(l => l.Split('\t')).FirstOrDefault(x => x.Length == 2);
                return p == null ? null : AnimeFolderStore.FolderOf(p[1]);
            }
            catch { return null; }
        }
    }
}
