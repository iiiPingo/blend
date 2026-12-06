using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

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

    sealed class DownloadLibraryItem
    {
        public string Name;
        public string FullPath;
        public bool IsFolder;
        public int EpisodeCount;
        public long SizeBytes;
        public string Subtitle;
        public string FirstVideoPath;
    }

    // Read-only Downloads folder scanner + safe Windows Recycle Bin delete helper.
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

        public static bool IsCompletedVideoFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            if (path.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) return false;
            return FolderList.IsVideo(path);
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
                    string firstVideo = null;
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
                            try { totalBytes += new FileInfo(vids[i]).Length; } catch { }
                        }
                    }
                    catch { }

                    // Skip empty subfolders that only contain in-progress .part files
                    if (vidCount == 0) continue;

                    string countStr = vidCount == 1 ? "1 episode" : vidCount.ToString(CultureInfo.InvariantCulture) + " episodes";
                    string sizeStr = FormatSize(totalBytes);
                    items.Add(new DownloadLibraryItem
                    {
                        Name = Path.GetFileName(dir),
                        FullPath = dir,
                        IsFolder = true,
                        EpisodeCount = vidCount,
                        SizeBytes = totalBytes,
                        FirstVideoPath = firstVideo,
                        Subtitle = sizeStr.Length > 0 ? countStr + " · " + sizeStr : countStr,
                    });
                }

                foreach (string file in Directory.GetFiles(fullTarget)
                    .Where(IsCompletedVideoFile)
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
                {
                    long len = 0;
                    try { len = new FileInfo(file).Length; } catch { }
                    items.Add(new DownloadLibraryItem
                    {
                        Name = Path.GetFileNameWithoutExtension(file),
                        FullPath = file,
                        IsFolder = false,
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
