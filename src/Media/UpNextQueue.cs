using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    enum QueueOrder
    {
        Auto,
        NameAsc,
        NameDesc,
        CreatedAsc,
        CreatedDesc,
        ModifiedAsc,
        ModifiedDesc,
    }

    enum RepeatMode
    {
        Off,
        All,
        One,
    }

    static class QueueMeta
    {
        public static readonly QueueOrder[] AllOrders =
        {
            QueueOrder.Auto,
            QueueOrder.NameAsc,
            QueueOrder.NameDesc,
            QueueOrder.CreatedAsc,
            QueueOrder.CreatedDesc,
            QueueOrder.ModifiedAsc,
            QueueOrder.ModifiedDesc,
        };

        public static string OrderName(QueueOrder o)
        {
            switch (o)
            {
                case QueueOrder.NameAsc: return "name-asc";
                case QueueOrder.NameDesc: return "name-desc";
                case QueueOrder.CreatedAsc: return "created-asc";
                case QueueOrder.CreatedDesc: return "created-desc";
                case QueueOrder.ModifiedAsc: return "modified-asc";
                case QueueOrder.ModifiedDesc: return "modified-desc";
                default: return "auto";
            }
        }

        public static QueueOrder ParseOrder(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "name-asc": return QueueOrder.NameAsc;
                case "name-desc": return QueueOrder.NameDesc;
                case "created-asc": return QueueOrder.CreatedAsc;
                case "created-desc": return QueueOrder.CreatedDesc;
                case "modified-asc": return QueueOrder.ModifiedAsc;
                case "modified-desc": return QueueOrder.ModifiedDesc;
                default: return QueueOrder.Auto;
            }
        }

        public static string OrderLabel(QueueOrder o)
        {
            switch (o)
            {
                case QueueOrder.NameAsc: return "Name A to Z";
                case QueueOrder.NameDesc: return "Name Z to A";
                case QueueOrder.CreatedAsc: return "Date created (oldest first)";
                case QueueOrder.CreatedDesc: return "Date created (newest first)";
                case QueueOrder.ModifiedAsc: return "Date modified (oldest first)";
                case QueueOrder.ModifiedDesc: return "Date modified (newest first)";
                default: return "Auto";
            }
        }

        public static string OrderShort(QueueOrder o)
        {
            switch (o)
            {
                case QueueOrder.NameAsc: return "Name A-Z";
                case QueueOrder.NameDesc: return "Name Z-A";
                case QueueOrder.CreatedAsc: return "Created (oldest)";
                case QueueOrder.CreatedDesc: return "Created (newest)";
                case QueueOrder.ModifiedAsc: return "Modified (oldest)";
                case QueueOrder.ModifiedDesc: return "Modified (newest)";
                default: return "Auto";
            }
        }

        public static string RepeatName(RepeatMode r)
        {
            switch (r)
            {
                case RepeatMode.All: return "all";
                case RepeatMode.One: return "one";
                default: return "off";
            }
        }

        public static RepeatMode ParseRepeat(string s)
        {
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "all": return RepeatMode.All;
                case "one": return RepeatMode.One;
                default: return RepeatMode.Off;
            }
        }

        public static string RepeatLabel(RepeatMode r)
        {
            switch (r)
            {
                case RepeatMode.All: return "Repeat all";
                case RepeatMode.One: return "Repeat one";
                default: return "Repeat off";
            }
        }
    }

    sealed class QueueItem
    {
        public string Path;
        public string Title;
        public string Badge;
        public string VirtualFileName;
        public string SortKey;       // a stream row's full path inside its torrent: seasons sort before episode names
        public int StreamFileId;
        public double Duration;
        public Image Thumbnail;
        public bool IsCurrent;
        public bool Watched;
        public DateTime CreatedUtc;
        public DateTime ModifiedUtc;
        public bool DatesLoaded;
        public bool IsNextSeason;    // the first video of the following season's folder, always the last row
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
        bool cleared;

        public string CurrentPath { get; private set; }
        public bool IsStreamMode { get; private set; }
        public QueueOrder Order { get; private set; } = QueueOrder.Auto;
        public bool Shuffle { get; private set; }
        public RepeatMode Repeat { get; private set; } = RepeatMode.Off;
        public Random Rng { get; set; } = new Random();
        public Func<string, (DateTime CreatedUtc, DateTime ModifiedUtc)> DateProvider { get; set; }
        public int Version { get; private set; }     // goes up whenever the list or its order changes

        public static bool IsUrl(string path) => !string.IsNullOrEmpty(path) && path.IndexOf("://", StringComparison.Ordinal) > 0;

        // folder listings use backslashes and no dot segments: a path from a command line must match them
        public static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path) || IsUrl(path) || path.Length < 3 || path[1] != ':') return path;
            if (path.IndexOf('/') < 0 && !path.Contains("\\.\\") && !path.Contains("\\..\\")) return path;
            try { return Path.GetFullPath(path); }
            catch { return path; }
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ---- next season: the first video of the following season's subfolder, found off the UI thread (it may be a network drive)
        public Func<string, string> NextSeasonLookup { get; set; }     // off until the player sets FolderList.NextSeasonFirst
        public Task NextSeasonTask { get; private set; } = Task.CompletedTask;     // tests wait on it
        readonly Dictionary<string, string> nextSeason = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // base folder -> first video, or null
        string nextSeasonPending;
        int nextSeasonGen;

        // after every rebuild: the cached row goes back as the last one, or the lookup starts
        void AttachNextSeason()
        {
            Items.RemoveAll(x => x.IsNextSeason);
            string folder = baseFolder;
            if (IsStreamMode || string.IsNullOrEmpty(folder) || NextSeasonLookup == null) return;
            if (nextSeason.TryGetValue(folder, out string path)) { AddNextSeasonRow(path); return; }
            if (Same(nextSeasonPending, folder)) return;
            nextSeasonPending = folder;
            int gen = nextSeasonGen;
            var ctx = SynchronizationContext.Current;
            var lookup = NextSeasonLookup;
            NextSeasonTask = Task.Run(() => { try { return lookup(folder); } catch { return null; } })
                .ContinueWith(t =>
                {
                    string found = t.Status == TaskStatus.RanToCompletion ? t.Result : null;
                    if (ctx != null) ctx.Post(_ => NextSeasonFound(folder, gen, found), null);
                    else NextSeasonFound(folder, gen, found);
                });
        }

        void NextSeasonFound(string folder, int gen, string path)
        {
            if (gen != nextSeasonGen) return;          // the video was closed, or a stream took over, since
            if (Same(nextSeasonPending, folder)) nextSeasonPending = null;
            nextSeason[folder] = path;
            if (IsStreamMode || cleared || !Same(baseFolder, folder)) return;
            if (AddNextSeasonRow(path)) Version++;
        }

        bool AddNextSeasonRow(string path)
        {
            if (string.IsNullOrEmpty(path) || removedPaths.Contains(path) || Items.Any(x => Same(x.Path, path))) return false;
            var parsed = EpisodeParser.Parse(path);
            Items.Add(new QueueItem { Path = path, Title = parsed.CleanTitle, Badge = parsed.Badge, IsNextSeason = true, DatesLoaded = true });
            return true;
        }

        // sorting and shuffling move the normal rows only; the next-season row stays last
        void KeepNextSeasonLast(Action sort)
        {
            var hop = Items.Where(x => x.IsNextSeason).ToList();
            if (hop.Count == 0) { sort(); return; }
            Items.RemoveAll(x => x.IsNextSeason);
            sort();
            Items.AddRange(hop);
        }

        public void Sync(string currentPath, IEnumerable<string> folderFilesOverride = null)
        {
            currentPath = NormalizePath(currentPath);
            IsStreamMode = false;
            CurrentPath = currentPath;
            cleared = false;
            if (!string.IsNullOrEmpty(currentPath))
            {
                try { baseFolder = Path.GetDirectoryName(currentPath); }
                catch { baseFolder = null; }
            }
            Rebuild(currentPath, folderFilesOverride, null);
        }

        // a stream with no file list of its own (a direct link): the queue is that one video
        public void SyncSingleStream(string url, string displayName) =>
            SyncStream(url, new[] { (url, string.IsNullOrWhiteSpace(displayName) ? url : displayName.Trim(), 0) });

        // a stream's name is free text or a URL: make it safe for the file name parser
        static string ParsableName(string name)
        {
            string n = name ?? "";
            if (IsUrl(n))
            {
                try { n = Uri.UnescapeDataString(new Uri(n).Segments.Last().Trim('/')); }
                catch { }
            }
            var bad = Path.GetInvalidFileNameChars();
            n = new string(n.Select(c => Array.IndexOf(bad, c) >= 0 ? ' ' : c).ToArray()).Trim();
            return FolderList.IsVideo(n) ? n : n + ".mkv";
        }

        public void SyncStream(string currentUrl, IEnumerable<(string Url, string FileName, int FileId)> streamFiles) =>
            SyncStream(currentUrl, streamFiles?.Select(f => (f.Url, f.FileName, f.FileId, (string)null)));

        public void SyncStream(string currentUrl, IEnumerable<(string Url, string FileName, int FileId, string SortKey)> streamFiles)
        {
            IsStreamMode = true;
            baseFolder = null;
            cleared = false;
            nextSeasonGen++;
            extraPaths.Clear();
            removedPaths.Clear();
            CurrentPath = currentUrl;
            Items.Clear();
            if (streamFiles != null)
            {
                foreach (var f in streamFiles)
                {
                    if (string.IsNullOrEmpty(f.Url)) continue;
                    var parsed = EpisodeParser.Parse(ParsableName(f.FileName ?? f.Url));
                    Items.Add(new QueueItem
                    {
                        Path = f.Url,
                        VirtualFileName = f.FileName,
                        StreamFileId = f.FileId,
                        SortKey = string.IsNullOrWhiteSpace(f.SortKey) ? null : f.SortKey.Replace('\\', '/'),
                        Title = parsed.CleanTitle,
                        Badge = parsed.Badge,
                        IsCurrent = !string.IsNullOrEmpty(currentUrl) && string.Equals(f.Url, currentUrl, StringComparison.OrdinalIgnoreCase),
                        DatesLoaded = true,
                    });
                }
            }
            if (Shuffle) ApplyShuffle();
            else ApplyOrder();
            Version++;
        }

        // new files may have landed beside the one playing (a download finishing): look again before calling it the end
        public void Refresh()
        {
            if (IsStreamMode || cleared || string.IsNullOrEmpty(baseFolder) || !Directory.Exists(baseFolder)) return;
            Rescan();
        }

        public void Rescan(IEnumerable<string> folderFilesOverride = null, Func<string, bool> existsCheck = null)
        {
            if (IsStreamMode) return;
            if (cleared && Items.Count == 0 && extraPaths.Count == 0) return;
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

        (DateTime CreatedUtc, DateTime ModifiedUtc) ReadDates(string path)
        {
            if (DateProvider != null) return DateProvider(path);
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return (File.GetCreationTimeUtc(path), File.GetLastWriteTimeUtc(path));
            }
            catch { }
            return (DateTime.MinValue, DateTime.MinValue);
        }

        void Rebuild(string currentPath, IEnumerable<string> folderFilesOverride, string folderOverride)
        {
            var oldByPath = new Dictionary<string, QueueItem>(StringComparer.OrdinalIgnoreCase);
            var oldOrder = new List<string>(Items.Count);
            foreach (var it in Items)
                if (!string.IsNullOrEmpty(it.Path) && !oldByPath.ContainsKey(it.Path))
                {
                    oldByPath[it.Path] = it;
                    oldOrder.Add(it.Path);
                }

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
                    try { raw = !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? Directory.GetFiles(dir) : new string[0]; }
                    catch { raw = new string[0]; }
                }
                candidates.AddRange(FolderList.Sorted(raw));
            }

            if (!string.IsNullOrEmpty(currentPath) && !candidates.Any(p => string.Equals(p, currentPath, StringComparison.OrdinalIgnoreCase)))
                candidates.Add(currentPath);

            foreach (var ex in extraPaths)
                if (!string.IsNullOrEmpty(ex) && !candidates.Any(p => string.Equals(p, ex, StringComparison.OrdinalIgnoreCase)))
                    candidates.Add(ex);

            var built = new List<QueueItem>();
            foreach (var p in candidates)
            {
                bool isCur = !string.IsNullOrEmpty(currentPath) && string.Equals(p, currentPath, StringComparison.OrdinalIgnoreCase);
                if (!isCur && removedPaths.Contains(p)) continue;
                var parsed = EpisodeParser.Parse(p);
                oldByPath.TryGetValue(p, out var prev);
                DateTime created, modified;
                if (prev != null && prev.DatesLoaded)
                {
                    created = prev.CreatedUtc;
                    modified = prev.ModifiedUtc;
                }
                else
                {
                    var d = ReadDates(p);
                    created = d.CreatedUtc;
                    modified = d.ModifiedUtc;
                }
                built.Add(new QueueItem
                {
                    Path = p,
                    Title = parsed.CleanTitle,
                    Badge = parsed.Badge,
                    Duration = prev?.Duration ?? 0,
                    Thumbnail = prev?.Thumbnail,
                    Watched = prev?.Watched ?? false,
                    IsCurrent = isCur,
                    CreatedUtc = created,
                    ModifiedUtc = modified,
                    DatesLoaded = true,
                });
            }

            Items.Clear();
            Items.AddRange(built);
            if (Shuffle)
            {
                if (oldOrder.Count > 0) PreserveShuffleOnRebuild(oldOrder);
                else ApplyShuffle();
            }
            else
            {
                ApplyOrder();
            }
            AttachNextSeason();
            Version++;
        }

        void PreserveShuffleOnRebuild(List<string> oldOrder)
        {
            var byPath = new Dictionary<string, QueueItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in Items) byPath[it.Path] = it;

            var kept = new List<QueueItem>(Items.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in oldOrder)
            {
                if (byPath.TryGetValue(p, out var it))
                {
                    kept.Add(it);
                    seen.Add(p);
                }
            }
            var added = Items.Where(x => !seen.Contains(x.Path)).ToList();
            ShuffleList(added);
            kept.AddRange(added);
            Items.Clear();
            Items.AddRange(kept);
        }

        void ShuffleList(List<QueueItem> list)
        {
            var r = Rng ?? new Random();
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = r.Next(i + 1);
                var tmp = list[i];
                list[i] = list[j];
                list[j] = tmp;
            }
        }

        void ApplyShuffle() => KeepNextSeasonLast(ShuffleNormalRows);

        void ShuffleNormalRows()
        {
            if (Items.Count <= 1) return;
            QueueItem cur = null;
            var rest = new List<QueueItem>(Items.Count);
            foreach (var it in Items)
            {
                if (it.IsCurrent && cur == null) cur = it;
                else rest.Add(it);
            }
            ShuffleList(rest);
            Items.Clear();
            if (cur != null) Items.Add(cur);
            Items.AddRange(rest);
        }

        void ApplyOrder() => KeepNextSeasonLast(SortNormalRows);

        void SortNormalRows()
        {
            if (Items.Count <= 1) return;
            // Ensure dates are loaded once if a date sort is active
            if (Order == QueueOrder.CreatedAsc || Order == QueueOrder.CreatedDesc ||
                Order == QueueOrder.ModifiedAsc || Order == QueueOrder.ModifiedDesc)
            {
                foreach (var it in Items)
                {
                    if (!it.DatesLoaded)
                    {
                        var d = ReadDates(it.Path);
                        it.CreatedUtc = d.CreatedUtc;
                        it.ModifiedUtc = d.ModifiedUtc;
                        it.DatesLoaded = true;
                    }
                }
            }
            Items.Sort(CompareItems);
        }

        static string SortName(QueueItem it) =>
            !string.IsNullOrEmpty(it.SortKey) ? it.SortKey
            : !string.IsNullOrEmpty(it.VirtualFileName) ? it.VirtualFileName
            : (Path.GetFileName(it.Path ?? "") ?? "");

        int CompareItems(QueueItem a, QueueItem b)
        {
            string fa = SortName(a);
            string fb = SortName(b);
            int c = 0;
            switch (Order)
            {
                case QueueOrder.NameAsc:
                    c = string.Compare(fa, fb, StringComparison.OrdinalIgnoreCase);
                    break;
                case QueueOrder.NameDesc:
                    c = string.Compare(fb, fa, StringComparison.OrdinalIgnoreCase);
                    break;
                case QueueOrder.CreatedAsc:
                    c = a.CreatedUtc.CompareTo(b.CreatedUtc);
                    break;
                case QueueOrder.CreatedDesc:
                    c = b.CreatedUtc.CompareTo(a.CreatedUtc);
                    break;
                case QueueOrder.ModifiedAsc:
                    c = a.ModifiedUtc.CompareTo(b.ModifiedUtc);
                    break;
                case QueueOrder.ModifiedDesc:
                    c = b.ModifiedUtc.CompareTo(a.ModifiedUtc);
                    break;
                case QueueOrder.Auto:
                default:
                    c = FolderList.Compare(fa, fb);
                    break;
            }
            if (c != 0) return c;
            // Ties always fall back to Auto natural order so episodes never jumble
            int nat = FolderList.Compare(fa, fb);
            if (nat != 0) return nat;
            return string.Compare(a.Path ?? "", b.Path ?? "", StringComparison.OrdinalIgnoreCase);
        }

        public void SetOrder(QueueOrder order)
        {
            if (Order == order) return;
            Order = order;
            if (!Shuffle) ApplyOrder();
            Version++;
        }

        public void SetShuffle(bool on)
        {
            if (Shuffle == on) return;
            Shuffle = on;
            if (Shuffle) ApplyShuffle();
            else ApplyOrder();
            Version++;
        }

        public void SetRepeat(RepeatMode mode) => Repeat = mode;

        public RepeatMode CycleRepeat()
        {
            Repeat = Repeat == RepeatMode.Off ? RepeatMode.All : Repeat == RepeatMode.All ? RepeatMode.One : RepeatMode.Off;
            return Repeat;
        }

        public void Clear()
        {
            IsStreamMode = false;
            Items.Clear();
            extraPaths.Clear();
            removedPaths.Clear();
            cleared = true;
            Version++;
        }

        // the video was closed (not the Clear button): forget everything, so opening it again fills the queue again
        public void Reset()
        {
            Clear();
            cleared = false;
            CurrentPath = null;
            baseFolder = null;
            nextSeason.Clear();
            nextSeasonPending = null;
            nextSeasonGen++;
        }

        public void Enqueue(IEnumerable<string> paths)
        {
            if (paths == null) return;
            cleared = false;
            foreach (var raw in paths)
            {
                string p = NormalizePath(raw);
                if (string.IsNullOrEmpty(p) || !FolderList.IsVideo(p)) continue;
                removedPaths.Remove(p);
                if (!extraPaths.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase)))
                    extraPaths.Add(p);
            }
            Rebuild(CurrentPath, null, baseFolder);
        }

        public void SetCurrent(string currentPath, double duration = 0)
        {
            currentPath = NormalizePath(currentPath);
            bool alreadyInQueue = !string.IsNullOrEmpty(currentPath) && Items.Any(i => Same(i.Path, currentPath));
            if (IsStreamMode && (alreadyInQueue || string.IsNullOrEmpty(currentPath)))
                Mark(currentPath);
            else if (IsUrl(currentPath) && !alreadyInQueue)
            {
                if (IsStreamMode && Items.Count > 1) Log.Note("queue: " + Items.Count + " stream rows replaced by one, the playing path is not a row");
                SyncSingleStream(currentPath, null);
            }
            else
            {
                if (!string.IsNullOrEmpty(currentPath)) removedPaths.Remove(currentPath);
                if (!IsStreamMode && cleared && Same(CurrentPath, currentPath)) return;
                // still in stream mode here means a local file opened after a stream; no base folder means only dropped files so far
                // the next-season row is in the list but belongs to another folder: playing it moves the queue there
                bool intoNextSeason = Items.Any(i => i.IsNextSeason && Same(i.Path, currentPath));
                if (IsStreamMode || Items.Count == 0 || !alreadyInQueue || baseFolder == null || intoNextSeason) Sync(currentPath);
                else Mark(currentPath);
            }
            if (duration > 0) UpdateMetadata(currentPath, duration, null);
        }

        void Mark(string currentPath)
        {
            CurrentPath = currentPath;
            foreach (var it in Items) it.IsCurrent = Same(it.Path, currentPath);
        }

        public bool Remove(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int idx = Items.FindIndex(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return false;
            Items.RemoveAt(idx);
            extraPaths.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
            removedPaths.Add(path);
            Version++;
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

        // After an in-place Save (possibly with a new extension), point the existing queue item at the new file
        // and clear its stale thumbnail/duration/dates so nothing references the old file.
        public void ReplacePath(string oldPath, string newPath, double newDuration)
        {
            if (string.IsNullOrEmpty(oldPath) || string.IsNullOrEmpty(newPath)) return;
            bool wasRemoved = removedPaths.Remove(oldPath);
            removedPaths.Remove(newPath);
            if (wasRemoved) removedPaths.Add(newPath);
            Version++;
            if (string.Equals(CurrentPath, oldPath, StringComparison.OrdinalIgnoreCase))
                CurrentPath = newPath;
            for (int i = 0; i < extraPaths.Count; i++)
                if (string.Equals(extraPaths[i], oldPath, StringComparison.OrdinalIgnoreCase))
                    extraPaths[i] = newPath;

            var it = Items.FirstOrDefault(x => string.Equals(x.Path, oldPath, StringComparison.OrdinalIgnoreCase));
            if (it != null)
            {
                bool renamed = !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase);
                it.Path = newPath;
                if (renamed)
                {
                    var parsed = EpisodeParser.Parse(newPath);
                    it.Title = parsed.CleanTitle;
                    it.Badge = parsed.Badge;
                }
                if (newDuration > 0) it.Duration = newDuration;
                it.Thumbnail = null;
                it.DatesLoaded = false;
                if (renamed && !Shuffle) ApplyOrder();
            }
        }

        public QueueItem Next(string fromPath = null) => Step(fromPath ?? CurrentPath, +1, false);
        public QueueItem Previous(string fromPath = null) => Step(fromPath ?? CurrentPath, -1, false);
        public QueueItem ManualNext(string fromPath = null) => Step(fromPath ?? CurrentPath, +1, true);
        public QueueItem ManualPrevious(string fromPath = null) => Step(fromPath ?? CurrentPath, -1, true);

        QueueItem Step(string fromPath, int dir, bool manual)
        {
            fromPath = NormalizePath(fromPath);
            if (Items.Count == 0 || string.IsNullOrEmpty(fromPath)) return null;
            int idx = Items.FindIndex(x => string.Equals(x.Path, fromPath, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return dir > 0 ? Items.FirstOrDefault() : null;
            if (Repeat == RepeatMode.One && !manual) return Items[idx];
            int target = idx + dir;
            // Repeat all loops this folder: it never rolls on into the next season by itself
            bool intoNextSeason = target >= 0 && target < Items.Count && Items[target].IsNextSeason;
            if (target >= 0 && target < Items.Count && !(intoNextSeason && Repeat == RepeatMode.All && !manual)) return Items[target];
            if (Repeat == RepeatMode.All)
            {
                var loop = Items.Where(x => !x.IsNextSeason).ToList();
                if (loop.Count == 0) return null;
                return target < 0 ? loop[loop.Count - 1] : loop[0];
            }
            return null;
        }
    }
}
