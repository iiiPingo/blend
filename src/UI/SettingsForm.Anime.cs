using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Blend
{
    // Settings > Anime (rename tool, folder menu) and Settings > Tracking (lists, when to sync, Fix matches)
    sealed partial class SettingsForm
    {
        public AniSkipService Anime;                  // the shared anime identity (feature 1); null hides what needs it
        public TrackerSync Trackers;
        public Action<AnimePickerForm> HookPicker;   // MainForm: keep resume, queue and the playing file through a rename
        public Action AnimeChanged;                   // a folder's anime changed: look the playing file up again

        List<FolderAnime> fixList = new List<FolderAnime>();

        static string FolderLabel(string folder) => Path.GetFileName(folder.TrimEnd('\\')) is string n && n.Length > 0 ? n : folder;

        IEnumerable<Group> AnimeGroups()
        {
            yield return Card("AniSkip online lookup",
                Toggle_("aniskip", "Find intro and outro times online (AniSkip)", "Sends the anime title to aniskip.com when a file has no chapters"),
                Toggle_("aniskipask", "Ask me which anime it is when AniSkip can't tell", "Shows a quick search pop-up when Blend isn't sure", () => !st.AniSkip),
                Buttons(new Button_ { Key = "noaskreset", Text = "Reset folders I said no to", Enabled = () => Anime?.Folders?.NoAskCount > 0 }));

            var lists = Card("AniList & MyAnimeList sync");
            if (Trackers != null)
                foreach (var t in Trackers.Trackers)
                {
                    string site = t.Site;
                    lists.Rows.Add(Toggle_("track" + site, t.Name, t.Connected ? "Connected: updates your " + t.Name + " list" : "Not connected", () => !t.Connected));
                    lists.Rows.Add(t.Connected ? Buttons(Btn("track:disconnect:" + site, "Disconnect " + t.Name)) : Buttons(Btn("track:connect:" + site, "Connect " + t.Name + "...", true)));
                }
            lists.Rows.Add(Note(() => "Each site needs your own free app registration; Connect includes a step-by-step Guide. Tokens stay on this PC, encrypted for your Windows account."));
            yield return lists;

            yield return Card("When to sync",
                Segments("trackwhen", "Update my list", 70, () => st.TrackWhen, Pair("percent", "Percent"), Pair("outro", "Outro"), Pair("end", "End"), Pair("manual", "Manual")),
                Slide("trackpercent", "After watching", () => st.TrackPercent + "%"),
                Slide("trackminutes", "Minimum time watched", () => st.TrackMinMinutes == 0 ? "Off" : st.TrackMinMinutes + " min"),
                Toggle_("trackwatching", "Mark as Watching when an episode starts"),
                Note(() => "Manual: right-click > Anime > Sync this episode. Blend only moves progress forward, marks Completed on the last episode, keeps updates while offline, and asks you to confirm the anime before the first update from a folder."));

            var fix = Card("Fix matches");
            fixList = Anime?.Folders?.All() ?? new List<FolderAnime>();
            fix.Rows.Add(Note(() => fixList.Count == 0 ? "No folders yet. Folders show up here once Blend looks one up, or add one by hand." : "Every folder Blend has matched. A folder you change keeps your pick for skip times, Discord and your lists."));
            for (int i = 0; i < fixList.Count; i++)
            {
                var f = fixList[i];
                string line = FolderLabel(f.Folder) + "  →  " + (f.Anime == null ? "Not recognized" + (string.IsNullOrEmpty(f.Seen) ? "" : " (\"" + f.Seen + "\")") : f.Anime.Name + (f.Anime.Detail.Length > 0 ? " (" + f.Anime.Detail + ")" : "") + (f.Manual ? ", picked by you" : ""));
                fix.Rows.Add(Note(() => line, null, true));
                fix.Rows.Add(Buttons(Btn("fm:change:" + i, f.Anime == null ? "Pick anime..." : "Change..."), new Button_ { Key = "fm:reset:" + i, Text = "Reset", Enabled = () => f.Anime != null }));
            }
            fix.Rows.Add(Buttons(new Button_ { Key = "fm:add", Text = "Add folder...", Enabled = () => Anime != null }));
            yield return fix;

            yield return Card("Season folders",
                Note(() => "Makes one folder for every anime you are watching that is still airing, from your AniList or MAL Watching list, and tells Blend which anime each folder is."),
                Buttons(new Button_ { Key = "seasonfolders", Text = "Make season folders...", Enabled = () => Anime != null }));

            yield return Card("Anime titles",
                Pick("animetitle", "Title language", () => st.AnimeTitle == "romaji" ? "Romaji" : "English"),
                Note(() => "Which name Blend shows for an anime: the rename tool, Discord, pickers and season folders. Finding the right anime never depends on it."));

            yield return Card("Bulk episode renamer",
                Pick("renameformat", "Name format", () => EpisodeRename.Label(st.RenameFormat)),
                Segments("renamepad", "Episode digits", 64, () => st.RenamePad == 3 ? "3" : "2", Pair("2", "01"), Pair("3", "001")),
                Note(() => "One format for every episode in the folder. Each file keeps its own format (.mkv stays .mkv) and its subtitles, resume spot and watched tick. Nothing is renamed until you confirm."),
                Buttons(new Button_ { Key = "renamefolder", Text = "Rename a folder (with Undo)...", Enabled = () => Anime != null }));
        }

        // the Discord anime page choice: off ("none") unless the user explicitly picks MAL or AniList
        string DiscordLinkShown => st.DiscordLink == "mal" || st.DiscordLink == "anilist" ? st.DiscordLink : "none";

        bool PressAnime(string key)
        {
            if (key.StartsWith("renamepad:")) { st.RenamePad = key.EndsWith("3") ? 3 : 2; Applied(); return true; }
            if (key.StartsWith("trackwhen:")) { st.TrackWhen = key.Substring(10); Applied(); return true; }
            if (key.StartsWith("discordlink:")) { st.DiscordLink = key.Substring(12); Applied(); return true; }
            switch (key)
            {
                case "renameformat":
                    OpenPicker(key, EpisodeRename.Formats.Select(fm => new PopupItem { Text = EpisodeRename.Label(fm), Selected = st.RenameFormat == fm, Click = () => { st.RenameFormat = fm; Applied(); } }).ToList());
                    return true;
                case "noaskreset": Anime?.Folders?.ClearNoAsk(); Applied(false); return true;
                case "animetitle": OpenPicker(key, TitlePage()); return true;
                case "seasonfolders": OpenSeasonFolders(); return true;
                case "renamefolder": { var folder = PickFolder(); if (folder != null) OpenAnimePicker(folder, PickerMode.Rename); return true; }
                case "fm:add": { var folder = PickFolder(); if (folder != null) OpenAnimePicker(folder, PickerMode.Pick); return true; }
            }
            if (key.StartsWith("fm:"))
            {
                var parts = key.Split(':');
                if (parts.Length != 3 || !int.TryParse(parts[2], out int i) || i < 0 || i >= fixList.Count || Anime == null) return true;
                var row = fixList[i];
                if (parts[1] == "reset")
                {
                    Anime.ResetMatch(row.Folder);
                    Anime.Folders?.ForgetSynced(row.Folder);
                    AnimeChanged?.Invoke();
                    Applied(false);
                }
                else OpenAnimePicker(row.Folder, PickerMode.Pick, row.Anime);
                return true;
            }
            if (key.StartsWith("track:"))
            {
                var parts = key.Split(':');
                var t = Trackers?.Get(parts.Length == 3 ? parts[2] : "");
                if (t == null) return true;
                if (parts[1] == "disconnect") { t.Vault.Set(t.Site, null); Applied(false); }
                else ConnectTracker(t);
                return true;
            }
            return false;
        }

        public List<PopupItem> TitlePage() => new[] { ("english", "English"), ("romaji", "Romaji") }.Select(t => new PopupItem
        {
            Text = t.Item2,
            Selected = (st.AnimeTitle == "romaji" ? "romaji" : "english") == t.Item1,
            Click = () => { st.AnimeTitle = t.Item1; AniSkipService.TitleLanguage = t.Item1; Applied(); },
        }).ToList();

        string PickFolder()
        {
            string folder = FolderPicker.Pick(this, "Pick the folder with the episodes", st.LastFolder);
            if (folder == null || !Directory.Exists(folder)) return null;
            st.LastFolder = folder;
            st.Save();
            return folder;
        }

        public Action<string, PickerMode> PickerShownForTest { get; set; }

        async void OpenAnimePicker(string folder, PickerMode mode, JikanCandidate current = null)
        {
            if (Anime == null || IsDisposed || Disposing) return;
            if (EpisodeRename.Videos(folder).Count == 0) { BlendDialog.Show(this, "There are no video files in " + folder + ".", "Blend", MessageBoxButtons.OK, s); return; }
            using (var f = new AnimePickerForm(s, Anime, st, folder, mode, mode == PickerMode.Pick ? "Which anime is " + FolderLabel(folder) + "? Seasons and parts are separate entries." : null, current))
            {
                f.TopMost = TopMost;
                HookPicker?.Invoke(f);
                if (PickerShownForTest != null) { PickerShownForTest(folder, mode); return; }
                f.ShowDialog(this);
                if (IsDisposed || Disposing) return;
                if (f.Choice == PickerChoice.Picked)
                {
                    bool changed = current == null || f.Picked.AniListId != current.AniListId || f.Picked.MalId != current.MalId;
                    var marks = Anime.Folders?.SyncedFrom(folder) ?? new List<SyncMark>();
                    // never change a list without asking: earlier updates went to the old anime
                    if (changed && marks.Count > 0 && Trackers != null)
                    {
                        var answer = BlendDialog.Show(this, "Blend already updated your list for this folder as " + (current?.Name ?? "another anime") + ".\n\n" +
                            "Yes: fix it on your list (put the old anime back as it was, move the progress to " + f.Picked.Name + ").\nNo: leave the earlier progress alone.",
                            "Change the match", MessageBoxButtons.YesNoCancel, s);
                        if (answer == DialogResult.Cancel || IsDisposed || Disposing) return;
                        if (answer == DialogResult.Yes)
                        {
                            Cursor = Cursors.WaitCursor;
                            try { await Trackers.MoveProgressAsync(marks, f.Picked, CancellationToken.None); }   // network: off the UI thread
                            catch (Exception ex) { Log.Crash(ex); }
                            finally { if (!IsDisposed && !Disposing) Cursor = Cursors.Default; }
                            if (IsDisposed || Disposing) return;
                        }
                        Anime.Folders.ForgetSynced(folder);
                    }
                    Anime.Override(folder, f.Picked);
                }
                if (IsDisposed || Disposing) return;
                if (f.Choice != PickerChoice.None) AnimeChanged?.Invoke();
                Applied(false);
            }
        }

        // ---------------------------------------------------------------- season folders
        public Action<SeasonFoldersForm> SeasonFoldersShownForTest { get; set; }

        void OpenSeasonFolders()
        {
            if (Anime == null) return;
            using (var f = new SeasonFoldersForm(s, st, Anime, Trackers?.Get("mal") as MalTracker) { TopMost = TopMost })
            {
                if (SeasonFoldersShownForTest != null) { SeasonFoldersShownForTest(f); return; }
                f.ShowDialog(this);
                if (IsDisposed || Disposing || !f.Changed) return;
                AnimeChanged?.Invoke();          // the playing file may now have an anime
                Applied(false);
            }
        }

        // ---------------------------------------------------------------- connecting a list
        public Action<Form> ConnectShownForTest { get; set; }
        public Action<string> CopyTextForTest { get; set; }
        public void ConnectForTest(Tracker t) => ConnectTracker(t);

        void ConnectTracker(Tracker t)
        {
            using (var dlg = new TrackerConnectForm(s, t, st, CopyTextForTest) { TopMost = TopMost })
            {
                if (ConnectShownForTest != null) { ConnectShownForTest(dlg); return; }
                if (dlg.ShowDialog(this) == DialogResult.OK) Applied();
            }
        }
    }
}
