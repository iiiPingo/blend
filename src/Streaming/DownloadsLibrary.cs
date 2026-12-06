using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Blend
{
    // Pure breadcrumb path navigation helper for the Downloads library view (root + linked extra folders).
    sealed class DownloadsNav
    {
        readonly List<string> segments = new List<string>();

        public string ActiveLinkedRootPath { get; private set; }
        public string ActiveLinkedRootLabel { get; private set; }
        public bool IsInLinkedRoot => !string.IsNullOrEmpty(ActiveLinkedRootPath);
        public IReadOnlyList<string> Segments => segments;
        public bool IsRoot => !IsInLinkedRoot && segments.Count == 0;
        public string CurrentRelativePath => string.Join(Path.DirectorySeparatorChar.ToString(), segments);

        public void PushLinkedRoot(string rootPath, string displayLabel)
        {
            string norm = Settings.NormalizeLibraryFolderPath(rootPath);
            if (norm.Length == 0) return;
            segments.Clear();
            ActiveLinkedRootPath = norm;
            ActiveLinkedRootLabel = !string.IsNullOrWhiteSpace(displayLabel)
                ? displayLabel.Trim()
                : DownloadsLibrary.DisplayNameForLinkedFolder(norm);
        }

        public void Push(string folderName)
        {
            string clean = (folderName ?? "").Trim();
            if (clean.Length == 0 || clean == "." || clean == ".." || clean.IndexOfAny(new[] { '\\', '/' }) >= 0)
                return;
            segments.Add(clean);
        }

        // -1 navigates to root ("Downloads"); 0..N trims deeper segments (accounting for active linked root at 0).
        public void NavigateTo(int segmentIndex)
        {
            if (segmentIndex < 0)
            {
                Reset();
                return;
            }
            if (IsInLinkedRoot)
            {
                if (segmentIndex == 0)
                {
                    segments.Clear();
                    return;
                }
                int keepSub = segmentIndex;
                if (keepSub < segments.Count)
                    segments.RemoveRange(keepSub, segments.Count - keepSub);
                return;
            }
            int keep = segmentIndex + 1;
            if (keep < segments.Count)
                segments.RemoveRange(keep, segments.Count - keep);
        }

        public bool GoBack()
        {
            if (segments.Count > 0)
            {
                segments.RemoveAt(segments.Count - 1);
                return true;
            }
            if (IsInLinkedRoot)
            {
                ActiveLinkedRootPath = null;
                ActiveLinkedRootLabel = null;
                return true;
            }
            return false;
        }

        public void Reset()
        {
            ActiveLinkedRootPath = null;
            ActiveLinkedRootLabel = null;
            segments.Clear();
        }

        public List<string> BreadcrumbLabels()
        {
            var labels = new List<string>(segments.Count + (IsInLinkedRoot ? 2 : 1)) { "Downloads" };
            if (IsInLinkedRoot) labels.Add(ActiveLinkedRootLabel);
            labels.AddRange(segments);
            return labels;
        }

        public string CurrentTargetDirectory(string downloadsRoot)
        {
            string baseDir = IsInLinkedRoot ? ActiveLinkedRootPath : (downloadsRoot ?? "");
            if (string.IsNullOrWhiteSpace(baseDir)) return "";
            string target = baseDir;
            for (int i = 0; i < segments.Count; i++)
                target = Path.Combine(target, segments[i]);
            return target;
        }
    }

    sealed class DownloadLibraryItem
    {
        public string Name;
        public string FullPath;
        public bool IsFolder;
        public bool IsLinkedRoot;
        public string LinkedRootPath;
        public bool IsCloudOnly;
        public int EpisodeCount;
        public long SizeBytes;
        public string Subtitle;
        public string FirstVideoPath;
    }

    // Read-only Downloads + linked library folder scanner with OneDrive Files On-Demand safety
    // and safe Windows Recycle Bin delete helper.
    static class DownloadsLibrary
    {
        public const uint FileAttributeRecallOnOpen = 0x00040000;
        public const uint FileAttributeRecallOnDataAccess = 0x00400000;
        public const uint FileAttributeOffline = 0x00001000;

        public static bool IsCloudOnlyAttributes(FileAttributes attributes)
        {
            uint raw = (uint)attributes;
            return (raw & (FileAttributeRecallOnDataAccess | FileAttributeRecallOnOpen | FileAttributeOffline)) != 0;
        }

        // Metadata-only check (GetFileAttributes): never opens file contents or hydrates OneDrive placeholders.
        public static bool IsCloudOnlyFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try { return IsCloudOnlyAttributes(File.GetAttributes(path)); }
            catch { return false; }
        }

        public static bool LooksLikeCloudFolder(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string norm = path.Replace('/', '\\');
            if (norm.IndexOf("\\OneDrive", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            try { return IsCloudOnlyAttributes(File.GetAttributes(path)); }
            catch { return false; }
        }

        public static string DisplayNameForLinkedFolder(string path)
        {
            string norm = Settings.NormalizeLibraryFolderPath(path);
            if (norm.Length == 0) return "Folder";
            string leaf = Path.GetFileName(norm.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return !string.IsNullOrWhiteSpace(leaf) ? leaf : norm;
        }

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

        public static bool IsCompletedVideoFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) return false;
            return FolderList.IsVideo(path);
        }

        public static (bool Exists, List<DownloadLibraryItem> Items) ScanWithLinkedFolders(
            string downloadsRoot, IEnumerable<string> linkedFolders, DownloadsNav nav)
        {
            if (nav != null && nav.IsInLinkedRoot)
                return ScanFolderReadOnly(nav.ActiveLinkedRootPath, nav.Segments);

            if (nav != null && !nav.IsRoot)
                return ScanFolderReadOnly(downloadsRoot, nav.Segments);

            var baseScan = ScanFolderReadOnly(downloadsRoot, null);
            var folders = baseScan.Items.Where(x => x.IsFolder).ToList();
            var files = baseScan.Items.Where(x => !x.IsFolder).ToList();
            bool anyExists = baseScan.Exists;

            if (linkedFolders != null)
            {
                string normDl = Settings.NormalizeLibraryFolderPath(downloadsRoot);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (normDl.Length > 0) seen.Add(normDl);

                foreach (string rawDir in linkedFolders)
                {
                    string dir = Settings.NormalizeLibraryFolderPath(rawDir);
                    if (dir.Length == 0 || !seen.Add(dir)) continue;
                    if (!Directory.Exists(dir)) continue;
                    anyExists = true;

                    var stats = CountVideosMetadataOnly(dir);
                    string countStr = stats.Count == 1 ? "1 episode" : stats.Count.ToString(CultureInfo.InvariantCulture) + " episodes";
                    string sizeStr = FormatSize(stats.TotalBytes);
                    folders.Add(new DownloadLibraryItem
                    {
                        Name = DisplayNameForLinkedFolder(dir),
                        FullPath = dir,
                        IsFolder = true,
                        IsLinkedRoot = true,
                        LinkedRootPath = dir,
                        IsCloudOnly = stats.HasCloudOnly || LooksLikeCloudFolder(dir),
                        EpisodeCount = stats.Count,
                        SizeBytes = stats.TotalBytes,
                        FirstVideoPath = stats.FirstVideo,
                        Subtitle = sizeStr.Length > 0 ? countStr + " · " + sizeStr : countStr,
                    });
                }
            }

            var combined = new List<DownloadLibraryItem>(folders.Count + files.Count);
            combined.AddRange(folders);
            combined.AddRange(files);
            return (anyExists, combined);
        }

        static (int Count, long TotalBytes, string FirstVideo, bool HasCloudOnly) CountVideosMetadataOnly(string dir)
        {
            int vidCount = 0;
            long totalBytes = 0;
            string firstVideo = null;
            bool hasCloud = false;
            try
            {
                var vids = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                    .Where(IsCompletedVideoFile)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    .ToList();
                vidCount = vids.Count;
                if (vidCount > 0) firstVideo = vids[0];
                for (int i = 0; i < vids.Count; i++)
                {
                    try
                    {
                        var fi = new FileInfo(vids[i]);
                        totalBytes += fi.Length;
                        if (!hasCloud && IsCloudOnlyAttributes(fi.Attributes))
                            hasCloud = true;
                    }
                    catch { }
                }
            }
            catch { }
            return (vidCount, totalBytes, firstVideo, hasCloud);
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
                    var stats = CountVideosMetadataOnly(dir);
                    // Skip empty subfolders that only contain in-progress .part files
                    if (stats.Count == 0) continue;

                    string countStr = stats.Count == 1 ? "1 episode" : stats.Count.ToString(CultureInfo.InvariantCulture) + " episodes";
                    string sizeStr = FormatSize(stats.TotalBytes);
                    items.Add(new DownloadLibraryItem
                    {
                        Name = Path.GetFileName(dir),
                        FullPath = dir,
                        IsFolder = true,
                        IsCloudOnly = stats.HasCloudOnly || LooksLikeCloudFolder(dir),
                        EpisodeCount = stats.Count,
                        SizeBytes = stats.TotalBytes,
                        FirstVideoPath = stats.FirstVideo,
                        Subtitle = sizeStr.Length > 0 ? countStr + " · " + sizeStr : countStr,
                    });
                }

                foreach (string file in Directory.GetFiles(fullTarget)
                    .Where(IsCompletedVideoFile)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                {
                    long len = 0;
                    bool cloudOnly = false;
                    try
                    {
                        var fi = new FileInfo(file);
                        len = fi.Length;
                        cloudOnly = IsCloudOnlyAttributes(fi.Attributes);
                    }
                    catch { }
                    items.Add(new DownloadLibraryItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        FullPath = file,
                        IsFolder = false,
                        IsCloudOnly = cloudOnly,
                        SizeBytes = len,
                        FirstVideoPath = file,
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

        // Sends a file or folder safely to the Windows Recycle Bin (never permanent delete).
        public static bool MoveToRecycleBin(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            try
            {
                var op = new SHFILEOPSTRUCT
                {
                    wFunc = FO_DELETE,
                    pFrom = path + "\0\0",
                    fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
                };
                return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
            }
            catch
            {
                return false;
            }
        }

        const uint FO_DELETE = 0x0003;
        const ushort FOF_SILENT = 0x0004;
        const ushort FOF_NOCONFIRMATION = 0x0010;
        const ushort FOF_ALLOWUNDO = 0x0040;
        const ushort FOF_NOERRORUI = 0x0400;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHFileOperation(ref SHFILEOPSTRUCT FileOp);
    }
}
