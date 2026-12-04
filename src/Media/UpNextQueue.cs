using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    sealed class QueueItem
    {
        public string Path;
        public string Title;
        public string Badge;
        public double Duration;
        public Image Thumbnail;
        public bool IsCurrent;
        public bool Watched;
    }

    // Parses series episode badges (S01E02, 1x02, Ep 2, - 02, [02]) and builds a clean short display title.
    static class EpisodeParser
    {
        static readonly Regex RxSeasonEp = new Regex(@"(?:^|[\s._\-\[\(])S(\d{1,2})\s*E(\d{1,3})(?=$|[\s._\-\]\),v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxTimesEp = new Regex(@"(?:^|[\s._\-\[\(])(\d{1,2})x(\d{1,3})(?=$|[\s._\-\]\),v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxEpWord = new Regex(@"(?:^|[\s._\-\[\(])(?:Ep\.?|Episode)\s*(\d{1,3})(?=$|[\s._\-\]\),v])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxDashEp = new Regex(@"\s+-\s+(\d{1,3})(?:v\d+)?(?=$|[\s._\-\[\(\]])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBracketEp = new Regex(@"\[(\d{1,3})\](?!p|fps|bit)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        static readonly Regex RxLeadGroup = new Regex(@"^\s*\[[^\]]+\]\s*", RegexOptions.Compiled);
        static readonly Regex RxTechTags = new Regex(@"\s*[\[\(](?:[^\]\)]*(?:1080p|720p|480p|2160p|4K|BD|BluRay|WEB-DL|WEBRip|HDTV|x264|x265|H\.?264|H\.?265|HEVC|AV1|10bit|8bit|AAC|FLAC|OPUS|Dual[- ]?Audio|Multi[- ]?Subs?|[0-9A-Fa-f]{8})[^\]\)]*)[\]\)]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex RxBareTech = new Regex(@"\b(?:1080p|720p|480p|2160p|BluRay|WEB-DL|WEBRip|HDTV|x264|x265|HEVC|10bit|FLAC|AAC)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static (string Badge, string CleanTitle) Parse(string pathOrName)
        {
            string stem = Path.GetFileNameWithoutExtension(pathOrName ?? "") ?? "";
            if (string.IsNullOrWhiteSpace(stem)) return (null, "");

            string badge = null;
            string work = stem;

            Match m;
            if ((m = RxSeasonEp.Match(work)).Success)
            {
                badge = "S" + int.Parse(m.Groups[1].Value).ToString("00") + "E" + int.Parse(m.Groups[2].Value).ToString("00");
                work = RemoveAt(work, m);
            }
            else if ((m = RxTimesEp.Match(work)).Success)
            {
                badge = "S" + int.Parse(m.Groups[1].Value).ToString("00") + "E" + int.Parse(m.Groups[2].Value).ToString("00");
                work = RemoveAt(work, m);
            }
            else if ((m = RxEpWord.Match(work)).Success)
            {
                badge = "E" + int.Parse(m.Groups[1].Value).ToString("00");
                work = RemoveAt(work, m);
            }
            else if ((m = RxDashEp.Match(work)).Success)
            {
                badge = "E" + int.Parse(m.Groups[1].Value).ToString("00");
                work = RemoveAt(work, m);
            }
            else if ((m = RxBracketEp.Match(work)).Success)
            {
                int n = int.Parse(m.Groups[1].Value);
                if (n > 0 && n <= 999 && n != 480 && n != 720)
                {
                    badge = "E" + n.ToString("00");
                    work = RemoveAt(work, m);
                }
            }

            work = RxLeadGroup.Replace(work, " ");
            work = RxTechTags.Replace(work, " ");
            work = RxBareTech.Replace(work, " ");
            if (!stem.Contains(" ") && stem.Count(c => c == '.') >= 2) work = work.Replace('.', ' ');
            work = work.Replace('_', ' ');
            work = Regex.Replace(work, @"\s{2,}", " ").Trim(' ', '-', '.', '_');

            return (badge, string.IsNullOrWhiteSpace(work) ? stem.Trim() : work);
        }

        static string RemoveAt(string s, Match m) => s.Substring(0, m.Index) + " " + s.Substring(m.Index + m.Length);
    }

    // Up Next playback queue: auto-populates sibling videos in natural alphanumeric order, preserves dropped extras,
    // caches durations/thumbnails, supports removal, and gives Next/Previous playback order.
    sealed class UpNextQueue
    {
        public readonly List<QueueItem> Items = new List<QueueItem>();
        readonly List<string> extraPaths = new List<string>();
        readonly HashSet<string> removedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string baseFolder;

        public string CurrentPath { get; private set; }

        public void Sync(string currentPath, IEnumerable<string> folderFilesOverride = null)
        {
            CurrentPath = currentPath;
            if (folderFilesOverride == null && !string.IsNullOrEmpty(currentPath))
            {
                try { baseFolder = Path.GetDirectoryName(currentPath); }
                catch { baseFolder = null; }
            }
            Rebuild(currentPath, folderFilesOverride, null);
        }

        public void Rescan(IEnumerable<string> folderFilesOverride = null, Func<string, bool> existsCheck = null)
        {
            string dir = !string.IsNullOrEmpty(baseFolder) ? baseFolder : null;
            if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(CurrentPath))
            {
                try { dir = Path.GetDirectoryName(CurrentPath); }
                catch { dir = null; }
            }
            if (folderFilesOverride == null && string.IsNullOrEmpty(dir) && extraPaths.Count == 0) return;

            var check = existsCheck ?? (folderFilesOverride == null ? (Func<string, bool>)File.Exists : null);
            if (check != null)
            {
                extraPaths.RemoveAll(ex => !string.Equals(ex, CurrentPath, StringComparison.OrdinalIgnoreCase) && !check(ex));
            }
            Rebuild(CurrentPath, folderFilesOverride, dir);
        }

        void Rebuild(string currentPath, IEnumerable<string> folderFilesOverride, string folderOverride)
        {
            var oldByPath = new Dictionary<string, QueueItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in Items)
                if (!string.IsNullOrEmpty(it.Path) && !oldByPath.ContainsKey(it.Path))
                    oldByPath[it.Path] = it;

            var candidates = new List<string>();
            string dir = folderOverride;
            if (string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(currentPath))
            {
                try { dir = Path.GetDirectoryName(currentPath); }
                catch { dir = null; }
            }

            if (folderFilesOverride != null || !string.IsNullOrEmpty(dir))
            {
                IEnumerable<string> raw = folderFilesOverride;
                if (raw == null)
                {
                    try { raw = !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? Directory.EnumerateFiles(dir) : new string[0]; }
                    catch { raw = new string[0]; }
                }
                candidates.AddRange(FolderList.Sorted(raw));
            }

            if (!string.IsNullOrEmpty(currentPath) && !candidates.Any(p => string.Equals(p, currentPath, StringComparison.OrdinalIgnoreCase)))
                candidates.Add(currentPath);

            foreach (var ex in extraPaths)
                if (!string.IsNullOrEmpty(ex) && !candidates.Any(p => string.Equals(p, ex, StringComparison.OrdinalIgnoreCase)))
                    candidates.Add(ex);

            Items.Clear();
            foreach (var p in candidates)
            {
                bool isCur = !string.IsNullOrEmpty(currentPath) && string.Equals(p, currentPath, StringComparison.OrdinalIgnoreCase);
                if (!isCur && removedPaths.Contains(p)) continue;
                var parsed = EpisodeParser.Parse(p);
                oldByPath.TryGetValue(p, out var prev);
                Items.Add(new QueueItem
                {
                    Path = p,
                    Title = parsed.CleanTitle,
                    Badge = parsed.Badge,
                    Duration = prev?.Duration ?? 0,
                    Thumbnail = prev?.Thumbnail,
                    Watched = prev?.Watched ?? false,
                    IsCurrent = isCur,
                });
            }
        }

        public void Enqueue(IEnumerable<string> paths)
        {
            if (paths == null) return;
            foreach (var p in paths)
            {
                if (string.IsNullOrEmpty(p) || !FolderList.IsVideo(p)) continue;
                removedPaths.Remove(p);
                if (!extraPaths.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)))
                    extraPaths.Add(p);
            }
            Rebuild(CurrentPath, null, baseFolder);
        }

        public void SetCurrent(string currentPath, double duration = 0)
        {
            if (!string.IsNullOrEmpty(currentPath)) removedPaths.Remove(currentPath);
            bool alreadyInQueue = !string.IsNullOrEmpty(currentPath) &&
                Items.Any(i => string.Equals(i.Path, currentPath, StringComparison.OrdinalIgnoreCase));
            if (Items.Count == 0 || !alreadyInQueue)
                Sync(currentPath);
            else
            {
                CurrentPath = currentPath;
                foreach (var it in Items) it.IsCurrent = string.Equals(it.Path, currentPath, StringComparison.OrdinalIgnoreCase);
            }
            if (duration > 0) UpdateMetadata(currentPath, duration, null);
        }

        public bool Remove(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int idx = Items.FindIndex(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            Items.RemoveAt(idx);
            extraPaths.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
            removedPaths.Add(path);
            return true;
        }

        public void UpdateMetadata(string path, double duration, Image thumb)
        {
            if (string.IsNullOrEmpty(path)) return;
            var it = Items.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (it == null) return;
            if (duration > 0) it.Duration = duration;
            if (thumb != null) it.Thumbnail = thumb;
        }

        public QueueItem Next(string fromPath = null) => Step(fromPath ?? CurrentPath, +1);
        public QueueItem Previous(string fromPath = null) => Step(fromPath ?? CurrentPath, -1);

        QueueItem Step(string fromPath, int dir)
        {
            if (Items.Count == 0 || string.IsNullOrEmpty(fromPath)) return null;
            int idx = Items.FindIndex(x => string.Equals(x.Path, fromPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return dir > 0 ? Items.FirstOrDefault() : null;
            int target = idx + dir;
            return target >= 0 && target < Items.Count ? Items[target] : null;
        }
    }
}
