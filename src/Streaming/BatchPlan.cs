using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Blend
{
    // one file inside a torrent, as TorrServer or a debrid service lists it
    sealed class BatchFile
    {
        public int Id;
        public string Path;        // inside the torrent, either slash
        public string FileName;
        public long Size;
    }

    sealed class BatchEpisode
    {
        public BatchFile File;
        public string Label;       // "Ep 01", "S02E03", or the clean name
        public int Season;         // 0 when the name has none
        public int Episode;        // 0 when the name has no number
        public bool IsExtra;       // openings, endings, trailers: unchecked at first
        public bool Checked;
        public List<BatchFile> Subtitles = new List<BatchFile>();
    }

    // what the episode picker hands to the player
    sealed class BatchPick
    {
        public string FolderName;               // the folder under Downloads
        public TorrInfo Torrent;                // P2P
        public DebridTorrent Debrid;            // or a debrid torrent
        public List<BatchEpisode> Episodes;     // the chosen ones, in episode order
        public BatchEpisode Play;               // null: download only
    }

    // The pure rules behind the season-pack picker: which files count, their order, what is ticked, and what gets saved.
    // Only video and subtitle files ever leave this class; everything else in a torrent is ignored.
    static class BatchPlan
    {
        static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".mkv", ".mp4", ".webm", ".avi", ".mov", ".m4v" };
        static readonly HashSet<string> SubtitleExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".ass", ".srt", ".vtt" };
        // a debrid link that ends like this is not the file that was asked for
        static readonly HashSet<string> BadLinkExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".rar", ".zip", ".7z", ".iso", ".exe", ".msi", ".scr", ".bat", ".cmd", ".com", ".lnk", ".js", ".vbs", ".ps1", ".jar" };

        // PV and CM only in capitals, so "5 cm" in a title is not an advert
        static readonly Regex RxExtra = new Regex(@"(?<![A-Za-z])(?:(?i:NCOP|NCED|Previews?|Extras)|PV|CM)(?:\d{0,3}v\d)?(?![A-Za-z])", RegexOptions.Compiled);
        static readonly Regex RxBracketed = new Regex(@"\[[^\]]*\]|\([^\)]*\)", RegexOptions.Compiled);
        static readonly Regex RxLeadNumber = new Regex(@"^\s*(\d{1,3})(?:v\d)?(?=$|\s*[\.\-_]\s|\s*$)", RegexOptions.Compiled);
        static readonly Regex RxTailNumber = new Regex(@"[\s_](\d{1,3})(?:v\d)?\s*$", RegexOptions.Compiled);
        static readonly Regex RxManyEpisodes = new Regex(@"\bbatch\b|\bcomplete\b|\bseason\b|\bS\d{1,2}\b|\d{1,3}\s*~\s*\d{1,3}|\b\d{2,3}\s*-\s*\d{2,3}\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string Extension(string name)
        {
            string n = name ?? "";
            int slash = Math.Max(n.LastIndexOf('/'), n.LastIndexOf('\\'));
            int dot = n.LastIndexOf('.');
            return dot > slash ? n.Substring(dot) : "";
        }

        static string Leaf(string path)
        {
            string n = (path ?? "").Replace('\\', '/').TrimEnd('/');
            return n.Substring(n.LastIndexOf('/') + 1);
        }

        static string Stem(string name)
        {
            string leaf = Leaf(name);
            return leaf.Substring(0, leaf.Length - Extension(leaf).Length);
        }

        public static bool IsVideo(string name) => VideoExts.Contains(Extension(name));
        public static bool IsSubtitle(string name) => SubtitleExts.Contains(Extension(name));
        public static bool IsAllowed(string name) => IsVideo(name) || IsSubtitle(name);

        public static bool IsSafeLink(string url)
        {
            if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u)) return false;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
            return !BadLinkExts.Contains(Extension(Uri.UnescapeDataString(u.AbsolutePath)));
        }

        public static List<BatchFile> Files(TorrInfo info) =>
            info == null ? new List<BatchFile>() : info.VideoFiles.Concat(info.SubtitleFiles)
                .Select(f => new BatchFile { Id = f.Id, Path = f.Path, FileName = f.FileName, Size = f.Length }).ToList();

        public static List<BatchFile> Files(DebridTorrent torrent) =>
            torrent == null ? new List<BatchFile>() : torrent.VideoFiles.Concat(torrent.SubtitleFiles)
                .Select(f => new BatchFile { Id = f.Id, Path = f.Path, FileName = f.FileName, Size = f.SizeBytes }).ToList();

        // the folders a file sits in, inside the torrent
        static string[] Folders(BatchFile f)
        {
            var parts = (f.Path ?? "").Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length <= 1 ? new string[0] : parts.Take(parts.Length - 1).ToArray();
        }

        // how many leading folders every video shares: the pack's own name, which often says "+ Extras" and must not count
        static int SharedDepth(List<BatchFile> videos)
        {
            if (videos.Count == 0) return 0;
            var first = Folders(videos[0]);
            int depth = first.Length;
            foreach (var v in videos)
            {
                var other = Folders(v);
                int i = 0;
                while (i < depth && i < other.Length && string.Equals(first[i], other[i], StringComparison.OrdinalIgnoreCase)) i++;
                depth = i;
            }
            return depth;
        }

        public static bool IsExtraName(string fileName, IEnumerable<string> subFolders = null)
        {
            if (RxExtra.IsMatch(Stem(fileName))) return true;
            return subFolders != null && subFolders.Any(d => RxExtra.IsMatch(d) || string.Equals(d, "Extra", StringComparison.OrdinalIgnoreCase));
        }

        public static (int Season, int Episode) Numbers(string fileName)
        {
            // EpisodeParser reads it as a Windows file name, so characters Windows refuses become spaces first
            var bad = System.IO.Path.GetInvalidFileNameChars();
            string leaf = new string(Leaf(fileName).Select(c => Array.IndexOf(bad, c) >= 0 ? ' ' : c).ToArray());
            string badge = EpisodeParser.Parse(leaf).Badge;
            if (!string.IsNullOrEmpty(badge))
            {
                int e = badge.IndexOf('E');
                int season = e > 1 ? int.Parse(badge.Substring(1, e - 1), CultureInfo.InvariantCulture) : 0;
                return (season, int.Parse(badge.Substring(e + 1), CultureInfo.InvariantCulture));
            }
            string bare = RxBracketed.Replace(Stem(leaf), " ").Trim();
            var m = RxLeadNumber.Match(bare);
            if (!m.Success) m = RxTailNumber.Match(bare);
            return (0, m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0);
        }

        // videos in natural episode order, extras last and unticked, each with the subtitle files that belong to it
        public static List<BatchEpisode> Build(IEnumerable<BatchFile> files)
        {
            var all = (files ?? Enumerable.Empty<BatchFile>()).Where(f => f != null && IsAllowed(f.FileName)).ToList();
            var videos = all.Where(f => IsVideo(f.FileName)).ToList();
            int shared = SharedDepth(videos);
            var list = new List<BatchEpisode>();
            foreach (var v in videos)
            {
                bool extra = IsExtraName(v.FileName, Folders(v).Skip(shared));
                var n = extra ? (Season: 0, Episode: 0) : Numbers(v.FileName);
                string label = n.Season > 0 ? "S" + n.Season.ToString("00", CultureInfo.InvariantCulture) + "E" + n.Episode.ToString("00", CultureInfo.InvariantCulture)
                    : n.Episode > 0 ? "Ep " + n.Episode.ToString("00", CultureInfo.InvariantCulture)
                    : extra ? "Extra" : "Video";
                list.Add(new BatchEpisode { File = v, Season = n.Season, Episode = n.Episode, IsExtra = extra, Label = label });
            }
            // a pack where everything looks like an extra (a show really called "Extras") is just a pack
            if (list.Count > 0 && list.All(e => e.IsExtra))
                foreach (var e in list)
                {
                    e.IsExtra = false;
                    var n = Numbers(e.File.FileName);
                    e.Season = n.Season; e.Episode = n.Episode;
                    e.Label = n.Episode > 0 ? "Ep " + n.Episode.ToString("00", CultureInfo.InvariantCulture) : "Video";
                }

            list.Sort((a, b) =>
            {
                int c = a.IsExtra.CompareTo(b.IsExtra);
                if (c == 0) c = a.Season.CompareTo(b.Season);
                if (c == 0) c = FolderList.Compare(string.Join(" ", Folders(a.File)), string.Join(" ", Folders(b.File)));
                if (c == 0) c = (a.Episode == 0 ? int.MaxValue : a.Episode).CompareTo(b.Episode == 0 ? int.MaxValue : b.Episode);
                return c != 0 ? c : FolderList.Compare(a.File.FileName, b.File.FileName);
            });

            foreach (var sub in all.Where(f => IsSubtitle(f.FileName)))
                OwnerOf(sub, list)?.Subtitles.Add(sub);
            SelectAll(list);
            return list;
        }

        static BatchEpisode OwnerOf(BatchFile sub, List<BatchEpisode> episodes)
        {
            string stem = Stem(sub.FileName);
            // "Show - 01.en.ass" belongs to "Show - 01.mkv"
            var byName = episodes.Where(e =>
                {
                    string v = Stem(e.File.FileName);
                    return stem.StartsWith(v, StringComparison.OrdinalIgnoreCase) &&
                           (stem.Length == v.Length || ". _-[(".IndexOf(stem[v.Length]) >= 0);
                })
                .OrderByDescending(e => Stem(e.File.FileName).Length).ToList();
            if (byName.Count > 0)
            {
                string folder = string.Join("/", Folders(sub));
                return byName.FirstOrDefault(e => string.Equals(string.Join("/", Folders(e.File)), folder, StringComparison.OrdinalIgnoreCase)) ?? byName[0];
            }
            if (IsExtraName(sub.FileName)) return null;
            var n = Numbers(sub.FileName);
            if (n.Episode == 0) return null;
            var byNumber = episodes.Where(e => !e.IsExtra && e.Episode == n.Episode && (n.Season == 0 || e.Season == 0 || e.Season == n.Season)).ToList();
            return byNumber.Count == 1 ? byNumber[0] : null;
        }

        // ---------------------------------------------------------------- ticking
        public static void SelectAll(IList<BatchEpisode> list)
        {
            foreach (var e in list) e.Checked = !e.IsExtra;
        }

        public static void Clear(IList<BatchEpisode> list)
        {
            foreach (var e in list) e.Checked = false;
        }

        public static void SelectFrom(IList<BatchEpisode> list, int episode)
        {
            foreach (var e in list) e.Checked = !e.IsExtra && e.Episode >= episode;
        }

        // Shift+Click: every row between the two takes the same tick
        public static void SelectRange(IList<BatchEpisode> list, int from, int to, bool on)
        {
            if (list.Count == 0) return;
            int a = Math.Max(0, Math.Min(from, to)), b = Math.Min(list.Count - 1, Math.Max(from, to));
            for (int i = a; i <= b; i++) list[i].Checked = on;
        }

        // ---------------------------------------------------------------- saving
        // every chosen episode in order, its subtitles just before it, so a finished video already has them beside it
        public static List<(BatchFile File, string SaveName)> DownloadList(IEnumerable<BatchEpisode> episodes)
        {
            var list = new List<(BatchFile File, string SaveName)>();
            foreach (var e in episodes ?? Enumerable.Empty<BatchEpisode>())
            {
                if (e?.File == null || !IsVideo(e.File.FileName)) continue;
                string video = Stem(e.File.FileName);
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var sub in e.Subtitles.Where(x => IsSubtitle(x.FileName)))
                {
                    // the player only picks up a subtitle whose name starts with the video's
                    string name = Leaf(sub.FileName);
                    if (!name.StartsWith(video, StringComparison.OrdinalIgnoreCase)) name = video + "." + name;
                    if (used.Contains(name))
                    {
                        var dirs = Folders(sub);
                        name = video + "." + (dirs.Length > 0 ? dirs[dirs.Length - 1] : sub.Id.ToString(CultureInfo.InvariantCulture)) + Extension(sub.FileName);
                    }
                    used.Add(name);
                    list.Add((sub, name));
                }
                list.Add((e.File, Leaf(e.File.FileName)));
            }
            return list;
        }

        public static string SafeFolder(string title, string fallback = null)
        {
            foreach (var raw in new[] { title, fallback })
            {
                string t = IsVideo(raw) ? Stem(raw) : raw;
                string clean = DownloadManager.SanitizeFolderName(t);
                if (clean.Length > 0) return clean;
            }
            return "Season pack";
        }

        // a release named after one episode downloads straight away; anything else is asked for its file list first
        public static bool LooksLikeSingleEpisode(string title)
        {
            if (string.IsNullOrWhiteSpace(title) || RxManyEpisodes.IsMatch(title)) return false;
            var bad = System.IO.Path.GetInvalidFileNameChars();
            string name = new string(title.Select(c => Array.IndexOf(bad, c) >= 0 ? ' ' : c).ToArray());
            return !string.IsNullOrEmpty(EpisodeParser.Parse(IsVideo(name) ? name : name + ".mkv").Badge);
        }
    }
}
