using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Blend
{
    sealed class MadeFolder
    {
        public JikanCandidate Show;
        public string Folder;
        public bool Existed;       // the folder was there already (reused, not created)
    }

    // Season folders: one folder per anime still airing on a Watching list, named in the chosen title language,
    // and optionally told to Blend as "this folder = this anime". Pure file and list logic; the window is SeasonFoldersForm.
    static class SeasonFolders
    {
        static readonly Regex Reserved = new Regex(@"^(con|prn|aux|nul|com\d|lpt\d)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // characters Windows won't take in a folder name become spaces, so "Re:Zero" stays readable
        public static string CleanName(string name)
        {
            var sb = new StringBuilder();
            char[] bad = Path.GetInvalidFileNameChars();
            foreach (char c in name ?? "") sb.Append(Array.IndexOf(bad, c) >= 0 || c < 32 ? ' ' : c);
            string s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
            if (s.Length > 120) s = s.Substring(0, 120).TrimEnd('.', ' ');
            return Reserved.IsMatch(s) ? s + "_" : s;
        }

        static int IdOf(JikanCandidate s) => s.AniListId > 0 ? s.AniListId : s.MalId;

        public static string FolderName(JikanCandidate s, string lang)
        {
            string name = CleanName(AniSkipService.DisplayTitle(s, lang));
            return name.Length > 0 ? name : "anime " + IdOf(s);
        }

        static bool SameShow(JikanCandidate a, JikanCandidate b) =>
            a != null && b != null && (a.AniListId > 0 && a.AniListId == b.AniListId || a.MalId > 0 && a.MalId == b.MalId);

        // known: the folders Blend already has an anime for. A show that has a folder keeps it, whatever the title language
        // was when it was made, so switching English/Romaji never makes a second folder. Two different shows with the
        // same name get " (id)" on the later one.
        public static List<MadeFolder> Create(string library, IEnumerable<JikanCandidate> shows, string lang, IEnumerable<FolderAnime> known = null)
        {
            var made = new List<MadeFolder>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);       // folder names taken in this run
            var mapped = (known ?? new FolderAnime[0]).Where(k => k.Anime != null).ToList();
            foreach (var s in shows)
            {
                string have = mapped.Where(k => SameShow(k.Anime, s) && Directory.Exists(k.Folder)).Select(k => k.Folder).FirstOrDefault();
                if (have != null)
                {
                    made.Add(new MadeFolder { Show = s, Folder = AnimeFolderStore.Norm(have), Existed = true });
                    used.Add(Path.GetFileName(AnimeFolderStore.Norm(have)));
                    continue;
                }

                string name = FolderName(s, lang);
                string path = null;
                bool existed = false;
                // the name in this language, else the one in the other (made before the setting changed)
                foreach (string n in new[] { name, FolderName(s, lang == "romaji" ? "english" : "romaji") }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string p = AnimeFolderStore.Norm(Path.Combine(library, n));
                    if (Directory.Exists(p) && !used.Contains(n) && !mapped.Any(k => SameFolder(k.Folder, p) && !SameShow(k.Anime, s))) { path = p; existed = true; break; }
                }
                if (path == null)
                {
                    if (used.Contains(name) || Directory.Exists(Path.Combine(library, name))) name += " (" + IdOf(s) + ")";
                    path = AnimeFolderStore.Norm(Path.Combine(library, name));
                    existed = Directory.Exists(path);
                    if (!existed) Directory.CreateDirectory(path);
                }
                used.Add(Path.GetFileName(path));
                made.Add(new MadeFolder { Show = s, Folder = path, Existed = existed });
            }
            return made;
        }

        static bool SameFolder(string a, string b) => string.Equals(AnimeFolderStore.Norm(a), AnimeFolderStore.Norm(b), StringComparison.OrdinalIgnoreCase);

        // tells Blend which anime each folder is, as if picked by hand; a folder already picked by hand is left alone. Returns how many were set.
        public static int Map(AniSkipService svc, IEnumerable<MadeFolder> made)
        {
            if (svc?.Folders == null) return 0;
            int n = 0;
            foreach (var m in made)
            {
                if (svc.Folders.Get(m.Folder)?.Manual == true) continue;
                svc.Override(m.Folder, m.Show);
                n++;
            }
            return n;
        }

        // a MAL list has MAL's details only: AniList knows both ids, so the folder gets mapped with both
        public static async Task<List<JikanCandidate>> WithAniListDetailsAsync(AniSkipService svc, List<JikanCandidate> stubs, CancellationToken ct)
        {
            var byMal = await svc.ByMalIdsAsync(stubs.Select(s => s.MalId), ct).ConfigureAwait(false);
            return stubs.Select(s => byMal.TryGetValue(s.MalId, out var a) ? a : s).ToList();
        }
    }
}
