using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Blend
{
    sealed class ResumeEntry
    {
        public string Path;
        public long SizeBytes;
        public double Position;
        public bool Watched;
        public long UpdatedUtc;
    }

    // Stores per-file resume positions and watched ticks in %APPDATA%\Blend\resume.ini.
    // Keyed by normalized path + file size, capped at 500 entries (oldest dropped).
    // A missing, locked, or corrupt file must never crash Blend.
    sealed class ResumeStore
    {
        public const int MaxEntries = 500;
        public const double MinSaveSeconds = 30.0;
        public const double FinishedFraction = 0.92;

        readonly Dictionary<string, ResumeEntry> entries = new Dictionary<string, ResumeEntry>(StringComparer.OrdinalIgnoreCase);
        readonly object gate = new object();
        string filePath;

        public Func<string, long> SizeLookup = DefaultSize;
        public Func<long> UtcNow = () => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        public int Count { get { lock (gate) return entries.Count; } }

        public static bool IsStreamKey(string path) =>
            !string.IsNullOrEmpty(path) && path.StartsWith("stream:", StringComparison.OrdinalIgnoreCase);

        public static string StreamKey(string infoHash, int fileId) =>
            string.IsNullOrWhiteSpace(infoHash) ? null : "stream:" + infoHash.Trim().ToLowerInvariant() + ":" + fileId.ToString(CultureInfo.InvariantCulture);

        static long DefaultSize(string path)
        {
            if (IsStreamKey(path)) return 0;
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return -1;
                return new FileInfo(path).Length;
            }
            catch { return -1; }
        }

        static string NormalizePath(string path)
        {
            string p = (path ?? "").Trim();
            if (p.Length == 0) return "";
            if (IsStreamKey(p)) return p.ToLowerInvariant();
            try { p = Path.GetFullPath(p); } catch { }
            return p.ToLowerInvariant();
        }
        static string MakeKey(string path, long sizeBytes) => NormalizePath(path) + "|" + sizeBytes.ToString(CultureInfo.InvariantCulture);

        public static bool IsFinished(double position, double duration, IList<SkipSegment> segments)
        {
            if (duration <= 0 || position <= 0) return false;
            if (position / duration >= FinishedFraction) return true;
            if (segments != null)
            {
                var outro = segments.FirstOrDefault(s => s.Kind == SkipKind.Outro);
                if (outro != null && position >= outro.Start - 0.5) return true;
            }
            return false;
        }

        public void Load(string path)
        {
            lock (gate)
            {
                filePath = path;
                entries.Clear();
                ReadInto(path, entries);
            }
        }

        static void ReadInto(string path, Dictionary<string, ResumeEntry> target)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    var parts = line.Split(new[] { '|' }, 5);
                    if (parts.Length != 5) continue;
                    if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long updated)) continue;
                    if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long size) || size < 0) continue;
                    if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double pos) || double.IsNaN(pos) || pos < 0) continue;
                    bool watched = parts[3] == "1";
                    string file = parts[4].Trim();
                    if (file.Length == 0) continue;
                    var e = new ResumeEntry { UpdatedUtc = updated, SizeBytes = size, Position = pos, Watched = watched, Path = file };
                    target[MakeKey(file, size)] = e;
                }
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        public double? GetPosition(string path)
        {
            long sz = SizeLookup(path);
            if (sz < 0) return null;
            lock (gate)
            {
                if (!entries.TryGetValue(MakeKey(path, sz), out var e)) return null;
                if (e.Watched || e.Position < MinSaveSeconds) return null;
                return e.Position;
            }
        }

        public bool IsWatched(string path)
        {
            long sz = SizeLookup(path);
            if (sz < 0) return false;
            lock (gate)
            {
                return entries.TryGetValue(MakeKey(path, sz), out var e) && e.Watched;
            }
        }

        public bool RecordProgress(string path, double position, double duration, IList<SkipSegment> segments)
        {
            long sz = SizeLookup(path);
            if (sz < 0) return false;
            bool finished = IsFinished(position, duration, segments);
            if (!finished && position < MinSaveSeconds) return false;

            string key = MakeKey(path, sz);
            lock (gate)
            {
                entries[key] = new ResumeEntry
                {
                    Path = path,
                    SizeBytes = sz,
                    Position = finished ? 0 : Math.Round(position, 2),
                    Watched = finished,
                    UpdatedUtc = UtcNow(),
                };
                TrimLocked();
                SaveLocked(key, entries[key]);
            }
            return finished;
        }

        public void MarkFinished(string path)
        {
            long sz = SizeLookup(path);
            if (sz < 0) return;
            string key = MakeKey(path, sz);
            lock (gate)
            {
                entries[key] = new ResumeEntry
                {
                    Path = path,
                    SizeBytes = sz,
                    Position = 0,
                    Watched = true,
                    UpdatedUtc = UtcNow(),
                };
                TrimLocked();
                SaveLocked(key, entries[key]);
            }
        }

        public void ClearPosition(string path)
        {
            long sz = SizeLookup(path);
            if (sz < 0) return;
            string key = MakeKey(path, sz);
            lock (gate)
            {
                if (!entries.TryGetValue(key, out var e)) return;
                e.Position = 0;
                e.UpdatedUtc = UtcNow();
                if (!e.Watched) { entries.Remove(key); SaveLocked(key, null); }
                else SaveLocked(key, e);
            }
        }

        // Removes all entries matching a file path regardless of its previous size (used after in-place Save).
        public void RemoveAllForPath(string path)
        {
            string norm = NormalizePath(path);
            if (norm.Length == 0) return;
            string prefix = norm + "|";
            lock (gate)
            {
                var matching = entries.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matching.Count == 0) return;
                foreach (var k in matching) entries.Remove(k);
                SaveLocked(null, null);
            }
        }

        // A rename keeps the file's resume spot and watched tick: same size, new path
        public void MovePath(string oldPath, string newPath)
        {
            string prefix = NormalizePath(oldPath) + "|";
            if (prefix.Length < 2) return;
            lock (gate)
            {
                var matching = entries.Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matching.Count == 0) return;
                var changes = new List<KeyValuePair<string, ResumeEntry>>();
                foreach (var kv in matching)
                {
                    entries.Remove(kv.Key);
                    kv.Value.Path = newPath;
                    string nk = MakeKey(newPath, kv.Value.SizeBytes);
                    entries[nk] = kv.Value;
                    changes.Add(new KeyValuePair<string, ResumeEntry>(kv.Key, null));
                    changes.Add(new KeyValuePair<string, ResumeEntry>(nk, kv.Value));
                }
                SaveLocked(changes);
            }
        }

        public void MarkUnwatched(string path)
        {
            long sz = SizeLookup(path);
            if (sz < 0) return;
            string key = MakeKey(path, sz);
            lock (gate)
            {
                if (!entries.TryGetValue(key, out var e)) return;
                e.Watched = false;
                e.UpdatedUtc = UtcNow();
                if (e.Position < MinSaveSeconds) { entries.Remove(key); SaveLocked(key, null); }
                else SaveLocked(key, e);
            }
        }

        void TrimLocked()
        {
            if (entries.Count <= MaxEntries) return;
            var keep = entries.OrderByDescending(kv => kv.Value.UpdatedUtc).Take(MaxEntries).ToList();
            entries.Clear();
            foreach (var kv in keep) entries[kv.Key] = kv.Value;
        }

        public void Save()
        {
            lock (gate) SaveLocked(null, null);
        }

        void SaveLocked(string changedKey, ResumeEntry changedValue) =>
            SaveLocked(changedKey == null ? null : new List<KeyValuePair<string, ResumeEntry>> { new KeyValuePair<string, ResumeEntry>(changedKey, changedValue) });

        // changes: only these keys are written over what is on disk; null writes the whole store
        void SaveLocked(List<KeyValuePair<string, ResumeEntry>> changes)
        {
            if (string.IsNullOrEmpty(filePath)) return;
            Mutex mtx = null;
            bool held = false;
            try
            {
                mtx = new Mutex(false, "Blend.ResumeSave.v1");
                try { held = mtx.WaitOne(2000); }
                catch (AbandonedMutexException) { held = true; }

                // Merge with on-disk entries so multiple Blend windows don't wipe each other's resume data
                Dictionary<string, ResumeEntry> toWrite;
                if (changes != null && File.Exists(filePath))
                {
                    toWrite = new Dictionary<string, ResumeEntry>(StringComparer.OrdinalIgnoreCase);
                    ReadInto(filePath, toWrite);
                    foreach (var c in changes)
                    {
                        if (c.Value == null) toWrite.Remove(c.Key);
                        else toWrite[c.Key] = c.Value;
                    }
                }
                else
                {
                    toWrite = new Dictionary<string, ResumeEntry>(entries, StringComparer.OrdinalIgnoreCase);
                }

                var ordered = toWrite.Values.OrderByDescending(e => e.UpdatedUtc).Take(MaxEntries).ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(filePath));
                var sb = new StringBuilder();
                sb.AppendLine("# Blend resume and watched history");
                foreach (var e in ordered)
                {
                    sb.Append(e.UpdatedUtc.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(e.SizeBytes.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(e.Position.ToString("0.##", CultureInfo.InvariantCulture)).Append('|')
                      .Append(e.Watched ? "1" : "0").Append('|')
                      .AppendLine(e.Path);
                }

                string tmp = filePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(filePath)) File.Replace(tmp, filePath, null);
                else File.Move(tmp, filePath);
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally
            {
                if (held) { try { mtx.ReleaseMutex(); } catch { } }
                mtx?.Dispose();
            }
        }
    }
}
