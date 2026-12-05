using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Blend
{
    sealed class FolderAnime
    {
        public string Folder;
        public bool Manual;          // picked by hand: wins over the filename and any automatic match
        public string Key;           // the title cache key an automatic match came from
        public JikanCandidate Anime; // null: seen but not recognized
        public string Seen;          // what the filenames said, for "Not recognized" rows
        public string Title = "";    // a hand pick: the title of the file it was picked for ("" = none)
        public string File;          // and that file's name (covers only it when it has no title, in a mixed folder)
    }

    sealed class SyncMark
    {
        public string Folder, Site;
        public int MediaId, Before, MaxEp;   // Before: the list's progress before Blend's first update for this folder, -1 = it wasn't on the list
    }

    // %APPDATA%\Blend\animefolders.ini: "this folder = this anime", plus the folders not to ask about again,
    // the folders confirmed for tracker sync and what was synced from them. Tab-separated lines.
    sealed class AnimeFolderStore
    {
        readonly string path;
        readonly object gate = new object();
        readonly Dictionary<string, FolderAnime> folders = new Dictionary<string, FolderAnime>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> noAsk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> confirmed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // folder|anilist|mal: this anime confirmed for this folder
        readonly List<SyncMark> synced = new List<SyncMark>();
        readonly Dictionary<string, string> epTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // folder|mal|ep -> title ("" = none)

        public AnimeFolderStore(string file)
        {
            path = file;
            Load();
        }

        public static string Norm(string folder)
        {
            string f = (folder ?? "").Trim();
            if (f.Length == 0) return "";
            try { f = Path.GetFullPath(f); } catch { }
            return f.TrimEnd('\\', '/');
        }

        public static string FolderOf(string file)
        {
            try { return Norm(Path.GetDirectoryName(file)); } catch { return ""; }
        }

        // ---------------------------------------------------------------- reading
        public FolderAnime Get(string folder)
        {
            lock (gate) return folders.TryGetValue(Norm(folder), out var f) ? f : null;
        }

        public List<FolderAnime> All() { lock (gate) return folders.Values.OrderBy(f => f.Folder, StringComparer.OrdinalIgnoreCase).ToList(); }
        public bool IsNoAsk(string folder) { lock (gate) return noAsk.Contains(Norm(folder)); }
        public int NoAskCount { get { lock (gate) return noAsk.Count; } }
        static string ConfKey(string folder, JikanCandidate a) => Norm(folder) + "|" + (a?.AniListId ?? 0).ToString(CultureInfo.InvariantCulture) + "|" + (a?.MalId ?? 0).ToString(CultureInfo.InvariantCulture);
        public bool IsConfirmed(string folder, JikanCandidate anime) { lock (gate) return anime != null && confirmed.Contains(ConfKey(folder, anime)); }
        public List<SyncMark> SyncedFrom(string folder) { lock (gate) return synced.Where(m => m.Folder.Equals(Norm(folder), StringComparison.OrdinalIgnoreCase)).ToList(); }

        // ---------------------------------------------------------------- changing
        public void SetManual(string folder, JikanCandidate anime, string title = "", string file = null)
        {
            Change(() =>
            {
                string k = Norm(folder);
                folders[k] = new FolderAnime { Folder = k, Manual = true, Anime = anime, Title = title ?? "", File = file };
                confirmed.Add(ConfKey(k, anime));   // picked by hand is confirmed
                noAsk.Remove(k);
            });
        }

        // an automatic match never replaces one picked by hand
        public void SetAuto(string folder, string key, JikanCandidate anime)
        {
            Change(() =>
            {
                string k = Norm(folder);
                if (k.Length == 0 || folders.TryGetValue(k, out var had) && had.Manual) return false;
                folders[k] = new FolderAnime { Folder = k, Key = key, Anime = anime };
                return true;
            });
        }

        // a folder Blend saw but couldn't recognize, so Fix matches can list it
        public void SetMiss(string folder, string seen)
        {
            Change(() =>
            {
                string k = Norm(folder);
                if (k.Length == 0 || folders.TryGetValue(k, out var had) && (had.Manual || had.Anime != null)) return false;
                if (had != null && had.Seen == seen) return false;
                folders[k] = new FolderAnime { Folder = k, Seen = seen };
                return true;
            });
        }

        public void Reset(string folder)
        {
            Change(() =>
            {
                string k = Norm(folder);
                folders.Remove(k);
                confirmed.RemoveWhere(c => c.StartsWith(k + "|", StringComparison.OrdinalIgnoreCase));
            });
        }

        // episode titles for the Discord card, kept with the folder so each is looked up once; null = not looked up yet
        static string EpKey(string folder, int malId, int ep) => Norm(folder) + "|" + malId.ToString(CultureInfo.InvariantCulture) + "|" + ep.ToString(CultureInfo.InvariantCulture);
        public string GetEpisodeTitle(string folder, int malId, int ep) { lock (gate) return epTitles.TryGetValue(EpKey(folder, malId, ep), out var t) ? t : null; }
        public void SetEpisodeTitle(string folder, int malId, int ep, string title) => Change(() => { epTitles[EpKey(folder, malId, ep)] = Clean(title); });

        public void SetNoAsk(string folder) => Change(() => { noAsk.Add(Norm(folder)); });
        public void ClearNoAsk() => Change(() => noAsk.Clear());
        public void Confirm(string folder, JikanCandidate anime) => Change(() => { confirmed.Add(ConfKey(folder, anime)); });

        // first update from this folder to this site remembers what the list had before it
        public void MarkSynced(string folder, string site, int mediaId, int before, int ep)
        {
            Change(() =>
            {
                string k = Norm(folder);
                var m = synced.FirstOrDefault(x => x.Folder.Equals(k, StringComparison.OrdinalIgnoreCase) && x.Site == site && x.MediaId == mediaId);
                if (m == null) synced.Add(m = new SyncMark { Folder = k, Site = site, MediaId = mediaId, Before = before });
                m.MaxEp = Math.Max(m.MaxEp, ep);
            });
        }

        public void ForgetSynced(string folder) => Change(() => { synced.RemoveAll(x => x.Folder.Equals(Norm(folder), StringComparison.OrdinalIgnoreCase)); });

        // every change starts from what is on disk, under a lock shared by all Blend windows, so none erases another's
        void Change(Action op) => Change(() => { op(); return true; });

        void Change(Func<bool> op)
        {
            lock (gate)
            {
                Mutex mtx = null;
                bool held = false;
                try
                {
                    if (!string.IsNullOrEmpty(path))
                    {
                        mtx = new Mutex(false, "Blend.AnimeFolders.v1");
                        try { held = mtx.WaitOne(2000); }
                        catch (AbandonedMutexException) { held = true; }
                        if (File.Exists(path))
                        {
                            folders.Clear(); noAsk.Clear(); confirmed.Clear(); synced.Clear(); epTitles.Clear();
                            Load();
                        }
                    }
                    if (op()) Save();
                }
                finally
                {
                    if (held) { try { mtx.ReleaseMutex(); } catch { } }
                    mtx?.Dispose();
                }
            }
        }

        // ---------------------------------------------------------------- the file
        static string Clean(string v) => (v ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        static string Int(int? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "";
        static int? ReadInt(string v) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n > 0 ? (int?)n : null;

        void Load()
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var oldOk = new List<string>();   // files from before confirmation was per anime: the folder's anime then
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length < 2 || p[1].Length == 0) continue;
                    string k = Norm(p[1]);
                    switch (p[0])
                    {
                        case "map" when p.Length >= 13:
                            folders[k] = new FolderAnime
                            {
                                Folder = k, Manual = p[2] == "1", Key = p[3].Length > 0 ? p[3] : null,
                                Anime = new JikanCandidate
                                {
                                    AniListId = ReadInt(p[4]) ?? 0, MalId = ReadInt(p[5]) ?? 0, Episodes = ReadInt(p[6]), Year = ReadInt(p[7]),
                                    Type = p[8].Length > 0 ? p[8] : null, CoverUrl = p[9].Length > 0 ? p[9] : null,
                                    Title = p[10], TitleEnglish = p[11].Length > 0 ? p[11] : null, TitleJapanese = p[12].Length > 0 ? p[12] : null,
                                },
                                Title = p.Length > 13 ? p[13] : "", File = p.Length > 14 && p[14].Length > 0 ? p[14] : null,
                            };
                            break;
                        case "miss": folders[k] = new FolderAnime { Folder = k, Seen = p.Length > 2 ? p[2] : "" }; break;
                        case "noask": noAsk.Add(k); break;
                        case "ok" when p.Length >= 4: confirmed.Add(k + "|" + p[2] + "|" + p[3]); break;
                        case "ok": oldOk.Add(k); break;
                        case "ep" when p.Length >= 5 && ReadInt(p[2]).HasValue && ReadInt(p[3]).HasValue:
                            epTitles[EpKey(k, ReadInt(p[2]).Value, ReadInt(p[3]).Value)] = p[4];
                            break;
                        case "sync" when p.Length >= 6:
                            synced.Add(new SyncMark { Folder = k, Site = p[2], MediaId = ReadInt(p[3]) ?? 0, Before = int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int b) ? b : 0, MaxEp = ReadInt(p[5]) ?? 0 });
                            break;
                    }
                }
                foreach (var k in oldOk) if (folders.TryGetValue(k, out var f) && f.Anime != null) confirmed.Add(ConfKey(k, f.Anime));
            }
            catch (Exception ex) { Log.Crash(ex); }
        }

        void Save()
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# Blend anime folders (kind, folder, ...), tab-separated");
                foreach (var f in folders.Values.OrderBy(f => f.Folder, StringComparer.OrdinalIgnoreCase))
                {
                    if (f.Anime == null) { sb.Append("miss\t").Append(Clean(f.Folder)).Append('\t').AppendLine(Clean(f.Seen)); continue; }
                    var a = f.Anime;
                    sb.AppendLine(string.Join("\t", "map", Clean(f.Folder), f.Manual ? "1" : "0", Clean(f.Key), Int(a.AniListId > 0 ? a.AniListId : (int?)null),
                        Int(a.MalId > 0 ? a.MalId : (int?)null), Int(a.Episodes), Int(a.Year), Clean(a.Type), Clean(a.CoverUrl), Clean(a.Title), Clean(a.TitleEnglish), Clean(a.TitleJapanese), Clean(f.Title), Clean(f.File)));
                }
                foreach (var k in noAsk.OrderBy(x => x)) sb.Append("noask\t").AppendLine(Clean(k));
                foreach (var k in confirmed.OrderBy(x => x)) sb.Append("ok\t").AppendLine(string.Join("\t", k.Split('|').Select(Clean)));
                foreach (var m in synced)
                    sb.AppendLine(string.Join("\t", "sync", Clean(m.Folder), m.Site, Int(m.MediaId), m.Before.ToString(CultureInfo.InvariantCulture), m.MaxEp.ToString(CultureInfo.InvariantCulture)));
                foreach (var e in epTitles.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var k = e.Key.Split('|');
                    sb.AppendLine(string.Join("	", "ep", k[0], k[1], k[2], e.Value));
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception ex) { Log.Crash(ex); }
        }
    }
}
