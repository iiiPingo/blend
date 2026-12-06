using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Blend
{
    // Pure breadcrumb path navigation helper for the Downloads library view.
    sealed class DownloadsNav
    {
        readonly List<string> segments = new List<string>();

        public IReadOnlyList<string> Segments => segments;
        public bool IsRoot => segments.Count == 0;
        public string CurrentRelativePath => string.Join(Path.DirectorySeparatorChar.ToString(), segments);

        public void Push(string folderName)
        {
            string clean = (folderName ?? "").Trim();
            if (clean.Length == 0 || clean == "." || clean == ".." || clean.IndexOfAny(new[] { '\\', '/' }) >= 0)
                return;
            segments.Add(clean);
        }

        // -1 navigates to root ("Downloads"); 0..Segments.Count-1 trims deeper segments.
        public void NavigateTo(int segmentIndex)
        {
            if (segmentIndex < 0)
            {
                segments.Clear();
                return;
            }
            int keep = segmentIndex + 1;
            if (keep < segments.Count)
                segments.RemoveRange(keep, segments.Count - keep);
        }

        public bool GoBack()
        {
            if (segments.Count == 0) return false;
            segments.RemoveAt(segments.Count - 1);
            return true;
        }

        public void Reset() => segments.Clear();

        public List<string> BreadcrumbLabels()
        {
            var labels = new List<string>(segments.Count + 1) { "Downloads" };
            labels.AddRange(segments);
            return labels;
        }
    }

    sealed class ActiveDownloadPreview
    {
        public string Title;
        public int ProgressPercent;
        public string SpeedEta;
        public string ModeBadge;
        public bool Paused { get; set; }
    }

    sealed class DownloadLibraryItem
    {
        public string Name;
        public string FullPath;
        public bool IsFolder;
        public int EpisodeCount;
        public long SizeBytes;
        public string Subtitle;
        public bool IsSample;
        public List<DownloadLibraryItem> Children = new List<DownloadLibraryItem>();
    }

    // Read-only folder scanner + in-memory sample preview items for the Downloads tab UI preview.
    // Never writes or creates files on disk.
    static class DownloadsLibrary
    {
        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "";
            const double kb = 1024.0;
            const double mb = kb * 1024.0;
            const double gb = mb * 1024.0;
            if (bytes >= gb) return (bytes / gb).ToString("0.0", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= mb) return (bytes / mb).ToString("0", CultureInfo.InvariantCulture) + " MB";
            return Math.Max(1, (int)Math.Round(bytes / kb)).ToString(CultureInfo.InvariantCulture) + " KB";
        }

        public static List<ActiveDownloadPreview> CreateSampleActive() => new List<ActiveDownloadPreview>
        {
            new ActiveDownloadPreview
            {
                Title = "Starlight Chronicles - Episode 08 (1080p)",
                ProgressPercent = 64,
                SpeedEta = "4.8 MB/s · 2m left",
                ModeBadge = "Stream & download",
            },
            new ActiveDownloadPreview
            {
                Title = "Autumn Skies - Episode 04 (1080p)",
                ProgressPercent = 28,
                SpeedEta = "3.1 MB/s · 5m left",
                ModeBadge = "Download",
            },
        };

        public static List<DownloadLibraryItem> CreateSampleRoot()
        {
            var starlight = new DownloadLibraryItem
            {
                Name = "Starlight Chronicles - Season 1",
                IsFolder = true,
                EpisodeCount = 6,
                SizeBytes = 8589934592L,
                Subtitle = "6 episodes · 8.0 GB",
                IsSample = true,
                Children = new List<DownloadLibraryItem>
                {
                    MakeSampleEpisode("Episode 01 - First Light", "24m · 1.4 GB", 1503238553L),
                    MakeSampleEpisode("Episode 02 - Distant Signal", "24m · 1.3 GB", 1395864371L),
                    MakeSampleEpisode("Episode 03 - Quiet Orbit", "24m · 1.4 GB", 1503238553L),
                    MakeSampleEpisode("Episode 04 - Paper Lanterns", "23m · 1.2 GB", 1288490188L),
                    MakeSampleEpisode("Episode 05 - Crossing Paths", "24m · 1.3 GB", 1395864371L),
                    MakeSampleEpisode("Episode 06 - Night Train", "25m · 1.4 GB", 1503238553L),
                },
            };

            var autumn = new DownloadLibraryItem
            {
                Name = "Autumn Skies",
                IsFolder = true,
                EpisodeCount = 4,
                SizeBytes = 5583457484L,
                Subtitle = "4 episodes · 5.2 GB",
                IsSample = true,
                Children = new List<DownloadLibraryItem>
                {
                    MakeSampleEpisode("Episode 01 - Golden Hour", "24m · 1.3 GB", 1395864371L),
                    MakeSampleEpisode("Episode 02 - Rainy Station", "24m · 1.3 GB", 1395864371L),
                    MakeSampleEpisode("Episode 03 - After School", "23m · 1.2 GB", 1288490188L),
                    MakeSampleEpisode("Episode 04 - Clear Horizon", "24m · 1.4 GB", 1503238553L),
                },
            };

            var harbor = new DownloadLibraryItem
            {
                Name = "Harbor Breeze",
                IsFolder = true,
                EpisodeCount = 3,
                SizeBytes = 4187593113L,
                Subtitle = "3 episodes · 3.9 GB",
                IsSample = true,
                Children = new List<DownloadLibraryItem>
                {
                    MakeSampleEpisode("Episode 01 - Low Tide", "24m · 1.3 GB", 1395864371L),
                    MakeSampleEpisode("Episode 02 - Paper Boat", "24m · 1.3 GB", 1395864371L),
                    MakeSampleEpisode("Episode 03 - Lantern Pier", "24m · 1.3 GB", 1395864371L),
                },
            };

            var movie = MakeSampleEpisode("Glass Garden (Movie)", "1h 48m · 4.2 GB", 4509715660L);

            return new List<DownloadLibraryItem> { starlight, autumn, harbor, movie };
        }

        static DownloadLibraryItem MakeSampleEpisode(string name, string subtitle, long sizeBytes) => new DownloadLibraryItem
        {
            Name = name,
            IsFolder = false,
            SizeBytes = sizeBytes,
            Subtitle = subtitle,
            IsSample = true,
        };

        public static List<DownloadLibraryItem> ResolveSampleItems(List<DownloadLibraryItem> sampleRoot, IReadOnlyList<string> segments)
        {
            var current = sampleRoot ?? new List<DownloadLibraryItem>();
            if (segments == null || segments.Count == 0) return current;
            for (int i = 0; i < segments.Count; i++)
            {
                var next = current.FirstOrDefault(x => x.IsFolder && string.Equals(x.Name, segments[i], StringComparison.OrdinalIgnoreCase));
                if (next == null) return new List<DownloadLibraryItem>();
                current = next.Children;
            }
            return current;
        }

        public static (bool Exists, List<DownloadLibraryItem> Items) ScanFolderReadOnly(string rootDir, IReadOnlyList<string> segments)
        {
            var items = new List<DownloadLibraryItem>();
            if (string.IsNullOrWhiteSpace(rootDir)) return (false, items);

            string target = rootDir;
            if (segments != null)
            {
                foreach (string seg in segments)
                {
                    if (!string.IsNullOrWhiteSpace(seg))
                        target = Path.Combine(target, seg);
                }
            }

            try
            {
                string fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullTarget = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!fullTarget.Equals(fullRoot, StringComparison.OrdinalIgnoreCase) &&
                    !fullTarget.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return (false, items);
                }

                if (!Directory.Exists(fullTarget)) return (false, items);

                foreach (string dir in Directory.GetDirectories(fullTarget).OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
                {
                    int vidCount = 0;
                    long totalBytes = 0;
                    try
                    {
                        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                        {
                            if (!FolderList.IsVideo(f)) continue;
                            vidCount++;
                            try { totalBytes += new FileInfo(f).Length; } catch { }
                        }
                    }
                    catch { }

                    string countStr = vidCount == 1 ? "1 episode" : vidCount.ToString(CultureInfo.InvariantCulture) + " episodes";
                    string sizeStr = FormatSize(totalBytes);
                    items.Add(new DownloadLibraryItem
                    {
                        Name = Path.GetFileName(dir),
                        FullPath = dir,
                        IsFolder = true,
                        EpisodeCount = vidCount,
                        SizeBytes = totalBytes,
                        Subtitle = sizeStr.Length > 0 ? countStr + " · " + sizeStr : countStr,
                    });
                }

                foreach (string file in Directory.GetFiles(fullTarget).Where(FolderList.IsVideo).OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                {
                    long len = 0;
                    try { len = new FileInfo(file).Length; } catch { }
                    items.Add(new DownloadLibraryItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        FullPath = file,
                        IsFolder = false,
                        SizeBytes = len,
                        Subtitle = FormatSize(len),
                    });
                }

                return (true, items);
            }
            catch
            {
                return (false, items);
            }
        }
    }
}
