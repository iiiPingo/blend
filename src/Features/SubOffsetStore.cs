using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Blend
{
    // Subtitle offsets remembered for a whole folder (a season whose subtitles are all off by the same amount),
    // in %APPDATA%\Blend\suboffsets.ini as "updated|seconds|folder", capped at 200 folders (oldest dropped).
    // Always read from disk, so several Blend windows agree. A missing, locked or corrupt file never crashes.
    sealed class SubOffsetStore
    {
        public const int MaxEntries = 200;
        public const double MaxOffset = 3600;

        sealed class Entry
        {
            public string Folder;
            public double Offset;
            public long Updated;
        }

        readonly string filePath;
        public Func<long> UtcNow = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public SubOffsetStore(string path) { filePath = path; }

        // the folder of a video file as the store keys it; null for streams and unusable paths
        public static string FolderOf(string videoPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(videoPath) || videoPath.Contains("://")) return null;
                return Normalize(Path.GetDirectoryName(Path.GetFullPath(videoPath)));
            }
            catch { return null; }
        }

        public static string Normalize(string folder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) return null;
                string full = Path.GetFullPath(folder.Trim()).TrimEnd('\\', '/');
                return full.Length == 0 ? null : full.ToLowerInvariant();
            }
            catch { return null; }
        }

        static bool Usable(double offset) => !double.IsNaN(offset) && Math.Abs(offset) >= 0.0005 && Math.Abs(offset) <= MaxOffset;

        public double? Get(string folder)
        {
            string key = Normalize(folder);
            if (key == null) return null;
            var all = Read();
            return all != null && all.TryGetValue(key, out var e) ? e.Offset : (double?)null;
        }

        // a zero offset forgets the folder; false when it couldn't be saved
        public bool Set(string folder, double offset)
        {
            if (!Usable(offset)) return Math.Abs(offset) < 0.0005 && Remove(folder);
            string key = Normalize(folder);
            return key != null && Change(all => all[key] = new Entry { Folder = key, Offset = Math.Round(offset, 3), Updated = UtcNow() });
        }

        public bool Remove(string folder)
        {
            string key = Normalize(folder);
            return key != null && Change(all => all.Remove(key));
        }

        // null when the file is there but can't be read, so that it is never overwritten with less
        Dictionary<string, Entry> Read()
        {
            var all = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return all;
                foreach (var raw in File.ReadAllLines(filePath, Encoding.UTF8))
                {
                    var parts = raw.Trim().Split(new[] { '|' }, 3);
                    if (parts.Length != 3) continue;
                    if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long updated)) continue;
                    if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double offset) || !Usable(offset)) continue;
                    string key = Normalize(parts[2]);
                    if (key != null) all[key] = new Entry { Folder = key, Offset = offset, Updated = updated };
                }
                return all;
            }
            catch (Exception ex) { Log.Crash(ex); return null; }
        }

        bool Change(Action<Dictionary<string, Entry>> edit)
        {
            if (string.IsNullOrEmpty(filePath)) return false;
            Mutex mtx = null;
            bool held = false;
            string tmp = null;
            try
            {
                mtx = new Mutex(false, "Blend.SubOffsetSave.v1");
                try { held = mtx.WaitOne(2000); }
                catch (AbandonedMutexException) { held = true; }

                var all = Read();
                if (all == null) return false;
                edit(all);
                var sb = new StringBuilder();
                sb.AppendLine("# Blend subtitle offsets by folder");
                foreach (var e in all.Values.OrderByDescending(e => e.Updated).Take(MaxEntries))
                    sb.Append(e.Updated.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(e.Offset.ToString("0.###", CultureInfo.InvariantCulture)).Append('|')
                      .AppendLine(e.Folder);

                Directory.CreateDirectory(Path.GetDirectoryName(filePath));
                tmp = filePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(filePath)) File.Replace(tmp, filePath, null);
                else File.Move(tmp, filePath);
                return true;
            }
            catch (Exception ex) { Log.Crash(ex); return false; }
            finally
            {
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
                if (held) { try { mtx.ReleaseMutex(); } catch { } }
                mtx?.Dispose();
            }
        }
    }
}
