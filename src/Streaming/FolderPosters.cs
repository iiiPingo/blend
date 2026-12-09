using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    // Cover art for the anime folders in the Downloads library (OneDrive, Google Drive and plain folders alike), so a folder named
    // "Assassination Classroom" gets the show's poster just as one named after its Japanese title does. The folder's name is looked
    // up on AniList and matched against the show's title, English title and synonyms; the answer is kept in folderposters.ini so
    // each name is asked once. Only the name is sent, never a path, and nothing is looked up unless the Settings toggle is on.
    // SearchName and Pick are pure and tested; the lookup takes the search as a delegate so tests need no network.
    sealed class FolderPosters
    {
        static readonly TimeSpan MissRetry = TimeSpan.FromDays(7);       // a name that matched nothing is asked about again after a week

        readonly string path;
        readonly object gate = new object();
        readonly Dictionary<string, KeyValuePair<string, long>> known = new Dictionary<string, KeyValuePair<string, long>>(StringComparer.Ordinal);   // key -> (cover url or "" for no match, when)
        readonly SemaphoreSlim one = new SemaphoreSlim(1, 1);
        public Func<DateTime> Now = () => DateTime.UtcNow;

        public FolderPosters(string file)
        {
            path = file;
            Load();
        }

        // ---------------------------------------------------------------- reading
        // the cover address already known for this folder name; null when unknown or when nothing matched
        public string Cached(string folderName)
        {
            string key = Key(SearchName(folderName));
            if (key.Length == 0) return null;
            lock (gate) return known.TryGetValue(key, out var k) && k.Key.Length > 0 ? k.Key : null;
        }

        // worth asking AniList about: never asked, or asked long enough ago to have no match
        public bool NeedsLookup(string folderName)
        {
            string key = Key(SearchName(folderName));
            if (key.Length < 2) return false;
            lock (gate) return !Answered(key);
        }

        bool Answered(string key) =>
            known.TryGetValue(key, out var k) && (k.Key.Length > 0 || Now() - new DateTime(k.Value, DateTimeKind.Utc) < MissRetry);

        // the user's own pick (a spin-off's poster on the wrong folder is theirs to fix): kept for good, like any found cover
        public void Set(string folderName, string coverUrl)
        {
            string key = Key(SearchName(folderName));
            if (key.Length == 0 || !SourceStore.IsHttp(coverUrl)) return;
            lock (gate) known[key] = new KeyValuePair<string, long>(coverUrl, Now().Ticks);
            Save();
        }

        // ---------------------------------------------------------------- asking
        // The cover for a folder name: from memory, else one AniList search. null: no match, or AniList couldn't be reached (then
        // nothing is remembered, so the next look tries again). One search at a time, spaced out to stay under AniList's limit.
        public async Task<string> CoverAsync(string folderName, Func<string, CancellationToken, Task<List<JikanCandidate>>> search, CancellationToken ct)
        {
            string name = SearchName(folderName), key = Key(name);
            if (key.Length < 2 || search == null) return null;
            lock (gate) if (Answered(key)) return Cached(folderName);
            await one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (gate) if (Answered(key)) return Cached(folderName);
                var found = await search(name, ct).ConfigureAwait(false);
                if (found == null) return null;
                string cover = Pick(name, found)?.CoverUrl ?? "";
                lock (gate) known[key] = new KeyValuePair<string, long>(cover, Now().Ticks);
                Save();
                await Task.Delay(250, ct).ConfigureAwait(false);
                return cover.Length > 0 ? cover : null;
            }
            finally { one.Release(); }
        }

        // ---------------------------------------------------------------- matching
        // a folder name as a title to search for: "[Group] Show_Name (BD 1080p)" becomes "Show Name"
        public static string SearchName(string folderName)
        {
            string s = Regex.Replace(folderName ?? "", @"\[[^\]]*\]|\([^)]*\)", " ");
            s = s.Replace('_', ' ').Replace('.', ' ');
            return Regex.Replace(s, @"\s+", " ").Trim(' ', '-');
        }

        static string Key(string searchName) => AniSkipService.NormTitle(searchName);

        static IEnumerable<string> Names(JikanCandidate c)
        {
            if (c == null) yield break;
            yield return c.Title; yield return c.TitleEnglish; yield return c.TitleJapanese;
            foreach (var sy in c.Synonyms) yield return sy;
        }

        // The result that is this folder's anime: one whose title, English title or synonym is the folder's name (letters and digits
        // only, any case), else the top result when the name is the start of its title ("86" for "86: Eighty Six"). Never a guess
        // beyond that: a wrong poster is worse than the folder icon.
        public static JikanCandidate Pick(string searchName, IList<JikanCandidate> results)
        {
            string n = Key(searchName);
            if (n.Length == 0 || results == null) return null;
            foreach (var c in results)
                if (c != null && !string.IsNullOrEmpty(c.CoverUrl) && Names(c).Any(t => Key(t) == n)) return c;
            var top = results.FirstOrDefault();
            if (top != null && !string.IsNullOrEmpty(top.CoverUrl) && (n.Length >= 4 || n.Any(char.IsDigit)))
                foreach (var t in Names(top))
                {
                    string tn = Key(t);
                    if (tn.Length > n.Length && tn.StartsWith(n, StringComparison.Ordinal) && tn.Length - n.Length <= 14) return top;
                }
            return null;
        }

        // ---------------------------------------------------------------- keeping
        // folderposters.ini: key <tab> cover url (empty: no match) <tab> when (ticks)
        void Load()
        {
            try
            {
                if (!File.Exists(path)) return;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var p = line.Split('\t');
                    if (p.Length != 3 || p[0].Length == 0 || !long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)) continue;
                    if (p[1].Length > 0 && !SourceStore.IsHttp(p[1])) continue;
                    known[p[0]] = new KeyValuePair<string, long>(p[1], ticks);
                }
            }
            catch { }
        }

        void Save()
        {
            string text;
            lock (gate) text = string.Join("\n", known.Select(kv => kv.Key + "\t" + kv.Value.Key + "\t" + kv.Value.Value.ToString(CultureInfo.InvariantCulture)));
            Log.Safe(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);     // one step: the old list stays until the new one is complete
                else File.Move(tmp, path);
            });
        }
    }
}
