using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Blend
{
    sealed class StreamHistoryEntry
    {
        public StreamTab Tab;
        public string Key;                 // what makes two openings the same thing: info hash, IMDb id or file path
        public string Title;
        public string Subtitle;            // badges joined by " · ": group and resolution, "Movie", "S01E03" or "Torrent"
        public string Link;                // magnet, URL or .torrent path
        public int? FileIdx;
        public string ImdbId, MediaType, Year, PosterUrl;
        public int Season, Episode;
        public DateTime OpenedUtc;

        public bool IsSeries => string.Equals(MediaType, "series", StringComparison.OrdinalIgnoreCase);
    }

    // %APPDATA%\Blend\stream-history.json: what was last opened from the stream window, newest first, per tab.
    // Every change re-reads the file first, so two Blend windows add to one list. A broken file reads as empty.
    sealed class StreamHistory
    {
        public const int CapPerTab = 25;

        readonly string path;
        List<StreamHistoryEntry> entries = new List<StreamHistoryEntry>();
        public Func<DateTime> UtcNow = () => DateTime.UtcNow;

        public StreamHistory(string path)
        {
            this.path = path;
            Reload();
        }

        public List<StreamHistoryEntry> Items(StreamTab tab) => entries.Where(e => e.Tab == tab).ToList();

        public static string KeyForLink(string link)
        {
            string t = (link ?? "").Trim().Trim('"');
            if (t.Length == 0) return "";
            if (t.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                int at = t.IndexOf("urn:btih:", StringComparison.OrdinalIgnoreCase);
                if (at >= 0)
                {
                    string hash = t.Substring(at + 9);
                    int end = hash.IndexOf('&');
                    if (end >= 0) hash = hash.Substring(0, end);
                    if (hash.Length > 0) return "btih:" + hash.ToLowerInvariant();
                }
                return "url:" + t;
            }
            if (UpNextQueue.IsUrl(t)) return "url:" + t;
            return "file:" + t.ToLowerInvariant();
        }

        // adds the entry on top; the same thing opened again moves up with a new time
        public void Record(StreamHistoryEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Key)) return;
            entry.OpenedUtc = UtcNow();
            Change(list =>
            {
                list.RemoveAll(e => Same(e, entry.Tab, entry.Key));
                list.Insert(0, entry);
            });
        }

        public void Remove(StreamTab tab, string key) => Change(list => list.RemoveAll(e => Same(e, tab, key)));

        public void Clear(StreamTab tab) => Change(list => list.RemoveAll(e => e.Tab == tab));

        static bool Same(StreamHistoryEntry e, StreamTab tab, string key) => e.Tab == tab && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase);

        public static string FormatRelativeTime(DateTime openedUtc, DateTime nowUtc)
        {
            var d = nowUtc - openedUtc;
            if (d.TotalMinutes < 1) return "Just now";
            if (d.TotalHours < 1) return (int)d.TotalMinutes + "m ago";
            if (d.TotalDays < 1) return (int)d.TotalHours + "h ago";
            if (d.TotalDays < 2) return "Yesterday";
            return (int)d.TotalDays + "d ago";
        }

        void Change(Action<List<StreamHistoryEntry>> edit)
        {
            Mutex mtx = null;
            bool held = false;
            try
            {
                mtx = new Mutex(false, "Blend.StreamHistorySave.v1");
                try { held = mtx.WaitOne(2000); }
                catch (AbandonedMutexException) { held = true; }
                Reload();
                edit(entries);
                var seen = new Dictionary<StreamTab, int>();
                entries = entries.Where(e => { seen.TryGetValue(e.Tab, out int n); seen[e.Tab] = n + 1; return n < CapPerTab; }).ToList();
                Save();
            }
            catch (Exception ex) { Log.Crash(ex); }
            finally
            {
                if (held) { try { mtx.ReleaseMutex(); } catch { } }
                mtx?.Dispose();
            }
        }

        void Reload()
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return;
                if (!File.Exists(path)) { entries = new List<StreamHistoryEntry>(); return; }
                entries = Parse(File.ReadAllText(path, Encoding.UTF8));
            }
            catch (Exception ex) { Log.Note("stream history: " + ex.Message); }      // unreadable just now: keep what is in memory
        }

        public static List<StreamHistoryEntry> Parse(string json)
        {
            var list = new List<StreamHistoryEntry>();
            try
            {
                var items = MiniJson.Arr(MiniJson.Parse(json) as Dictionary<string, object>, "items");
                if (items == null) return list;
                foreach (var o in items.OfType<Dictionary<string, object>>())
                {
                    if (!Enum.TryParse(MiniJson.Str(o, "tab"), true, out StreamTab tab)) continue;
                    string key = MiniJson.Str(o, "key");
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    DateTime.TryParse(MiniJson.Str(o, "opened"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime opened);
                    int idx = (int)MiniJson.Num(o, "fileIdx");
                    list.Add(new StreamHistoryEntry
                    {
                        Tab = tab,
                        Key = key,
                        Title = MiniJson.Str(o, "title"),
                        Subtitle = MiniJson.Str(o, "subtitle"),
                        Link = MiniJson.Str(o, "link"),
                        FileIdx = idx > 0 ? idx : (int?)null,
                        ImdbId = MiniJson.Str(o, "imdbId"),
                        MediaType = MiniJson.Str(o, "mediaType"),
                        Year = MiniJson.Str(o, "year"),
                        PosterUrl = MiniJson.Str(o, "poster"),
                        Season = (int)MiniJson.Num(o, "season"),
                        Episode = (int)MiniJson.Num(o, "episode"),
                        OpenedUtc = opened.ToUniversalTime(),
                    });
                }
            }
            catch { list.Clear(); }
            return list;
        }

        void Save()
        {
            if (string.IsNullOrEmpty(path)) return;
            var sb = new StringBuilder("{\"version\":1,\"items\":[");
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                sb.Append(i > 0 ? ",\r\n{" : "\r\n{");
                sb.Append("\"tab\":").Append(Quote(e.Tab.ToString()));
                Text(sb, "key", e.Key);
                Text(sb, "title", e.Title);
                Text(sb, "subtitle", e.Subtitle);
                Text(sb, "link", e.Link);
                if (e.FileIdx.HasValue) sb.Append(",\"fileIdx\":").Append(e.FileIdx.Value.ToString(CultureInfo.InvariantCulture));
                Text(sb, "imdbId", e.ImdbId);
                Text(sb, "mediaType", e.MediaType);
                Text(sb, "year", e.Year);
                Text(sb, "poster", e.PosterUrl);
                if (e.Season > 0 || e.Episode > 0)
                    sb.Append(",\"season\":").Append(e.Season.ToString(CultureInfo.InvariantCulture))
                      .Append(",\"episode\":").Append(e.Episode.ToString(CultureInfo.InvariantCulture));
                Text(sb, "opened", e.OpenedUtc.ToString("o", CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            sb.Append("\r\n]}\r\n");

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        static void Text(StringBuilder sb, string name, string value)
        {
            if (!string.IsNullOrEmpty(value)) sb.Append(",\"").Append(name).Append("\":").Append(Quote(value));
        }

        static string Quote(string value)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in value ?? "")
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }
}
